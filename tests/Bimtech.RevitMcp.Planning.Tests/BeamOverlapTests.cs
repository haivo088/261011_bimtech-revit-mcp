using Bimtech.RevitMcp.Commands.Common;
using Bimtech.RevitMcp.Planning.Actions;
using Xunit;
using ArcAxis = Bimtech.RevitMcp.Planning.Actions.BeamOverlap.ArcAxis;
using Segment = Bimtech.RevitMcp.Planning.Actions.BeamOverlap.Segment;

namespace Bimtech.RevitMcp.Planning.Tests;

public sealed class BeamOverlapTests
{
    private static Segment Line(double x0, double y0, double x1, double y1, double z = 3000) => new(x0, y0, z, x1, y1, z);

    private static bool Skip(Segment candidate, params Segment[] existing) =>
        BeamOverlap.ShouldSkip(BeamOverlap.CoveredLength(candidate, existing), candidate.Length);

    [Fact]
    public void SameBeamIsSkipped()
    {
        Assert.Equal(6000, BeamOverlap.CoveredLength(Line(0, 0, 6000, 0), [Line(0, 0, 6000, 0)]), 6);
        Assert.True(Skip(Line(0, 0, 6000, 0), Line(6000, 0, 0, 0)));
    }

    [Fact]
    public void ShortOverlapIsPlaced()
    {
        // An existing 1 m stub inside a new 6 m span: before, any overlap over 10 mm dropped the whole span.
        var covered = BeamOverlap.CoveredLength(Line(0, 0, 6000, 0), [Line(2000, 0, 3000, 0)]);
        Assert.Equal(1000, covered, 6);
        Assert.False(BeamOverlap.ShouldSkip(covered, 6000));
    }

    [Fact]
    public void OverlapAtTheSkipRatioIsSkipped()
    {
        Assert.True(Skip(Line(0, 0, 6000, 0), Line(3000, 0, 9000, 0)));
        Assert.False(Skip(Line(0, 0, 6000, 0), Line(3100, 0, 9000, 0)));
    }

    [Fact]
    public void OverlappingExistingBeamsAreMergedAlongTheNewOne()
    {
        // Three pieces, two of them overlapping: 0–2500 ∪ 2000–4000 ∪ 5000–6000 = 5000 mm.
        var covered = BeamOverlap.CoveredLength(Line(0, 0, 6000, 0),
            [Line(0, 0, 2500, 0), Line(2000, 0, 4000, 0), Line(5000, 0, 6000, 0)]);
        Assert.Equal(5000, covered, 6);
    }

    [Fact]
    public void TouchingEndToEndIsNoOverlap()
    {
        Assert.Equal(0, BeamOverlap.CoveredLength(Line(0, 0, 6000, 0), [Line(6000, 0, 12000, 0)]));
        Assert.False(BeamOverlap.ShouldSkip(5, 6000));
    }

    [Fact]
    public void OtherAxisOrLevelDoesNotCount()
    {
        Assert.False(Skip(Line(0, 0, 6000, 0), Line(0, 20, 6000, 20)));            // parallel, 20 mm aside
        Assert.False(Skip(Line(0, 0, 6000, 0), Line(0, 0, 6000, 0, z: 3500)));     // another level
        Assert.False(Skip(Line(0, 0, 6000, 0), Line(0, 0, 6000, 6000)));           // crossing at 45°
        Assert.True(Skip(Line(0, 0, 6000, 0), Line(0, 5, 6000, 5)));               // 5 mm aside: same axis
    }

    [Fact]
    public void SameArcIsSkippedAndAQuarterIsNot()
    {
        var half = new ArcAxis(0, 0, 3000, 5000, 0, Math.PI);
        Assert.True(BeamOverlap.ShouldSkip(BeamOverlap.CoveredLength(half, [half]), half.Length));

        var quarter = new ArcAxis(0, 0, 3000, 5000, Math.PI / 2, Math.PI / 4);
        var covered = BeamOverlap.CoveredLength(half, [quarter]);
        Assert.Equal(5000 * Math.PI / 4, covered, 6);
        Assert.False(BeamOverlap.ShouldSkip(covered, half.Length));
    }

    [Fact]
    public void ArcWrappingPastZeroIsMeasured()
    {
        // Existing from 315° sweeping 90° covers the first 45° of the new arc (0°–90°).
        var candidate = new ArcAxis(0, 0, 3000, 5000, 0, Math.PI / 2);
        var existing = new ArcAxis(0, 0, 3000, 5000, 7 * Math.PI / 4, Math.PI / 2);
        Assert.Equal(5000 * Math.PI / 4, BeamOverlap.CoveredLength(candidate, [existing]), 6);
    }

    [Fact]
    public void ArcOnAnotherCircleDoesNotCount()
    {
        var candidate = new ArcAxis(0, 0, 3000, 5000, 0, Math.PI);
        Assert.Equal(0, BeamOverlap.CoveredLength(candidate, [candidate with { Radius = 5050 }]));
        Assert.Equal(0, BeamOverlap.CoveredLength(candidate, [candidate with { Cx = 30 }]));
    }
}

public sealed class TransactionUnjoinedTests
{
    [Fact]
    public void OnlyCommittedTransactionsAreListed()
    {
        var unjoined = new TransactionUnjoined();
        unjoined.Staging.AddRange([11, 12]);
        unjoined.Commit();
        unjoined.Staging.AddRange([21, 22]);   // a transaction that rolls back: 21 and 22 stay joined
        unjoined.RollBack();
        unjoined.Staging.AddRange([12, 31]);
        unjoined.Commit();

        Assert.Equal([11L, 12L, 31L], unjoined.Committed);
        Assert.Empty(unjoined.Staging);
    }

    [Fact]
    public void StagedIdsAreNotListedBeforeCommit()
    {
        var unjoined = new TransactionUnjoined();
        unjoined.Staging.Add(5);
        Assert.Empty(unjoined.Committed);
    }
}
