namespace HezbClean.Booster.Core.Configuration;

public enum ThermalMode { Performance, Balanced, Cool }

public sealed class GameEntry
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string ExePath { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public bool IsTrigger { get; set; } = true;
    public Dictionary<string, bool> TweakOverrides { get; set; } = new();
}

public sealed class Settings
{
    public int SchemaVersion { get; set; } = 1;
    public List<GameEntry> Games { get; set; } = new();
    public Dictionary<string, bool> TweakEnabled { get; set; } = new();
    public ThermalMode ThermalMode { get; set; }
    public string PingTarget { get; set; } = "1.1.1.1";
    public bool PingEnabled { get; set; } = true;
    public List<string> AutoCloseAdded { get; set; } = new();
    public List<string> AutoCloseRemoved { get; set; } = new();
}
