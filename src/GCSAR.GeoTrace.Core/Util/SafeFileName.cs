using System.Collections.Generic;
using System.Text;

namespace GCSAR.GeoTrace.Core.Util;

/// <summary>
/// أسماء ملفات لاتينية للمخرجات. السبب: AutoCAD يقرأ مسار الصورة داخل DXF بصفحة ترميز النظام
/// في بعض الإصدارات، فيتحول الاسم العربي إلى «??????» وتظهر الصورة «Not Found».
/// وكذلك ArcMap وبعض أدوات Shapefile القديمة لا تتعامل جيدًا مع أسماء الملفات غير اللاتينية.
/// الحل: نقحرة الاسم العربي إلى حروف لاتينية (سرغايا ← Srghaya) بدل حذفه.
/// </summary>
public static class SafeFileName
{
    private static readonly Dictionary<char, string> Map = new()
    {
        ['ا'] = "a", ['أ'] = "a", ['إ'] = "i", ['آ'] = "a", ['ء'] = "", ['ؤ'] = "o", ['ئ'] = "e",
        ['ب'] = "b", ['ت'] = "t", ['ث'] = "th", ['ج'] = "j", ['ح'] = "h", ['خ'] = "kh",
        ['د'] = "d", ['ذ'] = "th", ['ر'] = "r", ['ز'] = "z", ['س'] = "s", ['ش'] = "sh",
        ['ص'] = "s", ['ض'] = "d", ['ط'] = "t", ['ظ'] = "z", ['ع'] = "a", ['غ'] = "gh",
        ['ف'] = "f", ['ق'] = "q", ['ك'] = "k", ['ل'] = "l", ['م'] = "m", ['ن'] = "n",
        ['ه'] = "h", ['ة'] = "a", ['و'] = "w", ['ي'] = "y", ['ى'] = "a",
        ['٠'] = "0", ['١'] = "1", ['٢'] = "2", ['٣'] = "3", ['٤'] = "4",
        ['٥'] = "5", ['٦'] = "6", ['٧'] = "7", ['٨'] = "8", ['٩'] = "9",
        [' '] = "_", ['-'] = "-", ['_'] = "_", ['.'] = "_",
    };

    /// <summary>يعيد اسمًا من حروف لاتينية وأرقام و _ و - فقط؛ وإن فرغ يعيد البديل.</summary>
    public static string Ascii(string name, string fallback = "site")
    {
        var sb = new StringBuilder();
        foreach (char c in name)
        {
            if (c is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9') sb.Append(c);
            else if (Map.TryGetValue(c, out var t)) sb.Append(t);
            // الحركات والتطويل وغيرها تُهمل
        }
        string s = sb.ToString();
        while (s.Contains("__")) s = s.Replace("__", "_");
        s = s.Trim('_', '-');
        if (s.Length == 0) return fallback;
        return char.ToUpperInvariant(s[0]) + s.Substring(1);
    }
}
