using System.Text.Json;

namespace HezbClean.Booster.Core.Processes;

/// <summary>Name lists driving ProcessClassifier. Names are lower-case, no ".exe".</summary>
public sealed class ProcessRules
{
    private const string ResourceSuffix = "process-rules.json";

    private readonly HashSet<string> _windowless;

    public IReadOnlySet<string> ProtectedNames { get; }
    public IReadOnlyList<string> ProtectedCompanies { get; }
    public IReadOnlySet<string> ImeNames { get; }
    public IReadOnlySet<string> LauncherNames { get; }
    public IReadOnlySet<string> AntiCheatNames { get; }
    public IReadOnlySet<string> DefaultAutoClose { get; }

    private sealed class Dto
    {
        public List<string>? ProtectedNames { get; set; }
        public List<string>? ProtectedCompanies { get; set; }
        public List<string>? ImeNames { get; set; }
        public List<string>? LauncherNames { get; set; }
        public List<string>? AntiCheatNames { get; set; }
        public List<string>? DefaultAutoClose { get; set; }
        public List<string>? WindowlessNames { get; set; }
    }

    private ProcessRules(Dto d)
    {
        ProtectedNames = Names(d.ProtectedNames);
        ImeNames = Names(d.ImeNames);
        LauncherNames = Names(d.LauncherNames);
        AntiCheatNames = Names(d.AntiCheatNames);
        DefaultAutoClose = Names(d.DefaultAutoClose);
        _windowless = Names(d.WindowlessNames);
        ProtectedCompanies = (d.ProtectedCompanies ?? []).Where(c => !string.IsNullOrWhiteSpace(c)).ToList();
    }

    private static HashSet<string> Names(IEnumerable<string>? src)
        => new((src ?? []).Select(NormalizeName).Where(n => n.Length > 0), StringComparer.Ordinal);

    /// <summary>Lower-case, trimmed, trailing ".exe" removed. Empty string for null/blank.</summary>
    public static string NormalizeName(string? name)
    {
        var n = (name ?? "").Trim().ToLowerInvariant();
        if (n.EndsWith(".exe", StringComparison.Ordinal)) n = n[..^4].TrimEnd();
        return n;
    }

    public bool IsWindowless(string name) => _windowless.Contains(NormalizeName(name));

    public static ProcessRules LoadEmbedded()
    {
        var asm = typeof(ProcessRules).Assembly;
        var res = asm.GetManifestResourceNames().SingleOrDefault(n => n.EndsWith(ResourceSuffix, StringComparison.Ordinal))
            ?? throw new InvalidOperationException("Embedded resource process-rules.json not found.");
        using var s = asm.GetManifestResourceStream(res)!;
        var dto = JsonSerializer.Deserialize<Dto>(s, new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
            ?? throw new InvalidOperationException("process-rules.json is empty.");
        return new ProcessRules(dto);
    }
}
