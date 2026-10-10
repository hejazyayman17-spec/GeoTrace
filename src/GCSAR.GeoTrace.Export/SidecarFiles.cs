using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using GCSAR.GeoTrace.Core.Design;
using GCSAR.GeoTrace.Core.Geodesy;
using GCSAR.GeoTrace.Core.Georef;

namespace GCSAR.GeoTrace.Export;

/// <summary>الملفات المرافقة: world file، ملف الإسقاط ‎.prj، جدول القطع CSV، وتقرير المعايرة.</summary>
public static class SidecarFiles
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    /// <summary>
    /// World file (ESRI): ستة أسطر A, D, B, E, C, F حيث
    ///   X = A·col + B·row + C ،  Y = D·col + E·row + F
    /// و(C, F) إحداثيات مركز البكسل العلوي الأيسر (لا حافته)، لذلك نطبّق التحويل على (0.5, 0.5).
    /// </summary>
    public static string WriteWorldFile(string imagePath, CalibrationResult cal)
    {
        string ext = Path.GetExtension(imagePath).ToLowerInvariant() switch
        {
            ".jpg" or ".jpeg" => ".jgw",
            ".png" => ".pgw",
            ".tif" or ".tiff" => ".tfw",
            ".bmp" => ".bpw",
            _ => ".wld",
        };
        string path = Path.ChangeExtension(imagePath, ext);

        var t = cal.Transform;
        var origin = t.Apply(new Pt(0.5, 0.5));
        var dCol = t.Apply(new Pt(1.5, 0.5)) - origin;   // تغيّر (X, Y) لكل عمود
        var dRow = t.Apply(new Pt(0.5, 1.5)) - origin;   // تغيّر (X, Y) لكل صف

        var lines = new[] { dCol.X, dCol.Y, dRow.X, dRow.Y, origin.X, origin.Y }
            .Select(v => v.ToString("0.0000000000", Inv));
        File.WriteAllLines(path, lines);
        return path;
    }

    /// <summary>WKT بصيغة ESRI لنظام WGS 84 / UTM zone xxN (يقرؤه ArcGIS وQGIS وMap 3D).</summary>
    public static string UtmWkt(int zone)
    {
        string cm = Utm.CentralMeridian(zone).ToString("0.0", Inv);
        return
            $"PROJCS[\"WGS_1984_UTM_Zone_{zone}N\",GEOGCS[\"GCS_WGS_1984\",DATUM[\"D_WGS_1984\"," +
            "SPHEROID[\"WGS_1984\",6378137.0,298.257223563]],PRIMEM[\"Greenwich\",0.0],UNIT[\"Degree\",0.0174532925199433]]," +
            "PROJECTION[\"Transverse_Mercator\"],PARAMETER[\"False_Easting\",500000.0],PARAMETER[\"False_Northing\",0.0]," +
            $"PARAMETER[\"Central_Meridian\",{cm}],PARAMETER[\"Scale_Factor\",0.9996],PARAMETER[\"Latitude_Of_Origin\",0.0],UNIT[\"Meter\",1.0]]";
    }

    /// <summary>
    /// يكتب ملف ‎.prj بجانب أي ملف (صورة أو DXF). لملف DXF يجعل ArcGIS يضع طبقات CAD في موقعها
    /// الصحيح بنظام UTM تلقائيًا عند إضافته للخريطة.
    /// </summary>
    public static string? WritePrj(string filePath, CalibrationResult cal)
    {
        if (!cal.UtmZone.HasValue) return null;
        string path = Path.ChangeExtension(filePath, ".prj");
        File.WriteAllText(path, UtmWkt(cal.UtmZone.Value));
        return path;
    }

    /// <summary>جدول القطع (UTF-8 مع BOM ليفتحه Excel بالعربية سليمًا) — يصلح سجلًا حقليًا.</summary>
    public static string WritePlotTable(string csvPath, RcbdLayout d, CalibrationResult cal)
    {
        var codes = DxfExporter.TreatmentCodes(d.Options.Treatments);
        bool utm = cal.IsGeoreferenced;
        var sb = new StringBuilder();
        sb.AppendLine(utm
            ? "Plot,Block,Position,Treatment,Code,Center_E,Center_N,Center_Lat,Center_Lon,Area_m2"
            : "Plot,Block,Position,Treatment,Code,Center_X,Center_Y,Area_m2");
        foreach (var p in d.Plots)
        {
            string row = string.Join(",", p.Number, p.Block, p.Position, Csv(p.Treatment), codes[p.Treatment],
                p.Center.X.ToString("0.00", Inv), p.Center.Y.ToString("0.00", Inv));
            if (utm)
            {
                var (lat, lon) = Utm.Inverse(new UtmPoint(p.Center.X, p.Center.Y, cal.UtmZone!.Value));
                row += "," + lat.ToString("0.0000000", Inv) + "," + lon.ToString("0.0000000", Inv);
            }
            row += "," + p.Area.ToString("0.00", Inv);
            sb.AppendLine(row);
        }
        File.WriteAllText(csvPath, sb.ToString(), new UTF8Encoding(true));
        return csvPath;
    }

    /// <summary>تقرير نصي مختصر بمعاملات المعايرة ومؤشرات الجودة.</summary>
    public static string WriteReport(string path, CalibrationResult cal, string sourceImage, RcbdLayout? d)
    {
        var sb = new StringBuilder();
        sb.AppendLine("GCSAR GeoTrace — تقرير المعايرة");
        sb.AppendLine($"التاريخ: {DateTime.Now:yyyy-MM-dd HH:mm}");
        sb.AppendLine($"الصورة المصدر: {sourceImage}");
        sb.AppendLine($"أبعاد الصورة: {cal.ImageWidthPx} × {cal.ImageHeightPx} بكسل");
        sb.AppendLine(string.Format(Inv, "حجم البكسل الأرضي (GSD): {0:0.0000} م/بكسل", cal.Transform.PixelSize));
        sb.AppendLine(string.Format(Inv, "الامتداد الأرضي: {0:0.00} × {1:0.00} م", cal.GroundWidth, cal.GroundHeight));
        sb.AppendLine(string.Format(Inv, "دوران الصورة: {0:0.000}°", cal.Transform.RotationDeg));
        if (cal.IsGeoreferenced)
        {
            int z = cal.UtmZone!.Value;
            sb.AppendLine($"نظام الإحداثيات: WGS 84 / UTM zone {z}N (EPSG:{32600 + z})");
            sb.AppendLine(SyriaRegion.ZoneNote(z));
            sb.AppendLine(string.Format(Inv, "تقارب الزوال عند المركز γ: {0:+0.0000;-0.0000}°", cal.ConvergenceDeg));
            sb.AppendLine(string.Format(Inv, "معامل مقياس UTM عند المركز k: {0:0.000000} (فرق المسافة الشبكية عن الأرضية {1:+0.00;-0.00} سم لكل 100 م)",
                cal.ScaleFactor, (cal.ScaleFactor - 1) * 10000));
            sb.AppendLine(cal.Transform.Residuals.Count > 2
                ? string.Format(Inv, "RMSE لنقاط التحكم: {0:0.00} م", cal.Transform.RmseMeters)
                : "نقطتا تحكم فقط: لا توجد درجات حرية لتقدير الخطأ (أضف نقطة ثالثة للتحقق).");
        }
        else
        {
            sb.AppendLine("نظام الإحداثيات: محلي (أمتار أرضية)، الزاوية السفلية اليسرى عند الأصل، الشمال للأعلى.");
        }
        if (d is not null)
        {
            sb.AppendLine();
            sb.AppendLine($"تصميم RCBD: {d.Options.Treatments.Count} معاملة × {d.Options.Replicates} مكرر = {d.Plots.Count} قطعة");
            sb.AppendLine(string.Format(Inv, "أبعاد القطعة: {0} × {1} م ، الممرات: {2} م بين القطع، {3} م بين القطاعات",
                d.Options.PlotWidth, d.Options.PlotLength, d.Options.PlotGap, d.Options.BlockGap));
            sb.AppendLine(string.Format(Inv, "أبعاد التجربة الكلية: {0:0.00} × {1:0.00} م", d.TotalWidth, d.TotalLength));
            sb.AppendLine($"بذرة التعشية: {d.Seed} (أدخلها نفسها لإعادة إنتاج التوزيع ذاته)");
        }
        File.WriteAllText(path, sb.ToString(), new UTF8Encoding(true));
        return path;
    }

    private static string Csv(string s) => s.Contains(',') || s.Contains('"') ? "\"" + s.Replace("\"", "\"\"") + "\"" : s;
}
