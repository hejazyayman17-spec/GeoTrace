using System.Drawing.Imaging;

namespace GCSAR.GeoTrace.App;

public static class ImageTools
{
    /// <summary>تحميل الصورة دون قفل الملف على القرص (نسخة في الذاكرة).</summary>
    public static Bitmap LoadUnlocked(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var tmp = new Bitmap(fs);
        var bmp = new Bitmap(tmp.Width, tmp.Height, PixelFormat.Format24bppRgb);
        using var g = Graphics.FromImage(bmp);
        g.DrawImage(tmp, 0, 0, tmp.Width, tmp.Height);
        return bmp;
    }

    /// <summary>
    /// نسخة للتتبّع: تدرّج رمادي بأوزان الإضاءة ITU-R BT.601 ‏(0.299R + 0.587G + 0.114B)
    /// ثم تعديل التباين حول المنتصف: c' = k·(c − 0.5) + 0.5 ، وأخيرًا تفتيح خطي نحو الأبيض
    /// بنسبة lighten حتى تبرز خطوط الرسم الملونة فوقها. الأبعاد بالبكسل لا تتغير (شرط لصحة المقياس).
    /// </summary>
    public static Bitmap MakeTracingCopy(Bitmap src, bool grayscale, float contrast, float lighten)
    {
        float k = contrast, l = Math.Clamp(lighten, 0f, 0.9f);
        float off = 0.5f * (1 - k);
        // التفتيح: c'' = (1−l)·c' + l
        float s = 1 - l;
        float[][] m;
        if (grayscale)
        {
            float r = 0.299f * k * s, gg = 0.587f * k * s, b = 0.114f * k * s;
            m = new[]
            {
                new[] { r, r, r, 0f, 0f },
                new[] { gg, gg, gg, 0f, 0f },
                new[] { b, b, b, 0f, 0f },
                new[] { 0f, 0f, 0f, 1f, 0f },
                new[] { off * s + l, off * s + l, off * s + l, 0f, 1f },
            };
        }
        else
        {
            float d = k * s;
            m = new[]
            {
                new[] { d, 0f, 0f, 0f, 0f },
                new[] { 0f, d, 0f, 0f, 0f },
                new[] { 0f, 0f, d, 0f, 0f },
                new[] { 0f, 0f, 0f, 1f, 0f },
                new[] { off * s + l, off * s + l, off * s + l, 0f, 1f },
            };
        }

        var dst = new Bitmap(src.Width, src.Height, PixelFormat.Format24bppRgb);
        using var g = Graphics.FromImage(dst);
        using var ia = new ImageAttributes();
        ia.SetColorMatrix(new ColorMatrix(m));
        g.DrawImage(src, new Rectangle(0, 0, src.Width, src.Height), 0, 0, src.Width, src.Height, GraphicsUnit.Pixel, ia);
        return dst;
    }
}
