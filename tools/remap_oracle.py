"""Generate upstream importer and matcher reference output for the .NET port's remap tests.

Run from the repo root, with the Python server in reference_material/xlights-mcp-server:

    uv run --no-project --python 3.13 --with "lxml==6.1.3" --with "pydantic==2.14.3" python tools/remap_oracle.py [importer] [matcher] [generator]

With no section named, all are made. The importer's zips get new timestamps each time, so leave it out unless its
cases change.

Builds sequences and zip packages in tests/XLightsMcp.Audio.Tests/Fixtures/remap/importer/inputs, runs upstream's
import_package on each against a fresh show folder, and writes importer.json: the result or the error, and the files
left in the show folder. Paths are written with <SHOW>, <ROOT> and <DRIVE> in place of the temporary folders.

Then builds sequences for the generator, runs generate_remapped_sequence on each with given mappings, unmatched models
and show folder files, and generator.json gets the file written (bytes as text, the show folder as <SHOW>), the missing
media and warnings, or the error, and the files left in the show folder.

Then builds random (seeded) and hand-made matching cases: the imported sequence's models with optional package metadata
and effect counts, the user's models and groups, a threshold and overrides. Each runs through upstream's
build_candidates_from_import, build_candidates_from_user_show and match_models, and matcher.json gets the report.
"""

from __future__ import annotations

import json
import shutil
import struct
import sys
import tempfile
import zipfile
import zlib
from pathlib import Path

REPO = Path(__file__).resolve().parent.parent
sys.path.insert(0, str(REPO / "reference_material" / "xlights-mcp-server" / "src"))
import random  # noqa: E402
import re  # noqa: E402

from xlights_mcp.remapper.generator import generate_remapped_sequence  # noqa: E402
from xlights_mcp.remapper.importer import import_package, parse_xsq  # noqa: E402
from xlights_mcp.remapper.matcher import (  # noqa: E402
    build_candidates_from_import,
    build_candidates_from_user_show,
    match_models,
)
from xlights_mcp.remapper.models import (  # noqa: E402
    ImportedModelMeta,
    MappingReport,
    ModelMapping,
    UnmatchedModel,
)
from xlights_mcp.xlights.models import LightModel, ModelGroup  # noqa: E402

FIXTURES = REPO / "tests" / "XLightsMcp.Audio.Tests" / "Fixtures" / "remap"
OUT = FIXTURES / "importer"
INPUTS = OUT / "inputs"

SEQUENCE = """<?xml version="1.0" encoding="UTF-8"?>
<xsequence BaseChannel="0" ChanCtrlBasic="0" ChanCtrlColor="0" FixedPointTiming="1" ModelBlending="true">
  <head>
    <version>2026.21</version>
    <author>Someone</author>
    <song>  Jingle <![CDATA[Bells & Co]]> <!-- note --> Rock </song>
    <artist> Bobby </artist>
    <mediaFile>Audio/jingle.mp3</mediaFile>
    <sequenceDuration>{duration}</sequenceDuration>
  </head>
  <ColorPalettes>
    <ColorPalette>C_BUTTON_Palette1=#FF0000</ColorPalette>
    <!-- a comment counts too -->
    <ColorPalette>C_BUTTON_Palette1=#00FF00</ColorPalette>
  </ColorPalettes>
  <EffectDB>
    <Effect>E_SLIDER_Speed=10</Effect>
    <?xlights something?>
  </EffectDB>
  <DisplayElements>
    <Element collapsed="0" type="timing" name="Beats" visible="1"/>
    <Element collapsed="0" type="model" name="Arch 1" visible="1"/>
  </DisplayElements>
  <ElementEffects>
    <Element type="timing" name="Beats">
      <EffectLayer><Effect label="1" startTime="0" endTime="500"/></EffectLayer>
    </Element>
    <Element type="timing" name="Beats"/>
    <Element type="timing" name="Lyrics"/>
    <Element type="model" name="Arch 1">
      <EffectLayer>
        <Effect ref="0" name="On" startTime="0" endTime="1000" palette="0"/>
        <Effect ref="0" name="On" startTime="1000" endTime="2000" palette="1"/>
      </EffectLayer>
      <EffectLayer><Effect ref="0" name="Bars" startTime="0" endTime="500" palette="0"/></EffectLayer>
      <SubModelEffectLayer name="Inner"><Effect ref="0" name="On" startTime="0" endTime="9" palette="0"/></SubModelEffectLayer>
    </Element>
    <Element type="model" name="Mega Tree"/>
    <Element type="model" name="Arch 1"><EffectLayer><Effect ref="0" name="On" startTime="5" endTime="6"/></EffectLayer></Element>
    <Element type="model" name=""><EffectLayer><Effect ref="0" name="On" startTime="5" endTime="6"/></EffectLayer></Element>
    <Element type="model" name=" "/>
    <Element type="other" name="Ignored"/>
  </ElementEffects>
</xsequence>
"""

