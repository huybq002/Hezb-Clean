namespace HezbClean.Booster.Core.Engine;

/// <summary>
/// Read-only view of running processes. Implementations must never open a handle to a game
/// process (anti-cheat): liveness comes from ETW/process snapshots only.
/// </summary>
public interface IProcessLiveness
{
    bool IsAlive(int pid);
    IReadOnlyList<(int Pid, string ExePath)> Snapshot();
}
