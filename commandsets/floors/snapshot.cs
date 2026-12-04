// Ảnh chụp sàn (khoá UniqueId) để so trước/sau QC: mỗi sàn một dòng, viền sketch tính từ Project Base Point.
string label = ctx.Has("label") ? ctx.Str("label") : "";
var only = ctx.Has("levels") ? ctx.Strs("levels").ToHashSet() : null;
bool structuralOnly = ctx.Has("structuralOnly") && ctx.Bool("structuralOnly");
string outPath = ctx.Has("outPath") ? ctx.Str("outPath") : null;
double? R(double v, int d) => double.IsNaN(v) ? null : Math.Round(v, d);
double Mm(double ft) => QueryContext.Mm(ft);
var bp = BasePoint.GetProjectBasePoint(doc).Position;
// Vòng viền: điểm đầu mỗi cạnh (cung chia nhỏ bằng Tessellate), mm từ PBP; diện tích có dấu để chọn vòng ngoài.
double Area(List<double[]> pts) { double s = 0; for (int i = 0; i < pts.Count; i++) { var a = pts[i]; var b = pts[(i + 1) % pts.Count]; s += a[0] * b[1] - b[0] * a[1]; } return s / 2; }
List<double[]> Loop(CurveArray ca) {
  var pts = new List<double[]>();
  foreach (Curve c in ca) {
    var t = c is Line ? new List<XYZ> { c.GetEndPoint(0) } : c.Tessellate().Take(Math.Max(1, c.Tessellate().Count - 1)).ToList();
    foreach (var q in t) { var d = q - bp; pts.Add(new[] { Math.Round(Mm(d.X), 1), Math.Round(Mm(d.Y), 1) }); }
  }
  return pts;
}
var rows = new List<Dictionary<string, object>>();
foreach (var f in new FilteredElementCollector(doc).OfCategory(BuiltInCategory.OST_Floors).WhereElementIsNotElementType().OfType<Floor>()) {
  var lv = doc.GetElement(f.LevelId) as Level;
  if (only != null && (lv == null || !only.Contains(lv.Name))) continue;
  bool structural = f.get_Parameter(BuiltInParameter.FLOOR_PARAM_IS_STRUCTURAL)?.AsInteger() == 1;
  if (structuralOnly && !structural) continue;
  var loops = new List<List<double[]>>();
  if (doc.GetElement(f.SketchId) is Sketch sk) foreach (CurveArray ca in sk.Profile) { var l = Loop(ca); if (l.Count >= 3) loops.Add(l); }
  loops = loops.OrderByDescending(l => Math.Abs(Area(l))).ToList();
  var outer = loops.FirstOrDefault() ?? new List<double[]>();
  double outerA = Math.Abs(Area(outer)) / 1e6, holesA = loops.Skip(1).Sum(l => Math.Abs(Area(l))) / 1e6;
  double off = Mm(f.get_Parameter(BuiltInParameter.FLOOR_HEIGHTABOVELEVEL_PARAM)?.AsDouble() ?? 0);
  double top = lv == null ? double.NaN : Mm(lv.Elevation - bp.Z) + off;
  var ed = f.GetSlabShapeEditor();
  double vol = (f.get_Parameter(BuiltInParameter.HOST_VOLUME_COMPUTED)?.AsDouble() ?? 0) * 0.0283168466;
  double area = (f.get_Parameter(BuiltInParameter.HOST_AREA_COMPUTED)?.AsDouble() ?? 0) * 0.09290304;
  rows.Add(new Dictionary<string, object> {
    ["id"] = f.Id.Value, ["uid"] = f.UniqueId,
    ["mark"] = f.get_Parameter(BuiltInParameter.ALL_MODEL_MARK)?.AsString(),
    ["comment"] = f.get_Parameter(BuiltInParameter.ALL_MODEL_INSTANCE_COMMENTS)?.AsString(),
    ["name"] = f.LookupParameter("BTC-TenCauKien")?.AsString(),
    ["type"] = f.FloorType?.Name, ["typeId"] = f.GetTypeId().Value,
    ["t"] = R(Mm(f.get_Parameter(BuiltInParameter.FLOOR_ATTR_THICKNESS_PARAM)?.AsDouble() ?? double.NaN), 1),
    ["structural"] = structural, ["level"] = lv?.Name, ["off"] = R(off, 1), ["top"] = R(top, 1),
    ["shapeEdited"] = ed != null && ed.IsEnabled,
    ["nPts"] = outer.Count, ["holes"] = Math.Max(0, loops.Count - 1),
    ["outerA"] = R(outerA, 4), ["holesA"] = R(holesA, 4), ["area"] = R(area, 4), ["vol"] = R(vol, 4),
    ["loops"] = loops,
  });
}
rows = rows.OrderBy(x => (string)x["level"] ?? "").ThenBy(x => (string)x["comment"] ?? "").ThenBy(x => (long)x["id"]).ToList();
double total = Math.Round(rows.Sum(x => (double?)x["vol"] ?? 0), 2), areaSum = Math.Round(rows.Sum(x => (double?)x["area"] ?? 0), 2);
var byType = rows.GroupBy(x => (string)x["type"] ?? "?").OrderBy(g => g.Key).ToDictionary(g => g.Key, g => g.Count());
var byLevel = rows.GroupBy(x => (string)x["level"] ?? "?").OrderBy(g => g.Key).ToDictionary(g => g.Key, g => g.Count());
var pbp = new[] { Math.Round(Mm(bp.X), 3), Math.Round(Mm(bp.Y), 3), Math.Round(Mm(bp.Z), 3) };
string created = DateTime.Now.ToString("s");
int edited = rows.Count(x => (bool)x["shapeEdited"]);
if (outPath == null)
  return new { snapshot = label, doc = doc.Title, created, pbp, count = rows.Count, area_m2 = areaSum, vol = total, shapeEdited = edited, byLevel, byType, floors = rows };
var opts = new System.Text.Json.JsonSerializerOptions { WriteIndented = false, NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowNamedFloatingPointLiterals,
  Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(outPath)));
System.IO.File.WriteAllText(outPath, System.Text.Json.JsonSerializer.Serialize(
  new { snapshot = label, doc = doc.Title, created, pbp, count = rows.Count, area_m2 = areaSum, vol = total, floors = rows }, opts), new UTF8Encoding(false));
// CSV: mọi cột trừ loops (viền chỉ ở JSON).
var keys = rows.Count > 0 ? rows[0].Keys.Where(k => k != "loops").ToList() : new List<string>();
string Cell(object v) { if (v == null) return ""; var s = v is double d ? d.ToString(System.Globalization.CultureInfo.InvariantCulture) : v.ToString();
  return s.IndexOfAny(new[] { ',', '"', '\n' }) >= 0 ? "\"" + s.Replace("\"", "\"\"") + "\"" : s; }
string csv = System.IO.Path.ChangeExtension(outPath, ".csv");
System.IO.File.WriteAllLines(csv, new[] { string.Join(",", keys) }.Concat(rows.Select(x => string.Join(",", keys.Select(k => Cell(x[k]))))), new UTF8Encoding(true));
return new { snapshot = label, doc = doc.Title, created, pbp, count = rows.Count, area_m2 = areaSum, vol = total, shapeEdited = edited, byLevel, byType, file = outPath, csv };
