# 🎵 Harmonia: Music Analysis API

Upload a song, get back its **BPM, key, chord progression and song structure**.

An **ASP.NET Core (.NET 10)** API that runs **[librosa](https://librosa.org)** (Python's
reference library for music information retrieval, with no .NET equivalent)
**in-process** through **[CSnakes](https://github.com/tonybaloney/CSnakes)**. There is no
Python microservice, no HTTP hop and no subprocess: C# calls typed wrappers that are
generated at build time from Python type hints.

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

## What it detects

| Feature | Technique |
|---|---|
| **Tempo / beats** | Onset envelope from the percussive component (HPSS), dynamic-programming beat tracker, plus **half/double-tempo correction** (see below) |
| **Key** | Krumhansl–Schmuckler: chroma profile correlated against 24 rotated major/minor key profiles. Same-tonic major/minor ties are settled by which tonic triad the chord track actually plays longer |
| **Chords** | One decision **per beat**: beat-synchronous chroma vs 24 triad templates + "no chord", softmax observations, **Viterbi** smoothing |
| **Structure** | Beat-synchronous chroma + MFCC, agglomerative segmentation, sections grouped by similarity (`A B A C B`) with a heuristic chorus flag |
| **Summary** | Loudness, dynamic range, spectral centroid (brightness) |
| **Chromagram** | 12×N float32 matrix passed **zero-copy** via the Python buffer protocol, ready for a heatmap |

## Architecture

The code follows **Domain-Driven Design** with a clean (hexagonal) architecture. Dependencies
point inwards, and `ArchitectureTests` fail the build if a layer reaches outwards.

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

| Concept | Where it lives and why |
|---|---|
| **Aggregate `Analysis`** | Owns the lifecycle state machine (`Queued → Running → Succeeded/Failed/Canceled`). Stages can't go backwards, progress never drops, finished analyses are immutable, and each transition raises a **domain event**. State is one immutable record swapped atomically, so readers on other threads always see a consistent snapshot. |
| **Single writer** | Only the worker (`RunAnalysis`) mutates an analysis. `DELETE` just *requests* cancellation through `IAnalysisCancellation`, and the worker records it. That avoids locks and race conditions on the aggregate. |
| **Music value objects** | `Chord`, `MusicalKey`, `Tempo`… carry the rules of the music domain: a tempo is 20–300 BPM, a chromagram has exactly 12 rows, an *ambiguous* key can't claim more than 50% confidence. The **chord vocabulary** (most-played chords) is computed by the domain, not by Python. |
| **Anti-corruption layer** | `PythonReportMapper` translates `analyzer.py`'s JSON into domain objects and enforces the invariants on the way in. `PythonInvocationException` is translated into the port's `AudioAnalysisException`, so no CSnakes type leaks out of Infrastructure. |
| **Domain events → SSE** | Use cases save the aggregate, then publish its events. `AnalysisUpdatesBroadcaster` turns them into live `AnalysisView`s for Server-Sent Events subscribers. |
| **Result instead of exceptions** | Expected failures (bad upload, not found, queue full) are `Result<T>` with an `ErrorKind`, mapped to HTTP status codes at the edge. Exceptions are reserved for bugs and broken invariants. |
| **Swappable adapters** | Moving to Redis or a database, blob storage, or a sidecar Python service means writing a new adapter for a port. Domain and use cases stay untouched. |

## The interesting engineering bits

- **Python in-process with CSnakes.** `src/Harmonia.Infrastructure/python/analyzer.py` is plain Python with type hints.
  CSnakes' source generator turns it into an `IAnalyzer` C# interface, and the first run
  downloads a standalone CPython, creates a venv and installs `requirements.txt`.
- **The GIL is respected, not fought.** Each Python call runs on a worker via `Task.Run`, never
  on a request thread. `WorkerCount` defaults to 1, because extra workers mostly add memory
  while the GIL serialises the work.
- **Async job pipeline.** A bounded `Channel<T>` returns **503** when full instead of queueing
  forever. Jobs have a timeout and a retention TTL, and temp files are always deleted.
- **Live progress over SSE**, using .NET 10's `TypedResults.ServerSentEvents`. Slow clients drop
  intermediate ticks (`DropOldest`) and never block the worker.
- **Honest cancellation.** A running Python call cannot be interrupted safely, so the pipeline is
  split into stages and `DELETE` takes effect at the next stage boundary. The cached audio is
  freed in a `finally` block on the Python side.
- **Zero-copy NumPy → C#.** The chromagram crosses the boundary as an `IPyBuffer` (a 2-D span
  over NumPy's memory) and is not serialised as JSON.
- **Production basics:** per-IP rate limiting, upload size and extension limits, RFC 7807
  problem details, OpenAPI document from the built-in `Microsoft.AspNetCore.OpenApi` rendered with Swagger UI, liveness/readiness health checks (ready = Python
  loaded), and OpenTelemetry `ActivitySource` spans per Python stage.
- **Tests at every layer:**
  - `pytest` checks the DSP against **synthetic audio with a known answer** (120 BPM, A minor, Am–Dm–E, slow ballads at 72/76 BPM).
  - Unit tests cover the aggregate's state machine, the music invariants, the use cases (with fakes) and the Python contract (anti-corruption layer).
  - Architecture tests enforce the dependency rule.
  - `WebApplicationFactory` tests run the whole stack over HTTP with only Python faked, so .NET CI doesn't need librosa.
- **Strict build.** Central package management, nullable reference types, `TreatWarningsAsErrors` and the `latest-recommended` analyzers. Every rule that is switched off has its reason written in `.editorconfig`.

## Accuracy

Tested on Pearl Jam's "Black" against its published chord chart: **93.9% success rate** (key 100%, chord precision 94.3%, chord coverage 100%, section sequence 81.2%). The analysis was calibrated with rock (tempo-octave correction, no-chord threshold, per-beat chords), so that is where it works best.

## Real-world check: Pearl Jam, "Black"

A slow ballad is a good stress test. The first version of the pipeline got two
things wrong, and both are now fixed:

| | v1 | now |
|---|---|---|
| Tempo | **152 BPM**, double time: the tracker's 120 BPM prior locks onto the double pulse | **78 BPM**. The onset autocorrelation at 76 vs 152 is almost equal (0.70 vs 0.72), and there are fewer than 0.8 onsets per beat at 152, so the tempo is halved |
| Chords | **246 segments**, flickering between chords and "no chord" on every strum decay | **81 segments**, one decision per beat |
| Key | E minor ✅ (matches the published chart) | E minor ✅, now flagged `modeSource: "ambiguous"` with E major as first alternative, because the verses are in E major (E–A2) while the rest is in Em (62 s of E vs 55 s of Em) |
| Structure | Quiet intro (13% energy), climax around 2:50–5:07 (93%), fade-out | unchanged |

Analysis of the 5:45 track takes about 25 s on a laptop CPU.

### Compared with a published chord chart

The song uses five chords: **E, A2, C, Em, D**, with the key given as **Em**. The five chords
the API detects most are exactly these (A2 is reported as `A`, since only major and minor
triads are modelled), and they cover **94% of the non-silent time**.

| Section | Chart | API (approx. time) | |
|---|---|---|---|
| Intro | E A2 | A G# D A D A, then E A (0:00–0:30) | ❌ first ~20 s wrong |
| Verses 1–2 | E A2 | E A E A E A (0:30–1:00) | ✅ |
| Pre-chorus | C Em | C Em C Em (~1:00) | ✅ |
| Chorus | D C Em | Em D C Em D C (~1:30) | ✅ |
| Verse 3 | E A2 | E A E (~2:00) | ✅ |
| Pre-chorus + chorus 2 | C Em / D C Em | C Em D C Em D (~2:30) | ✅ |
| Bridge | D C D C Em | D C D C (~3:00) | ✅ |
| Outro solo | D C Em, repeated | D C Em (3:30–5:45), with some Bm/G/E | ⚠️ noise from the solo |

The outro noise has a visible cause in the chart itself: the solo phrases hammer the open
high E string and B/G notes, which leak into the chroma and pull single beats towards Bm, G or E.
Structure-wise, verse 3 is correctly labelled as a repeat of the earlier verses (`B`) and the
second pre-chorus as a repeat of the first. The final chorus and the whole outro are merged
into one long section.

### How the half/double-tempo correction works

The tempo is halved only when **two independent cues agree**:

1. **Periodicity.** The onset autocorrelation at `bpm/2` is at least 90% as strong as at `bpm`, so the slower pulse is just as plausible.
2. **Density.** There are fewer than 0.8 note onsets per beat, so most "beats" would fall on silence, which is unlikely for the real pulse.

Doubling uses the mirror rule. The beats are then re-tracked around the corrected tempo, and
both candidates are returned so clients can show "78 (or 152) BPM".

## Run it

**Requirements:** .NET 10 SDK. Python is downloaded automatically by CSnakes.

```bash
dotnet run --project src/Harmonia.Api
# first start: ~1–3 min to download Python + pip install librosa
# then open http://localhost:5080/swagger
```

Or with Docker. The image provisions Python at build time, so containers start ready:

```bash
docker build -t harmonia .
docker run -p 8080:8080 harmonia
```

## Use it

```bash
# 1. Upload
curl -F "file=@song.mp3" http://localhost:5080/api/analyses
# → 201 {"id":"0193…","status":"Queued",…}

# 2. Watch progress live
curl -N http://localhost:5080/api/analyses/{id}/events
# event: progress   data: {"status":"Running","stage":"chords","progress":55,…}
# event: completed  data: {"status":"Succeeded","result":{…}}

# 3. Or poll
curl http://localhost:5080/api/analyses/{id}

# Cancel
curl -X DELETE http://localhost:5080/api/analyses/{id}
```

Example result (trimmed):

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

## Configuration (`appsettings.json` / env vars)

| Key | Default | |
|---|---|---|
| `Analysis__MaxUploadMegabytes` | 30 | Request body limit |
| `Analysis__MaxAudioSeconds` | 600 | Only the first N seconds are analysed |
| `Analysis__WorkerCount` | 1 | Parallel analyses (see the GIL note above) |
| `Analysis__QueueCapacity` | 20 | Beyond this, `503` |
| `Analysis__TimeoutSeconds` | 300 | Checked between stages |
| `Analysis__RetentionMinutes` | 60 | Finished analyses are evicted after this |
| `RateLimit__UploadsPerMinute` | 10 | Per client IP |

## Tests

```bash
dotnet test Harmonia.slnx                       # unit, architecture and API tests (no Python needed)
pip install -r src/Harmonia.Infrastructure/python/requirements.txt pytest
pytest tests/python                             # DSP against synthetic audio
```

## Limitations

- Chord recognition covers major and minor triads only (no 7ths or inversions): a C7 is reported as C, an Fm in a major song may be missed. Songs with richer harmony (jazz, bossa nova) or out-of-tune recordings will score lower than the [rock benchmark](#accuracy).
- Key detection can confuse relative keys (C major vs A minor) and modal-mixture songs (E vs Em); the top alternatives and `modeSource` are returned for that reason.
- Half/double-tempo correction is a heuristic. Songs in 6/8 or with half-time drum feels can still be reported at the other tempo level, which is why `candidates` is part of the response.
- The "chorus" flag is a heuristic (repeated and louder than the median section), not ground truth.
- Analyses live in memory (`InMemoryAnalysisRepository`). For horizontal scaling, implement `IAnalysisRepository` on Redis or a database and `IAudioStorage` on blob storage; the domain and use cases do not change.

## License

MIT
