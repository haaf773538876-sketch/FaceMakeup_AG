using System.Drawing;
using System.Drawing.Imaging;
using OpenCvSharp;
using OpenCvSharp.Extensions;

namespace FaceMakeupApp;

/// <summary>
/// المحرك الرئيسي لمعالجة الصور وتطبيق المكياج عبر المعالم الـ 68 والتنعيم والدمج الشفاف.
/// </summary>
public static class MakeupEngine
{
    private const int ExifOrientationTagId = 0x0112;

    // تحميل الصورة بأمان في الذاكرة دون قفل الملف على القرص مع تصحيح اتجاه EXIF.
    public static Bitmap LoadImageSafely(string filePath)
    {
        using var ms = new MemoryStream(File.ReadAllBytes(filePath));
        using var raw = new Bitmap(ms);
        NormalizeExifOrientation(raw);

        var normalized = new Bitmap(raw.Width, raw.Height, PixelFormat.Format24bppRgb);
        using (Graphics g = Graphics.FromImage(normalized))
        {
            g.DrawImage(raw, 0, 0, raw.Width, raw.Height);
        }
        return normalized;
    }

    // تحويل Bitmap إلى مصفوفة OpenCV بثلاث قنوات لونية BGR.
    public static Mat ToBgrMat(Bitmap bitmap)
    {
        using Mat raw = BitmapConverter.ToMat(bitmap);
        if (raw.Channels() == 3)
        {
            return raw.Clone();
        }

        var bgr = new Mat();
        ColorConversionCodes code = raw.Channels() == 4
            ? ColorConversionCodes.BGRA2BGR
            : ColorConversionCodes.GRAY2BGR;
        Cv2.CvtColor(raw, bgr, code);
        return bgr;
    }

    /// <summary>
    /// تطبيق جميع تأثيرات الشعر والمكياج والتباين وإرجاع الصورة النهائية.
    /// </summary>
    public static Bitmap ApplyMakeup(
        Bitmap sourceBitmap,
        IReadOnlyList<OpenCvSharp.Point[]> facesLandmarks,
        MakeupSettings settings)
    {
        using Mat sourceBgr = ToBgrMat(sourceBitmap);
        using var canvasFloat = new Mat();
        sourceBgr.ConvertTo(canvasFloat, MatType.CV_32FC3);

        foreach (OpenCvSharp.Point[] lm in facesLandmarks)
        {
            if (lm.Length < 68)
            {
                continue;
            }

            // 1) تصفية الوجه وتنعيم البشرة بالمرشح الثنائي مع حفظ حواف الملامح
            SkinSmoothingFilter.ApplyFaceSmoothing(canvasFloat, lm, settings);

            // 2) أحمر الخدود (أساس ناعم على الوجنتين)
            if (settings.BlushEnabled && settings.BlushIntensity > 0)
            {
                using Mat mask = BuildBlushMask(sourceBgr.Size(), lm);
                ApplyMaskedTint(canvasFloat, mask, settings.BlushColor, settings.BlushIntensity / 100f * 0.42f, preserveLuminance: false);
            }

            // 3) ظلال العيون (فوق الجفن العلوي قبل رسم الرموش)
            if (settings.EyeshadowEnabled && settings.EyeshadowIntensity > 0)
            {
                using Mat mask = BuildEyeshadowMask(sourceBgr.Size(), lm);
                ApplyMaskedTint(canvasFloat, mask, settings.EyeshadowColor, settings.EyeshadowIntensity / 100f * 0.68f, preserveLuminance: true);
            }

            // 4) رسم الحاجب (تحديد وتعبئة الحاجبين 17-21 و 22-26)
            if (settings.EyebrowsEnabled && settings.EyebrowsIntensity > 0)
            {
                using Mat mask = BuildEyebrowMask(sourceBgr.Size(), lm);
                ApplyMaskedTint(canvasFloat, mask, settings.EyebrowsColor, settings.EyebrowsIntensity / 100f * 0.72f, preserveLuminance: true);
            }

            // 5) عدسات العين (تلوين القزحية بلطف مع حفظ البؤبؤ واللمعان)
            if (settings.ContactLensEnabled && settings.ContactLensIntensity > 0)
            {
                ApplyContactLenses(canvasFloat, lm, settings.ContactLensColor, settings.ContactLensIntensity / 100f * 0.62f);
            }

            // 6) الرموش الاصطناعية (تُطبّق فوق ظلال العيون لتظهر بوضوح)
            if (settings.EyelashesEnabled && settings.EyelashesIntensity > 0)
            {
                using Mat mask = BuildEyelashesMask(sourceBgr.Size(), lm);
                ApplyMaskedTint(canvasFloat, mask, settings.EyelashesColor, settings.EyelashesIntensity / 100f * 0.78f, preserveLuminance: false);
            }

            // 7) أحمر الشفاه (مضلع الشفاه 48-59 مطروحاً منه فتحة الفم 60-67)
            if (settings.LipstickEnabled && settings.LipstickIntensity > 0)
            {
                using Mat mask = BuildLipstickMask(sourceBgr.Size(), lm);
                ApplyMaskedTint(canvasFloat, mask, settings.LipstickColor, settings.LipstickIntensity / 100f * 0.80f, preserveLuminance: true);
            }
        }

        using var composited = new Mat();
        canvasFloat.ConvertTo(composited, MatType.CV_8UC3);

        // 8) تعديل التباين وفق معادلة المحاضرة 7
        using Mat finalBgr = settings.Contrast != 0
            ? ContrastFilter.ApplyContrast(composited, settings.Contrast)
            : composited.Clone();

        if (settings.ShowLandmarks && facesLandmarks.Count > 0)
        {
            DrawLandmarksOverlay(finalBgr, facesLandmarks);
        }

        return BitmapConverter.ToBitmap(finalBgr);
    }

