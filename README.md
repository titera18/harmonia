# 🎵 Harmonia: API de Análise Musical

Envie uma música e receba o **BPM, o tom, a progressão de acordes e a estrutura** dela.

Uma API **ASP.NET Core (.NET 10)** que roda o **[librosa](https://librosa.org)** (a biblioteca
Python de referência para extração de informação musical, sem equivalente em .NET)
**no mesmo processo**, via **[CSnakes](https://github.com/tonybaloney/CSnakes)**. Não há
microsserviço Python, chamada HTTP nem subprocesso: o C# chama wrappers tipados que são
gerados na compilação a partir das type hints do Python.

```
POST /api/analyses  (song.mp3)
        │
        ▼  201 Created + Location
┌──────────────┐   bounded    ┌──────────────────────┐  CSnakes   ┌────────────────────┐
│ Minimal API  │──Channel<T>─▶│ AnalysisWorker (N)   │──────────▶│ analyzer.py        │
│ upload/limit │              │ progress·timeout·    │  in-proc  │ librosa + NumPy    │
└──────┬───────┘              │ cancel between stages│◀──────────│ (GIL-bound)        │
       │ SSE                  └──────────────────────┘  buffer   └────────────────────┘
       ▼                                                protocol
GET /api/analyses/{id}/events  → progress … progress … completed
```

## O que ela detecta

| Recurso | Técnica |
|---|---|
| **Andamento / batidas** | Envelope de onsets da parte percussiva (HPSS), beat tracker por programação dinâmica e **correção de metade/dobro do andamento** (veja abaixo) |
| **Tom** | Krumhansl–Schmuckler: perfil de chroma correlacionado com 24 perfis de tons maiores/menores. Empates entre maior e menor com a mesma tônica são decididos por qual acorde de tônica soa por mais tempo |
| **Acordes** | Uma decisão **por batida**: chroma sincronizado com as batidas contra 24 templates de tríades + "sem acorde", observações com softmax e suavização por **Viterbi** |
| **Estrutura** | Chroma + MFCC sincronizados com as batidas, segmentação aglomerativa e seções agrupadas por similaridade (`A B A C B`), com uma marcação heurística de refrão |
| **Resumo** | Volume, faixa dinâmica, centroide espectral (brilho) |
| **Cromagrama** | Matriz float32 12×N passada **sem cópia** pelo buffer protocol do Python, pronta para um heatmap |

## Arquitetura

O código segue **Domain-Driven Design** com arquitetura limpa (hexagonal). As dependências
apontam para dentro, e os `ArchitectureTests` quebram o build se uma camada apontar para fora.

```
┌──────────────────────── Harmonia.Api (HTTP adapter, composition root) ───────────────────────┐
│  Minimal API endpoints · Result → RFC 7807 · SSE · rate limiting · OpenAPI · health checks   │
└──────────────────────────────────────────────┬───────────────────────────────────────────────┘
┌──────────────── Harmonia.Infrastructure (adapters) ─────┐      │
│ PythonMusicAnalyzer ── CSnakes ──▶ python/analyzer.py   │      │
│ PythonReportMapper  (anti-corruption layer)             │      │
│ InMemoryAnalysisRepository · ChannelAnalysisBacklog     │      │
│ TempFileAudioStorage · AnalysisUpdatesBroadcaster       │      │
│ AnalysisWorker · RetentionWorker (hosted services)      │      │
└────────────────────────────┬────────────────────────────┘      │
                 implements ports │                              │ calls use cases
┌────────────────────────────▼───── Harmonia.Application ────────▼─────────────────────────────┐
│ Use cases: SubmitAnalysis · RunAnalysis · GetAnalysis · WatchAnalysis · CancelAnalysis ·     │
│            PurgeExpiredAnalyses                                                              │
│ Ports: IMusicAnalyzer · IAudioStorage · IAnalysisBacklog · IAnalysisCancellation ·           │
│        IDomainEventPublisher · IAnalysisUpdates        Read model: AnalysisView              │
└──────────────────────────────────────────────┬───────────────────────────────────────────────┘
┌──────────────────────────────────────────────▼──── Harmonia.Domain (no dependencies) ────────┐
│ Analyses: Analysis (aggregate root) · AnalysisId · AudioFile · AnalysisStage · events ·      │
│           IAnalysisRepository · AnalysisErrors                                               │
│ Music:    Tempo · MusicalKey · Chord · ChordProgression · SongStructure · Chromagram ·       │
│           PitchClass · TimeRange · MusicReport                                               │
└──────────────────────────────────────────────────────────────────────────────────────────────┘
```

| Conceito | Onde fica e por quê |
|---|---|
| **Agregado `Analysis`** | Controla a máquina de estados do ciclo de vida (`Queued → Running → Succeeded/Failed/Canceled`). As etapas não voltam, o progresso nunca diminui, análises finalizadas são imutáveis e cada transição gera um **evento de domínio**. O estado é um único record imutável trocado de forma atômica, então leitores em outras threads sempre veem um retrato consistente. |
| **Escritor único** | Só o worker (`RunAnalysis`) altera uma análise. O `DELETE` apenas *pede* o cancelamento via `IAnalysisCancellation`, e o worker o registra. Isso evita locks e condições de corrida no agregado. |
| **Value objects musicais** | `Chord`, `MusicalKey`, `Tempo`… carregam as regras do domínio musical: um andamento vai de 20 a 300 BPM, um cromagrama tem exatamente 12 linhas, um tom *ambíguo* não pode ter mais de 50% de confiança. O **vocabulário de acordes** (os mais tocados) é calculado pelo domínio, não pelo Python. |
| **Camada anticorrupção** | O `PythonReportMapper` traduz o JSON do `analyzer.py` em objetos de domínio e valida as invariantes na entrada. A `PythonInvocationException` vira a `AudioAnalysisException` da porta, então nenhum tipo do CSnakes vaza da Infrastructure. |
| **Eventos de domínio → SSE** | Os casos de uso salvam o agregado e depois publicam os eventos. O `AnalysisUpdatesBroadcaster` os transforma em `AnalysisView`s ao vivo para quem assina o Server-Sent Events. |
| **Result em vez de exceções** | Falhas esperadas (upload inválido, não encontrado, fila cheia) são `Result<T>` com um `ErrorKind`, mapeado para status HTTP na borda. Exceções ficam para bugs e invariantes quebradas. |
| **Adaptadores substituíveis** | Trocar por Redis ou banco de dados, blob storage ou um serviço Python separado é só escrever um novo adaptador para a porta. Domínio e casos de uso não mudam. |

## Os pontos de engenharia interessantes

- **Python no mesmo processo com CSnakes.** `src/Harmonia.Infrastructure/python/analyzer.py` é Python comum com type hints.
  O source generator do CSnakes transforma o arquivo numa interface C# `IAnalyzer`, e a primeira execução
  baixa um CPython standalone, cria um venv e instala o `requirements.txt`.
- **O GIL é respeitado, não combatido.** Cada chamada Python roda num worker via `Task.Run`, nunca
  na thread da requisição. O `WorkerCount` padrão é 1, porque workers extras basicamente gastam mais memória
  enquanto o GIL serializa o trabalho.
- **Pipeline assíncrono de jobs.** Um `Channel<T>` limitado devolve **503** quando cheio, em vez de enfileirar
  para sempre. Os jobs têm timeout e tempo de retenção, e os arquivos temporários são sempre apagados.
- **Progresso ao vivo via SSE**, usando o `TypedResults.ServerSentEvents` do .NET 10. Clientes lentos perdem
  atualizações intermediárias (`DropOldest`) e nunca travam o worker.
- **Cancelamento honesto.** Uma chamada Python em andamento não pode ser interrompida com segurança, então o pipeline é
  dividido em etapas e o `DELETE` vale a partir da próxima etapa. O áudio em cache é
  liberado num bloco `finally` do lado Python.
- **NumPy → C# sem cópia.** O cromagrama atravessa a fronteira como um `IPyBuffer` (um span 2-D
  sobre a memória do NumPy) e não é serializado em JSON.
