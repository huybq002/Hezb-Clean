using System.Text.Json;
using HezbClean.Booster.Core.Hardware;
using HezbClean.Booster.Core.Tweaks;
using Microsoft.Extensions.Logging;
using Microsoft.Win32;

namespace HezbClean.Booster.Platform.Tweaks;

internal sealed record GameModePayload(int? OldValue);

/// <summary>
/// B9: makes sure Windows Game Mode is on for the current user
/// (<c>HKCU\Software\Microsoft\GameBar\AutoGameModeEnabled = 1</c>). Persistent and reversible; restore only
/// touches the value if it still holds what this tweak wrote.
/// </summary>
public sealed class GameModeTweak : ITweak
{
    public const string DefaultPath = @"Software\Microsoft\GameBar";
    private const string ValueName = "AutoGameModeEnabled";

    private readonly RegistryKey _root;
    private readonly string _path;
    private readonly ILogger<GameModeTweak>? _log;

    public GameModeTweak(ILogger<GameModeTweak>? log = null) : this(Registry.CurrentUser, DefaultPath, log) { }

    /// <summary>Test seam: GameBar-shaped tree under another root (not disposed here).</summary>
    internal GameModeTweak(RegistryKey root, string path, ILogger<GameModeTweak>? log = null)
    {
        _root = root;
        _path = path;
        _log = log;
    }

    public TweakInfo Info { get; } = new("boost.gamemode", TweakCategory.Boost, TweakScope.Persistent, RiskLevel.Low, false);

    public bool IsApplicable(HardwareProfile hw) => true;

    private int? Read()
    {
        using var key = _root.OpenSubKey(_path, false);
        return key?.GetValue(ValueName) is int v ? v : null;
    }

    public Task<TweakSnapshot> CaptureAsync(TweakContext ctx, CancellationToken ct) =>
        Task.FromResult(new TweakSnapshot(Info.Id, JsonSerializer.Serialize(new GameModePayload(Read())), ctx.ConsoleUserSid));

    public Task ApplyAsync(TweakContext ctx, CancellationToken ct)
    {
        using var key = _root.CreateSubKey(_path, true);
        key.SetValue(ValueName, 1, RegistryValueKind.DWord);
        return Task.CompletedTask;
    }

    public Task<RestoreResult> RestoreAsync(TweakSnapshot snapshot, CancellationToken ct)
    {
        try
        {
            var old = JsonSerializer.Deserialize<GameModePayload>(snapshot.PayloadJson)?.OldValue;
            var current = Read();
            if (current != 1) return Task.FromResult(current == old ? RestoreResult.Restored : RestoreResult.SkippedUserChanged);

            using var key = _root.OpenSubKey(_path, true);
            if (key is null) return Task.FromResult(RestoreResult.Restored);
            if (old is { } v) key.SetValue(ValueName, v, RegistryValueKind.DWord);
            else key.DeleteValue(ValueName, false);
            return Task.FromResult(RestoreResult.Restored);
        }
        catch (Exception e)
        {
            _log?.LogWarning(e, "Game Mode restore failed");
            return Task.FromResult(RestoreResult.Failed);
        }
    }
}
