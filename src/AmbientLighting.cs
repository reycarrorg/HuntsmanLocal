using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Windows.Forms;

namespace RazerLocal
{
    // Captures only when Render is called; selecting another effect leaves no capture
    // loop running. Frames stay in memory and are never saved or sent over a network.
    public sealed class AmbientLighting : IDisposable
    {
        private const long MaximumCapturePixels = 16000000;
        private readonly object gate = new object();
        private readonly Func<Bitmap> capture;
        private byte[][] cached;
        private double lastCaptureTime = -1;
        private bool disposed;

        public AmbientLighting() : this(CapturePrimaryScreen) { }

        // Ownership of each returned Bitmap transfers to this renderer, which disposes it.
        // Injection permits tests to provide a synthetic image without reading the desktop.
        public AmbientLighting(Func<Bitmap> capture)
        {
            if (capture == null) throw new ArgumentNullException("capture");
            this.capture = capture;
        }

        public byte[][] Render(double seconds)
        {
            if (double.IsNaN(seconds) || double.IsInfinity(seconds) || seconds < 0 || seconds > 1e12)
                throw new ArgumentOutOfRangeException("seconds", "Use a finite, non-negative elapsed time.");
            lock (gate)
            {
                if (disposed) throw new ObjectDisposedException("AmbientLighting");
                // A monotonic elapsed clock keeps capture at two frames per second.
                // If the caller rewinds its clock, keep the cache until it catches up.
                if (cached == null || seconds - lastCaptureTime >= 0.5)
                {
                    try
                    {
                        using (Bitmap source = capture())
                        {
                            if (source == null) throw new InvalidOperationException("The screen capture provider returned no image.");
                            cached = Map(source);
                            lastCaptureTime = seconds;
                        }
                    }
                    catch (Exception ex)
                    {
                        throw new InvalidOperationException("Ambient lighting could not capture the primary display. The desktop may be unavailable or screen capture may be blocked. " + ex.Message, ex);
                    }
                }
                return Copy(cached);
            }
        }

        // Pure mapping helper: no screen capture or ownership transfer of source.
        public static byte[][] Map(Bitmap source)
        {
            if (source == null) throw new ArgumentNullException("source");
            if ((long)source.Width * source.Height > MaximumCapturePixels)
                throw new ArgumentException("Ambient lighting supports primary displays up to 16 million pixels (including 4K).", "source");
            byte[][] frame = new byte[6][];
            using (Bitmap small = new Bitmap(108, 36, PixelFormat.Format24bppRgb))
            {
                using (Graphics graphics = Graphics.FromImage(small))
                {
                    graphics.Clear(Color.Black);
                    graphics.InterpolationMode = InterpolationMode.HighQualityBilinear;
                    graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    using (ImageAttributes attributes = new ImageAttributes())
                    {
                        attributes.SetWrapMode(WrapMode.TileFlipXY);
                        graphics.DrawImage(source, new Rectangle(0, 0, 108, 36), 0, 0, source.Width, source.Height, GraphicsUnit.Pixel, attributes);
                    }
                }
                for (int row = 0; row < 6; row++)
                {
                    frame[row] = new byte[54];
                    for (int col = 0; col < 18; col++)
                    {
                        if (string.IsNullOrEmpty(ChromaProfile.GetKeyName(row, col))) continue;
                        int red = 0, green = 0, blue = 0;
                        for (int y = 0; y < 6; y++) for (int x = 0; x < 6; x++)
                        {
                            Color pixel = small.GetPixel(col * 6 + x, row * 6 + y);
                            red += pixel.R; green += pixel.G; blue += pixel.B;
                        }
                        frame[row][col * 3] = (byte)(red / 36);
                        frame[row][col * 3 + 1] = (byte)(green / 36);
                        frame[row][col * 3 + 2] = (byte)(blue / 36);
                    }
                }
            }
            return frame;
        }

        private static Bitmap CapturePrimaryScreen()
        {
            Screen screen = Screen.PrimaryScreen;
            if (screen == null) throw new InvalidOperationException("No primary display is available.");
            Rectangle bounds = screen.Bounds;
            if (bounds.Width <= 0 || bounds.Height <= 0 || (long)bounds.Width * bounds.Height > MaximumCapturePixels)
                throw new InvalidOperationException("The primary display is unavailable or exceeds the 16-million-pixel capture limit.");
            Bitmap image = new Bitmap(bounds.Width, bounds.Height, PixelFormat.Format24bppRgb);
            try
            {
                using (Graphics graphics = Graphics.FromImage(image))
                    graphics.CopyFromScreen(bounds.Location, Point.Empty, bounds.Size, CopyPixelOperation.SourceCopy);
                return image;
            }
            catch { image.Dispose(); throw; }
        }

        private static byte[][] Copy(byte[][] source)
        {
            byte[][] result = new byte[6][];
            for (int row = 0; row < 6; row++) result[row] = (byte[])source[row].Clone();
            return result;
        }

        public void Dispose()
        {
            lock (gate) { disposed = true; cached = null; }
        }
    }
}
