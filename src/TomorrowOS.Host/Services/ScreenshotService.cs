using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace TomorrowOS.Host.Services;

internal sealed class ScreenshotService
{
    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    private const int MaxLongEdge = 1920;

    public object CaptureWindow(Window window, string? orientation = null)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero || !GetWindowRect(hwnd, out var rect))
        {
            throw new InvalidOperationException("Host window is not available for capture");
        }

        var width = Math.Max(1, rect.Right - rect.Left);
        var height = Math.Max(1, rect.Bottom - rect.Top);
        using var bitmap = new Bitmap(width, height, PixelFormat.Format32bppArgb);
        using (var graphics = Graphics.FromImage(bitmap))
        {
            graphics.CopyFromScreen(rect.Left, rect.Top, 0, 0, new System.Drawing.Size(width, height), CopyPixelOperation.SourceCopy);
        }

        // When the OS display is landscape and the app rotates content via CSS for portrait,
        // counter-rotate the captured image so the screenshot is upright portrait.
        if (bitmap.Width > bitmap.Height)
        {
            if (string.Equals(orientation, "portrait-right", StringComparison.OrdinalIgnoreCase))
            {
                bitmap.RotateFlip(RotateFlipType.Rotate270FlipNone);
            }
            else if (string.Equals(orientation, "portrait-left", StringComparison.OrdinalIgnoreCase))
            {
                bitmap.RotateFlip(RotateFlipType.Rotate90FlipNone);
            }
        }

        Bitmap? scaled = null;
        try
        {
            var longEdge = Math.Max(bitmap.Width, bitmap.Height);
            if (longEdge > MaxLongEdge)
            {
                var scale = (double)MaxLongEdge / longEdge;
                var targetW = Math.Max(1, (int)Math.Round(bitmap.Width * scale));
                var targetH = Math.Max(1, (int)Math.Round(bitmap.Height * scale));
                scaled = new Bitmap(bitmap, new System.Drawing.Size(targetW, targetH));
            }

            var export = scaled ?? bitmap;
            using var ms = new MemoryStream();
            export.Save(ms, ImageFormat.Jpeg);
            return new
            {
                mimeType = "image/jpeg",
                width = export.Width,
                height = export.Height,
                capturedAt = DateTime.UtcNow.ToString("O"),
                dataBase64 = Convert.ToBase64String(ms.ToArray()),
                source = "window-gdi"
            };
        }
        finally
        {
            scaled?.Dispose();
        }
    }
}