- **O básico de produção:** rate limiting por IP, limites de tamanho e extensão do upload, problem details
  RFC 7807, documento OpenAPI do `Microsoft.AspNetCore.OpenApi` nativo exibido com Swagger UI, health checks de liveness/readiness (ready = Python
  carregado) e spans OpenTelemetry (`ActivitySource`) por etapa Python.
- **Testes em todas as camadas:**
  - O `pytest` testa o processamento de sinal com **áudio sintético de resposta conhecida** (120 BPM, Lá menor, Am–Dm–E, baladas lentas a 72/76 BPM).
  - Testes unitários cobrem a máquina de estados do agregado, as invariantes musicais, os casos de uso (com fakes) e o contrato com o Python (camada anticorrupção).
  - Testes de arquitetura garantem a regra de dependências.
  - Testes com `WebApplicationFactory` rodam a stack inteira via HTTP com só o Python simulado, então o CI do .NET não precisa do librosa.
- **Build rigoroso.** Gerenciamento central de pacotes, nullable reference types, `TreatWarningsAsErrors` e os analisadores `latest-recommended`. Toda regra desligada tem o motivo escrito no `.editorconfig`.

## Taxa de acerto

Testada com "Black", do Pearl Jam, comparando com a cifra publicada: **93,9% de acerto** (tom 100%, precisão dos acordes 94,3%, cobertura dos acordes 100%, sequência das seções 81,2%). A análise foi calibrada com rock (correção de metade/dobro do andamento, limiar de "sem acorde", acordes por batida), então é onde ela funciona melhor.

