using FluentAssertions;
using HezbClean.Booster.Core.Configuration;
using HezbClean.Booster.Core.Engine;
using HezbClean.Booster.Core.Hardware;
using HezbClean.Booster.Core.Journal;
using HezbClean.Tests.Booster.Fakes;
using HezbClean.Booster.Core.Tweaks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;

namespace HezbClean.Tests.Booster;

public sealed class BoostEngineTests
{
    private const string Exe1 = @"C:\Games\One\one.exe";
    private const string Exe2 = @"D:\Trò chơi\Two\two.exe";

    private readonly CallLog _log = new();
    private readonly FakeJournal _journal;
    private readonly FakeLiveness _live = new();
    private readonly FakeTimeProvider _time = new();
    private readonly ListLogger<BoostEngine> _logger = new();
    private readonly Settings _settings = new();
    private readonly HardwareProfile _hw = new(false, false, 16, false, true, 22631, false);
    private readonly FakeTweak _a;
    private readonly FakeTweak _b;
    private readonly FakeTweak _c;
    private readonly FakeTweak _p;
    private readonly FakeGameTweak _g;
    private readonly GameEntry _game1 = new() { ExePath = Exe1, DisplayName = "One" };
    private readonly GameEntry _game2 = new() { ExePath = Exe2, DisplayName = "Two" };

    public BoostEngineTests()
    {
        _journal = new FakeJournal(_log);
        _a = new FakeTweak("A", _log);
        _b = new FakeTweak("B", _log);
        _c = new FakeTweak("C", _log);
        _p = new FakeTweak("P", _log, TweakScope.Persistent);
        _g = new FakeGameTweak("G", _log);
        _settings.Games.AddRange([_game1, _game2]);
        foreach (var id in new[] { "A", "B", "C", "P", "G" }) _settings.TweakEnabled[id] = true;
    }

    private BoostEngine Engine(params ITweak[] tweaks) =>
        new(tweaks, [_g], _journal, _live,
            () => new TweakContext(_hw, _settings, [], "S-1-5-21-1"), _time, _logger);

    private static string[] Seq(params string[] calls) => calls;

    private static string[] ApplySeq(params string[] ids) =>
        ids.SelectMany(id => new[] { $"Capture({id})", $"Journal({id})", $"Apply({id})", $"MarkApplied({id})" })
            .ToArray();

    private static string[] RestoreSeq(params string[] ids) =>
        ids.SelectMany(id => new[] { $"Restore({id})", $"Remove({id})" }).ToArray();

    private static JournalEntry Entry(string id, TweakScope scope, JournalState state) =>
        new(Guid.NewGuid(), id, scope, new TweakSnapshot(id, "{}", null), state, DateTimeOffset.UtcNow, null);

    [Fact]
    public async Task GameStart_AppliesEnabledApplicableTweaks_InOrder_JournalBeforeApply()
    {
        var engine = Engine(_a, _b);
        var raised = new List<EngineStatus>();
        engine.StatusChanged += (_, s) => raised.Add(s);

        await engine.OnProcessStartedAsync(100, Exe1, default);

        _log.Calls.Should().Equal(ApplySeq("A", "B"));
        _journal.Entries.Should().HaveCount(2).And.OnlyContain(e =>
            e.State == JournalState.Applied && e.Scope == TweakScope.Session && e.GameId == _game1.Id);
        engine.Status.State.Should().Be(EngineState.Boosting);
        engine.Status.ActiveGameNames.Should().Equal("One");
        engine.Status.Manual.Should().BeFalse();
        engine.Status.Tweaks.Should().Equal(new TweakStatus("A", true, null), new TweakStatus("B", true, null));
        raised.Should().NotBeEmpty();
        raised[^1].State.Should().Be(EngineState.Boosting);
        _a.LastContext!.ActiveGames.Should().Equal(_game1);
    }

