"""Music analysis pipeline used by Harmonia.Api through CSnakes.

Each public function is one pipeline stage. The C# side calls them in order so it
can report progress and honour cancellation between stages. Decoded audio and
intermediate features are kept in a per-job cache to avoid decoding twice.

All stages return JSON strings (camelCase keys) so the C# contract stays simple
and versionable; the chromagram stage returns a raw buffer (zero-copy into .NET).
"""

import json
from collections.abc import Buffer

import librosa
import numpy as np

SAMPLE_RATE = 22050
HOP_LENGTH = 512

NOTE_NAMES = ["C", "C#", "D", "D#", "E", "F", "F#", "G", "G#", "A", "A#", "B"]

# Krumhansl-Kessler key profiles.
_MAJOR_PROFILE = np.array([6.35, 2.23, 3.48, 2.33, 4.38, 4.09, 2.52, 5.19, 2.39, 3.66, 2.29, 2.88])
_MINOR_PROFILE = np.array([6.33, 2.68, 3.52, 5.38, 2.60, 3.53, 2.54, 4.75, 3.98, 2.69, 3.34, 3.17])

_cache: dict[str, dict] = {}


def _get(job_id: str) -> dict:
    try:
        return _cache[job_id]
    except KeyError:
        raise KeyError(f"job '{job_id}' is not loaded; call load() first") from None


def _round_list(values, digits: int = 3) -> list[float]:
    return [round(float(v), digits) for v in values]


# --------------------------------------------------------------------------- #
# Stage 1: decode + shared features
# --------------------------------------------------------------------------- #
def load(job_id: str, path: str, max_seconds: float) -> float:
    """Decodes the file, separates harmonic/percussive parts and caches features.

    Returns the analysed duration in seconds.
    """
    y, sr = librosa.load(path, sr=SAMPLE_RATE, mono=True, duration=max_seconds)
    if y.size < sr:  # less than one second
        raise ValueError("audio is empty or shorter than 1 second")

    y_harmonic, y_percussive = librosa.effects.hpss(y)
    chroma = librosa.feature.chroma_cqt(y=y_harmonic, sr=sr, hop_length=HOP_LENGTH)
    rms = librosa.feature.rms(y=y, hop_length=HOP_LENGTH)[0]

    _cache[job_id] = {
        "y": y,
        "sr": sr,
        "percussive": y_percussive,
        "chroma": chroma,
        "rms": rms,
    }
    return float(librosa.get_duration(y=y, sr=sr))


# --------------------------------------------------------------------------- #
# Stage 2: tempo + beats
# --------------------------------------------------------------------------- #
def _tempo_strength(tempogram_mean: np.ndarray, freqs: np.ndarray, bpm: float) -> float:
    """Mean autocorrelation of the onset envelope at the lag matching `bpm`."""
    # freqs[0] is +inf and the array is descending; interp needs ascending x.
    return float(np.interp(bpm, freqs[1:][::-1], tempogram_mean[1:][::-1]))


def _resolve_tempo_octave(bpm: float, y: np.ndarray, sr: int) -> tuple[float, list[dict], str | None]:
    """Fixes the classic double/half-tempo error of beat trackers.

    A beat tracker with a 120 BPM prior often locks onto twice the tempo of slow
    ballads. Two cues tell the levels apart:
      * periodicity: the onset autocorrelation at bpm/2 is almost as strong as at bpm,
        so the slower pulse is just as plausible;
      * density: there is less than ~0.8 note onset per beat, so the "beats" mostly
        fall on silence, which is unlikely for the real pulse.
    Both must agree before switching (and symmetrically for doubling).
    """
    env = librosa.onset.onset_strength(y=y, sr=sr, hop_length=HOP_LENGTH)
    tg = librosa.feature.tempogram(onset_envelope=env, sr=sr, hop_length=HOP_LENGTH).mean(axis=1)
    freqs = librosa.tempo_frequencies(len(tg), sr=sr, hop_length=HOP_LENGTH)
    onsets_per_second = len(librosa.onset.onset_detect(onset_envelope=env, sr=sr, hop_length=HOP_LENGTH)) / (len(y) / sr)
    onsets_per_beat = onsets_per_second / (bpm / 60.0)

    strength = _tempo_strength(tg, freqs, bpm)
    candidates = [{"bpm": round(b, 1), "strength": round(_tempo_strength(tg, freqs, b), 3)}
                  for b in (bpm / 2, bpm, bpm * 2) if 40 <= b <= 240]

    half, double = bpm / 2, bpm * 2
    if half >= 50 and _tempo_strength(tg, freqs, half) >= 0.9 * strength and onsets_per_beat < 0.8:
        return half, candidates, "halved: sparse onsets and equally strong half-tempo periodicity"
    if double <= 200 and _tempo_strength(tg, freqs, double) >= 0.9 * strength and onsets_per_beat > 1.8:
        return double, candidates, "doubled: dense onsets and equally strong double-tempo periodicity"
    return bpm, candidates, None


