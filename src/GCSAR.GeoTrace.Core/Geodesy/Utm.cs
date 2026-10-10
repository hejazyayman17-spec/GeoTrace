using System;

namespace GCSAR.GeoTrace.Core.Geodesy;

/// <summary>إحداثيات UTM (نصف الكرة الشمالي فقط لأن سورية بكاملها شمال خط الاستواء).</summary>
public readonly record struct UtmPoint(double Easting, double Northing, int Zone)
{
    /// <summary>رمز EPSG لنظام WGS84 / UTM للمنطقة الشمالية: 326xx.</summary>
    public int Epsg => 32600 + Zone;
    public override string ToString() => $"E={Easting:F2}  N={Northing:F2}  (UTM {Zone}N)";
}

/// <summary>
/// إسقاط ميركاتور المستعرض (UTM) على المجسم WGS84 بمتسلسلة Krüger حتى الرتبة n⁴
/// (Karney 2011, J. Geodesy 85:475–485). دقة المتسلسلة أفضل من 0.1 مم ضمن المنطقة،
/// أي أنها مهملة تمامًا أمام دقة صور Google Earth (متر أو أكثر).
/// </summary>
public static class Utm
{
    // ثوابت WGS84
    public const double A = 6378137.0;                 // نصف المحور الكبير (م)
    public const double F = 1.0 / 298.257223563;       // التسطّح
    public const double K0 = 0.9996;                   // معامل المقياس على خط الطول المركزي
    public const double FalseEasting = 500000.0;       // الشرقيات الوهمية (م)

    private static readonly double N = F / (2 - F);    // التسطّح الثالث n
    private static readonly double RectA;              // نصف قطر الدائرة المقوّمة Â
    private static readonly double E;                  // اللامركزية الأولى e
    private static readonly double[] Alpha = new double[5];
    private static readonly double[] Beta = new double[5];
    private static readonly double[] Delta = new double[5];

    static Utm()
    {
        double n = N, n2 = n * n, n3 = n2 * n, n4 = n3 * n;
        RectA = A / (1 + n) * (1 + n2 / 4 + n4 / 64);
        E = Math.Sqrt(F * (2 - F));

        // معاملات التحويل الأمامي (من خط العرض المطابق إلى الإسقاط)
        Alpha[1] = n / 2 - 2 * n2 / 3 + 5 * n3 / 16 + 41 * n4 / 180;
        Alpha[2] = 13 * n2 / 48 - 3 * n3 / 5 + 557 * n4 / 1440;
        Alpha[3] = 61 * n3 / 240 - 103 * n4 / 140;
        Alpha[4] = 49561 * n4 / 161280;
        // معاملات التحويل العكسي
        Beta[1] = n / 2 - 2 * n2 / 3 + 37 * n3 / 96 - n4 / 360;
        Beta[2] = n2 / 48 + n3 / 15 - 437 * n4 / 1440;
        Beta[3] = 17 * n3 / 480 - 37 * n4 / 840;
        Beta[4] = 4397 * n4 / 161280;
        // من خط العرض المطابق χ إلى الجيوديسي φ
        Delta[1] = 2 * n - 2 * n2 / 3 - 2 * n3 + 116 * n4 / 45;
        Delta[2] = 7 * n2 / 3 - 8 * n3 / 5 - 227 * n4 / 45;
        Delta[3] = 56 * n3 / 15 - 136 * n4 / 35;
        Delta[4] = 4279 * n4 / 630;
    }

    /// <summary>رقم المنطقة القياسي من خط الطول: zone = floor((λ+180)/6)+1.</summary>
    public static int ZoneOf(double lonDeg) => (int)Math.Floor((lonDeg + 180.0) / 6.0) + 1;

    /// <summary>خط الطول المركزي للمنطقة: λ0 = 6·zone − 183.</summary>
    public static double CentralMeridian(int zone) => 6.0 * zone - 183.0;

