// Kéo đầu dầm tự do dọc trục tới gối gần nhất (tim dầm đỡ, tim vách, cột); giữ ID, chỉ kéo dài.
double F(double mm) => QueryContext.Feet(mm);
double Mm(double ft) => QueryContext.Mm(ft);
var onlyIds = ctx.Has("ids") ? ctx.Ids("ids").Select(i => i.Value).ToHashSet() : null;
var onlyLevels = ctx.Has("levels") ? ctx.Strs("levels").ToHashSet() : null;
double maxExt = F(ctx.Has("maxExtendMm") ? ctx.Num("maxExtendMm") : 8000);
double tol = F(ctx.Has("tolMm") ? ctx.Num("tolMm") : 5);
double colGap = F(ctx.Has("collinearGapMm") ? ctx.Num("collinearGapMm") : 100);
int listMax = ctx.Has("listMax") ? (int)ctx.Num("listMax") : 100;
var kinds = ctx.Has("supports") && ctx.Strs("supports").Count > 0 ? ctx.Strs("supports").ToHashSet() : new HashSet<string> { "beams", "columns", "walls" };
double zTol = F(50);

double Size(FamilyInstance f, params string[] names) {
  foreach (var n in names) {
    var p = f.Symbol.LookupParameter(n) ?? f.LookupParameter(n);
    if (p != null && p.StorageType == StorageType.Double && p.AsDouble() > 0) return p.AsDouble();
  }
  return 0;
}
string LevelOf(Element e) { var id = e.get_Parameter(BuiltInParameter.INSTANCE_REFERENCE_LEVEL_PARAM)?.AsElementId(); return id == null ? null : (doc.GetElement(id) as Level)?.Name; }
string Mark(Element e) => e.get_Parameter(BuiltInParameter.ALL_MODEL_MARK)?.AsString();
(double Lo, double Hi) ZRange(Element e) { var bb = e.get_BoundingBox(null); return bb == null ? (double.NegativeInfinity, double.PositiveInfinity) : (bb.Min.Z, bb.Max.Z); }

// Gối dạng đoạn thẳng (tim dầm, tim vách) và dạng hộp (cột), toạ độ XY.
var segs = new List<(long Id, string Kind, string Mark, XYZ A, XYZ B, double Half, double Lo, double Hi)>();
var boxes = new List<(long Id, string Mark, XYZ C, XYZ Min, XYZ Max, double Lo, double Hi)>();
var beams = new List<FamilyInstance>();
XYZ Flat(XYZ p) => new XYZ(p.X, p.Y, 0);
foreach (var f in new FilteredElementCollector(doc).OfCategory(BuiltInCategory.OST_StructuralFraming).WhereElementIsNotElementType().OfType<FamilyInstance>()) {
  if (f.Location is not LocationCurve lc) continue;
  beams.Add(f);
  if (!kinds.Contains("beams") || lc.Curve is not Line line) continue;
  var z = ZRange(f);
  segs.Add((f.Id.Value, "beam", Mark(f), Flat(line.GetEndPoint(0)), Flat(line.GetEndPoint(1)), Size(f, "b", "Width", "B") / 2, z.Lo, z.Hi));
}
if (kinds.Contains("walls"))
  foreach (var w in new FilteredElementCollector(doc).OfClass(typeof(Wall)).Cast<Wall>()) {
    if (w.Location is not LocationCurve lc || lc.Curve is not Line line) continue;
    var z = ZRange(w);
    segs.Add((w.Id.Value, "wall", Mark(w), Flat(line.GetEndPoint(0)), Flat(line.GetEndPoint(1)), w.Width / 2, z.Lo, z.Hi));
  }
if (kinds.Contains("columns"))
  foreach (var c in new FilteredElementCollector(doc).OfCategory(BuiltInCategory.OST_StructuralColumns).WhereElementIsNotElementType().OfType<FamilyInstance>()) {
    var bb = c.get_BoundingBox(null); if (bb == null) continue;
    var center = c.Location is LocationPoint lp ? Flat(lp.Point) : Flat((bb.Min + bb.Max) / 2);
    boxes.Add((c.Id.Value, Mark(c), center, Flat(bb.Min), Flat(bb.Max), bb.Min.Z, bb.Max.Z));
  }