RGBEFFECTS = """<?xml version="1.0" encoding="UTF-8"?>
<xrgb>
  <models>
    <model name="Arch 1" DisplayAs="Arches" NumArches="1" NodesPerArch="50"/>
    <model name="Singer" DisplayAs="Custom" CustomModelCompressed="1,0,0;40,2,3">
      <faceInfo Name="Default"/><faceInfo Name=""/><faceInfo Name="Alt"/>
      <subModel name="Mouth"/>
    </model>
    <model DisplayAs="Tree" parm1="16" parm2="50"/>
    <!-- comment -->
    <modelGroup name="Nested Group" models="Arch 1"/>
    <model name="Window" DisplayAs="Window Frame" TopNodes="10" SideNodes="20" BottomNodes="10"/>
  </models>
  <modelGroups>
    <modelGroup name="Arches" models=" Arch 1, ,Arch 2 ,"/>
    <modelGroup models="Nameless"/>
  </modelGroups>
</xrgb>
"""

USER_RGBEFFECTS = '<xrgb><models><model name="Mine" DisplayAs="Star" PixelCount="9"/></models></xrgb>\n'


def sequence(duration: str = "62.5", song: str | None = None) -> str:
    text = SEQUENCE.replace("{duration}", duration)
    if song is not None:
        text = text.replace("Bobby", song)
    return text


def write_zip(path: Path, entries: list[tuple[str, bytes]]) -> None:
    with zipfile.ZipFile(path, "w", zipfile.ZIP_DEFLATED) as zf:
        for name, data in entries:
            if name.endswith("/"):
                zf.writestr(zipfile.ZipInfo(name), b"")
            else:
                zf.writestr(name, data)


def patch(path: Path, old: bytes, new: bytes, count: int | None = None) -> None:
    data = path.read_bytes()
    assert old in data, (path, old)
    assert count is None or data.count(old) == count, (path, old, data.count(old))
    path.write_bytes(data.replace(old, new))


def unicode_path_extra(raw_name: bytes, unicode_name: str) -> bytes:
    body = struct.pack("<BL", 1, zlib.crc32(raw_name)) + unicode_name.encode("utf-8")
    return struct.pack("<HH", 0x7075, len(body)) + body


