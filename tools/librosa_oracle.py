"""Generate librosa reference output for the .NET port's tests.

Run from the repo root (uv fetches the same librosa the upstream server locks on Windows):

    uv run --no-project --with "librosa==1.0.0" --with pydantic --with pydantic-settings python tools/librosa_oracle.py

Beat maps come from upstream's own code, imported from reference_material/xlights-mcp-server.

Writes tests/XLightsMcp.Audio.Tests/Fixtures/rhythm.wav and rhythm.librosa.json. The WAV is
16-bit PCM at 22,050 Hz, so neither side resamples and both read identical samples.

To compare against a real song without committing it, pass a WAV that the .NET loader wrote:

    uv run --no-project --with "librosa==1.0.0" --with pydantic --with pydantic-settings python tools/librosa_oracle.py --wav song.wav --out song.json
"""

from __future__ import annotations

import argparse
import json
import sys
import wave
from pathlib import Path

import librosa
import numpy as np

REPO = Path(__file__).resolve().parent.parent
sys.path.insert(0, str(REPO / "reference_material" / "xlights-mcp-server" / "src"))
from xlights_mcp.audio import beats as upstream  # noqa: E402
from xlights_mcp.audio import structure as upstream_structure  # noqa: E402

SR = 22050
HOP_LENGTH = 512
FRAME_LENGTH = 2048
FIXTURES = REPO / "tests" / "XLightsMcp.Audio.Tests" / "Fixtures"


def make_rhythm_signal() -> np.ndarray:
    """Six seconds: a slowly swelling chord plus decaying noise hits at 120 BPM with accents."""
    rng = np.random.default_rng(1234)
    t = np.arange(int(6.0 * SR)) / SR
    swell = 0.6 + 0.4 * np.sin(2 * np.pi * 0.25 * t)
    chord = sum(np.sin(2 * np.pi * f * t) for f in (220.0, 277.18, 329.63)) * 0.08 * swell
    hits = np.zeros_like(t)
    times = [0.25 + 0.5 * k for k in range(12)] + [1.0, 2.375, 3.125, 4.6]
    for k, start in enumerate(times):
        n = int(0.12 * SR)
        i = int(start * SR)
        accent = 1.0 if k % 4 == 0 else 0.55
        burst = rng.uniform(-1, 1, n) * np.exp(-np.arange(n) / (0.02 * SR)) * 0.5 * accent
        end = min(len(hits), i + n)
        hits[i:end] += burst[: end - i]
    return np.clip(chord + hits, -1.0, 1.0)


def write_pcm16(path: Path, y: np.ndarray) -> None:
    pcm = np.round(y * 32767).astype("<i2")
    with wave.open(str(path), "wb") as w:
        w.setnchannels(1)
        w.setsampwidth(2)
        w.setframerate(SR)
        w.writeframes(pcm.tobytes())


def floats(a: np.ndarray) -> list[float]:
    return [float(v) for v in np.asarray(a, dtype=np.float64).ravel()]


def floats32(a: np.ndarray) -> list[float]:
    """Shortest text that round-trips each float32; readers cast the parsed double back to float32."""
    return [float(str(v)) for v in np.asarray(a, dtype=np.float32).ravel()]