    // قناع أحمر الشفاه: رسم الشفاه الخارجية ثم طرح فتحة الفم الداخلية لحماية الأسنان.
    private static Mat BuildLipstickMask(OpenCvSharp.Size size, OpenCvSharp.Point[] lm)
    {
        var mask = new Mat(size, MatType.CV_8UC1, Scalar.Black);
        Cv2.FillPoly(mask, new[] { SlicePoints(lm, 48, 59) }, Scalar.All(255), LineTypes.AntiAlias);
        Cv2.FillPoly(mask, new[] { SlicePoints(lm, 60, 67) }, Scalar.Black, LineTypes.AntiAlias);

        int blurK = MakeOdd(Math.Clamp((int)Math.Round(Distance(lm[48], lm[54]) * 0.14), 5, 31));
        Cv2.GaussianBlur(mask, mask, new OpenCvSharp.Size(blurK, blurK), 0);
        return mask;
    }

    // قناع ظلال العيون: مضلع بين الجفن العلوي والحاجب مع حماية مقلة العين الداخلية.
    private static Mat BuildEyeshadowMask(OpenCvSharp.Size size, OpenCvSharp.Point[] lm)
    {
        var mask = new Mat(size, MatType.CV_8UC1, Scalar.Black);
        OpenCvSharp.Point[] rightPoly = BuildEyelidShadePoly(lm[36], lm[37], lm[38], lm[39], lm[17], lm[18], lm[20], lm[21]);
        OpenCvSharp.Point[] leftPoly = BuildEyelidShadePoly(lm[45], lm[44], lm[43], lm[42], lm[26], lm[25], lm[23], lm[22]);
        Cv2.FillPoly(mask, new[] { rightPoly, leftPoly }, Scalar.All(255), LineTypes.AntiAlias);

        OpenCvSharp.Point[][] eyes = { SlicePoints(lm, 36, 41), SlicePoints(lm, 42, 47) };
        Cv2.FillPoly(mask, eyes, Scalar.Black, LineTypes.AntiAlias);

        double eyeW = 0.5 * (Distance(lm[36], lm[39]) + Distance(lm[42], lm[45]));
        int shadeBlur = MakeOdd(Math.Clamp((int)Math.Round(eyeW * 0.45), 7, 51));
        Cv2.GaussianBlur(mask, mask, new OpenCvSharp.Size(shadeBlur, shadeBlur), 0);

        using var protect = new Mat(size, MatType.CV_8UC1, Scalar.All(255));
        Cv2.FillPoly(protect, eyes, Scalar.Black, LineTypes.AntiAlias);
        int protectBlur = MakeOdd(Math.Clamp((int)Math.Round(eyeW * 0.16), 3, 15));
        Cv2.GaussianBlur(protect, protect, new OpenCvSharp.Size(protectBlur, protectBlur), 0);
        Cv2.Multiply(mask, protect, mask, 1.0 / 255.0);
        return mask;
    }