## Teste real: Pearl Jam, "Black"

Uma balada lenta é um bom teste de estresse. A primeira versão do pipeline errou duas
coisas, e as duas já foram corrigidas:

| | v1 | agora |
|---|---|---|
| Andamento | **152 BPM**, o dobro: o tracker, que parte de 120 BPM, prende no pulso dobrado | **78 BPM**. A autocorrelação dos onsets em 76 e 152 é quase igual (0,70 vs 0,72), e há menos de 0,8 onset por batida em 152, então o andamento é dividido por dois |
| Acordes | **246 segmentos**, alternando entre acorde e "sem acorde" a cada fim de batida no violão | **81 segmentos**, uma decisão por batida |
| Tom | Mi menor ✅ (bate com a cifra publicada) | Mi menor ✅, agora marcado como `modeSource: "ambiguous"` com Mi maior como primeira alternativa, porque as estrofes estão em Mi maior (E–A2) e o resto em Em (62 s de E contra 55 s de Em) |
| Estrutura | Intro baixa (13% de energia), clímax por volta de 2:50–5:07 (93%), fade-out | igual |

A análise da faixa de 5:45 leva cerca de 25 s na CPU de um notebook.

### Comparação com a cifra publicada

A música usa cinco acordes: **E, A2, C, Em, D**, com tom **Em**. Os cinco acordes
que a API mais detecta são exatamente esses (A2 aparece como `A`, já que só tríades maiores
e menores são modeladas), e eles cobrem **94% do tempo com som**.

| Seção | Cifra | API (tempo aprox.) | |
|---|---|---|---|
| Intro | E A2 | A G# D A D A, depois E A (0:00–0:30) | ❌ primeiros ~20 s errados |
| Estrofes 1–2 | E A2 | E A E A E A (0:30–1:00) | ✅ |
| Pré-refrão | C Em | C Em C Em (~1:00) | ✅ |
| Refrão | D C Em | Em D C Em D C (~1:30) | ✅ |
| Estrofe 3 | E A2 | E A E (~2:00) | ✅ |
| Pré-refrão + refrão 2 | C Em / D C Em | C Em D C Em D (~2:30) | ✅ |
| Ponte | D C D C Em | D C D C (~3:00) | ✅ |
| Solo final | D C Em, repetido | D C Em (3:30–5:45), com alguns Bm/G/E | ⚠️ ruído do solo |

O ruído no final tem uma causa visível na própria cifra: as frases do solo insistem na corda
Mi aguda solta e nas notas Si/Sol, que vazam para o chroma e puxam batidas isoladas para Bm, G ou E.
Na estrutura, a estrofe 3 é corretamente marcada como repetição das anteriores (`B`) e o
segundo pré-refrão como repetição do primeiro. O último refrão e todo o final são juntados
numa única seção longa.

### Como funciona a correção de metade/dobro do andamento

O andamento só é dividido por dois quando **dois sinais independentes concordam**:

1. **Periodicidade.** A autocorrelação dos onsets em `bpm/2` tem pelo menos 90% da força da autocorrelação em `bpm`, então o pulso mais lento é igualmente plausível.
2. **Densidade.** Há menos de 0,8 onset de nota por batida, então a maioria das "batidas" cairia em silêncio, o que é improvável para o pulso real.

Para dobrar, vale a regra espelhada. Depois as batidas são rastreadas de novo em torno do andamento corrigido, e
os dois candidatos são devolvidos para o cliente poder mostrar "78 (ou 152) BPM".

