using System.Diagnostics;
using System.Globalization;
using GCSAR.GeoTrace.Core.Design;
using GCSAR.GeoTrace.Core.Geodesy;
using GCSAR.GeoTrace.Core.Georef;
using GCSAR.GeoTrace.Export;

namespace GCSAR.GeoTrace.App;

/// <summary>
/// الواجهة الرئيسية. المنطق الحسابي كله في GeoTrace.Core (مُختبر مستقلًا)،
/// والنموذج هنا يجمع المدخلات ويعرضها فقط.
/// </summary>
public sealed class MainForm : Form
{
    private enum PickMode { None, ScaleP1, ScaleP2, ControlPoint, DesignOrigin, RotP1, RotP2 }

    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    // الحالة
    private string? _imagePath;
    private Bitmap? _bitmap;
    private PickMode _mode;
    private Pt? _scaleP1, _scaleP2, _rotP1;
    private Pt? _designOriginPx;
    private CalibrationResult? _cal;
    private RcbdLayout? _design;

    // عناصر الواجهة
    private readonly ImageCanvas _canvas = new() { Dock = DockStyle.Fill };
    private readonly ToolStripStatusLabel _statusPx = new() { Spring = false };
    private readonly ToolStripStatusLabel _statusWorld = new() { Spring = true, TextAlign = ContentAlignment.MiddleLeft };
    private readonly ToolStripStatusLabel _statusMode = new();

