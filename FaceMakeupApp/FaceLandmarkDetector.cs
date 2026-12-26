using System.Runtime.InteropServices;
using DlibDotNet;
using OpenCvSharp;

namespace FaceMakeupApp;

/// <summary>
/// كاشف الوجوه واستخراج 68 نقطة معالم للوجه باستخدام مكتبة DlibDotNet.
/// </summary>
public sealed class FaceLandmarkDetector : IDisposable
{
    private const string ModelFileName = "shape_predictor_68_face_landmarks.dat";
    private readonly object _syncLock = new();
    private FrontalFaceDetector? _faceDetector;
    private ShapePredictor? _shapePredictor;
    private bool _disposed;

    public string? ModelPath { get; private set; }
    public bool IsInitialized => _faceDetector is not null && _shapePredictor is not null;

    // البحث عن ملف النموذج في مجلد التشغيل أو مجلد Models بالمشروع.
    public static string ResolveModelPath()
    {
        string[] candidates =
        {
            Path.Combine(AppContext.BaseDirectory, "Models", ModelFileName),
            Path.Combine(AppContext.BaseDirectory, ModelFileName),
            Path.Combine(Environment.CurrentDirectory, "Models", ModelFileName),
            Path.Combine(Environment.CurrentDirectory, "FaceMakeupApp", "Models", ModelFileName)
        };
        return candidates.FirstOrDefault(File.Exists) ?? candidates[0];
    }

    // تحميل كاشف الوجه ونموذج الـ 68 نقطة مرة واحدة في الذاكرة.
    public void Initialize()
    {
        lock (_syncLock)
        {
            if (_disposed)
            {
                throw new ObjectDisposedException(nameof(FaceLandmarkDetector));
            }
            if (IsInitialized)
            {
                return;
            }

            string path = ResolveModelPath();
            if (!File.Exists(path))
            {
                throw new FileNotFoundException($"ملف النموذج غير موجود في: {path}", path);
            }

            _faceDetector = Dlib.GetFrontalFaceDetector();
            // القراءة عبر مصفوفة بايتات لتجنب مشاكل المسارات العربية في Dlib.
            _shapePredictor = ShapePredictor.Deserialize(File.ReadAllBytes(path));
            ModelPath = path;
        }
    }

    /// <summary>
    /// استخراج مصفوفة 68 نقطة لكل وجه مكتشف داخل الصورة مع إرجاع الإحداثيات بالحجم الأصلي.
    /// </summary>
    public IReadOnlyList<OpenCvSharp.Point[]> DetectLandmarks(Mat bgrImage)
    {
        if (bgrImage.Empty())
        {
            return Array.Empty<OpenCvSharp.Point[]>();
        }
        if (!IsInitialized)
        {
            Initialize();
        }

        // تحجيم الصور الكبيرة مؤقتاً (حد أقصى 900px) لتسريع الكشف، وتكبير الصور الصغيرة.
        int maxDim = Math.Max(bgrImage.Width, bgrImage.Height);
        double scale = maxDim > 900 ? 900.0 / maxDim : (maxDim < 400 ? 2.0 : 1.0);

        lock (_syncLock)
        {
            if (_disposed || _faceDetector is null || _shapePredictor is null)
            {
                return Array.Empty<OpenCvSharp.Point[]>();
            }

            IReadOnlyList<OpenCvSharp.Point[]> faces = DetectWithScale(bgrImage, scale);
            // في حال عدم العثور على وجه عند التصغير، نعيد المحاولة بالدقة الأصلية.
            return faces.Count == 0 && scale < 0.99 ? DetectWithScale(bgrImage, 1.0) : faces;
        }
    }

    private IReadOnlyList<OpenCvSharp.Point[]> DetectWithScale(Mat bgrImage, double scale)
    {
        using Mat workMat = Math.Abs(scale - 1.0) > 1e-3
            ? bgrImage.Resize(new OpenCvSharp.Size(), scale, scale, scale < 1.0 ? InterpolationFlags.Area : InterpolationFlags.Linear)
            : bgrImage.Clone();

        // تحويل الصورة من BGR إلى RGB لأن Dlib يتطلب ترتيب قنوات RGB.
        using var rgbMat = new Mat();
        Cv2.CvtColor(workMat, rgbMat, ColorConversionCodes.BGR2RGB);

        byte[] rgbBytes = new byte[rgbMat.Rows * (int)rgbMat.Step()];
        Marshal.Copy(rgbMat.Data, rgbBytes, 0, rgbBytes.Length);

        using var dlibImg = Dlib.LoadImageData<RgbPixel>(
            ImagePixelFormat.Rgb, rgbBytes, (uint)rgbMat.Rows, (uint)rgbMat.Cols, (uint)rgbMat.Step());

        DlibDotNet.Rectangle[] rects = _faceDetector!.Operator(dlibImg);
        var results = new List<OpenCvSharp.Point[]>(rects.Length);

        foreach (DlibDotNet.Rectangle rect in rects)
        {
            using FullObjectDetection shape = _shapePredictor!.Detect(dlibImg, rect);
            if (shape.Parts < 68)
            {
                continue;
            }

            var points = new OpenCvSharp.Point[68];
            for (uint i = 0; i < 68; i++)
            {
                DlibDotNet.Point pt = shape.GetPart(i);
                points[i] = new OpenCvSharp.Point(
                    Math.Clamp((int)Math.Round(pt.X / scale), 0, bgrImage.Width - 1),
                    Math.Clamp((int)Math.Round(pt.Y / scale), 0, bgrImage.Height - 1));
            }
            results.Add(points);
        }

        return results;
    }

    public void Dispose()
    {
        lock (_syncLock)
        {
            if (_disposed)
            {
                return;
            }
            _disposed = true;
            _shapePredictor?.Dispose();
            _faceDetector?.Dispose();
            _shapePredictor = null;
            _faceDetector = null;
        }
    }
}
