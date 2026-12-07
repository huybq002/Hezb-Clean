# In-app Update Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Hezb Cleaner finds a newer GitHub Release, and downloads, verifies and runs its installer when the user agrees.

**Architecture:** All rules (parsing, version compare, URL and digest checks, download) live in `HezbClean.Core/Update`, testable with a fake `HttpMessageHandler`. The WPF app only asks the user and starts the installer.

**Tech Stack:** .NET 8, WPF, `HttpClient`, `System.Text.Json`, `SHA256`, xUnit. No new packages.

**Spec:** `docs/superpowers/specs/2026-12-07-in-app-update-design.md`

## Global Constraints

- API: `https://api.github.com/repos/huybq002/Hezb-Clean/releases/latest`
- Release contract: tag `vX.Y.Z`, asset `HezbClean-Setup-X.Y.Z.exe`
- Asset URL must start with `https://github.com/huybq002/Hezb-Clean/releases/download/`
- Missing or mismatched `sha256:` digest: delete the file, never run it
- No token in the app; never install without the user's yes; never during a cleanup
- Every UI string in both `Strings.vi.xaml` and `Strings.en.xaml`

## Review Focus

1. Offline, HTTP 403 (rate limit) or 404 (no release yet): startup stays silent, manual check shows a message.
2. User cancels the UAC prompt: the app stays open and says so.
3. Connection drops mid-download: no partial file is left or run.
4. A cleanup starts while the download runs: the installer is not started.
5. Tag or asset that breaks the contract (`1.3`, `v1.3.0-beta`, other file name): treated as no update.

---

### Task 1: Update client in Core

**Files:**
- Create: `src/HezbClean.Core/Update/UpdateClient.cs`
- Test: `tests/HezbClean.Tests/UpdateTests.cs`

**Interfaces:**
- Produces: `record UpdateInfo(Version Version, string FileName, Uri DownloadUrl, string Sha256)`
- Produces: `static UpdateInfo? UpdateClient.Parse(string json, Version current)`; returns null when not newer or the contract is broken
- Produces: `static Task<UpdateInfo?> UpdateClient.CheckAsync(HttpClient client, Version current, CancellationToken ct)`; throws on HTTP failure, except 404 which returns null
- Produces: `static Task<string> UpdateClient.DownloadAsync(HttpClient client, UpdateInfo info, string folder, IProgress<double>? progress, CancellationToken ct)`; returns the file path, throws `InvalidDataException` on digest mismatch
- Compare versions on three fields only: the assembly version `1.2.0.0` equals tag `v1.2.0`

- [ ] **Step 1: Write the failing tests**
  - `Newer_release_is_offered`: tag `v1.3.0`, current `1.2.0.0` gives `Version == new Version(1,3,0)` and `FileName == "HezbClean-Setup-1.3.0.exe"`
  - `Same_or_older_is_ignored`: `v1.2.0` and `v1.1.0` against `1.2.0.0` give null
  - `Broken_contract_is_ignored`: tags `1.3`, `v1.3.0-beta`, asset `setup.exe`, URL `https://example.com/HezbClean-Setup-1.3.0.exe`, digest missing, and invalid JSON all give null
  - `No_release_yet_is_not_an_error`: 404 gives null; 403 throws `HttpRequestException`
  - `Download_matching_digest_keeps_file`
  - `Download_wrong_digest_deletes_file`: asserts `InvalidDataException` and an empty folder
  - `Broken_download_leaves_nothing`: a stream that throws mid-way leaves an empty folder
- [ ] **Step 2:** `dotnet test tests/HezbClean.Tests --filter UpdateTests`; expected: build fails, `UpdateClient` missing
- [ ] **Step 3:** Implement. Download to `<name>.part`, hash it, then rename.
- [ ] **Step 4:** Same command; expected: PASS
- [ ] **Step 5:** Commit `Add GitHub release update client`

### Task 2: App flow and UI

**Files:**
- Create: `src/HezbClean.App/ViewModels/UpdateViewModel.cs`
- Modify: `src/HezbClean.App/ViewModels/MainViewModel.cs`, `SettingsViewModel.cs`, `Views/SettingsView.xaml`, `Resources/Strings.vi.xaml`, `Resources/Strings.en.xaml`

**Interfaces:**
- Consumes: Task 1
- Produces: `UpdateViewModel(Func<bool> isBusy)` with `StatusText`, `CheckCommand`, `InstallCommand`, `Task CheckAsync(bool silent)`

- [ ] **Step 1:** One `UpdateViewModel` owned by `MainViewModel`, so a language change does not restart a download. HTTP client: User-Agent `HezbClean`, download timeout 10 minutes.
- [ ] **Step 2:** Settings, under About: status line, "Check for updates", and "Download and install" (visible only when an update exists).
- [ ] **Step 3:** Startup: `CheckAsync(silent: true)`; when found, a Yes/No box naming the version. Yes runs install.
- [ ] **Step 4:** Install: refuse when `isBusy()` (before download and again before launch); download to `AppPaths.Temp`; `Process.Start` with `UseShellExecute = true`; on success `Application.Current.Shutdown()`; on `Win32Exception` stay open and show the message.
- [ ] **Step 5:** `dotnet build HezbClean.sln -c Release` and `dotnet test`; expected: 0 errors, all pass
- [ ] **Step 6:** Commit `Offer and install updates from GitHub Releases`

### Task 3: Release steps and live check

**Files:**
- Modify: `README.md`

- [ ] **Step 1:** README "Release" section: bump `<Version>`, run `.\installer\build-installer.ps1`, `gh release create vX.Y.Z release\installer\HezbClean-Setup-X.Y.Z.exe`
- [ ] **Step 2:** Run the app with no release published: Settings check shows "up to date", startup shows nothing
- [ ] **Step 3:** Commit `Document the release steps`

The end-to-end test (an installed copy updating to a newer published release) needs the owner's approval to publish a release, and a VM. It is not part of these tasks.
