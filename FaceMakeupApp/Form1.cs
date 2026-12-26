using System.Diagnostics;
using System.Drawing.Imaging;
using OpenCvSharp;

namespace FaceMakeupApp;

public partial class Form1 : Form
{
    // ألوان التصميم الحديثة للواجهة
    private static readonly Color BgWindow = Color.FromArgb(243, 245, 249);
    private static readonly Color BgHeader = Color.FromArgb(28, 34, 48);
    private static readonly Color BgSidebar = Color.FromArgb(249, 250, 252);
    private static readonly Color BorderCard = Color.FromArgb(220, 225, 234);
    private static readonly Color BgCanvas = Color.FromArgb(24, 28, 38);
    private static readonly Color TextPrimary = Color.FromArgb(30, 36, 48);
    private static readonly Color TextSecondary = Color.FromArgb(100, 110, 128);
    private static readonly Color AccentRose = Color.FromArgb(204, 41, 92);
    private static readonly Color AccentBlue = Color.FromArgb(46, 108, 212);
    private static readonly Color AccentSlate = Color.FromArgb(75, 85, 103);
    private static readonly Color AccentEmerald = Color.FromArgb(22, 145, 102);
    private static readonly Color DisabledBg = Color.FromArgb(212, 218, 228);
    private static readonly Color DisabledFg = Color.FromArgb(120, 128, 144);

    private readonly FaceLandmarkDetector _detector = new();
    private readonly System.Windows.Forms.Timer _liveTimer = new() { Interval = 60 };
    private readonly List<EffectUi> _effectUis = new();

    private MakeupSettings _settings = MakeupSettings.CreateDefault();
    private Bitmap? _originalBitmap;
    private IReadOnlyList<OpenCvSharp.Point[]> _cachedLandmarks = Array.Empty<OpenCvSharp.Point[]>();
    private string? _loadedPath;
    private bool _isBusy, _suppressEvents;

    private PictureBox _picOriginal = null!, _picResult = null!;
    private Label _lblOriginalMeta = null!, _lblResultMeta = null!, _lblStatus = null!, _lblBadge = null!;
    private Button _btnChoose = null!, _btnApply = null!, _btnReset = null!, _btnSave = null!;
    private CheckBox _chkSkinSmooth = null!;
    private TrackBar _trkSkinSmooth = null!, _trkContrast = null!;
    private Label _lblSkinSmoothVal = null!, _lblContrastVal = null!;
    private CheckBox _chkShowLandmarks = null!, _chkLivePreview = null!;

    public Form1()
    {
        InitializeComponent();
        BuildUi();
        _liveTimer.Tick += async (_, _) => { _liveTimer.Stop(); if (_originalBitmap is not null && !_isBusy) await RunMakeupAsync(); };
        Shown += async (_, _) => await InitializeModelAsync();
    }

    // بناء الهيكل العام للنافذة: شريط علوي + شريط حالة سفلي + لوحة جانبية + منطقتي عرض الصور
    private void BuildUi()
    {
        BackColor = BgWindow;
        Font = new Font("Segoe UI", 9.5f);

        Controls.Add(BuildWorkspace());
        Controls.Add(BuildSidebar());
        Controls.Add(BuildStatusBar());
        Controls.Add(BuildHeader());
    }

    private Panel BuildHeader()
    {
        var header = new Panel { Dock = DockStyle.Top, Height = 62, BackColor = BgHeader, Padding = new Padding(20, 10, 20, 10) };
        header.Controls.Add(new Label { Text = "Face Makeup Studio  |  تطبيق المكياج وتصفية الوجه", ForeColor = Color.White, Font = new Font("Segoe UI", 13f, FontStyle.Bold), AutoSize = true, Location = new System.Drawing.Point(20, 10) });
        header.Controls.Add(new Label { Text = "68 Landmarks • Bilateral Skin Smoothing • Gaussian Blur • Alpha Blending • Contrast LUT", ForeColor = Color.FromArgb(176, 188, 210), Font = new Font("Segoe UI", 8.5f), AutoSize = true, Location = new System.Drawing.Point(22, 36) });

        _lblBadge = new Label { Text = "Loading Model...", ForeColor = Color.FromArgb(255, 224, 130), BackColor = Color.FromArgb(42, 50, 68), Font = new Font("Segoe UI", 8.5f, FontStyle.Bold), AutoSize = true, Padding = new Padding(10, 5, 10, 5), Top = 17 };
        header.Controls.Add(_lblBadge);
        void AlignBadge() => _lblBadge.Left = Math.Max(0, header.ClientSize.Width - _lblBadge.Width - 20);
        header.Resize += (_, _) => AlignBadge();
        _lblBadge.SizeChanged += (_, _) => AlignBadge();
        AlignBadge();
        return header;
    }

