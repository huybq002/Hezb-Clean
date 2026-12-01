using System.Text.Json;
using System.Text.RegularExpressions;
using HezbClean.Booster.Core.Games;
using Microsoft.Win32;

namespace HezbClean.Booster.Platform.Games;

/// <summary>A folder that holds one sub-folder per installed game (or the game itself when <c>IsGameFolder</c>).</summary>
public sealed record GameRoot(string Source, string Path, bool IsGameFolder = false);

public sealed record GameCandidate(string Name, string ExePath, string Source, long ExeSizeBytes);

/// <summary>
/// Finds installed games for the "add to list?" suggestions (spec 9). Read-only: it lists folders and file names
/// and never opens a process. A game's main executable is the largest .exe within two levels that does not look
/// like an uninstaller, redistributable, crash reporter or anti-cheat bootstrapper.
/// </summary>
public sealed partial class GameScanner(IEnumerable<GameRoot> roots)
{
    private const int MaxGames = 200;
    private const int MaxDepth = 2;

    [GeneratedRegex(@"unins|setup|install|redist|vc_?redist|dxsetup|dotnet|crash|report|helper|updater|launcherhelper|" +
                    @"easyanticheat|battleye|beservice|vgc|xigncode|gamemon|webhelper|cef|notification|cleanup|diagnos|benchmark",
        RegexOptions.IgnoreCase)]
    private static partial Regex NotTheGame();

    public IReadOnlyList<GameCandidate> Scan(IReadOnlySet<string>? alreadyListed = null)
    {
        var found = new List<GameCandidate>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var root in roots)
        {
            IEnumerable<string> folders;
            try
            {
                if (!Directory.Exists(root.Path)) continue;
                folders = root.IsGameFolder ? [root.Path] : Directory.EnumerateDirectories(root.Path);
            }
            catch { continue; }

            foreach (var folder in folders)
            {
                if (found.Count >= MaxGames) return found;
                var exe = MainExe(folder);
                if (exe is null) continue;
                var key = PathNormalizer.TryNormalize(exe.FullName) ?? exe.FullName;
                if (!seen.Add(key) || alreadyListed?.Contains(key) == true) continue;
                found.Add(new GameCandidate(GameNames.For(exe.FullName, Path.GetFileName(folder.TrimEnd('\\', '/'))),
                    exe.FullName, root.Source, exe.Length));
            }
        }

        // Android emulators: mobile games (Lien Quan, PUBG Mobile...) run inside them, so the emulator
        // is the process to boost. Their main exe is not the largest file, so it is matched by path.
        foreach (var exe in EmulatorExes())
        {
            if (found.Count >= MaxGames) break;
            if (!File.Exists(exe)) continue;
            var key = PathNormalizer.TryNormalize(exe) ?? exe;
            if (!seen.Add(key) || alreadyListed?.Contains(key) == true) continue;
            long size = 0;
            try { size = new FileInfo(exe).Length; } catch { }
            found.Add(new GameCandidate(GameNames.For(exe), exe, "Emulator", size));
        }

        return found.OrderBy(g => g.Source).ThenBy(g => g.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    internal static IEnumerable<string> EmulatorExes()
    {
        var drives = DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady).Select(d => d.Name).ToList();
        foreach (var drive in drives)
        {
            foreach (var version in new[] { "LDPlayer9", "LDPlayer4.0", "LDPlayer" })
                yield return Path.Combine(drive, "LDPlayer", version, "dnplayer.exe");

            foreach (var pf in new[] { "Program Files", "Program Files (x86)" })
            {
                yield return Path.Combine(drive, pf, "BlueStacks_nxt", "HD-Player.exe");
                yield return Path.Combine(drive, pf, "BlueStacks", "HD-Player.exe");
                yield return Path.Combine(drive, pf, "Netease", "MuMuPlayer-12.0", "shell", "MuMuPlayer.exe");
                yield return Path.Combine(drive, pf, "Netease", "MuMu Player 12", "shell", "MuMuPlayer.exe");
                yield return Path.Combine(drive, pf, "Nox", "bin", "Nox.exe");
                yield return Path.Combine(drive, pf, "Microvirt", "MEmu", "MEmu.exe");
                yield return Path.Combine(drive, pf, "TxGameAssistant", "ui", "AndroidEmulatorEn.exe");
            }
        }
    }

