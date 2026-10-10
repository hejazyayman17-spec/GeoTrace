using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using GCSAR.GeoTrace.Core.Design;
using GCSAR.GeoTrace.Core.Georef;
using GCSAR.GeoTrace.Core.Util;
using netDxf;
using netDxf.Entities;
using netDxf.Header;
using netDxf.Objects;
using netDxf.Tables;
using netDxf.Units;

namespace GCSAR.GeoTrace.Export;

public sealed class DxfExportOptions
{
    /// <summary>مسار الصورة التي سيشير إليها الرسم (تُنسخ بجانب ملف DXF).</summary>
    public required string ImagePath { get; init; }
    /// <summary>تبهيت الصورة داخل AutoCAD (0–80). القيمة الأصلية للصورة لا تتغير.</summary>
    public short Fade { get; init; } = 25;
    public bool ScaleBar { get; init; } = true;
    public bool NorthArrow { get; init; } = true;
    public bool CoordinateGrid { get; init; } = true;
    public bool ControlPointMarkers { get; init; } = true;
    public IReadOnlyList<ControlPoint>? ControlPoints { get; init; }
    public RcbdLayout? Design { get; init; }
    /// <summary>قالب طبقات العمل؛ null = القالب الافتراضي (ري وتجارب حقلية).</summary>
    public IReadOnlyList<LayerSpec>? Layers { get; init; }
}

/// <summary>
/// يكتب ملف DXF ‏(AutoCAD 2013) جاهزًا للتتبّع: وحدات بالمتر، صورة مقيّسة على طبقة مقفلة،
/// طبقات عمل جاهزة، شريط مقياس، سهم شمال حقيقي، شبكة إحداثيات، ومخطط التجربة إن وُجد.
/// </summary>
public static class DxfExporter
{
    public static void Export(string dxfPath, CalibrationResult cal, DxfExportOptions opt)
    {
        var doc = new DxfDocument(DxfVersion.AutoCad2013);
        doc.DrawingVariables.InsUnits = DrawingUnits.Meters;       // INSUNITS = 6
        doc.RasterVariables.DisplayFrame = false;                   // IMAGEFRAME: إخفاء الإطار
        doc.RasterVariables.Units = ImageUnits.Meters;

        var style = new TextStyle("GT-ARIAL", "arial.ttf");
        doc.TextStyles.Add(style);

        // ---- الطبقات: الصورة (مقفلة) + قالب العمل + طبقات النظام
        var imgLayer = new Layer("00-GE-IMAGE") { Color = new AciColor(7), IsLocked = true, Description = "صورة Google Earth مقيّسة (مقفلة)" };
        doc.Layers.Add(imgLayer);
        var specs = LayerCatalog.Merge(opt.Layers ?? LayerCatalog.Default);
        var layers = new Dictionary<string, Layer>(StringComparer.OrdinalIgnoreCase);
        foreach (var spec in specs)
        {
            var l = new Layer(spec.Name)
            {
                Color = new AciColor(spec.Aci),
                Linetype = ToLinetype(spec.Line),
                Lineweight = ToLineweight(spec.WeightMm),
                Description = spec.Description,
            };
            if (spec.Name.Equals("91-GRID", StringComparison.OrdinalIgnoreCase)) l.Transparency = new Transparency(50);
            doc.Layers.Add(l);
            layers[spec.Name] = l;
        }
        // الطبقة الحالية عند الفتح = أول طبقة في القالب، فيبدأ الرسم عليها مباشرة
        doc.DrawingVariables.CLayer = specs[0].Name;
        doc.DrawingVariables.LwDisplay = true;     // إظهار سماكات الخطوط على الشاشة

        double gw = cal.GroundWidth;
        double textH = RoundTextHeight(gw / 120.0);
        // مقياس أنماط الخطوط: أنماط acad.lin مصممة بوحدات صغيرة (شرطة 0.5)، فتختفي في رسم بالأمتار
        // لموقع امتداده مئات الأمتار. نجعل طول الشرطة نحو 1/300 من عرض الموقع (قابل للتعديل بـ LTSCALE).
        doc.DrawingVariables.LtScale = Math.Max(0.1, NiceNumber.Floor125(gw / 150.0));

        // ---- الصورة: أول كيان في الملف فتُرسم في الخلف (ترتيب الرسم الافتراضي = ترتيب الإنشاء)
        AddImage(doc, imgLayer, cal, opt);

        if (opt.CoordinateGrid) AddGrid(doc, layers["91-GRID"], style, cal, textH);
        if (opt.ScaleBar) AddScaleBar(doc, layers["90-ANNOTATION"], style, cal, textH);
        if (opt.NorthArrow) AddNorthArrow(doc, layers["90-ANNOTATION"], style, cal, textH);
        if (opt.ControlPointMarkers && cal.IsGeoreferenced && opt.ControlPoints is { Count: > 0 })
            AddControlPoints(doc, layers["92-CONTROL-PTS"], style, cal, opt.ControlPoints, textH);
        if (opt.Design is not null)
            AddDesign(doc, layers["20-PLOTS"], layers["21-PLOT-LABELS"], layers["22-BLOCKS"], style, opt.Design);

        // ---- العرض الافتتاحي على امتداد الصورة (وإلا فُتح الرسم عند 0,0 بعيدًا عن إحداثيات UTM)
        var corners = cal.Corners();
        double minX = corners.Min(p => p.X), maxX = corners.Max(p => p.X);
        double minY = corners.Min(p => p.Y), maxY = corners.Max(p => p.Y);
        doc.Viewport.ViewCenter = new Vector2((minX + maxX) / 2, (minY + maxY) / 2);
        doc.Viewport.ViewHeight = (maxY - minY) * 1.1;

        if (!doc.Save(dxfPath)) throw new IOException($"تعذّر حفظ الملف: {dxfPath}");
    }