    private Panel BuildStatusBar()
    {
        var bar = new Panel { Dock = DockStyle.Bottom, Height = 32, BackColor = Color.FromArgb(234, 238, 245), Padding = new Padding(16, 4, 16, 4) };
        _lblStatus = new Label { Dock = DockStyle.Fill, Text = "Ready — اختر صورة وجه للبدء", ForeColor = TextPrimary, Font = new Font("Segoe UI", 9f), TextAlign = ContentAlignment.MiddleLeft };
        bar.Controls.Add(_lblStatus);
        return bar;
    }

    private Panel BuildSidebar()
    {
        var sidebar = new Panel { Dock = DockStyle.Left, Width = 388, BackColor = BgSidebar };
        var pinnedTop = new Panel { Dock = DockStyle.Top, Height = 176, BackColor = BgSidebar, Padding = new Padding(12, 12, 12, 4) };
        pinnedTop.Controls.Add(BuildActionCard());

        var scroll = new Panel { Dock = DockStyle.Fill, BackColor = BgSidebar, AutoScroll = true, Padding = new Padding(12, 4, 12, 12) };
        var stack = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, FlowDirection = FlowDirection.TopDown, WrapContents = false, Padding = new Padding(0, 0, 0, 8) };

        // بطاقة تصفية الوجه أولاً ثم بطاقات المكياج الست بشكل موحد
        stack.Controls.Add(BuildSkinSmoothingCard());
        AddEffectCard(stack, "Lipstick — أحمر الشفاه", () => _settings.LipstickEnabled, v => _settings.LipstickEnabled = v, () => _settings.LipstickColor, v => _settings.LipstickColor = v, () => _settings.LipstickIntensity, v => _settings.LipstickIntensity = v);
        AddEffectCard(stack, "Eyeshadow — ظلال العيون", () => _settings.EyeshadowEnabled, v => _settings.EyeshadowEnabled = v, () => _settings.EyeshadowColor, v => _settings.EyeshadowColor = v, () => _settings.EyeshadowIntensity, v => _settings.EyeshadowIntensity = v);
        AddEffectCard(stack, "Blush — أحمر الخدود", () => _settings.BlushEnabled, v => _settings.BlushEnabled = v, () => _settings.BlushColor, v => _settings.BlushColor = v, () => _settings.BlushIntensity, v => _settings.BlushIntensity = v);
        AddEffectCard(stack, "Eyebrows — رسم الحاجب", () => _settings.EyebrowsEnabled, v => _settings.EyebrowsEnabled = v, () => _settings.EyebrowsColor, v => _settings.EyebrowsColor = v, () => _settings.EyebrowsIntensity, v => _settings.EyebrowsIntensity = v);
        AddEffectCard(stack, "Contact Lenses — عدسات العين", () => _settings.ContactLensEnabled, v => _settings.ContactLensEnabled = v, () => _settings.ContactLensColor, v => _settings.ContactLensColor = v, () => _settings.ContactLensIntensity, v => _settings.ContactLensIntensity = v);
        AddEffectCard(stack, "Eyelashes — رموش اصطناعية", () => _settings.EyelashesEnabled, v => _settings.EyelashesEnabled = v, () => _settings.EyelashesColor, v => _settings.EyelashesColor = v, () => _settings.EyelashesIntensity, v => _settings.EyelashesIntensity = v);

