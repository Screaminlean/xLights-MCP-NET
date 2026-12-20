"""Generate Demucs (htdemucs) reference data for the .NET port's stem separation tests.

Run from the repo root:

    uv run --no-project --python 3.13 --with "demucs==4.1.0" --with "torch==2.15.0" --with numpy --with soundfile python tools/demucs_oracle.py

Builds a small randomly initialised HTDemucs with the same architecture settings as the released htdemucs model
(fewer channels and transformer layers, a half-second segment), saves it as a safetensors file in the format
Demucs 4.1 downloads from Hugging Face (16-bit weights, constructor arguments in the metadata), loads it back with
Demucs's own loader, and records its output for a few inputs.

Writes tests/XLightsMcp.Audio.Tests/Fixtures/separation/: tiny.safetensors, and for each case <case>.input.bin and
<case>.output.bin (float32, little-endian), listed in cases.json with their shapes.

It also records the steps around the model, in Fixtures/separation/pipeline/: how sphn decodes gapless.mp3, julius's
resampling at a few rates, and upstream's separate_stems (Separator.separate_audio_file, then soundfile's 16-bit WAVs)
with the small model on two songs.
"""

from __future__ import annotations

import json
import math
from fractions import Fraction
from pathlib import Path

import numpy as np
import soundfile as sf
import sphn
import torch
from julius import resample_frac
from safetensors.torch import save_file

from demucs.api import Separator
from demucs.apply import apply_model
from demucs.hf import load_safetensors_model
from demucs.htdemucs import HTDemucs

REPO = Path(__file__).resolve().parent.parent
FIXTURES = REPO / "tests" / "XLightsMcp.Audio.Tests" / "Fixtures"
OUT = FIXTURES / "separation"
PIPELINE = OUT / "pipeline"
RESAMPLE_RATES = ((48000, 44100), (22050, 44100), (32000, 44100), (44100, 22050))

KWARGS = {
    "sources": ["drums", "bass", "other", "vocals"], "audio_channels": 2, "samplerate": 44100,
    "segment": Fraction(1, 2), "channels": 8, "channels_time": None, "growth": 2, "nfft": 4096,
    "wiener_iters": 0, "end_iters": 0, "wiener_residual": False, "cac": True, "depth": 4, "rewrite": True,
    "multi_freqs": [], "multi_freqs_depth": 3, "freq_emb": 0.2, "emb_scale": 10, "emb_smooth": True,
    "kernel_size": 8, "stride": 4, "time_stride": 2, "context": 1, "context_enc": 0, "norm_starts": 4,
    "norm_groups": 4, "dconv_mode": 3, "dconv_depth": 2, "dconv_comp": 8, "dconv_init": 0.001,
    "bottom_channels": 32, "t_layers": 3, "t_hidden_scale": 2.0, "t_heads": 2, "t_dropout": 0.02,
    "t_layer_scale": True, "t_gelu": True, "t_emb": "sin", "t_max_positions": 10000, "t_max_period": 10000.0,
    "t_weight_pos_embed": 1.0, "t_cape_mean_normalize": True, "t_cape_augment": True,
    "t_cape_glob_loc_scale": [5000.0, 1.0, 1.4], "t_sin_random_shift": 0, "t_norm_in": True,
    "t_norm_in_group": False, "t_group_norm": False, "t_norm_first": True, "t_norm_out": True,
    "t_weight_decay": 0.0, "t_lr": None, "t_sparse_self_attn": False, "t_sparse_cross_attn": False,
    "t_mask_type": "diag", "t_mask_random_seed": 42, "t_sparse_attn_window": 400, "t_global_window": 100,
    "t_sparsity": 0.95, "t_auto_sparsity": False, "t_cross_first": False, "rescale": 0.1,
}


def encode(value):
    if isinstance(value, Fraction):
        return {"_type": "fraction", "numerator": value.numerator, "denominator": value.denominator}
    return value


def build_model(path: Path):
    torch.manual_seed(20261220)
    model = HTDemucs(**KWARGS)
    with torch.no_grad():
        for name, p in model.named_parameters():
            # Raise the layer scales and vary the norms so that every branch visibly shapes the output.
            if name.endswith(".scale") or "gamma_" in name:
                p.uniform_(0.2, 0.6)
            elif "norm" in name or name.endswith(".1.weight") or name.endswith(".4.weight"):
                if p.dim() == 1 and name.endswith("weight"):
                    p.uniform_(0.7, 1.3)
                elif p.dim() == 1:
                    p.uniform_(-0.2, 0.2)
    tensors = {k: v.detach().half().contiguous() for k, v in model.state_dict().items()}
    metadata = {
        "klass": "demucs.htdemucs.HTDemucs",
        "args": json.dumps([]),
        "kwargs": json.dumps({k: encode(v) for k, v in KWARGS.items()}),
    }
    save_file(tensors, str(path), metadata)
    return load_safetensors_model(path).eval()


