double groupTol = ctx.Has("groupTolDeg") ? ctx.Num("groupTolDeg") : 0.05;
double angStep = ctx.Has("angleSnapDeg") ? ctx.Num("angleSnapDeg") : 0.5;
double angTol = ctx.Has("angleSnapTolDeg") ? ctx.Num("angleSnapTolDeg") : 0.01;
var only = ctx.Has("names") ? ctx.Strs("names").ToHashSet() : null;
string layer = ctx.Has("layer") ? ctx.Str("layer") : "S-GRID";
double Ang(XYZ d) { double a = Math.Atan2(d.Y, d.X) * 180 / Math.PI; if (a < 0) a += 180; if (a >= 180) a -= 180; return a; }
double AngDiff(double a, double b) { double d = Math.Abs(a - b) % 180; return Math.Min(d, 180 - d); }
// góc nét CAD (nếu có cadId)
var cadAngs = new List<(double a, double len)>();
if (ctx.Has("cadId")) {
  var cad = doc.GetElement(ctx.Id("cadId")) as ImportInstance;
  if (cad == null) return new { error = "cadId không phải CAD import/link." };
  View cv = cad.ViewSpecific ? doc.GetElement(cad.OwnerViewId) as View : view;
  void Walk(GeometryElement ge, Transform t) { foreach (var g in ge) {
    if (g is GeometryInstance gi) { Walk(gi.GetSymbolGeometry(), t.Multiply(gi.Transform)); continue; }
    var st = doc.GetElement(g.GraphicsStyleId) as GraphicsStyle;
    if (st?.GraphicsStyleCategory?.Name == layer && g is Line ln) cadAngs.Add((Ang(t.OfVector(ln.Direction)), ln.Length)); } }
  Walk(cad.get_Geometry(new Options { View = cv }), Transform.Identity);
}
var grids = new FilteredElementCollector(doc).OfClass(typeof(Grid)).Cast<Grid>().Where(g => g.Curve is Line)
  .Where(g => only == null || only.Contains(g.Name)).ToList();
var skew = grids.Where(g => { double a = Ang(((Line)g.Curve).Direction); return AngDiff(a, 0) > 1e-9 && AngDiff(a, 90) > 1e-9; }).ToList();
// trục gần như thẳng (lệch < angTol) cũng đưa về 0/90
var groups = new List<List<Grid>>();
foreach (var g in skew) { double a = Ang(((Line)g.Curve).Direction);
  var G = groups.FirstOrDefault(x => AngDiff(Ang(((Line)x[0].Curve).Direction), a) <= groupTol);
  if (G == null) groups.Add(new List<Grid> { g }); else G.Add(g); }
var rows = new List<string>(); var warnings = new List<string>();
foreach (var G in groups) {
  double a0 = Ang(((Line)G[0].Curve).Direction), sw = 0, sa = 0;
  foreach (var g in G) { var c = (Line)g.Curve; double d = Ang(c.Direction) - a0; if (d > 90) d -= 180; if (d < -90) d += 180; sa += d * c.Length; sw += c.Length; }
  double mean = a0 + sa / sw; if (mean < 0) mean += 180; if (mean >= 180) mean -= 180;
  double th = mean; string how = "góc trung bình";
  double r = angStep > 0 ? Math.Round(mean / angStep) * angStep : mean;
  if (angStep > 0 && Math.Abs(mean - r) <= angTol) { th = r % 180; how = "làm tròn"; }
  else {
    var cs = cadAngs.Where(c => AngDiff(c.a, mean) <= groupTol).ToList();
    if (cs.Count > 0) { double b0 = cs[0].a, s2 = 0, w2 = 0; foreach (var c in cs) { double d = c.a - b0; if (d > 90) d -= 180; if (d < -90) d += 180; s2 += d * c.len; w2 += c.len; }
      th = b0 + s2 / w2; if (th < 0) th += 180; if (th >= 180) th -= 180; how = "góc CAD"; }
    else warnings.Add($"Nhóm {Math.Round(mean, 4)}° không gần góc tròn và không có nét CAD: lấy góc trung bình, nên kiểm tra.");
  }
  double rad = th * Math.PI / 180;
  foreach (var g in G) {
    var c = (Line)g.Curve; var d = c.Direction; var o = c.GetEndPoint(0);
    var td = new XYZ(Math.Cos(rad), Math.Sin(rad), 0); if (td.DotProduct(d) < 0) td = td.Negate();
    double delta = Math.Atan2(d.X * td.Y - d.Y * td.X, d.X * td.X + d.Y * td.Y);
    bool nearV = Math.Abs(d.Y) > Math.Abs(d.X);
    XYZ pivot = nearV ? new XYZ(o.X + (0 - o.Y) * d.X / d.Y, 0, o.Z) : new XYZ(0, o.Y + (0 - o.X) * d.Y / d.X, o.Z);
    if (Math.Abs(delta) <= 1e-9) { rows.Add($"{g.Name}: {Math.Round(th, 9)}° ({how}) - đã đúng, không đổi"); continue; }
    bool p = g.Pinned; if (p) g.Pinned = false;
    ElementTransformUtils.RotateElement(doc, g.Id, Line.CreateBound(pivot, pivot + XYZ.BasisZ), delta);
    if (p) g.Pinned = true;
    rows.Add($"{g.Name}: {Math.Round(Ang(d), 6)}° → {Math.Round(th, 9)}° ({how}), xoay {Math.Round(delta * 180 / Math.PI, 6)}° quanh giao {(nearV ? "y=0" : "x=0")}");
  }
}
return new { groups = groups.Count, rows, warnings };
