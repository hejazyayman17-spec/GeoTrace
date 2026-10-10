using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using GCSAR.GeoTrace.Core.Georef;
using GCSAR.GeoTrace.Core.Util;
using netDxf;
using netDxf.Entities;
using netDxf.Units;

namespace GCSAR.GeoTrace.Export;

public sealed class GisConversionOptions
{
    /// <summary>طبقات لا تُحوَّل: الصورة والتسميات وعناصر الإخراج (شبكة، مقياس، نقاط تحكم).</summary>
    public HashSet<string> SkipLayers { get; init; } = new(StringComparer.OrdinalIgnoreCase)
    {
        "00-GE-IMAGE", "21-PLOT-LABELS", "90-ANNOTATION", "91-GRID", "92-CONTROL-PTS", "Defpoints",
    };

    /// <summary>عدد القطع المستقيمة لتقريب دائرة كاملة (الأقواس تأخذ نسبتها من الزاوية).</summary>
    public int ArcSegments { get; init; } = 128;
}

/// <summary>ملخص طبقة واحدة بعد التحويل.</summary>
public sealed class LayerSummary
{
    public required string Layer { get; init; }
    public string Description { get; init; } = "";
    public int Lines { get; set; }
    public double TotalLength { get; set; }
    public int Polygons { get; set; }
    public double TotalArea { get; set; }
    public int Points { get; set; }
    public List<string> Files { get; } = new();
}

public sealed class GisConversionResult
{
    public List<LayerSummary> Layers { get; } = new();
    public List<string> Files { get; } = new();
    public List<string> Warnings { get; } = new();
    public bool HasCrs { get; set; }
    public string? SummaryCsv { get; set; }
    public int FeatureCount => Layers.Sum(l => l.Lines + l.Polygons + l.Points);
}

