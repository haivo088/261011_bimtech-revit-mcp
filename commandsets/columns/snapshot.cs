// Ảnh chụp cột kết cấu (khoá UniqueId) để so trước/sau QC: mỗi cột một dòng.
string label = ctx.Has("label") ? ctx.Str("label") : "";
var only = ctx.Has("levels") ? ctx.Strs("levels").ToHashSet() : null;
string outPath = ctx.Has("outPath") ? ctx.Str("outPath") : null;
double R(double v, int d) => Math.Round(v, d);
string LevelName(Element e, BuiltInParameter bip) { var id = e.get_Parameter(bip)?.AsElementId(); return id == null ? null : (doc.GetElement(id) as Level)?.Name; }
double Off(Element e, BuiltInParameter bip) => QueryContext.Mm(e.get_Parameter(bip)?.AsDouble() ?? 0);
double? TypeLen(ElementType t, string name) { var p = t?.LookupParameter(name); return p != null && p.StorageType == StorageType.Double ? QueryContext.Mm(p.AsDouble()) : (double?)null; }
var rows = new List<Dictionary<string, object>>();
foreach (var c in new FilteredElementCollector(doc).OfCategory(BuiltInCategory.OST_StructuralColumns).OfClass(typeof(FamilyInstance)).Cast<FamilyInstance>()) {
  string baseLevel = LevelName(c, BuiltInParameter.FAMILY_BASE_LEVEL_PARAM);
  if (only != null && (baseLevel == null || !only.Contains(baseLevel))) continue;
  var t = doc.GetElement(c.GetTypeId()) as FamilySymbol;
  double? b = TypeLen(t, "b"), h = TypeLen(t, "h");
  string fam = t?.FamilyName ?? "";
  bool square = h == null && (fam.IndexOf("square", StringComparison.OrdinalIgnoreCase) >= 0 || fam.IndexOf("vuong", StringComparison.OrdinalIgnoreCase) >= 0 || fam.IndexOf("vuông", StringComparison.OrdinalIgnoreCase) >= 0);
  string shape = b == null ? "?" : h != null ? "rect" : square ? "square" : "round";
  double x = double.NaN, y = double.NaN, x2 = double.NaN, y2 = double.NaN, rot = double.NaN; bool slanted = false;
  if (c.Location is LocationPoint lp) { x = QueryContext.Mm(lp.Point.X); y = QueryContext.Mm(lp.Point.Y); rot = lp.Rotation * 180 / Math.PI % 360; if (rot < 0) rot += 360; }
  else if (c.Location is LocationCurve lc) { slanted = true; var p0 = lc.Curve.GetEndPoint(0); var p1 = lc.Curve.GetEndPoint(1);
    x = QueryContext.Mm(p0.X); y = QueryContext.Mm(p0.Y); x2 = QueryContext.Mm(p1.X); y2 = QueryContext.Mm(p1.Y); }
  double vol = (c.get_Parameter(BuiltInParameter.HOST_VOLUME_COMPUTED)?.AsDouble() ?? 0) * 0.0283168466;
  rows.Add(new Dictionary<string, object> {
    ["id"] = c.Id.Value, ["uid"] = c.UniqueId,
    ["mark"] = c.get_Parameter(BuiltInParameter.ALL_MODEL_MARK)?.AsString(),
    ["name"] = c.LookupParameter("BTC-TenCauKien")?.AsString(),
    ["family"] = fam, ["type"] = t?.Name, ["typeId"] = c.GetTypeId().Value, ["shape"] = shape,
    ["b"] = b == null ? (object)null : R(b.Value, 2), ["h"] = h == null ? (object)null : R(h.Value, 2),
    ["baseLevel"] = baseLevel, ["baseOff"] = R(Off(c, BuiltInParameter.FAMILY_BASE_LEVEL_OFFSET_PARAM), 2),
    ["topLevel"] = LevelName(c, BuiltInParameter.FAMILY_TOP_LEVEL_PARAM), ["topOff"] = R(Off(c, BuiltInParameter.FAMILY_TOP_LEVEL_OFFSET_PARAM), 2),
    ["x"] = R(x, 2), ["y"] = R(y, 2), ["rot"] = double.IsNaN(rot) ? double.NaN : R(rot, 6), ["mirrored"] = c.Mirrored,
    ["slanted"] = slanted, ["x2"] = R(x2, 2), ["y2"] = R(y2, 2),
    ["vol"] = R(vol, 4),
  });
}
rows = rows.OrderBy(r => (string)r["baseLevel"] ?? "").ThenBy(r => (double)r["x"]).ThenBy(r => (double)r["y"]).ToList();
double total = R(rows.Sum(r => (double)r["vol"]), 2);
var byType = rows.GroupBy(r => $"{r["family"]} : {r["type"]}").OrderBy(g => g.Key).ToDictionary(g => g.Key, g => g.Count());
var byLevel = rows.GroupBy(r => (string)r["baseLevel"] ?? "?").OrderBy(g => g.Key).ToDictionary(g => g.Key, g => g.Count());
string created = DateTime.Now.ToString("s");
if (outPath == null)
  return new { snapshot = label, doc = doc.Title, created, count = rows.Count, vol = total, byLevel, byType, columns = rows };
var opts = new System.Text.Json.JsonSerializerOptions { WriteIndented = false, NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowNamedFloatingPointLiterals,
  Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(outPath));
System.IO.File.WriteAllText(outPath, System.Text.Json.JsonSerializer.Serialize(
  new { snapshot = label, doc = doc.Title, created, count = rows.Count, vol = total, columns = rows }, opts), new UTF8Encoding(true));
var keys = rows.Count > 0 ? rows[0].Keys.ToList() : new List<string>();
string Cell(object v) { if (v == null) return ""; var s = v is double d ? d.ToString(System.Globalization.CultureInfo.InvariantCulture) : v.ToString();
  return s.IndexOfAny(new[] { ',', '"', '\n' }) >= 0 ? "\"" + s.Replace("\"", "\"\"") + "\"" : s; }
string csv = System.IO.Path.ChangeExtension(outPath, ".csv");
System.IO.File.WriteAllLines(csv, new[] { string.Join(",", keys) }.Concat(rows.Select(r => string.Join(",", keys.Select(k => Cell(r[k]))))), new UTF8Encoding(true));
return new { snapshot = label, doc = doc.Title, created, count = rows.Count, vol = total, byLevel, byType, file = outPath, csv };
