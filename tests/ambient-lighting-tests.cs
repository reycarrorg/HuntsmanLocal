using System;
using System.Drawing;
using RazerLocal;
class AmbientLightingTests
{
    static int assertions;
    static void Check(bool value, string message) { assertions++; if (!value) throw new Exception(message); }
    static Bitmap Solid(Color color)
    { Bitmap image = new Bitmap(216, 72); using (Graphics g = Graphics.FromImage(image)) g.Clear(color); return image; }
    static void Main()
    {
        using (Bitmap image = Solid(Color.FromArgb(210, 90, 30)))
        {
            byte[][] frame = AmbientLighting.Map(image);
            Check(frame.Length == 6, "Row count.");
            for (int row = 0; row < 6; row++)
            {
                Check(frame[row].Length == 54, "Row RGB width.");
                for (int col = 0; col < 18; col++)
                {
                    bool gap = string.IsNullOrEmpty(ChromaProfile.GetKeyName(row, col));
                    Check(frame[row][col * 3] == (gap ? 0 : 210) && frame[row][col * 3 + 1] == (gap ? 0 : 90) && frame[row][col * 3 + 2] == (gap ? 0 : 30), "Uniform colors/gap mapping.");
                }
            }
        }
        using (Bitmap image = new Bitmap(108, 36))
        {
            using (Graphics g = Graphics.FromImage(image)) { g.Clear(Color.Red); g.FillRectangle(Brushes.Blue, 54, 0, 54, 36); }
            byte[][] frame = AmbientLighting.Map(image);
            Check(frame[2][2 * 3] == 255 && frame[2][2 * 3 + 2] == 0, "Left screen region maps red.");
            Check(frame[2][15 * 3] == 0 && frame[2][15 * 3 + 2] == 255, "Right screen region maps blue.");
        }
        int captures = 0; Bitmap last = null;
        using (AmbientLighting lighting = new AmbientLighting(delegate { captures++; last = Solid(Color.Green); return last; }))
        {
            Check(captures == 0, "Constructor must not capture.");
            byte[][] first = lighting.Render(0);
            Check(captures == 1, "First render must capture.");
            first[0][3] = 117;
            Check(lighting.Render(0.49)[0][3] != 117 && captures == 1, "Cached frame must be isolated and throttled.");
            lighting.Render(0.5); Check(captures == 2, "Capture resumes after 500ms.");
            lighting.Render(0.1); Check(captures == 2, "Clock rewind must not trigger additional capture.");
            bool rejected = false; try { lighting.Render(double.NaN); } catch (ArgumentException) { rejected = true; } Check(rejected, "Invalid time accepted.");
            bool disposedImage = false; try { last.GetPixel(0, 0); } catch (ArgumentException) { disposedImage = true; } Check(disposedImage, "Captured image must be disposed.");
            lighting.Dispose(); bool disposedRenderer = false; try { lighting.Render(1); } catch (ObjectDisposedException) { disposedRenderer = true; } Check(disposedRenderer, "Disposed renderer accepted render.");
        }
        using (AmbientLighting failing = new AmbientLighting(delegate { return null; }))
        {
            bool clear = false; try { failing.Render(0); } catch (InvalidOperationException ex) { clear = ex.Message.Contains("primary display"); }
            Check(clear, "Capture failure must be explained.");
        }
        Console.WriteLine("PASS: " + assertions + " assertions; synthetic images only, no screen capture or hardware I/O.");
    }
}
