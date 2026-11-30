using System.Text.Json;
using Bimtech.RevitMcp.Data;
using Bimtech.RevitMcp.Planning;
using Xunit;

namespace Bimtech.RevitMcp.Planning.Tests;

// Columns from clean data (column/1.0) instead of a CAD scan: reading, review items per type, kinds, existing columns.
public sealed class ColumnDataTests
{
    private static readonly string FixturePath = Path.Combine(AppContext.BaseDirectory, "Data", "MB_KC_Tang2_column.json");
    private static ColumnDataSet Fixture() => ColumnDataReader.Parse(File.ReadAllText(FixturePath));

    private static readonly ColumnTypeChoice Existing = new("777", null, "Type 350x1400", null);
    private static readonly ColumnTypeChoice NewType = new(null, "888", "Type mới trong BTC-CotCN_BeTong", null);

    private static ColumnDataPlanner.Result Plan(ColumnDataSet data, Func<string, double, double, ColumnTypeChoice>? choose = null,
        Func<double, double, bool>? existing = null, string? origin = null) =>
        ColumnDataPlanner.BuildItems(data, 100, 200, "311", "694", choose ?? ((_, _, _) => Existing), existing ?? ((_, _) => false), origin);

    // ---- reading ----

    [Fact]
    public void The_real_file_reads_51_checked_visible_columns_on_level_2()
    {
        var data = Fixture();

        Assert.StartsWith("column/1.", data.Source.Schema);
        Assert.Equal(("Level 2", "next", "MB_KC_Tang2_grid.json"), (data.Source.LevelBase, data.Source.LevelTop, data.Source.GridFile));
        Assert.Equal(51, data.Columns.Count);
        Assert.All(data.Columns, c => Assert.Equal("visible", c.Kind));
        Assert.True(data.IsChecked);
        Assert.Equal(51, data.Checks.DynSizeOk);
        Assert.Equal(7, data.WallLike);
        Assert.Equal(
            new Dictionary<string, int> { ["C1000x1000"] = 18, ["C350x1300"] = 4, ["C350x1400"] = 28, ["C500x1700"] = 1 },
            data.Columns.GroupBy(c => c.Type).ToDictionary(g => g.Key, g => g.Count()));
    }

    [Fact]
    public void The_long_side_runs_along_x_at_0_degrees_and_along_y_at_90()
    {
        var along0 = new DataColumn("C350x1400", "visible", 0, 0, 350, 1400, 0, "A-1", null, null);
        var along90 = along0 with { RotationDeg = 90 };

        Assert.Equal((1400.0, 350.0), (along0.SizeXmm, along0.SizeYmm));
        Assert.Equal((350.0, 1400.0), (along90.SizeXmm, along90.SizeYmm));
    }

    [Theory]
    [InlineData("\"schema\":\"column/1.0\"", "\"schema\":\"column/2.0\"", "meta.schema")]
    [InlineData("\"unit\":\"mm\"", "\"unit\":\"inch\"", "meta.unit")]
    [InlineData(",0,\"A-1\"", ",45,\"A-1\"", "rotation_deg")]
    [InlineData("350,1400", "0,1400", "positive")]
    public void Data_this_version_cannot_place_is_refused(string from, string to, string field)
    {
        var error = Assert.Throws<DataFileException>(() => ColumnDataReader.Parse(Minimal().Replace(from, to)));
        Assert.Contains(field, error.Message);
    }

    // ---- tolerance (KCI-S-02-106: fitted angles -2.8e-12 and sizes 299.87 failed twice before) ----

    [Theory]
    [InlineData("-2.8e-12", 0)]
    [InlineData("0.009", 0)]
    [InlineData("179.995", 0)]
    [InlineData("90.004", 90)]
    [InlineData("-90.002", 90)]
    public void A_rotation_within_a_hundredth_of_a_degree_counts_as_0_or_90(string rotation, double expected)
    {
        var data = ColumnDataReader.Parse(Minimal().Replace(",0,\"A-1\"", $",{rotation},\"A-1\""));

        Assert.Equal(expected, data.Columns.Single().RotationDeg);
        Assert.Equal(1, data.Adjustments.AnglesSnapped);
        Assert.Equal("A-1", data.Adjustments.WorstAngleAt);
    }

