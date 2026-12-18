using Android.Gms.Extensions;
using Android.Graphics;
using Android.Runtime;
using Java.Net;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.Arm;
using Xamarin.Google.MLKit.Vision.Barcode.Common;
using Xamarin.Google.MLKit.Vision.BarCode;
using Xamarin.Google.MLKit.Vision.Common;

using Image = Android.Media.Image;
using Paint = Android.Graphics.Paint;
using Size = Android.Util.Size;

namespace BarcodeScanning;

public static partial class Methods
{
    public static async Task<IReadOnlySet<BarcodeResult>> ScanFromImageAsync(byte[] imageArray)
        => await ProcessBitmapAsync(await BitmapFactory.DecodeByteArrayAsync(imageArray, 0, imageArray.Length));
    public static async Task<IReadOnlySet<BarcodeResult>> ScanFromImageAsync(FileResult file)
        => await ProcessBitmapAsync(await BitmapFactory.DecodeStreamAsync(await file.OpenReadAsync()));
    public static async Task<IReadOnlySet<BarcodeResult>> ScanFromImageAsync(string url)
        => await ProcessBitmapAsync(await BitmapFactory.DecodeStreamAsync(new URL(url).OpenStream()));
    public static async Task<IReadOnlySet<BarcodeResult>> ScanFromImageAsync(Stream stream)
        => await ProcessBitmapAsync(await BitmapFactory.DecodeStreamAsync(stream));
    private static async Task<IReadOnlySet<BarcodeResult>> ProcessBitmapAsync(Bitmap? bitmap)
    {
        var barcodeResults = new HashSet<BarcodeResult>();

        if (bitmap is null)
            return barcodeResults;
        
        using var scanner = Xamarin.Google.MLKit.Vision.BarCode.BarcodeScanning.GetClient(new BarcodeScannerOptions.Builder()
            .SetBarcodeFormats(Barcode.FormatAllFormats)
            .Build());

        using var image = InputImage.FromBitmap(bitmap, 0);
        using var results = await scanner.Process(image);
        ProcessBarcodeResult(results, barcodeResults);

        using var invertedBitmap = Bitmap.CreateBitmap(bitmap.Height, bitmap.Width, bitmap.GetConfig());
        using var canvas = new Canvas(invertedBitmap);
        using var paint = new Paint();
        using var matrixInvert = new ColorMatrix();

        matrixInvert.Set(
        [
            -1.0f,  0.0f,  0.0f, 0.0f, 255.0f,
			 0.0f, -1.0f,  0.0f, 0.0f, 255.0f,
			 0.0f,  0.0f, -1.0f, 0.0f, 255.0f,
			 0.0f,  0.0f,  0.0f, 1.0f, 0.0f
        ]);

        using var filter = new ColorMatrixColorFilter(matrixInvert);
        paint.SetColorFilter(filter);
        canvas.DrawBitmap(bitmap, 0, 0, paint);

        using var invertedImage = InputImage.FromBitmap(invertedBitmap, 0);
        using var invertedResults = await scanner.Process(invertedImage);
        ProcessBarcodeResult(invertedResults, barcodeResults);

        return barcodeResults;
    }
    
    private static void ProcessBarcodeResult(Java.Lang.Object? inputResults, HashSet<BarcodeResult> outputResults)
    {
        if (inputResults is not JavaList javaList)
            return;

        foreach (Barcode barcode in javaList)
        {
            if (barcode is null)
                continue;
            if (string.IsNullOrEmpty(barcode.DisplayValue) && string.IsNullOrEmpty(barcode.RawValue))
                continue;

            outputResults.Add(barcode.AsBarcodeResult());
        }
    }

    internal static unsafe void InvertLuminance(Image image)
    {
        if (image.GetPlanes() is not [var luminance, ..])
            return;

        var buffer = luminance.Buffer;
        if (buffer is null || !buffer.IsDirect || buffer.IsReadOnly)
            return;

        var data = (byte*)buffer.GetDirectBufferAddress();
        if (data != null)
            InvertBytes(data, buffer.Capacity());
    }