double SegDist(XYZ p, XYZ a, XYZ b) { var ab = b - a; double L = ab.DotProduct(ab); double t = L < 1e-12 ? 0 : Math.Max(0, Math.Min(1, (p - a).DotProduct(ab) / L)); return (p - (a + t * ab)).GetLength(); }
double Cross(XYZ u, XYZ v) => u.X * v.Y - u.Y * v.X;
bool InBox(XYZ p, XYZ min, XYZ max, double e) => p.X >= min.X - e && p.X <= max.X + e && p.Y >= min.Y - e && p.Y <= max.Y + e;

var rows = new List<object>();
int checkedBeams = 0, curved = 0, supportedEnds = 0, extendedEnds = 0, noSupport = 0;
var noSupportList = new List<string>();
foreach (var f in beams) {
  if (onlyIds != null && !onlyIds.Contains(f.Id.Value)) continue;
  if (onlyLevels != null && !onlyLevels.Contains(LevelOf(f) ?? "")) continue;
  var lc = (LocationCurve)f.Location;
  if (lc.Curve is not Line line) { curved++; continue; }
  checkedBeams++;
  var z = ZRange(f);
  var ends = new[] { line.GetEndPoint(0), line.GetEndPoint(1) };
  var u = Flat(ends[1] - ends[0]).Normalize();
  var newEnds = (XYZ[])ends.Clone();
  for (int i = 0; i < 2; i++) {
    var p = Flat(ends[i]); var d = i == 0 ? -u : u;
    bool Overlap(double lo, double hi) => lo <= z.Hi + zTol && hi >= z.Lo - zTol;
    // Đầu đã nằm trong gối: giữ nguyên.
    bool supported = segs.Any(s => s.Id != f.Id.Value && Overlap(s.Lo, s.Hi) && SegDist(p, s.A, s.B) <= s.Half + tol)
      || boxes.Any(c => Overlap(c.Lo, c.Hi) && InBox(p, c.Min, c.Max, tol));
    if (supported) { supportedEnds++; continue; }
    double best = double.PositiveInfinity; string toKind = null, toMark = null; long toId = 0;
    foreach (var s in segs) {
      if (s.Id == f.Id.Value || !Overlap(s.Lo, s.Hi)) continue;
      var e = s.B - s.A; double len = e.GetLength(); if (len < 1e-9) continue;
      double den = Cross(d, e);
      double t;
      if (Math.Abs(den) < Math.Sin(0.5 * Math.PI / 180) * len) {
        // Thẳng hàng: chỉ nối khe nhỏ tới đầu gần của dầm phía trước.
        if (s.Kind != "beam" || colGap <= 0 || Math.Abs(Cross(d, s.A - p)) > tol) continue;
        t = Math.Min((s.A - p).DotProduct(d), (s.B - p).DotProduct(d));
        if (t > colGap) continue;
      } else {
        var w = s.A - p;
        t = Cross(w, e) / den; double sp = Cross(w, d) / den;
        double ext = (s.Half + tol) / len;
        if (sp < -ext || sp > 1 + ext) continue;
      }
      if (t > tol && t <= maxExt && t < best) { best = t; toKind = s.Kind; toMark = s.Mark; toId = s.Id; }
    }
    foreach (var c in boxes) {
      if (!Overlap(c.Lo, c.Hi)) continue;
      double t = (c.C - p).DotProduct(d);
      if (t <= tol || t > maxExt || t >= best) continue;
      if (!InBox(p + t * d, c.Min, c.Max, tol)) continue;
      best = t; toKind = "column"; toMark = c.Mark; toId = c.Id;
    }
    if (double.IsInfinity(best)) { noSupport++; if (noSupportList.Count < listMax) noSupportList.Add($"{Mark(f)} id {f.Id.Value} đầu {i + 1}"); continue; }
    newEnds[i] = ends[i] + best * d;
    extendedEnds++;
    if (rows.Count < listMax) rows.Add(new { id = f.Id.Value, mark = Mark(f), end = i + 1, extendMm = Math.Round(Mm(best), 1), to = toKind, toId, toMark });
  }
  if (!newEnds[0].IsAlmostEqualTo(ends[0]) || !newEnds[1].IsAlmostEqualTo(ends[1]))
    lc.Curve = Line.CreateBound(newEnds[0], newEnds[1]);
}
return new { checkedBeams, skippedCurved = curved, supportedEnds, extendedEnds, noSupport, extended = rows, noSupportEnds = noSupportList };
