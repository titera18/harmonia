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
| **Tempo / beats** | Onset envelope from the percussive component (HPSS), dynamic-programming beat tracker |
| **Key** | Krumhansl–Schmuckler: chroma profile correlated against 24 rotated major/minor key profiles |
| **Chords** | 24 triad templates + "no chord", softmax observations, **Viterbi** smoothing |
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
  "tempo":     { "bpm": 123.0, "confidence": 0.71, "beatCount": 437 },
  "key":       { "label": "A minor", "confidence": 0.64,
                 "alternatives": [{ "label": "C major", "correlation": 0.79 }] },
  "chords":    { "vocabulary": ["Am", "F", "C", "G"],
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
- Key detection can confuse relative keys (C major vs A minor); the top alternatives are returned for that reason.
- The "chorus" flag is a heuristic (repeated and louder than the median section), not ground truth.
- Jobs live in memory. For horizontal scaling, move `JobStore` to Redis and the files to blob storage.

## License

MIT