def build_inputs() -> list[dict]:
    """Writes every input file and returns the cases: the input, and the files the show folder starts with."""
    shutil.rmtree(INPUTS, ignore_errors=True)
    INPUTS.mkdir(parents=True)
    seq = sequence().encode("utf-8")
    meta = RGBEFFECTS.encode("utf-8")
    cases: list[dict] = []
    base_show = {"xlights_rgbeffects.xml": USER_RGBEFFECTS, "Audio/existing.mp3": "mine"}

    def case(name: str, show: dict[str, str] | None = None) -> None:
        cases.append({"name": name, "input": name, "show": base_show if show is None else show})

    # --- plain sequences ---
    for name, text in [
        ("basic.xsq", sequence()),
        ("duration-nan.xsq", sequence("nan")),
        ("duration-text.xsq", sequence("abc")),
        ("duration-inf.xsq", sequence("1e400")),
        ("duration-negative.xsq", sequence(" -0.0015 ")),
        ("duration-underscore.xsq", sequence("1_000.5")),
        ("no-head.xsq", "<xsequence><ElementEffects><Element type='model' name='A'/></ElementEffects></xsequence>"),
        ("media-attribute.xsq", "<xsequence><head mediaFile=' attr.mp3 '><mediaFile></mediaFile><song/></head></xsequence>"),
        ("UPPER.XSQ", sequence()),
    ]:
        (INPUTS / name).write_text(text, encoding="utf-8")
        case(name)

    # --- packages ---
    write_zip(INPUTS / "package.zip", [
        ("Audio/", b""),
        ("Package/jingle.xsq", seq),
        ("Package/xlights_rgbeffects.xml", meta),
        ("Package/deeper/xlights_rgbeffects.xml", b"<xrgb><models><model name='Deep'/></models></xrgb>"),
        ("Audio/jingle.mp3", b"ID3 fake audio"),
        ("Audio/existing.mp3", b"theirs"),
        ("xlights_rgbeffects.xml", meta),
        ("Package/readme.txt", b"not allowed"),
        ("Package/Image.PNG", b"png"),
        ("Package/noext", b"x"),
        ("Package/archive.tar.gz", b"x"),
        ("__MACOSX/Package/._jingle.xsq", b"junk"),
        ("Package/._hidden.png", b"junk"),
        ("Package/.DS_Store", b"junk"),
        ("../Outside/escape.png", b"x"),
        ("/rooted.png", b"x"),
        ("C:/drive.png", b"x"),
        ("Package/dot.", b"x"),
        ("Package/.xsq", b"x"),
    ])
    case("package.zip")

    write_zip(INPUTS / "metadata-only-deep.zip", [
        ("a/b/xlights_rgbeffects.xml", b"<xrgb><models><model name='B'/></models></xrgb>"),
        ("z/xlights_rgbeffects.xml", b"<xrgb><models><model name='Z'/></models></xrgb>"),
        ("seq.xsq", seq),
    ])
    case("metadata-only-deep.zip")

    write_zip(INPUTS / "no-sequence.zip", [("Audio/a.mp3", b"x"), ("notes.txt", b"x")])
    case("no-sequence.zip")

    write_zip(INPUTS / "two-sequences.zip", [("one/A.xsq", seq), ("two/B.xsq", seq)])
    case("two-sequences.zip")

    write_zip(INPUTS / "existing-sequence.zip", [("Old.xsq", seq)])
    case("existing-sequence.zip", {**base_show, "Old.xsq": sequence(song="Already here")})

    # Names: code page 437 without the UTF-8 flag, the UTF-8 flag, Info-ZIP's Unicode Path field, and backslashes.
    raw_cp437 = b"Caf\x82.png"
    with zipfile.ZipFile(INPUTS / "names.zip", "w") as zf:
        zf.writestr("seq.xsq", seq)
        zf.writestr("CafQ.png", b"cp437")
        zf.writestr("Ünicode.mp3", b"utf8 flag")
        info = zipfile.ZipInfo("XnameX.mp4")
        info.extra = unicode_path_extra(b"XnameX.mp4", "Unicøde path.mp4")
        zf.writestr(info, b"unicode path field")
        zf.writestr("Audio\\back.mp3", b"backslash")
        info = zipfile.ZipInfo("Wrong.mp4")
        info.extra = unicode_path_extra(b"Other.mp4", "Ignored.mp4")  # CRC doesn't match the name: not used
        zf.writestr(info, b"x")
    patch(INPUTS / "names.zip", b"CafQ.png", raw_cp437, count=2)
    case("names.zip")

    # Damaged content: the CRC no longer matches.
    with zipfile.ZipFile(INPUTS / "bad-crc.zip", "w", zipfile.ZIP_STORED) as zf:
        zf.writestr("seq.xsq", seq)
        zf.writestr("bad.png", b"original content")
    patch(INPUTS / "bad-crc.zip", b"original content", b"tampered content", count=1)
    case("bad-crc.zip")

    # Sizes recorded in the central directory only (that is where both readers look).
    with zipfile.ZipFile(INPUTS / "oversized.zip", "w", zipfile.ZIP_STORED) as zf:
        zf.writestr("seq.xsq", seq)
        zf.writestr("big.mp4", b"0123456789")
    data = bytearray((INPUTS / "oversized.zip").read_bytes())
    cd = data.rfind(b"PK\x01\x02")
    assert data[cd + 46:cd + 53] == b"big.mp4"
    data[cd + 24:cd + 28] = struct.pack("<L", 600 * 1024 * 1024)
    (INPUTS / "oversized.zip").write_bytes(bytes(data))
    case("oversized.zip")

    with zipfile.ZipFile(INPUTS / "too-many.zip", "w") as zf:
        zf.writestr("seq.xsq", seq)
        for i in range(1000):
            zf.writestr(f"f/{i}.png", b"")
    case("too-many.zip")

    (INPUTS / "not-a-zip.zip").write_text("just text", encoding="utf-8")
    case("not-a-zip.zip")

    with zipfile.ZipFile(INPUTS / "bad-xml-metadata.zip", "w") as zf:
        zf.writestr("seq.xsq", seq)
        zf.writestr("xlights_rgbeffects.xml", "<xrgb><models><model name='x'></models></xrgb>")
    case("bad-xml-metadata.zip")

    (INPUTS / "unsupported.txt").write_text("x", encoding="utf-8")
    case("unsupported.txt")
    return cases


