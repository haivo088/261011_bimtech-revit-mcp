// Ảnh chụp vách (khoá UniqueId) để so trước/sau QC: mỗi vách một dòng, toạ độ tim tính từ Project Base Point.
string label = ctx.Has("label") ? ctx.Str("label") : "";
var only = ctx.Has("levels") ? ctx.Strs("levels").ToHashSet() : null;
bool structuralOnly = ctx.Has("structuralOnly") && ctx.Bool("structuralOnly");
string outPath = ctx.Has("outPath") ? ctx.Str("outPath") : null;
double R(double v, int d) => Math.Round(v, d);
string LevelName(Element e, BuiltInParameter bip) { var id = e.get_Parameter(bip)?.AsElementId(); return id == null ? null : (doc.GetElement(id) as Level)?.Name; }
double Off(Element e, BuiltInParameter bip) => QueryContext.Mm(e.get_Parameter(bip)?.AsDouble() ?? 0);
var bp = BasePoint.GetProjectBasePoint(doc).Position;
var rows = new List<Dictionary<string, object>>();
foreach (var w in new FilteredElementCollector(doc).OfClass(typeof(Wall)).Cast<Wall>()) {
  if (w.Location is not LocationCurve lc) continue;
  string baseLevel = (doc.GetElement(w.LevelId) as Level)?.Name;
  if (only != null && (baseLevel == null || !only.Contains(baseLevel))) continue;
  bool structural = w.get_Parameter(BuiltInParameter.WALL_STRUCTURAL_SIGNIFICANT)?.AsInteger() == 1;
  if (structuralOnly && !structural) continue;
  var c = lc.Curve; var p0 = c.GetEndPoint(0) - bp; var p1 = c.GetEndPoint(1) - bp;
  var topId = w.get_Parameter(BuiltInParameter.WALL_HEIGHT_TYPE)?.AsElementId();
  double vol = (w.get_Parameter(BuiltInParameter.HOST_VOLUME_COMPUTED)?.AsDouble() ?? 0) * 0.0283168466;
  rows.Add(new Dictionary<string, object> {
    ["id"] = w.Id.Value, ["uid"] = w.UniqueId,
    ["mark"] = w.get_Parameter(BuiltInParameter.ALL_MODEL_MARK)?.AsString(),
    ["name"] = w.LookupParameter("BTC-TenCauKien")?.AsString(),
    ["type"] = w.WallType.Name, ["typeId"] = w.GetTypeId().Value, ["kind"] = w.WallType.Kind.ToString(),
    ["b"] = R(QueryContext.Mm(w.Width), 2), ["structural"] = structural,
    ["baseLevel"] = baseLevel, ["baseOff"] = R(Off(w, BuiltInParameter.WALL_BASE_OFFSET), 2),
    ["topLevel"] = topId == null || topId == ElementId.InvalidElementId ? null : (doc.GetElement(topId) as Level)?.Name,
    ["topOff"] = R(Off(w, BuiltInParameter.WALL_TOP_OFFSET), 2),
    ["height"] = R(Off(w, BuiltInParameter.WALL_USER_HEIGHT_PARAM), 2),
    ["x1"] = R(QueryContext.Mm(p0.X), 2), ["y1"] = R(QueryContext.Mm(p0.Y), 2),
    ["x2"] = R(QueryContext.Mm(p1.X), 2), ["y2"] = R(QueryContext.Mm(p1.Y), 2),
    ["len"] = R(QueryContext.Mm(c.Length), 2), ["curve"] = c is Arc ? "arc" : c is Line ? "line" : c.GetType().Name,
    ["flipped"] = w.Flipped, ["locLine"] = w.get_Parameter(BuiltInParameter.WALL_KEY_REF_PARAM)?.AsInteger(),
    ["vol"] = R(vol, 4),
  });
}
rows = rows.OrderBy(r => (string)r["baseLevel"] ?? "").ThenBy(r => (double)r["x1"]).ThenBy(r => (double)r["y1"]).ToList();
double total = R(rows.Sum(r => (double)r["vol"]), 2);
double length = R(rows.Sum(r => (double)r["len"]) / 1000, 3);
var byType = rows.GroupBy(r => (string)r["type"]).OrderBy(g => g.Key).ToDictionary(g => g.Key, g => g.Count());
var byLevel = rows.GroupBy(r => (string)r["baseLevel"] ?? "?").OrderBy(g => g.Key).ToDictionary(g => g.Key, g => g.Count());
var pbp = new[] { R(QueryContext.Mm(bp.X), 3), R(QueryContext.Mm(bp.Y), 3) };
string created = DateTime.Now.ToString("s");
if (outPath == null)
  return new { snapshot = label, doc = doc.Title, created, pbp, count = rows.Count, length_m = length, vol = total, byLevel, byType, walls = rows };
var opts = new System.Text.Json.JsonSerializerOptions { WriteIndented = false, NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowNamedFloatingPointLiterals,
  Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(outPath));
System.IO.File.WriteAllText(outPath, System.Text.Json.JsonSerializer.Serialize(
  new { snapshot = label, doc = doc.Title, created, pbp, count = rows.Count, length_m = length, vol = total, walls = rows }, opts), new UTF8Encoding(false));
var keys = rows.Count > 0 ? rows[0].Keys.ToList() : new List<string>();
string Cell(object v) { if (v == null) return ""; var s = v is double d ? d.ToString(System.Globalization.CultureInfo.InvariantCulture) : v.ToString();
  return s.IndexOfAny(new[] { ',', '"', '\n' }) >= 0 ? "\"" + s.Replace("\"", "\"\"") + "\"" : s; }
string csv = System.IO.Path.ChangeExtension(outPath, ".csv");
System.IO.File.WriteAllLines(csv, new[] { string.Join(",", keys) }.Concat(rows.Select(r => string.Join(",", keys.Select(k => Cell(r[k]))))), new UTF8Encoding(true));
return new { snapshot = label, doc = doc.Title, created, pbp, count = rows.Count, length_m = length, vol = total, byLevel, byType, file = outPath, csv };
