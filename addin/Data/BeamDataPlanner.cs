using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Bimtech.RevitMcp.Planning;

namespace Bimtech.RevitMcp.Data;

// The beam type a group will use, decided by the command (needs Revit): an existing type, a b x h type to create in a
// family, or a problem that blocks the group.
public sealed record BeamTypeChoice(string? TypeId, string? TemplateFamilyId, string Text, string? Problem)
{
    public bool CreatesType => TypeId is null && Problem is null;
}

// Turns beam/1.0 data into create_beams review items (so CreateBeamsAction, the preview
// and commit_plan work unchanged): one item per type and b x h, each beam keeping its own name as Mark; beams flagged by
// the extraction, a type written with another size than b x h (built from b x h) and arcs of unsure direction go to
// their own item (-xem) that the reviewer decides. Beams without size and strips that are not beams are not built.
// Coordinates are passed as read (never rounded). No Revit types.
public static class BeamDataPlanner
{
    public const string Action = "create_beams";
    public const double CheckedConfidence = 0.9;
    // Below PlanConfidence.AutoApproveFrom: the reviewer decides.
    public const double LookConfidence = 0.45;
    public const double UncheckedConfidence = 0.4;
    private const int MaxListed = 8;

    private const string TypeSizeMismatch = "Type ghi {0} khác kích thước b x h {1}: dựng theo b x h, kiểm tra lại tên dầm.";
    private const string ArcDirection = "Có {0} dầm cong không rõ chiều cung (length không khớp hoặc không có length và cung quá nửa vòng): kiểm tra hai đầu cung.";

    private static readonly Regex SizeName = new(@"^\s*(\d+(?:\.\d+)?)\s*[xX\u00D7*]\s*(\d+(?:\.\d+)?)\s*$", RegexOptions.CultureInvariant);