def run_case(case: dict, work: Path) -> dict:
    root = work / case["name"].replace(".", "_")
    show = root / "Show"
    for rel, text in case["show"].items():
        (show / rel).parent.mkdir(parents=True, exist_ok=True)
        (show / rel).write_text(text, encoding="utf-8", newline="")
    source = root / case["input"]
    shutil.copyfile(INPUTS / case["input"], source)

    show_resolved = str(show.resolve())
    root_resolved = str(root.resolve())

    def clean(value):
        if isinstance(value, str):
            return value.replace(show_resolved, "<SHOW>").replace(root_resolved, "<ROOT>").replace(show_resolved[:2], "<DRIVE>")
        if isinstance(value, list):
            return [clean(v) for v in value]
        if isinstance(value, dict):
            return {k: clean(v) for k, v in value.items()}
        return value

    out: dict = {"name": case["name"], "input": case["input"], "show": case["show"]}
    try:
        seq_data, _root, meta, assets = import_package(source, show)
        out["result"] = clean({
            "sequence": seq_data.model_dump(mode="json"),
            "metadata": None if meta is None else [m.model_dump(mode="json") for m in meta],
            "assets": [a.model_dump(mode="json") for a in assets],
        })
    except Exception as e:  # noqa: BLE001 - recorded for the test
        out["error"] = clean(str(e))
        out["error_type"] = type(e).__name__
    out["files_after"] = {
        str(p.relative_to(root)).replace("\\", "/"): p.stat().st_size
        for p in sorted(root.rglob("*")) if p.is_file() and p != source
    }
    return out

# --- matcher ---

WORDS = [
    "Mega", "Tree", "Arch", "Left", "Right", "Snowflake", "Candy", "Cane", "Star", "Window", "Matrix", "Spinner", "1",
    "2", "3", "12", "Big", "Small", "Bush", "Mini", "Flood", "Group", "All", "Singing", "Pumpkin", "Ghost", "Spot",
    "Light", "Net", "the", "ΣΙΓΜΑΣ", "Café", "tree_2", "Garage",
]
PIXELS = [0, 0, 8, 5, 17, 32, 50, 60, 70, 75, 80, 99, 100, 100, 150, 200, 320, 500, 1000]
TYPES = ["", "", "Arches", "arches", "Tree 360", "Custom", "Star", "Matrix", "Window Frame", "Single Line"]
FACES = [[], [], [], [], [], ["Default"], ["Default", "Alt"], ["Singing Face"]]


def random_name(rng: random.Random) -> str:
    words = [rng.choice(WORDS) for _ in range(rng.randint(1, 3))]
    words = [w.upper() if rng.random() < 0.1 else w.lower() if rng.random() < 0.15 else w for w in words]
    name = rng.choice([" ", " ", " ", "-", "_", "  ", ", "]).join(words)
    return ("  " + name if rng.random() < 0.1 else name) + (" " if rng.random() < 0.1 else "")


