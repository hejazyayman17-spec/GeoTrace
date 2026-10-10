using System;
using System.Collections.Generic;
using System.Linq;

namespace GCSAR.GeoTrace.Core.Geodesy;

/// <summary>
/// تقييد النطاق الجغرافي بسورية واختيار منطقة UTM المناسبة.
/// تمتد سورية تقريبًا بين خطي العرض 32.31° و37.32° شمالًا، وخطي الطول 35.72° و42.38° شرقًا،
/// فتقع على ثلاث مناطق UTM:
///   36N (30°–36°ش): شريط ساحلي ضيق غرب خط 36° (طرطوس، جبلة، اللاذقية، كسب)
///   37N (36°–42°ش): معظم مساحة البلاد
///   38N (42°–48°ش): أقصى الشمال الشرقي فقط (المالكية وعين ديوار)
/// </summary>
public static class SyriaRegion
{
    // صندوق محيط بهامش صغير (≈ 5 كم) حول الحدود الوطنية
    public const double MinLat = 32.25, MaxLat = 37.40;
    public const double MinLon = 35.65, MaxLon = 42.45;

    public static readonly int[] AllowedZones = { 36, 37, 38 };

    /// <summary>التحقق من وقوع النقطة ضمن الصندوق المحيط بسورية.</summary>
    /// <remarks>
    /// الصندوق يشمل أطرافًا من دول الجوار، فالفحص يمنع الأخطاء الجسيمة
    /// (تبديل العرض بالطول، إشارة سالبة، نقطة من بلد آخر) ولا يحل محل مراجعة الموقع.
    /// </remarks>
    public static bool Contains(double latDeg, double lonDeg)
        => latDeg >= MinLat && latDeg <= MaxLat && lonDeg >= MinLon && lonDeg <= MaxLon;

    public static void EnsureInside(double latDeg, double lonDeg, string label)
    {
        if (Contains(latDeg, lonDeg)) return;

        string hint = "";
        // تلميح لحالة شائعة: تبديل خط العرض بخط الطول
        if (Contains(lonDeg, latDeg))
            hint = " يبدو أن خط العرض وخط الطول مُبدَّلان.";
        throw new ArgumentOutOfRangeException(label,
            $"النقطة «{label}» ({latDeg:F6}°, {lonDeg:F6}°) خارج نطاق سورية " +
            $"(العرض {MinLat}–{MaxLat}°ش، الطول {MinLon}–{MaxLon}°ش).{hint}");
    }

    /// <summary>
    /// منطقة واحدة لكل النقاط (شرط أساسي: لا يجوز خلط منطقتين في رسم واحد).
    /// تُحدَّد من خط طول مركز النقاط، ويمكن للمستخدم فرض منطقة أخرى من 36 إلى 38.
    /// </summary>
    public static int ChooseZone(IEnumerable<(double Lat, double Lon)> points, int? forcedZone = null)
    {
        if (forcedZone.HasValue)
        {
            if (!AllowedZones.Contains(forcedZone.Value))
                throw new ArgumentOutOfRangeException(nameof(forcedZone), "مناطق UTM المسموحة لسورية: 36 أو 37 أو 38.");
            return forcedZone.Value;
        }
        var list = points.ToList();
        if (list.Count == 0) return 37;
        double meanLon = list.Average(p => p.Lon);
        return Math.Min(38, Math.Max(36, Utm.ZoneOf(meanLon)));
    }

    public static string ZoneNote(int zone) => zone switch
    {
        36 => "المنطقة 36N: الشريط الساحلي غرب خط الطول 36°.",
        37 => "المنطقة 37N: تغطي معظم سورية.",
        38 => "المنطقة 38N: أقصى الشمال الشرقي فقط.",
        _ => ""
    };
}
