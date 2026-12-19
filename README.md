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

Audio is decoded in managed code, so users install nothing extra (no FFmpeg, no Python).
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
`XLightsMcp.Soxr.dll` beside it. On Linux, use `unzip`, which keeps the server marked as executable. For other
platforms, build the executable as below.

## Building the executable

Publish for your platform, for example on Windows x64:

```
dotnet publish xLights-MCP-NET -c Release -r win-x64
```

The executable is written to `xLights-MCP-NET/bin/Release/net11.0/win-x64/publish/xLights-MCP-NET.exe`, with `XLightsMcp.Soxr.dll` and the licence files beside it. Keep the whole folder together: the server needs the DLL.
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
| `create_sequence` | Writes a new `.xsq` sequence for a song into a show folder, with effects on every model; never overwrites an existing sequence |
| `preview_plan` | The song's sections, tempo and duration, and the show's model and controller counts, without writing a file |
| `remap_sequence` | Imports a `.xsq` or `.zip` package made for another layout and writes a copy with its effects moved onto your models, with a report of what matched |
| `fpp_status` | Whether the Falcon Pi Player (FPP) can be reached, and its current state: version, playlist, scheduler |
| `fpp_upload_sequence` | Uploads an `.fseq` sequence, and optionally its audio file, to FPP |
| `fpp_list_playlists` | The playlists on FPP |
| `fpp_start_playlist` | Starts a playlist on FPP, once or repeating |
| `fpp_stop` | Stops playback on FPP |

Stem separation (vocals, drums, bass) isn't available, so `analyze_song` reports stems as unavailable.
Lyrics aren't available either, so `create_sequence` sequences singing-face models like other props.

`create_sequence` builds each sequence in three layers: a background effect for each section, movement that changes
with the bars, and accents on the beats in loud sections. Models in the same xLights group get the same effects.
A song always produces the same sequence for the same show.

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
it, and a slash puts it in a subfolder. Rename such a sequence's song in xLights before remapping it.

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

If your FPP has its UI password turned on (which also protects its API), add `username` and `password` to the `fpp`
section; they are sent with each request. FPP's default username is `admin`. The password is stored as plain text in
`config.json`, so keep that file private.

FPP answers start and stop requests with plain text (`Playlist Starting`, `Stopped`) rather than JSON.
`fpp_start_playlist` and `fpp_stop` report that as `{"success": true, "response": "..."}`. The Python server reports
those replies as errors.

In the `audio` section, `cache_dir` and `sample_rate` are used. The other audio settings are not used yet.

## Testing the MCP Server

Once configured, ask your AI client for the energy profile of a song, for example, `Get the energy profile of C:\Music\song.mp3`. It should use the `get_energy_profile` tool on the `xLights-MCP-NET` MCP server.

## Notes for the Python server's author

This server reproduces the Python xLights MCP Server's results, so porting it meant checking that server's behaviour
closely. The problems found on the way were reported upstream as issues [#23](https://github.com/JohnBreault/xlights-mcp-server/issues/23)–[#28](https://github.com/JohnBreault/xlights-mcp-server/issues/28).

Fixed upstream, and followed here:

- **Sub-models weren't listed** ([#28](https://github.com/JohnBreault/xlights-mcp-server/issues/28), fixed in [#29](https://github.com/JohnBreault/xlights-mcp-server/pull/29)). `<subModel>` elements were skipped, so `list_models` always
  reported `submodels: []`.
- **Arches and Window Frame models had 0 pixels** ([#27](https://github.com/JohnBreault/xlights-mcp-server/issues/27), fixed in [#30](https://github.com/JohnBreault/xlights-mcp-server/pull/30)). xLights 2026 layouts store their size as
  `NumArches` × `NodesPerArch` and `TopNodes` + `BottomNodes` + 2 × `SideNodes`, which weren't read.

Still open:

- **Sequences change from run to run** ([#26](https://github.com/JohnBreault/xlights-mcp-server/issues/26), fix in review as [#31](https://github.com/JohnBreault/xlights-mcp-server/pull/31)). `sequencer/engine.py` seeds its random
  choices with `hash(mp3_path.stem)` and similar, commented "deterministic per song". Python randomises string hashes in each process unless
  `PYTHONHASHSEED` is set, so the same song gives a different sequence every time the server starts. A stable hash,
  such as one from `hashlib` or `zlib.crc32` of the encoded string, would make it deterministic. (This server
  reproduces the Python output with `PYTHONHASHSEED=0`.)
- **Start and stop are reported as failures** ([#23](https://github.com/JohnBreault/xlights-mcp-server/issues/23)). FPP 10 answers `/api/playlist/{name}/start/...` and
  `/api/playlists/stop` with plain text (`Playlist Starting`, `Stopped`), not JSON. `resp.json()` in `fpp/client.py`
  then raises, and the tools return `{"error": "Expecting value: line 1 column 1 (char 0)"}` although the playlist did
  start or stop. Falling back to `resp.text` when the reply isn't JSON avoids this.
- **A password-protected FPP can't be used** ([#25](https://github.com/JohnBreault/xlights-mcp-server/issues/25)). With FPP's UI password turned on, its API also requires HTTP Basic
  authentication, and every call returns 401. Optional username and password settings, passed as httpx's `auth=`,
  would cover it. This server adds them (see [Configuration](#configuration)).
- **Some playlist names reach the wrong URL** ([#24](https://github.com/JohnBreault/xlights-mcp-server/issues/24)). The playlist name is put into the URL path unescaped, so a name
  containing `?`, `#` or `/` is cut short or changes the path (`a/../b` becomes `b`). Quoting it with
  `urllib.parse.quote(name, safe="")` keeps it in one path segment.

## Contributing, security and privacy

- [CONTRIBUTING.md](CONTRIBUTING.md): building, testing, keeping results in step with the Python server, and
  releasing. Help is wanted to [try the server on Linux and macOS](CONTRIBUTING.md#testing-on-linux-and-macos).
- [SECURITY.md](SECURITY.md): what an MCP client can ask the server to do, and how to report a vulnerability
  privately.
- [PRIVACY.md](PRIVACY.md): what the server sends to the MCP client and to FPP, and what it keeps on disk.

## License

MIT (see [LICENSE](LICENSE)), except the audio resampler in [XLightsMcp.Soxr](XLightsMcp.Soxr), a port of libsoxr licensed under the GNU LGPL 2.1 or later. It is published as a separate `XLightsMcp.Soxr.dll` beside the executable, together with `COPYING.LGPL`, so it can be replaced. Keep these files together when you copy the server. See [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md) for the other software it includes.
