using System.Text.Json;
using Bimtech.RevitMcp.Data;
using Bimtech.RevitMcp.Planning;
using Xunit;

namespace Bimtech.RevitMcp.Planning.Tests;

// Piles and caps from clean data (pile/1.1 + cap/1.0, read through InnoCAD): reading both files, one create_pile_cap
// item per cap with its piles and the drawn lean concrete, cap offsets from the level, pile head checks and types.
public sealed class PileDataTests
{
    private static readonly string Dir = Path.Combine(AppContext.BaseDirectory, "Data");
    private static string PileJson => File.ReadAllText(Path.Combine(Dir, "MB_DaiMong_pile.json"));
    private static string CapJson => File.ReadAllText(Path.Combine(Dir, "MB_DaiMong_cap.json"));
    private static PileDataSet Fixture() => PileDataReader.Parse(PileJson, CapJson);

    private static readonly CapTypeChoice CapExact = new("700", null, "Type đài BTC-DaiMong_2500", null);
    private static PileTypeChoice PileExact(double d) => new($"8{d:0}", null, $"D{d:0}_L30000", $"Type cọc D{d:0}_L30000", null);
    private static PileTypeChoice PileNew(double d) => new(null, "900", $"D{d:0}_L30000", $"tạo Type cọc D{d:0}_L30000", null);

    private static List<PlanItem> Plan(PileDataSet data, Func<double, PileTypeChoice>? pile = null, string? origin = null,
        CapTypeChoice? cap = null) =>
        PileDataPlanner.BuildItems(data, 100, 200, "353872", "Level 0", -650, _ => cap ?? CapExact, pile ?? PileExact, "600", origin);

    [Fact]
    public void The_real_files_read_51_caps_and_128_piles_with_their_levels()
    {
        var data = Fixture();

        Assert.Equal(("pile/1.1", "cap/1.0", "MB_DaiMong.dwg"), (data.Source.Schema, data.Source.CapSchema, data.Source.Drawing));
        Assert.Equal((30000.0, 100.0, 100.0), (data.LengthMm, data.EmbedMm, data.LeanMm));
        Assert.Equal(51, data.Caps.Count);
        Assert.Equal(128, data.Piles.Count);
        Assert.Empty(data.Issues);
        Assert.All(data.Caps, c => Assert.NotNull(c.Lean));
        Assert.Equal(2, data.Caps.Count(c => c.Top == -1600));
        Assert.All(data.Piles, p => Assert.Equal(data.Caps.Single(c => c.Name == p.Cap).Bottom + 100, p.Top));
    }

    [Fact]
    public void One_cap_item_per_cap_offset_from_the_level_with_its_piles_and_drawn_lean_concrete()
    {
        var data = Fixture();
        var items = Plan(data);

        Assert.Equal(51, items.Count);
        Assert.All(items, i => Assert.Equal(("create_pile_cap", PlanTier.Review, PileDataPlanner.CheckedConfidence), (i.Action, i.Tier, i.Confidence)));
        Assert.Equal(128, items.Sum(i => i.Params.GetProperty("piles").GetArrayLength()));
        var core = items.Single(i => i.ItemId == "C-MTM2").Params;
        Assert.Equal((-950.0, 2500.0, "MTM2"),
            (core.GetProperty("capOffsetMm").GetDouble(), core.GetProperty("capThicknessMm").GetDouble(), core.GetProperty("mark").GetString()));
        Assert.Equal((100.0, 29900.0), (core.GetProperty("embedmentMm").GetDouble(), core.GetProperty("pileDepthMm").GetDouble()));

        var cap = data.Caps[0];
        var p = items[0].Params;
        Assert.Equal("C-" + cap.Name, items[0].ItemId);
        Assert.Equal(0.0, p.GetProperty("capOffsetMm").GetDouble());
        Assert.Equal("600", p.GetProperty("lotTypeId").GetString());
        // Model coordinates = data + base point (100, 200).
        var lean = p.GetProperty("lotOutline")[0];
        Assert.Equal((cap.Lean![0].X + 100, cap.Lean[0].Y + 200), (lean[0].GetDouble(), lean[1].GetDouble()));
        var pile = p.GetProperty("piles")[0];
        var dataPile = data.PilesOf(cap)[0];
        Assert.Equal((dataPile.X + 100, dataPile.Y + 200, dataPile.Id, dataPile.Kind),
            (pile.GetProperty("x").GetDouble(), pile.GetProperty("y").GetDouble(), pile.GetProperty("mark").GetString(), pile.GetProperty("comment").GetString()));
    }