    [Fact]
    public async Task GameStop_RestoresAfter10s_InReverseOrder()
    {
        var engine = Engine(_a, _b);
        await engine.OnProcessStartedAsync(100, Exe1, default);
        _log.Clear();

        await engine.OnProcessStoppedAsync(100, default);
        engine.Status.State.Should().Be(EngineState.GracePeriod);

        _time.Advance(TimeSpan.FromSeconds(9));
        _log.Calls.Should().BeEmpty();
        engine.Status.State.Should().Be(EngineState.GracePeriod);

        _time.Advance(TimeSpan.FromSeconds(1));
        _log.Calls.Should().Equal(RestoreSeq("B", "A"));
        _journal.Entries.Should().BeEmpty();
        engine.Status.State.Should().Be(EngineState.Idle);
        engine.Status.ActiveGameNames.Should().BeEmpty();
        engine.Status.Tweaks.Should().OnlyContain(t => !t.Applied && t.Error == null);
    }

    [Fact]
    public async Task ReopenWithinGrace_KeepsSession()
    {
        var engine = Engine(_a, _b);
        await engine.OnProcessStartedAsync(100, Exe1, default);
        await engine.OnProcessStoppedAsync(100, default);
        _time.Advance(TimeSpan.FromSeconds(5));
        _log.Clear();

        await engine.OnProcessStartedAsync(101, Exe1, default);
        engine.Status.State.Should().Be(EngineState.Boosting);
        _time.Advance(TimeSpan.FromSeconds(30));

        _log.Calls.Should().BeEmpty();
        _a.ApplyCount.Should().Be(1);
        _b.ApplyCount.Should().Be(1);
        engine.Status.State.Should().Be(EngineState.Boosting);
        _journal.Entries.Should().HaveCount(2);
    }

    [Fact]
    public async Task TwoGames_RestoreOnlyWhenLastStops()
    {
        var engine = Engine(_a, _b);
        await engine.OnProcessStartedAsync(100, Exe1, default);
        await engine.OnProcessStartedAsync(200, Exe2, default);
        _a.ApplyCount.Should().Be(1);
        engine.Status.ActiveGameNames.Should().BeEquivalentTo("One", "Two");
        _log.Clear();

        await engine.OnProcessStoppedAsync(100, default);
        _time.Advance(TimeSpan.FromSeconds(30));
        _log.Calls.Should().BeEmpty();
        engine.Status.State.Should().Be(EngineState.Boosting);
        engine.Status.ActiveGameNames.Should().Equal("Two");

        await engine.OnProcessStoppedAsync(200, default);
        _time.Advance(TimeSpan.FromSeconds(10));
        _log.Calls.Should().Equal(RestoreSeq("B", "A"));
        engine.Status.State.Should().Be(EngineState.Idle);
    }

    [Fact]
    public async Task NonTriggerGame_DoesNotStartSession()
    {
        _game1.IsTrigger = false;
        var engine = Engine(_a, _b);

        await engine.OnProcessStartedAsync(100, Exe1, default);
        await engine.OnProcessStartedAsync(300, @"C:\Windows\notepad.exe", default);

        _log.Calls.Should().BeEmpty();
        engine.Status.State.Should().Be(EngineState.Idle);
        engine.Status.ActiveGameNames.Should().BeEmpty();
    }

    [Fact]
    public async Task FailingTweak_DoesNotBlockOthers_StatusShowsError()
    {
        _a.ThrowOnApply = true;
        _c.ThrowOnCapture = true;
        var engine = Engine(_a, _b, _c);

        await engine.OnProcessStartedAsync(100, Exe1, default);

        // A: captured + journaled, apply threw -> rolled back individually, entry removed.
        // C: capture threw -> never journaled, never applied.
        _log.Calls.Should().Equal(Seq(
            "Capture(A)", "Journal(A)", "Apply(A)", "Restore(A)", "Remove(A)",
            "Capture(B)", "Journal(B)", "Apply(B)", "MarkApplied(B)",
            "Capture(C)"));
        _journal.Entries.Select(e => e.TweakId).Should().Equal("B");
        engine.Status.State.Should().Be(EngineState.Boosting);
        var st = engine.Status.Tweaks.ToDictionary(t => t.TweakId);
        st["A"].Applied.Should().BeFalse();
        st["A"].Error.Should().Contain("apply A failed");
        st["B"].Should().Be(new TweakStatus("B", true, null));
        st["C"].Applied.Should().BeFalse();
        st["C"].Error.Should().Contain("capture C failed");
        _logger.Entries.Should().Contain(e => e.Level == LogLevel.Error && e.Message.Contains('A'));

        _log.Clear();
        await engine.OnProcessStoppedAsync(100, default);
        _time.Advance(TimeSpan.FromSeconds(10));
        _log.Calls.Should().Equal(RestoreSeq("B"));
    }

