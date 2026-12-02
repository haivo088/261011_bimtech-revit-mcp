using System.Globalization;
using System.IO;
using System.Text.Json;
using Autodesk.Revit.DB;
using Bimtech.RevitMcp.Commands.Common;
using Bimtech.RevitMcp.Commands.Plans;
using Bimtech.RevitMcp.Data;
using Bimtech.RevitMcp.Planning;
using Bimtech.RevitMcp.Protocol;
using Bimtech.RevitMcp.Ui;
using Bimtech.StructuralCore;
using Bimtech.StructuralCore.Families;
using Bimtech.StructuralCore.Piles;

namespace Bimtech.RevitMcp.Commands.Structural;

// Piles and pile caps from clean data (pile/1.1 + cap/1.0, read from the foundation plan through InnoCAD) instead of a
// CAD scan. Positions are from the data's grid origin, which sits on the Project Base Point (checked, as for columns).
// Items are create_pile_cap items, one per cap with its piles and the lean concrete drawn under it. Read-only: saves a
// plan, no Transaction.
//   - Level: capLevelId, else the level at the most common cap top; each cap's top = level + (data top - level).
//   - Cap type: a Foundation Slab type of that thickness (not the lean type) -> BTC-DaiMong_<t> created at commit from
//     BTC-DaiMong_1500 (or any slab type with layers) -> Blocked.
//   - Pile type per diameter: D<d>_L<length> in BTC-CocTron_BeTong (or pileFamilyId), reused when its Diameter and
//     Depth match, else created at commit with Depth = length - embedment -> Blocked when the family is missing.
//   - Lean concrete: lotFloorTypeId, else BTC-BeTongLot_100, whose thickness must match the data; withLot=false skips it.
public sealed class ProposePilesFromDataCommand(PlanService plans, ReviewWindowHost review, ModelChangeTracker changes) : IRevitCommand
{
    public string Method => "propose_piles_from_data";
    public CommandAccess Access => CommandAccess.Read;

    private const double MatchToleranceMm = 1.0;

    public object? Execute(CommandContext context)
    {
        var p = context.Params;
        var document = context.RequireDocument();
        if (document.IsFamilyDocument)
            throw new RpcException(RpcErrorCodes.NotWritable, "The active document is a family. Open a project model.");
        var path = p.RequireString("dataPath", 1024);
        var capPath = p.GetString("capDataPath", 1024) ?? DefaultCapPath(path);
        var capJson = DataFileInput.Read(capPath, json => json, "capDataPath");
        var data = DataFileInput.Read(path, json => PileDataReader.Parse(json, capJson));

        var level = p.Has("capLevelId")
            ? StructuralJson.RequireLevel(document, p.RequireElementId("capLevelId"), "capLevelId")
            : FindCapLevel(document, data);
        var levelMm = UnitConvert.Length(level.Elevation);

        var slabTypes = PileDefaults.CollectFoundationSlabTypes(document);
        var lotType = ResolveLotType(document, p, slabTypes, data.LeanMm);
        var capTypes = slabTypes.Where(t => t.Id != lotType?.Id).ToList();
        var capTemplate = PileDefaults.FindByName(capTypes, PileDefaults.CapTypeName)
            ?? capTypes.FirstOrDefault(t => t.GetCompoundStructure() is not null);
        var pileFamily = p.Has("pileFamilyId")
            ? document.GetElement(p.RequireElementId("pileFamilyId")) as Family
              ?? throw RpcException.InvalidParams("pileFamilyId", "is not a family.")
            : DefaultFamilies.Find(document, DefaultFamilies.PileFamilyName);

        var pileChoices = new Dictionary<double, PileTypeChoice>();
        var basePoint = BasePoint.GetProjectBasePoint(document).Position;
        var items = PileDataPlanner.BuildItems(
            data, UnitConvert.Length(basePoint.X), UnitConvert.Length(basePoint.Y), RevitJson.Id(level.Id), level.Name, levelMm,
            thickness => ChooseCapType(capTypes, capTemplate, thickness),
            diameter => pileChoices.TryGetValue(diameter, out var known)
                ? known
                : pileChoices[diameter] = ChoosePileType(document, pileFamily, diameter, data.LengthMm, data.EmbedMm),
            lotType is null ? null : RevitJson.Id(lotType.Id),
            DataPlacement.CheckOrigin(document, data.Source.Origin, basePoint));

        var total = data.Caps.Count * (lotType is null ? 1 : 2) + data.Piles.Count;
        if (total > context.Settings.MaxElementsPerWrite)
            throw RpcException.InvalidParams("dataPath",
                $"the data has {total} caps, lean slabs and piles, above the limit of {context.Settings.MaxElementsPerWrite} per call "
                + "set in BIMTECH MCP Settings. Ask the user to raise the limit.");

        var plan = plans.Create(
            PlanStorageLocation.For(document),
            kind: "create_piles",
            title: string.Format(CultureInfo.InvariantCulture, PileDataText.Title, data.Caps.Count, data.Piles.Count, level.Name,
                data.Source.Drawing ?? "?"),
            scope: JsonSerializer.SerializeToElement(new
            {
                dataPath = path,
                capDataPath = capPath,
                source = data.Source,
                capLevel = StructuralJson.Ref(level),
                lotType = lotType?.Name,
                dataIssues = data.Issues,
            }),
            items: items,
            modelStamp: changes.Current(document));
        review.Show(plan, context.UIApplication);