    [Fact]
    public void Types_to_create_lower_the_item_and_a_shifted_origin_lowers_every_item()
    {
        var created = Plan(Fixture(), PileNew)[0];
        Assert.Equal(PileDataPlanner.LookConfidence, created.Confidence);
        var pile = created.Params.GetProperty("piles")[0];
        Assert.Equal((JsonValueKind.Null, "900"), (pile.GetProperty("typeId").ValueKind, pile.GetProperty("templateTypeId").GetString()));

        Assert.All(Plan(Fixture(), origin: "model chưa có trục A"), i => Assert.Equal(PileDataPlanner.UncheckedConfidence, i.Confidence));

        var blocked = Plan(Fixture(), cap: new CapTypeChoice(null, null, "tạo Type đài", "Model chưa có Type Foundation Slab"))[0];
        Assert.Equal((PlanTier.Blocked, "Model chưa có Type Foundation Slab"), (blocked.Tier, blocked.Reasons[0]));
    }

    [Fact]
    public void A_pile_head_that_is_not_the_cap_bottom_plus_embedment_blocks_its_cap()
    {
        var data = Fixture();
        var cap = data.Caps[0];
        var moved = data with { Piles = data.Piles.Select(p => p.Cap == cap.Name ? p with { Top = p.Top - 50 } : p).ToList() };

        var items = Plan(moved);

        Assert.Equal(PlanTier.Blocked, items[0].Tier);
        Assert.Contains("đỉnh cọc trong dữ liệu", items[0].Reasons[0]);
        Assert.All(items.Skip(1), i => Assert.Equal(PlanTier.Review, i.Tier));
    }

    [Fact]
    public void Piles_in_no_cap_get_one_blocked_item()
    {
        var data = Fixture();
        var lost = data with { Piles = [.. data.Piles, data.Piles[0] with { Id = "P999", Cap = null }] };

        var item = Plan(lost).Last();

        Assert.Equal((PileDataPlanner.NoCapItem, PlanTier.Blocked), (item.ItemId, item.Tier));
        Assert.Contains("P999", item.Reasons[0]);
    }

    [Theory]
    [InlineData("\"schema\": \"pile/1.1\"", "\"schema\": \"pile/1.0\"", "pile/1.0")]
    [InlineData("\"length_mm\": 30000", "\"length_mm\": null", "length_mm")]
    [InlineData("\"unit\": \"mm\"", "\"unit\": \"m\"", "meta.unit")]
    public void A_pile_file_this_version_cannot_place_is_refused(string from, string to, string field)
    {
        var json = Compact(PileJson);
        Assert.Contains(Compact(from), json);
        var error = Assert.Throws<DataFileException>(() => PileDataReader.Parse(json.Replace(Compact(from), Compact(to)), CapJson));
        Assert.Contains(field, error.Message);
    }

    [Fact]
    public void Files_from_different_snapshots_are_read_with_an_issue()
    {
        var cap = Compact(CapJson).Replace("\"src_hash\":\"07214bb0e01a0287\"", "\"src_hash\":\"0000000000000000\"");

        var data = PileDataReader.Parse(PileJson, cap);

        Assert.Contains(data.Issues, i => i.Contains("different snapshots"));
    }

    // The data files are written without spaces after ':' and ','.
    private static string Compact(string json) => json.Replace("\": ", "\":").Replace(", ", ",");
}
