using System.Text.Json;
using System.Text.Json.Serialization;
using HezbClean.Booster.Core.Hardware;
using HezbClean.Booster.Core.Tweaks;
using HezbClean.Booster.Platform.Users;
using Microsoft.Extensions.Logging;
using Microsoft.Win32;

namespace HezbClean.Booster.Platform.Tweaks;

/// <summary>Old values are null when the value did not exist.</summary>
internal sealed record GameDvrPayload(string Sid, int? OldGameDvrEnabled, int? OldAppCaptureEnabled);

[JsonSerializable(typeof(GameDvrPayload))]
internal sealed partial class GameDvrJsonContext : JsonSerializerContext;

public enum SettingRestoreAction { Unchanged, Write, Delete, UserChanged }

/// <summary>B6: turns off Game DVR / background capture for the console user (HKU\SID, no HKCU under SYSTEM).</summary>
public sealed class GameDvrTweak : ITweak
{
    private readonly ConsoleUser user;
    private readonly ILogger<GameDvrTweak>? log;
    private readonly RegistryKey usersRoot;

    public GameDvrTweak(ConsoleUser user, ILogger<GameDvrTweak>? log = null) : this(user, Registry.Users, log) { }

    /// <summary>Test seam: stands in for HKEY_USERS (a subkey named by the SID = loaded hive).</summary>
    internal GameDvrTweak(ConsoleUser user, RegistryKey usersRoot, ILogger<GameDvrTweak>? log = null)
    {
        this.user = user; this.usersRoot = usersRoot; this.log = log;
    }

    private const string StorePath = @"System\GameConfigStore";
    private const string StoreValue = "GameDVR_Enabled";
    private const string CapturePath = @"Software\Microsoft\Windows\CurrentVersion\GameDVR";
    private const string CaptureValue = "AppCaptureEnabled";
    private const int Applied = 0;
    /// <summary>Stand-in for a value that exists but is not a DWORD: never equals what we wrote or the old value.</summary>
    private const int NotDword = int.MinValue;

    public TweakInfo Info { get; } = new("boost.gamedvr", TweakCategory.Boost, TweakScope.Persistent, RiskLevel.Low, false);

    public bool IsApplicable(HardwareProfile hw) => true;

    /// <summary>Compare-based: only touch the value if it still holds what Apply wrote (0).</summary>
    internal static SettingRestoreAction Decide(int? current, int? old)
    {
        if (current == Applied)
            return old == Applied ? SettingRestoreAction.Unchanged
                 : old is null ? SettingRestoreAction.Delete : SettingRestoreAction.Write;
        return current == old ? SettingRestoreAction.Unchanged : SettingRestoreAction.UserChanged;
    }

    private string RequireSid() =>
        user.GetSid() is { Length: > 0 } sid ? sid : throw new InvalidOperationException("No console user");

    /// <summary>HKU\SID exists only while the user is logged on; never create anything under the root without this.</summary>
    private bool HiveLoaded(string sid)
    {
        using var h = usersRoot.OpenSubKey(sid, false);
        return h is not null;
    }

    private string RequireLoadedSid()
    {
        var sid = RequireSid();
        if (!HiveLoaded(sid)) throw new InvalidOperationException("User hive not loaded");
        return sid;
    }

    private int? Read(string sid, string path, string name)
    {
        using var k = usersRoot.OpenSubKey(sid + "\\" + path, false);
        return k?.GetValue(name) switch { null => null, int i => i, _ => NotDword };
    }

    private void WriteZero(string sid, string path, string name)
    {
        using var k = usersRoot.CreateSubKey(sid + "\\" + path, true);
        k.SetValue(name, Applied, RegistryValueKind.DWord);
    }

    public Task<TweakSnapshot> CaptureAsync(TweakContext ctx, CancellationToken ct)
    {
        var sid = RequireLoadedSid();
        var payload = new GameDvrPayload(sid, Read(sid, StorePath, StoreValue), Read(sid, CapturePath, CaptureValue));
        return Task.FromResult(new TweakSnapshot(Info.Id,
            JsonSerializer.Serialize(payload, GameDvrJsonContext.Default.GameDvrPayload), sid));
    }

    public Task ApplyAsync(TweakContext ctx, CancellationToken ct)
    {
        var sid = RequireLoadedSid();
        WriteZero(sid, StorePath, StoreValue);
        WriteZero(sid, CapturePath, CaptureValue);
        return Task.CompletedTask;
    }

    public Task<RestoreResult> RestoreAsync(TweakSnapshot snapshot, CancellationToken ct)
    {
        try
        {
            var p = JsonSerializer.Deserialize(snapshot.PayloadJson, GameDvrJsonContext.Default.GameDvrPayload)!;
            // Nobody logged on (hive unloaded): the values cannot be read, so the outcome is unknown.
            // Failed makes the engine keep the journal entry for a later retry.
            if (!HiveLoaded(p.Sid))
            {
                log?.LogWarning("Game DVR restore deferred: hive of {Sid} not loaded", p.Sid);
                return Task.FromResult(RestoreResult.Failed);
            }
            return Task.FromResult(PowerSettingCore.Aggregate([
                RestoreOne(p.Sid, StorePath, StoreValue, p.OldGameDvrEnabled),
                RestoreOne(p.Sid, CapturePath, CaptureValue, p.OldAppCaptureEnabled)]));
        }
        catch (Exception ex)
        {
            log?.LogWarning(ex, "Game DVR restore failed");
            return Task.FromResult(RestoreResult.Failed);
        }
    }

    private RestoreResult RestoreOne(string sid, string path, string name, int? old)
    {
        try
        {
            switch (Decide(Read(sid, path, name), old))
            {
                case SettingRestoreAction.Write:
                {
                    using var k = usersRoot.CreateSubKey(sid + "\\" + path, true);
                    k.SetValue(name, old!.Value, RegistryValueKind.DWord);
                    return RestoreResult.Restored;
                }
                case SettingRestoreAction.Delete:
                {
                    using var k = usersRoot.OpenSubKey(sid + "\\" + path, true);
                    k?.DeleteValue(name, false);
                    return RestoreResult.Restored;
                }
                case SettingRestoreAction.Unchanged: return RestoreResult.Restored;
                default: return RestoreResult.SkippedUserChanged;
            }
        }
        catch (Exception ex)
        {
            log?.LogWarning(ex, "Game DVR restore step failed for {Value}", name);
            return RestoreResult.Failed;
        }
    }
}