    private static OpenCvSharp.Point[] BuildEyelidShadePoly(
        OpenCvSharp.Point outLid, OpenCvSharp.Point mOut, OpenCvSharp.Point mIn, OpenCvSharp.Point inLid,
        OpenCvSharp.Point outBrow, OpenCvSharp.Point mOutBrow, OpenCvSharp.Point mInBrow, OpenCvSharp.Point inBrow)
    {
        double w = Math.Max(1.0, Distance(outLid, inLid));
        var wing = new OpenCvSharp.Point(
            (int)Math.Round(outLid.X + (outLid.X - inLid.X) * 0.16 + (outBrow.X - outLid.X) * 0.22),
            (int)Math.Round(outLid.Y + (outLid.Y - inLid.Y) * 0.16 + (outBrow.Y - outLid.Y) * 0.22));
        return new[]
        {
            wing,
            LerpPoint(outLid, outBrow, 0.44),
            LerpPoint(mOut, mOutBrow, 0.50),
            LerpPoint(mIn, mInBrow, 0.46),
            LerpPoint(inLid, inBrow, 0.30),
            inLid, mIn, mOut, outLid
        };
    }

    // قناع أحمر الخدود: قطعان ناقصان على الوجنتين مقصوصان داخل حدود الوجه مع تنعيم غاوسي واسع.
    private static Mat BuildBlushMask(OpenCvSharp.Size size, OpenCvSharp.Point[] lm)
    {
        var mask = new Mat(size, MatType.CV_8UC1, Scalar.Black);
        double faceW = Distance(lm[0], lm[16]);
        float angleDeg = (float)(Math.Atan2(lm[45].Y - lm[36].Y, lm[45].X - lm[36].X) * 180.0 / Math.PI);
        var ellipseSize = new Size2f((float)(faceW * 0.22), (float)(faceW * 0.14));

        var rightCheek = new Point2f((float)(0.45 * lm[2].X + 0.55 * lm[31].X), (float)(0.35 * lm[41].Y + 0.65 * lm[31].Y));
        var leftCheek = new Point2f((float)(0.45 * lm[14].X + 0.55 * lm[35].X), (float)(0.35 * lm[46].Y + 0.65 * lm[35].Y));
        Cv2.Ellipse(mask, new RotatedRect(rightCheek, ellipseSize, angleDeg), Scalar.All(255), -1, LineTypes.AntiAlias);
        Cv2.Ellipse(mask, new RotatedRect(leftCheek, ellipseSize, angleDeg), Scalar.All(255), -1, LineTypes.AntiAlias);

        using var faceClip = new Mat(size, MatType.CV_8UC1, Scalar.Black);
        var boundary = SlicePoints(lm, 0, 16).Concat(SlicePoints(lm, 17, 26).Reverse()).ToArray();
        Cv2.FillPoly(faceClip, new[] { boundary }, Scalar.All(255), LineTypes.AntiAlias);
        Cv2.BitwiseAnd(mask, faceClip, mask);

        int blurK = MakeOdd(Math.Clamp((int)Math.Round(faceW * 0.26), 15, 151));
        Cv2.GaussianBlur(mask, mask, new OpenCvSharp.Size(blurK, blurK), 0);
        return mask;
    }

    // قناع رسم الحاجب: مضلع مستدق السماكة من الرأس الداخلي إلى الذيل الخارجي.
    private static Mat BuildEyebrowMask(OpenCvSharp.Size size, OpenCvSharp.Point[] lm)
    {
        var mask = new Mat(size, MatType.CV_8UC1, Scalar.Black);
        DrawSculptedBrow(mask, new[] { lm[21], lm[20], lm[19], lm[18], lm[17] }, lm[39], lm[36]);
        DrawSculptedBrow(mask, new[] { lm[22], lm[23], lm[24], lm[25], lm[26] }, lm[42], lm[45]);

        double avgEyeW = 0.5 * (Distance(lm[36], lm[39]) + Distance(lm[42], lm[45]));
        int blurK = MakeOdd(Math.Clamp((int)Math.Round(avgEyeW * 0.14), 3, 15));
        Cv2.GaussianBlur(mask, mask, new OpenCvSharp.Size(blurK, blurK), 0);
        return mask;
    }

