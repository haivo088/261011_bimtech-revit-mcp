var cad = doc.GetElement(ctx.Id("cadId")) as ImportInstance;
if (cad == null) return new { error = "cadId không phải CAD import/link." };
string layer = ctx.Has("layer") ? ctx.Str("layer") : "S-GRID";
bool skewOnly = ctx.Has("skewOnly") ? ctx.Bool("skewOnly") : true;
string prefix = ctx.Has("namePrefix") ? ctx.Str("namePrefix") : "Z";
var names = ctx.Has("names") ? ctx.Strs("names").ToList() : new List<string>();
double minLen = ctx.Has("minLengthMm") ? ctx.Num("minLengthMm") : 3000;
bool pin = ctx.Has("pin") ? ctx.Bool("pin") : true;
bool fix = ctx.Has("fixExisting") ? ctx.Bool("fixExisting") : false;
double groupTol = ctx.Has("groupTolDeg") ? ctx.Num("groupTolDeg") : 0.05;
double angStep = ctx.Has("angleSnapDeg") ? ctx.Num("angleSnapDeg") : 0.5;
double angTol = ctx.Has("angleSnapTolDeg") ? ctx.Num("angleSnapTolDeg") : 0.01;
double module = ctx.Has("snapModuleMm") ? ctx.Num("snapModuleMm") : 50;
double tol = ctx.Has("snapToleranceMm") ? ctx.Num("snapToleranceMm") : 10;
var inv = System.Globalization.CultureInfo.InvariantCulture;
XYZ P(double x, double y) => new XYZ(QueryContext.Feet(x), QueryContext.Feet(y), 0);
double Mm(double f) => QueryContext.Mm(f);
double Ang(double dx, double dy) { double a = Math.Atan2(dy, dx) * 180 / Math.PI; if (a < 0) a += 180; if (a >= 180) a -= 180; return a; }
double AngDiff(double a, double b) { double d = Math.Abs(a - b) % 180; return Math.Min(d, 180 - d); }

// 1. Đọc nét CAD theo view chứa CAD, không làm tròn
View cadView = cad.ViewSpecific ? doc.GetElement(cad.OwnerViewId) as View : view;
var segs = new List<(double ax, double ay, double bx, double by, double a, double len)>();
void Walk(GeometryElement ge, Transform t) {
  foreach (var g in ge) {
    if (g is GeometryInstance gi) { Walk(gi.GetSymbolGeometry(), t.Multiply(gi.Transform)); continue; }
    var st = doc.GetElement(g.GraphicsStyleId) as GraphicsStyle;
    if (st?.GraphicsStyleCategory?.Name != layer || !(g is Line ln)) continue;
    var a = t.OfPoint(ln.GetEndPoint(0)); var b = t.OfPoint(ln.GetEndPoint(1));
    double ax = Mm(a.X), ay = Mm(a.Y), bx = Mm(b.X), by = Mm(b.Y), len = Math.Sqrt((bx - ax) * (bx - ax) + (by - ay) * (by - ay));
    if (len < minLen) continue;
    double an = Ang(bx - ax, by - ay);
    if (skewOnly && (AngDiff(an, 0) < 0.01 || AngDiff(an, 90) < 0.01)) continue;
    segs.Add((ax, ay, bx, by, an, len));
  }
}
Walk(cad.get_Geometry(new Options { View = cadView }), Transform.Identity);
if (segs.Count == 0) return new { error = $"Không thấy nét nào trên layer {layer} trong view {cadView?.Name}." };