def tempo(job_id: str) -> str:
    c = _get(job_id)
    sr = c["sr"]
    onset_env = librosa.onset.onset_strength(y=c["percussive"], sr=sr, hop_length=HOP_LENGTH)
    bpm, beat_frames = librosa.beat.beat_track(onset_envelope=onset_env, sr=sr, hop_length=HOP_LENGTH)
    raw_bpm = float(np.atleast_1d(bpm)[0])

    bpm, candidates, correction = _resolve_tempo_octave(raw_bpm, c["y"], sr)
    if correction:
        # Re-track the beats around the corrected tempo, with a strong tempo prior.
        new_bpm, new_frames = librosa.beat.beat_track(
            onset_envelope=onset_env, sr=sr, hop_length=HOP_LENGTH, start_bpm=bpm, tightness=400)
        new_bpm = float(np.atleast_1d(new_bpm)[0])
        if abs(new_bpm - bpm) / bpm < 0.15:
            bpm, beat_frames = new_bpm, new_frames
        else:  # tracker would not settle: keep every other (or every) beat of the original grid
            beat_frames = beat_frames[::2] if bpm < raw_bpm else beat_frames

    # Confidence: how much stronger onsets are on the beat grid than on average.
    if len(beat_frames) > 1 and onset_env.mean() > 0:
        ratio = float(onset_env[beat_frames].mean() / onset_env.mean())
        confidence = float(np.clip((ratio - 1.0) / 2.0, 0.0, 1.0))
    else:
        confidence = 0.0

    c["beat_frames"] = beat_frames
    beat_times = librosa.frames_to_time(beat_frames, sr=sr, hop_length=HOP_LENGTH)
    return json.dumps(
        {
            "bpm": round(bpm, 1),
            "rawBpm": round(raw_bpm, 1),
            "octaveCorrection": correction,
            "candidates": candidates,
            "confidence": round(confidence, 3),
            "beatCount": int(len(beat_frames)),
            "beats": _round_list(beat_times),
        }
    )


# --------------------------------------------------------------------------- #
# Stage 3: key (Krumhansl-Schmuckler)
# --------------------------------------------------------------------------- #
def key(job_id: str) -> str:
    c = _get(job_id)
    profile = c["chroma"].mean(axis=1)

    scores = []
    for tonic in range(12):
        for mode, template in (("major", _MAJOR_PROFILE), ("minor", _MINOR_PROFILE)):
            corr = float(np.corrcoef(profile, np.roll(template, tonic))[0, 1])
            scores.append((corr, NOTE_NAMES[tonic], mode))
    scores.sort(reverse=True)

    best, second = scores[0], scores[1]
    confidence = min(float(np.clip(best[0] - second[0], 0.0, 1.0) * 5), 1.0)  # margin, scaled to ~0..1
    mode_source = "profile"

    # Major vs minor on the same tonic is the profile method's weak spot: borrowed
    # chords (bVI, bVII in rock) pull the average chroma towards minor. When the two
    # best candidates share a tonic, trust which tonic triad is actually played longer.
    durations = c.get("chord_durations")
    if durations and second[1] == best[1]:
        tonic = best[1]
        major_time, minor_time = durations.get(tonic, 0.0), durations.get(tonic + "m", 0.0)
        preferred = "major" if major_time > minor_time else "minor"
        held_longer = max(major_time, minor_time) >= 1.25 * min(major_time, minor_time)
        if preferred != best[2] and held_longer and max(major_time, minor_time) > 0:
            best, second = second, best
            confidence = min(confidence, 0.5)
            mode_source = "tonicChord"
        elif not held_longer and min(major_time, minor_time) > 0:
            # Both tonic triads are played about equally (modal mixture): the mode is
            # genuinely ambiguous, so do not report a confident answer.
            confidence = min(confidence, 0.35)
            mode_source = "ambiguous"

    ranked = [best, second] + scores[2:]
    return json.dumps(
        {
            "tonic": best[1],
            "mode": best[2],
            "label": f"{best[1]} {best[2]}",
            "correlation": round(best[0], 3),
            "confidence": round(confidence, 3),
            "modeSource": mode_source,
            "alternatives": [
                {"label": f"{t} {m}", "correlation": round(s, 3)} for s, t, m in ranked[1:4]
            ],
            "pitchClassProfile": dict(zip(NOTE_NAMES, _round_list(profile / profile.max()))),
        }
    )


