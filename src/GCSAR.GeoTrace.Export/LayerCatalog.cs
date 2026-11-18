using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace GCSAR.GeoTrace.Export;

/// <summary>خطوط الرسم المتاحة (معرّفة في netDxf وفي acad.lin).</summary>
public enum LineStyle { Continuous, Dashed, DashDot, Center, Dot }

/// <summary>تعريف طبقة: الاسم، لون ACI، نوع الخط، سماكته بالملم، ووصف عربي يظهر في مدير الطبقات.</summary>
public sealed record LayerSpec(string Name, short Aci, LineStyle Line, double WeightMm, string Description);

/// <summary>
/// قالب طبقات العمل. يُقرأ من ملف layers.csv بجانب البرنامج إن وُجد (يحرّره المستخدم في Excel أو Notepad
/// دون إعادة بناء البرنامج)، وإلا يُستخدم القالب الافتراضي الموجّه لمخططات الري والتجارب الحقلية.
/// السطر الأول في القالب يصبح الطبقة الحالية (CLAYER) عند فتح الرسم.
/// </summary>
public static class LayerCatalog
{
    public const string FileName = "layers.csv";

    /// <summary>طبقات يحتاجها البرنامج نفسه، تُنشأ دائمًا ولو حُذفت من القالب.</summary>
    public static readonly LayerSpec[] SystemLayers =
    {
        new("20-PLOTS",        3,  LineStyle.Continuous, 0.25, "القطع التجريبية"),
        new("21-PLOT-LABELS",  2,  LineStyle.Continuous, 0.00, "أرقام القطع ورموز المعاملات"),
        new("22-BLOCKS",       4,  LineStyle.Continuous, 0.35, "حدود القطاعات (المكررات)"),
        new("90-ANNOTATION",   7,  LineStyle.Continuous, 0.00, "شريط المقياس وسهم الشمال"),
        new("91-GRID",         9,  LineStyle.Continuous, 0.00, "شبكة الإحداثيات"),
        new("92-CONTROL-PTS",  6,  LineStyle.Continuous, 0.00, "نقاط التحكم وبواقيها"),
    };

    /// <summary>القالب الافتراضي: حدود، طرق، شبكة ري كاملة من المصدر حتى المنقطات والرشاشات، صرف، أشجار، منشآت.</summary>
    public static readonly LayerSpec[] Default =
    {
        new("10-FIELD-BOUNDARY",   1,   LineStyle.Continuous, 0.50, "حدود الحقل"),
        new("11-PLOT-AREA",        3,   LineStyle.Dashed,     0.25, "حدود القطعة / المساحة المزروعة"),
        new("30-ROAD-MAIN",        30,  LineStyle.Continuous, 0.50, "طريق رئيسي"),
        new("31-ROAD-FARM",        40,  LineStyle.Dashed,     0.30, "طريق زراعي / فرعي"),
        new("32-PATHS",            8,   LineStyle.Dot,        0.18, "ممرات المشاة والخدمة"),
        new("37-IRR-FITTINGS",     30,  LineStyle.Continuous, 0.25, "القطع: تيهات وأكواع وصلبان ونقاصات"),
        new("38-IRR-HEAD-UNIT",    5,   LineStyle.Continuous, 0.50, "الوحدة الرأسية: فلاتر وتسميد وعداد"),
        new("39-IRR-TANK",         4,   LineStyle.Continuous, 0.50, "خزان التخزين"),
        new("40-IRR-SOURCE",       5,   LineStyle.Continuous, 0.50, "مصدر المياه: بئر أو مضخة"),
        new("41-IRR-MAIN",         5,   LineStyle.Continuous, 0.60, "خط الري الرئيسي"),
        new("42-IRR-SUBMAIN",      150, LineStyle.Continuous, 0.40, "خط ري ثانوي (فرعي رئيسي)"),
        new("43-IRR-MANIFOLD",     4,   LineStyle.Continuous, 0.30, "موزّع / مشعب (Manifold)"),
        new("44-IRR-DRIP",         130, LineStyle.Dashed,     0.13, "خطوط المنقطات (Laterals)"),
        new("45-IRR-SPRINKLER-LN", 170, LineStyle.DashDot,    0.25, "خطوط الرشاشات"),
        new("46-IRR-SPRINKLERS",   6,   LineStyle.Continuous, 0.25, "مواقع الرشاشات ودوائر الرش"),
        new("47-IRR-VALVES",       1,   LineStyle.Continuous, 0.35, "السكورة والعدادات"),
        new("48-IRR-CANAL",        4,   LineStyle.Continuous, 0.50, "قناة ري مكشوفة / سواقي"),
        new("49-DRAINAGE",         34,  LineStyle.Center,     0.30, "مصارف وخطوط الصرف"),
        new("50-TREES",            82,  LineStyle.Continuous, 0.25, "الأشجار"),
        new("51-WINDBREAK",        96,  LineStyle.Continuous, 0.35, "مصدات الرياح والسياجات النباتية"),
        new("60-BUILDINGS",        8,   LineStyle.Continuous, 0.35, "مبانٍ ومنشآت"),
        new("61-FENCE",            252, LineStyle.DashDot,    0.25, "الأسوار"),
        new("70-TEXT",             2,   LineStyle.Continuous, 0.00, "نصوص وملاحظات"),
        new("71-DIMENSIONS",       3,   LineStyle.Continuous, 0.00, "الأبعاد والأطوال"),
    };

