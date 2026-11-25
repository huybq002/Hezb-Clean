using FluentAssertions;
using HezbClean.Booster.Core.Memory;
using Microsoft.Extensions.Time.Testing;

namespace HezbClean.Tests.Booster;

public class StandbyPurgePolicyTests
{
    private const long Gb = 1024L * 1024 * 1024;
    private readonly FakeTimeProvider _time = new();

    private StandbyPurgePolicy Create() => new(_time);

    [Fact]
    public void Purge_WhenFreeBelow1GbAndStandbyAbove1Gb()
    {
        Create().ShouldPurge(Gb - 1, Gb + 1).Should().BeTrue();
    }

    [Fact]
    public void NoPurge_WhenStandbyBelow1Gb()
    {
        Create().ShouldPurge(Gb / 2, Gb - 1).Should().BeFalse();
    }

    [Fact]
    public void NoPurge_WhenFreeExactly1Gb()
    {
        Create().ShouldPurge(Gb, 2 * Gb).Should().BeFalse();
    }

    [Fact]
    public void NoPurge_WhenStandbyExactly1Gb()
    {
        Create().ShouldPurge(Gb / 2, Gb).Should().BeFalse();
    }

    [Fact]
    public void NoPurge_Within60sOfLastPurge()
    {
        var p = Create();
        p.ShouldPurge(Gb / 2, 2 * Gb).Should().BeTrue();
        p.RecordPurge();
        _time.Advance(TimeSpan.FromSeconds(59));
        p.ShouldPurge(Gb / 2, 2 * Gb).Should().BeFalse();
    }

    [Fact]
    public void Purge_Allowed_Exactly60sAfterLastPurge()
    {
        var p = Create();
        p.RecordPurge();
        _time.Advance(TimeSpan.FromSeconds(60));
        p.ShouldPurge(Gb / 2, 2 * Gb).Should().BeTrue();
    }

    [Fact]
    public void Purge_AllowedImmediately_WhenNeverPurged()
    {
        // Fresh clock (start of FakeTimeProvider) must not be treated as "just purged".
        Create().ShouldPurge(0, 2 * Gb).Should().BeTrue();
    }

    [Fact]
    public void ShouldPurge_DoesNotStartCooldown_WithoutRecordPurge()
    {
        // A failed purge (RecordPurge never called) must not start the 60 s cooldown.
        var p = Create();
        p.ShouldPurge(Gb / 2, 2 * Gb).Should().BeTrue();
        p.ShouldPurge(Gb / 2, 2 * Gb).Should().BeTrue();
    }
}
