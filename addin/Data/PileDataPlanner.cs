using System.Globalization;
using System.Text.Json;
using Bimtech.RevitMcp.Planning;

namespace Bimtech.RevitMcp.Data;

// The cap type a cap will use, decided by the command (needs Revit): an existing type, a type of that thickness to
// create at commit from TemplateTypeId, or a problem that blocks the cap.
public sealed record CapTypeChoice(string? TypeId, string? TemplateTypeId, string Text, string? Problem)
{
    public bool CreatesType => TypeId is null && Problem is null;
}

// The pile type of one diameter: an existing type, the type Name to create at commit from TemplateTypeId (Diameter,
// Depth and embedment set), or a problem that blocks every cap with such piles.
public sealed record PileTypeChoice(string? TypeId, string? TemplateTypeId, string Name, string Text, string? Problem)
{
    public bool CreatesType => TypeId is null && Problem is null;
}

// Turns pile/1.1 + cap/1.0 data into create_pile_cap review items: one item per cap with its piles and the lean
// concrete drawn under it. The cap top sits at the level plus capOffsetMm (data top - level elevation); piles are
// placed at the cap bottom, rise embedmentMm into it and go down pileDepthMm (length - embedment). Piles whose head
// in the data is not the cap bottom + embedment block their cap; piles in no cap get one Blocked item. No Revit types.
public static class PileDataPlanner
{
    public const string Action = "create_pile_cap";
    public const double CheckedConfidence = 0.9;
    // Below PlanConfidence.AutoApproveFrom: the reviewer decides.
    public const double LookConfidence = 0.45;
    public const double UncheckedConfidence = 0.4;
    public const string NoCapItem = "P-NOCAP";
    private const double LevelToleranceMm = 0.5;
    private const int MaxListed = 8;

