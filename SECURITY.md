# Security Policy

## Supported versions

Security fixes are applied to the latest project version. Older releases may not receive fixes.

## Reporting a vulnerability

Do not publish a suspected vulnerability in a public issue. Open a private security advisory in the repository's
GitHub Security tab and include:

- The affected version or commit.
- A concise description and impact.
- Reproduction steps or a minimal example.
- Relevant logs, with credentials and machine-specific paths removed.

Please allow reasonable time for a fix and coordinated disclosure before public discussion.

## Security boundaries

The MCP server is a local desktop integration, not an authenticated network service. It talks to its MCP client over
standard input and output and opens no network ports of its own. Its network traffic is to the Falcon Pi Player
(FPP) named in its configuration, over plain HTTP, and one-time HTTPS downloads of the stem separation and lyrics
models from fixed Hugging Face addresses. A model file is used only if its size and SHA-256 match the values built
into the server, so a changed or tampered download is rejected. An MCP client with access to this server can ask it to:

- Read audio files at any path the account can reach, not only inside show folders.
- Write a `stems/<song>` folder of WAV files beside any audio file it analyzes, when stems are on (the default), and
  beside any song it sequences for a show with singing-face models, even when stems are off. Existing stems there are
  reused, not replaced.
- Add any folder containing `xlights_rgbeffects.xml` as a show folder, switch the active show, and read the show's
  layout, controllers and sequences.
- Write new `.xsq` sequences into a configured show folder. Existing files are never overwritten: a new name is chosen
  instead.
- Upload a file to the configured FPP. `fpp_upload_sequence` sends the file at the path it is given, together with an
  optional audio file, to that player.
- Start and stop playlists on the configured FPP, which affects a running show.

The FPP's host, port and login can only be set by editing `config.json`; no tool changes them. The login, if set, is
stored in `config.json` as plain text and sent with every request using HTTP Basic authentication, which is not
encrypted. Use a password you do not use elsewhere, and keep the FPP on a network you trust.

Only expose this server to MCP clients you trust, and review tool calls before approving them, especially uploads and
playlist control. Protect `config.json` like any file that holds a password. On Linux and macOS the server makes
its config folder and `config.json` readable only by their owner whenever it saves them; on Windows they keep the
permissions of your user profile.

For details on data sent to MCP clients, possible AI-provider access, and local files and logs, see
[PRIVACY.md](PRIVACY.md).
