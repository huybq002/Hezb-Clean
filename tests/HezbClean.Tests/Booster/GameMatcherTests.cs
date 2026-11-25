using System.Runtime.InteropServices;
using System.Text;
using FluentAssertions;
using HezbClean.Booster.Core.Configuration;
using HezbClean.Booster.Core.Games;

namespace HezbClean.Tests.Booster;

public class GameMatcherTests
{
    [Fact]
    public void GameMatcher_MatchesVietnameseSpacedPath_CaseInsensitive()
    {
        var g = new GameEntry { ExePath = @"D:\Trò chơi\FC Online\fconline.exe" };
        new GameMatcher([g]).Match(@"d:\TRÒ CHƠI\fc online\FCONLINE.EXE").Should().BeSameAs(g);
    }

    [Fact]
    public void GameMatcher_SameExeNameDifferentFolder_NoMatch()
    {
        var g = new GameEntry { ExePath = @"C:\Games\A\game.exe" };
        new GameMatcher([g]).Match(@"C:\Games\B\game.exe").Should().BeNull();
    }

    [Fact]
    public void GameMatcher_BlankPathEntry_DoesNotBreakOtherGames()
    {
        var blank = new GameEntry();
        var bad = new GameEntry { ExePath = "C:\bad|path.exe" };
        var g = new GameEntry { ExePath = @"C:\Games\A\game.exe" };
        var m = new GameMatcher([blank, bad, g]);
        m.Match(@"C:\Games\A\game.exe").Should().BeSameAs(g);
    }

    [Fact]
    public void GameMatcher_BlankOrInvalidInput_ReturnsNull()
    {
        var m = new GameMatcher([new GameEntry { ExePath = @"C:\Games\A\game.exe" }, new GameEntry()]);
        m.Match("").Should().BeNull();
        m.Match(null!).Should().BeNull();
        m.Match("C:\bad|path.exe").Should().BeNull();
    }

    [SkippableFact]
    public void GameMatcher_ShortPath83_Matches()
    {
        var dir = Path.Combine(Path.GetTempPath(), "Thư mục dài " + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var exe = Path.Combine(dir, "MyVeryLongGameName.exe");
            File.WriteAllText(exe, "x");
            var sb = new StringBuilder(1024);
            var n = GetShortPathName(exe, sb, sb.Capacity);
            var shortPath = sb.ToString();
            Skip.If(n == 0 || string.Equals(shortPath, exe, StringComparison.OrdinalIgnoreCase),
                "8.3 short names are disabled on this volume");

            var g = new GameEntry { ExePath = exe };
            new GameMatcher([g]).Match(shortPath).Should().BeSameAs(g);
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "GetShortPathNameW")]
    private static extern int GetShortPathName(string longPath, StringBuilder shortPath, int cch);
}
