// برنامج تحقق مستقل: يقارن الحسابات بقيم مرجعية (pyproj/PROJ) واختبارات اصطناعية معلومة الحل.
// الاستخدام: dotnet run -- [ref.json] [outputDir]
using System.Globalization;
using System.Text.Json;
using GCSAR.GeoTrace.Core.Design;
using GCSAR.GeoTrace.Core.Geodesy;
using GCSAR.GeoTrace.Core.Georef;
using GCSAR.GeoTrace.Export;

CultureInfo.DefaultThreadCurrentCulture = CultureInfo.InvariantCulture;
int fails = 0;
void Check(bool ok, string what) { Console.WriteLine($"{(ok ? "PASS" : "FAIL")}  {what}"); if (!ok) fails++; }

string refPath = args.Length > 0 ? args[0] : Path.Combine(AppContext.BaseDirectory, "ref_proj_syria.json");
string outDir = args.Length > 1 ? args[1] : Path.Combine(AppContext.BaseDirectory, "out");
Directory.CreateDirectory(outDir);

// 1) UTM مقابل PROJ لمدن سورية في المناطق 36/37/38
if (File.Exists(refPath))
{
    var refs = JsonSerializer.Deserialize<Dictionary<string, double[]>>(File.ReadAllText(refPath))!;
    double maxErr = 0, maxInv = 0;
    foreach (var (key, v) in refs)
    {
        int zone = int.Parse(key.Split('|')[1]);
        var u = Utm.Forward(v[0], v[1], zone);
        maxErr = Math.Max(maxErr, Math.Max(Math.Abs(u.Easting - v[2]), Math.Abs(u.Northing - v[3])));
        var (la, lo) = Utm.Inverse(u);
        maxInv = Math.Max(maxInv, Math.Max(Math.Abs(la - v[0]), Math.Abs(lo - v[1])) * 111_000);
    }
    Check(maxErr < 0.001, $"UTM forward vs PROJ: max |Δ| = {maxErr * 1000:F4} mm over {refs.Count} cases");
    Check(maxInv < 0.001, $"UTM inverse round-trip: max = {maxInv * 1000:F4} mm");
}
else Console.WriteLine("SKIP  ref.json not found");

// 2) التقارب: مقارنة γ التحليلية باتجاه الزوال المحسوب عدديًا
{
    double lat = 35.0113, lon = 37.0530;
    var p = Utm.Forward(lat, lon, 37, out double g, out double k);
    var q = Utm.Forward(lat + 0.001, lon, 37);
    double numAng = Math.Atan2(q.Northing - p.Northing, q.Easting - p.Easting) * 180 / Math.PI; // اتجاه الشمال الحقيقي
    Check(Math.Abs(numAng - (90 + g)) < 0.001, $"True north direction = 90+γ (γ={g:F5}°, numeric={numAng - 90:F5}°), PROJ γ=-1.11736");
    Check(Math.Abs(g - (-1.1173603)) < 1e-5, "Convergence matches PROJ (Salamiyah, zone 37)");
    Check(Math.Abs(k - 0.99998899) < 1e-7, $"Scale factor k = {k:F8} matches PROJ");
}

// 3) قراءة الزوايا
Check(Math.Abs(AngleParser.Parse("35°08'12.34\"N") - 35.1367611) < 1e-6, "DMS parse");
Check(Math.Abs(AngleParser.Parse("٣٥٫١٢٥") - 35.125) < 1e-9, "Arabic-Indic digits parse");
Check(Math.Abs(AngleParser.Parse("36°30.5'") - 36.508333) < 1e-6, "Degrees+decimal minutes parse");

