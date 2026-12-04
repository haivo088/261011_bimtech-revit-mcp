// So hai ảnh chụp dầm theo UniqueId: giữ / xoá / thêm / sửa hình / đổi type, Mark, cao độ, nối, căn chỉnh.
string beforePath = ctx.Str("beforePath"), afterPath = ctx.Str("afterPath");
string outPath = ctx.Has("outPath") ? ctx.Str("outPath") : null;
double tol = ctx.Has("tolMm") ? ctx.Num("tolMm") : 5, levelTol = ctx.Has("levelTolMm") ? ctx.Num("levelTolMm") : 1;
int listMax = ctx.Has("listMax") ? (int)ctx.Num("listMax") : 15;
var inv = System.Globalization.CultureInfo.InvariantCulture;
double N(System.Text.Json.JsonElement b, string k) {
  if (!b.TryGetProperty(k, out var v)) return double.NaN;
  if (v.ValueKind == System.Text.Json.JsonValueKind.Number) return v.GetDouble();
  if (v.ValueKind == System.Text.Json.JsonValueKind.String && double.TryParse(v.GetString(), System.Globalization.NumberStyles.Float, inv, out var d)) return d;
  return double.NaN;
}
string S(System.Text.Json.JsonElement b, string k) => b.TryGetProperty(k, out var v) && v.ValueKind != System.Text.Json.JsonValueKind.Null ? v.ToString() : "";
bool Differ(double x, double y, double t) => (double.IsNaN(x) != double.IsNaN(y)) || Math.Abs(x - y) > t;
// Ô null (cx/cy/r dầm thẳng, b/h thiếu) đọc thành NaN qua N(). z1/z2 cộng pbp[2] như x/y, để hai ảnh có PBP khác cao độ vẫn so đúng.
(System.Text.Json.JsonElement Root, Dictionary<string, System.Text.Json.JsonElement> Beams, double Px, double Py, double Pz) Load(string path) {
  var root = System.Text.Json.JsonDocument.Parse(System.IO.File.ReadAllText(path)).RootElement;
  double px = 0, py = 0, pz = 0;
  if (root.TryGetProperty("pbp", out var p) && p.ValueKind == System.Text.Json.JsonValueKind.Array) {
    px = p[0].GetDouble(); py = p[1].GetDouble();
    if (p.GetArrayLength() > 2 && p[2].ValueKind == System.Text.Json.JsonValueKind.Number) pz = p[2].GetDouble();
  }
  var beams = new Dictionary<string, System.Text.Json.JsonElement>();
  foreach (var b in root.GetProperty("beams").EnumerateArray()) beams[S(b, "uid")] = b;
  return (root, beams, px, py, pz);
}
var A = Load(beforePath); var B = Load(afterPath);
double Dist(double x0, double y0, double x1, double y1) => Math.Sqrt((x0 - x1) * (x0 - x1) + (y0 - y1) * (y0 - y1));
double Ang(double x0, double y0, double x1, double y1) => ((Math.Atan2(y1 - y0, x1 - x0) * 180 / Math.PI) % 180 + 180) % 180;
var deleted = A.Beams.Where(kv => !B.Beams.ContainsKey(kv.Key)).Select(kv => kv.Value).ToList();
var added = B.Beams.Where(kv => !A.Beams.ContainsKey(kv.Key)).Select(kv => kv.Value).ToList();
var kept = A.Beams.Keys.Where(B.Beams.ContainsKey).ToList();
var changed = new Dictionary<string, List<object[]>>();
var changedUids = new HashSet<string>();
var geomKinds = new Dictionary<string, int>();
void Add(string kind, string uid, object[] row) { if (!changed.TryGetValue(kind, out var l)) changed[kind] = l = new List<object[]>(); l.Add(row); changedUids.Add(uid); }
foreach (var u in kept) {
  var a = A.Beams[u]; var b = B.Beams[u];
  if (S(a, "type") != S(b, "type") || S(a, "family") != S(b, "family")) Add("type", u, new object[] { a, b });
  if (S(a, "mark") != S(b, "mark")) Add("mark", u, new object[] { a, b });
  double ax1 = N(a, "x1") + A.Px, ay1 = N(a, "y1") + A.Py, ax2 = N(a, "x2") + A.Px, ay2 = N(a, "y2") + A.Py;
  double bx1 = N(b, "x1") + B.Px, by1 = N(b, "y1") + B.Py, bx2 = N(b, "x2") + B.Px, by2 = N(b, "y2") + B.Py;
  double e0 = Dist(ax1, ay1, bx1, by1), e1 = Dist(ax2, ay2, bx2, by2);
  double s0 = Dist(ax1, ay1, bx2, by2), s1 = Dist(ax2, ay2, bx1, by1);
  bool swap = s0 + s1 < e0 + e1;
  if (swap) { (bx1, by1, bx2, by2) = (bx2, by2, bx1, by1); e0 = s0; e1 = s1; }
  bool curveChanged = S(a, "curve") != S(b, "curve") || (S(a, "curve") == "arc" && Differ(N(a, "r"), N(b, "r"), tol));
  if (Math.Max(e0, e1) > tol || curveChanged) {
    double len = Math.Max(Dist(ax1, ay1, ax2, ay2), 1e-9), ux = (ax2 - ax1) / len, uy = (ay2 - ay1) / len;
    double al0 = -((bx1 - ax1) * ux + (by1 - ay1) * uy), al1 = (bx2 - ax2) * ux + (by2 - ay2) * uy;
    double pp = Math.Max(Math.Abs(-(bx1 - ax1) * uy + (by1 - ay1) * ux), Math.Abs(-(bx2 - ax2) * uy + (by2 - ay2) * ux));
    double da = Math.Abs(Ang(ax1, ay1, ax2, ay2) - Ang(bx1, by1, bx2, by2)); da = Math.Min(da, 180 - da);
    string kind = curveChanged ? "curve" : pp > tol || da > 0.05 ? "move" : (al0 >= -tol && al1 >= -tol) ? "extend" : (al0 <= tol && al1 <= tol) ? "shorten" : "slide";
    geomKinds[kind] = geomKinds.TryGetValue(kind, out var n) ? n + 1 : 1;
    Add("geom", u, new object[] { a, b, Math.Round(e0), Math.Round(e1), Math.Round(N(b, "len") - N(a, "len")), Math.Round(da, 2),
      new Dictionary<string, object> { ["kind"] = kind, ["along0"] = Math.Round(al0), ["along1"] = Math.Round(al1), ["perp"] = Math.Round(pp), ["swapped"] = swap } });
  }
  double az = Math.Min(N(a, "z1"), N(a, "z2")) + A.Pz, bz = Math.Min(N(b, "z1"), N(b, "z2")) + B.Pz;
  if (Differ(N(a, "startOff"), N(b, swap ? "endOff" : "startOff"), levelTol) || Differ(N(a, "endOff"), N(b, swap ? "startOff" : "endOff"), levelTol)
      || Differ(az, bz, levelTol) || S(a, "level") != S(b, "level"))
    Add("level", u, new object[] { a, b });
  if (S(a, "join0") != S(b, swap ? "join1" : "join0") || S(a, "join1") != S(b, swap ? "join0" : "join1")) Add("join", u, new object[] { a, b });
  if (S(a, "zJust") != S(b, "zJust") || S(a, "yJust") != S(b, "yJust") || Differ(N(a, "zOff"), N(b, "zOff"), levelTol) || Differ(N(a, "yOff"), N(b, "yOff"), levelTol))
    Add("just", u, new object[] { a, b });
}
double Vol(IEnumerable<System.Text.Json.JsonElement> bs) => Math.Round(bs.Sum(b => double.IsNaN(N(b, "vol")) ? 0 : N(b, "vol")), 2);
int unchanged = kept.Count(u => !changedUids.Contains(u));
var summary = new {
  before = new { count = A.Beams.Count, vol = Vol(A.Beams.Values), label = S(A.Root, "snapshot") },
  after = new { count = B.Beams.Count, vol = Vol(B.Beams.Values), label = S(B.Root, "snapshot") },
  keptUid = kept.Count, unchanged, keptPct = A.Beams.Count == 0 ? 0 : Math.Round(100.0 * unchanged / A.Beams.Count, 1),
  deleted = deleted.Count, deletedVol = Vol(deleted), added = added.Count, addedVol = Vol(added),
  addedCurved = added.Count(b => S(b, "curve") == "arc"),
  changed = changed.ToDictionary(kv => kv.Key, kv => kv.Value.Count), geomKinds,
};
string Brief(System.Text.Json.JsonElement b) => $"{S(b, "mark")} {S(b, "type")} id {S(b, "id")}";
List<string> Take(string kind, Func<object[], string> f) => changed.TryGetValue(kind, out var l) ? l.Take(listMax).Select(f).ToList() : new List<string>();
var samples = new {
  deleted = deleted.Take(listMax).Select(Brief).ToList(),
  added = added.Take(listMax).Select(b => Brief(b) + " " + S(b, "curve")).ToList(),
  geom = Take("geom", x => { var g = (Dictionary<string, object>)x[6];
    return $"{Brief((System.Text.Json.JsonElement)x[0])}: {g["kind"]} đầu1 {g["along0"]} đầu2 {g["along1"]} ngang {g["perp"]} mm"; }),
  type = Take("type", x => $"{Brief((System.Text.Json.JsonElement)x[0])} -> {S((System.Text.Json.JsonElement)x[1], "type")}"),
  level = Take("level", x => { var a = (System.Text.Json.JsonElement)x[0]; var b = (System.Text.Json.JsonElement)x[1];
    return $"{Brief(a)}: offset {S(a, "startOff")}/{S(a, "endOff")} -> {S(b, "startOff")}/{S(b, "endOff")}"; }),
};
if (outPath != null) {
  var opts = new System.Text.Json.JsonSerializerOptions { NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowNamedFloatingPointLiterals,
    Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
  System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(outPath)));
  System.IO.File.WriteAllText(outPath, System.Text.Json.JsonSerializer.Serialize(new { summary, deleted, added, changed }, opts), new UTF8Encoding(false));
}
return new { summary, samples, file = outPath };
