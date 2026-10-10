using System.Drawing.Drawing2D;
using GCSAR.GeoTrace.Core.Georef;

namespace GCSAR.GeoTrace.App;

/// <summary>طبقة رسم فوق الصورة بإحداثيات البكسل (تُرسم بعد الصورة).</summary>
public sealed class OverlayShape
{
    public required Pt[] Points { get; init; }
    public bool Closed { get; init; }
    public Color Color { get; init; } = Color.Yellow;
    public float Width { get; init; } = 2f;
    public string? Label { get; init; }
    public bool IsMarker { get; init; }
}

/// <summary>
/// عارض صورة بتكبير حول المؤشر (عجلة الفأرة) وسحب بالزر الأيمن أو الأوسط.
/// النقر الأيسر يُطلق PointPicked بإحداثيات بكسل مستمرة (حافة البكسل الأول = 0)
/// بدقة دون البكسل عند التكبير، وهذا يقلل خطأ تحديد طرفي المقياس.
/// </summary>
public sealed class ImageCanvas : Control
{
    private Bitmap? _image;
    private float _zoom = 1f;
    private PointF _offset;              // موضع الزاوية العلوية اليسرى للصورة على الشاشة
    private Point _dragStart;
    private PointF _offsetStart;
    private bool _dragging;

    public event EventHandler<Pt>? PointPicked;
    public event EventHandler<Pt?>? MouseImageMove;

    public List<OverlayShape> Overlays { get; } = new();
    public bool PickMode { get; set; }

    public ImageCanvas()
    {
        DoubleBuffered = true;
        // مهم: لا نعكس الرسم في الواجهة العربية؛ الصورة تبقى كما هي
        RightToLeft = RightToLeft.No;
        BackColor = Color.FromArgb(40, 40, 44);
        SetStyle(ControlStyles.ResizeRedraw | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.Selectable, true);
    }

    public Bitmap? Image
    {
        get => _image;
        set { _image = value; FitToWindow(); }
    }

    public void FitToWindow()
    {
        if (_image is null || Width < 10 || Height < 10) { Invalidate(); return; }
        _zoom = Math.Min((float)Width / _image.Width, (float)Height / _image.Height) * 0.96f;
        _offset = new PointF((Width - _image.Width * _zoom) / 2, (Height - _image.Height * _zoom) / 2);
        Invalidate();
    }

    public Pt ScreenToImage(PointF s) => new((s.X - _offset.X) / _zoom, (s.Y - _offset.Y) / _zoom);
    public PointF ImageToScreen(Pt p) => new((float)(p.X * _zoom + _offset.X), (float)(p.Y * _zoom + _offset.Y));

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        if (_image is null) return;
        var before = ScreenToImage(e.Location);
        float factor = e.Delta > 0 ? 1.25f : 0.8f;
        _zoom = Math.Clamp(_zoom * factor, 0.02f, 40f);
        // إبقاء النقطة تحت المؤشر ثابتة أثناء التكبير
        _offset = new PointF((float)(e.X - before.X * _zoom), (float)(e.Y - before.Y * _zoom));
        Invalidate();
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        Focus();
        if (e.Button is MouseButtons.Right or MouseButtons.Middle)
        {
            _dragging = true; _dragStart = e.Location; _offsetStart = _offset;
            Cursor = Cursors.SizeAll;
        }
        else if (e.Button == MouseButtons.Left && _image is not null && PickMode)
        {
            var p = ScreenToImage(e.Location);
            if (p.X >= 0 && p.Y >= 0 && p.X <= _image.Width && p.Y <= _image.Height)
                PointPicked?.Invoke(this, p);
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (_dragging)
        {
            _offset = new PointF(_offsetStart.X + e.X - _dragStart.X, _offsetStart.Y + e.Y - _dragStart.Y);
            Invalidate();
        }
        if (_image is not null)
        {
            var p = ScreenToImage(e.Location);
            bool inside = p.X >= 0 && p.Y >= 0 && p.X <= _image.Width && p.Y <= _image.Height;
            MouseImageMove?.Invoke(this, inside ? p : null);
        }
        Cursor = _dragging ? Cursors.SizeAll : PickMode ? Cursors.Cross : Cursors.Default;
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        _dragging = false;
        Cursor = PickMode ? Cursors.Cross : Cursors.Default;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(BackColor);
        if (_image is null)
        {
            TextRenderer.DrawText(g, "افتح صورة من Google Earth (ملف ← فتح)", Font, ClientRectangle, Color.Gainsboro,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.RightToLeft);
            return;
        }
        // عند التكبير الكبير نعرض البكسلات حادة لتسهيل النقر الدقيق
        g.InterpolationMode = _zoom > 2 ? InterpolationMode.NearestNeighbor : InterpolationMode.HighQualityBilinear;
        g.PixelOffsetMode = PixelOffsetMode.Half;
        g.DrawImage(_image, _offset.X, _offset.Y, _image.Width * _zoom, _image.Height * _zoom);

        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.Default;
        using var font = new Font("Segoe UI", 9f, FontStyle.Bold);
        foreach (var o in Overlays)
        {
            var pts = o.Points.Select(ImageToScreen).ToArray();
            using var pen = new Pen(o.Color, o.Width);
            if (o.IsMarker)
            {
                foreach (var p in pts)
                {
                    g.DrawLine(pen, p.X - 9, p.Y, p.X + 9, p.Y);
                    g.DrawLine(pen, p.X, p.Y - 9, p.X, p.Y + 9);
                    g.DrawEllipse(pen, p.X - 5, p.Y - 5, 10, 10);
                }
            }
            else if (pts.Length >= 2)
            {
                if (o.Closed) g.DrawPolygon(pen, pts); else g.DrawLines(pen, pts);
            }
            if (!string.IsNullOrEmpty(o.Label) && pts.Length > 0)
            {
                var at = new PointF(pts.Average(p => p.X) + 10, pts.Average(p => p.Y) - 20);
                var size = g.MeasureString(o.Label, font);
                using var bg = new SolidBrush(Color.FromArgb(170, 0, 0, 0));
                g.FillRectangle(bg, at.X - 2, at.Y - 1, size.Width + 4, size.Height + 2);
                using var br = new SolidBrush(o.Color);
                g.DrawString(o.Label, font, br, at);
            }
        }
    }
}
