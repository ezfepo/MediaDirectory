using Windows.Graphics.Imaging;
using Windows.Media.FaceAnalysis;
using Windows.Media.Ocr;
using Windows.Storage;
using Windows.Storage.Streams;

namespace MediaDirectory;

/// <param name="FaceCount">Faces found by the Windows face detector.</param>
/// <param name="TextCharacters">Letters/digits found by Windows OCR.</param>
internal sealed record ClassifierResult(int FaceCount, int TextCharacters)
{
    /// <summary>Text needed to call a picture without faces a flyer/meme/screenshot.</summary>
    public const int TextThresholdWithoutFaces = 60;

    /// <summary>Text needed when there are faces (ads and memes with people in them).</summary>
    public const int TextThresholdWithFaces = 250;

    /// <summary>
    /// Some text but below <see cref="TextThresholdWithoutFaces"/>: a picture without faces in this
    /// range is often a short chat screenshot or a small-print flyer, so it goes to review.
    /// </summary>
    public const int TextGreyZoneWithoutFaces = 20;

    public bool IsInTextGreyZone => FaceCount == 0 &&
        TextCharacters >= TextGreyZoneWithoutFaces && TextCharacters < TextThresholdWithoutFaces;

    public bool IsFlyerOrMeme => FaceCount == 0
        ? TextCharacters >= TextThresholdWithoutFaces
        : TextCharacters >= TextThresholdWithFaces;

    public override string ToString() => $"{FaceCount} face(s), {TextCharacters} text characters";
}

/// <summary>
/// Fine-grained, fully local classifier built on Windows' own face detection and OCR engines
/// (no model downloads, nothing leaves the PC). Pictures with no faces and a lot of text are
/// almost always flyers, ads, memes or screenshots of chats.
/// </summary>
internal sealed class ContentClassifier : IContentReader
{
    private const uint MaxAnalysisSide = 2000;

    private readonly FaceDetector _faceDetector;
    private readonly OcrEngine _ocrEngine;

    private ContentClassifier(FaceDetector faceDetector, OcrEngine ocrEngine)
    {
        _faceDetector = faceDetector;
        _ocrEngine = ocrEngine;
    }

    /// <summary>Returns null when face detection or OCR isn't available on this Windows install.</summary>
    public static async Task<ContentClassifier?> TryCreateAsync()
    {
        try
        {
            if (!FaceDetector.IsSupported)
            {
                return null;
            }

            OcrEngine? ocr = OcrEngine.TryCreateFromUserProfileLanguages()
                ?? OcrEngine.TryCreateFromLanguage(new Windows.Globalization.Language("en-US"));
            if (ocr is null)
            {
                return null;
            }

            FaceDetector faceDetector = await FaceDetector.CreateAsync();
            return new ContentClassifier(faceDetector, ocr);
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>Letters and digits in an encoded picture (a frame of a video); null when it can't be decoded.</summary>
    public async Task<int?> CountTextAsync(byte[] picture)
    {
        try
        {
            using var memory = new MemoryStream(picture);
            using IRandomAccessStream stream = memory.AsRandomAccessStream();
            BitmapDecoder decoder = await BitmapDecoder.CreateAsync(stream);
            using SoftwareBitmap color = await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied);
            return CountText(await _ocrEngine.RecognizeAsync(color));
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static int CountText(OcrResult ocr) =>
        ocr.Lines.Sum(line => line.Words.Sum(word => word.Text.Count(char.IsLetterOrDigit)));

    /// <summary>Returns null if the image can't be decoded (e.g. HEIC without the codec installed).</summary>
    public async Task<ClassifierResult?> AnalyzeAsync(string filePath)
    {
        try
        {
            StorageFile file = await StorageFile.GetFileFromPathAsync(Path.GetFullPath(filePath));
            using IRandomAccessStream stream = await file.OpenAsync(FileAccessMode.Read);
            BitmapDecoder decoder = await BitmapDecoder.CreateAsync(stream);

            uint longestSide = Math.Max(decoder.OrientedPixelWidth, decoder.OrientedPixelHeight);
            uint maxSide = Math.Min(MaxAnalysisSide, OcrEngine.MaxImageDimension);
            double scale = longestSide > maxSide ? (double)maxSide / longestSide : 1.0;

            var transform = new BitmapTransform
            {
                ScaledWidth = Math.Max(1u, (uint)(decoder.PixelWidth * scale)),
                ScaledHeight = Math.Max(1u, (uint)(decoder.PixelHeight * scale)),
                InterpolationMode = BitmapInterpolationMode.Fant,
            };

            using SoftwareBitmap color = await decoder.GetSoftwareBitmapAsync(
                BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, transform,
                ExifOrientationMode.RespectExifOrientation, ColorManagementMode.DoNotColorManage);

            int textCharacters = CountText(await _ocrEngine.RecognizeAsync(color));

            using SoftwareBitmap gray = SoftwareBitmap.Convert(color, BitmapPixelFormat.Gray8);
            IList<DetectedFace> faces = await _faceDetector.DetectFacesAsync(gray);

            return new ClassifierResult(faces.Count, textCharacters);
        }
        catch (Exception)
        {
            return null;
        }
    }
}