# --------------------------------------------------------------------------- #
# Stage 4: chords (template matching + Viterbi smoothing)
# --------------------------------------------------------------------------- #
def _chord_templates() -> tuple[list[str], np.ndarray]:
    labels, templates = [], []
    for root in range(12):
        for suffix, intervals in (("", (0, 4, 7)), ("m", (0, 3, 7))):
            t = np.zeros(12)
            t[[(root + i) % 12 for i in intervals]] = 1.0
            labels.append(NOTE_NAMES[root] + suffix)
            templates.append(t / np.linalg.norm(t))
    labels.append("N")  # no chord
    templates.append(np.full(12, 1 / np.sqrt(12)))
    return labels, np.array(templates)


# Score of the "no chord" state. A cosine match between a triad template and real
# chroma sits around 0.6–0.8, so "N" only wins when no triad fits at all.
_NO_CHORD_SCORE = 0.55
# Below this fraction of the loudest moment a beat counts as silence.
_SILENCE_RATIO = 0.01


def chords(job_id: str) -> str:
    """Chord per beat (or per frame when no beat grid is available).

    Deciding one chord per beat instead of per 23 ms frame removes most of the
    flicker caused by passing notes, strums and decays.
    """
    c = _get(job_id)
    sr, chroma, rms = c["sr"], c["chroma"], c["rms"]
    labels, templates = _chord_templates()
    n_states = len(labels)

    frames = min(chroma.shape[1], rms.shape[0])
    beat_frames = c.get("beat_frames")
    if beat_frames is not None and len(beat_frames) >= 8:
        bounds = librosa.util.fix_frames(beat_frames, x_min=0, x_max=frames)
        unit_chroma = librosa.util.sync(chroma[:, :frames], bounds, aggregate=np.median)
        unit_rms = librosa.util.sync(rms[None, :frames], bounds, aggregate=np.mean)[0]
        self_loop = 0.7  # per beat: chords commonly last 2–8 beats
    else:
        bounds = np.arange(frames + 1)
        unit_chroma, unit_rms = chroma[:, :frames], rms[:frames]
        self_loop = 0.9  # per frame: chords last dozens of frames
    units = unit_chroma.shape[1]

    norm = np.linalg.norm(unit_chroma, axis=0, keepdims=True)
    similarity = templates @ (unit_chroma / np.maximum(norm, 1e-9))  # (states, units)
    similarity[-1, :] = _NO_CHORD_SCORE
    similarity[-1, unit_rms < _SILENCE_RATIO * unit_rms.max()] = 2.0

    # Softmax into observation probabilities, then Viterbi with a self-loop bias.
    logits = similarity * 12.0
    probs = np.exp(logits - logits.max(axis=0, keepdims=True))
    probs /= probs.sum(axis=0, keepdims=True)
    transition = librosa.sequence.transition_loop(n_states, self_loop)
    path = librosa.sequence.viterbi(probs, transition)

    times = librosa.frames_to_time(bounds, sr=sr, hop_length=HOP_LENGTH)
    segments = []
    start = 0
    for i in range(1, units + 1):
        if i == units or path[i] != path[start]:
            confidence = float(probs[path[start], start:i].mean())
            segments.append(
                {
                    "chord": labels[path[start]],
                    "start": round(float(times[start]), 3),
                    "end": round(float(times[i]), 3),
                    "confidence": round(confidence, 3),
                }
            )
            start = i

    # Drop blips shorter than 250 ms by merging them into the previous segment.
    merged: list[dict] = []
    for seg in segments:
        if merged and (seg["end"] - seg["start"] < 0.25 or seg["chord"] == merged[-1]["chord"]):
            merged[-1]["end"] = seg["end"]
        else:
            merged.append(seg)

    counts: dict[str, float] = {}
    for seg in merged:
        if seg["chord"] != "N":
            counts[seg["chord"]] = counts.get(seg["chord"], 0.0) + seg["end"] - seg["start"]
    vocabulary = sorted(counts, key=counts.get, reverse=True)
    c["chord_durations"] = counts  # used by key() to settle major vs minor

    return json.dumps({
        "resolution": "beat" if units != frames else "frame",
        "vocabulary": vocabulary,
        "segments": merged,
    })