    [Fact]
    public void A_rotation_off_by_more_than_the_tolerance_is_refused()
    {
        var error = Assert.Throws<DataFileException>(() => ColumnDataReader.Parse(Minimal().Replace(",0,\"A-1\"", ",0.02,\"A-1\"")));
        Assert.Contains("rotation_deg", error.Message);
    }

    [Fact]
    public void Sizes_within_1_mm_take_the_design_size_from_the_type_name_and_report_the_largest_change()
    {
        var data = ColumnDataReader.Parse(TwoOfAType("350.13,1399.9", "349.6,1400"));

        Assert.All(data.Columns, c => Assert.Equal((350.0, 1400.0), (c.B, c.H)));
        Assert.Equal((2, 0.4, "B-1"), (data.Adjustments.SizesSnapped, Math.Round(data.Adjustments.MaxSizeDevMm, 6), data.Adjustments.WorstSizeAt));
        Assert.Contains(Plan(data).Items.Single().Reasons, r => r.Contains("Đã nắn sai số nhỏ") && r.Contains("B-1"));
    }

    [Fact]
    public void The_types_table_size_wins_over_the_type_name()
    {
        var json = TwoOfAType("349.5,1400", "350,1400").Replace("\"columns\":",
            "\"types\":{\"cols\":[\"type\",\"shape\",\"b\",\"h\",\"d\",\"count\"],\"rows\":[[\"C350x1400\",\"rect\",349.5,1400,null,2]]},\"columns\":");

        Assert.All(ColumnDataReader.Parse(json).Columns, c => Assert.Equal(349.5, c.B));
    }

    [Fact]
    public void A_size_off_by_more_than_1_mm_is_still_a_different_type()
    {
        var error = Assert.Throws<DataFileException>(() => ColumnDataReader.Parse(TwoOfAType("350,1400", "352,1400")));
        Assert.Contains("mixes shapes or sizes", error.Message);
        Assert.Contains("B-1", error.Message);
    }

    [Fact]
    public void Exact_data_is_not_adjusted()
    {
        Assert.False(Fixture().Adjustments.Any);
        Assert.DoesNotContain(Plan(Fixture()).Items.SelectMany(i => i.Reasons), r => r.Contains("Đã nắn"));
    }

    // ---- review items ----

    [Fact]
    public void One_item_per_type_holds_every_column_in_model_coordinates()
    {
        var result = Plan(Fixture());

        Assert.Equal(["K-C1000x1000", "K-C350x1300", "K-C350x1400", "K-C500x1700"], result.Items.Select(i => i.ItemId));
        Assert.Equal(51, result.Items.Sum(i => i.Params.GetProperty("columns").GetArrayLength()));
        Assert.All(result.Items, item =>
        {
            Assert.Equal("create_columns", item.Action);
            Assert.Equal(PlanTier.Review, item.Tier);
            Assert.Equal(ColumnDataPlanner.CheckedConfidence, item.Confidence);
            Assert.Equal("311", item.Params.GetProperty("baseLevelId").GetString());
            Assert.Equal("777", item.Params.GetProperty("typeId").GetString());
        });
        // First C350x1400 of the file: centre (6750, 175) from A-1, long side along X.
        var column = Columns(result, "K-C350x1400").First(c => c.GetProperty("at").GetString() == "A-2(+50,+175)");
        Assert.Equal((6850.0, 375.0), (column.GetProperty("x").GetDouble(), column.GetProperty("y").GetDouble()));
        Assert.Equal((1400.0, 350.0, 0.0), (column.GetProperty("lengthMm").GetDouble(), column.GetProperty("widthMm").GetDouble(),
            column.GetProperty("angleDeg").GetDouble()));
        Assert.Equal((350.0, 1400.0), (Params(result, "K-C350x1400").GetProperty("sizeAMm").GetDouble(),
            Params(result, "K-C350x1400").GetProperty("sizeBMm").GetDouble()));
    }

    [Fact]
    public void Columns_already_in_the_model_are_skipped_and_counted()
    {
        var result = Plan(Fixture(), existing: (x, y) => x == 6850 && y == 375);

        Assert.Equal(1, result.SkippedExisting);
        Assert.Equal(27, Columns(result, "K-C350x1400").Count);
        Assert.Contains(result.Items.Single(i => i.ItemId == "K-C350x1400").Reasons, r => r.Contains("1 cột đã có"));
    }