    private static void AddImage(DxfDocument doc, Layer layer, CalibrationResult cal, DxfExportOptions opt)
    {
        // مسار نسبي (اسم الملف فقط): يبحث AutoCAD عن الصورة في مجلد الرسم، فيبقى المجلد قابلًا للنقل
        string fileName = Path.GetFileName(opt.ImagePath);
        // حماية إضافية: اسم صورة غير لاتيني قد لا يجده AutoCAD (يظهر «??????» و Not Found)
        if (fileName.Any(c => c > 127))
            throw new ArgumentException($"اسم ملف الصورة يجب أن يكون بحروف لاتينية ليجده AutoCAD: {fileName}");
        var def = new ImageDefinition(Path.GetFileNameWithoutExtension(fileName), fileName,
            cal.ImageWidthPx, 72, cal.ImageHeightPx, 72, ImageResolutionUnits.Unitless);

        double gsd = cal.Transform.PixelSize;
        double rot = cal.Transform.RotationDeg * Math.PI / 180.0;
        var ll = cal.Corners()[0];   // الزاوية السفلية اليسرى = نقطة الإدراج في DXF

        var img = new Image(def, new Vector2(ll.X, ll.Y), cal.ImageWidthPx * gsd, cal.ImageHeightPx * gsd)
        {
            Layer = layer,
            Fade = (short)Math.Min(100, Math.Max(0, (int)opt.Fade)),
        };
        // متجها U (اتجاه صفوف البكسل) وV (اتجاه الأعمدة للأعلى) بعد الدوران
        img.Uvector = new Vector2(Math.Cos(rot), Math.Sin(rot));
        img.Vvector = new Vector2(-Math.Sin(rot), Math.Cos(rot));
        doc.Entities.Add(img);
    }

