using System;
using System.Collections.Generic;

namespace RazerLocal
{
    // Pure host renderer. Receives time, transient key notifications and an optional
    // measured audio level; it never captures input/audio or communicates with devices.
    public sealed class LightingEffects
    {
        private readonly object gate = new object();
        private readonly string effect;
        private readonly byte[] primary, secondary;
        private readonly double rate;
        private readonly bool reverse;
        private readonly List<Pulse> pulses = new List<Pulse>();
        private readonly Queue<int> pending = new Queue<int>();
        private double audioLevel, previousTime = -1;
        private sealed class Pulse { public int Row, Col; public double Start; }

        public LightingEffects(string effect, byte[] primaryRGB, byte[] secondaryRGB, int speed, bool reverse)
        {
            if (effect == null) throw new ArgumentNullException("effect");
            string name = effect.Replace(" ", "").Replace("-", "").ToLowerInvariant();
            if (name == "audiometer") name = "audio";
            if (name != "reactive" && name != "ripple" && name != "starlight" && name != "fire" && name != "wheel" && name != "audio")
                throw new ArgumentException("Unsupported host lighting effect.", "effect");
            if (primaryRGB == null || primaryRGB.Length != 3 || secondaryRGB == null || secondaryRGB.Length != 3)
                throw new ArgumentException("Provide exactly three RGB channels for each color.");
            if (speed < 1 || speed > 4) throw new ArgumentOutOfRangeException("speed", "Speed must be 1 to 4.");
            this.effect = name; primary = (byte[])primaryRGB.Clone(); secondary = (byte[])secondaryRGB.Clone();
            rate = new[] { 0.0, 0.55, 0.85, 1.3, 2.0 }[speed]; this.reverse = reverse;
        }
        public double AudioLevel
        {
            get { lock (gate) return audioLevel; }
            set
            {
                if (double.IsNaN(value) || double.IsInfinity(value)) throw new ArgumentOutOfRangeException("value");
                lock (gate) audioLevel = Clamp(value);
            }
        }
        public void NotifyKey(int virtualKey)
        {
            if (effect != "reactive" && effect != "ripple") return;
            string name = KeyName(virtualKey);
            if (name == null) return;
            for (int row = 0; row < 6; row++) for (int col = 0; col < 18; col++)
                if (ChromaProfile.GetKeyName(row, col) == name)
                {
                    lock (gate)
                    {
                        // Bounded even when the rendering consumer is paused.
                        if (pending.Count == 64) pending.Dequeue();
                        pending.Enqueue(row * 18 + col);
                    }
                    return;
                }
        }
        public byte[][] Render(double seconds)
        {
            if (double.IsNaN(seconds) || double.IsInfinity(seconds) || seconds < 0 || seconds > 1e12)
                throw new ArgumentOutOfRangeException("seconds", "Use a finite, non-negative elapsed time.");
            lock (gate)
            {
                if (seconds < previousTime) pulses.Clear();
                previousTime = seconds;
                while (pending.Count != 0)
                {
                    int position = pending.Dequeue();
                    if (pulses.Count == 64) pulses.RemoveAt(0);
                    pulses.Add(new Pulse { Row = position / 18, Col = position % 18, Start = seconds });
                }
                pulses.RemoveAll(delegate(Pulse p) { return (seconds - p.Start) * rate > 4.0; });
                byte[][] frame = new byte[6][];
                double time = (seconds % 36000) * rate;
                for (int row = 0; row < 6; row++)
                {
                    frame[row] = new byte[54];
                    for (int col = 0; col < 18; col++)
                    {
                        if (string.IsNullOrEmpty(ChromaProfile.GetKeyName(row, col))) continue;
                        double strength = 0, blend = 0;
                        if (effect == "wheel")
                        {
                            double angle = Math.Atan2((row - 2.5) * 1.8, col - 9.0) / (Math.PI * 2);
                            WriteHue(frame[row], col * 3, angle + (reverse ? -time : time) / 5.0);
                            continue;
                        }
                        if (effect == "reactive" || effect == "ripple")
                        {
                            foreach (Pulse p in pulses)
                            {
                                double age = (seconds - p.Start) * rate;
                                double value;
                                if (effect == "reactive") value = p.Row == row && p.Col == col ? Math.Exp(-age * 2.5) : 0;
                                else
                                {
                                    double dx = col - p.Col, dy = (row - p.Row) * 1.6;
                                    double distance = Math.Sqrt(dx * dx + dy * dy);
                                    double radius = reverse ? Math.Max(0, 20 - age * 8) : age * 8;
                                    value = Math.Max(0, 1 - Math.Abs(distance - radius) / 1.7) * Math.Exp(-age * 0.8);
                                }
                                strength = Math.Max(strength, value);
                            }
                            // Black idle leaves reactive feedback easy to distinguish.
                            blend = 0;
                        }
                        else if (effect == "starlight")
                        {
                            double phase = time / 1.6;
                            int cycle = (int)Math.Floor(phase);
                            double life = phase - cycle;
                            double sparkle = Math.Sin(life * Math.PI);
                            uint hash = Hash((uint)(row * 18 + col + 1), (uint)cycle);
                            strength = hash % 1000 < 180 ? sparkle * sparkle : 0;
                            blend = (hash >> 12) % 1000 / 999.0;
                        }
                        else if (effect == "fire")
                        {
                            double horizontal = reverse ? 18 - col : col;
                            double flicker = Math.Sin(horizontal * 0.73 + time * 3.1) * 0.16
                                + Math.Sin(horizontal * 1.31 - time * 5.3 + row * 0.4) * 0.1;
                            double height = (5 - row) / 5.0;
                            strength = Clamp(0.95 - height * 0.7 + flicker);
                            blend = Clamp(height * 0.8 + flicker + 0.1);
                        }
                        else if (effect == "audio")
                        {
                            double x = (reverse ? 17 - col : col) / 17.0;
                            strength = Clamp(audioLevel * 18 - (reverse ? 17 - col : col));
                            blend = x;
                        }
                        for (int channel = 0; channel < 3; channel++)
                            frame[row][col * 3 + channel] = ToByte((primary[channel] * (1 - blend) + secondary[channel] * blend) * Clamp(strength));
                    }
                }
                return frame;
            }
        }
        private static uint Hash(uint key, uint cycle)
        {
            unchecked { uint x = key * 747796405u + cycle * 2891336453u + 277803737u; x ^= x >> 16; x *= 2246822519u; return x ^ (x >> 13); }
        }
        private static double Clamp(double value) { return Math.Max(0, Math.Min(1, value)); }
        private static byte ToByte(double value) { return (byte)Math.Max(0, Math.Min(255, (int)Math.Round(value))); }
        private static void WriteHue(byte[] row, int offset, double hue)
        {
            double h = (hue - Math.Floor(hue)) * 6;
            int sector = (int)h; double f = h - sector;
            double a = 255 * (1 - f), b = 255 * f;
            double r = 0, g = 0, bl = 0;
            switch (sector) { case 0: r = 255; g = b; break; case 1: r = a; g = 255; break; case 2: g = 255; bl = b; break; case 3: g = a; bl = 255; break; case 4: r = b; bl = 255; break; default: r = 255; bl = a; break; }
            row[offset] = ToByte(r); row[offset + 1] = ToByte(g); row[offset + 2] = ToByte(bl);
        }
        private static string KeyName(int vk)
        {
            if (vk >= 0x41 && vk <= 0x5A) return ((char)vk).ToString();
            if (vk >= 0x30 && vk <= 0x39) return ((char)vk).ToString();
            if (vk >= 0x70 && vk <= 0x7B) return "F" + (vk - 0x6F);
            switch (vk)
            {
                case 0x1B: return "Esc"; case 9: return "Tab"; case 8: return "Backspace"; case 13: return "Enter"; case 32: return "Space"; case 0x14: return "Caps Lock";
                case 0x10: case 0xA0: return "Left Shift"; case 0xA1: return "Right Shift"; case 0x11: case 0xA2: return "Left Ctrl"; case 0xA3: return "Right Ctrl";
                case 0x12: case 0xA4: return "Left Alt"; case 0xA5: return "Right Alt"; case 0x5B: return "Left Win"; case 0x5D: return "Menu";
                case 0x25: return "Left"; case 0x26: return "Up"; case 0x27: return "Right"; case 0x28: return "Down";
                case 0x2D: return "Insert"; case 0x2E: return "Delete"; case 0x24: return "Home"; case 0x23: return "End"; case 0x21: return "Page Up"; case 0x22: return "Page Down";
                case 0x2C: return "Print Screen"; case 0x91: return "Scroll Lock"; case 0x13: return "Pause";
                case 0xC0: return "`"; case 0xBD: return "-"; case 0xBB: return "="; case 0xDB: return "["; case 0xDD: return "]"; case 0xDC: return "\\";
                case 0xBA: return ";"; case 0xDE: return "'"; case 0xBC: return ","; case 0xBE: return "."; case 0xBF: return "/";
                default: return null;
            }
        }
    }
}
