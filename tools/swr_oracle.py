"""Fixtures for XLightsMcp.Swr, from FFmpeg itself.

Writes tests/XLightsMcp.Audio.Tests/Fixtures/swr/: for each case a 16-bit WAV (<name>.wav) and what FFmpeg makes of
it with the command openai-whisper's load_audio runs (<name>.s16: mono 16-bit samples at 16 kHz), plus cases.json.
16-bit input converts to float exactly, so the port should match every output sample.

FFmpeg comes from imageio-ffmpeg's static build (an x86-64 build with its assembly enabled). Run with:
  uv run --no-project --python 3.13 --with numpy --with imageio-ffmpeg python tools/swr_oracle.py
"""
import json
import subprocess
import wave
from pathlib import Path

import imageio_ffmpeg
import numpy as np

out = Path(__file__).resolve().parent.parent / "tests" / "XLightsMcp.Audio.Tests" / "Fixtures" / "swr"
out.mkdir(parents=True, exist_ok=True)
ffmpeg = imageio_ffmpeg.get_ffmpeg_exe()

# name, input rate, channels, samples. 44056 Hz reduces to 2000/5507 against 16 kHz, more than FFmpeg's 1024
# phases, so it takes the linear-interpolation path; 8 kHz upsamples; the lengths vary the end of the signal.
CASES = [
    ("s48k_a", 48000, 2, 48000 + 1),
    ("s48k_b", 48000, 2, 48000 + 2),
    ("s48k_c", 48000, 2, 48000 + 3),
    ("s44k", 44100, 2, 44100 + 37),
    ("m22k", 22050, 1, 22050 + 1),
    ("s32k", 32000, 2, 32000 + 5),
    ("m8k", 8000, 1, 8000 + 3),
    ("m44056", 44056, 1, 44056 + 5),
    ("m16k", 16000, 1, 16000 + 7),
]

rng = np.random.default_rng(16000)
cases = []
for name, rate, channels, n in CASES:
    t = np.arange(n) / rate
    sig = []
    for c in range(channels):
        x = (0.45 * np.sin(2 * np.pi * (300 + 2500 * t + 50 * c) * t)
             + 0.3 * np.sin(2 * np.pi * (0.42 * rate) * t)  # near the input Nyquist, so the filter matters
             + 0.2 * rng.standard_normal(n))
        x[n // 3: n // 3 + 200] = 1.0  # full scale, so the resampler overshoots and the output clips
        sig.append(np.clip(np.round(x * 32767), -32768, 32767).astype("<i2"))
    pcm = np.stack(sig, axis=1)
    with wave.open(str(out / f"{name}.wav"), "wb") as w:
        w.setnchannels(channels)
        w.setsampwidth(2)
        w.setframerate(rate)
        w.writeframes(pcm.tobytes())

    # whisper.audio.load_audio's command.
    cmd = [ffmpeg, "-nostdin", "-threads", "0", "-i", str(out / f"{name}.wav"),
           "-f", "s16le", "-ac", "1", "-acodec", "pcm_s16le", "-ar", "16000", "-"]
    result = subprocess.run(cmd, capture_output=True, check=True).stdout
    (out / f"{name}.s16").write_bytes(result)
    cases.append({"name": name, "rate": rate, "channels": channels, "samples": n, "output_samples": len(result) // 2})

version = subprocess.run([ffmpeg, "-version"], capture_output=True, text=True).stdout.splitlines()[0]
json.dump({"ffmpeg": version, "cases": cases}, open(out / "cases.json", "w"), indent=1)
print(version)
for c in cases:
    print(c)