    [Fact]
    public void A_type_to_create_needs_a_look_and_a_missing_type_blocks()
    {
        var created = Plan(Fixture(), choose: (_, _, _) => NewType);
        Assert.All(created.Items, item =>
        {
            Assert.Equal(ColumnDataPlanner.LookConfidence, item.Confidence);
            Assert.Equal("888", item.Params.GetProperty("templateFamilyId").GetString());
        });
        Assert.True(ColumnDataPlanner.LookConfidence < PlanConfidence.AutoApproveFrom);

        var blocked = Plan(Fixture(), choose: (_, _, _) => new ColumnTypeChoice(null, null, "chưa có Type", "no family"));
        Assert.All(blocked.Items, item =>
        {
            Assert.Equal(PlanTier.Blocked, item.Tier);
            Assert.Equal("no family", item.Reasons[0]);
        });
    }

    [Fact]
    public void Hidden_columns_are_not_built_and_planted_ones_get_their_own_item()
    {
        var data = Fixture();
        var cols = data.Columns.ToList();
        cols[0] = cols[0] with { Kind = "hidden" };
        cols[1] = cols[1] with { Kind = "planted" };

        var result = Plan(data with { Columns = cols });

        Assert.Single(result.Hidden);
        var planted = Assert.Single(result.Items, i => i.ItemId == "K-" + cols[1].Type + "-cay");
        Assert.Equal(ColumnDataPlanner.UncheckedConfidence, planted.Confidence);
        Assert.Equal(49, result.Items.Where(i => !i.ItemId.EndsWith("-cay")).Sum(i => i.Params.GetProperty("columns").GetArrayLength()));
    }

    [Fact]
    public void A_model_grid_off_the_data_origin_leaves_every_group_to_the_reviewer()
    {
        var result = Plan(Fixture(), origin: "trục A cách Project Base Point 1800 mm");

        Assert.All(result.Items, item =>
        {
            Assert.Equal(ColumnDataPlanner.UncheckedConfidence, item.Confidence);
            Assert.Contains(item.Reasons, r => r.Contains("1800 mm"));
        });
    }

    // ---- round columns (column/1.1) ----

    [Fact]
    public void A_round_column_reads_its_diameter_as_both_sides_and_keeps_its_name()
    {
        var data = ColumnDataReader.Parse(Round());

        var round = data.Columns.First(c => c.Type == "D1300");
        Assert.True(round.IsRound);
        Assert.Equal((1300.0, 1300.0, 0.0, 1300.0), (round.B, round.H, round.RotationDeg, round.DiameterMm!.Value));
        Assert.Equal("C2", round.Name);
        var rect = data.Columns.Single(c => c.Type == "C250x600");
        Assert.False(rect.IsRound);
        Assert.Null(rect.DiameterMm);
        Assert.Equal(("rect", "CC1"), (rect.Shape, rect.Name));
    }

    [Fact]
    public void A_column_1_0_file_stays_rectangular_and_unnamed()
    {
        Assert.All(Fixture().Columns, c => Assert.Equal((DataColumn.Rect, (string?)null), (c.Shape, c.Name)));
    }

    [Theory]
    [InlineData("\"round\",1300", "\"round\",null", "diameter")]
    [InlineData("\"round\",1300", "\"round\",-5", "d must be positive")]
    [InlineData("\"round\",1300", "\"oval\",1300", "shape")]
    [InlineData("[\"C250x600\",\"visible\",8000", "[\"D1300\",\"visible\",8000", "mixes shapes or sizes")]
    public void A_round_column_this_version_cannot_place_is_refused(string from, string to, string message)
    {
        var error = Assert.Throws<DataFileException>(() => ColumnDataReader.Parse(Round().Replace(from, to)));
        Assert.Contains(message, error.Message);
    }

