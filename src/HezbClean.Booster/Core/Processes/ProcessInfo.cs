namespace HezbClean.Booster.Core.Processes;

public sealed record ProcessInfo(int Pid, int ParentPid, string Name, string? ExePath, int SessionId,
    string? UserSid, bool IsService, bool SignedByMicrosoftWindows, string? CompanyName);

public sealed record ClassifyContext(IReadOnlySet<int> GameAndChildPids, IReadOnlySet<int> AudioPids,
    IReadOnlySet<string> AntivirusExeNames, string ConsoleUserSid,
    IReadOnlyList<string> AutoCloseAdded, IReadOnlyList<string> AutoCloseRemoved);