// 4) إسناد اصطناعي: تحويل معلوم → توليد نقاط تحكم → استرجاع المعاملات
{
    int W = 2400, H = 1600;
    double gsd = 0.65, rot = 1.8;
    var center = Utm.Forward(35.0113, 37.0530, 37);
    double r = rot * Math.PI / 180;
    Pt Truth(Pt px)
    {
        double x = (px.X - W / 2.0) * gsd, y = -(px.Y - H / 2.0) * gsd;
        return new Pt(center.Easting + x * Math.Cos(r) - y * Math.Sin(r), center.Northing + x * Math.Sin(r) + y * Math.Cos(r));
    }
    ControlPoint Cp(string n, Pt px)
    {
        var w = Truth(px);
        var (la, lo) = Utm.Inverse(new UtmPoint(w.X, w.Y, 37));
        return new ControlPoint(n, px, la, lo);
    }
    var cps = new List<ControlPoint> { Cp("A", new(150, 1400)), Cp("B", new(2250, 200)), Cp("C", new(2100, 1450)) };
    var cal = Georeferencer.Georeference(cps, W, H);
    Check(cal.UtmZone == 37, "Zone auto = 37 for Salamiyah");
    Check(Math.Abs(cal.Transform.PixelSize - gsd) < 1e-6, $"GSD recovered {cal.Transform.PixelSize:F6} (truth {gsd})");
    Check(Math.Abs(cal.Transform.RotationDeg - rot) < 1e-6, $"Rotation recovered {cal.Transform.RotationDeg:F6}° (truth {rot}°)");
    Check(cal.Transform.RmseMeters < 1e-4, $"RMSE ≈ 0 for exact points ({cal.Transform.RmseMeters:E2} m)");
    var ll = cal.Corners()[0]; var llT = Truth(new Pt(0, H));
    Check(Pt.Distance(ll, llT) < 1e-4, "Lower-left corner placement exact");

    // ضجيج نقر ±1 بكسل على النقطة الثالثة → RMSE يجب أن يعكسه
    var noisy = new List<ControlPoint>(cps.Take(2)) { cps[2] with { Pixel = new Pt(2101, 1449) } };
    var cal2 = Georeferencer.Georeference(noisy, W, H);
    Check(cal2.Transform.RmseMeters is > 0.1 and < 2.0, $"RMSE reflects 1-px click noise: {cal2.Transform.RmseMeters:F3} m");

    // نطاق سورية
    bool threw = false;
    try { Georeferencer.Georeference(new[] { new ControlPoint("X", new(0, 0), 37.05, 35.01), new ControlPoint("Y", new(900, 900), 30.0, 31.2) }, W, H); }
    catch (ArgumentOutOfRangeException) { threw = true; }
    Check(threw, "Point outside Syria rejected");
    threw = false;
    try { SyriaRegion.EnsureInside(37.053, 35.011, "swap?"); } catch (ArgumentOutOfRangeException e) { threw = e.Message.Contains("مُبدَّلان"); }
    Check(threw, "Lat/Lon swap detected with hint");
    Check(SyriaRegion.Contains(35.0113, 37.0530), "Salamiyah inside Syria box");

    // 5) RCBD
    var trts = new[] { "N0", "N60", "N120", "N180", "سماد دودي" };
    var opt = new RcbdOptions
    {
        Treatments = trts, Replicates = 4, PlotWidth = 3, PlotLength = 5, PlotGap = 0.5, BlockGap = 1.5,
        Origin = Truth(new Pt(900, 1000)), RotationDeg = rot, Seed = 2026,
    };
    var d = RcbdGenerator.Generate(opt);
    bool allOnce = d.Plots.GroupBy(p => p.Block).All(g => g.Select(p => p.Treatment).OrderBy(x => x).SequenceEqual(trts.OrderBy(x => x)));
    Check(allOnce && d.Plots.Count == 20, "RCBD: every treatment exactly once per block");
    var d2 = RcbdGenerator.Generate(opt);
    Check(d.Plots.Select(p => p.Treatment).SequenceEqual(d2.Plots.Select(p => p.Treatment)), "RCBD reproducible with same seed");
    Check(Math.Abs(d.TotalWidth - (5 * 3 + 4 * 0.5)) < 1e-9 && Math.Abs(d.TotalLength - (4 * 5 + 3 * 1.5)) < 1e-9, $"RCBD envelope {d.TotalWidth} x {d.TotalLength} m");
    // ارتكاز المركز: مركز غلاف التجربة يقع على النقطة المنقورة، مع الدوران، والتوزيع لا يتغير
    var dc = RcbdGenerator.Generate(new RcbdOptions
    {
        Treatments = trts, Replicates = 4, PlotWidth = 3, PlotLength = 5, PlotGap = 0.5, BlockGap = 1.5,
        Origin = opt.Origin, RotationDeg = 25, Seed = 2026, Anchor = LayoutAnchor.Center,
    });
    var envC = new Pt(dc.Envelope.Average(p => p.X), dc.Envelope.Average(p => p.Y));
    Check(Pt.Distance(envC, opt.Origin) < 1e-9, "Center anchor: layout centred on picked point (rotated 25°)");
    Check(d.Plots.Select(p => p.Treatment).SequenceEqual(dc.Plots.Select(p => p.Treatment)), "Anchor change keeps randomization");
    Check(Pt.Distance(d.Envelope[0], opt.Origin) < 1e-9, "Corner anchor: lower-left corner on picked point");
    double side = Pt.Distance(d.Plots[0].Corners[0], d.Plots[0].Corners[1]);
    Check(Math.Abs(side - 3) < 1e-9, "Rotated plot keeps true width");

    // 6) التصدير
    string img = Path.Combine(outDir, "test_site.png");
    if (!File.Exists(img)) File.WriteAllBytes(img, Array.Empty<byte>()); // يُستبدل بصورة حقيقية من سكربت بايثون
    string dxf = Path.Combine(outDir, "test_site.dxf");
    DxfExporter.Export(dxf, cal, new DxfExportOptions { ImagePath = img, ControlPoints = cps, Design = d });
    SidecarFiles.WriteWorldFile(img, cal);
    SidecarFiles.WritePrj(img, cal);
    SidecarFiles.WritePlotTable(Path.Combine(outDir, "test_site_plots.csv"), d, cal);
    SidecarFiles.WriteReport(Path.Combine(outDir, "test_site_report.txt"), cal, "synthetic", d);
    Check(File.Exists(dxf), "DXF written");
    SidecarFiles.WritePrj(dxf, cal);
    var shpFiles = ShapefileWriter.WriteDesign(outDir, "test_site", d, cal);
    Check(shpFiles.Count == 10 && shpFiles.All(File.Exists), $"Shapefiles written ({shpFiles.Count} files)");

    // قيم للتحقق الخارجي بـ ezdxf
    File.WriteAllText(Path.Combine(outDir, "expected.json"), JsonSerializer.Serialize(new
    {
        gsd, rot, W, H, llx = llT.X, lly = llT.Y,
        urx = Truth(new Pt(W, 0)).X, ury = Truth(new Pt(W, 0)).Y,
        gamma = cal.ConvergenceDeg,
        plot101 = d.Plots[0].Corners.Select(c => new[] { c.X, c.Y }).ToArray(),
    }));

    // وضع المقياس فقط
    var so = Georeferencer.ScaleOnly(new Pt(100, 1500), new Pt(408, 1500), 200, W, H);
    Check(Math.Abs(so.Transform.PixelSize - 200.0 / 308) < 1e-12 && Pt.Distance(so.Corners()[0], new Pt(0, 0)) < 1e-9,
        $"Scale-only: GSD {so.Transform.PixelSize:F5} m/px, LL corner at origin, width {so.GroundWidth:F2} m");
    DxfExporter.Export(Path.Combine(outDir, "test_scale_only.dxf"), so, new DxfExportOptions { ImagePath = img });
}