    private static void AddScaleBar(DxfDocument doc, Layer layer, TextStyle style, CalibrationResult cal, double textH)
    {
        var (minX, minY, maxX, _) = Bounds(cal);
        double gw = maxX - minX;
        double len = NiceNumber.Floor125(gw * 0.25);   // ≈ ربع عرض الصورة بقيمة مدوّرة
        double h = len / 20.0;
        double x0 = minX + gw * 0.04, y0 = minY + gw * 0.04 + textH * 2;

        // أربع خانات متناوبة: مصمتة/مفرغة (الشكل القياسي لشريط المقياس)
        for (int i = 0; i < 4; i++)
        {
            double xa = x0 + i * len / 4, xb = xa + len / 4;
            var box = Box(xa, y0, xb, y0 + h);
            box.Layer = layer;
            doc.Entities.Add(box);
            if (i % 2 == 0)
            {
                var hatch = new Hatch(HatchPattern.Solid, new[] { new HatchBoundaryPath(new EntityObject[] { (Polyline2D)box.Clone() }) }, false) { Layer = layer };
                doc.Entities.Add(hatch);
            }
        }
        string Fmt(double v) => v.ToString(v < 10 ? "0.#" : "0", CultureInfo.InvariantCulture);
        foreach (var (pos, val) in new[] { (0.0, 0.0), (0.5, len / 2), (1.0, len) })
            doc.Entities.Add(Label(Fmt(val), x0 + pos * len, y0 - textH * 0.6, textH, TextAlignment.TopCenter, style, layer));
        doc.Entities.Add(Label("m", x0 + len + textH, y0 + h / 2, textH, TextAlignment.MiddleLeft, style, layer));
    }

    /// <summary>
    /// سهم الشمال الحقيقي. في UTM يميل الشمال الحقيقي عن الشمال الشبكي (محور Y) بزاوية التقارب γ
    /// عكس عقارب الساعة عندما تكون النقطة شرق خط الطول المركزي (γ &gt; 0)، فاتجاهه = 90° + γ.
    /// في وضع المقياس فقط نفترض أن الصورة محفوظة والشمال للأعلى (مفتاح N في Google Earth).
    /// </summary>
    private static void AddNorthArrow(DxfDocument doc, Layer layer, TextStyle style, CalibrationResult cal, double textH)
    {
        var (minX, _, maxX, maxY) = Bounds(cal);
        double gw = maxX - minX;
        double L = gw * 0.06;
        var tip = new Vector2(maxX - gw * 0.06, maxY - gw * 0.05);
        double ang = (90.0 + (cal.IsGeoreferenced ? cal.ConvergenceDeg : 0)) * Math.PI / 180.0;
        var dir = new Vector2(Math.Cos(ang), Math.Sin(ang));
        var perp = new Vector2(-dir.Y, dir.X);
        var tail = tip - dir * L;
        var left = tail - perp * (L * 0.28) - dir * (L * 0.12);
        var right = tail + perp * (L * 0.28) - dir * (L * 0.12);

        // نصف مصمت ونصف مفرغ (السهم التقليدي)
        var half = new Polyline2D(new[] { new Polyline2DVertex(tip), new Polyline2DVertex(tail), new Polyline2DVertex(right) }, true) { Layer = layer };
        doc.Entities.Add(half);
        doc.Entities.Add(new Hatch(HatchPattern.Solid, new[] { new HatchBoundaryPath(new EntityObject[] { (Polyline2D)half.Clone() }) }, false) { Layer = layer });
        doc.Entities.Add(new Polyline2D(new[] { new Polyline2DVertex(tip), new Polyline2DVertex(tail), new Polyline2DVertex(left) }, true) { Layer = layer });

        var nPos = tip + dir * (textH * 1.2);
        doc.Entities.Add(Label("N", nPos.X, nPos.Y, textH * 1.6, TextAlignment.BottomCenter, style, layer));
        if (cal.IsGeoreferenced)
        {
            string note = string.Format(CultureInfo.InvariantCulture, "True N, gamma={0:+0.000;-0.000} deg", cal.ConvergenceDeg);
            var nt = tail - dir * (L * 0.35);
            doc.Entities.Add(Label(note, nt.X, nt.Y, textH * 0.6, TextAlignment.TopCenter, style, layer));
        }
    }