def random_case(rng: random.Random) -> dict:
    user_names = [random_name(rng) for _ in range(rng.randint(0, 9))]
    imported_names = [random_name(rng) for _ in range(rng.randint(0, 9))]
    # Shared and near-shared names, so every rule gets work.
    for name in rng.sample(user_names, min(len(user_names), rng.randint(0, 3))):
        imported_names.append(rng.choice([name, name.lower(), " " + name.upper() + " "]))
    rng.shuffle(imported_names)
    models = [
        {"name": n, "display_as": rng.choice(TYPES), "pixel_count": rng.choice(PIXELS), "face_definitions": rng.choice(FACES)}
        for n in user_names
    ]
    groups = [{"name": random_name(rng) + " Group", "members": []} for _ in range(rng.randint(0, 2))]
    meta = None
    if rng.random() < 0.6:
        meta = [
            {"name": n, "display_as": rng.choice(TYPES), "pixel_count": rng.choice(PIXELS),
             "face_definitions": rng.choice(FACES), "is_group": rng.random() < 0.1, "group_members": []}
            for n in imported_names if rng.random() < 0.8
        ]
    effects = {n: rng.choice([0, 1, 1, 2, 5, 5, 20]) for n in imported_names if rng.random() < 0.8}
    overrides = {}
    if rng.random() < 0.3:
        for _ in range(rng.randint(1, 2)):
            imp = rng.choice(imported_names + ["Nowhere"]) if imported_names else "Nowhere"
            usr = rng.choice([m["name"] for m in models] + ["Nobody"])
            overrides[rng.choice([imp, imp.upper(), " " + imp])] = rng.choice([usr, usr.lower()])
    return {
        "imported_names": list(dict.fromkeys(imported_names)),
        "imported_meta": meta,
        "effect_counts": effects,
        "user_models": models,
        "user_groups": groups,
        "threshold": rng.choice([0.7, 0.7, 0.7, 0.5, 0.9, 1.0, 0.0, 0.625]),
        "overrides": overrides,
    }


def handmade_cases() -> list[dict]:
    def case(imported, user, threshold=0.7, meta=None, effects=None, overrides=None):
        return {
            "imported_names": imported,
            "imported_meta": meta,
            "effect_counts": effects or {},
            "user_models": [{"name": n, "display_as": d, "pixel_count": p, "face_definitions": f} for n, d, p, f in user],
            "user_groups": [],
            "threshold": threshold,
            "overrides": overrides or {},
        }

    def meta(name, display_as, pixels):
        return {"name": name, "display_as": display_as, "pixel_count": pixels, "face_definitions": [],
                "is_group": False, "group_members": []}

    return [
        # Ratios that are exact ties when rounded: 5/8, 7/8, 17/32.
        case(["Prop A", "Prop B", "Prop C"], [("X", "Star", 8, []), ("Y", "Star", 8, []), ("Z", "Star", 32, [])], 0.5,
             [meta("Prop A", "Star", 5), meta("Prop B", "Star", 7), meta("Prop C", "Star", 17)]),
        case(["Star A", "Star B"], [("Star X", "", 8, []), ("Star Y", "", 32, [])], 0.5,
             [meta("Star A", "", 5), meta("Star B", "", 17)]),
        case(["Q", "R"], [("X", "", 8, []), ("Y", "", 32, [])], 0.5, [meta("Q", "", 7), meta("R", "", 17)]),
        # Singing models only match singing models; a single face becomes the target face.
        case(["Snowman", "Tree"], [("Snowman", "", 0, []), ("Singer", "", 0, ["Face 1"]), ("Tree", "", 0, ["Only"])],
             meta=[{"name": "Snowman", "display_as": "", "pixel_count": 0, "face_definitions": ["F"], "is_group": False,
                    "group_members": []}]),
        # Overrides: case and spaces ignored, missing names warned about, an override of an empty source.
        case(["Their Tree", "Empty"], [("My Tree", "", 0, []), ("Other", "", 0, [])],
             effects={"Empty": 0, "Their Tree": 3},
             overrides={" their TREE ": "my tree", "Empty": "Other", "Ghost": "Other", "Their Tree": "Nobody"}),
        # Threshold formatting in reasons.
        case(["Lonely"], [("X", "", 1000, [])], 0.705, [meta("Lonely", "", 10)]),
        case(["Lonely"], [("X", "", 1000, [])], 0.115, [meta("Lonely", "", 10)]),
    ]