        stack.Controls.Add(BuildContrastCard());
        stack.Controls.Add(BuildOptionsCard());

        scroll.Controls.Add(stack);
        sidebar.Controls.Add(scroll);
        sidebar.Controls.Add(pinnedTop);
        return sidebar;
    }

    private Panel BuildActionCard()
    {
        Panel card = CreateCard(342, 160);
        var grid = new TableLayoutPanel { Dock = DockStyle.Top, ColumnCount = 2, RowCount = 2, Height = 114, Margin = new Padding(0, 6, 0, 0) };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50f));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50f));
        grid.RowStyles.Add(new RowStyle(SizeType.Percent, 50f));
        grid.RowStyles.Add(new RowStyle(SizeType.Percent, 50f));

        _btnChoose = MakeActionButton("Choose Image\nاختيار صورة", AccentBlue, async () => await ChooseImageAsync());
        _btnApply = MakeActionButton("Apply Makeup\nتطبيق المكياج", AccentRose, async () => await RunMakeupAsync());
        _btnReset = MakeActionButton("Reset\nإعادة تعيين", AccentSlate, ResetAll);
        _btnSave = MakeActionButton("Save Image\nحفظ الصورة", AccentEmerald, SaveResultImage);

        SetBtnState(_btnApply, false, AccentRose);
        SetBtnState(_btnReset, false, AccentSlate);
        SetBtnState(_btnSave, false, AccentEmerald);

        grid.Controls.Add(_btnChoose, 0, 0);
        grid.Controls.Add(_btnApply, 1, 0);
        grid.Controls.Add(_btnReset, 0, 1);
        grid.Controls.Add(_btnSave, 1, 1);

        card.Controls.Add(grid);
        card.Controls.Add(CardTitle("Actions — العمليات الأساسية"));
        return card;
    }

    private void AddEffectCard(
        FlowLayoutPanel host, string title,
        Func<bool> getOn, Action<bool> setOn,
        Func<Color> getColor, Action<Color> setColor,
        Func<int> getInt, Action<int> setInt)
    {
        var ui = CreateMakeupCardBase(title, 128, getOn, setOn, getColor, setColor, getInt, setInt);
        _effectUis.Add(ui);
        host.Controls.Add(ui.Card);
    }

    // بطاقة تصفية الوجه بالمرشح الثنائي (Bilateral Filter)
    private Panel BuildSkinSmoothingCard()
    {
        Panel card = CreateCard(342, 128);
        _chkSkinSmooth = new CheckBox { Dock = DockStyle.Top, Height = 28, Text = "Enable (تفعيل تصفية الوجه)", Checked = _settings.SkinSmoothingEnabled, ForeColor = TextPrimary };
        (Panel rowSlider, _trkSkinSmooth, _lblSkinSmoothVal) = CreateSliderRow("Smooth:", 0, 100, _settings.SkinSmoothingIntensity, 10, v => $"{v}%", v => { _settings.SkinSmoothingIntensity = v; TriggerLivePreview(); });
        var note = new Label { Dock = DockStyle.Top, Height = 22, Text = "Bilateral Filter (تنعيم البشرة وحفظ الملامح)", ForeColor = TextSecondary, Font = new Font("Segoe UI", 8f) };

        _chkSkinSmooth.CheckedChanged += (_, _) =>
        {
            _trkSkinSmooth.Enabled = _chkSkinSmooth.Checked;
            if (!_suppressEvents) { _settings.SkinSmoothingEnabled = _chkSkinSmooth.Checked; TriggerLivePreview(); }
        };
        _trkSkinSmooth.Enabled = _chkSkinSmooth.Checked;

        card.Controls.Add(note);
        card.Controls.Add(rowSlider);
        card.Controls.Add(_chkSkinSmooth);
        card.Controls.Add(CardTitle("Skin Smoothing — تصفية الوجه"));
        return card;
    }

    private EffectUi CreateMakeupCardBase(
        string title, int height,
        Func<bool> getOn, Action<bool> setOn,
        Func<Color> getColor, Action<Color> setColor,
        Func<int> getInt, Action<int> setInt)
    {
        Panel card = CreateCard(342, height);
        var rowTop = new TableLayoutPanel { Dock = DockStyle.Top, ColumnCount = 3, RowCount = 1, Height = 34, Padding = new Padding(0, 2, 0, 0) };
        rowTop.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        rowTop.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 32f));
        rowTop.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 72f));

        var chk = new CheckBox { Text = "Enable (تفعيل)", Checked = getOn(), AutoSize = true, Anchor = AnchorStyles.Left, ForeColor = TextPrimary };
        var swatch = new Panel { Size = new System.Drawing.Size(24, 24), Anchor = AnchorStyles.None, BackColor = getColor(), BorderStyle = BorderStyle.FixedSingle, Cursor = Cursors.Hand };
        var btnClr = new Button { Text = "Color", Dock = DockStyle.Fill, Margin = new Padding(2, 2, 0, 2), FlatStyle = FlatStyle.Flat, BackColor = Color.FromArgb(242, 244, 248), ForeColor = TextPrimary, Font = new Font("Segoe UI", 8.5f, FontStyle.Bold), Cursor = Cursors.Hand };
        btnClr.FlatAppearance.BorderColor = BorderCard;

        EventHandler pickColor = (_, _) =>
        {
            using var dlg = new ColorDialog { Color = swatch.BackColor, FullOpen = true };
            if (dlg.ShowDialog(this) == DialogResult.OK)
            {
                swatch.BackColor = dlg.Color;
                setColor(dlg.Color);
                TriggerLivePreview();
            }
        };
        btnClr.Click += pickColor;
        swatch.Click += pickColor;

        rowTop.Controls.Add(chk, 0, 0);
        rowTop.Controls.Add(swatch, 1, 0);
        rowTop.Controls.Add(btnClr, 2, 0);

        (Panel rowSlider, TrackBar trk, Label lblVal) = CreateSliderRow("Intensity:", 0, 100, getInt(), 10, v => $"{v}%", v => { setInt(v); TriggerLivePreview(); });
        chk.CheckedChanged += (_, _) =>
        {
            trk.Enabled = btnClr.Enabled = chk.Checked;
            if (!_suppressEvents) { setOn(chk.Checked); TriggerLivePreview(); }
        };
        trk.Enabled = btnClr.Enabled = chk.Checked;

        card.Controls.Add(rowSlider);
        card.Controls.Add(rowTop);
        card.Controls.Add(CardTitle(title));
        return new EffectUi(card, chk, swatch, trk, lblVal, () => { chk.Checked = getOn(); swatch.BackColor = getColor(); trk.Value = getInt(); lblVal.Text = $"{getInt()}%"; });
    }

    private Panel BuildContrastCard()
    {
        Panel card = CreateCard(342, 120);
        (Panel row, _trkContrast, _lblContrastVal) = CreateSliderRow("Contrast:", -100, 100, _settings.Contrast, 25, v => v.ToString(), v => { _settings.Contrast = v; TriggerLivePreview(); });
        var formula = new Label { Dock = DockStyle.Top, Height = 24, Text = "F = 259(C+255)/(255(259-C)), Clamp [0..255]", ForeColor = TextSecondary, Font = new Font("Consolas", 7.8f) };
        card.Controls.Add(formula);
        card.Controls.Add(row);
        card.Controls.Add(CardTitle("Contrast (Lecture 7) — التباين"));
        return card;
    }

    private Panel BuildOptionsCard()
    {
        Panel card = CreateCard(342, 102);
        _chkShowLandmarks = new CheckBox { Dock = DockStyle.Top, Height = 28, Text = "Show 68 Landmarks (إظهار النقاط الـ 68)", ForeColor = TextPrimary };
        _chkShowLandmarks.CheckedChanged += (_, _) => { if (!_suppressEvents) { _settings.ShowLandmarks = _chkShowLandmarks.Checked; TriggerLivePreview(); } };
        _chkLivePreview = new CheckBox { Dock = DockStyle.Top, Height = 28, Text = "Live Preview (معاينة فورية عند التعديل)", ForeColor = TextPrimary };
        card.Controls.Add(_chkLivePreview);
        card.Controls.Add(_chkShowLandmarks);
        card.Controls.Add(CardTitle("Display Options — خيارات العرض"));
        return card;
    }

    private Panel BuildWorkspace()
    {
        var panel = new Panel { Dock = DockStyle.Fill, Padding = new Padding(14), BackColor = BgWindow };
        var split = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1 };
        split.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50f));
        split.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50f));
        split.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));

        (_picOriginal, _lblOriginalMeta) = CreateImagePane(split, 0, "Original Image  —  الصورة الأصلية");
        (_picResult, _lblResultMeta) = CreateImagePane(split, 1, "Result Image  —  الصورة بعد المكياج");
        panel.Controls.Add(split);
        return panel;
    }

    private static (PictureBox, Label) CreateImagePane(TableLayoutPanel parent, int col, string title)
    {
        var card = new Panel { Dock = DockStyle.Fill, BackColor = Color.White, Padding = new Padding(10), Margin = new Padding(col == 0 ? 0 : 7, 0, col == 0 ? 7 : 0, 0) };
        card.Paint += DrawBorder;
        var top = new Panel { Dock = DockStyle.Top, Height = 30 };
        top.Controls.Add(new Label { Text = title, ForeColor = TextPrimary, Font = new Font("Segoe UI", 10f, FontStyle.Bold), AutoSize = true, Top = 4 });
        var meta = new Label { Text = "No image", ForeColor = TextSecondary, Font = new Font("Segoe UI", 8.5f), AutoSize = true, Top = 6 };
        top.Controls.Add(meta);
        top.Resize += (_, _) => meta.Left = top.ClientSize.Width - meta.Width;

        var pic = new PictureBox { Dock = DockStyle.Fill, BackColor = BgCanvas, SizeMode = PictureBoxSizeMode.Zoom };
        card.Controls.Add(pic);
        card.Controls.Add(top);
        parent.Controls.Add(card, col, 0);
        return (pic, meta);
    }

    private (Panel, TrackBar, Label) CreateSliderRow(string caption, int min, int max, int val, int tick, Func<int, string> fmt, Action<int> onChange)
    {
        var row = new TableLayoutPanel { Dock = DockStyle.Top, ColumnCount = 3, RowCount = 1, Height = 42, Padding = new Padding(0, 2, 0, 0) };
        row.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 48f));

        var trk = new TrackBar { Minimum = min, Maximum = max, Value = val, TickFrequency = tick, LargeChange = 10, SmallChange = 5, AutoSize = false, Dock = DockStyle.Fill };
        var lbl = new Label { Text = fmt(val), ForeColor = TextPrimary, Font = new Font("Segoe UI", 9f, FontStyle.Bold), Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleRight };
        trk.ValueChanged += (_, _) => { lbl.Text = fmt(trk.Value); if (!_suppressEvents) onChange(trk.Value); };

        row.Controls.Add(new Label { Text = caption, ForeColor = TextSecondary, AutoSize = true, Margin = new Padding(0, 0, 6, 0), Anchor = AnchorStyles.Left }, 0, 0);
        row.Controls.Add(trk, 1, 0);
        row.Controls.Add(lbl, 2, 0);
        return (row, trk, lbl);
    }

    // تحميل نموذج الـ 68 نقطة في الخلفية عند فتح البرنامج دون تجميد الواجهة
    private async Task InitializeModelAsync()
    {
        try
        {
            _lblStatus.Text = "Loading 68-landmark face model (جاري تحميل نموذج معالم الوجه)...";
            await Task.Run(() => _detector.Initialize());
            _lblBadge.Text = "68-Landmarks Ready ✓";
            _lblBadge.ForeColor = Color.FromArgb(145, 242, 195);
            _lblStatus.Text = "Model loaded (68 landmarks) — النموذج جاهز، اختر صورة للبدء";
        }
        catch (Exception ex)
        {
            _lblBadge.Text = "Model Error!";
            _lblBadge.ForeColor = Color.FromArgb(255, 138, 128);
            _lblStatus.Text = $"Model load failed: {ex.Message}";
            MessageBox.Show(this, $"تعذر تحميل نموذج معالم الوجه:\n{ex.Message}", "Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    // اختيار صورة وكشف الوجوه ومعالمها مرة واحدة وتخزينها لتسريع التعديلات اللاحقة
    private async Task ChooseImageAsync()
    {
        using var dlg = new OpenFileDialog { Title = "Choose Face Image — اختر صورة للوجه", Filter = "Image Files (*.jpg;*.jpeg;*.png;*.bmp;*.webp)|*.jpg;*.jpeg;*.png;*.bmp;*.webp|All Files (*.*)|*.*" };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;

        try
        {
            SetBusy(true, "Loading image and detecting 68 facial landmarks...");
            Bitmap loaded = await Task.Run(() => MakeupEngine.LoadImageSafely(dlg.FileName));
            _loadedPath = dlg.FileName;
            _originalBitmap?.Dispose();
            _originalBitmap = loaded;

            SwapPicture(_picOriginal, new Bitmap(loaded));
            SwapPicture(_picResult, new Bitmap(loaded));
            _lblOriginalMeta.Text = $"{loaded.Width} × {loaded.Height} px";
            _lblResultMeta.Text = "Original copy (Press Apply Makeup)";

            _cachedLandmarks = await Task.Run(() => { using Mat bgr = MakeupEngine.ToBgrMat(loaded); return _detector.DetectLandmarks(bgr); });
            _lblStatus.Text = _cachedLandmarks.Count > 0
                ? $"Detected {_cachedLandmarks.Count} face(s) × 68 landmarks — اضغط Apply Makeup"
                : "No frontal face detected (التباين فقط يعمل بدون وجه)";

            if (_cachedLandmarks.Count > 0 && _chkLivePreview.Checked) await ApplyCoreAsync();
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"تعذر فتح الصورة:\n{ex.Message}", "Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally { SetBusy(false); }
    }

    private async Task RunMakeupAsync()
    {
        if (_originalBitmap is null || _isBusy) return;
        try { SetBusy(true, "Applying skin smoothing & makeup..."); await ApplyCoreAsync(); }
        catch (Exception ex) { MessageBox.Show(this, $"حدث خطأ أثناء المعالجة:\n{ex.Message}", "Error", MessageBoxButtons.OK, MessageBoxIcon.Error); }
        finally { SetBusy(false); }
    }

    private async Task ApplyCoreAsync()
    {
        if (_originalBitmap is null) return;
        MakeupSettings snap = _settings.Clone();
        var sw = Stopwatch.StartNew();
        Bitmap result = await Task.Run(() => MakeupEngine.ApplyMakeup(_originalBitmap, _cachedLandmarks, snap));
        sw.Stop();

        SwapPicture(_picResult, result);
        _lblResultMeta.Text = $"{result.Width} × {result.Height} px • {sw.ElapsedMilliseconds} ms";
        _lblStatus.Text = $"Applied in {sw.ElapsedMilliseconds} ms ({_cachedLandmarks.Count} face) — تم التطبيق بنجاح";
    }

    // إعادة جميع الإعدادات والألوان والشرائط إلى القيم الافتراضية واسترجاع الصورة الأصلية
    private void ResetAll()
    {
        _liveTimer.Stop();
        _suppressEvents = true;
        try
        {
            _settings = MakeupSettings.CreateDefault();
            foreach (EffectUi ui in _effectUis) ui.SyncFromSettings();
            _chkSkinSmooth.Checked = _settings.SkinSmoothingEnabled;
            _trkSkinSmooth.Value = _settings.SkinSmoothingIntensity;
            _lblSkinSmoothVal.Text = $"{_settings.SkinSmoothingIntensity}%";
            _trkContrast.Value = 0;
            _lblContrastVal.Text = "0";
            _chkShowLandmarks.Checked = false;
        }
        finally { _suppressEvents = false; }

        if (_originalBitmap is not null)
        {
            SwapPicture(_picResult, new Bitmap(_originalBitmap));
            _lblResultMeta.Text = $"{_originalBitmap.Width} × {_originalBitmap.Height} px • Reset";
            _lblStatus.Text = "Reset completed — تمت إعادة التعيين بنجاح";
        }
    }

    private void SaveResultImage()
    {
        if (_picResult.Image is null) return;
        string name = string.IsNullOrWhiteSpace(_loadedPath) ? "makeup_result" : Path.GetFileNameWithoutExtension(_loadedPath) + "_makeup";
        using var dlg = new SaveFileDialog { Title = "Save Result — حفظ الصورة", FileName = name, Filter = "PNG (*.png)|*.png|JPEG (*.jpg)|*.jpg|BMP (*.bmp)|*.bmp" };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;

        ImageFormat fmt = Path.GetExtension(dlg.FileName).ToLowerInvariant() switch { ".jpg" or ".jpeg" => ImageFormat.Jpeg, ".bmp" => ImageFormat.Bmp, _ => ImageFormat.Png };
        _picResult.Image.Save(dlg.FileName, fmt);
        _lblStatus.Text = $"Saved: {Path.GetFileName(dlg.FileName)} — تم الحفظ بنجاح";
    }

    private void TriggerLivePreview() { if (_chkLivePreview.Checked && _originalBitmap is not null) { _liveTimer.Stop(); _liveTimer.Start(); } }

    private void SetBusy(bool busy, string? status = null)
    {
        _isBusy = busy;
        Cursor = busy ? Cursors.WaitCursor : Cursors.Default;
        SetBtnState(_btnChoose, !busy, AccentBlue);
        SetBtnState(_btnApply, !busy && _originalBitmap is not null, AccentRose);
        SetBtnState(_btnReset, !busy && _originalBitmap is not null, AccentSlate);
        SetBtnState(_btnSave, !busy && _picResult.Image is not null, AccentEmerald);
        if (!string.IsNullOrEmpty(status)) _lblStatus.Text = status;
    }

    private static Panel CreateCard(int w, int h)
    {
        var p = new Panel { Size = new System.Drawing.Size(w, h), BackColor = Color.White, Padding = new Padding(12, 8, 12, 8), Margin = new Padding(0, 0, 0, 8) };
        p.Paint += DrawBorder; p.Resize += (_, _) => p.Invalidate();
        return p;
    }

    private static Label CardTitle(string text) => new() { Text = text, Dock = DockStyle.Top, Height = 24, ForeColor = TextPrimary, Font = new Font("Segoe UI", 9.5f, FontStyle.Bold) };
    private static void DrawBorder(object? s, PaintEventArgs e) { if (s is Control c) { using var pen = new Pen(BorderCard); e.Graphics.DrawRectangle(pen, 0, 0, c.Width - 1, c.Height - 1); } }
    private static void SwapPicture(PictureBox box, Image img) { Image? old = box.Image; box.Image = img; old?.Dispose(); }

    private static Button MakeActionButton(string text, Color bg, Action onClick)
    {
        var b = new Button { Text = text, Dock = DockStyle.Fill, Margin = new Padding(3), FlatStyle = FlatStyle.Flat, UseCompatibleTextRendering = true, BackColor = bg, ForeColor = Color.White, Font = new Font("Segoe UI", 8.5f, FontStyle.Bold), Cursor = Cursors.Hand };
        b.FlatAppearance.BorderSize = 0;
        b.Click += (_, _) => onClick();
        return b;
    }

    private static void SetBtnState(Button b, bool on, Color bg) { b.Enabled = on; b.BackColor = on ? bg : DisabledBg; b.ForeColor = on ? Color.White : DisabledFg; }

    private void ReleaseManagedResources()
    {
        _liveTimer.Stop(); _liveTimer.Dispose(); _detector.Dispose();
        _originalBitmap?.Dispose(); _picOriginal?.Image?.Dispose(); _picResult?.Image?.Dispose();
    }

    private sealed record EffectUi(Panel Card, CheckBox Check, Panel Swatch, TrackBar Track, Label ValLabel, Action SyncFromSettings);
}
