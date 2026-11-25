using FluentAssertions;
using HezbClean.Booster.Core.Processes;

namespace HezbClean.Tests.Booster;

public class ProcessClassifierTests
{
    private const string Me = "S-1-5-21-1-2-3-1001";
    private static readonly ProcessRules Rules = ProcessRules.LoadEmbedded();
    private static readonly ProcessClassifier Sut = new(Rules);

    private static ProcessInfo P(string name, string? exe = "C:\\Prog\\x.exe", int pid = 100, int session = 1,
        string? sid = Me, bool service = false, bool msSigned = false, string? company = null)
        => new(pid, 4, name, exe, session, sid, service, msSigned, company);

    private static ClassifyContext Ctx(IEnumerable<string>? added = null, IEnumerable<string>? removed = null,
        IEnumerable<string>? av = null, IEnumerable<int>? game = null, IEnumerable<int>? audio = null)
        => new(new HashSet<int>(game ?? []), new HashSet<int>(audio ?? []),
            new HashSet<string>(av ?? [], StringComparer.OrdinalIgnoreCase), Me,
            (added ?? []).ToList(), (removed ?? []).ToList());

    [Theory]
    [InlineData("explorer")][InlineData("dwm")][InlineData("csrss")][InlineData("svchost")]
    [InlineData("ctfmon")][InlineData("audiodg")][InlineData("winlogon")][InlineData("lsass")]
    [InlineData("Explorer.EXE")]
    public void WindowsCore_IsProtected(string name)
        => Sut.Classify(P(name), Ctx()).Should().Be(ProcessCategory.Protected);

    [Theory]
    [InlineData("UniKeyNT")][InlineData("UniKeyNT.exe")][InlineData("unikey")][InlineData("EVKey")]
    [InlineData("EVKey64")][InlineData("OpenKey")][InlineData("GoTiengViet")]
    public void VietnameseIme_IsProtected(string name)
        => Sut.Classify(P(name), Ctx()).Should().Be(ProcessCategory.Protected);

    [Theory]
    [InlineData("vgc")][InlineData("vgtray")][InlineData("EasyAntiCheat")][InlineData("EasyAntiCheat_EOS")]
    [InlineData("BEService")][InlineData("BEService_x64")][InlineData("BattlEye")][InlineData("XignCode")]
    [InlineData("npggNT")][InlineData("GameMon")][InlineData("GameMon64")]
    public void AntiCheat_IsProtected(string name)
        => Sut.Classify(P(name), Ctx()).Should().Be(ProcessCategory.Protected);

    [Theory]
    [InlineData("Garena")][InlineData("GarenaPlus")][InlineData("steam")][InlineData("steamwebhelper")]
    [InlineData("EpicGamesLauncher")][InlineData("RiotClientServices")][InlineData("EADesktop")]
    [InlineData("EABackgroundService")][InlineData("Battle.net")][InlineData("Battle.net.exe")]
    [InlineData("UbisoftConnect")][InlineData("upc")]
    public void Launcher_IsProtected(string name)
        => Sut.Classify(P(name), Ctx()).Should().Be(ProcessCategory.Protected);

    [Theory]
    [InlineData("explorer")][InlineData("UniKeyNT")][InlineData("vgc")][InlineData("steam")][InlineData("svchost")]
    public void UserAddsProtectedNameToAutoClose_StillProtected(string name)
        => Sut.Classify(P(name), Ctx(added: [name])).Should().Be(ProcessCategory.Protected);

    [Fact]
    public void UserAddsProtectedNameWithExe_StillProtected()
        => Sut.Classify(P("explorer"), Ctx(added: ["Explorer.exe"])).Should().Be(ProcessCategory.Protected);

    [Fact]
    public void Antivirus_FromSecurityCenter_IsProtected()
        => Sut.Classify(P("SomeAvEngine"), Ctx(av: ["someavengine"])).Should().Be(ProcessCategory.Protected);

    [Fact]
    public void Antivirus_IsProtected_EvenIfUserAddsToAutoClose()
        => Sut.Classify(P("SomeAvEngine"), Ctx(av: ["SomeAvEngine"], added: ["someavengine"]))
            .Should().Be(ProcessCategory.Protected);

    [Fact]
    public void OtherUsersProcess_IsProtected()
        => Sut.Classify(P("onedrive", sid: "S-1-5-21-9-9-9-1002"), Ctx()).Should().Be(ProcessCategory.Protected);

    [Fact]
    public void NullUserSid_IsProtected()
        => Sut.Classify(P("onedrive", sid: null), Ctx()).Should().Be(ProcessCategory.Protected);

    [Fact]
    public void Session0_IsProtected()
        => Sut.Classify(P("onedrive", session: 0), Ctx()).Should().Be(ProcessCategory.Protected);

    [Fact]
    public void Service_IsProtected()
        => Sut.Classify(P("onedrive", service: true), Ctx()).Should().Be(ProcessCategory.Protected);

    [Fact]
    public void MicrosoftWindowsSigned_IsProtected()
        => Sut.Classify(P("somewinthing", msSigned: true), Ctx()).Should().Be(ProcessCategory.Protected);

