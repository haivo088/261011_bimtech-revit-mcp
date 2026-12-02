// So ảnh chụp vách (walls/snapshot) với dữ liệu wall/1.x (_wall.json): ghép theo hai đầu tim (cho phép đảo chiều), kiểm lệch, bề dày, type, cao độ.
string snapPath = ctx.Str("snapshotPath"), dataPath = ctx.Str("dataPath");
string outPath = ctx.Has("outPath") ? ctx.Str("outPath") : null;
var only = ctx.Has("levels") ? ctx.Strs("levels").ToHashSet() : null;
double tol = ctx.Has("tolMm") ? ctx.Num("tolMm") : 5, near = ctx.Has("nearMm") ? ctx.Num("nearMm") : 500;
string prefix = ctx.Has("typePrefix") ? ctx.Str("typePrefix") : "BTC-VachKC_";
int listMax = ctx.Has("listMax") ? (int)ctx.Num("listMax") : 15;
var inv = System.Globalization.CultureInfo.InvariantCulture;
double R(double v, int d) => Math.Round(v, d);
string F(double v) => R(v, 0).ToString(inv);
double N(System.Text.Json.JsonElement v) => v.ValueKind == System.Text.Json.JsonValueKind.Number ? v.GetDouble()
  : v.ValueKind == System.Text.Json.JsonValueKind.String && double.TryParse(v.GetString(), System.Globalization.NumberStyles.Float, inv, out var d) ? d : double.NaN;
string S(System.Text.Json.JsonElement v) => v.ValueKind == System.Text.Json.JsonValueKind.Null ? "" : v.ToString();
// File.ReadAllText tự bỏ BOM nên đọc được cả ảnh chụp cũ (ghi có BOM).
var snapRoot = System.Text.Json.JsonDocument.Parse(System.IO.File.ReadAllText(snapPath)).RootElement;
var dataRoot = System.Text.Json.JsonDocument.Parse(System.IO.File.ReadAllText(dataPath)).RootElement;

// Ảnh chụp: toạ độ từ Project Base Point = cùng hệ với x1..y2 của _wall.json, so thẳng.
var snaps = new List<Dictionary<string, object>>();
foreach (var w in snapRoot.GetProperty("walls").EnumerateArray()) {
  var r = new Dictionary<string, object>();
  foreach (var p in w.EnumerateObject()) r[p.Name] = p.Value.ValueKind == System.Text.Json.JsonValueKind.Number ? N(p.Value) : (object)S(p.Value);
  if (only != null && !only.Contains((string)r["baseLevel"])) continue;
  snaps.Add(r);
}
var dw = dataRoot.GetProperty("walls");
var cols = dw.GetProperty("cols").EnumerateArray().Select(c => c.GetString()).ToList();
int Ci(string k) => cols.IndexOf(k);
var data = new List<Dictionary<string, object>>();
foreach (var row in dw.GetProperty("rows").EnumerateArray()) {
  var a = row.EnumerateArray().ToList();
  data.Add(new Dictionary<string, object> {
    ["i"] = data.Count, ["type"] = S(a[Ci("type")]), ["thickness"] = N(a[Ci("thickness")]),
    ["x1"] = N(a[Ci("x1")]), ["y1"] = N(a[Ci("y1")]), ["x2"] = N(a[Ci("x2")]), ["y2"] = N(a[Ci("y2")]), ["length"] = N(a[Ci("length")]),
    ["grid"] = Ci("grid_start") >= 0 ? S(a[Ci("grid_start")]) + ".." + S(a[Ci("grid_end")]) : "" });
}

double X(Dictionary<string, object> r, string k) => (double)r[k];
double D(double x0, double y0, double x1, double y1) => Math.Sqrt((x0 - x1) * (x0 - x1) + (y0 - y1) * (y0 - y1));
double Dev(Dictionary<string, object> d, Dictionary<string, object> s) {
  double same = Math.Max(D(X(d, "x1"), X(d, "y1"), X(s, "x1"), X(s, "y1")), D(X(d, "x2"), X(d, "y2"), X(s, "x2"), X(s, "y2")));
  double flip = Math.Max(D(X(d, "x1"), X(d, "y1"), X(s, "x2"), X(s, "y2")), D(X(d, "x2"), X(d, "y2"), X(s, "x1"), X(s, "y1")));
  return Math.Min(same, flip);
}
// Ghép 1-1 tham lam theo độ lệch đầu vách lớn nhất, chỉ xét cặp ≤ nearMm.
var pairs = new List<(int d, int s, double dev)>();
for (int a = 0; a < data.Count; a++)
  for (int b = 0; b < snaps.Count; b++) { var v = Dev(data[a], snaps[b]); if (v <= near) pairs.Add((a, b, v)); }
