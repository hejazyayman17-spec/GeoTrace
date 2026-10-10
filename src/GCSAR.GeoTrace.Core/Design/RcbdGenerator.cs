using System;
using System.Collections.Generic;
using System.Linq;
using GCSAR.GeoTrace.Core.Georef;

namespace GCSAR.GeoTrace.Core.Design;

/// <summary>نقطة ارتكاز التجربة: النقطة التي ينقرها المستخدم ويدور حولها المخطط.</summary>
public enum LayoutAnchor
{
    /// <summary>الزاوية السفلية اليسرى (قبل الدوران): تطابق التخطيط الحقلي من وتد مرجعي على حافة الحقل.</summary>
    LowerLeft,
    /// <summary>مركز التجربة: لوضعها وسط مساحة متجانسة.</summary>
    Center,
}

/// <summary>مدخلات تصميم القطاعات العشوائية الكاملة (RCBD).</summary>
public sealed class RcbdOptions
{
    /// <summary>رموز المعاملات (يُفضّل رموز لاتينية قصيرة مثل T1 أو N0؛ الأسماء الكاملة تُحفظ في جدول CSV).</summary>
    public required IReadOnlyList<string> Treatments { get; init; }
    public required int Replicates { get; init; }

    /// <summary>عرض القطعة على امتداد القطاع (م).</summary>
    public required double PlotWidth { get; init; }
    /// <summary>طول القطعة عموديًا على القطاع (م).</summary>
    public required double PlotLength { get; init; }
    /// <summary>ممر بين القطع داخل القطاع (م).</summary>
    public double PlotGap { get; init; } = 0.5;
    /// <summary>ممر بين القطاعات (م).</summary>
    public double BlockGap { get; init; } = 1.0;

    /// <summary>موضع نقطة الارتكاز في إحداثيات الرسم.</summary>
    public Pt Origin { get; init; }
    /// <summary>هل Origin هي الزاوية السفلية اليسرى أم مركز التجربة.</summary>
    public LayoutAnchor Anchor { get; init; } = LayoutAnchor.LowerLeft;
    /// <summary>دوران التجربة (درجات عكس عقارب الساعة من محور الشرق) لمحاذاة حدود الحقل.</summary>
    public double RotationDeg { get; init; }

    /// <summary>بذرة التعشية؛ إن تُركت فارغة تُولَّد وتُسجَّل لإمكانية إعادة إنتاج المخطط.</summary>
    public int? Seed { get; init; }
    /// <summary>ترقيم ثعباني: يعكس اتجاه الترقيم في القطاعات الزوجية لتسهيل المشي في الحقل.</summary>
    public bool Serpentine { get; init; }
}

public sealed record Plot(int Number, int Block, int Position, string Treatment, Pt[] Corners, Pt Center, double Area);

public sealed record BlockOutline(int Block, Pt[] Corners);

public sealed class RcbdLayout
{
    public required IReadOnlyList<Plot> Plots { get; init; }
    public required IReadOnlyList<BlockOutline> Blocks { get; init; }
    public required Pt[] Envelope { get; init; }
    public required int Seed { get; init; }
    public required double TotalWidth { get; init; }
    public required double TotalLength { get; init; }
    public required RcbdOptions Options { get; init; }
}

