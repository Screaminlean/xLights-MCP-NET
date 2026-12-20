"""Generate upstream sequencer reference output for the .NET port's tests.

Run from the repo root (uv fetches the same librosa the upstream server locks on Windows):

    uv run --no-project --with "librosa==1.0.0" --with pydantic --with pydantic-settings python tools/sequence_oracle.py

Runs upstream's own sequencer (reference_material/xlights-mcp-server) on a synthetic song analysis and two
synthetic shows, without stems and with two synthetic stem analyses. Its effect choices are seeded from the CRC-32
of song and model names, so they are reproducible.

Writes tests/XLightsMcp.Audio.Tests/Fixtures/sequence/: analysis.json, a show folder per show, and for each case
the .xsq upstream wrote and the tool result (without its temporary output_path).
"""

from __future__ import annotations

import json
import shutil
import sys
import tempfile
from pathlib import Path

REPO = Path(__file__).resolve().parent.parent
sys.path.insert(0, str(REPO / "reference_material" / "xlights-mcp-server" / "src"))
from xlights_mcp.audio.analyzer import SongAnalysis, StemAnalysis, StemOnsets  # noqa: E402
from xlights_mcp.audio.beats import BeatMap  # noqa: E402
from xlights_mcp.audio.structure import SongSection  # noqa: E402
from xlights_mcp.sequencer import engine  # noqa: E402
from xlights_mcp.xlights.show import load_show_config  # noqa: E402

OUT = REPO / "tests" / "XLightsMcp.Audio.Tests" / "Fixtures" / "sequence"
SONG = Path("Jingle Test.mp3")

# Every section type, high and low energy, a section with fewer than two downbeats, and one above 0.85.
SECTIONS = [
    ("intro", 0.0, 4.0, 0.30),
    ("verse", 4.0, 10.0, 0.50),
    ("chorus", 10.0, 16.0, 0.90),
    ("verse", 16.0, 17.0, 0.60),
    ("bridge", 17.0, 22.0, 0.70),
    ("transition", 22.0, 23.0, 0.50),
    ("chorus", 23.0, 27.0, 0.70),
    ("unknown", 27.0, 28.5, 0.40),
    ("outro", 28.5, 30.0, 0.20),
]

MODELS = """
<model name="Arch 1" DisplayAs="Arches" parm1="1" parm2="50"/>
<model name="Arch 2" DisplayAs="Arches" parm1="1" parm2="50"/>
<model name="Arch 3" DisplayAs="Arches" parm1="1" parm2="50"/>
<model name="Cane-1" DisplayAs="Single Line" parm1="1" parm2="30"/>
<model name="Cane-2" DisplayAs="Custom" PixelCount="30"/>
<model name="Mega Tree" DisplayAs="Tree 360" parm1="16" parm2="50"/>
<model name="Window 1" DisplayAs="Window Frame" PixelCount="80"/>
<model name="Roof" DisplayAs="Poly Line" PolyStrings="1" NodesPerString="200"/>
<model name="Snowman" DisplayAs="Custom" PixelCount="120"><faceInfo Name="Snowman Face"/></model>
<model name="Flake &amp; &lt;Star&gt; &quot;1&quot;" DisplayAs="Custom" PixelCount="60"/>
<model name="Flake &amp; &lt;Star&gt; &quot;2&quot;" DisplayAs="Custom" PixelCount="60"/>
<model name="\u00dcber Spinner" DisplayAs="Spinner" PixelCount="60"/>
"""

SHOWS = {
    # Groups from xLights: a repeated name, a group of only singing models, and a tie between categories.
    "groups": f"""<xrgb><models>{MODELS}</models><modelGroups>
<modelGroup name="Arches" models="Arch 1,Arch 2,Arch 3"/>
<modelGroup name="Singers" models="Snowman,Missing"/>
<modelGroup name="Mixed" models="Snowman,Mega Tree,Roof,Window 1"/>
<modelGroup name="Tie" models="Cane-1,Cane-2"/>
<modelGroup name="Arches" models="Arch 2,Arch 3"/>
</modelGroups></xrgb>""",
    # No groups: models are grouped by name prefix.
    "prefix": f"<xrgb><models>{MODELS}</models></xrgb>",
}

# (show, theme, stem analysis): None runs without stems, as when separation is off or fails.
CASES = [
    ("groups", None, None),
    ("groups", "Spooky Halloween", None),
    ("prefix", None, None),
    ("groups", None, "stems"),
    ("prefix", "Spooky Halloween", "stems-partial"),
]