    private static void DrawSculptedBrow(Mat mask, OpenCvSharp.Point[] browPts, OpenCvSharp.Point eyeIn, OpenCvSharp.Point eyeOut)
    {
        double eyeW = Math.Max(10.0, Distance(eyeIn, eyeOut));
        double dx = browPts[^1].X - browPts[0].X;
        double dy = browPts[^1].Y - browPts[0].Y;
        double len = Math.Sqrt(dx * dx + dy * dy);
        if (len < 1e-3)
        {
            return;
        }

        double nx = -dy / len, ny = dx / len;
        if (nx * (0.5 * (eyeIn.X + eyeOut.X) - browPts[2].X) + ny * (0.5 * (eyeIn.Y + eyeOut.Y) - browPts[2].Y) < 0)
        {
            nx = -nx;
            ny = -ny;
        }

        var centers = browPts.Select(p => new Point2d(p.X + nx * eyeW * 0.032, p.Y + ny * eyeW * 0.032)).ToList();
        double tailDx = browPts[^1].X - browPts[^2].X, tailDy = browPts[^1].Y - browPts[^2].Y;
        double tailLen = Math.Max(1.0, Math.Sqrt(tailDx * tailDx + tailDy * tailDy));
        centers.Add(new Point2d(centers[^1].X + tailDx / tailLen * eyeW * 0.06, centers[^1].Y + tailDy / tailLen * eyeW * 0.06));

        const int samples = 18;
        var poly = new OpenCvSharp.Point[samples * 2];
        for (int i = 0; i < samples; i++)
        {
            double t = i / (double)(samples - 1);
            Point2d pt = SamplePolyline(centers, t);
            double r = t < 0.55 ? eyeW * (0.095 - 0.018 * (t / 0.55)) : eyeW * (0.077 - 0.057 * ((t - 0.55) / 0.45));
            poly[i] = new OpenCvSharp.Point((int)Math.Round(pt.X - nx * r), (int)Math.Round(pt.Y - ny * r));
            poly[samples * 2 - 1 - i] = new OpenCvSharp.Point((int)Math.Round(pt.X + nx * r), (int)Math.Round(pt.Y + ny * r));
        }
        Cv2.FillPoly(mask, new[] { poly }, Scalar.All(255), LineTypes.AntiAlias);
    }

    // عدسات العين: تحديد القزحية لكلتا العينين مع حفظ البؤبؤ وبقع اللمعان.
    private static void ApplyContactLenses(Mat canvasFloatBgr, OpenCvSharp.Point[] lm, Color lensColor, float strength)
    {
        using var gray = new Mat();
        Cv2.CvtColor(canvasFloatBgr, gray, ColorConversionCodes.BGR2GRAY);
        ApplySingleEyeLens(canvasFloatBgr, gray, SlicePoints(lm, 36, 41), lensColor, strength);
        ApplySingleEyeLens(canvasFloatBgr, gray, SlicePoints(lm, 42, 47), lensColor, strength);
    }

