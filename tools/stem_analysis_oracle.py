"""Generate upstream's stem analysis output for the .NET port's tests.

Run from the repo root:

    uv run --no-project --with "librosa==1.0.0" --with pydantic --with pydantic-settings python tools/stem_analysis_oracle.py

Runs upstream's own analyze_stems (reference_material/xlights-mcp-server) on fixture audio standing in for separated
stems: rhythm.wav (22,050 Hz mono) as drums, and two 44.1 kHz stereo stems that tools/demucs_oracle.py saved. The
vocals path does not exist, so that stem is skipped.

Writes tests/XLightsMcp.Audio.Tests/Fixtures/stem_analysis.librosa.json, with the stem paths relative to Fixtures.
"""

from __future__ import annotations

import json
import sys
from pathlib import Path

REPO = Path(__file__).resolve().parent.parent
sys.path.insert(0, str(REPO / "reference_material" / "xlights-mcp-server" / "src"))
from xlights_mcp.audio.analyzer import analyze_stems  # noqa: E402
from xlights_mcp.audio.separator import StemPaths  # noqa: E402

FIXTURES = REPO / "tests" / "XLightsMcp.Audio.Tests" / "Fixtures"
STEMS = {
    "drums": "rhythm.wav",
    "bass": "separation/pipeline/tone48k.bass.wav",
    "other": "separation/pipeline/gapless.other.wav",
    "vocals": "separation/pipeline/missing.vocals.wav",
}


def main() -> None:
    paths = StemPaths(available=True, **{name: str(FIXTURES / rel) for name, rel in STEMS.items()})
    result = analyze_stems(paths, sr=22050)
    out = FIXTURES / "stem_analysis.librosa.json"
    out.write_text(json.dumps({"stems": STEMS, "analysis": result.model_dump()}, separators=(",", ":")), newline="")
    print(f"Wrote {out}")


if __name__ == "__main__":
    main()
