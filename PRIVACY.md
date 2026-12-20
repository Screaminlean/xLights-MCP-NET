# Privacy

This page describes the data handling of the xLights-MCP-NET server. It does not cover the separate MCP client, AI
provider, xLights, Falcon Pi Player (FPP), the operating system, or other software used with it. Review their privacy
terms and settings before using personal or confidential data.

## Where processing happens

The server runs on the machine where it is launched. It communicates with its MCP client over standard input and
output, and decodes, analyses, separates and transcribes audio itself, without other programs or online services. Show folders and
audio files must be accessible to the server's user account, including any on network or synchronized drives.

The server sends data over the network in two cases:

- To the FPP named in its configuration, only when an FPP tool is used: status and playlist requests, start and stop
  commands, and the files given to `fpp_upload_sequence`.
- To Hugging Face (`huggingface.co` and the servers it redirects to), once for each model: the stem separation model
  the first time a song is separated, and the lyrics model the first time `create_sequence` is used with a show that
  has singing-face models. Each request asks for one fixed file and carries nothing about your shows or songs; Hugging
  Face sees the machine's IP address and the server's name and version. Lyrics need the stem separation model too, so
  avoiding both downloads takes `"enable_stems": false` in `config.json` and no singing-face models in the shows you
  sequence.

The project source does not include a telemetry feature or any upload of show or audio data to an online service.
This is not a guarantee about the behaviour of dependencies, the operating system, the MCP client, or an AI provider.

## Information sent to the MCP client

The server returns tool results to the connected client. Depending on the tools used, these may include:

- Show folder names and paths, and the paths of sequences and audio files.
- Model names, types and pixel counts, sub-models, faces, and model groups.
- Controller names, IP addresses, protocols and channel counts.
- Sequence details such as song title, artist and duration, and the effects placed on each model.
- Analysis of songs: tempo, beats, sections and energy over time, and how many words were found in their lyrics.
- The FPP's status, including its host name, version, current playlist and scheduler state, and its playlist names.
- Error messages, which may contain paths or other details.

A client can display, store, or forward prompts, tool arguments, and tool results to an AI service or other connected
systems. Whether that information leaves the machine, how long it is retained, and whether it is used for model
training depend on the client and provider configuration and policies. The server cannot control those practices.
Local processing does **not** mean that show information stays on the machine.

## Local files and logs

- The server keeps its settings in `~/.xlights-mcp-net/config.json` (or the folder named by
  `XLIGHTS_MCP_NET_CONFIG_DIR`): the configured show folders, the active show, audio settings and the FPP connection,
  including its login if one is set, in plain text.
- Audio analysis results are cached in `~/.xlights-mcp-net/audio_cache` (or the folder named by
  `XLIGHTS_MCP_NET_CACHE_DIR`). Each entry holds the analysis of one audio file, keyed by the file's contents; the
  audio itself is not copied. Entries stay until you delete the folder.
- The stem separation and lyrics models are saved in `~/.xlights-mcp-net/models/htdemucs` and
  `~/.xlights-mcp-net/models/whisper` (inside the folder named by `XLIGHTS_MCP_NET_CONFIG_DIR`, when it is set).
- When stems are on, `analyze_song`, `create_sequence` and `preview_plan` write the song's separated stems, as WAV
  audio, into a `stems/<song>` folder beside the song, wherever the song is. `create_sequence` does so for a show with
  singing-face models even when stems are off. They stay there until you remove them.
- `create_sequence` writes new `.xsq` files into the show folder. For a show with singing-face models, they include
  the song's transcribed lyrics as timing tracks. They stay there until you remove them. The lyrics themselves are
  not cached.
- The server writes diagnostic logs to standard error. Error messages can include file paths. The MCP client or its
  host may capture and retain these logs and tool results.
- xLights, FPP, the operating system, the MCP client, or an AI provider may create their own caches, backups, or logs.

## Reducing exposure

- Use only trusted MCP clients and review the AI provider's data handling, retention, and training settings. Do not
  assume a cloud-connected assistant is private or offline.
- Configure only the show folders needed for the task; review tool approvals, especially FPP uploads and playlist
  control, before proceeding. Use copies of show folders you cannot afford to change.
- Limit the server's account permissions and access to folders, network shares, and synchronized drives as
  appropriate. Delete the audio cache, stems folders and generated sequences you no longer need.

For the server's security boundaries and vulnerability reporting instructions, see [SECURITY.md](SECURITY.md).
