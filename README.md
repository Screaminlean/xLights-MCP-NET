# xLights MCP (.NET)

[![CI](https://github.com/Screaminlean/xLights-MCP-NET/actions/workflows/ci.yml/badge.svg?branch=main)](https://github.com/Screaminlean/xLights-MCP-NET/actions/workflows/ci.yml)
[![Release](https://img.shields.io/github/v/release/Screaminlean/xLights-MCP-NET?sort=semver)](https://github.com/Screaminlean/xLights-MCP-NET/releases/latest)
[![License: MIT](https://img.shields.io/badge/License-MIT-blue)](LICENSE)
[![.NET 11](https://img.shields.io/badge/.NET-11-512BD4?logo=dotnet&logoColor=white)](https://dotnet.microsoft.com)
[![xLights 2026](https://img.shields.io/badge/xLights-2026-D62E2E)](https://xlights.org)
[![FPP 10](https://img.shields.io/badge/FPP-10-2E7D32)](https://github.com/FalconChristmas/fpp)
[![Windows: tested](https://img.shields.io/badge/Windows-tested-0078D6)](#building-the-executable)
[![Linux: CI only](https://img.shields.io/badge/Linux-CI%20only-FCC624?logo=linux&logoColor=black)](#building-the-executable)
[![macOS: untested](https://img.shields.io/badge/macOS-untested-000000?logo=apple&logoColor=white)](#building-the-executable)

An MCP server that analyzes music for xLights light show sequencing.

Audio is decoded, analyzed, separated into stems and transcribed in managed code, so users install nothing extra (no
FFmpeg, no Python). The stem separation model (84 MB) and the lyrics model (290 MB) are each downloaded once, the first
time they're needed.
Supported audio formats: **MP3** and **WAV**.

The server is published as a single self-contained executable, so the target machine doesn't need the .NET runtime either.
It must be published separately for each platform. The project supports:
* `win-x64`
* `win-arm64`
* `osx-arm64`
* `linux-x64`
* `linux-arm64`
* `linux-musl-x64`

To support more platforms, add them to the project's `<RuntimeIdentifiers />` element.

## Download

Each [release](https://github.com/Screaminlean/xLights-MCP-NET/releases/latest) has a zip for Windows (`win-x64`)
and one for Linux (`linux-x64`). Unzip it anywhere and keep the files together: the server needs
`XLightsMcp.Soxr.dll` and `XLightsMcp.Swr.dll` beside it. On Linux, use `unzip`, which keeps the server marked as executable. For other
platforms, build the executable as below.

## Building the executable

Publish for your platform, for example on Windows x64:

```
dotnet publish xLights-MCP-NET -c Release -r win-x64
```

The executable is written to `xLights-MCP-NET/bin/Release/net11.0/win-x64/publish/xLights-MCP-NET.exe`, with `XLightsMcp.Soxr.dll`, `XLightsMcp.Swr.dll` and the licence files beside it. Keep the whole folder together: the server needs the DLLs.
Replace `win-x64` with another runtime identifier from the list above to build for that platform.

## Using the MCP server

Point your MCP client at the published executable. For VS Code, create `<WORKSPACE DIRECTORY>/.vscode/mcp.json`; for Visual Studio, create `<SOLUTION DIRECTORY>\.mcp.json`:

```json
{
  "servers": {
    "xLights-MCP-NET": {
      "type": "stdio",
      "command": "<PATH TO>/xLights-MCP-NET.exe"
    }
  }
}
```

## Developing locally

To test the MCP server from source code without publishing it, configure your IDE to run the project directly using `dotnet run`.

```json
{
  "servers": {
    "xLights-MCP-NET": {
      "type": "stdio",
      "command": "dotnet",
      "args": [
        "run",
        "--project",
        "<PATH TO PROJECT DIRECTORY>"
      ]
    }
  }
}
```

Refer to the VS Code or Visual Studio documentation for more information on configuring and using MCP servers:

- [Use MCP servers in VS Code](https://code.visualstudio.com/docs/copilot/chat/mcp-servers)
- [Use MCP servers in Visual Studio](https://learn.microsoft.com/visualstudio/ide/mcp-servers)

## Tools

| Tool | Returns |
|---|---|
| `list_shows` | The configured show folders and which one is active, or folders found automatically for you to confirm |
| `add_show_folder` | Adds a show folder (one containing `xlights_rgbeffects.xml`); the first one added becomes active |
| `switch_show` | Makes another configured show the active one |
| `list_models` | The active show's light models: type, controller, pixel count, sub-models and faces |
| `list_controllers` | The active show's controllers: IP address, protocol and channel count |
| `list_sequences` | Every `.xsq` sequence in the active show folder and its subfolders (not backups or render caches) |
| `inspect_sequence` | A sequence's song details, duration, and the effects placed on each model |
| `list_effects` | xLights effects with descriptions, the model types they suit, and when to use them in a song |
| `analyze_song` | Beats, sections and the energy profile in one result |
| `get_beat_map` | Tempo, beat, downbeat and onset times, beats per bar, and tempo over time |
| `get_song_structure` | Sections (intro, verse, chorus, bridge, outro) with start and end times and relative energy |
| `get_energy_profile` | Loudness curve, bass/mid/high energy and spectral features over time |
| `create_sequence` | Writes a new `.xsq` sequence for a song into a show folder, with effects on every model and singing faces that follow the lyrics; never overwrites an existing sequence |
| `preview_plan` | The song's sections, tempo and duration, and the show's model and controller counts, without writing a file |
| `remap_sequence` | Imports a `.xsq` or `.zip` package made for another layout and writes a copy with its effects moved onto your models, with a report of what matched |
| `fpp_status` | Whether the Falcon Pi Player (FPP) can be reached, and its current state: version, playlist, scheduler |
| `fpp_upload_sequence` | Uploads an `.fseq` sequence, and optionally its audio file, to FPP |
| `fpp_list_playlists` | The playlists on FPP |
| `fpp_start_playlist` | Starts a playlist on FPP, once or repeating |
| `fpp_stop` | Stops playback on FPP |

`create_sequence` builds each sequence in three layers: a background effect for each section, movement that changes with the bars, and accents on drum hits in loud sections. Models in the same xLights group get the same effects.
A song always produces the same sequence for the same show.

### Stems

`analyze_song`, `create_sequence` and `preview_plan` split each song into drums, bass, other and vocals stems with the same model as the Python server, Demucs's htdemucs, ported to .NET.`create_sequence` uses them as the Python server does: the stem with the most energy in each section steers its movement and accent effects, accents land on drum hits, and the drums, bass and other stems' onsets become `Drums`, `Bass` and `Instruments` timing tracks.

- The first time, the model's weights (84 MB) are downloaded from the Demucs author's Hugging Face page to `~/.xlights-mcp-net/models/htdemucs`. The file is used only if its SHA-256 matches the expected one.
- Separating a song takes about half a minute per minute of audio on a recent laptop CPU (90 seconds for a 3-minute song on an Intel Core i7-12650H), and needs about 1.6 GB of memory while it runs.
- The stems are saved as WAV files in a `stems/<song>` folder beside the song, as the Python server saves them: about 40 MB per minute of audio. They are reused next time; delete the folder to separate the song again.
- To turn separation off, set `"enable_stems": false` in the `audio` section of `config.json`. Sequences then put accents on the beats instead. Lyrics still separate the vocals stem, as in the Python server (see [Singing faces](#singing-faces)).

One deliberate difference: the Python server's Demucs shifts the audio by a random amount before separating, so its
stems, and the sequences made from them, change a little from run to run (in a test with a 3-minute song, between
500 and 940 of about 4,500 effects). This server leaves the shift out, so a song gives the same stems and the same
sequence every time. Its stems match the Python server's, separated without the shift, to within one 16-bit step.

The model's weights are not part of this project and not covered by its licence. The Demucs authors say the weights'
licence is unclear, because some of the training data was licensed only for research.

### Singing faces

When the show has singing-face models (models with a face defined in xLights), `create_sequence` transcribes the
song's lyrics with OpenAI's Whisper (the `base` model, in English), ported to .NET, as the Python server does. It makes
two vocal tracks: `Vocals`, from the separated vocals stem, and `Full Mix Vocals`, from the whole song, which also picks
up backing vocals. If the vocals stem can't be made, the whole song's track is called `Vocals`.

- Called without `vocal_assignments`, `create_sequence` writes no file. It returns the singing-face models and the
  vocal tracks found, with their word counts, so your AI client can ask you which track each model should sing.
- `vocal_assignments` maps model names to track names, for example `{"Snowman": "Vocals", "Pumpkin": "Full Mix Vocals"}`,
  or `{"all": "Vocals"}` for every model. A model that isn't assigned, or is assigned a track that doesn't exist, sings
  the first track.
- Each vocal track becomes a timing track of the same name, with the words in its phrase and word layers and the mouth
  shapes in its phoneme layer. The mouth shapes come from the letters of each word, using the Python server's rules.
- Each singing-face model gets a background effect for each section and a Faces effect for the whole song, which
  follows its track.
- If no lyrics are found, for example in an instrumental, singing-face models are sequenced like other props.
- The first time, the model's weights (290 MB) are downloaded from OpenAI's Hugging Face page (`openai/whisper-base`)
  to `~/.xlights-mcp-net/models/whisper`. They are the same weights the Python server downloads, and the file is used
  only if its SHA-256 matches the expected one.
- Transcribing both tracks takes about 30 seconds for a 3-minute song on an Intel Core i7-12650H, and needs about
  1.3 GB of memory while it runs. As in the Python server, the lyrics aren't cached, so every `create_sequence` for a
  show with singing-face models transcribes the song again. Shows without them are never transcribed.
- As in the Python server, the vocals stem is separated and saved in `stems/<song>` even when `enable_stems` is
  `false`, and there's no setting to turn lyrics off.

When Whisper's text for a 30-second stretch of the song looks wrong (too repetitive, or too unsure), it tries again
with some randomness, up to five times. The Python server's randomness changes from run to run, so its lyrics for
those stretches do too; this server uses a fixed seed, so a song always gives the same lyrics. Elsewhere the lyrics
match: in a test with a 3-minute song, the
full mix's words and times were identical to the Python server's, and the vocals stem's were identical up to the
first stretch where both servers fell back on randomness.

OpenAI releases the Whisper weights under the MIT licence.

`remap_sequence` matches the imported sequence's models to yours by manual overrides, then the same name, shared
words, the same model type with a similar pixel count, and finally the closest pixel count. Singing-face models are
only matched to singing-face models. Models that don't match are left out of the copy, and timing tracks are kept.
The copy is written to the show folder as `<song> (remapped N).xsq`, so the original is untouched. A `.zip` package's
sequence, layout, media and shader files are extracted into the show folder, skipping any file that's already there
and anything that would land outside the folder; its own `xlights_rgbeffects.xml`, when it has one, supplies the
model types and pixel counts used for matching. Media paths in the copy are pointed at files of the same name in the
show folder, and the report lists any that aren't there.
As in the Python server, a song title containing `[`, `]`, `:` or `/` names the copy badly: brackets make each run
overwrite the earlier `(remapped 1)`, a colon hides the copy in an NTFS stream of a file named after the part before
it, and a slash puts it in a subfolder. Rename such a sequence's song in xLights before remapping it. (Reported
upstream as [#35](https://github.com/JohnBreault/xlights-mcp-server/issues/35).)

Results are cached in `~/.xlights-mcp-net/audio_cache`, so asking about the same song again is instant.
The cache is keyed by the audio file's contents, so an edited file is analyzed again.
Set the `XLIGHTS_MCP_NET_CACHE_DIR` environment variable to use a different folder. Delete the folder to clear the cache.

## Configuration

Settings and show folders are saved in `~/.xlights-mcp-net/config.json`, which is created on first use.
Set the `XLIGHTS_MCP_NET_CONFIG_DIR` environment variable to keep it in a different folder.

On first use, the server looks for show folders in `Documents\xLights` and `~/xLights`.
If your shows are somewhere else, ask your AI client to add one, for example, `Add my xLights show folder D:\xLights\Christmas`.

The `fpp` section sets where to find your Falcon Pi Player: `host` (default `fpp.local`), `port` (default `80`) and
`timeout` in seconds (default `10`). Uploads allow 60 seconds for each step. For example:

```json
{
  "fpp": { "host": "192.168.1.50", "port": 80, "timeout": 10 }
}
```

If your FPP has its UI password turned on (which also protects its API), set `username` and `password` in the `fpp`
section; they are sent with each request. FPP's default username is `admin`. Leave `username` as `null` when FPP
needs no password. The password is stored as plain text in `config.json` and sent over plain HTTP, so keep the file
private and FPP on a network you trust. On Linux and macOS the server makes the file readable only by you.

FPP answers start and stop requests with plain text (`Playlist Starting`, `Stopped`) rather than JSON. The FPP tools
report a reply like that as `{"success": true, "response": "..."}`.

In the `audio` section, `cache_dir`, `sample_rate` and `enable_stems` are used. The other audio settings are not used
yet; `demucs_model` isn't used by the Python server either, which always separates with htdemucs.

## Testing the MCP Server

Once configured, ask your AI client for the energy profile of a song, for example, `Get the energy profile of C:\Music\song.mp3`. It should use the `get_energy_profile` tool on the `xLights-MCP-NET` MCP server.

## Notes for the Python server's author

This server reproduces the Python xLights MCP Server's results, so porting it meant checking that server's behaviour
closely. The problems found on the way were reported upstream as issues [#23](https://github.com/JohnBreault/xlights-mcp-server/issues/23)–[#28](https://github.com/JohnBreault/xlights-mcp-server/issues/28) and [#35](https://github.com/JohnBreault/xlights-mcp-server/issues/35).

Fixed upstream, and followed here:

- **Start and stop were reported as failures** ([#23](https://github.com/JohnBreault/xlights-mcp-server/issues/23), fixed in [#34](https://github.com/JohnBreault/xlights-mcp-server/pull/34)). FPP 10 answers them with plain
  text, not JSON.
- **Some playlist names reached the wrong URL** ([#24](https://github.com/JohnBreault/xlights-mcp-server/issues/24), fixed in [#33](https://github.com/JohnBreault/xlights-mcp-server/pull/33)). The name now stays in one
  path segment.
- **A password-protected FPP couldn't be used** ([#25](https://github.com/JohnBreault/xlights-mcp-server/issues/25), fixed in [#32](https://github.com/JohnBreault/xlights-mcp-server/pull/32)). Requests now send
  HTTP Basic authentication when a username is set.
- **Sequences changed from run to run** ([#26](https://github.com/JohnBreault/xlights-mcp-server/issues/26), fixed in [#31](https://github.com/JohnBreault/xlights-mcp-server/pull/31)). Effect choices were
  seeded with `hash()`, which Python randomises in each process; they now use `zlib.crc32`.
- **Arches and Window Frame models had 0 pixels** ([#27](https://github.com/JohnBreault/xlights-mcp-server/issues/27), fixed in [#30](https://github.com/JohnBreault/xlights-mcp-server/pull/30)).
- **Sub-models weren't listed** ([#28](https://github.com/JohnBreault/xlights-mcp-server/issues/28), fixed in [#29](https://github.com/JohnBreault/xlights-mcp-server/pull/29)).

Still open:

- **Some song titles give a wrong or missing remap file** ([#35](https://github.com/JohnBreault/xlights-mcp-server/issues/35)). `next_remapped_path` in
  `remapper/generator.py` uses the song title unescaped, in a glob pattern and as a file name. A title with `[ ]`
  overwrites `(remapped 1)` on every run, `:` hides the copy in an NTFS alternate data stream, `/` writes into a
  subfolder, and `? * " < > |` fail with `[Errno 22]`. Replacing those characters with `_` and passing the name
  through `glob.escape` fixes all of them. This server reproduces the current behaviour until upstream changes it.

## Contributing, security and privacy

- [CONTRIBUTING.md](CONTRIBUTING.md): building, testing, keeping results in step with the Python server, and
  releasing. Help is wanted to [try the server on Linux and macOS](CONTRIBUTING.md#testing-on-linux-and-macos).
- [SECURITY.md](SECURITY.md): what an MCP client can ask the server to do, and how to report a vulnerability
  privately.
- [PRIVACY.md](PRIVACY.md): what the server sends to the MCP client, to FPP and to Hugging Face, and what it keeps
  on disk.

## License

MIT (see [LICENSE](LICENSE)), except the two audio resamplers, licensed under the GNU LGPL 2.1 or later: [XLightsMcp.Soxr](XLightsMcp.Soxr), a port of libsoxr, and [XLightsMcp.Swr](XLightsMcp.Swr), a port of part of FFmpeg's libswresample, used for lyrics. They are published as separate `XLightsMcp.Soxr.dll` and `XLightsMcp.Swr.dll` files beside the executable, together with `COPYING.LGPL` and `COPYING.Swr.LGPL`, so they can be replaced. Keep these files together when you copy the server. See [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md) for the other software it includes.