    private static unsafe void InvertBytes(byte* data, int length)
    {
        if (length < 16)
        {
            for (int j = 0; j < length; j++)
                data[j] = (byte)~data[j];
            return;
        }

        // Capture the last 16 bytes before the loops modify them
        var tail = Vector128.Load(data + length - 16);
        int i = 0;

        if (AdvSimd.Arm64.IsSupported)
        {
            for (; i <= length - 64; i += 64)
            {
                var (a, b) = AdvSimd.Arm64.LoadPairVector128(data + i);
                var (c, d) = AdvSimd.Arm64.LoadPairVector128(data + i + 32);

                AdvSimd.Arm64.StorePair(data + i, ~a, ~b);
                AdvSimd.Arm64.StorePair(data + i + 32, ~c, ~d);
            }
        }
        else
        {
            // Portable path (x86 emulator, 32-bit ARM, etc.)
            for (; i <= length - 64; i += 64)
            {
                (~Vector128.Load(data + i)).Store(data + i);
                (~Vector128.Load(data + i + 16)).Store(data + i + 16);
                (~Vector128.Load(data + i + 32)).Store(data + i + 32);
                (~Vector128.Load(data + i + 48)).Store(data + i + 48);
            }
        }

        // Remaining full 16-byte blocks
        for (; i <= length - 16; i += 16)
            (~Vector128.Load(data + i)).Store(data + i);

        // Overlapping store of the inverse of the ORIGINAL last 16 bytes,
        // which covers the 0-15 byte remainder without a scalar loop
        (~tail).Store(data + length - 16);
    }

    internal static BarcodeTypes ConvertBarcodeResultTypes(int barcodeValueType)
    {
        return barcodeValueType switch
        {
            Barcode.TypeCalendarEvent => BarcodeTypes.CalendarEvent,
            Barcode.TypeContactInfo => BarcodeTypes.ContactInfo,
            Barcode.TypeDriverLicense => BarcodeTypes.DriversLicense,
            Barcode.TypeEmail => BarcodeTypes.Email,
            Barcode.TypeGeo => BarcodeTypes.GeographicCoordinates,
            Barcode.TypeIsbn => BarcodeTypes.Isbn,
            Barcode.TypePhone => BarcodeTypes.Phone,
            Barcode.TypeProduct => BarcodeTypes.Product,
            Barcode.TypeSms => BarcodeTypes.Sms,
            Barcode.TypeText => BarcodeTypes.Text,
            Barcode.TypeUrl => BarcodeTypes.Url,
            Barcode.TypeWifi => BarcodeTypes.WiFi,
            _ => BarcodeTypes.Unknown
        };
    }

    internal static int ConvertBarcodeFormats(BarcodeFormats barcodeFormats)
    {
        var formats = Barcode.FormatAllFormats;

        if (barcodeFormats.HasFlag(BarcodeFormats.Code128))
            formats |= Barcode.FormatCode128;
        if (barcodeFormats.HasFlag(BarcodeFormats.Code39))
            formats |= Barcode.FormatCode39;
        if (barcodeFormats.HasFlag(BarcodeFormats.Code93))
            formats |= Barcode.FormatCode93;
        if (barcodeFormats.HasFlag(BarcodeFormats.CodaBar))
            formats |= Barcode.FormatCodabar;
        if (barcodeFormats.HasFlag(BarcodeFormats.DataMatrix))
            formats |= Barcode.FormatDataMatrix;
        if (barcodeFormats.HasFlag(BarcodeFormats.Ean13))
            formats |= Barcode.FormatEan13;
        if (barcodeFormats.HasFlag(BarcodeFormats.Ean8))
            formats |= Barcode.FormatEan8;
        if (barcodeFormats.HasFlag(BarcodeFormats.Itf))
            formats |= Barcode.FormatItf;
        if (barcodeFormats.HasFlag(BarcodeFormats.QRCode))
            formats |= Barcode.FormatQrCode;
        if (barcodeFormats.HasFlag(BarcodeFormats.Upca))
            formats |= Barcode.FormatUpcA;
        if (barcodeFormats.HasFlag(BarcodeFormats.Upce))
            formats |= Barcode.FormatUpcE;
        if (barcodeFormats.HasFlag(BarcodeFormats.Pdf417))
            formats |= Barcode.FormatPdf417;
        if (barcodeFormats.HasFlag(BarcodeFormats.Aztec))
            formats |= Barcode.FormatAztec;
        if (barcodeFormats.HasFlag(BarcodeFormats.All))
            formats = Barcode.FormatAllFormats;
        return formats;
    }

    internal static Size TargetResolution(CaptureQuality? captureQuality)
    {
        return captureQuality switch
        {
            CaptureQuality.Low => new Size(854, 480),
            CaptureQuality.Medium => new Size(1280, 720),
            CaptureQuality.High => new Size(1920, 1080),
            CaptureQuality.Highest => new Size(3840, 2160),
            _ => new Size(1280, 720)
        };
    }
}