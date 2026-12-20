# Contributing

Thanks for your interest in improving xLights-MCP-NET.

## Issues

Report bugs and suggest features with the forms under the repository's **Issues** tab. For a larger change, open an
issue before starting work, so the approach can be agreed first. Report security problems privately, as described in
[SECURITY.md](SECURITY.md).

## Before you start

- Install the .NET 11 SDK. xLights itself is not needed to build or test; a show folder is useful for trying the
  show and sequence tools by hand.
- Windows is the only platform tested by hand. CI runs the unit tests on Windows and Linux. **Help is wanted to try
  the server on Linux and macOS**: see [Testing on Linux and macOS](#testing-on-linux-and-macos).
- Do not commit `bin/`, `obj/`, `.vs/`, publish output, `reference_material/`, or local Visual Studio settings.

## Development

```powershell
dotnet restore xLights-MCP-NET.slnx
dotnet build xLights-MCP-NET.slnx
dotnet run --project xLights-MCP-NET/xLights-MCP-NET.csproj --no-build
```

The server communicates over MCP stdio. Do not write normal output to `stdout`; log through `ILogger`, which is
configured to write to standard error.

To keep test runs away from your own settings, point the server at separate folders:

- `XLIGHTS_MCP_NET_CONFIG_DIR` moves the config folder (default `~/.xlights-mcp-net`).
- `XLIGHTS_MCP_NET_CACHE_DIR` moves the audio analysis cache (default `~/.xlights-mcp-net/audio_cache`).

## Matching the Python server

This server is a port of the Python [xLights MCP Server](https://github.com/JohnBreault/xlights-mcp-server), and its
tools return the same results: the same names and arguments, the same JSON text, the same error messages, and the
same sequences. Keep it that way:

- A change in behaviour should follow a change in the Python server. Where this server deliberately differs, say so
  in `README.md`.
- Result text is rendered by `Tools/PythonOutput.cs` the way the Python server's MCP library writes it (indented
  JSON, Python's number format). Return `JsonObject`s or records from tools and let it do the formatting.
- Nothing user-facing may use the Python server's folders or names: settings live in `~/.xlights-mcp-net`, and
  environment variables start with `XLIGHTS_MCP_NET_`, so the two servers never share or overwrite each other's
  files.

To compare against the Python server, put a copy of it in `reference_material/xlights-mcp-server` (the folder is
ignored by git). The scripts in `tools/` use it, with [uv](https://docs.astral.sh/uv/), to regenerate the reference
fixtures; each script's docstring gives the command to run it.

## Adding or changing MCP tools

1. Add the tool to the appropriate class under `xLights-MCP-NET/Tools/`.
2. Apply `[McpServerTool(Name = "...")]` and `[Description(...)]` attributes, with the Python server's tool and
   argument names (snake_case). Set `ReadOnly` and `Idempotent` where they apply.
3. Return the Python server's result shape. Errors it reports as `{"error": ...}` results stay results; errors it
   raises become MCP errors through `ToolResults`.
4. Keep the audio code free of anything users would have to install: no native libraries, FFmpeg or Python.
5. Update `README.md` and `CHANGELOG.md` for user-visible behaviour.

## Licences

The project is MIT-licensed, apart from the two resamplers, which are LGPL: `XLightsMcp.Soxr`, a port of libsoxr, and
`XLightsMcp.Swr`, a port of part of FFmpeg's libswresample. Keep any code derived from copyleft sources in a separate,
replaceable library like them, never in the main executable. Add
a notice to `THIRD-PARTY-NOTICES.md` for any code ported from another project.

## Validation

### Unit tests

`tests/XLightsMcp.Audio.Tests` holds unit tests that need no xLights, FPP or Python installation. They cover the
audio analysis against librosa reference output, stem separation against Demucs and lyrics against openai-whisper
(each on a small random model in the released model's format), the show and sequence readers, sequence generation and remapping against the Python server's
own output, the FPP client against fake servers, and the result formatting. CI runs them on
Windows and Linux for every push and pull request.

```powershell
dotnet test xLights-MCP-NET.slnx
```

- Add or update tests for any change. A change to analysis or sequence output should come with reference output from
  the Python server, written by a script in `tools/`.
- The stem separator's matrix code uses raw pointers into pinned arrays. A pinned array doesn't move, but the GC
  frees it once nothing references it, so keep every array alive (`GC.KeepAlive`) until the last pointer into it is
  used. Debug builds hide mistakes here; check separation output from a Release build.
- Tests must pass on Windows and Linux. Where Python itself behaves differently by platform (path separators, sort
  order), the test should expect what Python does on each.
- Test files go in `tests/XLightsMcp.Audio.Tests/Fixtures/`. Write them for the tests and keep them small: audio
  should be synthetic, and show folders made up. Do not commit commercial music or other people's shows or
  sequences.

### Testing with xLights and FPP

- Run the Debug build and the Release build.
- Start the server and verify MCP tool discovery.
- Try the changed tools on **copies** of show folders; `create_sequence` writes into the show folder.
- Open generated sequences in xLights to check that they load and render.
- Ask before testing on someone else's FPP: `fpp_start_playlist` and `fpp_stop` affect a running show.
- Verify the published single-file executable with
  `dotnet publish xLights-MCP-NET/xLights-MCP-NET.csproj -c Release -r win-x64`.

Do not submit machine-specific paths, credentials, real show files, music, or personal information.

## Testing on Linux and macOS

The server has been tried with xLights and FPP on Windows only. CI runs the unit tests on Windows and Linux, but they
use no real show or FPP. If you use xLights on Linux or macOS, a test run is one of the most useful contributions you
can make.

Install the .NET 11 SDK, then run:

```bash
dotnet test xLights-MCP-NET.slnx
dotnet publish xLights-MCP-NET -c Release -r <rid> -o publish
```

Use the runtime identifier for your machine: `linux-x64`, `linux-arm64`, `linux-musl-x64` or `osx-arm64`. The
result is `publish/xLights-MCP-NET`, which you can add to an MCP client as shown in the README.

Using a **copy** of a show folder, try in order:

1. **Unit tests:** whether `dotnet test` passes. A failure here is a portability problem in the code itself.
2. **Show tools:** `list_shows`, `add_show_folder`, `list_models`, `list_sequences`.
3. **Audio tools:** `analyze_song` on an MP3 and a WAV.
4. **Sequences:** `create_sequence`, then open the result in xLights.
5. **FPP tools,** if you have a player: `fpp_status`, `fpp_list_playlists`.

Then open a **Bug report** under Issues with the operating system and version, the xLights version, the steps that
worked and the ones that failed, and the tool results for the failures. Remove personal paths before posting.

## Releasing

Releases are built by the `Release` workflow (`.github/workflows/release.yml`) when a version tag is pushed.

1. Set `<Var-Version>` in `xLights-MCP-NET/xLights-MCP-NET.csproj` to the new version (`major.minor.patch`).
2. In `CHANGELOG.md`, rename `## [Unreleased]` to `## [x.y.z] - YYYY-MM-DD` and add a new empty `## [Unreleased]`
   above it.
3. Commit, push, and wait for CI to pass.
4. Tag the commit and push the tag:

   ```powershell
   git tag v1.2.3
   git push origin v1.2.3
   ```

The workflow checks that the tag matches the project version and that the changelog has a section for it, runs the
tests, publishes the self-contained `win-x64` executable, and creates a **draft** release. A second job then publishes
the `linux-x64` executable on Linux, checks that it starts and reports the version, and adds it to the draft. Each zip
holds the executable with the resampler libraries, licences, README and CHANGELOG, and comes with a SHA-256 checksum and,
while the repository is public, a build provenance attestation. The release notes come from the version's changelog
section. Wait for both jobs to finish, check the draft on GitHub, then publish it.

If the workflow fails, delete the tag (`git push --delete origin v1.2.3` and `git tag -d v1.2.3`), fix the problem,
and tag again.