/// <summary>
/// مولّد مخطط RCBD: كل قطاع يحوي كل معاملة مرة واحدة بترتيب عشوائي مستقل
/// (تبديل Fisher–Yates لكل قطاع)، وهو شرط صحة التصميم إحصائيًا.
/// القطاعات مرصوصة عموديًا على اتجاه القطع، وتُوجَّه عادةً عمودية على اتجاه التدرّج
/// المتوقع في الحقل (الميل، الخصوبة، اتجاه الري) لتحقيق التجانس داخل القطاع.
/// </summary>
public static class RcbdGenerator
{
    public static RcbdLayout Generate(RcbdOptions o)
    {
        Validate(o);
        int t = o.Treatments.Count;
        int seed = o.Seed ?? Environment.TickCount & 0x7FFFFFFF;
        var rng = new Random(seed);   // System.Random مع بذرة ثابتة حتمي ضمن إصدار .NET نفسه

        double totalW = t * o.PlotWidth + (t - 1) * o.PlotGap;
        double totalL = o.Replicates * o.PlotLength + (o.Replicates - 1) * o.BlockGap;

        double rad = o.RotationDeg * Math.PI / 180.0;
        double c = Math.Cos(rad), s = Math.Sin(rad);
        // إزاحة محلية بحيث تقع نقطة الارتكاز عند Origin؛ الدوران يتم حولها في الحالتين
        double sx = o.Anchor == LayoutAnchor.Center ? totalW / 2 : 0;
        double sy = o.Anchor == LayoutAnchor.Center ? totalL / 2 : 0;
        Pt ToWorld(double lx, double ly)
        {
            lx -= sx; ly -= sy;
            return new(o.Origin.X + lx * c - ly * s, o.Origin.Y + lx * s + ly * c);
        }
        Pt[] Rect(double x0, double y0, double w, double h) =>
            new[] { ToWorld(x0, y0), ToWorld(x0 + w, y0), ToWorld(x0 + w, y0 + h), ToWorld(x0, y0 + h) };

        var plots = new List<Plot>(t * o.Replicates);
        var blocks = new List<BlockOutline>(o.Replicates);

        for (int b = 1; b <= o.Replicates; b++)
        {
            // القطاع 1 في الأسفل (الأقرب للأصل)
            double y0 = (b - 1) * (o.PlotLength + o.BlockGap);
            blocks.Add(new BlockOutline(b, Rect(0, y0, totalW, o.PlotLength)));

            var order = o.Treatments.ToArray();
            Shuffle(order, rng);

            for (int p = 0; p < t; p++)
            {
                double x0 = p * (o.PlotWidth + o.PlotGap);
                // الموقع المرقّم: من اليسار، أو من اليمين في القطاعات الزوجية عند الترقيم الثعباني
                int position = (o.Serpentine && b % 2 == 0) ? t - p : p + 1;
                int number = b * 100 + position;
                var corners = Rect(x0, y0, o.PlotWidth, o.PlotLength);
                plots.Add(new Plot(number, b, position, order[p], corners,
                    ToWorld(x0 + o.PlotWidth / 2, y0 + o.PlotLength / 2), o.PlotWidth * o.PlotLength));
            }
        }

        return new RcbdLayout
        {
            Plots = plots.OrderBy(p => p.Number).ToList(),
            Blocks = blocks,
            Envelope = Rect(0, 0, totalW, totalL),
            Seed = seed,
            TotalWidth = totalW,
            TotalLength = totalL,
            Options = o,
        };
    }

    private static void Shuffle<T>(T[] a, Random rng)
    {
        for (int i = a.Length - 1; i > 0; i--)
        {
            int j = rng.Next(i + 1);
            (a[i], a[j]) = (a[j], a[i]);
        }
    }

    private static void Validate(RcbdOptions o)
    {
        if (o.Treatments.Count < 2) throw new ArgumentException("يلزم معاملتان على الأقل.");
        if (o.Treatments.Count > 99) throw new ArgumentException("الحد الأقصى 99 معاملة (لنظام الترقيم 101، 102…).");
        if (o.Treatments.Distinct().Count() != o.Treatments.Count) throw new ArgumentException("رموز المعاملات مكررة.");
        if (o.Replicates < 2 || o.Replicates > 50) throw new ArgumentException("عدد المكررات بين 2 و50.");
        if (o.PlotWidth <= 0 || o.PlotLength <= 0) throw new ArgumentException("أبعاد القطعة يجب أن تكون موجبة.");
        if (o.PlotGap < 0 || o.BlockGap < 0) throw new ArgumentException("الممرات لا تكون سالبة.");
    }
}
