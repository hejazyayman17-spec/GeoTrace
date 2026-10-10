using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using GCSAR.GeoTrace.Core.Design;
using GCSAR.GeoTrace.Core.Georef;

namespace GCSAR.GeoTrace.Export;

/// <summary>
/// كاتب Shapefile (ESRI, 1998) بلا مكتبات خارجية: .shp + .shx + .dbf + .cpg (+ .prj عند الإسناد).
/// يُفتح مباشرة في ArcGIS Pro / ArcMap / QGIS بجدول خصائص (رقم القطعة، القطاع، المعاملة، المساحة…).
///
/// ملاحظات المواصفة:
///  • رأس الملف وترويسات السجلات بترتيب Big-endian، والمحتوى Little-endian.
///  • الأطوال مقيسة بالكلمات (16 بت).
///  • الحلقة الخارجية للمضلع باتجاه عقارب الساعة ومغلقة (أول نقطة = آخر نقطة).
///  • ملف .dbf بصيغة dBase III؛ النصوص العربية بترميز UTF-8 مع ملف .cpg ليقرأها ArcGIS صحيحة.
/// </summary>
public static class ShapefileWriter
{
    public enum ShapeKind { Point = 1, PolyLine = 3, Polygon = 5 }

    public sealed record DbfField(string Name, char Type, byte Length, byte Decimals = 0);

    /// <summary>يكتب مضلعات القطع والقطاعات لمخطط RCBD. يعيد قائمة الملفات المكتوبة.</summary>
    public static List<string> WriteDesign(string folder, string baseName, RcbdLayout d, CalibrationResult cal)
    {
        var made = new List<string>();
        var codes = DxfExporter.TreatmentCodes(d.Options.Treatments);

        var plotFields = new[]
        {
            new DbfField("PLOT", 'N', 6), new DbfField("BLOCK", 'N', 4), new DbfField("POS", 'N', 4),
            new DbfField("TREATMENT", 'C', 100), new DbfField("CODE", 'C', 20),
            new DbfField("AREA_M2", 'N', 14, 2), new DbfField("CENT_X", 'N', 15, 3), new DbfField("CENT_Y", 'N', 15, 3),
            new DbfField("SEED", 'N', 11),
        };
        var plotRows = d.Plots.Select(p => new object[]
        {
            p.Number, p.Block, p.Position, p.Treatment, codes[p.Treatment],
            p.Area, p.Center.X, p.Center.Y, d.Seed,
        }).ToList();
        made.AddRange(Write(Path.Combine(folder, baseName + "_plots"), d.Plots.Select(p => p.Corners).ToList(), plotFields, plotRows, cal));

        var blockFields = new[] { new DbfField("BLOCK", 'N', 4), new DbfField("AREA_M2", 'N', 14, 2) };
        var blockRows = d.Blocks.Select(b => new object[] { b.Block, PolygonArea(b.Corners) }).ToList();
        made.AddRange(Write(Path.Combine(folder, baseName + "_blocks"), d.Blocks.Select(b => b.Corners).ToList(), blockFields, blockRows, cal));
        return made;
    }

    /// <summary>كتابة مجموعة مضلعات بسيطة (حلقة واحدة لكل منها) مع جدول خصائص.</summary>
    public static List<string> Write(string pathNoExt, IReadOnlyList<Pt[]> polygons, IReadOnlyList<DbfField> fields,
        IReadOnlyList<object[]> rows, CalibrationResult? cal)
        => WriteShapes(pathNoExt, ShapeKind.Polygon, polygons, fields, rows,
            cal?.UtmZone is int z ? SidecarFiles.UtmWkt(z) : null);

    /// <summary>
    /// كاتب عام للأنواع الثلاثة: نقطة (1)، خط متعدد (3)، مضلع (5).
    /// المضلعات تُغلق وتُوجَّه مع عقارب الساعة تلقائيًا؛ الخطوط تُكتب كما هي.
    /// prjWkt = نص نظام الإحداثيات، أو null للإحداثيات المحلية.
    /// </summary>
    public static List<string> WriteShapes(string pathNoExt, ShapeKind kind, IReadOnlyList<Pt[]> geoms,
        IReadOnlyList<DbfField> fields, IReadOnlyList<object[]> rows, string? prjWkt)
    {
        if (geoms.Count != rows.Count) throw new ArgumentException("عدد الأشكال لا يساوي عدد سجلات الجدول.");
        if (geoms.Count == 0) throw new ArgumentException("لا توجد أشكال للكتابة.");
        int type = (int)kind;

        var g = kind == ShapeKind.Polygon ? geoms.Select(Ring).ToList() : geoms.ToList();
        var all = g.SelectMany(r => r).ToList();
        double xmin = all.Min(p => p.X), xmax = all.Max(p => p.X);
        double ymin = all.Min(p => p.Y), ymax = all.Max(p => p.Y);

        // طول المحتوى بالكلمات (16 بت): النقطة 20 بايت؛ الخط/المضلع 44 + 4 (Parts) + 16·n
        var contentLengths = g.Select(r => kind == ShapeKind.Point ? 10 : (4 + 32 + 4 + 4 + 4 + r.Length * 16) / 2).ToArray();
        int shpLenWords = 50 + contentLengths.Sum(c => 4 + c);
        int shxLenWords = 50 + g.Count * 4;

        string shp = pathNoExt + ".shp", shx = pathNoExt + ".shx";
        using (var s = new BinaryWriter(File.Create(shp)))
        using (var x = new BinaryWriter(File.Create(shx)))
        {
            WriteHeader(s, type, shpLenWords, xmin, ymin, xmax, ymax);
            WriteHeader(x, type, shxLenWords, xmin, ymin, xmax, ymax);
            int offset = 50;
            for (int i = 0; i < g.Count; i++)
            {
                var r = g[i];
                x.Write(BE(offset)); x.Write(BE(contentLengths[i]));
                s.Write(BE(i + 1)); s.Write(BE(contentLengths[i]));
                s.Write(type);
                if (kind == ShapeKind.Point)
                {
                    s.Write(r[0].X); s.Write(r[0].Y);
                }
                else
                {
                    s.Write(r.Min(p => p.X)); s.Write(r.Min(p => p.Y)); s.Write(r.Max(p => p.X)); s.Write(r.Max(p => p.Y));
                    s.Write(1);            // NumParts
                    s.Write(r.Length);     // NumPoints
                    s.Write(0);            // Parts[0]
                    foreach (var p in r) { s.Write(p.X); s.Write(p.Y); }
                }
                offset += 4 + contentLengths[i];
            }
        }

        string dbf = pathNoExt + ".dbf";
        WriteDbf(dbf, fields, rows);
        string cpg = pathNoExt + ".cpg";
        File.WriteAllText(cpg, "UTF-8", new UTF8Encoding(false));

        var made = new List<string> { shp, shx, dbf, cpg };
        if (prjWkt is not null)
        {
            string prj = pathNoExt + ".prj";
            File.WriteAllText(prj, prjWkt, new UTF8Encoding(false));
            made.Add(prj);
        }
        return made;
    }

