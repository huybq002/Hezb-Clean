# Hezb Cleaner

Windows 10/11 (x64) disk cleanup, game booster, malware check and link protection. WPF, .NET 8.

## Build and test

```powershell
dotnet build HezbClean.sln -c Release
```

```powershell
dotnet test tests/HezbClean.Tests -c Release
```

## Installer

Needs Inno Setup 6. The version comes from `<Version>` in `src/HezbClean.App/HezbClean.App.csproj`.

```powershell
.\installer\build-installer.ps1
```

Output goes to `release\installer\`.

## Release

Installed apps update from the latest GitHub Release of this repository.

1. Raise `<Version>` in `src/HezbClean.App/HezbClean.App.csproj`.
2. Build the installer with the command above.
3. Publish it. The tag must be `vX.Y.Z` and the file `HezbClean-Setup-X.Y.Z.exe`, or apps ignore the release:

```powershell
gh release create vX.Y.Z release\installer\HezbClean-Setup-X.Y.Z.exe --title vX.Y.Z --notes "What changed"
```

Drafts and pre-releases are not offered to users.

## Layout

| Folder | Content |
|---|---|
| `src/HezbClean.App` | WPF user interface |
| `src/HezbClean.Core` | Scanning, cleanup, security, Link Guard |
| `src/HezbClean.Booster` | Game booster tweaks, with a journal for restore |
| `src/HezbClean.Elevated` | Helper for work that needs administrator rights |
| `src/HezbClean.Link` | Launcher Windows calls when a link is opened |
| `tests/HezbClean.Tests` | Unit tests |

## Safety rules

- A scan never deletes anything. The user confirms before cleanup.
- Only categories marked Safe are selected by default.
- Booster changes are journaled before they are applied, so they can be restored after a crash.
- User data is in `%LOCALAPPDATA%\HezbClean`; the uninstaller removes it.