    /// <summary>تحويل (φ, λ) بالدرجات إلى UTM في منطقة محددة (يجوز فرض منطقة مجاورة).</summary>
    public static UtmPoint Forward(double latDeg, double lonDeg, int zone)
        => Forward(latDeg, lonDeg, zone, out _, out _);

    /// <param name="convergenceDeg">تقارب الزوال γ: الزاوية من الشمال الشبكي إلى الشمال الحقيقي، موجبة شرق الزوال المركزي.</param>
    /// <param name="scale">معامل المقياس النقطي k (طول شبكي ÷ طول جيوديسي).</param>
    public static UtmPoint Forward(double latDeg, double lonDeg, int zone, out double convergenceDeg, out double scale)
    {
        double phi = Deg2Rad(latDeg);
        double lam = Deg2Rad(lonDeg - CentralMeridian(zone));

        // خط العرض المطابق عبر t = tan χ
        double sinPhi = Math.Sin(phi);
        double t = Math.Sinh(Atanh(sinPhi) - E * Atanh(E * sinPhi));
        double cosLam = Math.Cos(lam);
        double xiP = Math.Atan2(t, cosLam);                              // ξ'
        double etaP = Atanh(Math.Sin(lam) / Math.Sqrt(1 + t * t));      // η'

        double xi = xiP, eta = etaP, sigma = 1, tau = 0;
        for (int j = 1; j <= 4; j++)
        {
            double a2j = 2 * j;
            xi += Alpha[j] * Math.Sin(a2j * xiP) * Math.Cosh(a2j * etaP);
            eta += Alpha[j] * Math.Cos(a2j * xiP) * Math.Sinh(a2j * etaP);
            sigma += a2j * Alpha[j] * Math.Cos(a2j * xiP) * Math.Cosh(a2j * etaP);
            tau += a2j * Alpha[j] * Math.Sin(a2j * xiP) * Math.Sinh(a2j * etaP);
        }

        double easting = FalseEasting + K0 * RectA * eta;
        double northing = K0 * RectA * xi;                               // الشمالي: لا شماليات وهمية

        // التقارب ومعامل المقياس (Karney 2011، المعادلتان 13 و14)
        double tanLam = Math.Tan(lam);
        double sq = Math.Sqrt(1 + t * t);
        double gamma = Math.Atan2(tau * sq + sigma * t * tanLam, sigma * sq - tau * t * tanLam);
        convergenceDeg = Rad2Deg(gamma);
        double tanPhi = Math.Tan(phi);
        scale = K0 * RectA / A * Math.Sqrt((1 + Math.Pow((1 - N) / (1 + N) * tanPhi, 2)) * (sigma * sigma + tau * tau) / (t * t + cosLam * cosLam));

        return new UtmPoint(easting, northing, zone);
    }

    /// <summary>التحويل العكسي من UTM (شمالي) إلى (φ, λ) بالدرجات.</summary>
    public static (double LatDeg, double LonDeg) Inverse(UtmPoint p)
    {
        double xi = p.Northing / (K0 * RectA);
        double eta = (p.Easting - FalseEasting) / (K0 * RectA);

        double xiP = xi, etaP = eta;
        for (int j = 1; j <= 4; j++)
        {
            double a2j = 2 * j;
            xiP -= Beta[j] * Math.Sin(a2j * xi) * Math.Cosh(a2j * eta);
            etaP -= Beta[j] * Math.Cos(a2j * xi) * Math.Sinh(a2j * eta);
        }

        double chi = Math.Asin(Math.Sin(xiP) / Math.Cosh(etaP));
        double phi = chi;
        for (int j = 1; j <= 4; j++) phi += Delta[j] * Math.Sin(2 * j * chi);
        double lam = Math.Atan2(Math.Sinh(etaP), Math.Cos(xiP));

        return (Rad2Deg(phi), CentralMeridian(p.Zone) + Rad2Deg(lam));
    }

    private static double Atanh(double x) => 0.5 * Math.Log((1 + x) / (1 - x));
    internal static double Deg2Rad(double d) => d * Math.PI / 180.0;
    internal static double Rad2Deg(double r) => r * 180.0 / Math.PI;
}