    [Fact]
    public async Task JournalFault_TweakNotApplied_OthersContinue()
    {
        _journal.ThrowOnAdd = true;
        var engine = Engine(_a, _b);

        await engine.OnProcessStartedAsync(100, Exe1, default);

        _log.Calls.Should().Equal(Seq("Capture(A)", "Journal(A)", "Capture(B)", "Journal(B)"));
        _a.ApplyCount.Should().Be(0);
        _b.ApplyCount.Should().Be(0);
        engine.Status.Tweaks.Should().OnlyContain(t => !t.Applied && t.Error != null);
    }

    [Fact]
    public async Task NotApplicableOrDisabled_Skipped()
    {
        _a.Applicable = false;
        _settings.TweakEnabled["B"] = false;
        _settings.TweakEnabled.Remove("C"); // missing from settings => disabled
        var d = new FakeTweak("D", _log);
        _settings.TweakEnabled["D"] = true;
        var engine = Engine(_a, _b, _c, _p, d);

        await engine.OnProcessStartedAsync(100, Exe1, default);

        // P is Persistent: never part of a game session.
        _log.Calls.Should().Equal(ApplySeq("D"));
        engine.Status.Tweaks.Select(t => t.TweakId).Should().Equal("D");
    }

    [Fact]
    public async Task GameOverride_DisablesTweakForThatGameOnly()
    {
        _game1.TweakOverrides["A"] = false;
        _settings.TweakEnabled["C"] = false;
        _game2.TweakOverrides["C"] = true; // override beats settings both ways
        var engine = Engine(_a, _b, _c);

        await engine.OnProcessStartedAsync(100, Exe1, default);
        _log.Calls.Should().Equal(ApplySeq("B"));

        await engine.OnProcessStoppedAsync(100, default);
        _time.Advance(TimeSpan.FromSeconds(10));
        engine.Status.State.Should().Be(EngineState.Idle);
        _log.Clear();

        await engine.OnProcessStartedAsync(200, Exe2, default);
        _log.Calls.Should().Equal(ApplySeq("A", "B", "C"));
    }

    [Fact]
    public async Task Restore_SkipsWhenUserChangedValue()
    {
        _a.RestoreResult = RestoreResult.SkippedUserChanged;
        var engine = Engine(_a, _b);
        await engine.OnProcessStartedAsync(100, Exe1, default);
        _log.Clear();

        await engine.OnProcessStoppedAsync(100, default);
        _time.Advance(TimeSpan.FromSeconds(10));

        _log.Calls.Should().Equal(RestoreSeq("B", "A"));
        _journal.Entries.Should().BeEmpty();
        _logger.Entries.Should().Contain(e => e.Level == LogLevel.Information
            && e.Message.Contains("A") && e.Message.Contains("user", StringComparison.OrdinalIgnoreCase));
        engine.Status.Tweaks.Should().OnlyContain(t => !t.Applied && t.Error == null);
        engine.Status.State.Should().Be(EngineState.Idle);
    }

    [Fact]
    public async Task Restore_Failed_KeepsJournalEntryForRetry_StatusShowsError()
    {
        _a.RestoreResult = RestoreResult.Failed;
        _b.ThrowOnRestore = true;
        var engine = Engine(_a, _b, _c);
        await engine.OnProcessStartedAsync(100, Exe1, default);
        _log.Clear();

        await engine.OnProcessStoppedAsync(100, default);
        _time.Advance(TimeSpan.FromSeconds(10));

        // Failures do not stop the others; failed entries stay for RecoverAsync.
        _log.Calls.Should().Equal(Seq("Restore(C)", "Remove(C)", "Restore(B)", "Restore(A)"));
        _journal.Entries.Select(e => e.TweakId).Should().BeEquivalentTo("A", "B");
        engine.Status.State.Should().Be(EngineState.Idle);
        var st = engine.Status.Tweaks.ToDictionary(t => t.TweakId);
        st["A"].Error.Should().NotBeNullOrEmpty();
        st["B"].Error.Should().Contain("restore B failed");
        st["C"].Should().Be(new TweakStatus("C", false, null));

        // Next recovery retries them.
        _a.RestoreResult = RestoreResult.Restored;
        _b.ThrowOnRestore = false;
        _log.Clear();
        await engine.RecoverAsync(default);
        _log.Calls.Should().Equal(RestoreSeq("B", "A"));
        _journal.Entries.Should().BeEmpty();
    }