// 2. Gom nhóm song song, chốt góc, làm tròn khoảng cách
var groups = new List<List<int>>();
for (int i = 0; i < segs.Count; i++) {
  var G = groups.FirstOrDefault(g => AngDiff(segs[g[0]].a, segs[i].a) <= groupTol);
  if (G == null) groups.Add(new List<int> { i }); else G.Add(i);
}
var grids = new FilteredElementCollector(doc).OfClass(typeof(Grid)).Cast<Grid>().Where(g => g.Curve is Line).ToList();
var taken = grids.Select(g => g.Name).ToHashSet();
var refGrid = grids.FirstOrDefault(g => { var d = ((Line)g.Curve).Direction; double a = Ang(d.X, d.Y); return AngDiff(a, 0) < 0.01 || AngDiff(a, 90) < 0.01; }) ?? grids.FirstOrDefault();
(double v, string how) Snap(double g) {
  foreach (var (m, t) in new[] { (module, tol), (10.0, 2.0), (5.0, 1.0) }) {
    if (m <= 0) continue; double r = Math.Round(g / m) * m; if (Math.Abs(g - r) <= t) return (r, $"bội {m}"); }
  return (Math.Round(g), "chỉ làm tròn 1mm - KIỂM TRA");
}
var warnings = new List<string>();
var newLines = new List<(Line l, string grp, string gap)>();
foreach (var G in groups) {
  double a0 = segs[G[0]].a, sw = 0, sa = 0;
  foreach (var i in G) { double d = segs[i].a - a0; if (d > 90) d -= 180; if (d < -90) d += 180; sa += d * segs[i].len; sw += segs[i].len; }
  double mean = a0 + sa / sw; if (mean < 0) mean += 180; if (mean >= 180) mean -= 180;
  double th = mean; if (angStep > 0) { double r = Math.Round(mean / angStep) * angStep; if (Math.Abs(mean - r) <= angTol) th = r % 180; }
  double rad = th * Math.PI / 180, dx = Math.Cos(rad), dy = Math.Sin(rad), nx = -dy, ny = dx;
  bool nearV = Math.Abs(dy) > Math.Abs(dx);
  var lines = new List<(double off, double s0, double s1, int idx)>();
  foreach (var i in G) {
    var s = segs[i]; double off = ((s.ax + s.bx) / 2) * nx + ((s.ay + s.by) / 2) * ny;
    double t0 = s.ax * dx + s.ay * dy, t1 = s.bx * dx + s.by * dy;
    int k = lines.FindIndex(l => Math.Abs(l.off - off) < 5);
    if (k < 0) lines.Add((off, Math.Min(t0, t1), Math.Max(t0, t1), i));
    else lines[k] = (lines[k].off, Math.Min(lines[k].s0, Math.Min(t0, t1)), Math.Max(lines[k].s1, Math.Max(t0, t1)), lines[k].idx);
  }
  lines = lines.OrderBy(l => l.off).ToList();
  var f = segs[lines[0].idx];
  double anchorOff = nearV ? Math.Round(f.ax + (0 - f.ay) * (f.bx - f.ax) / (f.by - f.ay)) * nx
                           : Math.Round(f.ay + (0 - f.ax) * (f.by - f.ay) / (f.bx - f.ax)) * ny;
  string grpName = $"nhóm {Math.Round(th, 6)}°" + (th != mean ? $" (CAD {Math.Round(mean, 6)}°, đã làm tròn)" : " (góc theo CAD)");
  if (th == mean && angStep > 0) warnings.Add($"{grpName}: góc không tròn, kiểm tra với bản vẽ.");
  double cur = anchorOff;
  for (int j = 0; j < lines.Count; j++) {
    string gapInfo = "trục neo";
    if (j > 0) { double raw = lines[j].off - lines[j - 1].off; var sn = Snap(raw); cur += sn.v; gapInfo = $"khoảng {Math.Round(raw, 2)} → {sn.v} ({sn.how})"; if (sn.how.Contains("KIỂM")) warnings.Add($"{grpName}: {gapInfo}"); }
    XYZ A = P(cur * nx + lines[j].s0 * dx, cur * ny + lines[j].s0 * dy), B = P(cur * nx + lines[j].s1 * dx, cur * ny + lines[j].s1 * dy);
    bool flip = nearV ? B.Y < A.Y : B.X < A.X;
    newLines.Add((flip ? Line.CreateBound(B, A) : Line.CreateBound(A, B), grpName, gapInfo));
  }
}

