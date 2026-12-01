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
        ▼  202 Accepted + Location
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

## The interesting engineering bits

- **Python in-process with CSnakes.** `python/analyzer.py` is plain Python with type hints.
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
  problem details, OpenAPI with Scalar UI, liveness/readiness health checks (ready = Python
  loaded), and OpenTelemetry `ActivitySource` spans per Python stage.
- **Tests on both sides.** `pytest` checks the DSP against **synthetic audio with a known
  answer** (120 BPM, A minor, Am–Dm–E). xUnit plus `WebApplicationFactory` tests the API with
  Python replaced by a fake, so .NET CI doesn't need librosa.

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
# then open http://localhost:5080/scalar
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
# → 202 {"id":"0193…","status":"Queued",…}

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
| `Analysis__WorkerCount` | 1 | Parallel jobs (see the GIL note above) |
| `Analysis__QueueCapacity` | 20 | Beyond this, `503` |
| `Analysis__JobTimeoutSeconds` | 300 | Checked between stages |
| `Analysis__JobRetentionMinutes` | 60 | Finished jobs are evicted after this |
| `RateLimit__UploadsPerMinute` | 10 | Per client IP |

## Tests

```bash
dotnet test Harmonia.slnx                       # API (no Python needed)
pip install -r src/Harmonia.Api/python/requirements.txt pytest
pytest tests/python                             # DSP against synthetic audio
```

## Limitations

- Chord recognition covers major and minor triads only (no 7ths or inversions). Expect around 60–75% frame accuracy on real pop music.
- Key detection can confuse relative keys (C major vs A minor) and modal-mixture songs (E vs Em); the top alternatives and `modeSource` are returned for that reason.
- Half/double-tempo correction is a heuristic. Songs in 6/8 or with half-time drum feels can still be reported at the other tempo level, which is why `candidates` is part of the response.
- The "chorus" flag is a heuristic (repeated and louder than the median section), not ground truth.
- Jobs live in memory. For horizontal scaling, move `JobStore` to Redis and the files to blob storage.

## License

MIT
