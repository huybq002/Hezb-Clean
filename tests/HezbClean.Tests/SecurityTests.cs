using HezbClean.Core.Admin;
using HezbClean.Core.Security;
using Xunit;

namespace HezbClean.Tests;

public sealed class SecurityTests : IDisposable
{
    private readonly string _root;

    public SecurityTests()
    {
        _root = Path.Combine(@"H:\Projects\HezbClean\.test-temp", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, true);
        }
        catch
        {
            // test cleanup is best-effort
        }
    }

    [Theory]
    [InlineData("invoice.pdf.exe", FileContext.Sweep, "Sec.Reason.DoubleExtension")]
    [InlineData("photo.JPG.scr", FileContext.Sweep, "Sec.Reason.DoubleExtension")]
    [InlineData("invoice\u202Efdp.exe", FileContext.Sweep, "Sec.Reason.Rtlo")]
    [InlineData("screensaver.scr", FileContext.Sweep, "Sec.Reason.RiskyExtension")]
    [InlineData("run.vbs", FileContext.Startup, "Sec.Reason.StartupScript")]
    [InlineData("svchost.exe", FileContext.AppDataRoot, "Sec.Reason.AppDataRootExe")]
    public void EvaluateFile_FlagsSuspiciousNames(string name, FileContext context, string reason)
    {
        Assert.Equal(reason, HeuristicRules.EvaluateFile(name, context)?.ReasonKey);
    }

    [Theory]
    [InlineData("setup.exe", FileContext.Sweep)]
    [InlineData("report.pdf", FileContext.Sweep)]
    [InlineData("v1.2.3.exe", FileContext.Sweep)]
    [InlineData("desktop.ini", FileContext.Startup)]
    [InlineData("App.lnk", FileContext.Startup)]
    [InlineData("settings.json", FileContext.AppDataRoot)]
    public void EvaluateFile_IgnoresOrdinaryFiles(string name, FileContext context)
    {
        Assert.Null(HeuristicRules.EvaluateFile(name, context));
    }

    [Fact]
    public void EvaluateAutorun_FlagsTempScriptHostPowerShellAndOrphans()
    {
        var roots = new[] { @"C:\Users\u\AppData\Local\Temp" };

        Assert.Equal("Sec.Reason.AutorunTemp", HeuristicRules.EvaluateAutorun(
            @"C:\Users\u\AppData\Local\Temp\x\upd.exe", @"C:\Users\u\AppData\Local\Temp\x\upd.exe", true, roots)?.ReasonKey);
        Assert.Equal("Sec.Reason.AutorunScriptHost", HeuristicRules.EvaluateAutorun(
            @"C:\Windows\System32\wscript.exe //B C:\a.vbs", @"C:\Windows\System32\wscript.exe", true, roots)?.ReasonKey);
        Assert.Equal("Sec.Reason.AutorunPowerShell", HeuristicRules.EvaluateAutorun(
            "powershell.exe -w hidden -enc SQBFAFgA", @"C:\Windows\System32\WindowsPowerShell\v1.0\powershell.exe", true, roots)?.ReasonKey);
        Assert.Equal("Sec.Reason.AutorunOrphan", HeuristicRules.EvaluateAutorun(
            @"C:\Program Files\Gone\gone.exe", @"C:\Program Files\Gone\gone.exe", false, roots)?.ReasonKey);
        Assert.Null(HeuristicRules.EvaluateAutorun(
            @"""C:\Program Files\App\app.exe"" --tray", @"C:\Program Files\App\app.exe", true, roots));
    }

    [Theory]
    [InlineData(@"file:_C:\Users\u\Downloads\bad.exe", @"C:\Users\u\Downloads\bad.exe")]
    [InlineData(@"containerfile:_C:\Users\u\a.zip", @"C:\Users\u\a.zip")]
    [InlineData(@"file:_C:\Users\u\a.zip->inner.exe", @"C:\Users\u\a.zip")]
    [InlineData(@"webfile:_C:\Users\u\x.exe|http://evil.example/x|pid:42", @"C:\Users\u\x.exe")]
    [InlineData(@"process:_pid:1234,ProcessStart:1", null)]
    [InlineData(@"regkey:_HKLM\Software\Bad", null)]
    public void TryGetResourceFile_ExtractsDeletablePaths(string resource, string? expected)
    {
        Assert.Equal(expected, DefenderClient.TryGetResourceFile(resource));
    }

    [Fact]
    public void ParseThreats_KeepsActionableAndBlocksSystemOrNonFile()
    {
        const string json = """
        {"Threats":[
          {"ThreatID":1,"ThreatName":"Trojan:Win32/Active","SeverityID":5,"IsActive":true,"Resources":["file:_C:\\Users\\u\\Downloads\\bad.exe"]},
          {"ThreatID":2,"ThreatName":"Old:Quarantined","SeverityID":4,"IsActive":false,"Resources":["file:_C:\\Users\\u\\old.exe"]},
          {"ThreatID":3,"ThreatName":"Sys:InWindows","SeverityID":2,"IsActive":true,"Resources":["file:_C:\\Windows\\System32\\evil.dll"]},
          {"ThreatID":4,"ThreatName":"Proc:Only","SeverityID":1,"IsActive":true,"Resources":"process:_pid:7"}
        ],
        "Detections":[
          {"ThreatID":1,"ThreatStatusID":1},
          {"ThreatID":2,"ThreatStatusID":3},
          {"ThreatID":3,"ThreatStatusID":103},
          {"ThreatID":4,"ThreatStatusID":1}
        ]}
        """;

        var threats = DefenderClient.ParseThreats(json, @"C:\Windows");

        Assert.Equal(new[] { "d-1", "d-3", "d-4" }, threats.Select(threat => threat.Id));

        var active = threats.Single(threat => threat.Id == "d-1");
        Assert.True(active.CanRemove);
        Assert.Equal(ThreatSeverity.Severe, active.Severity);
        Assert.Equal(new[] { @"C:\Users\u\Downloads\bad.exe" }, active.FilesToDelete);

        var system = threats.Single(threat => threat.Id == "d-3");
        Assert.False(system.CanRemove);
        Assert.Equal("Sec.Blocked.SystemLocation", system.BlockedReasonKey);
        Assert.Empty(system.FilesToDelete);

        var processOnly = threats.Single(threat => threat.Id == "d-4");
        Assert.False(processOnly.CanRemove);
        Assert.Equal(ThreatKind.Other, processOnly.Kind);
    }

    [Fact]
    public void ParseThreats_ReadsFilesFromDetections_AsRealDefenderReturnsThem()
    {
        // Captured shape from a real machine: Get-MpThreat has Resources = null,
        // the files are only on the detections; an old quarantined sighting of
        // the same threat sits next to the new, still actionable one.
        const string json = """
        {"Threats":[
          {"ThreatID":7,"ThreatName":"Virus:DOS/EICAR_Test_File","SeverityID":5,"IsActive":true,"Resources":null},
          {"ThreatID":8,"ThreatName":"Old:AllHandled","SeverityID":4,"IsActive":true,"Resources":null}
        ],
        "Detections":[
          {"ThreatID":7,"ThreatStatusID":3,"Resources":["file:_C:\\Users\\u\\old\\eicar.txt"]},
          {"ThreatID":7,"ThreatStatusID":1,"Resources":["file:_C:\\Users\\u\\new\\eicar.txt"]},
          {"ThreatID":8,"ThreatStatusID":4,"Resources":["file:_C:\\Users\\u\\gone.exe"]}
        ]}
        """;

        var threats = DefenderClient.ParseThreats(json, @"C:\Windows");

        var eicar = Assert.Single(threats);
        Assert.Equal("d-7", eicar.Id);
        Assert.True(eicar.CanRemove);
        Assert.Equal(ThreatKind.File, eicar.Kind);
        Assert.Equal(new[] { @"C:\Users\u\new\eicar.txt" }, eicar.FilesToDelete);
        Assert.Equal(@"C:\Users\u\new\eicar.txt", eicar.Path);
    }

    [Fact]
    public void ParseThreats_HidesActiveDetectionWhoseFileIsAlreadyGone()
    {
        const string json = """
        {"Threats":[{"ThreatID":1,"ThreatName":"X","SeverityID":4,"IsActive":true,"Resources":null}],
         "Detections":[{"ThreatID":1,"ThreatStatusID":1,"Resources":["file:_C:\\Users\\u\\deleted.exe"]}]}
        """;

        Assert.Empty(DefenderClient.ParseThreats(json, @"C:\Windows", fileExists: _ => false));
        Assert.Single(DefenderClient.ParseThreats(json, @"C:\Windows", fileExists: _ => true));
        // Without an existence check the item is kept (pure parsing).
        Assert.Single(DefenderClient.ParseThreats(json, @"C:\Windows"));
    }

    [Fact]
    public void ParseThreats_KeepsNonFileResourcesAsNotRemovable()
    {
        const string json = """
        {"Threats":[{"ThreatID":2,"ThreatName":"Proc","SeverityID":2,"IsActive":true,"Resources":null}],
         "Detections":[{"ThreatID":2,"ThreatStatusID":1,"Resources":["process:_pid:77","file:_C:\\gone.exe"]}]}
        """;

        var threat = Assert.Single(DefenderClient.ParseThreats(json, @"C:\Windows", fileExists: _ => false));
        Assert.False(threat.CanRemove);
        Assert.Equal(ThreatKind.Other, threat.Kind);
    }

    [Fact]
    public void Validator_RejectsUnsafeThreatTargets()
    {
        static string? Validate(AdminOperation operation, params string[] paths)
            => AdminJobValidator.Validate(new AdminJob("t-1", new[] { new AdminOperationRequest(operation, Paths: paths) }));

        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

        Assert.Null(Validate(AdminOperation.DeleteThreatFiles, Path.Combine(profile, "Downloads", "bad.exe")));
        Assert.NotNull(Validate(AdminOperation.DeleteThreatFiles, Path.Combine(windows, "System32", "kernel32.dll")));
        Assert.NotNull(Validate(AdminOperation.DeleteThreatFiles, profile));
        Assert.NotNull(Validate(AdminOperation.DeleteThreatFiles, @"relative\bad.exe"));
        Assert.NotNull(Validate(AdminOperation.DeleteThreatFiles, @"C:\Users\*\bad.exe"));
        Assert.NotNull(Validate(AdminOperation.DeleteThreatFiles));

        Assert.Null(Validate(AdminOperation.DeleteAutorunValues, @"HKLM\Software\Microsoft\Windows\CurrentVersion\Run|Bad"));
        Assert.NotNull(Validate(AdminOperation.DeleteAutorunValues, @"HKLM\Software\Microsoft\Windows NT\CurrentVersion\Winlogon|Shell"));
        Assert.NotNull(Validate(AdminOperation.DeleteAutorunValues, @"HKCR\Software\Microsoft\Windows\CurrentVersion\Run|Bad"));
    }

    [Fact]
    public void HeuristicScanner_FindsPlantedFilesAndAutoruns()
    {
        var temp = Directory.CreateDirectory(Path.Combine(_root, "Temp")).FullName;
        var startup = Directory.CreateDirectory(Path.Combine(_root, "Startup")).FullName;
        var appData = Directory.CreateDirectory(Path.Combine(_root, "AppData")).FullName;
        var nested = Directory.CreateDirectory(Path.Combine(temp, "a", "b")).FullName;

        File.WriteAllText(Path.Combine(nested, "scan.pdf.exe"), "x");
        File.WriteAllText(Path.Combine(temp, "setup.exe"), "x");
        File.WriteAllText(Path.Combine(startup, "boot.vbs"), "x");
        File.WriteAllText(Path.Combine(startup, "desktop.ini"), "x");
        File.WriteAllText(Path.Combine(appData, "winupdate.exe"), "x");
        var dropped = Path.Combine(temp, "dropper.exe");
        File.WriteAllText(dropped, "x");

        var options = new HeuristicScanOptions(
            new[] { temp },
            new[] { startup },
            new[] { appData },
            new[] { temp },
            () => new[]
            {
                new AutorunEntry(new RegistryValueRef("HKCU", @"Software\Microsoft\Windows\CurrentVersion\Run", "Dropper"), $"\"{dropped}\" /silent"),
                new AutorunEntry(new RegistryValueRef("HKCU", @"Software\Microsoft\Windows\CurrentVersion\Run", "Good"), "\"C:\\Windows\\explorer.exe\"")
            });

        var threats = HeuristicScanner.Scan(options, null, CancellationToken.None);

        Assert.Equal(threats.Count, threats.Select(threat => threat.Id).Distinct().Count());
        Assert.Contains(threats, threat => threat.Name == "scan.pdf.exe" && threat.ReasonKey == "Sec.Reason.DoubleExtension");
        Assert.Contains(threats, threat => threat.Name == "boot.vbs" && threat.ReasonKey == "Sec.Reason.StartupScript");
        Assert.Contains(threats, threat => threat.Name == "winupdate.exe" && threat.ReasonKey == "Sec.Reason.AppDataRootExe");

        var autorun = Assert.Single(threats, threat => threat.Kind == ThreatKind.Autorun);
        Assert.Equal("Dropper", autorun.Name);
        Assert.Equal("Sec.Reason.AutorunTemp", autorun.ReasonKey);
        Assert.Equal(new[] { dropped }, autorun.FilesToDelete);

        Assert.DoesNotContain(threats, threat => threat.Name is "setup.exe" or "desktop.ini");
    }

    [Fact]
    public async Task ThreatRemover_DeletesSelectedFilesAndRefusesBlockedThreats()
    {
        var bad = Path.Combine(_root, "bad.pdf.exe");
        File.WriteAllText(bad, "x");
        File.SetAttributes(bad, FileAttributes.ReadOnly | FileAttributes.Hidden);
        var keep = Path.Combine(_root, "keep.txt");
        File.WriteAllText(keep, "x");

        var removable = new ThreatItem("h-0", ThreatSource.Heuristic, ThreatKind.File, ThreatSeverity.High,
            "bad.pdf.exe", bad, "Sec.Reason.DoubleExtension", null, new[] { bad }, null, true);
        var blocked = new ThreatItem("d-9", ThreatSource.Defender, ThreatKind.File, ThreatSeverity.High,
            "Sys", keep, "Sec.Reason.Defender", null, Array.Empty<string>(), null, false, "Sec.Blocked.SystemLocation");

        var results = await new ThreatRemover(adminRunner: null).RemoveAsync(new[] { removable, blocked }, CancellationToken.None);

        Assert.True(results.Single(result => result.Threat == removable).Success);
        Assert.False(File.Exists(bad));

        var refused = results.Single(result => result.Threat == blocked);
        Assert.False(refused.Success);
        Assert.Equal("Sec.Blocked.SystemLocation", refused.Error);
        Assert.True(File.Exists(keep));
    }

    [Theory]
    [InlineData(SecurityScanMode.Quick, null, "-Scan -ScanType 1")]
    [InlineData(SecurityScanMode.Full, null, "-Scan -ScanType 2")]
    [InlineData(SecurityScanMode.Custom, @"C:\Users\u\Downloads\", "-Scan -ScanType 3 -File \"C:\\Users\\u\\Downloads\"")]
    [InlineData(SecurityScanMode.Custom, @"D:", @"-Scan -ScanType 3 -File D:\")]
    [InlineData(SecurityScanMode.Custom, @"relative\dir", null)]
    [InlineData(SecurityScanMode.Custom, "C:\\a\" -x", null)]
    [InlineData(SecurityScanMode.Custom, null, null)]
    public void BuildScanArguments_MapsModes(SecurityScanMode mode, string? path, string? expected)
    {
        Assert.Equal(expected, DefenderClient.BuildScanArguments(new SecurityScanRequest(mode, path)));
    }

    [Fact]
    public void ForRequest_QuickIsShallowAndCustomSweepsOnlyThePath()
    {
        var baseline = new HeuristicScanOptions(
            new[] { @"C:\t" }, new[] { @"C:\s" }, new[] { @"C:\a" }, new[] { @"C:\t" },
            () => new[] { new AutorunEntry(new RegistryValueRef("HKCU", "k", "v"), "x") });

        var quick = HeuristicScanOptions.ForRequest(new SecurityScanRequest(SecurityScanMode.Quick), baseline);
        Assert.Equal(1, quick.MaxSweepDepth);
        Assert.Equal(baseline.StartupRoots, quick.StartupRoots);

        var full = HeuristicScanOptions.ForRequest(new SecurityScanRequest(SecurityScanMode.Full), baseline);
        Assert.Same(baseline, full);

        var custom = HeuristicScanOptions.ForRequest(new SecurityScanRequest(SecurityScanMode.Custom, @"D:\x"), baseline);
        Assert.Equal(new[] { @"D:\x" }, custom.SweepRoots);
        Assert.Empty(custom.StartupRoots);
        Assert.Empty(custom.AppDataRoots);
        Assert.Empty(custom.ReadAutoruns());
    }

    [Fact]
    public void HeuristicScanner_CustomScanOfSingleFile()
    {
        var file = Path.Combine(_root, "cv.docx.exe");
        File.WriteAllText(file, "x");
        var options = HeuristicScanOptions.ForRequest(
            new SecurityScanRequest(SecurityScanMode.Custom, file),
            HeuristicScanOptions.Default());

        var threat = Assert.Single(HeuristicScanner.Scan(options, null, CancellationToken.None));
        Assert.Equal(file, threat.Path);
    }

    [Fact]
    public void ParseFailures_ReadsFileAndRegistryTargets()
    {
        var result = new AdminJobResult("j", false, new[]
        {
            new AdminOperationResult(AdminOperation.DeleteAutorunValues, false, "x",
                "ok|HKLM\\Software\\Microsoft\\Windows\\CurrentVersion\\Run|A\r\nfail|HKLM\\Software\\Microsoft\\Windows\\CurrentVersion\\Run|B|denied\r\n"),
            new AdminOperationResult(AdminOperation.DeleteThreatFiles, false, "x",
                "fail|C:\\x\\bad.exe|in use\r\nok|C:\\x\\ok.exe\r\n")
        }, string.Empty);

        var failures = ThreatRemover.ParseFailures(result);

        Assert.Equal(2, failures.Count);
        Assert.Equal("denied", failures[@"HKLM\Software\Microsoft\Windows\CurrentVersion\Run|B"]);
        Assert.Equal("in use", failures[@"C:\x\bad.exe"]);
    }
}
