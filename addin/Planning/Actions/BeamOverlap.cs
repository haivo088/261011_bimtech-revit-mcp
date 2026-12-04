namespace Bimtech.RevitMcp.Planning.Actions;

// How much of a new beam already lies along beams in the model (mm, model coordinates). No Revit types: unit-tested.
// Only beams of the same kind count: a straight beam against straight ones, a curved beam against curved ones.
//   straight: same axis (direction within AngleToleranceDegrees, offset and height within PositionToleranceMm);
//   curved:   same centre, radius and height (within PositionToleranceMm).
// The shared stretches are merged along the new beam, so two existing halves cover it whole. create_beams skips the new
// beam only when they cover at least SkipCoveredRatio of its length; a shorter overlap is placed and reported.
public static class BeamOverlap
{
    public const double PositionToleranceMm = 10.0;
    public const double AngleToleranceDegrees = 1.0;
    public const double SkipCoveredRatio = 0.5;

    public readonly record struct Segment(double X0, double Y0, double Z0, double X1, double Y1, double Z1)
    {
        public double Length => Math.Sqrt((X1 - X0) * (X1 - X0) + (Y1 - Y0) * (Y1 - Y0));
    }

    // Counter-clockwise arc: centre, radius, start angle and sweep (radians, sweep in (0, 2π]).
    public readonly record struct ArcAxis(double Cx, double Cy, double Z, double Radius, double StartAngle, double Sweep)
    {
        public double Length => Radius * Sweep;
    }

    public static double CoveredLength(Segment candidate, IEnumerable<Segment> existing) =>
        Union(existing.Select(other => Shared(other, candidate)).OfType<(double, double)>());

    public static double CoveredLength(ArcAxis candidate, IEnumerable<ArcAxis> existing) =>
        Union(existing.SelectMany(other => Shared(other, candidate)));

    public static bool ShouldSkip(double coveredMm, double lengthMm) =>
        coveredMm > PositionToleranceMm && coveredMm >= SkipCoveredRatio * lengthMm;

    // The stretch [From, To] of candidate (mm from its start) that runs along existing, or null.
    internal static (double From, double To)? Shared(Segment existing, Segment candidate)
    {
        var length = candidate.Length;
        var existingLength = existing.Length;
        if (length <= PositionToleranceMm || existingLength <= PositionToleranceMm) return null;
        var (ux, uy) = ((candidate.X1 - candidate.X0) / length, (candidate.Y1 - candidate.Y0) / length);
        var (ex, ey) = ((existing.X1 - existing.X0) / existingLength, (existing.Y1 - existing.Y0) / existingLength);
        if (Math.Abs(ux * ey - uy * ex) > Math.Sin(AngleToleranceDegrees * Math.PI / 180.0)) return null;

        double Along(double x, double y) => (x - candidate.X0) * ux + (y - candidate.Y0) * uy;
        double Across(double x, double y) => (x - candidate.X0) * uy - (y - candidate.Y0) * ux;
        var (t0, t1) = (Along(existing.X0, existing.Y0), Along(existing.X1, existing.Y1));
        var (d0, d1) = (Across(existing.X0, existing.Y0), Across(existing.X1, existing.Y1));
        var (z0, z1) = (existing.Z0, existing.Z1);
        if (t1 < t0) (t0, t1, d0, d1, z0, z1) = (t1, t0, d1, d0, z1, z0);

        var from = Math.Max(0.0, t0);
        var to = Math.Min(length, t1);
        if (to <= from) return null;
        // Offset and height of the existing axis where the shared stretch starts and ends (it may be slightly skew or sloped).
        double At(double a, double b, double t) => a + (b - a) * (t - t0) / (t1 - t0);
        double CandidateZ(double t) => candidate.Z0 + (candidate.Z1 - candidate.Z0) * t / length;
        foreach (var t in new[] { from, to })
            if (Math.Abs(At(d0, d1, t)) > PositionToleranceMm || Math.Abs(At(z0, z1, t) - CandidateZ(t)) > PositionToleranceMm)
                return null;
        return (from, to);
    }

    // The stretches of candidate (mm of arc from its start) that run along existing: two when existing wraps past 0.
    internal static IEnumerable<(double From, double To)> Shared(ArcAxis existing, ArcAxis candidate)
    {
        if (existing.Sweep <= 0 || candidate.Sweep <= 0) yield break;
        if (Math.Abs(existing.Z - candidate.Z) > PositionToleranceMm || Math.Abs(existing.Radius - candidate.Radius) > PositionToleranceMm)
            yield break;
        if (Math.Sqrt(Math.Pow(existing.Cx - candidate.Cx, 2) + Math.Pow(existing.Cy - candidate.Cy, 2)) > PositionToleranceMm)
            yield break;
        // Start of existing measured counter-clockwise from the start of candidate, in [0, 2π).
        var start = ((existing.StartAngle - candidate.StartAngle) % (2 * Math.PI) + 2 * Math.PI) % (2 * Math.PI);
        foreach (var s in new[] { start, start - 2 * Math.PI })
        {
            var from = Math.Max(0.0, s);
            var to = Math.Min(candidate.Sweep, s + existing.Sweep);
            if (to > from) yield return (from * candidate.Radius, to * candidate.Radius);
        }
    }

    // Total length covered by stretches that may overlap one another.
    internal static double Union(IEnumerable<(double From, double To)> stretches)
    {
        var (total, end) = (0.0, double.NegativeInfinity);
        foreach (var (from, to) in stretches.OrderBy(s => s.From))
        {
            if (to <= end) continue;
            total += to - Math.Max(from, end);
            end = to;
        }
        return total;
    }
}