    private static void ApplySingleEyeLens(Mat canvasFloat, Mat grayFloat, OpenCvSharp.Point[] eyePts, Color lensColor, float strength)
    {
        double eyeW = Distance(eyePts[0], eyePts[3]);
        double eyeH = 0.5 * (Distance(eyePts[1], eyePts[5]) + Distance(eyePts[2], eyePts[4]));
        if (eyeW < 12.0 || eyeH < 3.0)
        {
            return;
        }

        float irisR = (float)Math.Max(4.0, eyeW * 0.205);
        int pad = (int)Math.Ceiling(irisR * 1.6) + 8;
        Point2d rough = new(0.25 * (eyePts[1].X + eyePts[2].X + eyePts[4].X + eyePts[5].X),
                            0.25 * (eyePts[1].Y + eyePts[2].Y + eyePts[4].Y + eyePts[5].Y));

        int minX = Math.Max(0, Math.Min(eyePts[0].X, eyePts[3].X) - pad);
        int maxX = Math.Min(canvasFloat.Width - 1, Math.Max(eyePts[0].X, eyePts[3].X) + pad);
        int minY = Math.Max(0, (int)Math.Floor(rough.Y - irisR * 1.6) - pad);
        int maxY = Math.Min(canvasFloat.Height - 1, (int)Math.Ceiling(rough.Y + irisR * 1.6) + pad);
        var roi = new OpenCvSharp.Rect(minX, minY, maxX - minX + 1, maxY - minY + 1);
        if (roi.Width < 8 || roi.Height < 8)
        {
            return;
        }

        using var roiGray = new Mat(grayFloat, roi).Clone();
        using var roiCanvas = new Mat(canvasFloat, roi);
        OpenCvSharp.Point[] roiEye = eyePts.Select(p => new OpenCvSharp.Point(p.X - roi.X, p.Y - roi.Y)).ToArray();

        Point2d center = LocateIrisCenter(roiGray, roiEye, new Point2d(rough.X - roi.X, rough.Y - roi.Y), eyeW, eyeH);
        var centerPt = new OpenCvSharp.Point((int)Math.Round(center.X), (int)Math.Round(center.Y));

        using var irisMask = new Mat(roi.Size, MatType.CV_8UC1, Scalar.Black);
        Cv2.Circle(irisMask, centerPt, (int)Math.Round(irisR), Scalar.All(255), -1, LineTypes.AntiAlias);
        Cv2.Circle(irisMask, centerPt, Math.Max(2, (int)Math.Round(irisR * 0.36)), Scalar.Black, -1, LineTypes.AntiAlias);
        int edgeBlur = MakeOdd(Math.Clamp((int)Math.Round(irisR * 0.22), 3, 9));
        Cv2.GaussianBlur(irisMask, irisMask, new OpenCvSharp.Size(edgeBlur, edgeBlur), 0);

        using var eyeOpenMask = new Mat(roi.Size, MatType.CV_8UC1, Scalar.Black);
        Cv2.FillPoly(eyeOpenMask, new[] { roiEye }, Scalar.All(255), LineTypes.AntiAlias);
        Cv2.GaussianBlur(eyeOpenMask, eyeOpenMask, new OpenCvSharp.Size(3, 3), 0);
        Cv2.Multiply(irisMask, eyeOpenMask, irisMask, 1.0 / 255.0);

        // الحفاظ على اللمعان الأبيض الطبيعي داخل العين.
        using var catchlightFade = new Mat();
        roiGray.ConvertTo(catchlightFade, MatType.CV_32FC1, -1.0 / 50.0, 215.0 / 50.0);
        using var zero = new Mat(roi.Size, MatType.CV_32FC1, Scalar.All(0.0));
        using var one = new Mat(roi.Size, MatType.CV_32FC1, Scalar.All(1.0));
        Cv2.Max(catchlightFade, zero, catchlightFade);
        Cv2.Min(catchlightFade, one, catchlightFade);

        using var irisFloatMask = new Mat();
        irisMask.ConvertTo(irisFloatMask, MatType.CV_32FC1, 1.0);
        Cv2.Multiply(irisFloatMask, catchlightFade, irisFloatMask);
        irisFloatMask.ConvertTo(irisMask, MatType.CV_8UC1);

        using var sampleRegion = new Mat();
        Cv2.Threshold(irisMask, sampleRegion, 80, 255, ThresholdTypes.Binary);
        double meanIrisGray = Math.Max(42.0, Cv2.Mean(roiGray, sampleRegion).Val0);

        ApplyMaskedTint(roiCanvas, irisMask, lensColor, strength, preserveLuminance: true, referenceMeanGray: meanIrisGray);
    }

    // تحديد مركز البؤبؤ عبر البحث عن أغمق منطقة داخل فتحة العين الوسطى.
    private static Point2d LocateIrisCenter(Mat roiGray, OpenCvSharp.Point[] roiEye, Point2d fallback, double eyeW, double eyeH)
    {
        using var searchMask = new Mat(roiGray.Size(), MatType.CV_8UC1, Scalar.Black);
        Cv2.FillPoly(searchMask, new[] { roiEye }, Scalar.All(255));
        using var kernel = Cv2.GetStructuringElement(MorphShapes.Ellipse, new OpenCvSharp.Size(3, 3));
        Cv2.Erode(searchMask, searchMask, kernel);

        int rx = Math.Max(3, (int)Math.Round(eyeW * 0.16));
        int ry = Math.Max(3, (int)Math.Round(eyeH * 0.36));
        int x = Math.Clamp((int)Math.Round(fallback.X - rx), 0, roiGray.Width - 1);
        int y = Math.Clamp((int)Math.Round(fallback.Y - ry * 0.6), 0, roiGray.Height - 1);
        var box = new OpenCvSharp.Rect(x, y, Math.Clamp(rx * 2, 1, roiGray.Width - x), Math.Clamp((int)Math.Round(ry * 1.6), 1, roiGray.Height - y));

        using var boxMask = new Mat(roiGray.Size(), MatType.CV_8UC1, Scalar.Black);
        Cv2.Rectangle(boxMask, box, Scalar.All(255), -1);
        Cv2.BitwiseAnd(searchMask, boxMask, searchMask);
        if (Cv2.CountNonZero(searchMask) < 4)
        {
            return fallback;
        }

        using var blurred = new Mat();
        Cv2.GaussianBlur(roiGray, blurred, new OpenCvSharp.Size(5, 5), 0);
        Cv2.MinMaxLoc(blurred, out double minVal, out _, out _, out _, searchMask);

        using var darkF = new Mat();
        Cv2.Threshold(blurred, darkF, minVal + 22.0, 255.0, ThresholdTypes.BinaryInv);
        using var darkU8 = new Mat();
        darkF.ConvertTo(darkU8, MatType.CV_8UC1);
        Cv2.BitwiseAnd(darkU8, searchMask, darkU8);

        Moments m = Cv2.Moments(darkU8, binaryImage: true);
        if (m.M00 > 1e-3)
        {
            double cx = m.M10 / m.M00, cy = m.M01 / m.M00;
            if (Math.Abs(cx - fallback.X) <= eyeW * 0.16 && Math.Abs(cy - fallback.Y) <= eyeH * 0.45)
            {
                return new Point2d(cx, cy);
            }
        }
        return fallback;
    }

