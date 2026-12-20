# Changelog

All notable changes to this project are documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and this project uses
[Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [Unreleased]

## [1.4.0] - 2026-12-20

### Added

- Singing faces, as in the Python server: for a show with singing-face models, `create_sequence` transcribes the
  song's lyrics with OpenAI's Whisper (`base`), ported to .NET, from the vocals stem (`Vocals`) and the whole song
  (`Full Mix Vocals`). Without `vocal_assignments` it returns the singing-face models and vocal tracks so the AI
  client can ask which track each model sings, and writes no file. With them, each vocal track becomes a timing track
  of words and mouth shapes, and each singing-face model gets a background effect for each section and a Faces effect
  that follows its track. The model (290 MB) is downloaded from Hugging Face on first use to
  `~/.xlights-mcp-net/models/whisper` and checked against a fixed SHA-256.
- `XLightsMcp.Swr.dll`, a port of part of FFmpeg's libswresample under the GNU LGPL, ships beside the executable. It
  prepares audio for Whisper exactly as FFmpeg does for the Python server.

### Changed

- `create_sequence` takes about 30 seconds longer for a 3-minute song when the show has singing-face models, because
  the lyrics are transcribed on every call, as in the Python server. For those shows it separates the vocals stem even
  when `enable_stems` is `false`, as the Python server does.
- Where Whisper retries a stretch of the song with randomness, this server uses a fixed seed, so a song always gives
  the same lyrics; the Python server's lyrics for those stretches change from run to run.

## [1.3.0] - 2026-12-20

### Added

- Stem separation, as in the Python server: `analyze_song`, `create_sequence` and `preview_plan` split each song into
  drums, bass, other and vocals stems with Demucs's htdemucs model, ported to .NET, and save them in `stems/<song>`
  beside the song. `analyze_song` reports each stem's onsets and energy. The model (84 MB) is downloaded from Hugging
  Face on first use to `~/.xlights-mcp-net/models/htdemucs` and checked against a fixed SHA-256. Set
  `"enable_stems": false` in `config.json` to turn it off.
- `create_sequence` adds `Drums`, `Bass` and `Instruments` timing tracks from the stems' onsets.

### Changed

- `create_sequence` uses the stems as the Python server does: the stem with the most energy in each section steers
  its movement and accent effects, and accents land on drum hits instead of beats. Unlike the Python server, the
  stems are separated without a random shift, so a song still always gives the same sequence.
- The first `analyze_song`, `create_sequence` or `preview_plan` for a song takes longer (about 90 seconds for a
  3-minute song) while its stems are separated.

## [1.2.0] - 2026-12-20

### Changed

- `create_sequence` seeds its effect and color choices from the CRC-32 of the song and model names, as the Python
  server now does. A song still always gives the same sequence, but not the one 1.1.0 made for it.
- `fpp_status` and `fpp_list_playlists` report a reply from FPP that isn't JSON as
  `{"success": true, "response": "..."}`, as `fpp_start_playlist` and `fpp_stop` already did.
- `config.json` always lists the FPP `username` and `password`, as `null` when they aren't set.

### Fixed

- `fpp_start_playlist` percent-encodes the playlist name, so a name containing `/`, `?`, `#` or `%` starts
  the right playlist.

### Security

- On Linux and macOS, the config folder and `config.json`, which may hold the FPP password, are made readable only
  by their owner.

## [1.1.0] - 2026-12-19

### Added

- `remap_sequence`: imports a `.xsq` or a `.zip` sequence package made for another show layout, matches its models
  to the show's (overrides, then name, shared words, model type and pixel count), and writes a remapped copy as
  `<song> (remapped N).xsq`, with a report of the matches, what didn't match, extracted files and missing media.
- Linux (`linux-x64`) release zip, built and checked on Linux alongside the Windows one.

### Fixed

- The server reported its version to MCP clients with four parts (`1.0.0.0`); it now reports three (`1.1.0`).

## [1.0.0] - 2026-12-19

### Added

- First release: an MCP server that analyzes music and builds xLights sequences, published as one
  self-contained Windows executable. Nothing else needs installing: no Python, FFmpeg or .NET runtime.
- Show tools: `list_shows`, `add_show_folder`, `switch_show`, `list_models`, `list_controllers`,
  `list_sequences`, `inspect_sequence` and `list_effects`.
- Audio analysis of MP3 and WAV files: `analyze_song`, `get_beat_map`, `get_song_structure` and
  `get_energy_profile`. Results are cached in `~/.xlights-mcp-net/audio_cache`.
- Sequence generation: `create_sequence` writes a new `.xsq` for a song into a show folder, and `preview_plan`
  shows the plan without writing a file. The same song and show always give the same sequence.
- Falcon Pi Player (FPP) tools: `fpp_status`, `fpp_upload_sequence`, `fpp_list_playlists`,
  `fpp_start_playlist` and `fpp_stop`, with optional login for an FPP whose UI password is on.

[Unreleased]: https://github.com/Screaminlean/xLights-MCP-NET/compare/v1.4.0...HEAD
[1.4.0]: https://github.com/Screaminlean/xLights-MCP-NET/compare/v1.3.0...v1.4.0
[1.3.0]: https://github.com/Screaminlean/xLights-MCP-NET/compare/v1.2.0...v1.3.0
[1.2.0]: https://github.com/Screaminlean/xLights-MCP-NET/compare/v1.1.0...v1.2.0
[1.1.0]: https://github.com/Screaminlean/xLights-MCP-NET/compare/v1.0.0...v1.1.0
[1.0.0]: https://github.com/Screaminlean/xLights-MCP-NET/releases/tag/v1.0.0