    private readonly RadioButton _rbScale = new() { Text = "مقياس فقط (إحداثيات محلية)", Checked = true, AutoSize = true };
    private readonly RadioButton _rbGeo = new() { Text = "إسناد جغرافي UTM (سورية)", AutoSize = true };
    private readonly Label _lblScalePx = new() { AutoSize = true, Text = "المسافة بالبكسل: —" };
    private readonly NumericUpDown _numScaleM = Num(1, 100000, 100, 2);
    private readonly DataGridView _gridCp = new();
    private readonly ComboBox _cmbZone = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 140 };
    private readonly TextBox _txtResult = new() { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Height = 170, Dock = DockStyle.Top };

    private readonly CheckBox _chkGray = new() { Text = "نسخة رمادية للتتبّع", Checked = true, AutoSize = true };
    private readonly NumericUpDown _numContrast = Num(0.5m, 2m, 1.1m, 2);
    private readonly NumericUpDown _numLighten = Num(0, 0.8m, 0.15m, 2);
    private readonly NumericUpDown _numFade = Num(0, 80, 20, 0);

    private readonly CheckBox _chkDesign = new() { Text = "إضافة مخطط تجربة RCBD", AutoSize = true };
    private readonly TextBox _txtTreat = new() { Multiline = true, Height = 110, ScrollBars = ScrollBars.Vertical, Text = "N0\r\nN60\r\nN120\r\nN180" };
    private readonly NumericUpDown _numReps = Num(2, 50, 4, 0);
    private readonly NumericUpDown _numPlotW = Num(0.1m, 1000, 3, 2);
    private readonly NumericUpDown _numPlotL = Num(0.1m, 1000, 5, 2);
    private readonly NumericUpDown _numPlotGap = Num(0, 100, 0.5m, 2);
    private readonly NumericUpDown _numBlockGap = Num(0, 100, 1, 2);
    private readonly NumericUpDown _numRot = Num(-180, 180, 0, 2);
    private readonly TextBox _txtSeed = new() { Width = 110, PlaceholderText = "عشوائي" };
    private readonly CheckBox _chkSerp = new() { Text = "ترقيم ثعباني", AutoSize = true };
    private readonly ComboBox _cmbAnchor = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 170 };
    private Button? _btnAnchor;
    private readonly Label _lblDesign = new() { AutoSize = true, MaximumSize = new Size(330, 0) };

    private readonly CheckBox _chkScaleBar = new() { Text = "شريط مقياس", Checked = true, AutoSize = true };
    private readonly CheckBox _chkNorth = new() { Text = "سهم الشمال الحقيقي", Checked = true, AutoSize = true };
    private readonly CheckBox _chkGrid = new() { Text = "شبكة إحداثيات", Checked = true, AutoSize = true };
    private readonly CheckBox _chkCpMarks = new() { Text = "علامات نقاط التحكم", Checked = true, AutoSize = true };
    private readonly CheckBox _chkWorld = new() { Text = "World file + ‎.prj", Checked = true, AutoSize = true };
    private readonly CheckBox _chkGis = new() { Text = "ملفات ArcGIS / QGIS (Shapefile + ‎.prj)", Checked = true, AutoSize = true };
    private readonly Label _lblLayers = new() { AutoSize = true, MaximumSize = new Size(330, 0) };

    public MainForm()
    {
        Text = "GCSAR GeoTrace — صورة Google Earth بالمقياس الحقيقي إلى AutoCAD";
        RightToLeft = RightToLeft.Yes;   // محاذاة النصوص عربية؛ دون عكس تخطيط النافذة كي لا تنعكس الصورة
        Font = new Font("Segoe UI", 9.5f);
        Size = new Size(1400, 900);
        StartPosition = FormStartPosition.CenterScreen;
        MinimumSize = new Size(1000, 650);

        var status = new StatusStrip { RightToLeft = RightToLeft.No };
        status.Items.AddRange(new ToolStripItem[] { _statusMode, _statusPx, _statusWorld });
        // ترتيب الإضافة يحدد ترتيب الالتصاق: عنصر Fill أولًا ثم الحواف
        Controls.Add(_canvas);
        Controls.Add(BuildSidePanel());
        Controls.Add(status);
        Controls.Add(BuildMenu());

        _canvas.PointPicked += OnPointPicked;
        _canvas.MouseImageMove += OnMouseImageMove;
        SetMode(PickMode.None);
    }

    // ======================= بناء الواجهة

    private MenuStrip BuildMenu()
    {
        var ms = new MenuStrip();
        var file = new ToolStripMenuItem("ملف");
        file.DropDownItems.Add("فتح صورة…", null, (_, _) => OpenImage());
        file.DropDownItems.Add("تصدير إلى AutoCAD…", null, (_, _) => Export());
        file.DropDownItems.Add("تحويل رسم DXF إلى ArcGIS…", null, (_, _) => ConvertDxfToGis());
        file.DropDownItems.Add(new ToolStripSeparator());
        file.DropDownItems.Add("خروج", null, (_, _) => Close());
        var view = new ToolStripMenuItem("عرض");
        view.DropDownItems.Add("ملاءمة الصورة للنافذة", null, (_, _) => _canvas.FitToWindow());
        var help = new ToolStripMenuItem("مساعدة");
        help.DropDownItems.Add("خطوات التحضير في Google Earth", null, (_, _) => ShowGeHelp());
        ms.Items.AddRange(new ToolStripItem[] { file, view, help });
        MainMenuStrip = ms;
        return ms;
    }

    private TabControl BuildSidePanel()
    {
        var tabs = new TabControl { Dock = DockStyle.Right, Width = 380, RightToLeftLayout = true, Multiline = true };
        tabs.TabPages.Add(CalibrationTab());
        tabs.TabPages.Add(ImageTab());
        tabs.TabPages.Add(DesignTab());
        tabs.TabPages.Add(OutputTab());
        tabs.TabPages.Add(AboutTab());
        return tabs;
    }

    private TabPage CalibrationTab()
    {
        var page = new TabPage("1. المعايرة");
        var f = Flow();

        f.Controls.Add(_rbScale);
        f.Controls.Add(Hint("انقر طرفي شريط المقياس، أو الأدق: طرفي مسافة طويلة قستها بأداة Ruler في Google Earth."));
        f.Controls.Add(MakeButton("حدد نقطتي المسافة المعروفة", () => { _rbScale.Checked = true; _scaleP1 = _scaleP2 = null; SetMode(PickMode.ScaleP1); }));
        f.Controls.Add(_lblScalePx);
        f.Controls.Add(Row("المسافة الحقيقية (م):", _numScaleM));

        f.Controls.Add(Separator());
        f.Controls.Add(_rbGeo);
        f.Controls.Add(Hint("نقطتان على الأقل، متباعدتان قدر الإمكان (زاويتان متقابلتان). أضف نقطة ثالثة ليُحسب الخطأ RMSE. " +
                            "انقر الموقع في الصورة ثم اكتب إحداثياته كما تظهر في Google Earth (عشري أو درجات/دقائق/ثوانٍ)."));
        BuildCpGrid();
        f.Controls.Add(_gridCp);
        var row = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.RightToLeft, WrapContents = false };
        row.Controls.Add(MakeButton("أضف نقطة بالنقر", () => { _rbGeo.Checked = true; SetMode(PickMode.ControlPoint); }, 150));
        row.Controls.Add(MakeButton("احذف المحدد", () => { foreach (DataGridViewRow r in _gridCp.SelectedRows) if (!r.IsNewRow) _gridCp.Rows.Remove(r); RefreshOverlays(); }, 110));
        f.Controls.Add(row);
        _cmbZone.Items.AddRange(new object[] { "تلقائي", "36N", "37N", "38N" });
        _cmbZone.SelectedIndex = 0;
        f.Controls.Add(Row("منطقة UTM:", _cmbZone));

        f.Controls.Add(Separator());
        f.Controls.Add(MakeButton("احسب المعايرة", Calibrate, 330));
        f.Controls.Add(_txtResult);
        _txtResult.Width = 330;
        _txtResult.RightToLeft = RightToLeft.Yes;
        page.Controls.Add(f);
        return page;
    }

    private void BuildCpGrid()
    {
        _gridCp.Width = 330; _gridCp.Height = 150;
        _gridCp.RightToLeft = RightToLeft.No;   // الإحداثيات تُقرأ يسارًا-يمينًا
        _gridCp.AllowUserToAddRows = false;
        _gridCp.RowHeadersVisible = false;
        _gridCp.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        _gridCp.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
        _gridCp.Columns.Add("Name", "Name");
        _gridCp.Columns.Add("Px", "X px");
        _gridCp.Columns.Add("Py", "Y px");
        _gridCp.Columns.Add("Lat", "Lat (N)");
        _gridCp.Columns.Add("Lon", "Lon (E)");
        _gridCp.Columns["Name"]!.FillWeight = 45;
        _gridCp.Columns["Px"]!.FillWeight = 55;
        _gridCp.Columns["Py"]!.FillWeight = 55;
        _gridCp.CellEndEdit += (_, _) => RefreshOverlays();
    }

    private TabPage ImageTab()
    {
        var page = new TabPage("2. الصورة");
        var f = Flow();
        f.Controls.Add(Hint("تُحفظ نسخة معالجة بجانب ملف DXF بالأبعاد نفسها بالبكسل؛ الأصل لا يُعدَّل."));
        f.Controls.Add(_chkGray);
        f.Controls.Add(Row("التباين (1 = بدون):", _numContrast));
        f.Controls.Add(Row("التفتيح (0–0.8):", _numLighten));
        f.Controls.Add(Separator());
        f.Controls.Add(Hint("التبهيت داخل AutoCAD (Fade) قابل للتعديل لاحقًا بالأمر IMAGEADJUST."));
        f.Controls.Add(Row("Fade في AutoCAD (0–80):", _numFade));
        page.Controls.Add(f);
        return page;
    }

    private TabPage DesignTab()
    {
        var page = new TabPage("3. التصميم التجريبي");
        var f = Flow();
        f.Controls.Add(_chkDesign);
        f.Controls.Add(Hint("المعاملات: سطر لكل معاملة. الرموز اللاتينية القصيرة (N0، T1) تظهر في الرسم؛ " +
                            "الأسماء العربية تُستبدل في الرسم بـ T1، T2… وتبقى كاملة في جدول CSV."));
        _txtTreat.Width = 330;
        f.Controls.Add(_txtTreat);
        f.Controls.Add(Row("عدد المكررات (القطاعات):", _numReps));
        f.Controls.Add(Row("عرض القطعة على امتداد القطاع (م):", _numPlotW));
        f.Controls.Add(Row("طول القطعة (م):", _numPlotL));
        f.Controls.Add(Row("ممر بين القطع (م):", _numPlotGap));
        f.Controls.Add(Row("ممر بين القطاعات (م):", _numBlockGap));
        f.Controls.Add(Row("الدوران (° عكس عقارب الساعة):", _numRot));
        f.Controls.Add(MakeButton("قِس الدوران بنقرتين على حد الحقل", () => { _rotP1 = null; SetMode(PickMode.RotP1); }, 330));
        _cmbAnchor.Items.AddRange(new object[] { "الزاوية السفلية اليسرى", "مركز التجربة" });
        _cmbAnchor.SelectedIndex = 0;
        f.Controls.Add(Row("نقطة الارتكاز:", _cmbAnchor));
        _btnAnchor = MakeButton(AnchorPickText(), () => SetMode(PickMode.DesignOrigin), 330);
        f.Controls.Add(_btnAnchor);
        f.Controls.Add(Hint("الزاوية: تبدأ من وتد مرجعي على حافة الحقل. المركز: لوضع التجربة وسط مساحة متجانسة. " +
                            "الدوران يتم حول نقطة الارتكاز. إن لم تُحدَّد تُستخدم نقطة مركز الصورة."));
        f.Controls.Add(Row("بذرة التعشية:", _txtSeed));
        f.Controls.Add(_chkSerp);
        f.Controls.Add(MakeButton("توليد / إعادة التوزيع العشوائي", () => { _txtSeed.Text = ""; _chkDesign.Checked = true; UpdateDesign(); }, 330));
        f.Controls.Add(_lblDesign);

        foreach (Control c in new Control[] { _numReps, _numPlotW, _numPlotL, _numPlotGap, _numBlockGap, _numRot })
            ((NumericUpDown)c).ValueChanged += (_, _) => UpdateDesign(keepSeed: true);
        _chkSerp.CheckedChanged += (_, _) => UpdateDesign(keepSeed: true);
        _cmbAnchor.SelectedIndexChanged += (_, _) =>
        {
            if (_btnAnchor is not null) _btnAnchor.Text = AnchorPickText();
            UpdateDesign(keepSeed: true);
        };
        _chkDesign.CheckedChanged += (_, _) => UpdateDesign(keepSeed: true);
        _txtTreat.Leave += (_, _) => UpdateDesign(keepSeed: true);
        page.Controls.Add(f);
        return page;
    }

    private TabPage OutputTab()
    {
        var page = new TabPage("4. التصدير");
        var f = Flow();
        f.Controls.Add(Hint("يُنشأ مجلد فيه: ملف DXF + الصورة المعالجة + الملفات المرافقة. " +
                            "انقل المجلد كاملًا عند النسخ؛ الرسم يشير إلى الصورة بمسار نسبي."));
        f.Controls.Add(_chkScaleBar);
        f.Controls.Add(_chkNorth);
        f.Controls.Add(_chkGrid);
        f.Controls.Add(_chkCpMarks);
        f.Controls.Add(_chkWorld);
        f.Controls.Add(_chkGis);
        f.Controls.Add(Hint("عند الإسناد الجغرافي: الصورة تُفتح في ArcGIS في موقعها مباشرة، وملف DXF يُضاف كطبقات CAD بنظامه الصحيح، " +
                            "ومخطط التجربة يُصدَّر كطبقتي Shapefile (القطع والقطاعات) بجدول خصائص كامل."));
        f.Controls.Add(Separator());
        f.Controls.Add(new Label { Text = "طبقات الرسم الجاهزة", AutoSize = true, Font = new Font(Font, FontStyle.Bold) });
        f.Controls.Add(Hint("تُنشأ مع الصورة بألوانها وأنواع خطوطها وسماكاتها: حدود الحقل، الطرق، شبكة الري " +
                            "(رئيسي، ثانوي، موزّع، منقطات، رشاشات، محابس)، الصرف، الأشجار… " +
                            "وأول طبقة في القالب تكون الطبقة الحالية عند فتح الرسم. يمكنك إضافة طبقاتك أو تعديلها في ملف القالب."));
        f.Controls.Add(_lblLayers);
        var lrow = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.RightToLeft, WrapContents = false };
        lrow.Controls.Add(MakeButton("تحرير قالب الطبقات", EditLayerTemplate, 160));
        lrow.Controls.Add(MakeButton("استعادة الافتراضي", ResetLayerTemplate, 160));
        f.Controls.Add(lrow);
        f.Controls.Add(Separator());
        f.Controls.Add(new Label { Text = "بعد الانتهاء من الرسم في AutoCAD", AutoSize = true, Font = new Font(Font, FontStyle.Bold) });
        f.Controls.Add(Hint("احفظ الرسم بصيغة DXF (‏SAVEAS ← DXF) بجانب ملف ‎.prj، ثم حوّله هنا: كل طبقة تصبح Shapefile مستقلًا " +
                            "بأطوال الخطوط ومساحات المضلعات وأعداد العناصر (رشاشات، أشجار، محابس)، جاهزًا لـ ArcGIS وQGIS."));
        f.Controls.Add(MakeButton("تحويل رسم DXF إلى ArcGIS…", ConvertDxfToGis, 330));
        UpdateLayerLabel();
        f.Controls.Add(Separator());
        f.Controls.Add(MakeButton("تصدير إلى AutoCAD…", Export, 330));
        page.Controls.Add(f);
        return page;
    }

    private TabPage AboutTab()
    {
        var page = new TabPage("عن البرنامج");
        var f = Flow();
        string ver = typeof(MainForm).Assembly.GetName().Version?.ToString(3) ?? "0.1.0";

        f.Controls.Add(new Label { Text = "GCSAR GeoTrace", AutoSize = true, Font = new Font("Segoe UI", 16f, FontStyle.Bold), ForeColor = Color.FromArgb(30, 90, 50), RightToLeft = RightToLeft.No });
        f.Controls.Add(new Label { Text = "من صورة Google Earth إلى مخطط هندسي بالمقياس الحقيقي", AutoSize = true, MaximumSize = new Size(330, 0), Font = new Font(Font, FontStyle.Bold) });
        f.Controls.Add(new Label { Text = $"الإصدار {ver}", AutoSize = true, ForeColor = Color.DimGray });
        f.Controls.Add(Separator());

        string[] features =
        {
            "معايرة الصورة بالمقياس الحقيقي من مسافة معروفة، أو إسنادها جغرافيًا بنظام WGS 84 / UTM (المناطق 36N و37N و38N) ضمن نطاق سورية، مع تقدير الخطأ (RMSE) لنقاط التحكم.",
            "تصدير رسم AutoCAD (DXF) جاهز: الوحدات بالمتر، الصورة على طبقة مقفلة، شريط مقياس، سهم الشمال الحقيقي، وشبكة إحداثيات.",
            "طبقات عمل جاهزة لمخططات الري: حدود الحقل، الطرق، الخط الرئيسي والثانوي، المنقطات، الرشاشات، المحابس، الصرف… مع قالب قابل للتخصيص.",
            "توليد مخطط تجربة بتصميم القطاعات العشوائية الكاملة (RCBD) بترقيم قياسي وتعشية قابلة لإعادة الإنتاج.",
            "تصدير إلى ArcGIS وQGIS: صورة مسندة، وطبقات Shapefile بجدول خصائص، وجدول قطع لسجل الحقل.",
            "تحويل الرسم المكتمل في AutoCAD إلى طبقات ArcGIS بزر واحد: Shapefile لكل طبقة بالأطوال والمساحات والأعداد.",
        };
        foreach (var t in features)
            f.Controls.Add(new Label { Text = "◂ " + t, AutoSize = true, MaximumSize = new Size(330, 0), Margin = new Padding(0, 3, 0, 3) });

        f.Controls.Add(Separator());
        f.Controls.Add(new Label { Text = "إعداد وتطوير", AutoSize = true, ForeColor = Color.DimGray });
        f.Controls.Add(new Label { Text = "د. أيمن حجازي", AutoSize = true, Font = new Font("Segoe UI", 13f, FontStyle.Bold) });
        f.Controls.Add(new Label { Text = "الهيئة العامة للبحوث العلمية الزراعية – إدارة بحوث الموارد الطبيعية", AutoSize = true, MaximumSize = new Size(330, 0) });
        f.Controls.Add(new Label { Text = "٢٠٢٦", AutoSize = true, Font = new Font(Font, FontStyle.Bold) });
        f.Controls.Add(Separator());
        f.Controls.Add(Hint("يستخدم البرنامج مكتبة netDxf (رخصة MIT، Daniel Carvajal) لكتابة ملفات DXF."));
        page.Controls.Add(f);
        return page;
    }

    // ======================= التفاعل

    private void OpenImage()
    {
        using var dlg = new OpenFileDialog
        {
            Title = "اختر صورة محفوظة من Google Earth",
            Filter = "صور|*.jpg;*.jpeg;*.png;*.tif;*.tiff;*.bmp|كل الملفات|*.*",
        };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        try
        {
            _bitmap?.Dispose();
            _bitmap = ImageTools.LoadUnlocked(dlg.FileName);
            _imagePath = dlg.FileName;
            _canvas.Image = _bitmap;
            _scaleP1 = _scaleP2 = _rotP1 = _designOriginPx = null;
            _cal = null; _design = null;
            _gridCp.Rows.Clear();
            _txtResult.Text = $"الصورة: {Path.GetFileName(_imagePath)}\r\nالأبعاد: {_bitmap.Width} × {_bitmap.Height} بكسل";
            RefreshOverlays();
        }
        catch (Exception ex) { Error("تعذّر فتح الصورة", ex); }
    }

    private void OnPointPicked(object? sender, Pt p)
    {
        switch (_mode)
        {
            case PickMode.ScaleP1:
                _scaleP1 = p; _scaleP2 = null; SetMode(PickMode.ScaleP2); break;
            case PickMode.ScaleP2:
                _scaleP2 = p; SetMode(PickMode.None);
                _lblScalePx.Text = string.Format(Inv, "المسافة بالبكسل: {0:0.0}", Pt.Distance(_scaleP1!.Value, p));
                break;
            case PickMode.ControlPoint:
                AddControlPointRow(p); SetMode(PickMode.None); break;
            case PickMode.DesignOrigin:
                _designOriginPx = p; SetMode(PickMode.None); _chkDesign.Checked = true; UpdateDesign(keepSeed: true); break;
            case PickMode.RotP1:
                _rotP1 = p; SetMode(PickMode.RotP2); break;
            case PickMode.RotP2:
                SetMode(PickMode.None);
                if (_cal is null) { Warn("احسب المعايرة أولًا ليُقاس الدوران بإحداثيات الأرض."); break; }
                var a = _cal.Transform.Apply(_rotP1!.Value);
                var b = _cal.Transform.Apply(p);
                double ang = Math.Atan2(b.Y - a.Y, b.X - a.X) * 180 / Math.PI;
                // اختيار الاتجاه الأقرب للأفقي (−90…90) كي لا تنقلب التسميات
                if (ang > 90) ang -= 180; else if (ang < -90) ang += 180;
                _numRot.Value = (decimal)Math.Round(ang, 2);
                break;
        }
        RefreshOverlays();
    }

    private void AddControlPointRow(Pt p)
    {
        int i = _gridCp.Rows.Add($"P{_gridCp.Rows.Count + 1}", p.X.ToString("0.0", Inv), p.Y.ToString("0.0", Inv), "", "");
        _gridCp.CurrentCell = _gridCp.Rows[i].Cells["Lat"];
        _gridCp.BeginEdit(true);
    }

    private void OnMouseImageMove(object? sender, Pt? p)
    {
        if (p is null) { _statusPx.Text = ""; _statusWorld.Text = ""; return; }
        _statusPx.Text = string.Format(Inv, "px {0:0.0}, {1:0.0}", p.Value.X, p.Value.Y);
        if (_cal is null) { _statusWorld.Text = ""; return; }
        var w = _cal.Transform.Apply(p.Value);
        if (_cal.UtmZone is int z)
        {
            var (lat, lon) = Utm.Inverse(new UtmPoint(w.X, w.Y, z));
            _statusWorld.Text = string.Format(Inv, "E {0:0.00}  N {1:0.00}  (UTM {2}N)   |   {3:0.000000}°N  {4:0.000000}°E", w.X, w.Y, z, lat, lon);
        }
        else _statusWorld.Text = string.Format(Inv, "X {0:0.00} م   Y {1:0.00} م", w.X, w.Y);
    }

    private void SetMode(PickMode m)
    {
        _mode = m;
        _canvas.PickMode = m != PickMode.None;
        _statusMode.Text = m switch
        {
            PickMode.ScaleP1 => "◀ انقر النقطة الأولى للمسافة المعروفة (كبّر بالعجلة للدقة)",
            PickMode.ScaleP2 => "◀ انقر النقطة الثانية",
            PickMode.ControlPoint => "◀ انقر موقع نقطة التحكم في الصورة",
            PickMode.DesignOrigin => "◀ " + AnchorPickText().Replace("حدد", "انقر"),
            PickMode.RotP1 => "◀ انقر نقطة أولى على حد الحقل",
            PickMode.RotP2 => "◀ انقر نقطة ثانية على الحد نفسه",
            _ => "جاهز — العجلة: تكبير، الزر الأيمن: سحب",
        };
    }

    // ======================= الحساب

    private void Calibrate()
    {
        if (_bitmap is null) { Warn("افتح صورة أولًا."); return; }
        try
        {
            if (_rbScale.Checked)
            {
                if (_scaleP1 is null || _scaleP2 is null) { Warn("حدد نقطتي المسافة المعروفة أولًا."); return; }
                _cal = Georeferencer.ScaleOnly(_scaleP1.Value, _scaleP2.Value, (double)_numScaleM.Value, _bitmap.Width, _bitmap.Height);
            }
            else
            {
                var cps = ReadControlPoints();
                int? zone = _cmbZone.SelectedIndex switch { 1 => 36, 2 => 37, 3 => 38, _ => null };
                _cal = Georeferencer.Georeference(cps, _bitmap.Width, _bitmap.Height, zone);
                // عرض الباقي لكل نقطة في الجدول
                for (int i = 0; i < cps.Count && i < _cal.Transform.Residuals.Count; i++)
                    _gridCp.Rows[i].Cells["Name"].ToolTipText = string.Format(Inv, "الباقي {0:0.00} م", _cal.Transform.Residuals[i]);
            }
            _txtResult.Text = Summary(_cal);
            UpdateDesign(keepSeed: true);
        }
        catch (Exception ex) when (ex is ArgumentException or FormatException)
        {
            _cal = null;
            Warn(ex.Message);
        }
        RefreshOverlays();
    }

    private List<ControlPoint> ReadControlPoints()
    {
        var list = new List<ControlPoint>();
        foreach (DataGridViewRow r in _gridCp.Rows)
        {
            string name = Convert.ToString(r.Cells["Name"].Value) ?? $"P{r.Index + 1}";
            double px = double.Parse(Convert.ToString(r.Cells["Px"].Value) ?? "", Inv);
            double py = double.Parse(Convert.ToString(r.Cells["Py"].Value) ?? "", Inv);
            if (!AngleParser.TryParse(Convert.ToString(r.Cells["Lat"].Value), out double lat))
                throw new FormatException($"خط العرض غير صالح في النقطة {name}.");
            if (!AngleParser.TryParse(Convert.ToString(r.Cells["Lon"].Value), out double lon))
                throw new FormatException($"خط الطول غير صالح في النقطة {name}.");
            list.Add(new ControlPoint(name, new Pt(px, py), lat, lon));
        }
        if (list.Count < 2) throw new ArgumentException("أضف نقطتي تحكم على الأقل.");
        return list;
    }

    private static string Summary(CalibrationResult c)
    {
        var lines = new List<string>
        {
            string.Format(Inv, "حجم البكسل (GSD): {0:0.0000} م/بكسل", c.Transform.PixelSize),
            string.Format(Inv, "الامتداد الأرضي: {0:0.00} × {1:0.00} م", c.GroundWidth, c.GroundHeight),
            string.Format(Inv, "دوران الصورة: {0:0.000}°", c.Transform.RotationDeg),
        };
        if (c.UtmZone is int z)
        {
            lines.Add($"النظام: WGS 84 / UTM {z}N (EPSG:{32600 + z})");
            lines.Add(SyriaRegion.ZoneNote(z));
            lines.Add(string.Format(Inv, "تقارب الزوال γ: {0:+0.000;-0.000}°", c.ConvergenceDeg));
            lines.Add(string.Format(Inv, "معامل المقياس k: {0:0.000000}", c.ScaleFactor));
            lines.Add(c.Transform.Residuals.Count > 2
                ? string.Format(Inv, "RMSE: {0:0.00} م  ({1:0.0} بكسل)", c.Transform.RmseMeters, c.Transform.RmseMeters / c.Transform.PixelSize)
                : "نقطتان فقط: لا تقدير للخطأ (أضف ثالثة).");
            if (Math.Abs(c.Transform.RotationDeg) > 3)
                lines.Add("⚠ دوران كبير: تأكد أن الصورة محفوظة والشمال للأعلى (مفتاح N).");
        }
        return string.Join("\r\n", lines);
    }

    /// <summary>يعيد توليد المخطط؛ البذرة المكتوبة تُستخدم إن وُجدت فيبقى التوزيع ثابتًا عند تعديل الأبعاد.</summary>
    private void UpdateDesign(bool keepSeed = false)
    {
        _design = null;
        _lblDesign.Text = "";
        if (!_chkDesign.Checked) { RefreshOverlays(); return; }
        if (_cal is null) { _lblDesign.Text = "احسب المعايرة أولًا."; RefreshOverlays(); return; }
        try
        {
            var treat = _txtTreat.Lines.Select(s => s.Trim()).Where(s => s.Length > 0).ToList();
            int? seed = int.TryParse(_txtSeed.Text, NumberStyles.Integer, Inv, out int sd) ? sd : null;
            // المركز الافتراضي للأصل: مركز الصورة
            Pt originPx = _designOriginPx ?? new Pt(_cal.ImageWidthPx / 2.0, _cal.ImageHeightPx / 2.0);
            _design = RcbdGenerator.Generate(new RcbdOptions
            {
                Treatments = treat,
                Replicates = (int)_numReps.Value,
                PlotWidth = (double)_numPlotW.Value,
                PlotLength = (double)_numPlotL.Value,
                PlotGap = (double)_numPlotGap.Value,
                BlockGap = (double)_numBlockGap.Value,
                RotationDeg = (double)_numRot.Value,
                Origin = _cal.Transform.Apply(originPx),
                Seed = seed,
                Serpentine = _chkSerp.Checked,
                Anchor = AnchorIsCenter ? LayoutAnchor.Center : LayoutAnchor.LowerLeft,
            });
            // تثبيت البذرة بعد التوليد كي لا يتغيّر التوزيع عند تعديل الأبعاد
            _txtSeed.Text = _design.Seed.ToString(Inv);
            _lblDesign.Text = string.Format(Inv, "{0} قطعة، الأبعاد الكلية {1:0.00} × {2:0.00} م، البذرة {3}",
                _design.Plots.Count, _design.TotalWidth, _design.TotalLength, _design.Seed);
        }
        catch (ArgumentException ex) { _lblDesign.Text = ex.Message; }
        RefreshOverlays();
    }

    private bool AnchorIsCenter => _cmbAnchor.SelectedIndex == 1;

    private string AnchorPickText() => AnchorIsCenter ? "حدد مركز التجربة على الصورة" : "حدد الزاوية السفلية اليسرى للتجربة";

    private void RefreshOverlays()
    {
        var o = _canvas.Overlays;
        o.Clear();
        if (_scaleP1 is Pt s1)
        {
            o.Add(new OverlayShape { Points = new[] { s1 }, IsMarker = true, Color = Color.Cyan });
            if (_scaleP2 is Pt s2)
                o.Add(new OverlayShape { Points = new[] { s1, s2 }, Color = Color.Cyan, Label = $"{_numScaleM.Value.ToString(Inv)} m" });
        }
        foreach (DataGridViewRow r in _gridCp.Rows)
        {
            if (double.TryParse(Convert.ToString(r.Cells["Px"].Value), NumberStyles.Float, Inv, out double x) &&
                double.TryParse(Convert.ToString(r.Cells["Py"].Value), NumberStyles.Float, Inv, out double y))
                o.Add(new OverlayShape { Points = new[] { new Pt(x, y) }, IsMarker = true, Color = Color.Magenta, Label = Convert.ToString(r.Cells["Name"].Value) });
        }
        if (_rotP1 is Pt r1) o.Add(new OverlayShape { Points = new[] { r1 }, IsMarker = true, Color = Color.Orange });
        if (_designOriginPx is Pt op) o.Add(new OverlayShape { Points = new[] { op }, IsMarker = true, Color = Color.Lime });
        if (_design is not null && _cal is not null)
        {
            foreach (var b in _design.Blocks)
                o.Add(new OverlayShape { Points = b.Corners.Select(_cal.Transform.Invert).ToArray(), Closed = true, Color = Color.Cyan, Width = 1.5f });
            foreach (var p in _design.Plots)
                o.Add(new OverlayShape { Points = p.Corners.Select(_cal.Transform.Invert).ToArray(), Closed = true, Color = Color.Lime, Width = 1f });
        }
        _canvas.Invalidate();
    }

    // ======================= التصدير

    private void Export()
    {
        if (_bitmap is null || _imagePath is null) { Warn("افتح صورة أولًا."); return; }
        if (_cal is null) { Warn("احسب المعايرة أولًا (التبويب 1)."); return; }
        UpdateLayerLabel();

        using var dlg = new FolderBrowserDialog { Description = "اختر مجلد الحفظ (سيُنشأ داخله مجلد باسم الصورة)", UseDescriptionForTitle = true };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;

        try
        {
            // المجلد يحمل الاسم الأصلي (عربي) للتعرف عليه، والملفات بأسماء لاتينية:
            // AutoCAD قد يحوّل اسم الصورة العربي داخل DXF إلى «??????» فلا يجدها.
            string originalName = Path.GetFileNameWithoutExtension(_imagePath);
            string baseName = GCSAR.GeoTrace.Core.Util.SafeFileName.Ascii(originalName);
            string dir = Path.Combine(dlg.SelectedPath, originalName + "_GeoTrace");
            Directory.CreateDirectory(dir);

            // 1) الصورة المعالجة (PNG بلا فقد، الأبعاد نفسها)
            string imgOut = Path.Combine(dir, baseName + "_trace.png");
            using (var trace = ImageTools.MakeTracingCopy(_bitmap, _chkGray.Checked, (float)_numContrast.Value, (float)_numLighten.Value))
                trace.Save(imgOut, System.Drawing.Imaging.ImageFormat.Png);

            // 2) DXF
            string dxf = Path.Combine(dir, baseName + ".dxf");
            List<ControlPoint>? cps = _cal.IsGeoreferenced ? ReadControlPoints() : null;
            DxfExporter.Export(dxf, _cal, new DxfExportOptions
            {
                ImagePath = imgOut,
                Fade = (short)_numFade.Value,
                ScaleBar = _chkScaleBar.Checked,
                NorthArrow = _chkNorth.Checked,
                CoordinateGrid = _chkGrid.Checked,
                ControlPointMarkers = _chkCpMarks.Checked,
                ControlPoints = cps,
                Design = _chkDesign.Checked ? _design : null,
                Layers = LayerCatalog.Load(TemplateFolder()).Layers,
            });

            // 3) الملفات المرافقة
            var made = new List<string> { dxf, imgOut };
            if (_chkWorld.Checked)
            {
                made.Add(SidecarFiles.WriteWorldFile(imgOut, _cal));
                if (SidecarFiles.WritePrj(imgOut, _cal) is string prj) made.Add(prj);
            }
            if (_chkGis.Checked)
            {
                // ‎.prj بجانب DXF: يضع ArcGIS طبقات CAD في موقعها بنظام UTM تلقائيًا
                if (SidecarFiles.WritePrj(dxf, _cal) is string dprj) made.Add(dprj);
                if (_chkDesign.Checked && _design is not null)
                    made.AddRange(ShapefileWriter.WriteDesign(dir, baseName, _design, _cal));
            }
            if (_chkDesign.Checked && _design is not null)
                made.Add(SidecarFiles.WritePlotTable(Path.Combine(dir, baseName + "_plots.csv"), _design, _cal));
            made.Add(SidecarFiles.WriteReport(Path.Combine(dir, baseName + "_report.txt"), _cal, _imagePath, _chkDesign.Checked ? _design : null));

            int shpCount = made.Count(m => m.EndsWith(".shp", StringComparison.OrdinalIgnoreCase));
            string msg = $"تم التصدير: {made.Count} ملفًا في المجلد\n{dir}\n\n" +
                         $"• AutoCAD: {Path.GetFileName(dxf)} (الوحدات بالمتر)\n" +
                         (shpCount > 0 ? $"• ArcGIS / QGIS: {shpCount} طبقة Shapefile + الصورة المسندة\n" : "") +
                         "\nهل تريد فتح المجلد؟";
            if (MessageBox.Show(this, msg, "GeoTrace", MessageBoxButtons.YesNo, MessageBoxIcon.Information,
                    MessageBoxDefaultButton.Button1, MessageBoxOptions.RightAlign | MessageBoxOptions.RtlReading) == DialogResult.Yes)
                Process.Start(new ProcessStartInfo { FileName = dir, UseShellExecute = true });
        }
        catch (Exception ex) { Error("فشل التصدير", ex); }
    }

    // ======================= قالب الطبقات

    /// <summary>مجلد البرنامج إن كان قابلًا للكتابة (نسخة محمولة)، وإلا مجلد AppData للمستخدم.</summary>
    private static string TemplateFolder()
    {
        string exeDir = AppContext.BaseDirectory;
        if (File.Exists(Path.Combine(exeDir, LayerCatalog.FileName))) return exeDir;
        try
        {
            string probe = Path.Combine(exeDir, ".write_test");
            File.WriteAllText(probe, "");
            File.Delete(probe);
            return exeDir;
        }
        catch
        {
            string app = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "GCSAR GeoTrace");
            Directory.CreateDirectory(app);
            return app;
        }
    }

    private void UpdateLayerLabel()
    {
        try
        {
            var (layers, src) = LayerCatalog.Load(TemplateFolder());
            _lblLayers.Text = $"{layers.Count} طبقة عمل — المصدر: {(src.EndsWith(".csv") ? Path.GetFileName(src) : src)}";
        }
        catch (Exception ex) { _lblLayers.Text = "تعذّرت قراءة القالب: " + ex.Message; }
    }

    private void EditLayerTemplate()
    {
        try
        {
            string folder = TemplateFolder();
            string path = Path.Combine(folder, LayerCatalog.FileName);
            if (!File.Exists(path)) LayerCatalog.WriteDefault(folder);
            // يفتح في البرنامج المرتبط بملفات CSV (Excel عادةً)؛ احفظه بالصيغة نفسها ثم عُد للتصدير
            Process.Start(new ProcessStartInfo { FileName = path, UseShellExecute = true });
            _lblLayers.Text = "عدّل الملف واحفظه، ثم صدّر من جديد.";
        }
        catch (Exception ex) { Error("تعذّر فتح قالب الطبقات", ex); }
    }

    private void ResetLayerTemplate()
    {
        try
        {
            LayerCatalog.WriteDefault(TemplateFolder());
            UpdateLayerLabel();
        }
        catch (Exception ex) { Error("تعذّرت استعادة القالب", ex); }
    }

    // ======================= تحويل DXF إلى GIS

    private void ConvertDxfToGis()
    {
        using var dlg = new OpenFileDialog
        {
            Title = "اختر الرسم المكتمل (DXF) لتحويله إلى طبقات ArcGIS",
            Filter = "رسم DXF|*.dxf|رسم DWG (يجب حفظه DXF أولًا)|*.dwg",
        };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;

        string name = Path.GetFileNameWithoutExtension(dlg.FileName);
        string outDir = Path.Combine(Path.GetDirectoryName(dlg.FileName)!, "GIS_" + name);
        try
        {
            Cursor = Cursors.WaitCursor;
            // تنظيف تحويل سابق كي لا تبقى طبقات حُذفت من الرسم
            if (Directory.Exists(outDir))
                foreach (var old in Directory.GetFiles(outDir))
                    if (new[] { ".shp", ".shx", ".dbf", ".prj", ".cpg" }.Contains(Path.GetExtension(old).ToLowerInvariant())
                        || Path.GetFileName(old) == "_summary.csv")
                        File.Delete(old);

            var r = DxfToGis.Convert(dlg.FileName, outDir);
            Cursor = Cursors.Default;

            var lines = new List<string> { $"تم تحويل {r.FeatureCount} عنصرًا من {r.Layers.Count} طبقة إلى المجلد:", outDir, "" };
            foreach (var l in r.Layers.Take(14))
            {
                var parts = new List<string>();
                if (l.Lines > 0) parts.Add(string.Format(Inv, "{0} خط، {1:0.0} م", l.Lines, l.TotalLength));
                if (l.Polygons > 0) parts.Add(string.Format(Inv, "{0} مضلع، {1:0.0} م² ({2:0.###} هـ)", l.Polygons, l.TotalArea, l.TotalArea / 10000));
                if (l.Points > 0) parts.Add($"{l.Points} نقطة");
                lines.Add($"• {(string.IsNullOrEmpty(l.Description) ? l.Layer : l.Description)}: {string.Join("، ", parts)}");
            }
            if (r.Layers.Count > 14) lines.Add($"… و{r.Layers.Count - 14} طبقات أخرى (انظر _summary.csv)");
            if (r.Warnings.Count > 0) { lines.Add(""); lines.AddRange(r.Warnings.Select(w => "⚠ " + w)); }
            lines.Add("");
            lines.Add("هل تريد فتح المجلد؟");

            if (MessageBox.Show(this, string.Join("\n", lines), "تحويل إلى ArcGIS", MessageBoxButtons.YesNo,
                    r.HasCrs ? MessageBoxIcon.Information : MessageBoxIcon.Warning, MessageBoxDefaultButton.Button1,
                    MessageBoxOptions.RightAlign | MessageBoxOptions.RtlReading) == DialogResult.Yes)
                Process.Start(new ProcessStartInfo { FileName = outDir, UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Cursor = Cursors.Default;
            Error("تعذّر التحويل", ex);
        }
    }

    private void ShowGeHelp() => MessageBox.Show(this,
        "قبل حفظ الصورة في Google Earth Pro:\n\n" +
        "1. اضغط U لتصفير الميل (منظر عمودي)، ثم N لتوجيه الشمال للأعلى.\n" +
        "2. من Tools ← Options ← 3D View: اضبط Elevation Exaggeration = 1، وأوقف المباني ثلاثية الأبعاد (3D Buildings).\n" +
        "3. ارفع ارتفاع العين قليلًا عن المساحة المطلوبة؛ الأدق صورة لكل موقع لا تتجاوز بضعة كيلومترات.\n" +
        "4. File ← Save ← Save Image، واختر أعلى دقة متاحة.\n" +
        "5. للمقياس: قس بأداة Ruler مسافة طويلة واضحة الطرفين (حد حقل، طريق) ودوّنها.\n" +
        "6. للإسناد: ضع Placemark على معلمين متباعدين ودوّن إحداثياتهما (Tools ← Options ← Show Lat/Long: Decimal Degrees).",
        "تحضير الصورة", MessageBoxButtons.OK, MessageBoxIcon.Information, MessageBoxDefaultButton.Button1,
        MessageBoxOptions.RightAlign | MessageBoxOptions.RtlReading);

    // ======================= أدوات بناء الواجهة

    private static FlowLayoutPanel Flow() => new()
    {
        Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false,
        AutoScroll = true, Padding = new Padding(8), RightToLeft = RightToLeft.Yes,
    };

    private static Control Row(string label, Control input)
    {
        var p = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.RightToLeft, WrapContents = false, Margin = new Padding(0, 2, 0, 2) };
        p.Controls.Add(new Label { Text = label, AutoSize = true, Anchor = AnchorStyles.Right, Padding = new Padding(0, 5, 0, 0) });
        p.Controls.Add(input);
        return p;
    }

    private static Button MakeButton(string text, Action onClick, int width = 260)
    {
        var b = new Button { Text = text, Width = width, Height = 30 };
        b.Click += (_, _) => onClick();
        return b;
    }

    private static Label Hint(string text) => new()
    {
        Text = text, AutoSize = true, MaximumSize = new Size(330, 0), ForeColor = Color.DimGray, Margin = new Padding(0, 2, 0, 6),
    };

    private static Label Separator() => new() { BorderStyle = BorderStyle.Fixed3D, Height = 2, Width = 330, Margin = new Padding(0, 8, 0, 8) };

    private static NumericUpDown Num(decimal min, decimal max, decimal val, int dec) => new()
    {
        Minimum = min, Maximum = max, Value = val, DecimalPlaces = dec, Width = 90,
        Increment = dec == 0 ? 1 : 0.1m, RightToLeft = RightToLeft.No,
    };

    private void Warn(string msg) => MessageBox.Show(this, msg, "تنبيه", MessageBoxButtons.OK, MessageBoxIcon.Warning,
        MessageBoxDefaultButton.Button1, MessageBoxOptions.RightAlign | MessageBoxOptions.RtlReading);

    private void Error(string title, Exception ex) => MessageBox.Show(this, ex.Message, title, MessageBoxButtons.OK, MessageBoxIcon.Error,
        MessageBoxDefaultButton.Button1, MessageBoxOptions.RightAlign | MessageBoxOptions.RtlReading);
}
