double module = ctx.Has("snapModuleMm") ? ctx.Num("snapModuleMm") : 50;
double tol = ctx.Has("snapToleranceMm") ? ctx.Num("snapToleranceMm") : 10;
var anchors = ctx.Has("anchors") ? ctx.Strs("anchors").ToHashSet() : new HashSet<string>();
var only = ctx.Has("names") ? ctx.Strs("names").ToHashSet() : null;
double Ang(XYZ d) { double a = Math.Atan2(d.Y, d.X) * 180 / Math.PI; if (a < 0) a += 180; if (a >= 180) a -= 180; return a; }
double AngDiff(double a, double b) { double d = Math.Abs(a - b) % 180; return Math.Min(d, 180 - d); }
(double v, string how) Snap(double g) {
  foreach (var (m, t) in new[] { (module, tol), (10.0, 2.0), (5.0, 1.0) }) {
    if (m <= 0) continue; double r = Math.Round(g / m) * m; if (Math.Abs(g - r) <= t) return (r, $"bội {m}"); }
  return (Math.Round(g), "chỉ làm tròn 1 mm - KIỂM TRA"); }
var grids = new FilteredElementCollector(doc).OfClass(typeof(Grid)).Cast<Grid>().Where(g => g.Curve is Line)
  .Where(g => only == null || only.Contains(g.Name)).ToList();
var skew = grids.Where(g => { double a = Ang(((Line)g.Curve).Direction); return AngDiff(a, 0) > 1e-9 && AngDiff(a, 90) > 1e-9; }).ToList();
var groups = new List<List<Grid>>();
foreach (var g in skew) { double a = Ang(((Line)g.Curve).Direction);
  var G = groups.FirstOrDefault(x => AngDiff(Ang(((Line)x[0].Curve).Direction), a) <= 0.05);
  if (G == null) groups.Add(new List<Grid> { g }); else G.Add(g); }
var rows = new List<string>(); var warnings = new List<string>();
foreach (var G in groups) {
  if (G.Count < 2) continue;
  var d = ((Line)G[0].Curve).Direction;
  // song song tuyệt đối: góc lệch < 1e-9 rad (sin góc = độ lớn tích có hướng)
  var notPar = G.Where(g => { var e = ((Line)g.Curve).Direction; return Math.Abs(d.X * e.Y - d.Y * e.X) > 1e-9; }).Select(g => g.Name).ToList();
  if (notPar.Count > 0) { warnings.Add($"Nhóm {string.Join(",", G.Select(g => g.Name))} chưa song song tuyệt đối ({string.Join(",", notPar)}): chạy grids/skew-fix-angles trước. Bỏ qua nhóm này."); continue; }
  var n = new XYZ(-d.Y, d.X, 0);
  var list = G.Select(g => (g, off: QueryContext.Mm(((Line)g.Curve).GetEndPoint(0).DotProduct(n)))).OrderBy(x => x.off).ToList();
  var inGroup = list.Where(x => anchors.Contains(x.g.Name)).Select(x => x.g.Name).ToList();
  if (inGroup.Count > 1) warnings.Add($"Nhóm có nhiều trục neo ({string.Join(",", inGroup)}): chỉ giữ {inGroup[0]}, các trục kia được dời theo khoảng.");
  int ai = list.FindIndex(x => anchors.Contains(x.g.Name));
  // mặc định: tên nhỏ nhất theo thứ tự tự nhiên (Z2 trước Z10)
  if (ai < 0) { var first = G.Select(g => g.Name).OrderBy(s => s.Length).ThenBy(s => s, StringComparer.Ordinal).First(); ai = list.FindIndex(x => x.g.Name == first); }
  var target = new double[list.Count]; target[ai] = list[ai].off;
  var info = new string[list.Count]; info[ai] = "trục neo";
  for (int i = ai + 1; i < list.Count; i++) { double raw = list[i].off - list[i - 1].off; var s = Snap(raw); target[i] = target[i - 1] + s.v;
    info[i] = $"cách {list[i - 1].g.Name}: {Math.Round(raw, 2)} → {s.v} ({s.how})"; if (s.how.Contains("KIỂM")) warnings.Add($"{list[i - 1].g.Name}-{list[i].g.Name}: {info[i]}"); }
  for (int i = ai - 1; i >= 0; i--) { double raw = list[i + 1].off - list[i].off; var s = Snap(raw); target[i] = target[i + 1] - s.v;
    info[i] = $"cách {list[i + 1].g.Name}: {Math.Round(raw, 2)} → {s.v} ({s.how})"; if (s.how.Contains("KIỂM")) warnings.Add($"{list[i].g.Name}-{list[i + 1].g.Name}: {info[i]}"); }
  for (int i = 0; i < list.Count; i++) {
    var g = list[i].g; double mv = target[i] - list[i].off;
    if (Math.Abs(mv) <= 1e-6) { rows.Add($"{g.Name}: {info[i]} - đã đúng, không đổi"); continue; }
    bool p = g.Pinned; if (p) g.Pinned = false;
    ElementTransformUtils.MoveElement(doc, g.Id, n.Multiply(QueryContext.Feet(mv)));
    if (p) g.Pinned = true;
    rows.Add($"{g.Name}: {info[i]}, dời {Math.Round(mv, 2)} mm");
  }
}
return new { groups = groups.Count, rows, warnings };
