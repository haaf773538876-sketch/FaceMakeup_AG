using OpenCvSharp;

namespace FaceMakeupApp;

/// <summary>
/// تصفية الوجه وتنعيم البشرة مع الحفاظ على حواف الملامح باستخدام المرشح الثنائي (Bilateral Filter).
/// </summary>
public static class SkinSmoothingFilter
{
    public static void ApplyFaceSmoothing(
        Mat canvasFloatBgr,
        OpenCvSharp.Point[] lm,
        MakeupSettings settings)
    {
        if (!settings.SkinSmoothingEnabled || settings.SkinSmoothingIntensity <= 0 || lm.Length < 68)
        {
            return;
        }

        double fw = MakeupEngine.Distance(lm[0], lm[16]);
        double browTopY = Math.Min(lm[19].Y, lm[24].Y);
        double fh = Math.Max(40.0, lm[8].Y - browTopY);
        double cx = 0.5 * (lm[0].X + lm[16].X);

        // تحديد منطقة قص الوجه (ROI) لتسريع المعالجة دون المساس ببقية الصورة
        int pad = (int)(fw * 0.14);
        int x0 = Math.Max(0, lm.Min(p => p.X) - pad);
        int x1 = Math.Min(canvasFloatBgr.Width - 1, lm.Max(p => p.X) + pad);
        int y0 = Math.Max(0, (int)Math.Floor(browTopY - fh * 0.42));
        int y1 = Math.Min(canvasFloatBgr.Height - 1, lm[8].Y + (int)(fh * 0.48));
        var roi = new OpenCvSharp.Rect(x0, y0, x1 - x0 + 1, y1 - y0 + 1);
        if (roi.Width < 24 || roi.Height < 24)
        {
            return;
        }

        using var roiCanvas = new Mat(canvasFloatBgr, roi);
        using var roiU8 = new Mat();
        roiCanvas.ConvertTo(roiU8, MatType.CV_8UC3);

        // تحجيم مؤقت لعرض الوجه (حد أقصى 420px) لتنفيذ BilateralFilter بسرعة عالية وإزالة التبقعات
        double scale = roi.Width > 420 ? 420.0 / roi.Width : 1.0;
        using Mat smallFace = Math.Abs(scale - 1.0) > 1e-3
            ? roiU8.Resize(new OpenCvSharp.Size(), scale, scale, InterpolationFlags.Area)
            : roiU8.Clone();

        float strength = settings.SkinSmoothingIntensity / 100f;
        double sigma = 22.0 + 34.0 * strength;
        using var filteredSmall = new Mat();
        Cv2.BilateralFilter(smallFace, filteredSmall, 9, sigma, sigma);

        using var smoothedU8 = Math.Abs(scale - 1.0) > 1e-3
            ? filteredSmall.Resize(roi.Size, 0, 0, InterpolationFlags.Linear)
            : filteredSmall.Clone();

        using var smoothedF = new Mat();
        smoothedU8.ConvertTo(smoothedF, MatType.CV_32FC3);

        // إرجاع جزء بسيط جداً (16%) من مسام البشرة الطبيعية لمنع المظهر البلاستيكي
        using var fineBlur = new Mat();
        Cv2.GaussianBlur(roiCanvas, fineBlur, new OpenCvSharp.Size(5, 5), 0);
        using var highFreq = new Mat();
        Cv2.Subtract(roiCanvas, fineBlur, highFreq);
        Cv2.AddWeighted(smoothedF, 1.0, highFreq, 0.16, 0.0, smoothedF);

        // بناء قناع بشرة الوجه والرقبة مع استبعاد العينين والحاجبين والشفاه وفتحات الأنف
        using Mat skinMask = BuildFaceSkinMask(roi, lm, cx, fw, fh, browTopY);

        using var alpha1 = new Mat();
        skinMask.ConvertTo(alpha1, MatType.CV_32FC1, (strength * 0.82) / 255.0);
        using var alpha3 = new Mat();
        Cv2.Merge(new[] { alpha1, alpha1, alpha1 }, alpha3);

        using var diff = new Mat();
        Cv2.Subtract(smoothedF, roiCanvas, diff);
        using var weighted = new Mat();
        Cv2.Multiply(alpha3, diff, weighted);
        Cv2.Add(roiCanvas, weighted, roiCanvas);
    }

    private static Mat BuildFaceSkinMask(
        OpenCvSharp.Rect roi,
        OpenCvSharp.Point[] lm,
        double cx,
        double fw,
        double fh,
        double browTopY)
    {
        var mask = new Mat(roi.Size, MatType.CV_8UC1, Scalar.Black);
        OpenCvSharp.Point ToLocal(OpenCvSharp.Point p) => new(p.X - roi.X, p.Y - roi.Y);

        // 1) مضلع الوجه كاملاً من الفك إلى الجبهة + منطقة الرقبة أسفل الذقن
        var facePoly = new List<OpenCvSharp.Point>(26);
        for (int i = 0; i <= 16; i++)
        {
            facePoly.Add(ToLocal(lm[i]));
        }
        double foreheadY = browTopY - fh * 0.34;
        for (int i = 0; i <= 6; i++)
        {
            double t = 1.0 - 2.0 * i / 6.0;
            facePoly.Add(new OpenCvSharp.Point(
                (int)(cx + t * fw * 0.45) - roi.X,
                (int)(foreheadY + t * t * Math.Abs(lm[19].Y - foreheadY) * 0.40) - roi.Y));
        }
        Cv2.FillPoly(mask, new[] { facePoly.ToArray() }, Scalar.All(255), LineTypes.AntiAlias);

        // 2) إضافة الرقبة بنعومة لتوحيد صفاء البشرة بين الوجه والعنق
        var neckPoly = new[]
        {
            ToLocal(lm[5]), ToLocal(lm[6]), ToLocal(lm[7]), ToLocal(lm[8]),
            ToLocal(lm[9]), ToLocal(lm[10]), ToLocal(lm[11]),
            new OpenCvSharp.Point(lm[11].X - roi.X, Math.Min(roi.Height - 1, lm[8].Y - roi.Y + (int)(fh * 0.40))),
            new OpenCvSharp.Point(lm[5].X - roi.X, Math.Min(roi.Height - 1, lm[8].Y - roi.Y + (int)(fh * 0.40)))
        };
        Cv2.FillPoly(mask, new[] { neckPoly }, Scalar.All(220), LineTypes.AntiAlias);

        // 3) استبعاد العينين والحاجبين والشفاه وأسفل الأنف للحفاظ على حدة التفاصيل
        OpenCvSharp.Point[][] protectFeatures =
        {
            lm[36..42].Select(ToLocal).ToArray(),
            lm[42..48].Select(ToLocal).ToArray(),
            lm[17..22].Select(ToLocal).ToArray(),
            lm[22..27].Select(ToLocal).ToArray(),
            lm[48..60].Select(ToLocal).ToArray(),
            lm[31..36].Select(ToLocal).ToArray()
        };
        Cv2.FillPoly(mask, protectFeatures, Scalar.Black, LineTypes.AntiAlias);

        // توسيع منطقة الحماية حول العينين والشفاه عبر تنعيم غاوسي متدرج
        int blurK = MakeupEngine.MakeOdd(Math.Clamp((int)Math.Round(fw * 0.085), 9, 31));
        Cv2.GaussianBlur(mask, mask, new OpenCvSharp.Size(blurK, blurK), 0);
        return mask;
    }
}
