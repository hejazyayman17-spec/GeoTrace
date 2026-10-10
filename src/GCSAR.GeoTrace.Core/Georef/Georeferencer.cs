using System;
using System.Collections.Generic;
using System.Linq;
using GCSAR.GeoTrace.Core.Geodesy;

namespace GCSAR.GeoTrace.Core.Georef;

/// <summary>نقطة تحكم: موضع في الصورة (بكسل) + إحداثيات جغرافية من Google Earth.</summary>
public sealed record ControlPoint(string Name, Pt Pixel, double LatDeg, double LonDeg);

/// <summary>نتيجة المعايرة، سواء بالمقياس فقط أو بالإسناد الجغرافي.</summary>
public sealed class CalibrationResult
{
    public required Similarity2D Transform { get; init; }
    public required int ImageWidthPx { get; init; }
    public required int ImageHeightPx { get; init; }

    /// <summary>منطقة UTM عند الإسناد الجغرافي، وإلا null (إحداثيات محلية).</summary>
    public int? UtmZone { get; init; }

    /// <summary>تقارب الزوال γ عند مركز الصورة (درجات): زاوية الشمال الحقيقي من الشمال الشبكي.</summary>
    public double ConvergenceDeg { get; init; }

    /// <summary>معامل المقياس النقطي لـ UTM عند مركز الصورة.</summary>
    public double ScaleFactor { get; init; } = 1.0;

    public bool IsGeoreferenced => UtmZone.HasValue;
    public double GroundWidth => ImageWidthPx * Transform.PixelSize;
    public double GroundHeight => ImageHeightPx * Transform.PixelSize;

    /// <summary>زوايا الصورة في الرسم: أسفل-يسار، أسفل-يمين، أعلى-يمين، أعلى-يسار.</summary>
    public Pt[] Corners() => new[]
    {
        Transform.Apply(new Pt(0, ImageHeightPx)),
        Transform.Apply(new Pt(ImageWidthPx, ImageHeightPx)),
        Transform.Apply(new Pt(ImageWidthPx, 0)),
        Transform.Apply(new Pt(0, 0)),
    };

    public Pt Center => Transform.Apply(new Pt(ImageWidthPx / 2.0, ImageHeightPx / 2.0));
}

public static class Georeferencer
{
    /// <summary>
    /// إسناد جغرافي إلى WGS84/UTM من نقطتي تحكم أو أكثر داخل سورية.
    /// كل النقاط تُسقط في منطقة واحدة حتى لو عبرت خط حدود المنطقة.
    /// </summary>
    public static CalibrationResult Georeference(IReadOnlyList<ControlPoint> cps, int widthPx, int heightPx, int? forcedZone = null)
    {
        if (cps.Count < 2) throw new ArgumentException("يلزم نقطتا تحكم على الأقل.");
        foreach (var cp in cps) SyriaRegion.EnsureInside(cp.LatDeg, cp.LonDeg, cp.Name);

        int zone = SyriaRegion.ChooseZone(cps.Select(c => (c.LatDeg, c.LonDeg)), forcedZone);
        var world = cps.Select(c => Utm.Forward(c.LatDeg, c.LonDeg, zone)).Select(u => new Pt(u.Easting, u.Northing)).ToList();
        var pixels = cps.Select(c => c.Pixel).ToList();

        // حماية من نقاط متقاربة: الخطأ الزاوي ≈ خطأ النقر ÷ المسافة بين النقطتين
        double minPix = MinPairDistance(pixels);
        if (minPix < 50)
            throw new ArgumentException($"نقاط التحكم متقاربة في الصورة ({minPix:F0} بكسل). باعِد بينها (يُفضّل > نصف عرض الصورة).");

        var tf = Similarity2D.Fit(pixels, world);

        // التقارب ومعامل المقياس عند مركز الصورة
        var center = tf.Apply(new Pt(widthPx / 2.0, heightPx / 2.0));
        var (lat, lon) = Utm.Inverse(new UtmPoint(center.X, center.Y, zone));
        Utm.Forward(lat, lon, zone, out double gamma, out double k);

        return new CalibrationResult
        {
            Transform = tf,
            ImageWidthPx = widthPx,
            ImageHeightPx = heightPx,
            UtmZone = zone,
            ConvergenceDeg = gamma,
            ScaleFactor = k,
        };
    }

    /// <summary>
    /// مقياس فقط: نقطتان على مسافة معروفة (شريط المقياس أو قياس Ruler في Google Earth).
    /// الإحداثيات محلية: الزاوية السفلية اليسرى عند الأصل، والشمال للأعلى.
    /// </summary>
    public static CalibrationResult ScaleOnly(Pt p1, Pt p2, double realDistanceMeters, int widthPx, int heightPx, Pt? origin = null)
    {
        var tf = Similarity2D.FromScale(p1, p2, realDistanceMeters, heightPx, origin ?? new Pt(0, 0));
        return new CalibrationResult { Transform = tf, ImageWidthPx = widthPx, ImageHeightPx = heightPx };
    }

    private static double MinPairDistance(IReadOnlyList<Pt> p)
    {
        double min = double.MaxValue;
        for (int i = 0; i < p.Count; i++)
            for (int j = i + 1; j < p.Count; j++)
                min = Math.Min(min, Pt.Distance(p[i], p[j]));
        return min;
    }
}