def run_matcher_case(case: dict) -> dict:
    out = dict(case)
    try:
        imported = build_candidates_from_import(
            case["imported_names"],
            None if case["imported_meta"] is None else [ImportedModelMeta(**m) for m in case["imported_meta"]],
            case["effect_counts"],
        )
        user = build_candidates_from_user_show(
            [LightModel(**m) for m in case["user_models"]], [ModelGroup(**g) for g in case["user_groups"]]
        )
        report = match_models(imported, user, threshold=case["threshold"], overrides=case["overrides"] or None)
        out["report"] = report.model_dump(mode="json")
    except Exception as e:  # noqa: BLE001 - recorded for the test
        out["error"] = str(e)
    return out


def build_matcher_cases() -> list[dict]:
    rng = random.Random(20261219)
    cases = handmade_cases() + [random_case(rng) for _ in range(300)]
    results = [run_matcher_case(c) for c in cases]
    (FIXTURES / "matcher.json").write_text(json.dumps(results, indent=1, ensure_ascii=False) + "\n", encoding="utf-8")
    rules: dict[str, int] = {}
    for r in results:
        for m in r.get("report", {}).get("mappings", []):
            rules[m["rule"]] = rules.get(m["rule"], 0) + 1
    print(f"matcher: {len(results)} cases, {sum('error' in r for r in results)} errors, mappings by rule {rules}")
    return results


# --- generator ---

GEN_INPUTS = FIXTURES / "generator" / "inputs"

MINIFIED = (
    '<xsequence><head><song>Mini</song><mediaFile>C:\\Users\\x\\Music\\mini.mp3</mediaFile></head>'
    '<EffectDB><Effect>E_FILEPICKERCTRL_IFS=/a/b/shader.fs,E_SLIDER_X=1</Effect><Effect/><!--c FILEPICKERCTRL_X=/q/r.png-->'
    '<?pi FILEPICKERCTRL_Y=/q/s.png?></EffectDB>'
    '<DisplayElements><Element type="model" name="A"/><!--note--><Element type="model" name="B"/><?keep me?>'
    '<Element type="timing" name="B"/></DisplayElements>'
    '<ElementEffects><Element type="model" name="A"><EffectLayer><Effect ref="0"/></EffectLayer></Element>'
    '<Element type="model" name="B"><EffectLayer/></Element><Element type="timing" name="B"/></ElementEffects>'
    '<Deep>' + "<d>" * 70 + "<leaf/>" + "</d>" * 70 + '</Deep><Empty></Empty><Mixed>t<a><b/></a></Mixed></xsequence>'
)

ODD = """<!-- before the root --><!DOCTYPE xsequence [<!ENTITY who "Bob &amp; Co">]>
<xsequence a="caf\u00e9 &#10;&#9;&#13;&quot;&lt;&gt;&amp;'" b='x"y'>
  <head><song> \u017fequence </song><artist>&who;</artist><mediaFile></mediaFile></head>
  <ElementEffects>
    <Element type="model" name="Caf\u00e9"><EffectLayer><Effect ref="0">x &#13; y &gt; ]]&gt; <![CDATA[<raw>]]></Effect></EffectLayer></Element>
    <Element type="model" name="Gone"/>
    <Element type="model" name="Gone2"/></ElementEffects>
  <DisplayElements><Element type="model" name="Gone"/>
     <Element type="model" name="Caf\u00e9"/>
  </DisplayElements>
</xsequence>
<!-- after the root -->
"""