    public static List<PlanItem> BuildItems(
        BeamDataSet data, double baseXmm, double baseYmm, string levelId, string levelName,
        Func<string, double, double, BeamTypeChoice> chooseType, string? originProblem)
    {
        var src = data.Source;
        var offsetMm = src.TopOffsetMm ?? 0;
        var common = new List<string>
        {
            Format(BeamDataText.FromData, src.Schema, src.Drawing ?? "?", src.Src ?? "?", src.SrcHash ?? "?", src.GridFile ?? "?"),
            BeamDataText.Supports,
            BeamDataText.Existing,
            Format(BeamDataText.Top, levelName, offsetMm),
        };
        if (originProblem is not null) common.Add(Format(DataText.OriginProblem, originProblem));

        var items = new List<PlanItem>();
        // One group per (type, b, h): a missing type takes its b x h; a type written with another size keeps its own
        // group, labelled by b x h, and goes to -xem.
        var groups = data.Buildable
            .GroupBy(b => (Type: TypeOf(b), B: b.B!.Value, H: b.H!.Value))
            .Select(g =>
            {
                var size = SizeText(g.Key.B, g.Key.H);
                var mismatch = Disagrees(g.Key.Type, g.Key.B, g.Key.H);
                return (Beams: g.ToList(), g.Key.Type, Size: size, Mismatch: mismatch, Label: mismatch ? $"{size}(type {g.Key.Type})" : g.Key.Type);
            })
            .ToList();
        var shared = groups.GroupBy(g => g.Label).Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet();
        groups = groups.Select(g => shared.Contains(g.Label) ? g with { Label = g.Label + "-" + g.Size } : g).ToList();

        foreach (var byType in groups.OrderBy(g => g.Label, StringComparer.Ordinal))
        {
            var (bMm, hMm) = (byType.Beams[0].B!.Value, byType.Beams[0].H!.Value);
            var choice = chooseType(byType.Mismatch ? byType.Size : byType.Type, bMm, hMm);
            foreach (var look in new[] { false, true })
            {
                var group = byType.Beams.Where(b => (byType.Mismatch || NeedsLook(b)) == look).ToList();
                if (group.Count == 0) continue;

                // A blocking problem comes first: the command and the review window show the first reason.
                var reasons = choice.Problem is null ? new List<string>(common) : [choice.Problem, .. common];
                reasons.Add(choice.Text);
                if (choice.CreatesType) reasons.Add(BeamDataText.NewType);
                if (byType.Mismatch) reasons.Add(Format(TypeSizeMismatch, byType.Type, byType.Size));
                reasons.Add(Format(BeamDataText.Names, List(group.Select(b => b.Name ?? "?").Distinct())));
                var derived = group.Where(b => b.SizeFrom is not null and not "label").ToList();
                if (derived.Count > 0)
                    reasons.Add(Format(BeamDataText.SizeDerived, derived.Count,
                        string.Join(", ", derived.Select(b => BeamDataText.SizeFromNames.GetValueOrDefault(b.SizeFrom!, b.SizeFrom!)).Distinct())));
                var flags = group.SelectMany(b => b.Flags).Where(f => f != BeamDataReader.ArcDirectionFlag).Distinct()
                    .Select(f => BeamDataText.FlagNames.GetValueOrDefault(f, f)).ToList();
                if (flags.Count > 0) reasons.Add(Format(BeamDataText.Flagged, string.Join(", ", flags)));
                reasons.Add(Format(BeamDataText.At, List(group.Select(b => b.GridStart))));
                var arcs = group.Count(b => b.IsArc);
                if (arcs > 0) reasons.Add(Format(BeamDataText.Arcs, arcs));
                var unsure = group.Count(b => b.Flags.Contains(BeamDataReader.ArcDirectionFlag));
                if (unsure > 0) reasons.Add(Format(ArcDirection, unsure));

                var confidence = originProblem is not null || look
                    ? UncheckedConfidence
                    : choice.CreatesType ? LookConfidence : CheckedConfidence;
                var length = group.Sum(b => b.Length) / 1000;
                items.Add(new PlanItem
                {
                    ItemId = "B-" + byType.Label + (look ? "-xem" : ""),
                    Action = Action,
                    Confidence = confidence,
                    Tier = choice.Problem is null ? PlanTier.Review : PlanTier.Blocked,
                    Params = JsonSerializer.SerializeToElement(new
                    {
                        summary = Format(look ? BeamDataText.SummaryLook : BeamDataText.Summary, byType.Label, group.Count, length, choice.Text),
                        levelId,
                        offsetMm,
                        typeId = choice.TypeId,
                        templateFamilyId = choice.TypeId is null ? choice.TemplateFamilyId : null,
                        sizeBMm = bMm,
                        sizeHMm = hMm,
                        mark = (string?)null,
                        // Beam axes in model coordinates (mm), centre to centre of the supports, as read (not rounded);
                        // each keeps its name as Mark. A curved beam adds its circle (cx, cy, r): counter-clockwise from
                        // (x0,y0) to (x1,y1).
                        beams = group.Select(b => new
                        {
                            x0 = baseXmm + b.X1,
                            y0 = baseYmm + b.Y1,
                            x1 = baseXmm + b.X2,
                            y1 = baseYmm + b.Y2,
                            cx = b.IsArc ? baseXmm + b.Cx!.Value : (double?)null,
                            cy = b.IsArc ? baseYmm + b.Cy!.Value : (double?)null,
                            r = b.IsArc ? b.R : null,
                            mark = b.Name,
                        }).ToList(),
                    }),
                    Reasons = reasons,
                    Source = JsonSerializer.SerializeToElement(new
                    {
                        name = byType.Label,
                        category = "Structural Framing",
                        count = group.Count,
                        file = src.Drawing,
                        names = group.Select(b => b.Name).Distinct().ToList(),
                    }),
                });
            }
        }
        return items;
    }

    private static bool NeedsLook(DataBeam beam) => beam.NeedsLook || beam.Flags.Contains(BeamDataReader.ArcDirectionFlag);

    // The type as written; a missing one ("?" or blank) is named by its b x h.
    private static string TypeOf(DataBeam beam) =>
        string.IsNullOrWhiteSpace(beam.Type) || beam.Type == "?" ? SizeText(beam.B!.Value, beam.H!.Value) : beam.Type;

    // A type written as a size ("350x600") that is not b x h. A type that is not a size cannot be checked.
    private static bool Disagrees(string type, double b, double h)
    {
        var match = SizeName.Match(type);
        return match.Success
            && (Math.Abs(double.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture) - b) > 0.5
                || Math.Abs(double.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture) - h) > 0.5);
    }

    private static string SizeText(double b, double h) => Format("{0:0.##}x{1:0.##}", b, h);

    private static string List(IEnumerable<string> names)
    {
        var list = names.ToList();
        return string.Join(", ", list.Take(MaxListed)) + (list.Count > MaxListed ? "..." : "");
    }

    private static string Format(string template, params object[] args) =>
        string.Format(CultureInfo.InvariantCulture, template, args);
}