def signal(length: int, seed: int) -> torch.Tensor:
    rng = np.random.default_rng(seed)
    t = np.arange(length) / 44100
    left = 0.5 * np.sin(2 * math.pi * 220 * t) + 0.3 * np.sin(2 * math.pi * 3300 * t) + 0.1 * rng.standard_normal(length)
    right = 0.4 * np.sin(2 * math.pi * 330 * t + 1) + 0.2 * np.sign(np.sin(2 * math.pi * 3 * t)) + 0.1 * rng.standard_normal(length)
    return torch.from_numpy(np.stack([left, right]).astype(np.float32))


def save(name: str, tensor: torch.Tensor, cases: dict):
    array = tensor.detach().float().contiguous().numpy()
    array.tofile(OUT / f"{name}.bin")
    cases[name] = list(array.shape)


def main():
    OUT.mkdir(parents=True, exist_ok=True)
    model = build_model(OUT / "tiny.safetensors")
    segment = int(model.segment * model.samplerate)
    cases: dict = {"segment_length": segment}
    with torch.no_grad():
        # A full segment, and a shorter one that forward() pads to the training length.
        for name, length in (("full", segment), ("short", segment - 1234)):
            mix = signal(length, len(name))
            save(f"{name}.input", mix, cases)
            save(f"{name}.output", model(mix[None])[0], cases)
        # apply_model as Separator(shifts=0) runs it: overlapping segments of a longer signal, blended.
        mix = signal(3 * segment + 777, 7)
        save("split.input", mix, cases)
        save("split.output", apply_model(model, mix[None], shifts=0, split=True, overlap=0.25)[0], cases)
    (OUT / "cases.json").write_text(json.dumps(cases, indent=1) + "\n", newline="")
    pipeline(model)
    print(f"Wrote {OUT}")


class TinySeparator(Separator):
    """demucs.api.Separator with the small model in place of a downloaded one, and no random shift."""

    def __init__(self, model):
        self._tiny = model
        super().__init__(model="tiny", shifts=0, device="cpu")

    def _load_model(self):
        self._model = self._tiny
        self._audio_channels = self._model.audio_channels
        self._samplerate = self._model.samplerate


def pipeline(model):
    PIPELINE.mkdir(parents=True, exist_ok=True)
    cases: dict = {}

    # sphn keeps every decoded sample of an MP3: no gapless trimming.
    data, sr = sphn.read(str(FIXTURES / "gapless.mp3"))
    save_to(PIPELINE, "gapless.sphn", torch.from_numpy(data), cases)
    cases["gapless.sphn.rate"] = int(sr)

    x = signal(4801, 11)[0]
    save_to(PIPELINE, "resample.input", x, cases)
    for old, new in RESAMPLE_RATES:
        save_to(PIPELINE, f"resample.{old}.{new}", resample_frac(x, old, new), cases)

    # A short 48 kHz mono song, so the separation resamples and repeats the channel.
    tone = signal(38400, 13)[0].numpy() * 0.6
    sf.write(str(PIPELINE / "tone48k.wav"), tone, 48000)

    separator = TinySeparator(model)
    for song in (FIXTURES / "gapless.mp3", PIPELINE / "tone48k.wav"):
        with torch.no_grad():
            _, outputs = separator.separate_audio_file(str(song))
        # Saved as upstream's separate_stems saves them.
        for stem_name, tensor in outputs.items():
            audio_np = tensor.cpu().numpy()
            if audio_np.ndim > 1:
                audio_np = audio_np.T
            sf.write(str(PIPELINE / f"{song.stem}.{stem_name}.wav"), audio_np, separator.samplerate)
    (PIPELINE / "cases.json").write_text(json.dumps(cases, indent=1) + "\n", newline="")


def save_to(folder: Path, name: str, tensor: torch.Tensor, cases: dict):
    array = tensor.detach().float().contiguous().numpy()
    array.tofile(folder / f"{name}.bin")
    cases[name] = list(array.shape)


if __name__ == "__main__":
    main()