    // قناع الرموش الاصطناعية: رسم شعيرات منحنية على الجفن العلوي بدقة مضاعفة 2x ثم تصغيرها.
    private static Mat BuildEyelashesMask(OpenCvSharp.Size size, OpenCvSharp.Point[] lm)
    {
        var mask = new Mat(size, MatType.CV_8UC1, Scalar.Black);
        DrawSingleEyeLashes(mask, new[] { lm[39], lm[38], lm[37], lm[36] }, SlicePoints(lm, 36, 41), AveragePoint(lm, 17, 21));
        DrawSingleEyeLashes(mask, new[] { lm[42], lm[43], lm[44], lm[45] }, SlicePoints(lm, 42, 47), AveragePoint(lm, 22, 26));
        return mask;
    }

    private static void DrawSingleEyeLashes(Mat fullMask, OpenCvSharp.Point[] upperLid, OpenCvSharp.Point[] eyeInterior, Point2d browCenter)
    {
        double eyeW = Distance(upperLid[0], upperLid[^1]);
        if (eyeW < 12.0)
        {
            return;
        }

        int pad = (int)Math.Ceiling(eyeW * 0.45);
        int minX = Math.Max(0, eyeInterior.Min(p => p.X) - pad);
        int maxX = Math.Min(fullMask.Width - 1, eyeInterior.Max(p => p.X) + pad);
        int minY = Math.Max(0, eyeInterior.Min(p => p.Y) - pad);
        int maxY = Math.Min(fullMask.Height - 1, eyeInterior.Max(p => p.Y) + pad / 2);
        var roi = new OpenCvSharp.Rect(minX, minY, maxX - minX + 1, maxY - minY + 1);
        if (roi.Width < 10 || roi.Height < 10)
        {
            return;
        }

        const int ss = 2; // مضاعفة الدقة لتلافي تكسّر أطراف الرموش الدقيقة
        using var hiRes = new Mat(roi.Height * ss, roi.Width * ss, MatType.CV_8UC1, Scalar.Black);
        Point2d[] lid = upperLid.Select(p => new Point2d((p.X - roi.X) * ss, (p.Y - roi.Y) * ss)).ToArray();

        double dx = lid[^1].X - lid[0].X, dy = lid[^1].Y - lid[0].Y;
        double axisLen = Math.Max(1.0, Math.Sqrt(dx * dx + dy * dy));
        double ux = dx / axisLen, uy = dy / axisLen;
        double upX = -uy, upY = ux;
        Point2d eyeMid = new(0.5 * (lid[0].X + lid[^1].X), 0.5 * (lid[0].Y + lid[^1].Y));
        Point2d browMid = new((browCenter.X - roi.X) * ss, (browCenter.Y - roi.Y) * ss);
        if (upX * (browMid.X - eyeMid.X) + upY * (browMid.Y - eyeMid.Y) < 0)
        {
            upX = -upX;
            upY = -upY;
        }

        double ssEyeW = eyeW * ss;
        double browClear = Math.Abs(upX * (browMid.X - eyeMid.X) + upY * (browMid.Y - eyeMid.Y));
        double maxLen = Math.Min(ssEyeW * 0.21, Math.Max(ssEyeW * 0.13, browClear * 0.48));

        // خط قاعدة الرموش على امتداد الجفن العلوي لإبراز الكثافة
        for (int i = 0; i < 23; i++)
        {
            double t0 = 0.05 + 0.97 * (i / 23.0), t1 = 0.05 + 0.97 * ((i + 1) / 23.0);
            Point2d a = SampleExtendedLid(lid, ux, uy, ssEyeW, t0);
            Point2d b = SampleExtendedLid(lid, ux, uy, ssEyeW, t1);
            int thick = Math.Max(1, (int)Math.Round(ssEyeW * (0.014 + 0.018 * (i / 22.0))));
            Cv2.Line(hiRes, new OpenCvSharp.Point((int)a.X, (int)a.Y), new OpenCvSharp.Point((int)b.X, (int)b.Y), Scalar.All(235), thick, LineTypes.AntiAlias);
        }

        // رسم 40 شعيرة ناعمة متقاربة تنحني تدريجياً نحو الخارج دون ملامسة الحاجب
        int rootThick = Math.Clamp((int)Math.Round(ssEyeW * 0.012), 2, 3);
        for (int i = 0; i < 40; i++)
        {
            double t = 0.05 + 0.97 * (i / 39.0);
            Point2d root = SampleExtendedLid(lid, ux, uy, ssEyeW, t);
            double wisp = (i % 3 == 0) ? 1.08 : (i % 2 == 0 ? 0.96 : 0.85);
            double env = t < 0.86 ? 0.09 + 0.12 * Math.Sin((t / 0.86) * Math.PI * 0.5) : 0.21 - 0.05 * ((t - 0.86) / 0.16);
            double len = Math.Min(maxLen, ssEyeW * env * wisp);

            double flare = -0.06 + 1.04 * t;
            double dirX = upX + ux * flare, dirY = upY + uy * flare;
            double norm = Math.Max(1e-3, Math.Sqrt(dirX * dirX + dirY * dirY));
            dirX /= norm; dirY /= norm;

            Point2d ctrl = new(root.X + dirX * len * 0.55, root.Y + dirY * len * 0.55);
            Point2d tip = new(root.X + dirX * len + ux * len * (0.18 + 0.18 * t) + upX * len * 0.08,
                              root.Y + dirY * len + uy * len * (0.18 + 0.18 * t) + upY * len * 0.08);

            var prev = new OpenCvSharp.Point((int)root.X, (int)root.Y);
            for (int s = 1; s <= 6; s++)
            {
                double u = s / 6.0, inv = 1.0 - u;
                var next = new OpenCvSharp.Point(
                    (int)Math.Round(inv * inv * root.X + 2 * inv * u * ctrl.X + u * u * tip.X),
                    (int)Math.Round(inv * inv * root.Y + 2 * inv * u * ctrl.Y + u * u * tip.Y));
                Cv2.Line(hiRes, prev, next, Scalar.All(245), s <= 2 ? rootThick : 1, LineTypes.AntiAlias);
                prev = next;
            }
        }

        // مسح فتحة العين الداخلية لحماية القزحية وبياض العين
        OpenCvSharp.Point[] hole = eyeInterior.Select(p => new OpenCvSharp.Point((p.X - roi.X) * ss, (p.Y - roi.Y) * ss + 2)).ToArray();
        Cv2.FillPoly(hiRes, new[] { hole }, Scalar.Black, LineTypes.AntiAlias);

        using var down = new Mat();
        Cv2.Resize(hiRes, down, roi.Size, 0, 0, InterpolationFlags.Area);
        Cv2.GaussianBlur(down, down, new OpenCvSharp.Size(3, 3), 0);
        using var targetRoi = new Mat(fullMask, roi);
        Cv2.Max(targetRoi, down, targetRoi);
    }

