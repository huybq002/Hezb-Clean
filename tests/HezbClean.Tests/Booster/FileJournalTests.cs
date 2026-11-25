using FluentAssertions;
using HezbClean.Booster.Core.Journal;
using HezbClean.Booster.Core.Tweaks;

namespace HezbClean.Tests.Booster;

public sealed class FileJournalTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "hezb-journal-" + Guid.NewGuid().ToString("N"));
    private string JournalPath => Path.Combine(_dir, "journal.json");

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    private static TweakSnapshot Snap(string id) => new(id, "{\"v\":1}", "S-1-5-21-1");

    [Fact]
    public async Task AddPending_IsDurableBeforeReturn()
    {
        var id = await new FileJournal(JournalPath).AddPendingAsync(Snap("t1"), TweakScope.Persistent, null);

        var all = await new FileJournal(JournalPath).ReadAllAsync();
        all.Should().ContainSingle();
        all[0].EntryId.Should().Be(id);
        all[0].State.Should().Be(JournalState.Pending);
        all[0].TweakId.Should().Be("t1");
        all[0].Scope.Should().Be(TweakScope.Persistent);
        all[0].Snapshot.Should().Be(Snap("t1"));
    }

    [Fact]
    public async Task MarkApplied_ChangesStateOnly()
    {
        var j = new FileJournal(JournalPath);
        var a = await j.AddPendingAsync(Snap("a"), TweakScope.Session, Guid.NewGuid());
        var b = await j.AddPendingAsync(Snap("b"), TweakScope.Session, null);
        await j.MarkAppliedAsync(a);

        var all = await new FileJournal(JournalPath).ReadAllAsync();
        all.Single(e => e.EntryId == a).State.Should().Be(JournalState.Applied);
        all.Single(e => e.EntryId == b).State.Should().Be(JournalState.Pending);
    }

    [Fact]
    public async Task Remove_DeletesOnlyThatEntry()
    {
        var j = new FileJournal(JournalPath);
        var a = await j.AddPendingAsync(Snap("a"), TweakScope.Session, null);
        var b = await j.AddPendingAsync(Snap("b"), TweakScope.Session, null);
        var c = await j.AddPendingAsync(Snap("c"), TweakScope.Session, null);

        await j.RemoveAsync(b);

        var all = await new FileJournal(JournalPath).ReadAllAsync();
        all.Select(e => e.EntryId).Should().BeEquivalentTo(new[] { a, c });
    }

    [Fact]
    public async Task ReadAll_MissingFile_ReturnsEmpty()
    {
        (await new FileJournal(JournalPath).ReadAllAsync()).Should().BeEmpty();
    }

    [Fact]
    public async Task TruncatedFile_ReadAll_ReturnsValidEntriesAndDoesNotThrow()
    {
        var j = new FileJournal(JournalPath);
        var a = await j.AddPendingAsync(Snap("a"), TweakScope.Session, null);
        var b = await j.AddPendingAsync(Snap("b"), TweakScope.Session, null);
        var text = await File.ReadAllTextAsync(JournalPath);
        var cut = text.TrimEnd().Length - 10; // chop into the last line
        var truncated = text[..cut];
        await File.WriteAllTextAsync(JournalPath, truncated);

        var all = await new FileJournal(JournalPath).ReadAllAsync();

        all.Select(e => e.EntryId).Should().Equal(a);
        var corrupt = Directory.GetFiles(_dir, "journal.corrupt-*.json");
        corrupt.Should().ContainSingle();
        (await File.ReadAllTextAsync(corrupt[0])).Should().Be(truncated);
        Path.GetFileName(corrupt[0]).Should().MatchRegex(@"^journal\.corrupt-\d{17}\.json$");
        // recovered entries are re-persisted; journal usable again, no second quarantine
        (await new FileJournal(JournalPath).ReadAllAsync()).Select(e => e.EntryId).Should().Equal(a);
        Directory.GetFiles(_dir, "journal.corrupt-*.json").Should().HaveCount(1);
        b.Should().NotBeEmpty();
    }

    [Fact]
    public async Task GarbageFile_ReadAll_ReturnsEmptyAndPreservesFile()
    {
        Directory.CreateDirectory(_dir);
        await File.WriteAllTextAsync(JournalPath, "\0\0not json at all");

        var all = await new FileJournal(JournalPath).ReadAllAsync();

        all.Should().BeEmpty();
        Directory.GetFiles(_dir, "journal.corrupt-*.json").Should().ContainSingle();
    }

    [Fact]
    public async Task ConcurrentAdds_AllPersisted()
    {
        var j = new FileJournal(JournalPath);
        var ids = await Task.WhenAll(Enumerable.Range(0, 20)
            .Select(i => Task.Run(() => j.AddPendingAsync(Snap("t" + i), TweakScope.Session, null))));

        var all = await new FileJournal(JournalPath).ReadAllAsync();
        all.Should().HaveCount(20);
        all.Select(e => e.EntryId).Should().BeEquivalentTo(ids);
    }

    [Fact]
    public async Task LockedFile_AddPending_Throws_AndKeepsEarlierEntries()
    {
        var j = new FileJournal(JournalPath);
        var a = await j.AddPendingAsync(Snap("a"), TweakScope.Session, null);
        var b = await j.AddPendingAsync(Snap("b"), TweakScope.Session, null);

        using (new FileStream(JournalPath, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var act = () => j.AddPendingAsync(Snap("c"), TweakScope.Session, null);
            await act.Should().ThrowAsync<IOException>();
        }

        var all = await new FileJournal(JournalPath).ReadAllAsync();
        all.Select(e => e.EntryId).Should().BeEquivalentTo(new[] { a, b });
    }

    [Fact]
    public async Task LockedFile_ReadAll_Throws_NotEmpty()
    {
        var j = new FileJournal(JournalPath);
        await j.AddPendingAsync(Snap("a"), TweakScope.Session, null);

        using var _ = new FileStream(JournalPath, FileMode.Open, FileAccess.Read, FileShare.None);
        var act = () => j.ReadAllAsync();
        await act.Should().ThrowAsync<IOException>();
    }

    [Fact]
    public async Task Quarantine_LeavesJournalWithRecoveredEntries()
    {
        var j = new FileJournal(JournalPath);
        var a = await j.AddPendingAsync(Snap("a"), TweakScope.Session, null);
        await File.AppendAllTextAsync(JournalPath, "{broken\n");

        await j.ReadAllAsync();

        File.Exists(JournalPath).Should().BeTrue();
        var lines = (await File.ReadAllLinesAsync(JournalPath)).Where(l => l.Length > 0).ToList();
        lines.Should().ContainSingle().Which.Should().Contain(a.ToString());
        Directory.GetFiles(_dir, "journal.corrupt-*.json").Should().ContainSingle();
    }
}