FACES = """<?xml version="1.0" encoding="UTF-8"?>
<xsequence>
  <head><song>Faces</song><mediaFile>song.mp3</mediaFile></head>
  <EffectDB>
    <Effect>E_CHOICE_Faces_FaceDefinition=Source Face,Name=Faces</Effect>
    <Effect>E_CHOICE_Faces_FaceDefinition=Target Face,Name=Faces</Effect>
    <Effect>Name=Bars,E_CHOICE_Faces_FaceDefinition</Effect>
    <Effect>E_CHOICE_Faces_FaceDefinition=A,E_CHOICE_Faces_FaceDefinition=B</Effect>
  </EffectDB>
  <DisplayElements><Element type="model" name="Imported Singer"/></DisplayElements>
  <ElementEffects>
    <Element type="model" name="Imported Singer">
      <EffectLayer><Effect ref="0"/><Effect ref=" 0 "/><Effect ref="1"/><Effect ref="2"/><Effect ref="x"/><Effect ref="-1"/><Effect ref="99"/><Effect ref="3"/></EffectLayer>
      <SubModelEffectLayer name="Mouth"><Effect ref="0"/></SubModelEffectLayer>
    </Element>
    <Element type="model" name="Second"><EffectLayer><Effect ref="0"/><Effect ref="3"/></EffectLayer></Element>
    <Element type="model" name="Other Model"><EffectLayer><Effect ref="0"/></EffectLayer></Element>
  </ElementEffects>
</xsequence>
"""

MEDIA = """<?xml version="1.0" encoding="UTF-8"?>
<xsequence>
  <head mediaFile="/attr/path/attr.mp3"><song>Media</song><mediaFile>  </mediaFile></head>
  <EffectDB>
    <Effect>E_FILEPICKERCTRL_Video_Filename=/Users/x/Videos/intro.mp4,E_SLIDER_Chase_Rotations=10</Effect>
    <Effect>E_0FILEPICKERCTRL_Video=C:\\Show\\Videos\\here.mp4,E_FILEPICKERCTRL_IFS=</Effect>
    <Effect>E_FILEPICKERCTRL_IFS=/a/b/,E_FILEPICKERCTRL_X= relative.png ,FILEPICKERCTRL_noequals</Effect>
    <Effect>E_FILEPICKERCTRL_IFS=/a/b/intro.mp4</Effect>
    <Effect>E_FILEPICKERCTRL_IFS=D:/elsewhere/C:drive.png,E_FILEPICKERCTRL_Z=/</Effect>
  </EffectDB>
</xsequence>
"""


def generator_cases() -> list[dict]:
    minimal = (FIXTURES / "upstream" / "minimal_sequence.xsq").read_text(encoding="utf-8")
    basic = (INPUTS / "basic.xsq").read_text(encoding="utf-8")

    def mapping(imported, user, face=None):
        return {"imported_name": imported, "user_name": user, "target_face_definition": face}

    def case(name, text, mappings=(), unmatched=(), show=None, base_name=None, fallback=None, folder="Show",
             title=None):
        if title is not None:
            text = re.sub("<song>.*?</song>", f"<song>{title}</song>", text, count=1)
        return {"name": name, "text": text, "mappings": list(mappings), "unmatched": list(unmatched),
                "show": show or {}, "base_name": base_name, "fallback": fallback, "folder": folder}

    return [
        case("minimal", minimal, [mapping("Mega Tree", "My Tree")], ["Arch Left", "Snowflake 1"]),
        case("basic", basic, [mapping("Arch 1", 'User & <Arch> "1"')], ["Mega Tree", " ", "Beats"],
             {"Audio/jingle.mp3": "x"}),
        case("minified", MINIFIED, [mapping("A", "Renamed A")], ["B"], {"shader.fs": "x"}),
        case("odd", ODD, [mapping("Caf\u00e9", "M\u00fcnchen")], ["Gone", "Gone2"], fallback="Odd Fallback"),
        case("faces", FACES,
             [mapping("Imported Singer", "My Singer", "Target Face"), mapping("Second", "Second", "Other Face")],
             show={"song.mp3": "x"}),
        case("media", MEDIA, show={"intro.mp4": "x", "relative.png": "x", "b": "x"}),
        case("generic-title", minimal, fallback="Imported Filename", title="Untitled"),
        case("casefold-title", minimal, fallback="Fallback", title="UNKNOWN"),
        case("empty-title", minimal, title="  "),
        case("given-base", minimal, base_name="Given"),
        case("numbering", minimal, title="Song", show={
            "Song (remapped 1).xsq": "x", "Song (remapped 3).xsq": "x", "song (remapped 9).xsq": "x",
            "Song (remapped \u0664).xsq": "x", "Song (remapped 5).xsq/inner.txt": "x", "Song (remapped 7).xsq.bak": "x",
            "Song (remapped 8) extra.xsq": "x", "Other (remapped 20).xsq": "x"}),
        case("glob-chars", minimal, title="Song [Live]", show={"Song [Live] (remapped 1).xsq": "x"}),
        case("glob-star", minimal, title="Best*", show={"Bestest (remapped 6).xsq": "x"}),
        case("colon-title", minimal, title="Star Wars: Live"),
        case("subfolder-title", minimal, title="AC/DC", show={"AC/DC (remapped 1).xsq": "x"}),
        case("missing-subfolder", minimal, title="Nope/DC"),
        case("parent-title", minimal, title="../Outside"),
        case("rooted-title", minimal, title="/Rooted"),
        case("bracket-folder", minimal, title="Song", folder="Show [x]", show={"Song (remapped 2).xsq": "x"}),
    ]