    /// <summary>
    /// معادلة الدمج الشفاف الموحّدة: I_out = I_in + alpha * (I_makeup - I_in)
    /// </summary>
    public static void ApplyMaskedTint(
        Mat canvasFloatBgr,
        Mat maskGray,
        Color color,
        float maxAlpha,
        bool preserveLuminance,
        double referenceMeanGray = 128.0)
    {
        if (maxAlpha <= 0f)
        {
            return;
        }

        using var a1 = new Mat();
        maskGray.ConvertTo(a1, MatType.CV_32FC1, maxAlpha / 255.0);
        using var a3 = new Mat();
        Cv2.Merge(new[] { a1, a1, a1 }, a3);

        using var makeupLayer = new Mat(canvasFloatBgr.Size(), MatType.CV_32FC3, new Scalar(color.B, color.G, color.R));

        if (preserveLuminance)
        {
            // تعديل شدة اللون بإضاءة البكسل الأصلية للحفاظ على الملمس الطبيعي واللمعان.
            using var gray = new Mat();
            Cv2.CvtColor(canvasFloatBgr, gray, ColorConversionCodes.BGR2GRAY);
            using var lum = new Mat();
            gray.ConvertTo(lum, MatType.CV_32FC1, 0.45 / Math.Max(32.0, referenceMeanGray), 0.62);

            using var minL = new Mat(canvasFloatBgr.Size(), MatType.CV_32FC1, Scalar.All(0.35));
            using var maxL = new Mat(canvasFloatBgr.Size(), MatType.CV_32FC1, Scalar.All(1.45));
            Cv2.Max(lum, minL, lum);
            Cv2.Min(lum, maxL, lum);

            using var lum3 = new Mat();
            Cv2.Merge(new[] { lum, lum, lum }, lum3);
            Cv2.Multiply(makeupLayer, lum3, makeupLayer);
            using var maxRgb = new Mat(makeupLayer.Size(), MatType.CV_32FC3, new Scalar(255.0, 255.0, 255.0));
            Cv2.Min(makeupLayer, maxRgb, makeupLayer);
        }

        using var diff = new Mat();
        Cv2.Subtract(makeupLayer, canvasFloatBgr, diff);
        using var weighted = new Mat();
        Cv2.Multiply(a3, diff, weighted);
        Cv2.Add(canvasFloatBgr, weighted, canvasFloatBgr);
    }

