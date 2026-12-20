"""Fixtures for the port of Whisper's transcribe loop and word timings, from openai-whisper itself.

Writes tests/XLightsMcp.Audio.Tests/Fixtures/whisper/:
  tiny51k.safetensors  a small random Whisper with the real 51865-token vocabulary, in float16 and under Hugging
                       Face's tensor names, so it runs through the real tokenizer and timestamp rules
  transcribe.json      zlib.compress sizes, round(x, 2), median_filter, dtw_cpu, split_to_word_tokens, and the
                       tiny model's transcribe(word_timestamps=True, language="en", temperature=0) of a test signal

Run from the repository root:
  uv run --no-project --python 3.13 --with "openai-whisper==20250625" --with "torch==2.15.0" --with numpy \
      --with safetensors python tools/whisper_transcribe_oracle.py
"""
import json
import random
import zlib
from pathlib import Path

import numpy as np
import torch
from safetensors.torch import save_file

from whisper.model import ModelDimensions, Whisper
from whisper.timing import dtw_cpu, median_filter
from whisper.tokenizer import get_tokenizer

out = Path(__file__).resolve().parent.parent / "tests" / "XLightsMcp.Audio.Tests" / "Fixtures" / "whisper"


def hf_name(k):
    """openai-whisper's state_dict names to transformers' WhisperForConditionalGeneration names."""
    fixed = {
        "encoder.conv1.weight": "model.encoder.conv1.weight", "encoder.conv1.bias": "model.encoder.conv1.bias",
        "encoder.conv2.weight": "model.encoder.conv2.weight", "encoder.conv2.bias": "model.encoder.conv2.bias",
        "encoder.ln_post.weight": "model.encoder.layer_norm.weight", "encoder.ln_post.bias": "model.encoder.layer_norm.bias",
        "encoder.positional_embedding": "model.encoder.embed_positions.weight",
        "decoder.token_embedding.weight": "model.decoder.embed_tokens.weight",
        "decoder.positional_embedding": "model.decoder.embed_positions.weight",
        "decoder.ln.weight": "model.decoder.layer_norm.weight", "decoder.ln.bias": "model.decoder.layer_norm.bias",
    }
    if k in fixed:
        return fixed[k]
    k = k.replace("encoder.blocks.", "model.encoder.layers.").replace("decoder.blocks.", "model.decoder.layers.")
    for a, b in [(".cross_attn.query", ".encoder_attn.q_proj"), (".cross_attn.key", ".encoder_attn.k_proj"),
                 (".cross_attn.value", ".encoder_attn.v_proj"), (".cross_attn.out", ".encoder_attn.out_proj"),
                 (".cross_attn_ln", ".encoder_attn_layer_norm"),
                 (".attn.query", ".self_attn.q_proj"), (".attn.key", ".self_attn.k_proj"),
                 (".attn.value", ".self_attn.v_proj"), (".attn.out", ".self_attn.out_proj"),
                 (".attn_ln", ".self_attn_layer_norm"),
                 (".mlp.0", ".fc1"), (".mlp.2", ".fc2"), (".mlp_ln", ".final_layer_norm")]:
        k = k.replace(a, b)
    return k


def floats(t):
    return [float(x) for x in np.asarray(t, dtype=np.float64).ravel()]


# --- zlib.compress sizes -------------------------------------------------------------------------------------------
rnd = random.Random(2400)
words = ("the monster mash it was a graveyard smash i was working in the lab late one night when my eyes beheld "
         "an eerie sight oh la yeah").split()
zlib_texts = ["", "a", "ab", "abc", "aaaa", " Thank you.", " ♪ ♪ ♪", "naïve café 日本語"]
for n in range(300):
    k = rnd.randint(1, 120)
    if n % 3 == 0:
        t = " ".join(rnd.choice(words) for _ in range(k))
    elif n % 3 == 1:
        t = (" ".join(rnd.choice(words) for _ in range(rnd.randint(1, 6))) + " ") * rnd.randint(1, 30)
    else:
        t = " ".join(rnd.choice(words).capitalize() + rnd.choice(["", ",", ".", "!", "?"]) for _ in range(k))
    zlib_texts.append(t.strip())
zlib_cases = [{"text": t, "length": len(zlib.compress(t.encode()))} for t in zlib_texts]


# Large inputs, made the same way by the test: text long enough to slide the 32 KB window, and noise for stored blocks.
def lcg_bytes(n, x=12345):
    b = bytearray()
    for _ in range(n):
        x = (x * 1103515245 + 12345) % 2**31
        b.append((x >> 16) & 0xFF)
    return bytes(b)


def word_text(n):
    return " ".join(words[(i * i * 7 + i * 3) % len(words)] for i in range(n)).encode()


