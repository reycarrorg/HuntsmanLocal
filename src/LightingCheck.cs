// SPDX-License-Identifier: GPL-2.0-or-later
using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace RazerLocal
{
    internal static class ProfileLightingFile
    {
        internal const string Missing = "The lighting file is missing.";

        internal static ChromaProfile Load(string path, out string problem)
        {
            problem = null;
            if (String.IsNullOrWhiteSpace(path)) {
                problem = "This profile has no imported lighting file.";
                return null;
            }
            try { return ChromaProfile.Load(path); }
            catch (FileNotFoundException) { problem = Missing; }
            catch (DirectoryNotFoundException) { problem = Missing; }
            catch (Exception ex) {
                if (ex is InvalidDataException || ex is System.Xml.XmlException || ex is System.Text.DecoderFallbackException)
                    problem = "The lighting file is invalid or unsupported.";
                else if (ex is IOException || ex is UnauthorizedAccessException || ex is System.Security.SecurityException ||
                    ex is ArgumentException || ex is NotSupportedException)
                    problem = "The lighting file could not be opened.";
                else throw;
            }
            return null;
        }

        internal static string ImportHint(string problem)
        {
            return problem + " Restore the original file, or select Import lighting to choose a .ChromaEffects file.";
        }
    }

    internal static class PreviewFrame
    {
        internal const int WaveBrightness = 180;

        internal static byte[][] Copy(byte[][] rows)
        {
            return rows == null ? null : rows.Select(row => (byte[])row.Clone()).ToArray();
        }

        internal static void Paint(byte[][] rows, Keycap key, Color color)
        {
            int offset = 3 * key.Col;
            rows[key.Row][offset] = color.R;
            rows[key.Row][offset + 1] = color.G;
            rows[key.Row][offset + 2] = color.B;
        }

        private static byte[][] Empty()
        {
            var rows = new byte[6][];
            for (int row = 0; row < rows.Length; row++) rows[row] = new byte[54];
            return rows;
        }

        internal static byte[][] Solid(Color color)
        {
            byte[][] rows = Empty();
            foreach (Keycap key in Keycap.Keys) Paint(rows, key, color);
            return rows;
        }

        internal static byte[][] BuiltIn(string mode, Color primary, Color secondary, bool reverse, double seconds)
        {
            byte[][] rows = Empty();
            foreach (Keycap key in Keycap.Keys) {
                Color color = Color.Black;
                switch (mode) {
                    case "Wave": color = Hue(.48 + key.X / 23 + seconds * (reverse ? .15 : -.15)); break;
                    case "Spectrum": color = Hue(seconds * .12); break;
                    case "Static": color = primary; break;
                    case "Breathing": color = Fade(primary, secondary, (1 + Math.Sin(seconds * 1.7)) * .5); break;
                    case "Ambient": color = Fade(Color.SlateBlue, Color.Turquoise, key.X / 19); break;
                }
                Paint(rows, key, color);
            }
            return rows;
        }

        internal static byte[][] Scale(byte[][] rows, int brightness)
        {
            double scale = Math.Sqrt(brightness / 255.0);
            foreach (byte[] row in rows)
                for (int i = 0; i < row.Length; i++) row[i] = (byte)(row[i] * scale);
            return rows;
        }

        private static Color Hue(double t)
        {
            double f = t * Math.PI * 2;
            return Color.FromArgb((int)(151 + 104 * Math.Cos(f)), (int)(151 + 104 * Math.Cos(f - 2.094)),
                (int)(151 + 104 * Math.Cos(f + 2.094)));
        }

        private static Color Fade(Color a, Color b, double t)
        {
            return Color.FromArgb((int)(a.R + (b.R - a.R) * t), (int)(a.G + (b.G - a.G) * t),
                (int)(a.B + (b.B - a.B) * t));
        }
    }

    internal enum LightingSample { Original, Wave, Magenta }

    // The starting frame is owned by the session so painting or switching profiles in the
    // editor cannot affect it. The session has no reference to the editor, store, or device.
    internal sealed class LightingCheckSession
    {
        private byte[][] original;
        private string sourcePath;
        internal LightingSample Selected { get; private set; }
        internal string OriginalDescription { get; private set; }
        internal bool CanReload { get { return sourcePath != null; } }

        internal LightingCheckSession(byte[][] originalFrame, string description)
        {
            original = PreviewFrame.Copy(originalFrame);
            OriginalDescription = description;
        }

        internal static LightingCheckSession FromFile(string path)
        {
            if (path == null)
                return new LightingCheckSession(PreviewFrame.Solid(Color.DeepSkyBlue), "Sample profile · Solid blue");
            var session = new LightingCheckSession(null, null);
            session.ChooseOriginal(path);
            return session;
        }

        internal bool ChooseOriginal(string path)
        {
            if (path == null) return false;
            LoadOriginal(path);
            sourcePath = path;
            Select(LightingSample.Original);
            return true;
        }

        internal void ReloadOriginal()
        {
            if (CanReload) LoadOriginal(sourcePath);
        }

        private void LoadOriginal(string path)
        {
            string problem;
            ChromaProfile lighting = ProfileLightingFile.Load(path, out problem);
            original = lighting == null ? null : lighting.Render(0);
            OriginalDescription = lighting == null ? problem : lighting.Name;
        }

        internal void Select(LightingSample value) { Selected = value; }

        internal string Description
        {
            get {
                switch (Selected) {
                    case LightingSample.Wave: return "Wave at 71% brightness";
                    case LightingSample.Magenta: return "Solid magenta at full brightness";
                    default: return OriginalDescription;
                }
            }
        }

        internal byte[][] Render(double seconds)
        {
            switch (Selected) {
                case LightingSample.Wave:
                    return PreviewFrame.Scale(PreviewFrame.BuiltIn("Wave", Color.Empty, Color.Empty, false, seconds),
                        PreviewFrame.WaveBrightness);
                case LightingSample.Magenta:
                    return PreviewFrame.Solid(Color.Magenta);
                default:
                    return PreviewFrame.Copy(original);
            }
        }
    }

    internal sealed class LightingCheckWindow : Form
    {
        private readonly LightingCheckSession session;
        private readonly KeyboardPreview keyboardPreview;
        private readonly Label caption;
        private readonly Label sourceLabel;
        private readonly Button reload;
        private readonly Timer animation = new Timer { Interval = 125 };
        private readonly Stopwatch elapsed = new Stopwatch();

        internal LightingCheckWindow(LightingCheckSession session, bool standalone = false)
        {
            this.session = session;
            int sourceHeight = standalone ? 45 : 0;
            Text = "Lighting check";
            ClientSize = new Size(810, 360 + sourceHeight);
            MinimumSize = new Size(690, 390 + sourceHeight);
            StartPosition = standalone ? FormStartPosition.CenterScreen : FormStartPosition.CenterParent;
            MaximizeBox = false;
            MinimizeBox = false;
            AutoScaleMode = AutoScaleMode.Dpi;
            BackColor = Color.FromArgb(17, 20, 28);
            ForeColor = Color.FromArgb(230, 235, 245);
            Font = new Font("Segoe UI", 10);

            Controls.Add(new Label {
                Text = "On-screen simulation. The keyboard and saved profiles are unaffected.",
                Bounds = new Rectangle(16, 12, 778, 28), Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right
            });
            if (standalone) {
                AddButton("Open &lighting file…", 16, 146, 43, ChooseFile).Anchor = AnchorStyles.Top | AnchorStyles.Left;
                reload = AddButton("&Reload starting frame", 172, 160, 43, delegate {
                    session.ReloadOriginal();
                    UpdateDisplay();
                });
                reload.Anchor = AnchorStyles.Top | AnchorStyles.Left;
                sourceLabel = new Label {
                    Bounds = new Rectangle(344, 43, 450, 34), AutoEllipsis = true, UseMnemonic = false,
                    Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
                    TextAlign = ContentAlignment.MiddleLeft
                };
                Controls.Add(sourceLabel);
            }
            keyboardPreview = new KeyboardPreview(false) {
                Bounds = new Rectangle(16, 42 + sourceHeight, 778, 228),
                Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right
            };
            Controls.Add(keyboardPreview);
            caption = new Label {
                Bounds = new Rectangle(16, 275 + sourceHeight, 778, 33), AutoEllipsis = true,
                Anchor = AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right
            };
            Controls.Add(caption);

            int actionsTop = 312 + sourceHeight;
            AddButton("Preview &Wave", 16, 134, actionsTop, delegate { ShowSample(LightingSample.Wave); });
            AddButton("Solid &magenta", 160, 138, actionsTop, delegate { ShowSample(LightingSample.Magenta); });
            Button original = AddButton("Return to &original", 308, 157, actionsTop, delegate { ShowSample(LightingSample.Original); });
            original.AccessibleDescription = "Shows the current starting frame.";
            Button close = AddButton("Close", 690, 104, actionsTop, Close);
            close.Anchor = AnchorStyles.Bottom | AnchorStyles.Right;
            CancelButton = close;
            animation.Tick += delegate { DrawFrame(); };
            ShowSample(LightingSample.Original);
        }

        private void ChooseFile()
        {
            using (var picker = new OpenFileDialog {
                Title = "Choose a starting frame",
                Filter = "Chroma lighting (*.ChromaEffects, *.xml)|*.ChromaEffects;*.xml",
                CheckFileExists = true, RestoreDirectory = true
            }) {
                string path = picker.ShowDialog(this) == DialogResult.OK ? picker.FileName : null;
                if (session.ChooseOriginal(path)) ShowSample(LightingSample.Original);
            }
        }

        private Button AddButton(string label, int x, int width, int y, Action action)
        {
            var button = new Button {
                Text = label, Bounds = new Rectangle(x, y, width, 34),
                Anchor = AnchorStyles.Bottom | AnchorStyles.Left, FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(44, 55, 71), ForeColor = ForeColor, UseVisualStyleBackColor = false
            };
            button.Click += delegate { action(); };
            Controls.Add(button);
            return button;
        }

        private void ShowSample(LightingSample value)
        {
            session.Select(value);
            animation.Stop();
            elapsed.Restart();
            UpdateDisplay();
            if (value == LightingSample.Wave) animation.Start();
        }

        private void UpdateDisplay()
        {
            caption.Text = session.Description;
            if (sourceLabel != null) {
                sourceLabel.Text = session.OriginalDescription;
                reload.Enabled = session.CanReload;
                if (session.Selected == LightingSample.Original) caption.Text = "Original preview";
            }
            DrawFrame();
        }

        private void DrawFrame()
        {
            keyboardPreview.Pixels = session.Render(elapsed.Elapsed.TotalSeconds);
            keyboardPreview.Invalidate();
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            animation.Stop();
            elapsed.Stop();
            base.OnFormClosed(e);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) animation.Dispose();
            base.Dispose(disposing);
        }

        internal static int OpenStandalone(string[] args)
        {
            if (args[0] != "--lighting-check" || args.Length > 2 || (args.Length == 2 && args[1].StartsWith("--", StringComparison.Ordinal))) {
                Console.Error.WriteLine("Usage: HuntsmanLocal.exe --lighting-check [example.ChromaEffects]");
                return 2;
            }
            LightingCheckSession session = LightingCheckSession.FromFile(args.Length == 2 ? args[1] : null);
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            using (var window = new LightingCheckWindow(session, true)) Application.Run(window);
            return 0;
        }
    }
}
