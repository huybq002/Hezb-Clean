using System.Text.Json;

namespace HezbClean.Booster.Core.Configuration;

public sealed class SettingsStore(string path)
{
    public Settings LoadOrCreate(Func<Settings> factory)
    {
        if (!File.Exists(path)) return factory();
        try
        {
            var s = JsonSerializer.Deserialize(File.ReadAllText(path), CoreJsonContext.Default.Settings);
            if (s is not null) return s;
        }
        catch (JsonException) { }
        File.Move(path, path + ".bak", overwrite: true);
        return factory();
    }

    /// <summary>Atomic: write temp file then File.Move(overwrite).</summary>
    public void Save(Settings s)
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(path))!;
        Directory.CreateDirectory(dir);
        var tmp = Path.Combine(dir, Path.GetFileName(path) + "." + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            File.WriteAllText(tmp, JsonSerializer.Serialize(s, CoreJsonContext.Default.Settings));
            File.Move(tmp, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(tmp)) File.Delete(tmp);
        }
    }
}
