// So hai ảnh chụp sàn theo UniqueId: giữ / xoá / thêm (tách, gộp) / sửa viền / sửa lỗ / đổi type, Mark, cao độ, sửa hình dốc.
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
// Viền mỗi sàn đổi sang toạ độ chung (cộng pbp của file đó): loops[0] = vòng ngoài, còn lại = lỗ.
(System.Text.Json.JsonElement Root, Dictionary<string, System.Text.Json.JsonElement> Floors, double Px, double Py, double Pz) Load(string path) {
  var root = System.Text.Json.JsonDocument.Parse(System.IO.File.ReadAllText(path)).RootElement;
  double px = 0, py = 0, pz = 0;
  if (root.TryGetProperty("pbp", out var p) && p.ValueKind == System.Text.Json.JsonValueKind.Array) {
    px = p[0].GetDouble(); py = p[1].GetDouble();
    if (p.GetArrayLength() > 2 && p[2].ValueKind == System.Text.Json.JsonValueKind.Number) pz = p[2].GetDouble();
  }
  var floors = new Dictionary<string, System.Text.Json.JsonElement>();
  foreach (var f in root.GetProperty("floors").EnumerateArray()) floors[S(f, "uid")] = f;
  return (root, floors, px, py, pz);
}
var A = Load(beforePath); var B = Load(afterPath);
List<List<double[]>> Loops(System.Text.Json.JsonElement f, double px, double py) {
  var res = new List<List<double[]>>();
  if (!f.TryGetProperty("loops", out var ls) || ls.ValueKind != System.Text.Json.JsonValueKind.Array) return res;
  foreach (var l in ls.EnumerateArray()) res.Add(l.EnumerateArray().Select(q => new[] { q[0].GetDouble() + px, q[1].GetDouble() + py }).ToList());
  return res;
}
double SegDist(double[] p, double[] a, double[] b) {
  double dx = b[0] - a[0], dy = b[1] - a[1], L = dx * dx + dy * dy;
  double t = L < 1e-12 ? 0 : Math.Max(0, Math.Min(1, ((p[0] - a[0]) * dx + (p[1] - a[1]) * dy) / L));
  double ex = a[0] + t * dx - p[0], ey = a[1] + t * dy - p[1];
  return Math.Sqrt(ex * ex + ey * ey);
}
// Lệch viền: khoảng cách lớn nhất từ đỉnh vòng này tới cạnh vòng kia, cả hai chiều (thêm đỉnh nằm trên cạnh cũ không tính là sửa).
double Dev(List<double[]> P, List<double[]> Q, double sx = 0, double sy = 0) {
  if (P.Count == 0 || Q.Count == 0) return P.Count == Q.Count ? 0 : double.PositiveInfinity;
  double One(List<double[]> X, List<double[]> Y, double ox, double oy) => X.Max(p => {
    var q = new[] { p[0] + ox, p[1] + oy }; double m = double.PositiveInfinity;
    for (int i = 0; i < Y.Count; i++) m = Math.Min(m, SegDist(q, Y[i], Y[(i + 1) % Y.Count]));
    return m; });
  return Math.Max(One(P, Q, sx, sy), One(Q, P, -sx, -sy));
}
double[] Centroid(List<double[]> P) => P.Count == 0 ? new[] { 0.0, 0.0 } : new[] { P.Average(p => p[0]), P.Average(p => p[1]) };
double[] Box(List<double[]> P) => P.Count == 0 ? new[] { 0.0, 0.0, 0.0, 0.0 } : new[] { P.Min(p => p[0]), P.Min(p => p[1]), P.Max(p => p[0]), P.Max(p => p[1]) };
double Overlap(double[] a, double[] b) {
  double w = Math.Min(a[2], b[2]) - Math.Max(a[0], b[0]), h = Math.Min(a[3], b[3]) - Math.Max(a[1], b[1]);
  if (w <= 0 || h <= 0) return 0;
  double sa = (a[2] - a[0]) * (a[3] - a[1]), sb = (b[2] - b[0]) * (b[3] - b[1]);
  return w * h / Math.Max(1e-9, Math.Min(sa, sb));
}
var deleted = A.Floors.Where(kv => !B.Floors.ContainsKey(kv.Key)).Select(kv => kv.Value).ToList();
var added = B.Floors.Where(kv => !A.Floors.ContainsKey(kv.Key)).Select(kv => kv.Value).ToList();
var kept = A.Floors.Keys.Where(B.Floors.ContainsKey).ToList();
var changed = new Dictionary<string, List<object[]>>();
var changedUids = new HashSet<string>();
var geomKinds = new Dictionary<string, int>();
void Add(string kind, string uid, object[] row) { if (!changed.TryGetValue(kind, out var l)) changed[kind] = l = new List<object[]>(); l.Add(row); changedUids.Add(uid); }
foreach (var u in kept) {
  var a = A.Floors[u]; var b = B.Floors[u];
  if (S(a, "type") != S(b, "type") || Differ(N(a, "t"), N(b, "t"), 0.5)) Add("type", u, new object[] { a, b });
  if (S(a, "mark") != S(b, "mark") || S(a, "comment") != S(b, "comment") || S(a, "name") != S(b, "name")) Add("mark", u, new object[] { a, b });
  var la = Loops(a, A.Px, A.Py); var lb = Loops(b, B.Px, B.Py);
  var oa = la.FirstOrDefault() ?? new List<double[]>(); var ob = lb.FirstOrDefault() ?? new List<double[]>();
  double dev = Dev(oa, ob);
  if (dev > tol) {
    var ca = Centroid(oa); var cb = Centroid(ob);
    double sx = cb[0] - ca[0], sy = cb[1] - ca[1];
    double dA = N(b, "outerA") - N(a, "outerA"), areaTol = Math.Max(0.01, 2 * tol / 1000 * Math.Sqrt(Math.Max(N(a, "outerA"), 0)));
    string kind = Dev(oa, ob, sx, sy) <= tol ? "move" : Math.Abs(dA) <= areaTol ? "reshape" : dA > 0 ? "grow" : "shrink";
    geomKinds[kind] = geomKinds.TryGetValue(kind, out var n) ? n + 1 : 1;
    Add("geom", u, new object[] { a, b, new Dictionary<string, object> { ["kind"] = kind, ["devMm"] = double.IsInfinity(dev) ? null : (object)Math.Round(dev), ["dAreaM2"] = Math.Round(dA, 3),
      ["shiftMm"] = Math.Round(Math.Sqrt(sx * sx + sy * sy)), ["nPts"] = $"{oa.Count}->{ob.Count}" } });
  }
  // Lỗ: đổi số lỗ, hoặc có lỗ không tìm được lỗ khớp (lệch ≤ tol) bên kia.
  var ha = la.Skip(1).ToList(); var hb = lb.Skip(1).ToList();
  bool holesChanged = ha.Count != hb.Count || ha.Any(h => !hb.Any(k => Dev(h, k) <= tol)) || hb.Any(h => !ha.Any(k => Dev(h, k) <= tol));
  if (holesChanged) Add("holes", u, new object[] { a, b, new Dictionary<string, object> { ["holes"] = $"{ha.Count}->{hb.Count}",
    ["dHolesM2"] = Math.Round(N(b, "holesA") - N(a, "holesA"), 3) } });
  double at = N(a, "top") + A.Pz, bt = N(b, "top") + B.Pz;
  if (S(a, "level") != S(b, "level") || Differ(N(a, "off"), N(b, "off"), levelTol) || Differ(at, bt, levelTol)) Add("level", u, new object[] { a, b });
  if (S(a, "shapeEdited") != S(b, "shapeEdited")) Add("shape", u, new object[] { a, b });
}
// Sàn thêm mới phủ lên sàn bị xoá (cùng level, hộp bao chồng > 50% hộp nhỏ hơn) = vẽ lại / tách / gộp.
var boxA = deleted.ToDictionary(f => S(f, "uid"), f => Box(Loops(f, A.Px, A.Py).FirstOrDefault() ?? new List<double[]>()));
var replaces = new List<object>();
var replacedDel = new HashSet<string>();
foreach (var f in added) {
  var bb = Box(Loops(f, B.Px, B.Py).FirstOrDefault() ?? new List<double[]>());
  var hits = deleted.Where(d => S(d, "level") == S(f, "level") && Overlap(boxA[S(d, "uid")], bb) > 0.5).Select(d => S(d, "id")).ToList();
  foreach (var d in deleted.Where(d => hits.Contains(S(d, "id")))) replacedDel.Add(S(d, "uid"));
  if (hits.Count > 0) replaces.Add(new { added = S(f, "id"), comment = S(f, "comment"), type = S(f, "type"), replaces = hits });
}
double Sum(IEnumerable<System.Text.Json.JsonElement> fs, string k) => Math.Round(fs.Sum(f => double.IsNaN(N(f, k)) ? 0 : N(f, k)), 2);
int unchanged = kept.Count(u => !changedUids.Contains(u));
var summary = new {
  before = new { count = A.Floors.Count, area_m2 = Sum(A.Floors.Values, "area"), vol = Sum(A.Floors.Values, "vol"), label = S(A.Root, "snapshot") },
  after = new { count = B.Floors.Count, area_m2 = Sum(B.Floors.Values, "area"), vol = Sum(B.Floors.Values, "vol"), label = S(B.Root, "snapshot") },
  keptUid = kept.Count, unchanged, keptPct = A.Floors.Count == 0 ? 0 : Math.Round(100.0 * unchanged / A.Floors.Count, 1),
  deleted = deleted.Count, deletedArea = Sum(deleted, "area"), deletedReplaced = replacedDel.Count,
  added = added.Count, addedArea = Sum(added, "area"), addedReplacing = replaces.Count,
  changed = changed.ToDictionary(kv => kv.Key, kv => kv.Value.Count), geomKinds,
};
string Brief(System.Text.Json.JsonElement f) => $"{(S(f, "comment") != "" ? S(f, "comment") : S(f, "mark"))} {S(f, "type")} id {S(f, "id")}";
List<string> Take(string kind, Func<object[], string> fn) => changed.TryGetValue(kind, out var l) ? l.Take(listMax).Select(fn).ToList() : new List<string>();
string Info(object o) => string.Join(" ", ((Dictionary<string, object>)o).Select(kv => $"{kv.Key} {kv.Value}"));
var samples = new {
  deleted = deleted.Take(listMax).Select(f => Brief(f) + (replacedDel.Contains(S(f, "uid")) ? " (vẽ lại)" : "")).ToList(),
  added = added.Take(listMax).Select(f => Brief(f) + $" {N(f, "area"):0.##} m2").ToList(),
  replaces = replaces.Take(listMax).ToList(),
  geom = Take("geom", x => $"{Brief((System.Text.Json.JsonElement)x[0])}: {Info(x[2])}"),
  holes = Take("holes", x => $"{Brief((System.Text.Json.JsonElement)x[0])}: {Info(x[2])}"),
  type = Take("type", x => $"{Brief((System.Text.Json.JsonElement)x[0])} -> {S((System.Text.Json.JsonElement)x[1], "type")}"),
  level = Take("level", x => { var a = (System.Text.Json.JsonElement)x[0]; var b = (System.Text.Json.JsonElement)x[1];
    return $"{Brief(a)}: {S(a, "level")} off {S(a, "off")} -> {S(b, "level")} off {S(b, "off")}"; }),
};
if (outPath != null) {
  // File diff bỏ loops cho gọn: chỉ giữ thuộc tính, tra viền trong ảnh chụp bằng uid.
  object Lite(System.Text.Json.JsonElement f) => f.EnumerateObject().Where(p => p.Name != "loops").ToDictionary(p => p.Name, p => (object)p.Value);
  object LiteRow(object[] r) => r.Select(o => o is System.Text.Json.JsonElement e ? Lite(e) : o).ToArray();
  var opts = new System.Text.Json.JsonSerializerOptions { NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowNamedFloatingPointLiterals,
    Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
  System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(outPath)));
  System.IO.File.WriteAllText(outPath, System.Text.Json.JsonSerializer.Serialize(new { summary,
    deleted = deleted.Select(Lite), added = added.Select(Lite), replaces,
    changed = changed.ToDictionary(kv => kv.Key, kv => kv.Value.Select(LiteRow)) }, opts), new UTF8Encoding(false));
}
return new { summary, samples, file = outPath };