def run_generator_case(case: dict, work: Path) -> dict:
    root_dir = work / case["name"]
    show = root_dir / case["folder"]
    show.mkdir(parents=True)
    for rel, text in case["show"].items():
        (show / rel).parent.mkdir(parents=True, exist_ok=True)
        (show / rel).write_text(text, encoding="utf-8", newline="")
    source = GEN_INPUTS / f"{case['name']}.xsq"
    source.write_bytes(case["text"].encode("utf-8"))
    out = {k: v for k, v in case.items() if k != "text"}
    show_text = str(show)

    def clean(value: str) -> str:
        # Error messages show the path as a repr, with backslashes doubled.
        return value.replace(show_text.replace("\\", "\\\\"), "<SHOW>").replace(show_text, "<SHOW>")

    try:
        _, root = parse_xsq(source)
        report = MappingReport.model_construct(
            mappings=[ModelMapping(rule="exact_name", **m) for m in case["mappings"]],
            unmatched_imported=[UnmatchedModel(name=n, source="imported") for n in case["unmatched"]],
        )
        path, missing, warnings = generate_remapped_sequence(
            root, report, show, base_name=case["base_name"], fallback_name=case["fallback"]
        )
        out["output_path"] = clean(str(path))
        out["output"] = clean(path.read_bytes().decode("utf-8"))
        out["missing_assets"] = [clean(m) for m in missing]
        out["warnings"] = warnings
    except Exception as e:  # noqa: BLE001 - recorded for the test
        out["error"] = clean(str(e))
        out["error_type"] = type(e).__name__
    out["files_after"] = sorted(
        str(p.relative_to(root_dir)).replace("\\", "/") for p in root_dir.rglob("*") if p.is_file()
    )
    return out


def build_generator_cases() -> None:
    shutil.rmtree(GEN_INPUTS, ignore_errors=True)
    GEN_INPUTS.mkdir(parents=True)
    with tempfile.TemporaryDirectory() as tmp:
        results = [run_generator_case(c, Path(tmp)) for c in generator_cases()]
    (FIXTURES / "generator" / "generator.json").write_text(
        json.dumps(results, indent=1, ensure_ascii=False) + "\n", encoding="utf-8")
    for r in results:
        print("generator", r["name"], r.get("output_path") or f"{r['error_type']}: {r['error']}")


def main() -> None:
    sections = sys.argv[1:] or ["importer", "matcher", "generator"]
    if "matcher" in sections:
        build_matcher_cases()
    if "generator" in sections:
        build_generator_cases()
    if "importer" not in sections:
        return
    cases = build_inputs()
    with tempfile.TemporaryDirectory() as tmp:
        results = [run_case(c, Path(tmp)) for c in cases]
    (OUT / "importer.json").write_text(json.dumps(results, indent=2, ensure_ascii=False) + "\n", encoding="utf-8")
    for r in results:
        print(r["name"], "error: " + r["error"] if "error" in r else "ok")


if __name__ == "__main__":
    main()