    /// <summary>Largest plausible .exe in the folder, or null.</summary>
    internal static FileInfo? MainExe(string folder)
    {
        FileInfo? best = null;
        try
        {
            var options = new EnumerationOptions
            {
                RecurseSubdirectories = true,
                MaxRecursionDepth = MaxDepth,
                IgnoreInaccessible = true,
                ReturnSpecialDirectories = false,
            };
            foreach (var path in Directory.EnumerateFiles(folder, "*.exe", options))
            {
                var name = Path.GetFileNameWithoutExtension(path);
                if (NotTheGame().IsMatch(name)) continue;
                var info = new FileInfo(path);
                if (best is null || info.Length > best.Length) best = info;
            }
        }
        catch { /* unreadable folder */ }

        return best;
    }

    // ---- where launchers keep games ----

    public static IReadOnlyList<GameRoot> DefaultRoots()
    {
        var roots = new List<GameRoot>();
        roots.AddRange(SteamRoots());
        roots.AddRange(EpicRoots());

        var drives = DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady).Select(d => d.Name).ToList();
        foreach (var drive in drives)
        {
            var pf = new[] { Path.Combine(drive, "Program Files"), Path.Combine(drive, "Program Files (x86)") };
            foreach (var p in pf)
            {
                roots.Add(new GameRoot("EA", Path.Combine(p, "EA Games")));
                roots.Add(new GameRoot("EA", Path.Combine(p, "Electronic Arts")));
                roots.Add(new GameRoot("Ubisoft", Path.Combine(p, "Ubisoft", "Ubisoft Game Launcher", "games")));
                roots.Add(new GameRoot("Riot", Path.Combine(p, "Riot Games")));
                roots.Add(new GameRoot("Battle.net", Path.Combine(p, "Battle.net")));
            }

            roots.Add(new GameRoot("Riot", Path.Combine(drive, "Riot Games")));
            roots.Add(new GameRoot("Garena", Path.Combine(drive, "Garena")));
            roots.Add(new GameRoot("Garena", Path.Combine(drive, "Garena", "Games")));
            roots.Add(new GameRoot("Games", Path.Combine(drive, "Games")));
            roots.Add(new GameRoot("Games", Path.Combine(drive, "Game")));
        }

        return roots;
    }

    private static IEnumerable<GameRoot> SteamRoots()
    {
        string? steam = null;
        try
        {
            steam = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam")?.GetValue("SteamPath") as string;
        }
        catch { }

        if (string.IsNullOrEmpty(steam)) yield break;
        steam = steam.Replace('/', '\\');
        yield return new GameRoot("Steam", Path.Combine(steam, "steamapps", "common"));

        // Extra library folders: "path" entries of libraryfolders.vdf.
        var vdf = Path.Combine(steam, "steamapps", "libraryfolders.vdf");
        string text;
        try { text = File.Exists(vdf) ? File.ReadAllText(vdf) : ""; }
        catch { yield break; }

        foreach (Match m in Regex.Matches(text, "\"path\"\\s+\"([^\"]+)\""))
        {
            var lib = m.Groups[1].Value.Replace(@"\\", @"\");
            yield return new GameRoot("Steam", Path.Combine(lib, "steamapps", "common"));
        }
    }

    private static IEnumerable<GameRoot> EpicRoots()
    {
        var manifests = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "Epic", "EpicGamesLauncher", "Data", "Manifests");
        if (!Directory.Exists(manifests)) yield break;

        IEnumerable<string> files;
        try { files = Directory.EnumerateFiles(manifests, "*.item").ToList(); }
        catch { yield break; }

        foreach (var file in files)
        {
            string? location = null;
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(file));
                location = doc.RootElement.TryGetProperty("InstallLocation", out var p) ? p.GetString() : null;
            }
            catch { }

            if (!string.IsNullOrEmpty(location)) yield return new GameRoot("Epic", location, IsGameFolder: true);
        }
    }
}