# --------------------------------------------------------------------------- #
# Stage 5: structure (agglomerative segmentation + repetition labelling)
# --------------------------------------------------------------------------- #
def structure(job_id: str) -> str:
    c = _get(job_id)
    y, sr, chroma, rms = c["y"], c["sr"], c["chroma"], c["rms"]
    duration = len(y) / sr

    mfcc = librosa.feature.mfcc(y=y, sr=sr, n_mfcc=13, hop_length=HOP_LENGTH)
    frames = min(chroma.shape[1], mfcc.shape[1], rms.shape[0])
    features = np.vstack(
        [
            librosa.util.normalize(chroma[:, :frames], axis=1),
            librosa.util.normalize(mfcc[:, :frames], axis=1),
        ]
    )

    beat_frames = c.get("beat_frames")
    if beat_frames is not None and len(beat_frames) >= 8:
        sync_frames = librosa.util.fix_frames(beat_frames, x_min=0, x_max=frames)
        features = librosa.util.sync(features, sync_frames, aggregate=np.median)
        rms_sync = librosa.util.sync(rms[None, :frames], sync_frames, aggregate=np.mean)[0]
    else:
        sync_frames = np.arange(frames + 1)
        rms_sync = rms[:frames]

    n_units = features.shape[1]
    k = int(np.clip(round(duration / 20.0), 2, 10))
    k = min(k, max(1, n_units - 1))
    boundaries = librosa.segment.agglomerative(features, k) if k > 1 else np.array([0])
    boundaries = np.unique(np.append(boundaries, n_units))

    boundary_times = librosa.frames_to_time(sync_frames[np.minimum(boundaries, len(sync_frames) - 1)],
                                            sr=sr, hop_length=HOP_LENGTH)
    boundary_times[-1] = duration

    # Describe each section by its mean feature vector, then group similar ones.
    descriptors, energies = [], []
    for a, b in zip(boundaries[:-1], boundaries[1:]):
        descriptors.append(features[:, a:b].mean(axis=1))
        energies.append(float(rms_sync[a:b].mean()) if b > a else 0.0)
    descriptors = np.array(descriptors)
    descriptors /= np.maximum(np.linalg.norm(descriptors, axis=1, keepdims=True), 1e-9)

    letters, group_of = [], []
    for d in descriptors:
        match = next((g for g, rep in enumerate(letters) if float(rep @ d) > 0.92), None)
        if match is None:
            letters.append(d)
            match = len(letters) - 1
        group_of.append(match)

    median_energy = float(np.median(energies)) if energies else 0.0
    group_counts = {g: group_of.count(g) for g in set(group_of)}

    sections = []
    for i, g in enumerate(group_of):
        repeated = group_counts[g] > 1
        sections.append(
            {
                "label": chr(ord("A") + g) if g < 26 else f"S{g}",
                "start": round(float(boundary_times[i]), 3),
                "end": round(float(boundary_times[i + 1]), 3),
                "relativeEnergy": round(energies[i] / max(max(energies), 1e-9), 3),
                "isRepeated": repeated,
                # Heuristic, not ground truth: repeated + louder than the median section.
                "likelyChorus": bool(repeated and energies[i] > median_energy),
            }
        )

    return json.dumps({"form": "".join(s["label"] for s in sections), "sections": sections})


# --------------------------------------------------------------------------- #
# Stage 6: global descriptors
# --------------------------------------------------------------------------- #
def summary(job_id: str) -> str:
    c = _get(job_id)
    y, sr, rms = c["y"], c["sr"], c["rms"]
    rms_db = librosa.amplitude_to_db(rms, ref=1.0)
    centroid = librosa.feature.spectral_centroid(y=y, sr=sr, hop_length=HOP_LENGTH)[0]
    zcr = librosa.feature.zero_crossing_rate(y, hop_length=HOP_LENGTH)[0]
    loud = rms_db[rms_db > -80]
    return json.dumps(
        {
            "durationSeconds": round(len(y) / sr, 3),
            "sampleRate": int(sr),
            "meanLoudnessDb": round(float(loud.mean()) if loud.size else -80.0, 2),
            "dynamicRangeDb": round(float(np.percentile(loud, 95) - np.percentile(loud, 5)) if loud.size else 0.0, 2),
            "brightnessHz": round(float(centroid.mean()), 1),
            "zeroCrossingRate": round(float(zcr.mean()), 4),
        }
    )


# --------------------------------------------------------------------------- #
# Stage 7: beat-synchronous chromagram, exposed as a raw float32 buffer
# --------------------------------------------------------------------------- #
def chromagram(job_id: str, max_columns: int) -> Buffer:
    """Returns a C-contiguous float32 matrix of shape (12, n).

    CSnakes exposes it to .NET through the buffer protocol, so the C# side reads
    the NumPy memory directly instead of serialising thousands of floats to JSON.
    """
    c = _get(job_id)
    chroma = c["chroma"]
    beat_frames = c.get("beat_frames")
    if beat_frames is not None and len(beat_frames) > 1:
        chroma = librosa.util.sync(chroma, beat_frames, aggregate=np.median)
    if chroma.shape[1] > max_columns:
        idx = np.linspace(0, chroma.shape[1] - 1, max_columns).astype(int)
        chroma = chroma[:, idx]
    return np.ascontiguousarray(chroma, dtype=np.float32)


def release(job_id: str) -> None:
    """Frees cached audio for a job. Safe to call more than once."""
    _cache.pop(job_id, None)