    private static void AddGrid(DxfDocument doc, Layer layer, TextStyle style, CalibrationResult cal, double textH)
    {
        var (minX, minY, maxX, maxY) = Bounds(cal);
        double step = NiceNumber.Floor125((maxX - minX) / 5.0);
        string Fmt(double v) => v.ToString("0", CultureInfo.InvariantCulture);
        string px = cal.IsGeoreferenced ? "E " : "X ";
        string py = cal.IsGeoreferenced ? "N " : "Y ";

        for (double x = Math.Ceiling(minX / step) * step; x <= maxX; x += step)
        {
            doc.Entities.Add(new Line(new Vector2(x, minY), new Vector2(x, maxY)) { Layer = layer });
            var t = Label(px + Fmt(x), x + textH * 0.3, minY + textH * 0.3, textH * 0.7, TextAlignment.BottomLeft, style, layer);
            t.Rotation = 90;
            doc.Entities.Add(t);
        }
        for (double y = Math.Ceiling(minY / step) * step; y <= maxY; y += step)
        {
            doc.Entities.Add(new Line(new Vector2(minX, y), new Vector2(maxX, y)) { Layer = layer });
            doc.Entities.Add(Label(py + Fmt(y), minX + textH * 0.3, y + textH * 0.3, textH * 0.7, TextAlignment.BottomLeft, style, layer));
        }
    }

    /// <summary>علامة + لكل نقطة تحكم في موقعها الأرضي المحسوب من إحداثياتها، مع بُعدها عن الموقع الملائم (الباقي).</summary>
    private static void AddControlPoints(DxfDocument doc, Layer layer, TextStyle style, CalibrationResult cal, IReadOnlyList<ControlPoint> cps, double textH)
    {
        double s = textH;
        for (int i = 0; i < cps.Count; i++)
        {
            var w = cal.Transform.Apply(cps[i].Pixel);
            doc.Entities.Add(new Line(new Vector2(w.X - s, w.Y), new Vector2(w.X + s, w.Y)) { Layer = layer });
            doc.Entities.Add(new Line(new Vector2(w.X, w.Y - s), new Vector2(w.X, w.Y + s)) { Layer = layer });
            double r = i < cal.Transform.Residuals.Count ? cal.Transform.Residuals[i] : 0;
            string lbl = cps.Count > 2
                ? string.Format(CultureInfo.InvariantCulture, "{0} (res {1:0.00} m)", Latin(cps[i].Name, $"CP{i + 1}"), r)
                : Latin(cps[i].Name, $"CP{i + 1}");
            doc.Entities.Add(Label(lbl, w.X + s * 1.2, w.Y + s * 0.3, textH * 0.8, TextAlignment.BottomLeft, style, layer));
        }
    }

    private static void AddDesign(DxfDocument doc, Layer plotsL, Layer labelsL, Layer blocksL, TextStyle style, RcbdLayout d)
    {
        double rot = d.Options.RotationDeg;
        double th = RoundTextHeight(Math.Min(d.Options.PlotWidth, d.Options.PlotLength) / 5.0);
        var codes = TreatmentCodes(d.Options.Treatments);

        foreach (var b in d.Blocks)
        {
            doc.Entities.Add(Poly(b.Corners, blocksL));
            // اسم القطاع على يسار القطاع (خارجه)
            var mid = Mid(b.Corners[0], b.Corners[3]);
            double rr = rot * Math.PI / 180;
            var at = new Vector2(mid.X - Math.Cos(rr) * th * 1.5, mid.Y - Math.Sin(rr) * th * 1.5);
            var t = Label($"R{b.Block}", at.X, at.Y, th * 1.3, TextAlignment.MiddleRight, style, blocksL);
            t.Rotation = rot;
            doc.Entities.Add(t);
        }
        foreach (var p in d.Plots)
        {
            doc.Entities.Add(Poly(p.Corners, plotsL));   // مضلع مغلق: المساحة تظهر في Properties مباشرة
            var n = Label(p.Number.ToString(CultureInfo.InvariantCulture), p.Center.X, p.Center.Y, th, TextAlignment.BottomCenter, style, labelsL);
            n.Rotation = rot;
            doc.Entities.Add(n);
            var tr = Label(codes[p.Treatment], p.Center.X, p.Center.Y, th * 0.85, TextAlignment.TopCenter, style, labelsL);
            tr.Rotation = rot;
            // إزاحة بسيطة للأسفل في اتجاه محور القطعة بعد الدوران
            double rr = rot * Math.PI / 180;
            tr.Position = new Vector3(p.Center.X + Math.Sin(rr) * th * 0.3, p.Center.Y - Math.Cos(rr) * th * 0.3, 0);
            doc.Entities.Add(tr);
        }
        // ختم التصميم لإمكانية إعادة إنتاجه
        var e = d.Envelope;
        string stamp = string.Format(CultureInfo.InvariantCulture,
            "RCBD: {0} treatments x {1} reps | plot {2} x {3} m | seed {4}",
            d.Options.Treatments.Count, d.Options.Replicates, d.Options.PlotWidth, d.Options.PlotLength, d.Seed);
        var st = Label(stamp, e[0].X, e[0].Y, th * 0.8, TextAlignment.TopLeft, style, labelsL);
        st.Rotation = rot;
        double r2 = rot * Math.PI / 180;
        st.Position = new Vector3(e[0].X + Math.Sin(r2) * th * 1.2, e[0].Y - Math.Cos(r2) * th * 1.2, 0);
        doc.Entities.Add(st);
    }