        return new
        {
            plan = PlanResults.Status(plan),
            caps = items.Count(i => i.ItemId != PileDataPlanner.NoCapItem),
            piles = data.Piles.Count,
            blocked = items.Where(i => i.Tier == PlanTier.Blocked).Select(i => new { i.ItemId, reason = i.Reasons.FirstOrDefault() }),
            capLevel = StructuralJson.Ref(level),
            capThicknessesMm = data.Caps.Select(c => c.Thickness).Distinct().Order(),
            pileTypes = pileChoices.Values.Select(c => new { c.Name, c.Text, c.Problem }),
            lotType = lotType?.Name,
            source = data.Source,
            dataIssues = data.Issues,
            reviewWindow = plan.Approval?.Automatic == true ? "not opened: auto-approved" : "opened",
            note = "Nothing was changed in the model. One item per cap with its piles and lean concrete; no CAD is needed. "
                + "Tell the user about dataIssues and blocked items, ask them to review in Revit, then wait_for_plan or "
                + "get_plan_status and commit_plan.",
        };
    }

    // <name>_pile.json -> <name>_cap.json next to it.
    private static string DefaultCapPath(string pilePath)
    {
        var name = Path.GetFileName(pilePath);
        if (!name.EndsWith("_pile.json", StringComparison.OrdinalIgnoreCase))
            throw RpcException.InvalidParams("capDataPath", "dataPath is not a <name>_pile.json file: pass capDataPath.");
        return Path.Combine(Path.GetDirectoryName(pilePath) ?? "", name[..^"_pile.json".Length] + "_cap.json");
    }

    // The level at the most common cap top (e.g. Level 0 at -650 for caps whose top is -650).
    private static Level FindCapLevel(Document document, PileDataSet data)
    {
        var top = data.Caps.GroupBy(c => Math.Round(c.Top)).OrderByDescending(g => g.Count()).First().Key;
        return new FilteredElementCollector(document).OfClass(typeof(Level)).Cast<Level>()
                .FirstOrDefault(l => Math.Abs(UnitConvert.Length(l.Elevation) - top) <= MatchToleranceMm)
            ?? throw RpcException.InvalidParams("capLevelId",
                $"the model has no level at the cap top {top:0} mm. Pass capLevelId (caps are offset from it).");
    }

    private static FloorType? ResolveLotType(Document document, CommandParams p, IReadOnlyList<FloorType> slabTypes, double leanMm)
    {
        if (!p.GetBool("withLot", true)) return null;
        var type = p.Has("lotFloorTypeId")
            ? document.GetElement(p.RequireElementId("lotFloorTypeId")) as FloorType
              ?? throw RpcException.InvalidParams("lotFloorTypeId", "is not a Foundation Slab type.")
            : PileDefaults.FindByName(slabTypes, PileDefaults.LotTypeName)
              ?? throw RpcException.InvalidParams("lotFloorTypeId",
                  $"no lean concrete type {PileDefaults.LotTypeName}: call load_default_family kind=pile, pass lotFloorTypeId, or set withLot=false.");
        var thickness = PileFoundationPlacer.CapThicknessFeet(type) is { } feet ? UnitConvert.Length(feet) : (double?)null;
        if (leanMm > 0 && (thickness is null || Math.Abs(thickness.Value - leanMm) > MatchToleranceMm))
            throw RpcException.InvalidParams("lotFloorTypeId",
                $"type {type.Name} is {thickness?.ToString("0", CultureInfo.InvariantCulture) ?? "?"} mm thick; the data's lean concrete is {leanMm:0} mm.");
        return type;
    }

    private static CapTypeChoice ChooseCapType(IReadOnlyList<FloorType> capTypes, FloorType? template, double thickness)
    {
        if (PileDefaults.FindByThickness(capTypes, thickness) is { } found)
            return new CapTypeChoice(RevitJson.Id(found.Id), null, Format(PileDataText.CapTypeExact, found.Name), null);
        var name = $"BTC-DaiMong_{thickness:0}";
        return template is null
            ? new CapTypeChoice(null, null, Format(PileDataText.CapTypeNew, name), Format(PileDataText.NoCapTypeProblem, thickness))
            : new CapTypeChoice(null, RevitJson.Id(template.Id), Format(PileDataText.CapTypeNew, name), null);
    }

    private static PileTypeChoice ChoosePileType(Document document, Family? family, double diameter, double length, double embed)
    {
        var name = $"D{diameter:0}_L{length:0}";
        if (family is null)
            return new PileTypeChoice(null, null, name, Format(PileDataText.PileTypeNew, name),
                Format(PileDataText.NoPileFamilyProblem, DefaultFamilies.PileFamilyName));
        var symbols = family.GetFamilySymbolIds().Select(document.GetElement).OfType<FamilySymbol>().ToList();
        if (symbols.FirstOrDefault(s => string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase)) is { } existing)
        {
            var d = SymbolParameters.ReadLengthMm(existing, PileTypeMatcher.PileDiameterParam);
            var depth = SymbolParameters.ReadLengthMm(existing, PileFoundationPlacer.PileDepthParam);
            var matches = d is not null && depth is not null
                && Math.Abs(d.Value - diameter) <= MatchToleranceMm && Math.Abs(depth.Value - (length - embed)) <= MatchToleranceMm;
            return matches
                ? new PileTypeChoice(RevitJson.Id(existing.Id), null, name, Format(PileDataText.PileTypeExact, name), null)
                : new PileTypeChoice(null, null, name, Format(PileDataText.PileTypeExact, name),
                    Format(PileDataText.PileTypeMismatch, name, d ?? 0, depth ?? 0));
        }
        return symbols.Count == 0
            ? new PileTypeChoice(null, null, name, Format(PileDataText.PileTypeNew, name),
                Format(PileDataText.NoPileFamilyProblem, family.Name))
            : new PileTypeChoice(null, RevitJson.Id(symbols[0].Id), name, Format(PileDataText.PileTypeNew, name), null);
    }

    private static string Format(string template, params object[] args) =>
        string.Format(CultureInfo.InvariantCulture, template, args);
}
