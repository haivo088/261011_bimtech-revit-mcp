// So hai ảnh chụp cột theo UniqueId: giữ / xoá / thêm / dời-xoay / đổi type, Mark-tên, cao độ.
string beforePath = ctx.Str("beforePath"), afterPath = ctx.Str("afterPath");
string outPath = ctx.Has("outPath") ? ctx.Str("outPath") : null;
double tol = ctx.Has("tolMm") ? ctx.Num("tolMm") : 5, levelTol = ctx.Has("levelTolMm") ? ctx.Num("levelTolMm") : 1;
double rotTol = ctx.Has("rotTolDeg") ? ctx.Num("rotTolDeg") : 0.05;
int listMax = ctx.Has("listMax") ? (int)ctx.Num("listMax") : 15;
var inv = System.Globalization.CultureInfo.InvariantCulture;
double N(System.Text.Json.JsonElement c, string k) {
  if (!c.TryGetProperty(k, out var v)) return double.NaN;
  if (v.ValueKind == System.Text.Json.JsonValueKind.Number) return v.GetDouble();
  if (v.ValueKind == System.Text.Json.JsonValueKind.String && double.TryParse(v.GetString(), System.Globalization.NumberStyles.Float, inv, out var d)) return d;
  return double.NaN;
}
string S(System.Text.Json.JsonElement c, string k) => c.TryGetProperty(k, out var v) && v.ValueKind != System.Text.Json.JsonValueKind.Null ? v.ToString() : "";
bool Differ(double x, double y, double t) => (double.IsNaN(x) != double.IsNaN(y)) || Math.Abs(x - y) > t;
(System.Text.Json.JsonElement Root, Dictionary<string, System.Text.Json.JsonElement> Cols, double Px, double Py) Load(string path) {
  var root = System.Text.Json.JsonDocument.Parse(System.IO.File.ReadAllText(path)).RootElement;
  double px = 0, py = 0;
  if (root.TryGetProperty("pbp", out var p) && p.ValueKind == System.Text.Json.JsonValueKind.Array) { px = p[0].GetDouble(); py = p[1].GetDouble(); }
  var cols = new Dictionary<string, System.Text.Json.JsonElement>();
  foreach (var c in root.GetProperty("columns").EnumerateArray()) cols[S(c, "uid")] = c;
  return (root, cols, px, py);
}
var A = Load(beforePath); var B = Load(afterPath);
double Dist(double x0, double y0, double x1, double y1) => Math.Sqrt((x0 - x1) * (x0 - x1) + (y0 - y1) * (y0 - y1));
// Góc xoay so theo đối xứng của tiết diện: tròn bỏ qua, vuông chu kỳ 90°, chữ nhật 180°, chưa rõ 360°.
double RotDiff(string shape, double r0, double r1) {
  if (shape == "round" || double.IsNaN(r0) || double.IsNaN(r1)) return 0;
  double per = shape == "square" ? 90 : shape == "rect" ? 180 : 360, d = ((r1 - r0) % per + per) % per;
  return Math.Min(d, per - d);
}
var deleted = A.Cols.Where(kv => !B.Cols.ContainsKey(kv.Key)).Select(kv => kv.Value).ToList();
var added = B.Cols.Where(kv => !A.Cols.ContainsKey(kv.Key)).Select(kv => kv.Value).ToList();
var kept = A.Cols.Keys.Where(B.Cols.ContainsKey).ToList();
var changed = new Dictionary<string, List<object[]>>();
var changedUids = new HashSet<string>();
var geomKinds = new Dictionary<string, int>();
void Add(string kind, string uid, object[] row) { if (!changed.TryGetValue(kind, out var l)) changed[kind] = l = new List<object[]>(); l.Add(row); changedUids.Add(uid); }
foreach (var u in kept) {
  var a = A.Cols[u]; var b = B.Cols[u];
  if (S(a, "type") != S(b, "type") || S(a, "family") != S(b, "family") || Differ(N(a, "b"), N(b, "b"), 0.5) || Differ(N(a, "h"), N(b, "h"), 0.5))
    Add("type", u, new object[] { a, b });
  if (S(a, "mark") != S(b, "mark") || S(a, "name") != S(b, "name")) Add("mark", u, new object[] { a, b });
  double ax = N(a, "x") + A.Px, ay = N(a, "y") + A.Py, bx = N(b, "x") + B.Px, by = N(b, "y") + B.Py;
  double d = Dist(ax, ay, bx, by);
  double d2 = S(a, "slanted") == "True" && S(b, "slanted") == "True" ? Dist(N(a, "x2") + A.Px, N(a, "y2") + A.Py, N(b, "x2") + B.Px, N(b, "y2") + B.Py) : 0;
  double dr = RotDiff(S(a, "shape") == S(b, "shape") ? S(a, "shape") : "?", N(a, "rot"), N(b, "rot"));
  bool slantChanged = S(a, "slanted") != S(b, "slanted"), mirrorChanged = S(a, "mirrored") != S(b, "mirrored") && S(a, "shape") != "round";
  if (Math.Max(d, d2) > tol || dr > rotTol || slantChanged || mirrorChanged) {
    string kind = slantChanged ? "slant" : Math.Max(d, d2) > tol && dr > rotTol ? "move+rotate" : Math.Max(d, d2) > tol ? "move" : dr > rotTol ? "rotate" : "mirror";
    geomKinds[kind] = geomKinds.TryGetValue(kind, out var n) ? n + 1 : 1;
    Add("geom", u, new object[] { a, b, new Dictionary<string, object> { ["kind"] = kind, ["dx"] = Math.Round(bx - ax), ["dy"] = Math.Round(by - ay),
      ["dist"] = Math.Round(Math.Max(d, d2)), ["rot"] = Math.Round(dr, 2) } });
  }
  if (S(a, "baseLevel") != S(b, "baseLevel") || S(a, "topLevel") != S(b, "topLevel")
      || Differ(N(a, "baseOff"), N(b, "baseOff"), levelTol) || Differ(N(a, "topOff"), N(b, "topOff"), levelTol))
    Add("level", u, new object[] { a, b });
}
double Vol(IEnumerable<System.Text.Json.JsonElement> cs) => Math.Round(cs.Sum(c => double.IsNaN(N(c, "vol")) ? 0 : N(c, "vol")), 2);
int unchanged = kept.Count(u => !changedUids.Contains(u));
var summary = new {
  before = new { count = A.Cols.Count, vol = Vol(A.Cols.Values), label = S(A.Root, "snapshot") },
  after = new { count = B.Cols.Count, vol = Vol(B.Cols.Values), label = S(B.Root, "snapshot") },
  keptUid = kept.Count, unchanged, keptPct = A.Cols.Count == 0 ? 0 : Math.Round(100.0 * unchanged / A.Cols.Count, 1),
  deleted = deleted.Count, deletedVol = Vol(deleted), added = added.Count, addedVol = Vol(added),
  changed = changed.ToDictionary(kv => kv.Key, kv => kv.Value.Count), geomKinds,
};
string Brief(System.Text.Json.JsonElement c) => $"{S(c, "mark")} {S(c, "type")} {S(c, "baseLevel")} id {S(c, "id")}";
List<string> Take(string kind, Func<object[], string> f) => changed.TryGetValue(kind, out var l) ? l.Take(listMax).Select(f).ToList() : new List<string>();
var samples = new {
  deleted = deleted.Take(listMax).Select(Brief).ToList(),
  added = added.Take(listMax).Select(Brief).ToList(),
  geom = Take("geom", x => { var g = (Dictionary<string, object>)x[2];
    return $"{Brief((System.Text.Json.JsonElement)x[0])}: {g["kind"]} dx {g["dx"]} dy {g["dy"]} mm, xoay {g["rot"]}°"; }),
  type = Take("type", x => $"{Brief((System.Text.Json.JsonElement)x[0])} -> {S((System.Text.Json.JsonElement)x[1], "type")}"),
  mark = Take("mark", x => { var a = (System.Text.Json.JsonElement)x[0]; var b = (System.Text.Json.JsonElement)x[1];
    return $"{Brief(a)}: {S(a, "mark")}/{S(a, "name")} -> {S(b, "mark")}/{S(b, "name")}"; }),
  level = Take("level", x => { var a = (System.Text.Json.JsonElement)x[0]; var b = (System.Text.Json.JsonElement)x[1];
    string L(System.Text.Json.JsonElement c) => $"{S(c, "baseLevel")} {N(c, "baseOff"):+0;-0} / {S(c, "topLevel")} {N(c, "topOff"):+0;-0}";
    return $"{Brief(a)}: {L(a)} -> {L(b)}"; }),
};
if (outPath != null) {
  var opts = new System.Text.Json.JsonSerializerOptions { NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowNamedFloatingPointLiterals,
    Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
  System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(outPath)));
  System.IO.File.WriteAllText(outPath, System.Text.Json.JsonSerializer.Serialize(new { summary, deleted, added, changed }, opts), new UTF8Encoding(false));
}
return new { summary, samples, file = outPath };
