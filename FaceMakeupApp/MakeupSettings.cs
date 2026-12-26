namespace FaceMakeupApp;

/// <summary>
/// يحتوي على الإعدادات الافتراضية المتوازنة للمكياج وتصفية الوجه والتباين.
/// </summary>
public sealed class MakeupSettings
{
    public bool SkinSmoothingEnabled { get; set; } = true;
    public int SkinSmoothingIntensity { get; set; } = 60;

    // أحمر شفاه وردي دافئ ناعم يناسب البشرة الحنطية الفاتحة
    public bool LipstickEnabled { get; set; } = true;
    public Color LipstickColor { get; set; } = Color.FromArgb(166, 68, 76);
    public int LipstickIntensity { get; set; } = 45;

    // ظلال عيون برونزية/دافئة ناعمة تبرز العيون العسلية
    public bool EyeshadowEnabled { get; set; } = true;
    public Color EyeshadowColor { get; set; } = Color.FromArgb(124, 80, 68);
    public int EyeshadowIntensity { get; set; } = 34;

    // أحمر خدود خوخي وردي خفيف لإشراقة طبيعية
    public bool BlushEnabled { get; set; } = true;
    public Color BlushColor { get; set; } = Color.FromArgb(208, 118, 102);
    public int BlushIntensity { get; set; } = 32;

    // تحديد لطيف للحاجبين الداكنين بدون تغميق مبالغ فيه
    public bool EyebrowsEnabled { get; set; } = true;
    public Color EyebrowsColor { get; set; } = Color.FromArgb(46, 36, 32);
    public int EyebrowsIntensity { get; set; } = 25;

    // عدسات عسلي-زيتوني طبيعية متناغمة مع البشرة والعيون
    public bool ContactLensEnabled { get; set; } = true;
    public Color ContactLensColor { get; set; } = Color.FromArgb(98, 128, 86);
    public int ContactLensIntensity { get; set; } = 40;

    // رموش ناعمة بكثافة متزنة
    public bool EyelashesEnabled { get; set; } = true;
    public Color EyelashesColor { get; set; } = Color.FromArgb(20, 18, 22);
    public int EyelashesIntensity { get; set; } = 55;

    /// <summary>قيمة التباين بين -100 و +100 (القيمة 0 تعني بدون تعديل).</summary>
    public int Contrast { get; set; } = 0;

    /// <summary>عرض أو إخفاء النقاط الـ 68 المكتشفة على الصورة الناتجة.</summary>
    public bool ShowLandmarks { get; set; } = false;

    public MakeupSettings Clone() => (MakeupSettings)MemberwiseClone();
    public static MakeupSettings CreateDefault() => new();
}
