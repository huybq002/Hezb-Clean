# In-app update from GitHub Releases

## Intent
Users get new versions from inside Hezb Cleaner, without downloading by hand.

## Goals
- Check silently at startup; a "Check for updates" button in Settings.
- Show the new version; download and install only after the user agrees.
- Verify the download against the SHA-256 digest GitHub publishes for the asset.

## Non-goals
- No silent or forced install, no background service, no delta patches, no beta channel.

## Anti-goals
- Never run a file that failed verification or came from a non-GitHub host.
- Never interrupt a cleanup in progress.
- Never put a token in the app.

## Constraints
- Repo `huybq002/Hezb-Clean` is public. Releases come from it.
- Installer is Inno Setup, needs admin (UAC prompt), and is not code-signed.
- Installers up to 1.2.0 without this feature must be updated by hand once.

## Approaches
1. Public releases-only repo: code stays private, every release is published to a second repo.
2. **This repo made public (chosen by the owner):** simplest release flow; code and history are visible.
3. Token inside the app: rejected, anyone can extract it.

## Design
- `GET https://api.github.com/repos/huybq002/Hezb-Clean/releases/latest` (drafts and pre-releases are excluded by GitHub).
- Release contract: tag `vX.Y.Z`, one asset `HezbClean-Setup-X.Y.Z.exe`.
- Newer than the assembly version means an update is offered.
- Asset URL must be `https://github.com/huybq002/Hezb-Clean/releases/download/...`.
- Missing or mismatched `digest` means the file is deleted and not run.
- Download to the app temp folder, start the installer, exit the app.
- Startup check failures are silent; manual check failures show a message.

## Left to the builder
UI wording and placement.