    private static Pt[] Ring(Pt[] pts)
    {
        var r = pts.ToList();
        if (PolygonSignedArea(r) > 0) r.Reverse();          // موجبة = عكس عقارب الساعة ← نقلبها
        if (r[0] != r[r.Count - 1]) r.Add(r[0]);
        return r.ToArray();
    }

    private static double PolygonSignedArea(IList<Pt> p)
    {
        double a = 0;
        for (int i = 0; i < p.Count; i++)
        {
            var q = p[(i + 1) % p.Count];
            a += p[i].X * q.Y - q.X * p[i].Y;
        }
        return a / 2;
    }

    private static double PolygonArea(Pt[] p) => Math.Abs(PolygonSignedArea(p));

    private static void WriteHeader(BinaryWriter w, int type, int lengthWords, double xmin, double ymin, double xmax, double ymax)
    {
        w.Write(BE(9994));
        for (int i = 0; i < 5; i++) w.Write(0);
        w.Write(BE(lengthWords));
        w.Write(1000);                 // الإصدار
        w.Write(type);
        w.Write(xmin); w.Write(ymin); w.Write(xmax); w.Write(ymax);
        w.Write(0.0); w.Write(0.0); w.Write(0.0); w.Write(0.0);   // Z و M غير مستخدمة
    }

    /// <summary>تحويل عدد صحيح إلى ترتيب Big-endian (المعالجات الحالية Little-endian).</summary>
    private static int BE(int v) => BitConverter.IsLittleEndian
        ? (int)(((uint)v >> 24) | (((uint)v >> 8) & 0xFF00) | (((uint)v << 8) & 0xFF0000) | ((uint)v << 24))
        : v;

    private static void WriteDbf(string path, IReadOnlyList<DbfField> fields, IReadOnlyList<object[]> rows)
    {
        var enc = new UTF8Encoding(false);
        short headerLen = (short)(32 + 32 * fields.Count + 1);
        short recordLen = (short)(1 + fields.Sum(f => f.Length));
        var today = DateTime.Today;

        using var w = new BinaryWriter(File.Create(path));
        w.Write((byte)0x03);
        w.Write((byte)(today.Year - 1900)); w.Write((byte)today.Month); w.Write((byte)today.Day);
        w.Write(rows.Count);
        w.Write(headerLen);
        w.Write(recordLen);
        w.Write(new byte[20]);

        foreach (var f in fields)
        {
            var name = new byte[11];
            Encoding.ASCII.GetBytes(f.Name.Length > 10 ? f.Name.Substring(0, 10) : f.Name).CopyTo(name, 0);
            w.Write(name);
            w.Write((byte)f.Type);
            w.Write(new byte[4]);
            w.Write(f.Length);
            w.Write(f.Decimals);
            w.Write(new byte[14]);
        }
        w.Write((byte)0x0D);

        foreach (var row in rows)
        {
            w.Write((byte)' ');   // السجل غير محذوف
            for (int i = 0; i < fields.Count; i++)
            {
                var f = fields[i];
                byte[] cell = Enumerable.Repeat((byte)' ', f.Length).ToArray();
                if (f.Type == 'N')
                {
                    string s = Convert.ToDouble(row[i], CultureInfo.InvariantCulture)
                        .ToString("F" + f.Decimals, CultureInfo.InvariantCulture);
                    if (s.Length > f.Length) s = new string('*', f.Length);    // تجاوز السعة (اصطلاح dBase)
                    Encoding.ASCII.GetBytes(s.PadLeft(f.Length)).CopyTo(cell, 0);
                }
                else
                {
                    byte[] b = TruncateUtf8(enc, Convert.ToString(row[i], CultureInfo.InvariantCulture) ?? "", f.Length);
                    b.CopyTo(cell, 0);
                }
                w.Write(cell);
            }
        }
        w.Write((byte)0x1A);
    }

    /// <summary>قصّ النص على حدود حرف كامل كي لا ينكسر حرف عربي (بايتان) في منتصفه.</summary>
    private static byte[] TruncateUtf8(Encoding enc, string s, int maxBytes)
    {
        var b = enc.GetBytes(s);
        if (b.Length <= maxBytes) return b;
        int n = maxBytes;
        while (n > 0 && (b[n] & 0xC0) == 0x80) n--;   // الرجوع إلى بداية حرف
        return b.Take(n).ToArray();
    }
}
