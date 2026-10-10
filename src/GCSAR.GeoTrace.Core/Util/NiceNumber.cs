using System;

namespace GCSAR.GeoTrace.Core.Util;

public static class NiceNumber
{
    /// <summary>أقرب قيمة «مدوّرة» من السلسلة 1، 2، 5 × 10ⁿ لا تتجاوز القيمة المعطاة (لشريط المقياس والشبكة).</summary>
    public static double Floor125(double value)
    {
        if (value <= 0) return 1;
        double exp = Math.Floor(Math.Log10(value));
        double f = value / Math.Pow(10, exp);
        double nice = f >= 5 ? 5 : f >= 2 ? 2 : 1;
        return nice * Math.Pow(10, exp);
    }
}
