using System.Diagnostics;
using HezbClean.Booster.Core.Processes;
using Microsoft.Win32;

namespace HezbClean.Booster.Platform.Startup;

public enum StartupKind { RunKey, StartupFolder }

/// <summary>
/// One place Windows starts apps from. <c>Approved</c> is the StartupApproved key Task Manager uses, so a switch
/// made here shows up in Task Manager and the other way round.
/// </summary>
public sealed record StartupSource(string Label, StartupKind Kind, RegistryKey Root, RegistryView View, string Path,
    RegistryKey ApprovedRoot, string ApprovedPath, string? Folder = null, bool NeedsAdmin = false);

public sealed record StartupEntry(string Id, string Name, string Command, string SourceLabel, bool Enabled,
    bool Locked, string? LockReason, bool NeedsAdmin);

/// <summary>
/// Lists apps that start with Windows and switches them on or off the way Task Manager does (StartupApproved),
/// so nothing is deleted. Windows components, antivirus, audio, touchpad and input-method entries are listed but
/// locked (spec 8.4).
/// </summary>
public sealed class StartupManager
{
    private readonly IReadOnlyList<StartupSource> _sources;
    private readonly ProcessRules _rules;

    public StartupManager(ProcessRules rules) : this(rules, DefaultSources()) { }

    internal StartupManager(ProcessRules rules, IReadOnlyList<StartupSource> sources)
    {
        _rules = rules;
        _sources = sources;
    }