    // ---------- أدوات مساعدة

    private static Linetype ToLinetype(LineStyle s) => s switch
    {
        LineStyle.Dashed => Linetype.Dashed,
        LineStyle.DashDot => Linetype.DashDot,
        LineStyle.Center => Linetype.Center,
        LineStyle.Dot => Linetype.Dot,
        _ => Linetype.Continuous,
    };

    /// <summary>أقرب سماكة قياسية في AutoCAD للقيمة المطلوبة بالملم (0 = افتراضية).</summary>
    private static Lineweight ToLineweight(double mm)
    {
        if (mm <= 0) return Lineweight.Default;
        int target = (int)Math.Round(mm * 100);
        return Enum.GetValues(typeof(Lineweight)).Cast<Lineweight>()
            .Where(w => (int)w >= 0)
            .OrderBy(w => Math.Abs((int)w - target))
            .First();
    }

    private static (double minX, double minY, double maxX, double maxY) Bounds(CalibrationResult cal)
    {
        var c = cal.Corners();
        return (c.Min(p => p.X), c.Min(p => p.Y), c.Max(p => p.X), c.Max(p => p.Y));
    }

    private static Polyline2D Box(double x0, double y0, double x1, double y1) =>
        new(new[] { new Polyline2DVertex(x0, y0), new Polyline2DVertex(x1, y0), new Polyline2DVertex(x1, y1), new Polyline2DVertex(x0, y1) }, true);

    private static Polyline2D Poly(Pt[] pts, Layer layer) =>
        new(pts.Select(p => new Polyline2DVertex(p.X, p.Y)), true) { Layer = layer };

    private static Pt Mid(Pt a, Pt b) => new((a.X + b.X) / 2, (a.Y + b.Y) / 2);

    private static Text Label(string s, double x, double y, double h, TextAlignment al, TextStyle style, Layer layer) =>
        new(s, new Vector2(x, y), h, style) { Alignment = al, Layer = layer };

    /// <summary>ارتفاع نص مدوّر (AutoCAD لا يدعم تشكيل الحروف العربية جيدًا في TEXT، لذا التسميات لاتينية).</summary>
    private static double RoundTextHeight(double h)
    {
        if (h <= 0) return 1;
        double e = Math.Pow(10, Math.Floor(Math.Log10(h)));
        return Math.Round(h / e * 2) / 2 * e;
    }

    /// <summary>رمز الرسم لكل معاملة: الاسم نفسه إن كان لاتينيًا، وإلا T1، T2… بترتيب الإدخال.</summary>
    public static Dictionary<string, string> TreatmentCodes(IReadOnlyList<string> treatments) =>
        treatments.Select((t, i) => (t, code: Latin(t, $"T{i + 1}"))).ToDictionary(x => x.t, x => x.code);

    /// <summary>يعيد النص إن كان لاتينيًا، وإلا البديل (تُحفظ الأسماء العربية الكاملة في CSV).</summary>
    private static string Latin(string s, string fallback) =>
        !string.IsNullOrWhiteSpace(s) && s.All(ch => ch < 0x0590) ? s : fallback;
}