    [Fact]
    public async Task Recover_RestoresPendingAndAppliedSessionEntries_KeepsPersistent()
    {
        var pendingA = Entry("A", TweakScope.Session, JournalState.Pending);
        var appliedB = Entry("B", TweakScope.Session, JournalState.Applied);
        var persistP = Entry("P", TweakScope.Persistent, JournalState.Applied);
        var unknownZ = Entry("Z", TweakScope.Session, JournalState.Applied);
        foreach (var e in new[] { pendingA, appliedB, persistP, unknownZ }) _journal.Seed(e);
        var engine = Engine(_a, _b, _p);

        await engine.RecoverAsync(default);

        _log.Calls.Should().Equal(RestoreSeq("B", "A"));
        _a.RestoredSnapshots.Should().Equal(pendingA.Snapshot);
        _b.RestoredSnapshots.Should().Equal(appliedB.Snapshot);
        _p.RestoreCount.Should().Be(0);
        _journal.Entries.Should().BeEquivalentTo([persistP, unknownZ]);
        _logger.Entries.Should().Contain(e => e.Level == LogLevel.Warning && e.Message.Contains('Z'));
        engine.Status.State.Should().Be(EngineState.Idle);
    }

    [Fact]
    public async Task Recover_ThenRunningGameDetected_StartsNewSession()
    {
        _journal.Seed(Entry("A", TweakScope.Session, JournalState.Applied));
        _live.Running.Add((4321, @"c:\games\ONE\ONE.EXE"));
        _live.Running.Add((99, @"C:\Windows\explorer.exe"));
        var engine = Engine(_a, _b);

        await engine.RecoverAsync(default);

        _log.Calls.Should().Equal(RestoreSeq("A").Concat(ApplySeq("A", "B")));
        engine.Status.State.Should().Be(EngineState.Boosting);
        engine.Status.ActiveGameNames.Should().Equal("One");
        _journal.Entries.Should().HaveCount(2).And.OnlyContain(e => e.State == JournalState.Applied);

        _log.Clear();
        await engine.OnProcessStoppedAsync(4321, default);
        _time.Advance(TimeSpan.FromSeconds(10));
        _log.Calls.Should().Equal(RestoreSeq("B", "A"));
        engine.Status.State.Should().Be(EngineState.Idle);
    }

    [Fact]
    public async Task Reconcile_DeadPidWithoutStopEvent_EndsSession()
    {
        var engine = Engine(_a, _b);
        await engine.OnProcessStartedAsync(100, Exe1, default);

        await engine.ReconcileAsync(default);
        engine.Status.State.Should().Be(EngineState.Boosting);

        _live.Dead.Add(100);
        _log.Clear();
        await engine.ReconcileAsync(default);
        engine.Status.State.Should().Be(EngineState.GracePeriod);
        _log.Calls.Should().BeEmpty();

        _time.Advance(TimeSpan.FromSeconds(10));
        engine.Status.State.Should().Be(EngineState.Idle);
        _log.Calls.Should().Equal(RestoreSeq("B", "A"));

        // A late stop event for the already-reconciled pid is harmless.
        _log.Clear();
        await engine.OnProcessStoppedAsync(100, default);
        _time.Advance(TimeSpan.FromSeconds(10));
        _log.Calls.Should().BeEmpty();
        engine.Status.State.Should().Be(EngineState.Idle);
    }

