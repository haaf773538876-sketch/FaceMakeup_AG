using System.Runtime.InteropServices;
using OpenCvSharp;

namespace FaceMakeupApp;

/// <summary>
/// تعديل التباين وفق معادلة المحاضرة 7 مع تقييد القيم ضمن المجال [0..255].
/// </summary>
public static class ContrastFilter
{
    // معادلة معامل التباين: F = (259 * (C + 255)) / (255 * (259 - C))
    public static double ComputeContrastFactor(int contrast)
    {
        int c = Math.Clamp(contrast, -255, 255);
        return (259.0 * (c + 255.0)) / (255.0 * (259.0 - c));
    }

    // تقييد قيمة البكسل ضمن نطاق البايت الصحيح [0..255] لمنع التجاوز (Overflow).
    public static byte ClampToByte(double value) =>
        value <= 0.0 ? (byte)0 : value >= 255.0 ? (byte)255 : (byte)Math.Round(value);

    // بناء جدول بحث (LUT) من 256 قيمة لتسريع الحساب على كامل الصورة.
    public static byte[] BuildLookupTable(int contrast)
    {
        double factor = ComputeContrastFactor(contrast);
        var lut = new byte[256];
        for (int i = 0; i < 256; i++)
        {
            lut[i] = ClampToByte(factor * (i - 128.0) + 128.0);
        }
        return lut;
    }

    // تطبيق جدول البحث على القنوات اللونية BGR عبر دالة OpenCV السريعة Cv2.LUT.
    public static Mat ApplyContrast(Mat bgrSource, int contrast)
    {
        if (contrast == 0)
        {
            return bgrSource.Clone();
        }

        byte[] lutData = BuildLookupTable(contrast);
        using var lutMat = new Mat(1, 256, MatType.CV_8UC1);
        Marshal.Copy(lutData, 0, lutMat.Data, lutData.Length);

        var destination = new Mat();
        Cv2.LUT(bgrSource, lutMat, destination);
        return destination;
    }
}