// 3. Ghép với trục có sẵn: bỏ qua (mặc định) hoặc xoay + dời (fixExisting)
var names2 = new string[newLines.Count]; var action = new string[newLines.Count];
var used = new HashSet<ElementId>();
for (int i = 0; i < newLines.Count; i++) {
  var L = newLines[i].l; double la = Ang(L.Direction.X, L.Direction.Y);
  var hit = grids.Where(g => !used.Contains(g.Id)).Select(g => (g, c: (Line)g.Curve)).Where(x => AngDiff(Ang(x.c.Direction.X, x.c.Direction.Y), la) <= groupTol)
    .Select(x => { var m = x.c.Evaluate(0.5, true); return (x.g, x.c, dist: Mm(Line.CreateUnbound(L.Origin, L.Direction).Project(new XYZ(m.X, m.Y, 0)).Distance)); })
    .Where(x => x.dist < 50).OrderBy(x => x.dist).FirstOrDefault();
  if (hit.g == null) { action[i] = "tạo mới"; continue; }
  used.Add(hit.g.Id); names2[i] = hit.g.Name;
  if (!fix) { action[i] = "bỏ qua (trùng vị trí trục có sẵn)"; continue; }
  var g = hit.g; var c = hit.c;
  var cd = c.Direction; var td = L.Direction; if (cd.DotProduct(td) < 0) td = td.Negate();
  double delta = Math.Atan2(cd.X * td.Y - cd.Y * td.X, cd.X * td.X + cd.Y * td.Y);
  var p0 = c.GetEndPoint(0);
  // điểm đầu sau khi xoay (tính trước), rồi vector dời vuông góc về đường mới
  var s2 = Math.Abs(delta) > 1e-9 ? Transform.CreateRotationAtPoint(XYZ.BasisZ, delta, p0).OfPoint(p0) : p0;
  var q = Line.CreateUnbound(new XYZ(L.Origin.X, L.Origin.Y, s2.Z), L.Direction).Project(s2).XYZPoint;
  var mv = q - s2;
  bool needRot = Math.Abs(delta) > 1e-9, needMove = Mm(mv.GetLength()) > 1e-6;
  if (!needRot && !needMove) { action[i] = "đã đúng, không đổi"; continue; }
  bool wasPinned = g.Pinned; if (wasPinned) g.Pinned = false;
  if (needRot) ElementTransformUtils.RotateElement(doc, g.Id, Line.CreateBound(p0, p0 + XYZ.BasisZ), delta);
  if (needMove) ElementTransformUtils.MoveElement(doc, g.Id, mv);
  if (wasPinned) g.Pinned = true;
  action[i] = $"sửa: xoay {Math.Round(delta * 180 / Math.PI, 6)}°, dời {Math.Round(Mm(mv.GetLength()), 2)}mm";
}
// 4. Đặt tên và tạo trục mới
var plain = new Queue<string>();
foreach (var s in names) { var p = s.Split('@');
  if (p.Length != 2) { plain.Enqueue(s.Trim()); continue; }
  var xy = p[1].Split(',');
  if (xy.Length != 2 || !double.TryParse(xy[0], System.Globalization.NumberStyles.Float, inv, out var px) || !double.TryParse(xy[1], System.Globalization.NumberStyles.Float, inv, out var py)) {
    warnings.Add($"\"{s}\": sai dạng, cần Tên@x,y (mm, dấu chấm thập phân) - bỏ qua tên này"); continue; }
  var pt = P(px, py);
  int bi = -1; double bd = double.MaxValue;
  for (int i = 0; i < newLines.Count; i++) { if (action[i] != "tạo mới" || names2[i] != null) continue;
    double dd = Math.Min(newLines[i].l.GetEndPoint(0).DistanceTo(pt), newLines[i].l.GetEndPoint(1).DistanceTo(pt)); if (dd < bd) { bd = dd; bi = i; } }
  if (bi >= 0 && Mm(bd) < 3000) names2[bi] = p[0].Trim(); else warnings.Add($"{p[0]}: không có trục mới nào gần {p[1]}"); }
int kk = 1;
for (int i = 0; i < newLines.Count; i++) if (action[i] == "tạo mới") {
  if (names2[i] == null && plain.Count > 0) names2[i] = plain.Dequeue();
  if (names2[i] == null) { while (taken.Contains(prefix + kk) || names2.Contains(prefix + kk)) kk++; names2[i] = prefix + kk++; }
  if (taken.Contains(names2[i])) { warnings.Add($"{names2[i]}: tên đã có, không tạo"); action[i] = "bỏ (trùng tên)"; continue; }
  var g = Grid.Create(doc, newLines[i].l); g.Name = names2[i]; taken.Add(names2[i]);
  if (refGrid != null) { g.ChangeTypeId(refGrid.GetTypeId()); var e = refGrid.GetExtents(); g.SetVerticalExtents(e.MinimumPoint.Z, e.MaximumPoint.Z); }
  g.Pinned = pin;
}
var rows = newLines.Select((x, i) => $"{names2[i]} | {x.grp} | {x.gap} | {action[i]}").ToList();
return new { layer, cadView = cadView?.Name, groups = groups.Count, created = action.Count(a => a == "tạo mới"), rows, warnings };
