// Ảnh chụp dầm (khoá UniqueId) để so trước/sau QC: mỗi dầm một dòng, toạ độ tim tính từ Project Base Point.
string label = ctx.Has("label") ? ctx.Str("label") : "";
var only = ctx.Has("levels") ? ctx.Strs("levels").ToHashSet() : null;
string outPath = ctx.Has("outPath") ? ctx.Str("outPath") : null;
// NaN (dầm thẳng không có cx/cy/r, thiếu tham số b/h) ghi thành null: bridge (JsonSerializerDefaults.Web) không ghi được NaN.
double? R(double v, int d) => double.IsNaN(v) ? null : Math.Round(v, d);
double Mm(double ft) => QueryContext.Mm(ft);
double P(Element e, BuiltInParameter bip) => Mm(e.get_Parameter(bip)?.AsDouble() ?? 0);
double Size(FamilyInstance f, params string[] names) {
  foreach (var n in names) {
    var p = f.Symbol.LookupParameter(n) ?? f.LookupParameter(n);
    if (p != null && p.StorageType == StorageType.Double) return Mm(p.AsDouble());
  }
  return double.NaN;
}
var bp = BasePoint.GetProjectBasePoint(doc).Position;
var rows = new List<Dictionary<string, object>>();
foreach (var f in new FilteredElementCollector(doc).OfCategory(BuiltInCategory.OST_StructuralFraming).WhereElementIsNotElementType().OfType<FamilyInstance>()) {
  if (f.Location is not LocationCurve lc) continue;
  var levelId = f.get_Parameter(BuiltInParameter.INSTANCE_REFERENCE_LEVEL_PARAM)?.AsElementId();
  string level = levelId == null ? null : (doc.GetElement(levelId) as Level)?.Name;
  if (only != null && (level == null || !only.Contains(level))) continue;
  var c = lc.Curve; var p0 = c.GetEndPoint(0) - bp; var p1 = c.GetEndPoint(1) - bp;
  double cx = double.NaN, cy = double.NaN, r = double.NaN;
  if (c is Arc arc) { var cc = arc.Center - bp; cx = Mm(cc.X); cy = Mm(cc.Y); r = Mm(arc.Radius); }
  double vol = (f.get_Parameter(BuiltInParameter.HOST_VOLUME_COMPUTED)?.AsDouble() ?? 0) * 0.0283168466;
  rows.Add(new Dictionary<string, object> {
    ["id"] = f.Id.Value, ["uid"] = f.UniqueId,
    ["mark"] = f.get_Parameter(BuiltInParameter.ALL_MODEL_MARK)?.AsString(),
    ["name"] = f.LookupParameter("BTC-TenCauKien")?.AsString(),
    ["family"] = f.Symbol.FamilyName, ["type"] = f.Symbol.Name,
    ["b"] = R(Size(f, "b", "Width", "B"), 1), ["h"] = R(Size(f, "h", "Height", "H"), 1),
    ["level"] = level, ["curve"] = c is Arc ? "arc" : c is Line ? "line" : c.GetType().Name,
    ["x1"] = R(Mm(p0.X), 1), ["y1"] = R(Mm(p0.Y), 1), ["z1"] = R(Mm(p0.Z), 1),
    ["x2"] = R(Mm(p1.X), 1), ["y2"] = R(Mm(p1.Y), 1), ["z2"] = R(Mm(p1.Z), 1),
    ["cx"] = R(cx, 1), ["cy"] = R(cy, 1), ["r"] = R(r, 1), ["len"] = R(Mm(c.Length), 1),
    ["startOff"] = R(P(f, BuiltInParameter.STRUCTURAL_BEAM_END0_ELEVATION), 1),
    ["endOff"] = R(P(f, BuiltInParameter.STRUCTURAL_BEAM_END1_ELEVATION), 1),
    ["zJust"] = f.get_Parameter(BuiltInParameter.Z_JUSTIFICATION)?.AsInteger(),
    ["yJust"] = f.get_Parameter(BuiltInParameter.Y_JUSTIFICATION)?.AsInteger(),
    ["zOff"] = R(P(f, BuiltInParameter.Z_OFFSET_VALUE), 1), ["yOff"] = R(P(f, BuiltInParameter.Y_OFFSET_VALUE), 1),
    ["join0"] = StructuralFramingUtils.IsJoinAllowedAtEnd(f, 0), ["join1"] = StructuralFramingUtils.IsJoinAllowedAtEnd(f, 1),
    ["vol"] = R(vol, 4),
  });
}
rows = rows.OrderBy(x => (string)x["level"] ?? "").ThenBy(x => (string)x["mark"] ?? "").ThenBy(x => (double?)x["x1"] ?? 0).ToList();
double total = Math.Round(rows.Sum(x => (double?)x["vol"] ?? 0), 2);
double length = Math.Round(rows.Sum(x => (double?)x["len"] ?? 0) / 1000, 3);
var byType = rows.GroupBy(x => (string)x["type"]).OrderBy(g => g.Key).ToDictionary(g => g.Key, g => g.Count());
var byLevel = rows.GroupBy(x => (string)x["level"] ?? "?").OrderBy(g => g.Key).ToDictionary(g => g.Key, g => g.Count());
var pbp = new[] { Math.Round(Mm(bp.X), 3), Math.Round(Mm(bp.Y), 3), Math.Round(Mm(bp.Z), 3) };
string created = DateTime.Now.ToString("s");
int curved = rows.Count(x => (string)x["curve"] != "line");
if (outPath == null)
  return new { snapshot = label, doc = doc.Title, created, pbp, count = rows.Count, curved, length_m = length, vol = total, byLevel, byType, beams = rows };
var opts = new System.Text.Json.JsonSerializerOptions { WriteIndented = false, NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowNamedFloatingPointLiterals,
  Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(outPath)));
System.IO.File.WriteAllText(outPath, System.Text.Json.JsonSerializer.Serialize(
  new { snapshot = label, doc = doc.Title, created, pbp, count = rows.Count, length_m = length, vol = total, beams = rows }, opts), new UTF8Encoding(false));
var keys = rows.Count > 0 ? rows[0].Keys.ToList() : new List<string>();
string Cell(object v) { if (v == null) return ""; var s = v is double d ? (double.IsNaN(d) ? "" : d.ToString(System.Globalization.CultureInfo.InvariantCulture)) : v.ToString();
  return s.IndexOfAny(new[] { ',', '"', '\n' }) >= 0 ? "\"" + s.Replace("\"", "\"\"") + "\"" : s; }
string csv = System.IO.Path.ChangeExtension(outPath, ".csv");
System.IO.File.WriteAllLines(csv, new[] { string.Join(",", keys) }.Concat(rows.Select(x => string.Join(",", keys.Select(k => Cell(x[k]))))), new UTF8Encoding(true));
return new { snapshot = label, doc = doc.Title, created, pbp, count = rows.Count, curved, length_m = length, vol = total, byLevel, byType, file = outPath, csv };
