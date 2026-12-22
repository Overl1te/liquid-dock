using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;

static class WindowPreview
{
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool PrintWindow(IntPtr window, IntPtr dc, uint flags);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool GetWindowDisplayAffinity(IntPtr window, out uint affinity);
    [DllImport("gdi32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool DeleteObject(IntPtr handle);

    // Request pixels from this window, never from its screen rectangle (which could contain another app).
    // Keep only a small frozen bitmap in the picker. Captures are neither saved nor transmitted.
    public static BitmapSource Capture(WindowPicker.Entry entry)
    {
        try
        {
            if (!entry.Alive() || N.IsIconic(entry.Handle)) return null;
            uint affinity;
            if (GetWindowDisplayAffinity(entry.Handle, out affinity) && affinity != 0) return null;
            N.RECT r;
            if (!N.GetWindowRect(entry.Handle, out r) || r.Width < 2 || r.Height < 2 ||
                r.Width > 8192 || r.Height > 8192 || (long)r.Width * r.Height > 20000000) return null;
            using (var full = new Bitmap(r.Width, r.Height, PixelFormat.Format24bppRgb))
            {
                using (var g = Graphics.FromImage(full))
                {
                    IntPtr dc = g.GetHdc();
                    bool ok;
                    try { ok = PrintWindow(entry.Handle, dc, 2 /* PW_RENDERFULLCONTENT */); }
                    finally { g.ReleaseHdc(dc); }
                    if (!ok || !entry.Alive()) return null;
                }
                double factor = Math.Min(1.0, Math.Min(392.0 / r.Width, 248.0 / r.Height));
                using (var small = new Bitmap(Math.Max(1, (int)Math.Round(r.Width * factor)),
                    Math.Max(1, (int)Math.Round(r.Height * factor)), PixelFormat.Format24bppRgb))
                {
                    using (var g = Graphics.FromImage(small))
                    {
                        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                        g.DrawImage(full, 0, 0, small.Width, small.Height);
                    }
                    int probe = small.GetPixel(small.Width / 2, small.Height / 2).ToArgb();
                    bool varied = false;
                    for (int y = 0; y < small.Height && !varied; y += Math.Max(1, small.Height / 15))
                        for (int x = 0; x < small.Width && !varied; x += Math.Max(1, small.Width / 16))
                            varied = small.GetPixel(x, y).ToArgb() != probe;
                    if (!varied) return null;
                    IntPtr bitmap = small.GetHbitmap();
                    try
                    {
                        var image = Imaging.CreateBitmapSourceFromHBitmap(bitmap, IntPtr.Zero, Int32Rect.Empty,
                            BitmapSizeOptions.FromEmptyOptions());
                        image.Freeze();
                        return image;
                    }
                    finally { DeleteObject(bitmap); }
                }
            }
        }
        catch (Exception) { return null; } // unavailable, minimized, resizing, or closed: show the app icon instead
    }
}