# The dominant stem wanted in each section (by start time). "tie" gives drums and bass the same energy, which
# upstream resolves to the first in the analysis (drums); "silent" leaves every stem at zero, so "other" wins.
DOMINANT = {0.0: "vocals", 4.0: "drums", 10.0: "drums", 16.0: "bass", 17.0: "vocals", 22.0: "other",
            23.0: "tie", 27.0: "silent", 28.5: "bass"}


def make_stems(partial: bool) -> StemAnalysis:
    """Energy every 50 ms shaped so each section has the dominant stem above, and onsets on a few grids.

    The partial analysis has no drums stem (accents fall back to the beat grid) and an "other" stem with no
    onsets (no Instruments timing track).
    """
    times = [round(i * 0.05, 6) for i in range(600)]
    starts = sorted(DOMINANT)

    def energy(name: str) -> list[float]:
        values = []
        for i, t in enumerate(times):
            start = max(s for s in starts if s <= t)
            want = DOMINANT[start]
            if want == "silent":
                values.append(0.0)
                continue
            wobble = 0.05 * ((i * 7919 + len(name) * 104729) % 97) / 97
            if want == "tie" and name in ("drums", "bass"):
                values.append(0.8 + 0.05 * (i % 13) / 13)
            elif name == want:
                values.append(0.7 + wobble)
            else:
                values.append(0.2 + wobble)
        return values

    def onsets(step: float, offset: float) -> list[float]:
        return [round(offset + step * i + 0.013 * (i % 3), 6) for i in range(int((29.9 - offset) / step))]

    grids = {"drums": (0.25, 0.1), "bass": (0.5, 0.2), "other": (0.75, 0.33), "vocals": (1.0, 0.4)}
    stems = {}
    for name in ("drums", "bass", "other", "vocals"):
        if partial and name == "drums":
            continue
        e = energy(name)
        onset_times = [] if partial and name == "other" else onsets(*grids[name])
        stems[name] = StemOnsets(name=name, onset_times=onset_times, energy=e, energy_times=times,
                                 mean_energy=sum(e) / len(e))
    return StemAnalysis(available=True, stems=stems)


def make_analysis(stems: StemAnalysis | None = None) -> tuple[SongAnalysis, dict]:
    tempo = 128.0
    beats = [round(0.3 + i * 60 / tempo, 6) for i in range(int((30.0 - 0.3) * tempo / 60) + 1)]
    downbeats = beats[::4]
    data = {
        "duration_seconds": 30.0,
        "tempo": tempo,
        "beat_times": beats,
        "downbeat_times": downbeats,
        "sections": [{"label": l, "start_time": s, "end_time": e, "energy_level": en} for l, s, e, en in SECTIONS],
    }
    analysis = SongAnalysis.model_construct(
        duration_seconds=data["duration_seconds"],
        beats=BeatMap.model_construct(tempo=tempo, beat_times=beats, downbeat_times=downbeats),
        sections=[SongSection.model_construct(**s) for s in data["sections"]],
        stem_analysis=stems or StemAnalysis(),
    )
    return analysis, data


def main() -> None:
    if OUT.exists():
        shutil.rmtree(OUT)
    OUT.mkdir(parents=True)
    analysis, data = make_analysis()
    stem_analyses = {"stems": make_stems(False), "stems-partial": make_stems(True)}
    data["stem_analyses"] = {k: v.model_dump() for k, v in stem_analyses.items()}
    (OUT / "analysis.json").write_text(json.dumps(data, indent=1), encoding="utf-8")

    for name, xml in SHOWS.items():
        (OUT / name).mkdir()
        (OUT / name / "xlights_rgbeffects.xml").write_text(xml, encoding="utf-8")

    results = {}
    for show, theme, stems in CASES:
        case = f"{show}-{theme or 'default'}".replace(" ", "_").lower() + (f"-{stems}" if stems else "")
        case_analysis = make_analysis(stem_analyses[stems])[0] if stems else analysis
        with tempfile.TemporaryDirectory() as tmp:
            shutil.copy(OUT / show / "xlights_rgbeffects.xml", tmp)
            config = load_show_config(Path(tmp))
            result = engine._generate_auto(case_analysis, config, SONG, None, theme)
            shutil.copy(result.pop("output_path"), OUT / f"{case}.xsq")
        results[case] = result
    results["guided"] = engine._generate_guided_preview(analysis, load_show_config(OUT / "groups"))
    (OUT / "results.json").write_text(json.dumps(results, indent=1, ensure_ascii=False), encoding="utf-8")
    print(f"Wrote {OUT}")


if __name__ == "__main__":
    main()