/// <summary>
/// تحويل رسم AutoCAD (DXF) إلى طبقات Shapefile جاهزة لـ ArcGIS / QGIS: ملف لكل (طبقة × نوع هندسة).
///
/// قواعد التصنيف (تطابق دليل الطبقات):
///   • Polyline مغلقة، Spline مغلقة       ← مضلع (_pg) بمساحة ومحيط
///   • Polyline مفتوحة، Line، Arc، Spline ← خط (_ln) بطول
///   • Circle                              ← نقطة (_pt) في المركز مع نصف القطر ومساحة الدائرة
///                                         (البئر، الرشاش، الشجرة، المحبس: يهمّنا موقعها وعددها)
///   • Point، Insert (Block)               ← نقطة (_pt) مع اسم الكتلة
///
/// الإحداثيات: رؤوس Polyline والأقواس مخزّنة في نظام الكائن (OCS)، فتُحوَّل إلى النظام العالمي (WCS)
/// بمتجه الناظم. هذا ضروري للكائنات المعكوسة بأمر MIRROR في AutoCAD (ناظمها 0,0,−1) وإلا انعكست في GIS.
/// الأقواس وأجزاء Polyline المنحنية (bulge) تُقرَّب بقطع مستقيمة؛ خطأ الطول النسبي ≈ (π/n)²/6 ≈ 0.01% عند n = 128.
/// </summary>
public static class DxfToGis
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    private sealed record Feature(string Layer, string Desc, ShapefileWriter.ShapeKind Kind, Pt[] Geom, string Entity,
        double Radius = 0, string Block = "");

    public static GisConversionResult Convert(string dxfPath, string outDir, GisConversionOptions? options = null)
    {
        var o = options ?? new GisConversionOptions();
        var result = new GisConversionResult();

        if (Path.GetExtension(dxfPath).Equals(".dwg", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("ملفات DWG غير مدعومة مباشرة. احفظ الرسم من AutoCAD بصيغة DXF (الأمر SAVEAS ← DXF) ثم أعد المحاولة.");

        DxfDocument? doc;
        try { doc = DxfDocument.Load(dxfPath); }
        catch (Exception ex) { throw new InvalidDataException("تعذّرت قراءة ملف DXF: " + ex.Message, ex); }
        if (doc is null)
            throw new InvalidDataException("تعذّرت قراءة ملف DXF. احفظه من AutoCAD بصيغة DXF 2000 أو أحدث.");

        // الوحدات: الحسابات بالمتر؛ نحذّر إن كان الرسم بوحدة أخرى
        var units = doc.DrawingVariables.InsUnits;
        if (units != DrawingUnits.Meters && units != DrawingUnits.Unitless)
            result.Warnings.Add($"وحدات الرسم ({units}) ليست أمتارًا؛ الأطوال والمساحات ستكون بوحدة الرسم.");

        // نظام الإحداثيات: ملف ‎.prj بالاسم نفسه (ينشئه GeoTrace عند الإسناد الجغرافي)
        string prjPath = Path.ChangeExtension(dxfPath, ".prj");
        string? wkt = File.Exists(prjPath) ? File.ReadAllText(prjPath).Trim() : null;
        result.HasCrs = !string.IsNullOrEmpty(wkt);
        if (!result.HasCrs)
            result.Warnings.Add("لا يوجد ملف ‎.prj بجانب الرسم: الطبقات ستكون بإحداثيات محلية ولن تنطبق على خرائط ArcGIS.");

        // ---- جمع المعالم
        var features = new List<Feature>();
        int skippedOther = 0, degenerate = 0;

        bool Skip(EntityObject e) => o.SkipLayers.Contains(e.Layer.Name);
        string Desc(EntityObject e) => e.Layer.Description ?? "";

        void AddLinear(EntityObject e, List<Pt> pts, bool closed, string entity)
        {
            pts = Dedup(pts);
            if (closed && pts.Count >= 3 && Math.Abs(SignedArea(pts)) > 1e-9)
                features.Add(new Feature(e.Layer.Name, Desc(e), ShapefileWriter.ShapeKind.Polygon, pts.ToArray(), entity));
            else if (!closed && pts.Count >= 2 && Length(pts, false) > 1e-9)
                features.Add(new Feature(e.Layer.Name, Desc(e), ShapefileWriter.ShapeKind.PolyLine, pts.ToArray(), entity));
            else degenerate++;
        }

        foreach (var e in doc.Entities.Lines.Where(x => !Skip(x)))
            AddLinear(e, new List<Pt> { P(e.StartPoint), P(e.EndPoint) }, false, "LINE");

        foreach (var e in doc.Entities.Polylines2D.Where(x => !Skip(x)))
        {
            var ocs = e.PolygonalVertexes(o.ArcSegments);
            var wcs = MathHelper.Transform(ocs, e.Normal, e.Elevation).Select(P).ToList();
            // Polyline مرسومة بالنقر على نقطة البداية بدل C: نعدّها مغلقة إن عادت لبدايتها
            bool closed = e.IsClosed || (wcs.Count >= 4 && Pt.Distance(wcs[0], wcs[wcs.Count - 1]) < 1e-6);
            AddLinear(e, wcs, closed, "LWPOLYLINE");
        }

        foreach (var e in doc.Entities.Polylines3D.Where(x => !Skip(x)))
        {
            var wcs = e.Vertexes.Select(P).ToList();
            bool closed = e.IsClosed || (wcs.Count >= 4 && Pt.Distance(wcs[0], wcs[wcs.Count - 1]) < 1e-6);
            AddLinear(e, wcs, closed, "POLYLINE");
        }

        foreach (var e in doc.Entities.Arcs.Where(x => !Skip(x)))
        {
            double sweep = e.EndAngle - e.StartAngle;
            if (sweep <= 0) sweep += 360;
            int n = Math.Max(2, (int)Math.Ceiling(o.ArcSegments * sweep / 360.0) + 1);
            var ocsCenter = MathHelper.Transform(e.Center, e.Normal, CoordinateSystem.World, CoordinateSystem.Object);
            var ocs = e.PolygonalVertexes(n).Select(v => new Vector2(v.X + ocsCenter.X, v.Y + ocsCenter.Y));
            var wcs = MathHelper.Transform(ocs, e.Normal, ocsCenter.Z).Select(P).ToList();
            AddLinear(e, wcs, false, "ARC");
        }

        foreach (var e in doc.Entities.Splines.Where(x => !Skip(x)))
        {
            var wcs = e.PolygonalVertexes(Math.Max(o.ArcSegments, 4 * e.ControlPoints.Count())).Select(P).ToList();
            AddLinear(e, wcs, e.IsClosed || e.IsClosedPeriodic, "SPLINE");
        }

        foreach (var e in doc.Entities.Circles.Where(x => !Skip(x)))
        {
            if (e.Radius <= 0) { degenerate++; continue; }
            features.Add(new Feature(e.Layer.Name, Desc(e), ShapefileWriter.ShapeKind.Point, new[] { P(e.Center) }, "CIRCLE", e.Radius));
        }

        foreach (var e in doc.Entities.Points.Where(x => !Skip(x)))
            features.Add(new Feature(e.Layer.Name, Desc(e), ShapefileWriter.ShapeKind.Point, new[] { P(e.Position) }, "POINT"));

        foreach (var e in doc.Entities.Inserts.Where(x => !Skip(x)))
            features.Add(new Feature(e.Layer.Name, Desc(e), ShapefileWriter.ShapeKind.Point, new[] { P(e.Position) }, "INSERT", 0, e.Block?.Name ?? ""));

        // كيانات غير مدعومة في الطبقات المحوّلة (نصوص، تهشير، أبعاد، قطع ناقصة…)
        var handled = new HashSet<Type> { typeof(Line), typeof(Polyline2D), typeof(Polyline3D), typeof(Arc), typeof(Spline), typeof(Circle), typeof(Point), typeof(Insert) };
        foreach (var e in doc.Entities.All)
            if (!Skip(e) && !handled.Contains(e.GetType()) && e is not netDxf.Entities.Image) skippedOther++;

        if (degenerate > 0) result.Warnings.Add($"تم تجاهل {degenerate} كائنًا معدوم الطول أو المساحة.");
        if (skippedOther > 0) result.Warnings.Add($"تم تجاهل {skippedOther} كائنًا من أنواع لا تُحوَّل (نصوص، تهشير، أبعاد، قطوع ناقصة).");
        if (features.Count == 0) throw new InvalidDataException("لم يُعثر على خطوط أو مضلعات أو نقاط قابلة للتحويل في طبقات العمل.");

        // ---- الكتابة: ملف لكل طبقة ونوع
        Directory.CreateDirectory(outDir);
        var usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var layerGroup in features.GroupBy(f => f.Layer).OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            var first = layerGroup.First();
            var sum = new LayerSummary { Layer = layerGroup.Key, Description = first.Desc };
            string baseName = UniqueName(SafeFileName.Ascii(layerGroup.Key, "layer"), usedNames);

            var lines = layerGroup.Where(f => f.Kind == ShapefileWriter.ShapeKind.PolyLine).ToList();
            if (lines.Count > 0)
            {
                var rows = lines.Select((f, i) => new object[] { i + 1, f.Layer, f.Desc, f.Entity, Length(f.Geom, false) }).ToList();
                sum.Lines = lines.Count;
                sum.TotalLength = rows.Sum(r => (double)r[4]);
                sum.Files.AddRange(ShapefileWriter.WriteShapes(Path.Combine(outDir, baseName + "_ln"), ShapefileWriter.ShapeKind.PolyLine,
                    lines.Select(f => f.Geom).ToList(), LineFields, rows, wkt));
            }

            var polys = layerGroup.Where(f => f.Kind == ShapefileWriter.ShapeKind.Polygon).ToList();
            if (polys.Count > 0)
            {
                var rows = polys.Select((f, i) =>
                {
                    double a = Math.Abs(SignedArea(f.Geom));
                    return new object[] { i + 1, f.Layer, f.Desc, f.Entity, a, a / 10000.0, Length(f.Geom, true) };
                }).ToList();
                sum.Polygons = polys.Count;
                sum.TotalArea = rows.Sum(r => (double)r[4]);
                sum.Files.AddRange(ShapefileWriter.WriteShapes(Path.Combine(outDir, baseName + "_pg"), ShapefileWriter.ShapeKind.Polygon,
                    polys.Select(f => f.Geom).ToList(), PolygonFields, rows, wkt));
            }

            var pts = layerGroup.Where(f => f.Kind == ShapefileWriter.ShapeKind.Point).ToList();
            if (pts.Count > 0)
            {
                var rows = pts.Select((f, i) => new object[]
                {
                    i + 1, f.Layer, f.Desc, f.Entity, f.Block, f.Radius, Math.PI * f.Radius * f.Radius, f.Geom[0].X, f.Geom[0].Y,
                }).ToList();
                sum.Points = pts.Count;
                sum.Files.AddRange(ShapefileWriter.WriteShapes(Path.Combine(outDir, baseName + "_pt"), ShapefileWriter.ShapeKind.Point,
                    pts.Select(f => f.Geom).ToList(), PointFields, rows, wkt));
            }

            result.Layers.Add(sum);
            result.Files.AddRange(sum.Files);
        }

        result.SummaryCsv = WriteSummary(Path.Combine(outDir, "_summary.csv"), result);
        result.Files.Add(result.SummaryCsv);
        return result;
    }

    // ---------- حقول الجداول (أسماء ≤ 10 أحرف لاتينية: قيد dBase)
    private static readonly ShapefileWriter.DbfField[] LineFields =
    {
        new("ID", 'N', 8), new("LAYER", 'C', 60), new("DESC", 'C', 120), new("ENTITY", 'C', 12), new("LENGTH_M", 'N', 16, 2),
    };
    private static readonly ShapefileWriter.DbfField[] PolygonFields =
    {
        new("ID", 'N', 8), new("LAYER", 'C', 60), new("DESC", 'C', 120), new("ENTITY", 'C', 12),
        new("AREA_M2", 'N', 18, 2), new("AREA_HA", 'N', 14, 4), new("PERIM_M", 'N', 16, 2),
    };
    private static readonly ShapefileWriter.DbfField[] PointFields =
    {
        new("ID", 'N', 8), new("LAYER", 'C', 60), new("DESC", 'C', 120), new("ENTITY", 'C', 12), new("BLOCK", 'C', 60),
        new("RADIUS_M", 'N', 12, 3), new("AREA_M2", 'N', 14, 2), new("X", 'N', 16, 3), new("Y", 'N', 16, 3),
    };

    private static string WriteSummary(string path, GisConversionResult r)
    {
        var sb = new StringBuilder();
        sb.AppendLine("Layer,Description,Lines,Length_m,Polygons,Area_m2,Area_ha,Points");
        foreach (var l in r.Layers)
            sb.AppendLine(string.Join(",", l.Layer, Csv(l.Description), l.Lines, l.TotalLength.ToString("0.00", Inv),
                l.Polygons, l.TotalArea.ToString("0.00", Inv), (l.TotalArea / 10000).ToString("0.0000", Inv), l.Points));
        File.WriteAllText(path, sb.ToString(), new UTF8Encoding(true));
        return path;
    }

    // ---------- هندسة
    private static Pt P(Vector3 v) => new(v.X, v.Y);

    private static List<Pt> Dedup(List<Pt> pts)
    {
        var r = new List<Pt>(pts.Count);
        foreach (var p in pts)
            if (r.Count == 0 || Pt.Distance(r[r.Count - 1], p) > 1e-9) r.Add(p);
        return r;
    }

    /// <summary>مساحة بإشارة (Shoelace)؛ تعمل سواء كانت الحلقة مغلقة صراحة أم لا.</summary>
    private static double SignedArea(IReadOnlyList<Pt> p)
    {
        double a = 0;
        for (int i = 0; i < p.Count; i++)
        {
            var q = p[(i + 1) % p.Count];
            a += p[i].X * q.Y - q.X * p[i].Y;
        }
        return a / 2;
    }

    private static double Length(IReadOnlyList<Pt> p, bool closed)
    {
        double s = 0;
        for (int i = 1; i < p.Count; i++) s += Pt.Distance(p[i - 1], p[i]);
        if (closed && p.Count > 2 && Pt.Distance(p[0], p[p.Count - 1]) > 1e-9) s += Pt.Distance(p[p.Count - 1], p[0]);
        return s;
    }

    private static string UniqueName(string name, HashSet<string> used)
    {
        string n = name; int k = 2;
        while (!used.Add(n)) n = $"{name}_{k++}";
        return n;
    }

    private static string Csv(string s) => s.Contains(',') || s.Contains('"') ? "\"" + s.Replace("\"", "\"\"") + "\"" : s;
}