    /// <summary>القالب الفعلي: من الملف إن وُجد وكان صالحًا، وإلا الافتراضي. يعيد مصدر القالب للعرض.</summary>
    public static (IReadOnlyList<LayerSpec> Layers, string Source) Load(string folder)
    {
        string path = Path.Combine(folder, FileName);
        if (!File.Exists(path)) return (Default, "القالب الافتراضي");
        var list = Parse(File.ReadAllLines(path, Encoding.UTF8));
        return list.Count > 0 ? (list, path) : (Default, "القالب الافتراضي (الملف فارغ)");
    }

    /// <summary>يكتب القالب الافتراضي إلى ملف قابل للتحرير (UTF-8 مع BOM ليفتحه Excel بالعربية سليمًا).</summary>
    public static string WriteDefault(string folder)
    {
        var sb = new StringBuilder();
        sb.AppendLine("# GCSAR GeoTrace - قالب الطبقات. سطر لكل طبقة. السطر الأول = الطبقة الحالية عند فتح الرسم.");
        sb.AppendLine("# اللون: رقم ACI (1 أحمر، 2 أصفر، 3 أخضر، 4 سماوي، 5 أزرق، 6 بنفسجي، 7 أبيض/أسود، 8 و9 رمادي)");
        sb.AppendLine("# نوع الخط: Continuous | Dashed | DashDot | Center | Dot ، السماكة بالملم (0 = افتراضية)");
        sb.AppendLine("Name,Color,Linetype,Lineweight_mm,Description");
        foreach (var l in Default)
            sb.AppendLine(string.Join(",", l.Name, l.Aci, l.Line, l.WeightMm.ToString("0.00", CultureInfo.InvariantCulture), l.Description));
        string path = Path.Combine(folder, FileName);
        File.WriteAllText(path, sb.ToString(), new UTF8Encoding(true));
        return path;
    }

    /// <summary>
    /// قراءة متسامحة: تقبل الفاصلة أو الفاصلة المنقوطة (Excel في الإعدادات العربية يحفظ بـ ;)،
    /// وتتجاهل الأسطر الفارغة والتعليقات (#) وسطر العناوين، وتصحح القيم غير الصالحة بقيم افتراضية.
    /// </summary>
    public static List<LayerSpec> Parse(IEnumerable<string> lines)
    {
        var result = new List<LayerSpec>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string raw in lines)
        {
            string line = raw.Trim().TrimStart('﻿');
            if (line.Length == 0 || line.StartsWith("#")) continue;
            char sep = line.Contains(';') && !line.Contains(',') ? ';' : ',';
            var f = line.Split(sep).Select(x => x.Trim().Trim('"')).ToArray();
            if (f[0].Equals("Name", StringComparison.OrdinalIgnoreCase)) continue;

            string name = SanitizeName(f[0]);
            if (name.Length == 0 || !seen.Add(name)) continue;

            short aci = f.Length > 1 && short.TryParse(f[1], out var a) && a is >= 1 and <= 255 ? a : (short)7;
            var ls = f.Length > 2 && Enum.TryParse<LineStyle>(f[2], true, out var l) ? l : LineStyle.Continuous;
            double w = f.Length > 3 && double.TryParse(f[3].Replace('٫', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var ww) ? ww : 0;
            string desc = f.Length > 4 ? string.Join(sep.ToString(), f.Skip(4)) : "";
            result.Add(new LayerSpec(name, aci, ls, w, desc));
        }
        return result;
    }

    /// <summary>الطبقات النهائية: القالب ثم طبقات النظام غير الموجودة فيه.</summary>
    public static List<LayerSpec> Merge(IReadOnlyList<LayerSpec> template)
    {
        var all = template.ToList();
        foreach (var s in SystemLayers)
            if (!all.Any(l => l.Name.Equals(s.Name, StringComparison.OrdinalIgnoreCase))) all.Add(s);
        return all;
    }

    /// <summary>أسماء الطبقات في AutoCAD لا تقبل: &lt; &gt; / \ " : ; ? * | , = `</summary>
    private static string SanitizeName(string s)
    {
        const string bad = "<>/\\\":;?*|,=`";
        var sb = new StringBuilder();
        foreach (char c in s) sb.Append(bad.IndexOf(c) >= 0 ? '_' : c);
        return sb.ToString().Trim();
    }
}