    public static IReadOnlyList<StartupSource> DefaultSources()
    {
        const string run = @"Software\Microsoft\Windows\CurrentVersion\Run";
        const string approved = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\";
        var cu = Registry.CurrentUser;
        var lm = Registry.LocalMachine;
        return
        [
            new("Registry (user)", StartupKind.RunKey, cu, RegistryView.Default, run, cu, approved + "Run"),
            new("Registry (all users)", StartupKind.RunKey, lm, RegistryView.Registry64, run, lm, approved + "Run", NeedsAdmin: true),
            new("Registry (all users, 32-bit)", StartupKind.RunKey, lm, RegistryView.Registry32, run, lm, approved + "Run32", NeedsAdmin: true),
            new("Startup folder (user)", StartupKind.StartupFolder, cu, RegistryView.Default, "", cu, approved + "StartupFolder",
                Environment.GetFolderPath(Environment.SpecialFolder.Startup)),
            new("Startup folder (all users)", StartupKind.StartupFolder, lm, RegistryView.Registry64, "", lm, approved + "StartupFolder",
                Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup), NeedsAdmin: true),
        ];
    }

    public IReadOnlyList<StartupEntry> List()
    {
        var result = new List<StartupEntry>();
        foreach (var source in _sources)
        {
            try { result.AddRange(ListSource(source)); }
            catch { /* unreadable source: skip it, the others still list */ }
        }

        return result.OrderBy(e => e.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    /// <summary>Turns an entry on or off. Throws when Windows refuses (missing admin rights) or the entry is locked.</summary>
    public void SetEnabled(string id, bool enabled)
    {
        var entry = List().FirstOrDefault(e => e.Id == id) ?? throw new InvalidOperationException("Entry not found");
        if (entry.Locked) throw new InvalidOperationException(entry.LockReason ?? "Entry is protected");

        var (source, name) = Split(id);
        using var approved = source.ApprovedRoot.CreateSubKey(source.ApprovedPath, true);
        approved.SetValue(name, enabled ? EnabledBytes() : DisabledBytes(), RegistryValueKind.Binary);
    }

    // ---- listing ----

    private IEnumerable<StartupEntry> ListSource(StartupSource source)
    {
        if (source.Kind == StartupKind.RunKey)
        {
            using var baseKey = RegistryKey.OpenBaseKey(HiveOf(source.Root), source.View);
            using var key = baseKey.OpenSubKey(source.Path);
            if (key is null) yield break;
            foreach (var name in key.GetValueNames().Where(n => n.Length > 0))
            {
                var command = key.GetValue(name)?.ToString() ?? "";
                yield return Build(source, name, command, ExeOf(command));
            }

            yield break;
        }

        if (source.Folder is null || !Directory.Exists(source.Folder)) yield break;
        foreach (var file in Directory.EnumerateFiles(source.Folder).Where(f => !f.EndsWith("desktop.ini", StringComparison.OrdinalIgnoreCase)))
            yield return Build(source, Path.GetFileName(file), file, file);
    }

    private StartupEntry Build(StartupSource source, string name, string command, string? exe)
    {
        var (locked, reason) = IsProtected(name, exe);
        return new StartupEntry(
            Id: IdOf(source, name),
            Name: Path.GetFileNameWithoutExtension(name) is { Length: > 0 } n && source.Kind == StartupKind.StartupFolder ? n : name,
            Command: command,
            SourceLabel: source.Label,
            Enabled: IsEnabled(source, name),
            Locked: locked,
            LockReason: reason,
            NeedsAdmin: source.NeedsAdmin);
    }

    private (bool Locked, string? Reason) IsProtected(string name, string? exe)
    {
        var key = ProcessRules.NormalizeName(Path.GetFileNameWithoutExtension(exe ?? name));
        var entryKey = ProcessRules.NormalizeName(name);

        if (!string.IsNullOrEmpty(exe))
        {
            var windir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            if (exe.StartsWith(windir + "\\", StringComparison.OrdinalIgnoreCase)) return (true, "Windows");
        }

        // Entries Windows itself registers (Security Center, OneDrive excluded: that one is a user app).
        if (entryKey is "securityhealth" or "windowsdefender") return (true, "Security");
        if (_rules.ProtectedNames.Contains(key) || _rules.ProtectedNames.Contains(entryKey)) return (true, "System");
        if (_rules.ImeNames.Contains(key) || _rules.ImeNames.Contains(entryKey)) return (true, "Input");
        if (_rules.AntiCheatNames.Contains(key)) return (true, "AntiCheat");

        if (!string.IsNullOrEmpty(exe) && File.Exists(exe))
        {
            try
            {
                var company = FileVersionInfo.GetVersionInfo(exe).CompanyName;
                if (!string.IsNullOrEmpty(company)
                    && _rules.ProtectedCompanies.Any(c => company.Contains(c, StringComparison.OrdinalIgnoreCase)))
                    return (true, "Driver");
            }
            catch { }
        }

        return (false, null);
    }

    // ---- StartupApproved ----

    private static bool IsEnabled(StartupSource source, string name)
    {
        using var baseKey = RegistryKey.OpenBaseKey(HiveOf(source.ApprovedRoot), RegistryView.Default);
        using var key = baseKey.OpenSubKey(source.ApprovedPath);
        if (key?.GetValue(name) is not byte[] data || data.Length == 0) return true; // no record = enabled
        return (data[0] & 1) == 0; // 02 / 06 enabled, 03 disabled
    }

    private static byte[] EnabledBytes()
    {
        var b = new byte[12];
        b[0] = 0x02;
        return b;
    }

    private static byte[] DisabledBytes()
    {
        var b = new byte[12];
        b[0] = 0x03;
        BitConverter.GetBytes(DateTime.UtcNow.ToFileTimeUtc()).CopyTo(b, 4);
        return b;
    }

    // ---- ids and parsing ----

    private static string IdOf(StartupSource source, string name) => source.Label + "|" + name;

    private (StartupSource Source, string Name) Split(string id)
    {
        var i = id.IndexOf('|');
        var label = id[..i];
        return (_sources.First(s => s.Label == label), id[(i + 1)..]);
    }

    /// <summary>Executable path from a Run value: quoted, or up to ".exe", or the whole text.</summary>
    internal static string? ExeOf(string command)
    {
        var c = Environment.ExpandEnvironmentVariables(command.Trim());
        if (c.Length == 0) return null;
        if (c[0] == '"')
        {
            var end = c.IndexOf('"', 1);
            return end > 1 ? c[1..end] : null;
        }

        var exe = c.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
        return exe >= 0 ? c[..(exe + 4)] : c.Split(' ')[0];
    }

    private static RegistryHive HiveOf(RegistryKey key) => key.Name switch
    {
        var n when n.StartsWith("HKEY_LOCAL_MACHINE", StringComparison.Ordinal) => RegistryHive.LocalMachine,
        var n when n.StartsWith("HKEY_USERS", StringComparison.Ordinal) => RegistryHive.Users,
        _ => RegistryHive.CurrentUser,
    };
}