var usedD = new HashSet<int>(); var usedS = new HashSet<int>(); var match = new List<(int d, int s, double dev)>();
foreach (var p in pairs.OrderBy(p => p.dev)) {
  if (usedD.Contains(p.d) || usedS.Contains(p.s)) continue;
  usedD.Add(p.d); usedS.Add(p.s); match.Add(p);
}

string Brief(Dictionary<string, object> d) => $"#{d["i"]} {d["type"]} {d["grid"]} ({F(X(d, "x1"))},{F(X(d, "y1"))})-({F(X(d, "x2"))},{F(X(d, "y2"))})";
string SB(Dictionary<string, object> s) => $"id {F(X(s, "id"))} {s["type"]} {s["baseLevel"]} ({F(X(s, "x1"))},{F(X(s, "y1"))})-({F(X(s, "x2"))},{F(X(s, "y2"))})";
string Off(double v) => v == 0 ? "" : (v > 0 ? "+" : "") + F(v);
var geom = new List<string>(); var bWrong = new List<string>(); var typeWrong = new List<string>();
var levelWrong = new List<string>(); var nonStruct = new List<string>();
int ok = 0;
foreach (var m in match.OrderBy(m => m.d)) {
  var d = data[m.d]; var s = snaps[m.s]; bool good = true;
  double th = X(d, "thickness");
  if (m.dev > tol) { geom.Add($"{Brief(d)} ~ {SB(s)}: lệch {R(m.dev, 1)} mm"); good = false; }
  if (Math.Abs(X(s, "b") - th) > 0.5) { bWrong.Add($"{Brief(d)}: b {X(s, "b")} (dữ liệu {th})"); good = false; }
  if (prefix != "" && (string)s["type"] != prefix + F(th)) { typeWrong.Add($"{Brief(d)}: {s["type"]} (cần {prefix}{F(th)})"); good = false; }
  string top = (string)s["topLevel"];
  if (Math.Abs(X(s, "baseOff")) > 0.5 || Math.Abs(X(s, "topOff")) > 0.5 || top == "") {
    levelWrong.Add($"{SB(s)}: {s["baseLevel"]}{Off(X(s, "baseOff"))} → {(top == "" ? "không gắn tầng trên" : top + Off(X(s, "topOff")))}");
    good = false;
  }
  if (s.TryGetValue("structural", out var st) && st is string sts && sts.Equals("false", StringComparison.OrdinalIgnoreCase)) { nonStruct.Add(SB(s)); good = false; }
  if (good) ok++;
}
var missing = data.Where(d => !usedD.Contains((int)d["i"])).Select(Brief).ToList();
var extra = snaps.Select((s, k) => (s, k)).Where(t => !usedS.Contains(t.k)).Select(t => SB(t.s)).ToList();
var summary = new {
  data = data.Count, snapshot = snaps.Count, matched = match.Count, ok, okPct = data.Count == 0 ? 0 : R(100.0 * ok / data.Count, 1),
  maxDevMm = R(match.Select(m => m.dev).DefaultIfEmpty(0).Max(), 2),
  geom = geom.Count, bWrong = bWrong.Count, typeWrong = typeWrong.Count, levelWrong = levelWrong.Count,
  nonStructural = nonStruct.Count, missing = missing.Count, extra = extra.Count,
  dataLength_m = R(data.Sum(d => X(d, "length")) / 1000, 3), snapLength_m = R(snaps.Sum(s => X(s, "len")) / 1000, 3),
  snapVol = R(snaps.Sum(s => X(s, "vol")), 2),
  levels = snaps.GroupBy(s => $"{s["baseLevel"]} → {s["topLevel"]}").ToDictionary(g => g.Key, g => g.Count()),
  types = snaps.GroupBy(s => (string)s["type"]).OrderBy(g => g.Key).ToDictionary(g => g.Key, g => g.Count()),
};
if (outPath != null) {
  var opts = new System.Text.Json.JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
  System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(outPath)));
  System.IO.File.WriteAllText(outPath, System.Text.Json.JsonSerializer.Serialize(
    new { summary, geom, bWrong, typeWrong, levelWrong, nonStructural = nonStruct, missing, extra }, opts), new UTF8Encoding(false));
}
List<string> T(List<string> l) => l.Take(listMax).ToList();
return new { summary, geom = T(geom), bWrong = T(bWrong), typeWrong = T(typeWrong), levelWrong = T(levelWrong),
  nonStructural = T(nonStruct), missing = T(missing), extra = T(extra), file = outPath };
