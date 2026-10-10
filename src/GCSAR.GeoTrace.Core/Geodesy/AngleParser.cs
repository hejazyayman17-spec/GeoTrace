using System;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace GCSAR.GeoTrace.Core.Geodesy;

/// <summary>
/// قراءة الزوايا بالصيغ التي يعرضها Google Earth:
///   عشري:            35.136761  أو  35.136761°
///   درجات ودقائق:     35°08.2057'
///   درجات/دقائق/ثوانٍ: 35°08'12.34"N  أو  35 8 12.34
/// يقبل الأرقام العربية-الهندية (٠١٢…) والفاصلة العشرية العربية (٫).
/// </summary>
public static class AngleParser
{
    public static double Parse(string input)
    {
        if (!TryParse(input, out double v))
            throw new FormatException($"تعذّرت قراءة الزاوية: «{input}»");
        return v;
    }

    public static bool TryParse(string? input, out double degrees)
    {
        degrees = double.NaN;
        if (string.IsNullOrWhiteSpace(input)) return false;

        string s = Normalize(input);
        int sign = 1;
        if (Regex.IsMatch(s, "[SW]")) sign = -1;           // جنوب أو غرب
        if (s.TrimStart().StartsWith("-")) sign = -1;

        // استخراج الأعداد بالترتيب: درجات، دقائق، ثوانٍ
        var nums = NumberRx.Matches(s).Cast<Match>().Select(m => double.Parse(m.Value, CultureInfo.InvariantCulture)).ToArray();
        if (nums.Length is 0 or > 3) return false;

        double d = Math.Abs(nums[0]);
        double m = nums.Length > 1 ? nums[1] : 0;
        double sec = nums.Length > 2 ? nums[2] : 0;
        if (m < 0 || m >= 60 || sec < 0 || sec >= 60) return false;

        degrees = sign * (d + m / 60.0 + sec / 3600.0);
        return true;
    }

    /// <summary>صيغة عرض موحدة بالدرجات/الدقائق/الثواني.</summary>
    public static string ToDms(double deg, bool isLat)
    {
        char hemi = isLat ? (deg >= 0 ? 'N' : 'S') : (deg >= 0 ? 'E' : 'W');
        double a = Math.Abs(deg);
        int d = (int)a;
        double mFull = (a - d) * 60;
        int m = (int)mFull;
        double s = (mFull - m) * 60;
        return string.Format(CultureInfo.InvariantCulture, "{0}°{1:00}'{2:00.00}\"{3}", d, m, s, hemi);
    }

    private static string Normalize(string input)
    {
        var sb = new StringBuilder(input.Length);
        foreach (char c in input.Trim().ToUpperInvariant())
        {
            if (c >= '٠' && c <= '٩') sb.Append((char)('0' + (c - '٠')));       // أرقام عربية-هندية
            else if (c >= '۰' && c <= '۹') sb.Append((char)('0' + (c - '۰')));  // أرقام فارسية
            else if (c == '٫' || c == ',') sb.Append('.');                                  // فاصلة عشرية
            else sb.Append(c);
        }
        return sb.ToString();
    }

    private static readonly Regex NumberRx = new(@"\d+(\.\d+)?", RegexOptions.Compiled);
}