    [Fact]
    public async Task Manual_StartStop_AppliesAndRestores_IndependentOfGames()
    {
        var engine = Engine(_a, _b);

        await engine.StartManualAsync(default);
        _log.Calls.Should().Equal(ApplySeq("A", "B"));
        engine.Status.Should().Match<EngineStatus>(s => s.State == EngineState.Boosting && s.Manual
            && s.ActiveGameNames.Count == 0);
        _journal.Entries.Should().OnlyContain(e => e.GameId == null);

        // A game joining a manual session does not re-apply.
        _log.Clear();
        await engine.OnProcessStartedAsync(100, Exe1, default);
        _log.Calls.Should().BeEmpty();

        // Manual off while a game still runs keeps the session.
        await engine.StopManualAsync(default);
        _time.Advance(TimeSpan.FromSeconds(30));
        _log.Calls.Should().BeEmpty();
        engine.Status.State.Should().Be(EngineState.Boosting);
        engine.Status.Manual.Should().BeFalse();

        // Manual on keeps the session alive after the last game stops.
        await engine.StartManualAsync(default);
        await engine.OnProcessStoppedAsync(100, default);
        _time.Advance(TimeSpan.FromSeconds(30));
        _log.Calls.Should().BeEmpty();
        engine.Status.State.Should().Be(EngineState.Boosting);

        // Manual off with no games restores immediately (explicit user action, no grace).
        await engine.StopManualAsync(default);
        _log.Calls.Should().Equal(RestoreSeq("B", "A"));
        engine.Status.State.Should().Be(EngineState.Idle);
        _journal.Entries.Should().BeEmpty();
    }

    [Fact]
    public async Task RestoreAll_RemovesPersistentAndGameTweaks()
    {
        var engine = Engine(_a, _p);
        await engine.SetPersistentTweakAsync("P", true, default);
        await engine.OnProcessStartedAsync(100, Exe1, default);
        _log.Clear();

        await engine.RestoreAllAsync(default);

        _log.Calls.Should().Equal(Seq("Restore(A)", "Remove(A)", "Restore(P)", "Remove(P)",
            "RemoveForGame(G,One)", "RemoveForGame(G,Two)"));
        _journal.Entries.Should().BeEmpty();
        engine.Status.State.Should().Be(EngineState.Idle);
        engine.Status.ActiveGameNames.Should().BeEmpty();
    }

    [Fact]
    public async Task RestoreAllSession_KeepsPersistentEntries()
    {
        var engine = Engine(_a, _p);
        await engine.SetPersistentTweakAsync("P", true, default);
        await engine.OnProcessStartedAsync(100, Exe1, default);
        _log.Clear();

        await engine.RestoreAllSessionAsync(default);

        _log.Calls.Should().Equal(RestoreSeq("A"));
        _journal.Entries.Should().ContainSingle().Which.Should().Match<JournalEntry>(e =>
            e.TweakId == "P" && e.Scope == TweakScope.Persistent);
        engine.Status.State.Should().Be(EngineState.Idle);
        _time.Advance(TimeSpan.FromSeconds(30));
        _log.Calls.Should().Equal(RestoreSeq("A"));
    }

    [Fact]
    public async Task SetPersistentTweak_EnableJournalsBeforeApply_DisableRestores_Idempotent()
    {
        var engine = Engine(_a, _p);

        await engine.SetPersistentTweakAsync("P", true, default);
        await engine.SetPersistentTweakAsync("P", true, default);
        _log.Calls.Should().Equal(ApplySeq("P"));
        _journal.Entries.Should().ContainSingle().Which.Scope.Should().Be(TweakScope.Persistent);
        engine.Status.State.Should().Be(EngineState.Idle);

        _log.Clear();
        await engine.SetPersistentTweakAsync("P", false, default);
        await engine.SetPersistentTweakAsync("P", false, default);
        _log.Calls.Should().Equal(RestoreSeq("P"));
        _journal.Entries.Should().BeEmpty();
    }

    [Fact]
    public async Task GameAddedRemoved_AppliesEnabledGameTweak_RemoveAlways()
    {
        var engine = Engine(_a);

        await engine.OnGameAddedAsync(_game1, default);
        _game2.TweakOverrides["G"] = false;
        await engine.OnGameAddedAsync(_game2, default);
        await engine.OnGameRemovedAsync(_game1, default);

        _log.Calls.Should().Equal(Seq("ApplyForGame(G,One)", "RemoveForGame(G,One)"));
    }

    [Fact]
    public async Task ConcurrentStartEvents_AreSerialized_SingleApply()
    {
        var engine = Engine(_a, _b);

        await Task.WhenAll(Enumerable.Range(1, 20).Select(pid =>
            Task.Run(() => engine.OnProcessStartedAsync(pid, pid % 2 == 0 ? Exe1 : Exe2, default))));

        _a.ApplyCount.Should().Be(1);
        _b.ApplyCount.Should().Be(1);
        _log.Calls.Should().Equal(ApplySeq("A", "B"));
        engine.Status.ActiveGameNames.Should().BeEquivalentTo("One", "Two");
    }
}