zlib_large = {"lcg_70000": len(zlib.compress(lcg_bytes(70000))), "words_30000": len(zlib.compress(word_text(30000)))}

# --- round(x, 2) ------------------------------------------------------------------------------------------------------
round_inputs = [2.675, 0.125, 0.135, 1.005, 0.285, 0.015, 47.955, 164.805, 1e-9, 123456.785, 0.5, 0.0, 29.98]
round_inputs += [round(rnd.uniform(0, 300) / 0.02) * 0.02 + rnd.choice([0, 0.005, 0.01, 0.015]) for _ in range(200)]
round_inputs += [rnd.randint(0, 15000) * 160 / 16000 + rnd.randint(0, 1500) / 50 for _ in range(200)]
round_cases = [[repr(x), repr(round(x, 2))] for x in round_inputs]

# --- median_filter and dtw_cpu -----------------------------------------------------------------------------------------
g = torch.Generator().manual_seed(7)
medfilt_cases = []
for shape in [(2, 3, 20), (1, 4, 7), (2, 2, 3), (1, 5, 1)]:
    x = torch.randn(shape, generator=g)
    medfilt_cases.append({"shape": list(shape), "x": floats(x), "y": floats(median_filter(x, 7))})

dtw_cases = []
for n, m in [(6, 15), (1, 9), (9, 4), (12, 40)]:
    x = torch.randn((n, m), generator=g).double().numpy()
    text_indices, time_indices = dtw_cpu(x)
    dtw_cases.append({"n": n, "m": m, "x": floats(x), "text": [int(i) for i in text_indices],
                      "time": [int(i) for i in time_indices]})

# --- split_to_word_tokens ----------------------------------------------------------------------------------------------
tok = get_tokenizer(True, num_languages=99, language="en", task="transcribe")
split_cases = []
for text in [" I was working in the lab, late one night.", " It's a graveyard smash!", " ♪ naïve café 日本 ♪",
             " (laughs) \"Hello\" - it's...", " Wait... what?!"]:
    tokens = tok.encode(text) + [tok.eot]
    ws, wts = tok.split_to_word_tokens(tokens)
    split_cases.append({"tokens": tokens, "words": ws, "word_tokens": wts})

# --- A tiny model's transcription ----------------------------------------------------------------------------------
torch.manual_seed(1)
dims = ModelDimensions(n_mels=80, n_audio_ctx=1500, n_audio_state=16, n_audio_head=2, n_audio_layer=2,
                       n_vocab=51865, n_text_ctx=448, n_text_state=16, n_text_head=2, n_text_layer=2)
model = Whisper(dims).eval()
with torch.no_grad():
    model.decoder.positional_embedding.normal_(0, 0.5)  # left uninitialised by the constructor
    for name, p in model.named_parameters():
        if name.endswith("bias") and p.dim() == 1:
            p.uniform_(-0.1, 0.1)  # LayerNorm and Linear biases start at zero; make them count
    model.decoder.token_embedding.weight[tok.timestamp_begin:] *= 3  # so the model gives timestamps often
    for v in model.state_dict().values():
        v.copy_(v.half().float())  # the values the float16 file holds
state = {hf_name(k): v.half().contiguous() for k, v in model.state_dict().items() if k != "decoder.mask"}
save_file(state, str(out / "tiny51k.safetensors"), metadata={"format": "pt"})

# The signal: tests/.../whisper/audio.f32 (from whisper_oracle.py) repeated at these gains, 48 seconds in all.
gains = [1, 0.5, 0, 0.25, 1, 0.75, 0, 0, 1, 0.5, 1.5, 0.25]
clip = np.fromfile(out / "audio.f32", dtype=np.float32)
audio = np.concatenate([clip * np.float32(gain) for gain in gains])
result = model.transcribe(audio, word_timestamps=True, language="en", fp16=False, temperature=0.0)
segments = [{"seek": s["seek"], "start": s["start"], "end": s["end"], "text": s["text"], "tokens": s["tokens"],
             "temperature": s["temperature"], "avg_logprob": s["avg_logprob"],
             "compression_ratio": s["compression_ratio"], "no_speech_prob": s["no_speech_prob"],
             "words": [[w["word"], w["start"], w["end"]] for w in s["words"]]} for s in result["segments"]]
alignment_heads = [[int(l), int(h)] for l, h in model.alignment_heads.indices().T.tolist()]

json.dump({
    "zlib": zlib_cases, "zlib_large": zlib_large, "round": round_cases, "median_filter": medfilt_cases,
    "dtw": dtw_cases, "split": split_cases,
    "transcribe": {"gains": gains, "alignment_heads": alignment_heads, "text": result["text"], "segments": segments},
}, open(out / "transcribe.json", "w", encoding="utf-8"), ensure_ascii=False, indent=0)
print("wrote", out)