    [Fact]
    public void A_round_type_item_carries_its_diameter_and_the_member_names()
    {
        var result = Plan(ColumnDataReader.Parse(Round()));

        var item = Params(result, "K-D1300");
        Assert.Equal(("round", 1300.0), (item.GetProperty("shape").GetString(), item.GetProperty("diameterMm").GetDouble()));
        Assert.Equal((1300.0, 1300.0), (item.GetProperty("sizeAMm").GetDouble(), item.GetProperty("sizeBMm").GetDouble()));
        var columns = Columns(result, "K-D1300");
        Assert.Equal(["C2", "C2"], columns.Select(c => c.GetProperty("name").GetString()));
        Assert.All(columns, c => Assert.Equal((1300.0, 1300.0, 0.0),
            (c.GetProperty("lengthMm").GetDouble(), c.GetProperty("widthMm").GetDouble(), c.GetProperty("angleDeg").GetDouble())));
        Assert.Contains(result.Items.Single(i => i.ItemId == "K-D1300").Reasons, r => r.Contains("Cột tròn D1300"));
        Assert.Contains(result.Items.Single(i => i.ItemId == "K-D1300").Reasons, r => r.Contains("BTC-TenCauKien"));

        var rect = Params(result, "K-C250x600");
        Assert.Equal(JsonValueKind.Null, rect.GetProperty("diameterMm").ValueKind);
        Assert.Equal("rect", rect.GetProperty("shape").GetString());
    }

    [Fact]
    public void A_round_type_with_no_family_blocks_with_its_reason()
    {
        var result = Plan(ColumnDataReader.Parse(Round()), choose: (type, _, _) => type == "D1300"
            ? new ColumnTypeChoice(null, null, "chưa có Type", "Chưa có Type cột tròn D1300")
            : Existing);

        var round = result.Items.Single(i => i.ItemId == "K-D1300");
        Assert.Equal(PlanTier.Blocked, round.Tier);
        Assert.Equal("Chưa có Type cột tròn D1300", round.Reasons[0]);
        Assert.Equal(PlanTier.Review, result.Items.Single(i => i.ItemId == "K-C250x600").Tier);
    }

    // ---- helpers ----

    private static JsonElement Params(ColumnDataPlanner.Result result, string itemId) =>
        result.Items.Single(i => i.ItemId == itemId).Params;

    private static List<JsonElement> Columns(ColumnDataPlanner.Result result, string itemId) =>
        Params(result, itemId).GetProperty("columns").EnumerateArray().ToList();

    private static string Minimal() =>
        """
        {"meta":{"schema":"column/1.0","unit":"mm","level":{"base":"Level 2","top":"next"}},
         "columns":{"cols":["type","kind","x","y","b","h","rotation_deg","grid_ref"],
                    "rows":[["C350x1400","visible",0,0,350,1400,0,"A-1"]]},
         "checks":{"rectangles":true,"no_duplicates":true,"dyn_size_ok":1,"overlaps":0}}
        """;

    // Two C350x1400 columns at A-1 and B-1 with the given "b,h".
    private static string TwoOfAType(string first, string second) =>
        """
        {"meta":{"schema":"column/1.0","unit":"mm","level":{"base":"Level 2","top":"next"}},
         "columns":{"cols":["type","kind","x","y","b","h","rotation_deg","grid_ref"],
                    "rows":[["C350x1400","visible",0,0,FIRST,0,"A-1"],["C350x1400","visible",8000,0,SECOND,0,"B-1"]]},
         "checks":{"rectangles":true,"no_duplicates":true,"dyn_size_ok":2,"overlaps":0}}
        """.Replace("FIRST", first).Replace("SECOND", second);

    // Two round D1300 columns (b, h, rotation null) and one rectangular 250x600, as KCI-S-02-104 gives them.
    private static string Round() =>
        """
        {"meta":{"schema":"column/1.1","unit":"mm","origin":"Y4-X1","level":{"base":"TẦNG 1","top":"next"}},
         "columns":{"cols":["type","kind","x","y","b","h","rotation_deg","grid_ref","shape","d","name"],
                    "rows":[["D1300","visible",18065,-5250,null,null,null,"X3/Y3(+650,+150)","round",1300,"C2"],
                            ["D1300","visible",26415,-5900,null,null,null,"X6/Y3(+650,-500)","round",1300,"C2"],
                            ["C250x600","visible",8000,4000,250,600,90,"X2/Y6","rect",null,"CC1"]]},
         "checks":{"rectangles":true,"no_duplicates":true,"dyn_size_ok":3,"overlaps":0}}
        """;
}
