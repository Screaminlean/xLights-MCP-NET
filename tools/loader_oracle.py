"""Generate librosa.load / soxr reference output for the .NET AudioLoader tests.

Run from the repo root:

    uv run --no-project --with "librosa==1.0.0" --with lameenc python tools/loader_oracle.py

Writes to tests/XLightsMcp.Audio.Tests/Fixtures:

- gapless.mp3: a short stereo MP3 with a LAME Info frame recording its encoder delay and padding.
  lameenc does not write that frame, so this script adds one the way LAME does.
- loader.librosa.json: librosa.load(gapless.mp3, sr=22050) and librosa.resample (soxr_hq) of a test
  signal from several sample rates, covering each kind of soxr stage.
"""

from __future__ import annotations

import json
import struct
from pathlib import Path

import lameenc
import librosa
import numpy as np

REPO = Path(__file__).resolve().parent.parent
FIXTURES = REPO / "tests" / "XLightsMcp.Audio.Tests" / "Fixtures"
SR = 22050
LAME_ENCODER_DELAY = 576
SAMPLES_PER_FRAME = 1152


def floats32(a: np.ndarray) -> list[float]:
    """Shortest text that round-trips each float32; readers cast the parsed double back to float32."""
    return [float(str(v)) for v in np.asarray(a, dtype=np.float32).ravel()]


def test_signal(rate: int, seconds: float, rng: np.random.Generator) -> np.ndarray:
    """Decaying noise bursts over a tone, with a click, so timing and filtering both show."""
    t = np.arange(int(rate * seconds)) / rate
    y = 0.3 * rng.standard_normal(len(t)) * np.exp(-(t % 0.25) * 20) + 0.2 * np.sin(2 * np.pi * 440 * t)
    y[: len(t) // 10] = 0
    y[len(t) // 2] = 0.9
    return y.astype(np.float32)


def frame_offsets(data: bytes) -> list[int]:
    """Start of each MPEG-1 Layer III frame in a stream that starts on a frame."""
    rates = [44100, 48000, 32000]
    bitrates = [0, 32, 40, 48, 56, 64, 80, 96, 112, 128, 160, 192, 224, 256, 320]
    offsets, i = [], 0
    while i + 4 <= len(data):
        assert data[i] == 0xFF and data[i + 1] & 0xFE == 0xFA, f"no MPEG-1 Layer III frame at {i}"
        size = 144 * bitrates[data[i + 2] >> 4] * 1000 // rates[(data[i + 2] >> 2) & 3] + ((data[i + 2] >> 1) & 1)
        offsets.append(i)
        i += size
    return offsets


def info_frame(first_header: bytes, stereo: bool, frames: int, delay: int, padding: int) -> bytes:
    """A LAME-style Info frame: frame count in the Xing header, delay and padding in the LAME tag."""
    header = bytearray(first_header)
    header[2] &= ~0x02  # no padding byte
    size = 144 * 128000 // 44100
    body = bytearray(size - 4)
    pos = 32 if stereo else 17  # after the side information
    body[pos : pos + 12] = b"Info" + struct.pack(">II", 1, frames)
    lame = pos + 12
    body[lame : lame + 9] = b"LAME3.100"
    body[lame + 21 : lame + 24] = bytes([delay >> 4, ((delay & 0xF) << 4) | (padding >> 8), padding & 0xFF])
    return bytes(header) + bytes(body)


def make_mp3(path: Path, rng: np.random.Generator) -> None:
    rate = 44100
    left = test_signal(rate, 0.6, rng)
    right = np.roll(left, 300) * 0.5
    pcm = (np.stack([left, right], axis=1).clip(-1, 1) * 32767).astype("<i2")
    encoder = lameenc.Encoder()
    encoder.set_bit_rate(128)
    encoder.set_in_sample_rate(rate)
    encoder.set_channels(2)
    encoder.set_quality(2)
    audio = bytes(encoder.encode(pcm.tobytes())) + bytes(encoder.flush())
    frames = len(frame_offsets(audio))
    padding = frames * SAMPLES_PER_FRAME - LAME_ENCODER_DELAY - len(pcm)
    path.write_bytes(info_frame(audio[:4], True, frames, LAME_ENCODER_DELAY, padding) + audio)


def main() -> None:
    rng = np.random.default_rng(2026)
    FIXTURES.mkdir(parents=True, exist_ok=True)
    mp3 = FIXTURES / "gapless.mp3"
    make_mp3(mp3, rng)

    native, native_sr = librosa.load(str(mp3), sr=None, mono=True)
    loaded, _ = librosa.load(str(mp3), sr=SR, mono=True)
    resample_cases = []
    # 44.1k: one decimating FIR stage; 48k: FIR then rational polyphase; 32k and 8k: upsampling stages;
    # 96k: half-band then polyphase; 44056: an irrational ratio, so an interpolated polyphase stage.
    for rate in (44100, 48000, 32000, 8000, 96000, 44056):
        y = test_signal(rate, 0.05, rng)
        resample_cases.append({
            "rate": rate,
            "input": floats32(y),
            "output": floats32(librosa.resample(y, orig_sr=rate, target_sr=SR)),
        })

    result = {
        "librosa_version": librosa.__version__,
        "mp3": {
            "native_rate": int(native_sr),
            "native_length": len(native),
            "samples": floats32(loaded),
        },
        "resample": resample_cases,
    }
    out = FIXTURES / "loader.librosa.json"
    out.write_text(json.dumps(result, separators=(",", ":")))
    print(f"wrote {mp3} ({mp3.stat().st_size} bytes) and {out}")


if __name__ == "__main__":
    main()
