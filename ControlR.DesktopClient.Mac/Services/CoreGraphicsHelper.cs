using ControlR.Libraries.NativeInterop.Mac;
using SkiaSharp;
using System.Drawing;

namespace ControlR.DesktopClient.Mac.Services;

internal static class CoreGraphicsHelper
{
  public static SKBitmap? CGImageToSKBitmap(nint cgImageRef)
  {
    if (cgImageRef == nint.Zero)
      return null;

    try
    {
      var width = (int)CoreGraphicsInterop.CGImageGetWidth(cgImageRef);
      var height = (int)CoreGraphicsInterop.CGImageGetHeight(cgImageRef);
      var bitsPerComponent = (int)CoreGraphicsInterop.CGImageGetBitsPerComponent(cgImageRef);
      var bitsPerPixel = (int)CoreGraphicsInterop.CGImageGetBitsPerPixel(cgImageRef);
      var bytesPerRow = (int)CoreGraphicsInterop.CGImageGetBytesPerRow(cgImageRef);

      var dataProvider = CoreGraphicsInterop.CGImageGetDataProvider(cgImageRef);
      if (dataProvider == nint.Zero)
        return null;

      var data = CoreGraphicsInterop.CGDataProviderCopyData(dataProvider);
      if (data == nint.Zero)
        return null;

      try
      {
        var dataPtr = CoreGraphicsInterop.CFDataGetBytePtr(data);
        var dataLength = (int)CoreGraphicsInterop.CFDataGetLength(data);

        if (dataPtr == nint.Zero || dataLength == 0)
          return null;

        // Create SKBitmap
        var info = new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul);
        var skBitmap = new SKBitmap(info);

        // Copy data to SKBitmap
        unsafe
        {
          var skPixels = (byte*)skBitmap.GetPixels();
          var sourcePixels = (byte*)dataPtr;

          // For macOS, CGImage typically uses BGRA format
          if (bitsPerPixel == 32 && bitsPerComponent == 8)
          {
            for (int y = 0; y < height; y++)
            {
              var sourceRow = sourcePixels + (y * bytesPerRow);
              var destRow = skPixels + (y * skBitmap.RowBytes);

              for (int x = 0; x < width; x++)
              {
                var sourceIndex = x * 4;
                var destIndex = x * 4;

                // macOS CGImage: BGRA -> SkiaSharp: BGRA (same format)
                destRow[destIndex] = sourceRow[sourceIndex];     // B
                destRow[destIndex + 1] = sourceRow[sourceIndex + 1]; // G
                destRow[destIndex + 2] = sourceRow[sourceIndex + 2]; // R
                destRow[destIndex + 3] = sourceRow[sourceIndex + 3]; // A
              }
            }
          }
          else
          {
            // Fallback: copy raw data
            Buffer.MemoryCopy(sourcePixels, skPixels, dataLength, Math.Min(dataLength, skBitmap.ByteCount));
          }
        }

        return skBitmap;
      }
      finally
      {
        CoreGraphicsInterop.CFRelease(data);
      }
    }
    catch
    {
      return null;
    }
  }

  public static void ReleaseCGImage(nint cgImageRef)
  {
    if (cgImageRef != nint.Zero)
    {
      CoreGraphicsInterop.CFRelease(cgImageRef);
    }
  }

  public static CoreGraphicsInterop.CGRect ToCGRect(this Rectangle rectangle)
  {
    return new CoreGraphicsInterop.CGRect(
      rectangle.X,
      rectangle.Y,
      rectangle.Width,
      rectangle.Height);
  }
  public static Rectangle ToRectangle(this CoreGraphicsInterop.CGRect cgRect)
  {
    return new Rectangle(
      (int)cgRect.X,
      (int)cgRect.Y,
      (int)cgRect.Width,
      (int)cgRect.Height);
  }
}