## Como rodar

**Requisitos:** .NET 10 SDK. O Python é baixado automaticamente pelo CSnakes.

```bash
dotnet run --project src/Harmonia.Api
# primeira execução: ~1–3 min para baixar o Python e instalar o librosa
# depois abra http://localhost:5080/swagger
```

Ou com Docker. A imagem instala o Python durante o build, então os containers já sobem prontos:

```bash
docker build -t harmonia .
docker run -p 8080:8080 harmonia
```

## Como usar

```bash
# 1. Enviar
curl -F "file=@song.mp3" http://localhost:5080/api/analyses
# → 201 {"id":"0193…","status":"Queued",…}

# 2. Acompanhar o progresso ao vivo
curl -N http://localhost:5080/api/analyses/{id}/events
# event: progress   data: {"status":"Running","stage":"chords","progress":55,…}
# event: completed  data: {"status":"Succeeded","result":{…}}

# 3. Ou consultar
curl http://localhost:5080/api/analyses/{id}

# Cancelar
curl -X DELETE http://localhost:5080/api/analyses/{id}
```

Exemplo de resultado (resumido):

```json
{
  "summary":   { "durationSeconds": 214.3, "meanLoudnessDb": -14.2, "brightnessHz": 2210.5 },
  "tempo":     { "bpm": 78.3, "rawBpm": 152.0, "octaveCorrection": "halved: sparse onsets and …",
                 "candidates": [{ "bpm": 76, "strength": 0.70 }, { "bpm": 152, "strength": 0.72 }] },
  "key":       { "label": "A minor", "confidence": 0.64, "modeSource": "profile",
                 "alternatives": [{ "label": "C major", "correlation": 0.79 }] },
  "chords":    { "resolution": "beat", "vocabulary": ["Am", "F", "C", "G"],
                 "segments": [{ "chord": "Am", "start": 0.51, "end": 2.46, "confidence": 0.83 }] },
  "structure": { "form": "ABACBB",
                 "sections": [{ "label": "A", "start": 0, "end": 31.2, "likelyChorus": false }] },
  "chromagram":{ "pitchClasses": ["C", "C#", "…"], "rows": [[0.12, 0.08, "…"]] }
}
```

## Configuração (`appsettings.json` / variáveis de ambiente)

| Chave | Padrão | |
|---|---|---|
| `Analysis__MaxUploadMegabytes` | 30 | Limite do corpo da requisição |
| `Analysis__MaxAudioSeconds` | 600 | Só os primeiros N segundos são analisados |
| `Analysis__WorkerCount` | 1 | Análises em paralelo (veja a nota sobre o GIL acima) |
| `Analysis__QueueCapacity` | 20 | Acima disso, `503` |
| `Analysis__TimeoutSeconds` | 300 | Verificado entre as etapas |
| `Analysis__RetentionMinutes` | 60 | Análises finalizadas são removidas depois desse tempo |
| `RateLimit__UploadsPerMinute` | 10 | Por IP do cliente |

## Testes

```bash
dotnet test Harmonia.slnx                       # testes unitários, de arquitetura e da API (sem Python)
pip install -r src/Harmonia.Infrastructure/python/requirements.txt pytest
pytest tests/python                             # processamento de sinal com áudio sintético
```

## Limitações

- O reconhecimento de acordes cobre só tríades maiores e menores (sem sétimas nem inversões): um C7 aparece como C, e um Fm numa música em tom maior pode passar despercebido. Músicas com harmonia mais rica (jazz, bossa nova) ou gravações desafinadas devem ter nota menor que a do [teste com rock](#taxa-de-acerto).
- A detecção de tom pode confundir tons relativos (Dó maior e Lá menor) e músicas que misturam modos (E e Em); por isso a resposta traz as principais alternativas e o `modeSource`.
- A correção de metade/dobro do andamento é uma heurística. Músicas em 6/8 ou com bateria em half-time ainda podem sair no outro nível de andamento, e por isso `candidates` faz parte da resposta.
- A marcação de "refrão" é uma heurística (seção repetida e mais alta que a mediana), não uma verdade absoluta.
- As análises ficam em memória (`InMemoryAnalysisRepository`). Para escalar horizontalmente, implemente `IAnalysisRepository` com Redis ou banco de dados e `IAudioStorage` com blob storage; o domínio e os casos de uso não mudam.

## Licença

MIT