def tempo_windows(onset: np.ndarray, sr: int, duration: float) -> list[dict]:
    """Upstream beats._tempo_windows, returning plain dicts."""
    window = max(1, round(10 * sr / HOP_LENGTH))
    last = max(0, len(onset) - window)
    starts = sorted({*range(0, last + 1, max(1, window // 2)), last})
    points = []
    for start in starts:
        envelope = onset[start : start + window]
        beat_count = 0
        if not np.any(envelope > 0):
            value = 0.0
        else:
            tempo, frames = librosa.beat.beat_track(
                onset_envelope=envelope, sr=sr, hop_length=HOP_LENGTH
            )
            beat_count = len(frames)
            value = float(np.asarray(tempo).item()) if beat_count >= 2 else 0.0
        points.append(
            {"time": min(start * HOP_LENGTH / sr, duration), "tempo": value, "beat_count": beat_count}
        )
    return points


def beat_track(onset: np.ndarray, sr: int, duration: float) -> dict:
    tempo, frames = librosa.beat.beat_track(onset_envelope=onset, sr=sr, hop_length=HOP_LENGTH)
    win_length = int(librosa.time_to_frames(8.0, sr=sr, hop_length=HOP_LENGTH))
    tg = librosa.feature.tempogram(
        onset_envelope=onset, sr=sr, hop_length=HOP_LENGTH, win_length=win_length
    ).mean(axis=1)
    return {
        "tempo": float(np.asarray(tempo).item()),
        "beat_frames": [int(f) for f in frames],
        "mean_tempogram": floats(tg),
        "tempo_curve": tempo_windows(onset, sr, duration),
    }


def synthetic_envelope(rng: np.random.Generator, frames: int, segments: list[tuple[int, float]]) -> np.ndarray:
    """Gaussian pulses at the given tempos ((start_frame, bpm) pairs), accents every 4th, plus noise."""
    env = rng.uniform(0, 0.25, frames)
    rate = SR / HOP_LENGTH
    bounds = [s for s, _ in segments[1:]] + [frames]
    t = np.arange(frames)
    for (start, bpm), end in zip(segments, bounds):
        period = rate * 60 / bpm
        for k, center in enumerate(np.arange(start + period / 2, end, period)):
            height = 2.0 if k % 4 == 0 else 1.0
            env += height * np.exp(-0.5 * ((t - center) / 1.2) ** 2)
    env[:40] = 0  # silent intro, as real onset envelopes have
    return env.astype(np.float32)


def envelope_cases() -> dict:
    rng = np.random.default_rng(99)
    cases = {
        "tempo_change": synthetic_envelope(rng, 3000, [(0, 100.0), (1500, 136.0)]),
        "slow_short": synthetic_envelope(rng, 600, [(0, 72.0)]),
        "fast": synthetic_envelope(rng, 1200, [(0, 174.0)]),
    }
    return {
        name: {"envelope": floats32(env), **beat_track(env, SR, len(env) * HOP_LENGTH / SR)}
        for name, env in cases.items()
    }


def formula_chroma(frames: int) -> np.ndarray:
    """A stand-in chroma the C# tests rebuild exactly: one strong pitch class that moves every 52 frames."""
    t = np.arange(frames)
    return np.where(np.arange(12)[:, None] == (t[None, :] // 52) % 12, 1.0, 0.2)


def accent_envelope(rng: np.random.Generator, frames: int, bpm: float, pattern: list[float]) -> np.ndarray:
    """Pulses at a steady tempo whose heights cycle through `pattern`, plus light noise."""
    env = rng.uniform(0, 0.1, frames)
    period = SR / HOP_LENGTH * 60 / bpm
    t = np.arange(frames)
    for k, center in enumerate(np.arange(60 + period / 2, frames, period)):
        env += pattern[k % len(pattern)] * np.exp(-0.5 * ((t - center) / 1.2) ** 2)
    env[:60] = 0
    return env.astype(np.float32)


def meter_cases() -> dict:
    """Upstream's full _analyze_beats on synthetic envelopes, with formula_chroma for phase ties."""
    rng = np.random.default_rng(31)
    cases = {
        "waltz_offset": accent_envelope(rng, 1100, 110.0, [0.6, 2.0, 0.6]),
        "march": accent_envelope(rng, 1100, 120.0, [2.0, 0.6]),
        "four_four": accent_envelope(rng, 1100, 100.0, [0.6, 0.6, 2.0, 0.6]),
        "flat": accent_envelope(rng, 1100, 125.0, [1.0]),
        "tied_accents": accent_envelope(rng, 1100, 105.0, [2.0, 0.6, 2.0, 0.6]),
    }
    out = {}
    for name, env in cases.items():
        y = np.zeros(len(env) * HOP_LENGTH, dtype=np.float32)
        beat_map = upstream._analyze_beats(
            y, SR, env, formula_chroma(len(env)), Path("synthetic.wav"), []
        ).model_dump()
        out[name] = {"envelope": floats32(env), "sample_count": len(y), "beat_map": beat_map}
    return out


def strength_cases() -> list[dict]:
    """Upstream _meter_and_phase on beat-strength sequences."""
    rng = np.random.default_rng(5)
    sequences = [
        np.tile([1.0, 0.3, 0.3], 8),
        np.tile([0.3, 1.0], 10),
        np.tile([0.2, 0.2, 1.0, 0.2], 6),
        rng.uniform(0, 1, 30),
        np.ones(20),
        np.tile([1.0, 0.3], 5),  # fewer than 12 strengths
        np.tile([1.0, 0.5, 0.8, 0.5], 6) + rng.uniform(0, 0.05, 24),
    ]
    results = []
    for s in sequences:
        meter, phase, confidence = upstream._meter_and_phase(np.asarray(s, dtype=float))
        results.append({"strengths": floats(s), "meter": meter, "phase": phase, "confidence": confidence})
    return results


def structure_cases() -> dict:
    """Upstream's pure structure helpers on synthetic inputs."""
    rng = np.random.default_rng(11)
    # Feature blocks that change character twice, so novelty has clear peaks.
    features = np.hstack([rng.normal(m, 0.3, (6, n)) for m, n in ((0.0, 30), (1.5, 25), (-1.0, 35))])
    novelty = upstream_structure._novelty(features)
    times = np.arange(features.shape[1]) * 0.5
    duration = float(times[-1] + 0.5)
    downbeats = list(np.arange(0.2, duration, 2.5))  # 0.2 s after each novelty peak: within snapping range
    confident = upstream.BeatMap(tempo=120.0, downbeat_times=downbeats, downbeat_confidence=0.9)
    unsure = upstream.BeatMap(tempo=120.0, downbeat_times=downbeats, downbeat_confidence=0.0)
    slow = upstream.BeatMap(tempo=40.0)
    # Loudness: quiet, loud, medium, quiet, over 60 s of frames, plus noise.
    frames = int(60 * SR / HOP_LENGTH)
    levels = np.repeat([0.1, 0.8, 0.45, 0.15], frames // 4 + 1)[:frames]
    rms = (levels + rng.uniform(0, 0.02, frames)).astype(np.float32)
    return {
        "features": [floats(row) for row in features],
        "novelty": floats(novelty),
        "short_novelty": floats(upstream_structure._novelty(features[:, :5])),
        "times": floats(times),
        "duration": duration,
        "downbeats": floats(downbeats),
        "boundaries_confident": upstream_structure._section_boundaries(novelty, times, confident, duration),
        "boundaries_unsure": upstream_structure._section_boundaries(novelty, times, unsure, duration),
        "boundaries_short": upstream_structure._section_boundaries(novelty, times, slow, 17.0),  # 15 s is < 4 s from the end
        "rms": floats32(rms),
        "energy_boundaries": upstream_structure._energy_boundaries(rms, SR, frames * HOP_LENGTH / SR),
        "energy_duration": frames * HOP_LENGTH / SR,
    }


def analyze(y: np.ndarray, sr: int) -> dict:
    magnitude = np.abs(librosa.stft(y, n_fft=FRAME_LENGTH, hop_length=HOP_LENGTH))
    harmonic, percussive = librosa.decompose.hpss(magnitude)
    mel = librosa.feature.melspectrogram(
        S=percussive**2, sr=sr, n_fft=FRAME_LENGTH, hop_length=HOP_LENGTH
    )
    percussive_onset = librosa.onset.onset_strength(
        S=librosa.power_to_db(mel), sr=sr, hop_length=HOP_LENGTH
    )
    full_onset = librosa.onset.onset_strength(y=y, sr=sr, hop_length=HOP_LENGTH)
    loudest = int(np.argmax(percussive.sum(axis=0)))
    chroma = librosa.feature.chroma_stft(
        S=harmonic**2, sr=sr, n_fft=FRAME_LENGTH, hop_length=HOP_LENGTH, tuning=0.0
    )
    diagnostics: list[str] = []
    onset_env, upstream_chroma = upstream._prepare_rhythm(y, sr, magnitude, diagnostics)
    beat_obj = upstream._analyze_beats(y, sr, onset_env, upstream_chroma, Path("song.wav"), diagnostics)
    beat_map = beat_obj.model_dump()
    rms = librosa.feature.rms(y=y, frame_length=FRAME_LENGTH, hop_length=HOP_LENGTH)[0]
    sections = upstream_structure._analyze_structure(y, sr, beat_obj, magnitude, rms, upstream_chroma)
    return {
        "sections": [section.model_dump() for section in sections],
        "mfcc_columns": [
            floats(c) for c in librosa.feature.mfcc(
                S=librosa.power_to_db(
                    librosa.feature.melspectrogram(S=magnitude**2, sr=sr, n_fft=FRAME_LENGTH)
                ),
                n_mfcc=13,
            )[:, [loudest, magnitude.shape[1] // 2]].T
        ],
        "chroma_frame_sums": floats(chroma.sum(axis=0)),
        "chroma_columns": [floats(chroma[:, loudest]), floats(chroma[:, magnitude.shape[1] // 2])],
        "beat_map": beat_map,
        "librosa_version": librosa.__version__,
        "sample_rate": sr,
        "sample_count": int(len(y)),
        "frame_count": int(magnitude.shape[1]),
        "harmonic_frame_sums": floats(harmonic.sum(axis=0)),
        "percussive_frame_sums": floats(percussive.sum(axis=0)),
        "column_frames": [loudest, magnitude.shape[1] // 2],
        "harmonic_columns": [floats(harmonic[:, loudest]), floats(harmonic[:, magnitude.shape[1] // 2])],
        "percussive_columns": [floats(percussive[:, loudest]), floats(percussive[:, magnitude.shape[1] // 2])],
        "percussive_onset_envelope": floats(percussive_onset),
        "percussive_onset_frames": [
            int(f) for f in librosa.onset.onset_detect(
                onset_envelope=percussive_onset, sr=sr, hop_length=HOP_LENGTH, backtrack=False
            )
        ],
        "percussive_beats": beat_track(percussive_onset, sr, len(y) / sr),
        "spectral_rolloff": floats(librosa.feature.spectral_rolloff(S=magnitude, sr=sr)[0]),
        "full_onset_envelope": floats(full_onset),
        "full_onset_frames": [
            int(f) for f in librosa.onset.onset_detect(
                onset_envelope=full_onset, sr=sr, hop_length=HOP_LENGTH, backtrack=False
            )
        ],
    }


def rolloff_cases() -> dict:
    """Spectrogram columns that sit on the 85% threshold, where float64 accumulation picks another bin.

    librosa sums float32 magnitudes in float32, so these pin down that arithmetic. A few ordinary
    columns and an all-zero one ride along.
    """
    rng = np.random.default_rng(85)
    s = (rng.exponential(1.0, (FRAME_LENGTH // 2 + 1, 20000)) ** 3).astype(np.float32)
    rolloff = librosa.feature.spectral_rolloff(S=s, sr=SR)[0]
    freqs = librosa.fft_frequencies(sr=SR, n_fft=FRAME_LENGTH)
    wide = s.astype(np.float64)
    double = freqs[np.argmax(np.cumsum(wide, axis=0) >= 0.85 * wide.sum(axis=0), axis=0)]
    flipped = np.flatnonzero(rolloff != double)[:8]
    if len(flipped) == 0:
        raise RuntimeError("no threshold-edge columns found; raise the column count")
    picked = np.concatenate([flipped, [0, 1, 2]])
    columns = np.hstack([s[:, picked], np.zeros((s.shape[0], 1), dtype=np.float32)])
    return {
        "columns": [floats32(c) for c in columns.T],
        "rolloff": floats(librosa.feature.spectral_rolloff(S=columns, sr=SR)[0]),
        "edge_count": int(len(flipped)),
    }


def small_cases() -> dict:
    """Matrices smaller than the 31-wide kernel, to pin down scipy's 'reflect' edges."""
    rng = np.random.default_rng(7)
    s = rng.uniform(0, 1, (5, 7)).astype(np.float32)
    s[2, :] = 0  # a row of zeros next to non-zeros
    s[:, 4] = 0
    h, p = librosa.decompose.hpss(s)
    mel = librosa.filters.mel(sr=SR, n_fft=FRAME_LENGTH)
    x = rng.uniform(0, 1, 40)
    x[[5, 6]] = 0.95  # a tie inside the peak-picking window
    peaks = librosa.util.peak_pick(
        x, pre_max=3, post_max=3, pre_avg=5, post_avg=5, delta=0.1, wait=4
    )
    return {
        "hpss_input": [floats(row) for row in s],
        "hpss_harmonic": [floats(row) for row in h],
        "hpss_percussive": [floats(row) for row in p],
        "mel_shape": list(mel.shape),
        "mel_row_sums": floats(mel.sum(axis=1)),
        "mel_rows": {str(i): floats(mel[i]) for i in (0, 1, 40, 127)},
        "peak_input": floats(x),
        "peak_frames": [int(f) for f in peaks],
    }


def main() -> None:
    parser = argparse.ArgumentParser()
    parser.add_argument("--wav", type=Path, help="analyze this WAV instead of the built-in signal")
    parser.add_argument("--out", type=Path, help="output JSON path")
    args = parser.parse_args()

    if args.wav:
        y, sr = librosa.load(str(args.wav), sr=None, mono=True)
        result = analyze(y, int(sr))
        import tempfile

        from xlights_mcp.audio.analyzer import full_analysis
        from xlights_mcp.config import AudioConfig

        with tempfile.TemporaryDirectory() as cache_dir:
            song = full_analysis(args.wav, AudioConfig(cache_dir=Path(cache_dir)))
        result["song_analysis"] = song.model_dump()
        out = args.out or args.wav.with_suffix(".librosa.json")
    else:
        FIXTURES.mkdir(parents=True, exist_ok=True)
        wav = FIXTURES / "rhythm.wav"
        write_pcm16(wav, make_rhythm_signal())
        y, sr = librosa.load(str(wav), sr=SR, mono=True)
        result = analyze(y, SR)
        result["small"] = small_cases()
        result["rolloff"] = rolloff_cases()
        result["envelopes"] = envelope_cases()
        result["meters"] = meter_cases()
        result["strengths"] = strength_cases()
        result["structure"] = structure_cases()
        chroma_fb = librosa.filters.chroma(sr=SR, n_fft=FRAME_LENGTH)
        result["small"]["chroma_row_sums"] = floats(chroma_fb.astype(np.float64).sum(axis=1))
        result["small"]["chroma_rows"] = {str(i): floats32(chroma_fb[i]) for i in (0, 5, 11)}
        out = args.out or FIXTURES / "rhythm.librosa.json"

    out.write_text(json.dumps(result, separators=(",", ":")))
    print(f"wrote {out}")


if __name__ == "__main__":
    main()
