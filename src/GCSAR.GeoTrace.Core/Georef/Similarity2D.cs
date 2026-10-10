using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace GCSAR.GeoTrace.Core.Georef;

/// <summary>نقطة ثنائية الأبعاد (مستقلة عن أي مكتبة رسم).</summary>
public readonly record struct Pt(double X, double Y)
{
    public static Pt operator +(Pt a, Pt b) => new(a.X + b.X, a.Y + b.Y);
    public static Pt operator -(Pt a, Pt b) => new(a.X - b.X, a.Y - b.Y);
    public static Pt operator *(Pt a, double k) => new(a.X * k, a.Y * k);
    public double Length => Math.Sqrt(X * X + Y * Y);
    public static double Distance(Pt a, Pt b) => (a - b).Length;
}

/// <summary>
/// تحويل التشابه (Helmert ثنائي الأبعاد، 4 معاملات): دوران + مقياس موحّد + إزاحة.
/// يربط إحداثيات البكسل في الصورة بإحداثيات الرسم (أمتار).
///
/// اصطلاح البكسل: x يزداد يمينًا و y يزداد للأسفل، والقيم مستمرة (حافة البكسل الأول = 0).
/// لذلك نعكس y قبل التحويل: z = x − i·y، ثم w = a·z + b بالأعداد العقدية،
/// حيث |a| = حجم البكسل الأرضي (م/بكسل) و arg(a) = زاوية الدوران.
///
/// لماذا التشابه وليس affine كاملًا؟ لقطة Google Earth بميل صفر قريبة من الإسقاط
/// العمودي فلا قصّ (shear) فيها ولا اختلاف مقياس بين المحورين؛ والتشابه يحتاج نقطتين فقط
/// ويبقى مستقرًا رقميًا، بينما يتطلب affine ثلاث نقاط غير متسامتة ويضخّم أخطاء النقر.
/// </summary>
public sealed class Similarity2D
{
    private readonly Complex _a, _b;

    private Similarity2D(Complex a, Complex b) { _a = a; _b = b; }

    /// <summary>حجم البكسل الأرضي GSD (م/بكسل).</summary>
    public double PixelSize => _a.Magnitude;

    /// <summary>زاوية دوران محور x للصورة في الرسم (درجات، عكس عقارب الساعة).</summary>
    public double RotationDeg => _a.Phase * 180.0 / Math.PI;

    /// <summary>جذر متوسط مربع البواقي عند ≥3 نقاط (م). عند نقطتين = 0 بالتعريف.</summary>
    public double RmseMeters { get; private init; }

    public IReadOnlyList<double> Residuals { get; private init; } = Array.Empty<double>();

    public Pt Apply(Pt pixel)
    {
        var w = _a * new Complex(pixel.X, -pixel.Y) + _b;
        return new Pt(w.Real, w.Imaginary);
    }

    public Pt Invert(Pt world)
    {
        var z = (new Complex(world.X, world.Y) - _b) / _a;
        return new Pt(z.Real, -z.Imaginary);
    }

    /// <summary>
    /// ملاءمة بالمربعات الصغرى لنقطتين أو أكثر.
    /// الحل المغلق: a = Σ(wᵢ−w̄)·conj(zᵢ−z̄) / Σ|zᵢ−z̄|² ،  b = w̄ − a·z̄
    /// (يصغّر Σ|a·zᵢ + b − wᵢ|²).
    /// </summary>
    public static Similarity2D Fit(IReadOnlyList<Pt> pixels, IReadOnlyList<Pt> world)
    {
        if (pixels.Count != world.Count) throw new ArgumentException("عدد نقاط الصورة لا يساوي عدد نقاط الأرض.");
        if (pixels.Count < 2) throw new ArgumentException("يلزم نقطتان على الأقل.");

        var z = pixels.Select(p => new Complex(p.X, -p.Y)).ToArray();
        var w = world.Select(p => new Complex(p.X, p.Y)).ToArray();
        Complex zm = Mean(z), wm = Mean(w);

        Complex num = Complex.Zero; double den = 0;
        for (int i = 0; i < z.Length; i++)
        {
            Complex dz = z[i] - zm, dw = w[i] - wm;
            num += dw * Complex.Conjugate(dz);
            den += dz.Magnitude * dz.Magnitude;
        }
        if (den < 1e-9) throw new ArgumentException("نقاط الصورة متطابقة؛ اختر نقاطًا متباعدة.");

        Complex a = num / den;
        Complex b = wm - a * zm;

        var res = new double[z.Length];
        double ss = 0;
        for (int i = 0; i < z.Length; i++)
        {
            res[i] = (a * z[i] + b - w[i]).Magnitude;
            ss += res[i] * res[i];
        }
        // درجات الحرية = 2n − 4 ؛ عند n = 2 لا توجد درجات حرية فالـ RMSE = 0
        int dof = 2 * z.Length - 4;
        double rmse = dof > 0 ? Math.Sqrt(ss / dof) : 0;

        return new Similarity2D(a, b) { RmseMeters = rmse, Residuals = res };
    }

    /// <summary>
    /// وضع المقياس فقط (بدون إسناد جغرافي): الشمال للأعلى، والزاوية السفلية اليسرى للصورة
    /// عند نقطة الأصل المحددة. GSD = المسافة الحقيقية ÷ المسافة بالبكسل.
    /// </summary>
    public static Similarity2D FromScale(Pt p1, Pt p2, double realDistanceMeters, int imageHeightPx, Pt origin, double rotationDeg = 0)
    {
        double pixDist = Pt.Distance(p1, p2);
        if (pixDist < 5) throw new ArgumentException("نقطتا المقياس متقاربتان جدًا (أقل من 5 بكسل).");
        if (realDistanceMeters <= 0) throw new ArgumentException("المسافة الحقيقية يجب أن تكون موجبة.");

        double gsd = realDistanceMeters / pixDist;
        Complex a = Complex.FromPolarCoordinates(gsd, rotationDeg * Math.PI / 180.0);
        // الزاوية السفلية اليسرى للصورة: البكسل (0, H) ← z = −i·H ، نريد أن تقع عند origin
        Complex b = new Complex(origin.X, origin.Y) - a * new Complex(0, -imageHeightPx);
        return new Similarity2D(a, b);
    }

    private static Complex Mean(Complex[] v)
    {
        Complex s = Complex.Zero;
        foreach (var c in v) s += c;
        return s / v.Length;
    }
}