    [Fact]
    public void GameAndChildPid_IsProtected()
        => Sut.Classify(P("onedrive", pid: 777), Ctx(game: [777])).Should().Be(ProcessCategory.Protected);

    [Fact]
    public void AudioPlayingProcess_IsProtected()
        => Sut.Classify(P("chrome", pid: 888), Ctx(audio: [888])).Should().Be(ProcessCategory.Protected);

    [Theory]
    [InlineData("HezbBooster")][InlineData("HezbBooster.App")][InlineData("HezbBooster.Service")][InlineData("hezbbooster.helper")]
    public void HezbBoosterItself_IsProtected(string name)
        => Sut.Classify(P(name), Ctx(added: [name])).Should().Be(ProcessCategory.Protected);

    [Theory]
    [InlineData("")][InlineData("   ")]
    public void EmptyName_IsProtected_NeverAutoClose(string name)
        => Sut.Classify(P(name), Ctx(added: [name, ""])).Should().Be(ProcessCategory.Protected);

    [Fact]
    public void NullExePath_IsProtected_NeverAutoClose()
        => Sut.Classify(P("onedrive", exe: null), Ctx(added: ["onedrive"])).Should().Be(ProcessCategory.Protected);

    [Fact]
    public void OneDrive_IsAutoClose_UnlessRemovedByUser()
    {
        Sut.Classify(P("OneDrive"), Ctx()).Should().Be(ProcessCategory.AutoClose);
        Sut.Classify(P("OneDrive"), Ctx(removed: ["onedrive"])).Should().Be(ProcessCategory.Other);
        Sut.Classify(P("OneDrive"), Ctx(removed: ["OneDrive.exe"])).Should().Be(ProcessCategory.Other);
    }

    [Theory]
    [InlineData("GoogleUpdate")][InlineData("MicrosoftEdgeUpdate")][InlineData("msedgeupdate")][InlineData("AdobeARM")]
    [InlineData("AcroTray")][InlineData("jusched")][InlineData("GoogleDriveFS")][InlineData("Dropbox")]
    [InlineData("ms-teams")][InlineData("Teams")][InlineData("Skype")][InlineData("Widgets")][InlineData("Copilot")]
    public void DefaultAutoClose_IsAutoClose(string name)
        => Sut.Classify(P(name), Ctx()).Should().Be(ProcessCategory.AutoClose);

    [Fact]
    public void UserAddedName_IsAutoClose()
    {
        Sut.Classify(P("RandomTray"), Ctx()).Should().Be(ProcessCategory.Other);
        Sut.Classify(P("RandomTray"), Ctx(added: ["randomtray.exe"])).Should().Be(ProcessCategory.AutoClose);
    }

    [Fact]
    public void Chrome_IsOther()
        => Sut.Classify(P("chrome", company: "Google LLC"), Ctx()).Should().Be(ProcessCategory.Other);

    [Theory]
    [InlineData("Realtek Semiconductor Corp.")][InlineData("SYNAPTICS Incorporated")][InlineData("Dell Inc.")]
    [InlineData("NVIDIA Corporation")][InlineData("Advanced Micro Devices, Inc. AMD")][InlineData("Nahimic")]
    public void ProtectedCompany_IsProtected(string company)
        => Sut.Classify(P("onedrive", company: company), Ctx()).Should().Be(ProcessCategory.Protected);

    [Fact]
    public void RealtekCompany_IsProtected()
        => Sut.Classify(P("somedriverui", company: "Realtek Semiconductor Corp."), Ctx())
            .Should().Be(ProcessCategory.Protected);

    [Theory]
    [InlineData("Garena", true)][InlineData("steam", true)][InlineData("chrome", false)][InlineData("onedrive", false)]
    public void IsLauncherOfActiveGame_ByLauncherName(string name, bool expected)
        => Sut.IsLauncherOfActiveGame(P(name), Ctx()).Should().Be(expected);

    [Fact]
    public void EmbeddedRules_ContainKeyNames()
    {
        Rules.ProtectedNames.Should().Contain(["explorer", "dwm", "csrss", "svchost", "ctfmon", "audiodg"]);
        Rules.ImeNames.Should().Contain(["unikeynt", "evkey", "evkey64", "openkey", "gotiengviet"]);
        Rules.AntiCheatNames.Should().Contain(["vgc", "vgtray", "easyanticheat", "easyanticheat_eos", "beservice", "battleye"]);
        Rules.LauncherNames.Should().Contain(["garena", "garenaplus", "steam", "epicgameslauncher", "riotclientservices",
            "eadesktop", "eabackgroundservice", "battle.net", "ubisoftconnect", "upc"]);
        Rules.DefaultAutoClose.Should().Contain(["googleupdate", "microsoftedgeupdate", "onedrive", "teams", "ms-teams"]);
        Rules.ProtectedCompanies.Should().Contain(["Realtek", "Synaptics", "NVIDIA", "Nahimic"]);
        Rules.IsWindowless("GoogleUpdate").Should().BeTrue();
        Rules.IsWindowless("chrome").Should().BeFalse();
    }
}