    // رسم النقاط الـ 68 للمساعدة في العرض والمناقشة العلمية.
    private static void DrawLandmarksOverlay(Mat bgr, IReadOnlyList<OpenCvSharp.Point[]> faces)
    {
        int r = Math.Clamp(Math.Max(bgr.Width, bgr.Height) / 300, 2, 5);
        foreach (OpenCvSharp.Point[] lm in faces)
        {
            foreach (OpenCvSharp.Point pt in lm)
            {
                Cv2.Circle(bgr, pt, r, new Scalar(0, 255, 160), -1, LineTypes.AntiAlias);
            }
        }
    }

    private static Point2d SampleExtendedLid(Point2d[] lid, double ux, double uy, double ssW, double t) =>
        t <= 1.0 ? SamplePolyline(lid, t) : new Point2d(lid[^1].X + ux * (t - 1.0) * ssW * 0.25, lid[^1].Y + uy * (t - 1.0) * ssW * 0.25);

    private static Point2d SamplePolyline(IReadOnlyList<Point2d> pts, double t)
    {
        if (t <= 0.0) return pts[0];
        if (t >= 1.0) return pts[^1];
        double scaled = t * (pts.Count - 1);
        int i = Math.Min(pts.Count - 2, (int)Math.Floor(scaled));
        double lt = scaled - i;
        return new Point2d(pts[i].X + (pts[i + 1].X - pts[i].X) * lt, pts[i].Y + (pts[i + 1].Y - pts[i].Y) * lt);
    }

    private static OpenCvSharp.Point[] SlicePoints(OpenCvSharp.Point[] src, int s, int e) => src[s..(e + 1)];
    private static OpenCvSharp.Point LerpPoint(OpenCvSharp.Point a, OpenCvSharp.Point b, double t) =>
        new((int)Math.Round(a.X + (b.X - a.X) * t), (int)Math.Round(a.Y + (b.Y - a.Y) * t));
    private static Point2d AveragePoint(OpenCvSharp.Point[] pts, int s, int e) =>
        new(pts[s..(e + 1)].Average(p => p.X), pts[s..(e + 1)].Average(p => p.Y));
    public static double Distance(OpenCvSharp.Point a, OpenCvSharp.Point b) => Math.Sqrt((a.X - b.X) * (double)(a.X - b.X) + (a.Y - b.Y) * (double)(a.Y - b.Y));
    public static int MakeOdd(int v) => v % 2 == 0 ? v + 1 : v;

    private static void NormalizeExifOrientation(Image image)
    {
        if (!image.PropertyIdList.Contains(ExifOrientationTagId)) return;
        byte[]? val = image.GetPropertyItem(ExifOrientationTagId)?.Value;
        if (val is null || val.Length < 2) return;
        RotateFlipType flip = BitConverter.ToUInt16(val, 0) switch
        {
            2 => RotateFlipType.RotateNoneFlipX,
            3 => RotateFlipType.Rotate180FlipNone,
            4 => RotateFlipType.Rotate180FlipX,
            5 => RotateFlipType.Rotate90FlipX,
            6 => RotateFlipType.Rotate90FlipNone,
            7 => RotateFlipType.Rotate270FlipX,
            8 => RotateFlipType.Rotate270FlipNone,
            _ => RotateFlipType.RotateNoneFlipNone
        };
        if (flip != RotateFlipType.RotateNoneFlipNone)
        {
            image.RotateFlip(flip);
            image.RemovePropertyItem(ExifOrientationTagId);
        }
    }
}