    public static List<PlanItem> BuildItems(
        PileDataSet data, double baseXmm, double baseYmm, string levelId, string levelName, double levelElevationMm,
        Func<double, CapTypeChoice> capType, Func<double, PileTypeChoice> pileType, string? lotTypeId, string? originProblem)
    {
        var src = data.Source;
        var common = new List<string>
        {
            Format(PileDataText.FromData, src.Schema, src.CapSchema, src.Drawing ?? "?", src.Src ?? "?", src.SrcHash ?? "?", src.GridFile ?? "?"),
            Format(PileDataText.PileRule, data.LengthMm, data.EmbedMm, data.LengthMm - data.EmbedMm),
            PileDataText.Existing,
        };
        if (originProblem is not null) common.Add(Format(DataText.OriginProblem, originProblem));

        double[] ToModel((double X, double Y) p) => [Math.Round(baseXmm + p.X, 2), Math.Round(baseYmm + p.Y, 2)];

        var items = new List<PlanItem>();
        var index = 0;
        foreach (var cap in data.Caps)
        {
            index++;
            var name = cap.Name ?? $"#{index}";
            var choice = capType(cap.Thickness);
            var piles = data.PilesOf(cap);
            var problems = new List<string>();
            if (choice.Problem is not null) problems.Add(choice.Problem);

            var entries = new List<object>();
            var typeTexts = new List<string>();
            var createsPileType = false;
            foreach (var pile in piles)
            {
                if (pile.Diameter is not { } diameter)
                {
                    problems.Add(Format(PileDataText.NoDiameter, pile.Id, pile.GridRef));
                    continue;
                }
                var expected = cap.Bottom + data.EmbedMm;
                if (pile.Top is not { } top || Math.Abs(top - expected) > LevelToleranceMm)
                    problems.Add(Format(PileDataText.TopMismatch, pile.Id, pile.Top?.ToString("0", CultureInfo.InvariantCulture) ?? "?", expected));
                var type = pileType(diameter);
                if (type.Problem is not null && !problems.Contains(type.Problem)) problems.Add(type.Problem);
                createsPileType |= type.CreatesType;
                if (!typeTexts.Contains(type.Text)) typeTexts.Add(type.Text);
                var at = ToModel((pile.X, pile.Y));
                entries.Add(new
                {
                    x = at[0],
                    y = at[1],
                    diameterMm = diameter,
                    typeId = type.TypeId,
                    templateTypeId = type.TypeId is null ? type.TemplateTypeId : null,
                    typeName = type.Name,
                    mark = pile.Id,
                    comment = pile.Kind,
                });
            }

            var reasons = new List<string>(problems);
            reasons.AddRange(common);
            reasons.Add(Format(PileDataText.Top, cap.Top, levelName, cap.Top - levelElevationMm, cap.Bottom));
            reasons.Add(cap.Kind == "none" ? PileDataText.PlainKind : Format(PileDataText.Kind, cap.Kind));
            reasons.Add(choice.Text);
            if (choice.CreatesType) reasons.Add(PileDataText.NewCapType);
            reasons.AddRange(typeTexts);
            if (createsPileType) reasons.Add(PileDataText.NewPileType);
            var withLot = lotTypeId is not null && cap.Lean is not null;
            if (lotTypeId is not null && cap.Lean is null) reasons.Add(PileDataText.NoLean);
            if (piles.Count == 0) reasons.Add(PileDataText.NoPiles);

            var confidence = originProblem is not null ? UncheckedConfidence
                : choice.CreatesType || createsPileType ? LookConfidence
                : CheckedConfidence;
            var diameters = string.Join(", ", piles.Where(p => p.Diameter is not null)
                .GroupBy(p => p.Diameter!.Value).Select(g => $"{g.Count()}×D{g.Key:0}"));
            items.Add(new PlanItem
            {
                ItemId = "C-" + name,
                Action = Action,
                Confidence = confidence,
                Tier = problems.Count == 0 ? PlanTier.Review : PlanTier.Blocked,
                Params = JsonSerializer.SerializeToElement(new
                {
                    summary = Format(PileDataText.Summary, name, cap.Block, cap.Thickness, cap.Top,
                        piles.Count == 0 ? PileDataText.NoPilesShort : diameters, withLot ? PileDataText.LotShort : "", choice.Text),
                    capKey = cap.Kind,
                    capLevelId = levelId,
                    capOffsetMm = Math.Round(cap.Top - levelElevationMm, 2),
                    // Outlines in model coordinates (mm).
                    outline = cap.Points.Select(ToModel).ToList(),
                    capTypeId = choice.TypeId,
                    capThicknessMm = cap.Thickness,
                    capTemplateTypeId = choice.TypeId is null ? choice.TemplateTypeId : null,
                    mark = cap.Name,
                    lotTypeId = withLot ? lotTypeId : null,
                    lotOutline = withLot ? cap.Lean!.Select(ToModel).ToList() : null,
                    embedmentMm = data.EmbedMm,
                    pileDepthMm = data.LengthMm - data.EmbedMm,
                    join = true,
                    piles = entries,
                }),
                Reasons = reasons,
                Source = JsonSerializer.SerializeToElement(new
                {
                    name = $"{name} · {cap.Block} · {cap.GridRef}",
                    category = "Structural Foundations",
                    kind = cap.Kind,
                    file = src.Drawing,
                    piles = piles.Select(p => p.Id).ToList(),
                }),
            });
        }

        var names = data.Caps.Where(c => c.Name is not null).Select(c => c.Name!).ToHashSet();
        var orphans = data.Piles.Where(p => p.Cap is null || !names.Contains(p.Cap)).ToList();
        if (orphans.Count > 0)
            items.Add(new PlanItem
            {
                ItemId = NoCapItem,
                Action = Action,
                Tier = PlanTier.Blocked,
                Params = JsonSerializer.SerializeToElement(new
                {
                    summary = Format(PileDataText.NoCapSummary, orphans.Count),
                    piles = orphans.Select(p => new { x = ToModel((p.X, p.Y))[0], y = ToModel((p.X, p.Y))[1], diameterMm = p.Diameter, mark = p.Id }),
                }),
                Reasons = [Format(PileDataText.NoCap, string.Join(", ", orphans.Take(MaxListed).Select(p => $"{p.Id} {p.GridRef}"))
                    + (orphans.Count > MaxListed ? "..." : ""))],
                Source = JsonSerializer.SerializeToElement(new { name = PileDataText.NoCapName, category = "Structural Foundations" }),
            });
        return items;
    }

    private static string Format(string template, params object[] args) =>
        string.Format(CultureInfo.InvariantCulture, template, args);
}