// 7) قالب الطبقات
{
    string tdir = Path.Combine(outDir, "tpl"); Directory.CreateDirectory(tdir);
    LayerCatalog.WriteDefault(tdir);
    var (tl, src) = LayerCatalog.Load(tdir);
    Check(tl.Count == LayerCatalog.Default.Length && tl.Zip(LayerCatalog.Default).All(z => z.First == z.Second), $"Layer template round-trip ({tl.Count} layers)");
    var semi = LayerCatalog.Parse(new[] { "Name;Color;Linetype;Lineweight_mm;Description", "IRR-PIPE;5;dashed;0.4;خط ري", "bad/name;999;zigzag;x;", "IRR-PIPE;1;Dot;1;dup" });
    Check(semi.Count == 2 && semi[0].Line == LineStyle.Dashed && semi[1].Name == "bad_name" && semi[1].Aci == 7 && semi[1].Line == LineStyle.Continuous,
        "Template parser: semicolons, invalid values, duplicates, illegal chars");
    var merged = LayerCatalog.Merge(semi);
    Check(LayerCatalog.SystemLayers.All(sl => merged.Any(m => m.Name == sl.Name)), "System layers always present");
}

// 8) أسماء الملفات العربية: نقحرة إلى اللاتينية، ورفض الاسم غير اللاتيني في DXF
{
    Check(GCSAR.GeoTrace.Core.Util.SafeFileName.Ascii("سرغايا") == "Srghaya", $"Transliteration سرغايا → {GCSAR.GeoTrace.Core.Util.SafeFileName.Ascii("سرغايا")}");
    Check(GCSAR.GeoTrace.Core.Util.SafeFileName.Ascii("محطة بحوث إزرع ٢") == "Mhta_bhwth_izra_2", $"Transliteration with space/digits → {GCSAR.GeoTrace.Core.Util.SafeFileName.Ascii("محطة بحوث إزرع ٢")}");
    Check(GCSAR.GeoTrace.Core.Util.SafeFileName.Ascii("???") == "site", "Empty result → fallback");
    var so2 = Georeferencer.ScaleOnly(new Pt(100, 1500), new Pt(408, 1500), 200, 2400, 1600);
    bool rejected = false;
    try { DxfExporter.Export(Path.Combine(outDir, "x.dxf"), so2, new DxfExportOptions { ImagePath = "سرغايا_trace.png" }); }
    catch (ArgumentException) { rejected = true; }
    Check(rejected, "Non-ASCII image name rejected by exporter");
}

