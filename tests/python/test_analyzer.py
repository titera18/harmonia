"""Tests the analysis pipeline against synthetic audio with a known ground truth."""

import json
import sys
from pathlib import Path

import numpy as np
import pytest
import soundfile as sf

sys.path.insert(0, str(Path(__file__).resolve().parents[2] / "src" / "Harmonia.Infrastructure" / "python"))
import analyzer  # noqa: E402

SR = analyzer.SAMPLE_RATE
BPM = 120
BEAT = 60.0 / BPM
NOTE_FREQ = {
    "A2": 110.00, "C3": 130.81, "D3": 146.83, "E3": 164.81, "F3": 174.61, "G#3": 207.65,
    "A3": 220.00, "B3": 246.94, "C4": 261.63, "D4": 293.66, "E4": 329.63, "F4": 349.23,
}
# A harmonic-minor progression (i - iv - V - i), 4 beats each, repeated twice.
PROGRESSION = [
    ("Am", ["A2", "C4", "E4", "A3"]),
    ("Dm", ["D3", "F4", "A3", "D4"]),
    ("E", ["E3", "G#3", "B3", "E4"]),
    ("Am", ["A2", "C4", "E4", "A3"]),
] * 2


def _tone(freq: float, seconds: float) -> np.ndarray:
    t = np.arange(int(seconds * SR)) / SR
    wave = sum(np.sin(2 * np.pi * freq * h * t) / h for h in (1, 2, 3))
    envelope = np.minimum(1.0, np.minimum(t, seconds - t) * 20)
    return wave * envelope


def _synthesise(bpm: float = BPM) -> np.ndarray:
    beat = 60.0 / bpm
    chord_len = 4 * beat
    harmony = np.concatenate(
        [sum(_tone(NOTE_FREQ[n], chord_len) for n in notes) for _, notes in PROGRESSION]
    )
    harmony /= np.abs(harmony).max()

    rng = np.random.default_rng(42)
    clicks = np.zeros_like(harmony)
    click = rng.standard_normal(int(0.03 * SR)) * np.exp(-np.linspace(0, 8, int(0.03 * SR)))
    for i in range(int(len(harmony) / SR / beat)):
        start = int(i * beat * SR)
        end = min(start + len(click), len(clicks))
        clicks[start:end] += click[: end - start] * (1.0 if i % 4 == 0 else 0.6)

    return (0.5 * harmony + 0.5 * clicks / np.abs(clicks).max()).astype(np.float32)


@pytest.fixture(scope="module")
def job(tmp_path_factory):
    path = tmp_path_factory.mktemp("audio") / "synthetic.wav"
    sf.write(path, _synthesise(), SR)
    job_id = "test-job"
    duration = analyzer.load(job_id, str(path), 600.0)
    yield job_id, duration
    analyzer.release(job_id)


def test_load_returns_duration(job):
    _, duration = job
    assert duration == pytest.approx(len(PROGRESSION) * 4 * BEAT, abs=0.1)


def test_tempo_detects_120_bpm(job):
    result = json.loads(analyzer.tempo(job[0]))
    assert result["bpm"] == pytest.approx(BPM, rel=0.03)
    assert result["beatCount"] > 20


def test_key_detects_a_minor(job):
    result = json.loads(analyzer.key(job[0]))
    assert result["label"] == "A minor"


def test_key_after_chords_stays_a_minor(job):
    # Same order as the API: tempo -> chords -> key (chords may settle major/minor).
    analyzer.tempo(job[0])
    analyzer.chords(job[0])
    result = json.loads(analyzer.key(job[0]))
    assert result["label"] == "A minor"
    assert result["modeSource"] in {"profile", "tonicChord", "ambiguous"}


@pytest.mark.parametrize("bpm", [72, 76])
def test_slow_ballad_tempo_is_not_doubled(tmp_path, bpm):
    path = tmp_path / f"ballad_{bpm}.wav"
    sf.write(path, _synthesise(bpm), SR)
    job_id = f"ballad-{bpm}"
    try:
        analyzer.load(job_id, str(path), 600.0)
        result = json.loads(analyzer.tempo(job_id))
    finally:
        analyzer.release(job_id)
    assert result["bpm"] == pytest.approx(bpm, rel=0.05), result


def test_chords_find_the_progression(job):
    analyzer.tempo(job[0])
    result = json.loads(analyzer.chords(job[0]))
    assert result["resolution"] == "beat"
    assert {"Am", "Dm", "E"} <= set(result["vocabulary"][:4])
    # 8 chords of 4 beats: per-beat decisions should not flicker into dozens of segments.
    assert len(result["segments"]) <= 12, [s["chord"] for s in result["segments"]]
    starts = [s["start"] for s in result["segments"]]
    assert starts == sorted(starts)


def test_structure_covers_whole_track(job):
    analyzer.tempo(job[0])  # structure uses beats when available
    result = json.loads(analyzer.structure(job[0]))
    sections = result["sections"]
    assert sections[0]["start"] == 0.0
    assert sections[-1]["end"] == pytest.approx(job[1], abs=0.1)
    assert len(result["form"]) == len(sections)


def test_summary_has_sane_values(job):
    result = json.loads(analyzer.summary(job[0]))
    assert result["sampleRate"] == SR
    assert result["meanLoudnessDb"] < 0


def test_chromagram_is_12_rows_float32(job):
    matrix = np.asarray(analyzer.chromagram(job[0], 64))
    assert matrix.dtype == np.float32
    assert matrix.shape[0] == 12
    assert 0 < matrix.shape[1] <= 64


def test_unknown_job_raises():
    with pytest.raises(KeyError):
        analyzer.key("missing")
