"""Fixtures for the Whisper port, from openai-whisper itself.

Writes tests/XLightsMcp.Audio.Tests/Fixtures/whisper/:
  tiny.safetensors    a small randomly initialised Whisper, saved under Hugging Face's tensor names as
                      openai/whisper-base is, so the port loads it the way it loads the real model
  audio.f32           4 s of test audio at 16 kHz
  mel.f32             log_mel_spectrogram(audio, padding=16000) (80 x frames)
  encoder.f32         the tiny encoder's output for the first window of log_mel_spectrogram(audio, padding=480000)
  logits.f32          the tiny decoder's logits for cases.json's tokens over that output
  mel_filters80.f32   whisper's bundled mel filters (80 x 201)
  cases.json          shapes, the decoder tokens, and tokenizer cases from the real multilingual tokenizer

Run with:
  uv run --no-project --python 3.13 --with "openai-whisper==20250625" --with "torch==2.15.0" --with numpy \
      --with safetensors python tools/whisper_oracle.py
"""
import json
import os
from pathlib import Path

import numpy as np
import torch
from safetensors.torch import save_file

import whisper
from whisper.audio import N_FRAMES, N_SAMPLES, log_mel_spectrogram, pad_or_trim
from whisper.model import ModelDimensions, Whisper
from whisper.tokenizer import get_tokenizer

out = Path(__file__).resolve().parent.parent / "tests" / "XLightsMcp.Audio.Tests" / "Fixtures" / "whisper"
out.mkdir(parents=True, exist_ok=True)


def save(name, array):
    np.ascontiguousarray(array, dtype="<f4").tofile(out / name)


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


# --- The tiny model -------------------------------------------------------------------------------------------
torch.manual_seed(20250625)
dims = ModelDimensions(n_mels=80, n_audio_ctx=1500, n_audio_state=64, n_audio_head=4, n_audio_layer=2,
                       n_vocab=512, n_text_ctx=64, n_text_state=64, n_text_head=4, n_text_layer=2)
model = Whisper(dims).eval()
with torch.no_grad():
    model.decoder.positional_embedding.normal_(0, 0.02)  # left uninitialised by the constructor
    model.decoder.token_embedding.weight.mul_(0.1)
    for name, p in model.named_parameters():
        if name.endswith("bias") and p.dim() == 1:
            p.uniform_(-0.1, 0.1)  # LayerNorm and Linear biases start at zero; make them count
state = {hf_name(k): v.contiguous() for k, v in model.state_dict().items() if k != "decoder.mask"}
save_file(state, str(out / "tiny.safetensors"), metadata={"format": "pt"})

# --- Audio and the log-mel spectrogram ---------------------------------------------------------------------------
rng = np.random.default_rng(16000)
t = np.arange(4 * 16000) / 16000
audio = (0.3 * np.sin(2 * np.pi * (200 + 300 * t) * t) + 0.2 * np.sin(2 * np.pi * 1500 * t) * (t > 1.5)
         + 0.05 * rng.standard_normal(t.size)).astype(np.float32)
save("audio.f32", audio)
mel_short = log_mel_spectrogram(torch.from_numpy(audio), 80, padding=16000)
save("mel.f32", mel_short.numpy())
mel = log_mel_spectrogram(torch.from_numpy(audio), 80, padding=N_SAMPLES)
window = pad_or_trim(mel[:, 0:N_FRAMES], N_FRAMES)
with torch.no_grad():
    features = model.encoder(window[None])
save("encoder.f32", features[0].numpy())

tokens = [int(x) for x in torch.randint(0, dims.n_vocab, (12,), generator=torch.Generator().manual_seed(7))]
with torch.no_grad():
    logits = model.decoder(torch.tensor([tokens]), features)[0]
save("logits.f32", logits.numpy())

with np.load(os.path.join(os.path.dirname(whisper.__file__), "assets", "mel_filters.npz")) as f:
    save("mel_filters80.f32", f["mel_80"])

# --- The real tokenizer -------------------------------------------------------------------------------------------
tok = get_tokenizer(True, num_languages=99, language="en", task="transcribe")
texts = [" I'm working in the lab late one night", "Hello, world!", " naïve café résumé", "♪ la la la ♪",
         "   spaces  and\ttabs\n", "1234567 3.14", "it's they're we've I'll he'd", " (SPEAKING) [MUSIC] <<>>",
         " Lots you missed, La ponte...", "日本語のテキスト", " ♩♪♫♬♭♮♯", ""]
encode_cases = [{"text": s, "tokens": tok.encode(s)} for s in texts]

# Decoding pieces of multi-byte characters: tiktoken replaces invalid UTF-8.
music = tok.encode(" ♪♪ é 日本")
decode_cases = [{"tokens": music[:i], "text": tok.decode(music[:i])} for i in range(len(music) + 1)]
decode_cases.append({"tokens": [tok.timestamp_begin + 54, 314, 1101, tok.timestamp_begin + 100, tok.eot],
                     "text": tok.decode([tok.timestamp_begin + 54, 314, 1101, tok.timestamp_begin + 100, tok.eot]),
                     "with_timestamps": tok.decode_with_timestamps([tok.timestamp_begin + 54, 314, 1101, tok.timestamp_begin + 100, tok.eot])})

json.dump({
    "dims": {"audio_state": 64, "audio_heads": 4, "audio_layers": 2, "text_state": 64, "text_heads": 4, "text_layers": 2,
             "vocab": dims.n_vocab, "text_context": dims.n_text_ctx},
    "audio_samples": int(audio.size), "mel_frames": int(mel_short.shape[1]),
    "decoder_tokens": tokens,
    "tokenizer": {
        "count": tok.encoding.n_vocab, "eot": tok.eot, "sot": tok.sot, "translate": tok.translate,
        "transcribe": tok.transcribe, "sot_lm": tok.sot_lm, "sot_prev": tok.sot_prev, "no_speech": tok.no_speech,
        "no_timestamps": tok.no_timestamps, "timestamp_begin": tok.timestamp_begin,
        "sot_sequence": list(tok.sot_sequence), "non_speech_tokens": list(tok.non_speech_tokens),
        "encode": encode_cases, "decode": decode_cases,
        "last_timestamp": tok.decode_with_timestamps([tok.encoding.n_vocab - 1]),
    },
}, open(out / "cases.json", "w", encoding="utf-8"), ensure_ascii=False, indent=1)
print("wrote", out)