// 9) تحويل DXF إلى GIS (ملف رُسم بمكتبة مستقلة يحاكي رسم AutoCAD)
{
    string drawn = args.Length > 2 ? args[2] : "";
    if (File.Exists(drawn))
    {
        string gisDir = Path.Combine(Path.GetDirectoryName(drawn)!, "GIS_out");
        if (Directory.Exists(gisDir)) Directory.Delete(gisDir, true);
        var r = DxfToGis.Convert(drawn, gisDir);
        LayerSummary L(string n) => r.Layers.Single(l => l.Layer == n);
        Check(r.HasCrs, "GIS: CRS picked up from .prj");
        Check(Math.Abs(L("10-FIELD-BOUNDARY").TotalArea - 20000) < 1e-6, $"GIS: field boundary area {L("10-FIELD-BOUNDARY").TotalArea} m2");
        Check(Math.Abs(L("41-IRR-MAIN").TotalLength - 150) < 1e-6, $"GIS: main line length {L("41-IRR-MAIN").TotalLength} m");
        Check(L("44-IRR-DRIP").Lines == 10 && Math.Abs(L("44-IRR-DRIP").TotalLength - 800) < 1e-6, "GIS: 10 drip laterals = 800 m");
        Check(L("46-IRR-SPRINKLERS").Points == 6, "GIS: 6 sprinklers as points");
        Check(L("50-TREES").Points == 15, "GIS: 12 tree circles + 3 tree blocks = 15 points");
        double arc = L("48-IRR-CANAL").TotalLength;
        Check(Math.Abs(arc - Math.PI * 50 / 2) / (Math.PI * 25) < 0.001, $"GIS: quarter arc r=50 length {arc:F3} (exact {Math.PI * 25:F3})");
        Check(L("60-BUILDINGS").Polygons == 1 && Math.Abs(L("60-BUILDINGS").TotalArea - 80) < 1e-6, "GIS: polyline closed by clicking start → polygon 80 m2");
        double road = L("30-ROAD-MAIN").TotalLength;
        Check(Math.Abs(road - Math.PI * 50) / (Math.PI * 50) < 0.001, $"GIS: bulge semicircle length {road:F3} (exact {Math.PI * 50:F3})");
        Check(!r.Layers.Any(l => l.Layer is "91-GRID" or "70-TEXT"), "GIS: grid layer skipped, text not converted");
        Check(File.Exists(r.SummaryCsv), "GIS: summary CSV written");
        Console.WriteLine("      warnings: " + string.Join(" | ", r.Warnings));
    }
    else Console.WriteLine("SKIP  GIS conversion test (no drawn DXF given)");
}

Console.WriteLine(fails == 0 ? "\nALL CHECKS PASSED" : $"\n{fails} CHECK(S) FAILED");
return fails;
