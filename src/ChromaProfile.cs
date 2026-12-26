using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;

namespace RazerLocal
{
    /// <summary>Offline import and approximate software composition of observed Synapse v3 ChromaEffects XML.
    /// No files are extracted, no hardware/input APIs are used. Original XML metadata is retained verbatim.
    /// Host timing controls are approximations; vendor speed/duration units are not calibrated.</summary>
    public sealed class ChromaProfile
    {
        private const int MaxArchive = 8 * 1024 * 1024, MaxXml = 4 * 1024 * 1024;
        private readonly List<Region> regions = new List<Region>();
        private readonly List<Pulse> pulses = new List<Pulse>();
        private readonly object pulseGate = new object();
        private double lastSeconds;
        private uint seed;
        public string Name { get; private set; }
        public string Summary { get; private set; }
        public string SourceSha256 { get; private set; }
        public string SourceXml { get; private set; }
        public int KeyboardRegionCount { get { return regions.Count; } }
        public int SourceLayerCount { get; private set; }
        public double WavePeriodSeconds { get; set; }
        public double WaveWidthScale { get; set; }
        public double StarDensityScale { get; set; }
        public double StarLifetimeSeconds { get; set; }
        public double RippleDurationSeconds { get; set; }
        private sealed class Color { internal double R, G, B, A; }
        private sealed class Region
        {
            internal string Effect, Start, Duration;
            internal double Alpha, Angle, Speed, Width, Density;
            internal Color[] Colors; internal double[] Stops;
            internal readonly bool[,] Mask = new bool[6, 18];
            internal int Index;
        }
        private sealed class Pulse { internal int Row, Col; internal double Time; }
        private ChromaProfile()
        {
            WavePeriodSeconds = 4; WaveWidthScale = 1; StarDensityScale = 1;
            StarLifetimeSeconds = 2; RippleDurationSeconds = 1.6;
        }

        public static ChromaProfile Load(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("Choose a ChromaEffects or XML file.");
            byte[] bytes;
            using (FileStream stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                if (stream.Length < 1 || stream.Length > MaxArchive) throw new InvalidDataException("Profile file must be between 1 byte and 8 MB.");
                bytes = new byte[(int)stream.Length]; ReadExactly(stream, bytes, 0, bytes.Length);
            }
            byte[] xml = bytes.Length >= 4 && U32(bytes, 0) == 0x04034B50 ? ReadZipXml(bytes) : bytes;
            if (xml.Length > MaxXml) throw new InvalidDataException("Profile XML exceeds 4 MB.");
            XmlDocument document = new XmlDocument { XmlResolver = null };
            XmlReaderSettings settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = MaxXml, MaxCharactersFromEntities = 0 };
            using (MemoryStream ms = new MemoryStream(xml, false))
            using (XmlReader reader = XmlReader.Create(ms, settings)) document.Load(reader);
            XmlElement root = document.DocumentElement;
            if (root == null || root.Name != "LightingEffects" || root.NamespaceURI.Length != 0) throw new InvalidDataException("Expected unnamespaced LightingEffects XML.");
            ValidateTree(root, 0);
            if (Get(root, "Version", "") != "3" || Get(root, "Mode", "") != "advanced") throw new InvalidDataException("Only the observed advanced ChromaEffects version 3 format is supported.");
            ChromaProfile result = new ChromaProfile();
            result.Name = Get(root, "Name", "Imported profile");
            if (result.Name.Length > 256) throw new InvalidDataException("Profile name is too long.");
            // Local profiles reject control characters on startup. Keep the source XML verbatim.
            result.Name = Regex.Replace(result.Name, @"\p{Cc}+", " ");
            using (SHA256 hash = SHA256.Create()) result.SourceSha256 = BitConverter.ToString(hash.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant();
            result.seed = uint.Parse(result.SourceSha256.Substring(0, 8), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            result.SourceXml = new UTF8Encoding(false, true).GetString(xml);
            XmlElement layers = One(root, "EffectLayers", true); int skipped = 0, mappedCount = 0;
            HashSet<string> effects = new HashSet<string>();
            foreach (XmlElement layer in Children(layers, "EffectLayer"))
            {
                result.SourceLayerCount++;
                if (result.SourceLayerCount > 64) throw new InvalidDataException("Too many layers.");
                string effect = Get(layer, "Effect", "").ToLowerInvariant();
                bool visible = Bool(layer, "Visible", true);
                double alpha = Number(layer, "Alpha", 100, 0, 100) / 100;
                XmlElement regionList = One(layer, "Regions", false); if (regionList == null) continue;
                foreach (XmlElement regionNode in Children(regionList, "EffectRegion"))
                {
                    bool[,] mask = new bool[6, 18]; bool keyboard = false;
                    XmlElement cells = One(regionNode, "Cells", true);
                    foreach (XmlElement item in Children(cells, "Item"))
                    {
                        XmlElement dev = One(One(item, "Key", true), "Device", true);
                        bool selected = Get(dev, "Name", "") == "RAZER CYNOSA CHROMA" && Get(dev, "Type", "") == "2" && Get(dev, "Product_ID", "") == "554";
                        if (selected && Get(dev, "Layout", "") != "1") throw new InvalidDataException("Only the observed Cynosa layout 1 cell map is supported.");
                        XmlElement array = One(One(item, "Value", true), "ArrayOfDeviceCell", true);
                        int count = 0;
                        foreach (XmlElement cell in Children(array, "DeviceCell"))
                        {
                            if (++count > 1024) throw new InvalidDataException("Too many device cells.");
                            int sourceRow = Integer(cell, "Row", -1, 0, 128), sourceCol = Integer(cell, "Col", -1, 0, 256);
                            if (!selected) continue;
                            keyboard = true;
                            int targetRow, targetCol;
                            if (MapCynosaCell(sourceRow, sourceCol, out targetRow, out targetCol)) mask[targetRow, targetCol] = true;
                        }
                    }
                    if (!keyboard) { skipped++; continue; }
                    if (effect != "static" && effect != "wave" && effect != "starlight" && effect != "ripple")
                        throw new InvalidDataException("Unsupported keyboard effect: " + effect);
                    Region region = new Region { Effect = effect, Alpha = visible ? alpha : 0, Angle = Number(regionNode, "Angle", 90, 0, 360), Speed = Number(regionNode, "Speed", 5, 0, 100), Width = Number(regionNode, "Width", 100, 1, 1000), Density = Number(regionNode, "Density", 5, 0, 100), Duration = Get(regionNode, "Duration", "medium"), Start = Get(regionNode, "Start", "auto"), Index = result.regions.Count };
                    Number(regionNode, "DurationMs", 0, 0, uint.MaxValue); Number(regionNode, "Cycle", 1, 0, uint.MaxValue); Number(regionNode, "Pause", 0, 0, uint.MaxValue);
                    Array.Copy(mask, region.Mask, mask.Length);
                    List<Color> palette = new List<Color>();
                    foreach (XmlElement color in Children(One(regionNode, "Colors", true), "RzColor"))
                    {
                        if (palette.Count >= 64) throw new InvalidDataException("Too many gradient colors.");
                        double colorAlpha = Integer(color, "Alpha", 255, 0, 255) / 255.0;
                        palette.Add(new Color { R = Integer(color, "Red", 0, 0, 255), G = Integer(color, "Green", 0, 0, 255), B = Integer(color, "Blue", 0, 0, 255), A = Bool(color, "IsBlank", false) ? 0 : colorAlpha });
                    }
                    if (palette.Count == 0) throw new InvalidDataException("Keyboard effect has no colors.");
                    region.Colors = palette.ToArray(); List<double> stops = new List<double>();
                    XmlElement stopList = One(regionNode, "Stops", false);
                    if (stopList != null) foreach (XmlElement stop in Children(stopList, "unsignedInt"))
                    {
                        double value; if (!double.TryParse(stop.InnerText, NumberStyles.Float, CultureInfo.InvariantCulture, out value) || value < 0 || value > 100 || double.IsNaN(value) || double.IsInfinity(value)) throw new InvalidDataException("Gradient stops must be 0 to 100.");
                        if (stops.Count > 0 && value <= stops[stops.Count - 1]) throw new InvalidDataException("Gradient stops must increase."); stops.Add(value);
                    }
                    if (stops.Count != 0 && stops.Count != palette.Count) throw new InvalidDataException("Gradient stop count does not match colors.");
                    if (stops.Count == 0) for (int i = 0; i < palette.Count; i++) stops.Add(palette.Count == 1 ? 0 : i * 100.0 / (palette.Count - 1));
                    region.Stops = stops.ToArray(); result.regions.Add(region); effects.Add(effect);
                    if (result.regions.Count > 128) throw new InvalidDataException("Too many keyboard regions.");
                    for (int row = 0; row < 6; row++) for (int col = 0; col < 18; col++) if (mask[row, col]) mappedCount++;
                }
            }
            if (result.regions.Count == 0 || mappedCount == 0) throw new InvalidDataException("No supported Cynosa keyboard cells could be adapted to Huntsman TE.");
            List<string> effectList = new List<string>(effects); effectList.Sort(StringComparer.Ordinal);
            result.Summary = result.SourceLayerCount + " source layers; " + result.regions.Count + " keyboard regions (" + string.Join(", ", effectList.ToArray()) + "). " + skipped + " peripheral regions excluded. Colors/cells/metadata retained; timing and layering approximated for Huntsman TE.";
            return result;
        }

        public byte[][] Render(double seconds)
        {
            if (double.IsNaN(seconds) || double.IsInfinity(seconds) || seconds < 0 || seconds > 1000000000) throw new ArgumentOutOfRangeException("seconds");
            double wavePeriod = ClampSetting(WavePeriodSeconds, .1, 120), waveWidth = ClampSetting(WaveWidthScale, .1, 10);
            double starDensity = ClampSetting(StarDensityScale, 0, 20), starLife = ClampSetting(StarLifetimeSeconds, .1, 30), rippleLife = ClampSetting(RippleDurationSeconds, .1, 30);
            Pulse[] active;
            lock (pulseGate) { lastSeconds = seconds; pulses.RemoveAll(delegate(Pulse p) { return seconds - p.Time > rippleLife || seconds < p.Time; }); active = pulses.ToArray(); }
            double[,,] rgb = new double[6, 18, 3];
            foreach (Region region in regions)
            {
                if (region.Alpha <= 0) continue;
                double radians = region.Angle * Math.PI / 180, cos = Math.Cos(radians), sin = Math.Sin(radians);
                for (int row = 0; row < 6; row++) for (int col = 0; col < 18; col++)
                {
                    if (!region.Mask[row, col]) continue;
                    Color color; double opacity = region.Alpha;
                    if (region.Effect == "static") color = region.Colors[0];
                    else if (region.Effect == "wave")
                    {
                        double phase = (col * cos + row * sin) / (18 * region.Width / 100 * waveWidth) - seconds / wavePeriod * (region.Speed / 15);
                        color = Gradient(region, (phase - Math.Floor(phase)) * 100);
                    }
                    else if (region.Effect == "starlight")
                    {
                        double position = seconds / starLife + Fraction(Hash(seed ^ (uint)(row * 18 + col) * 977u));
                        long cycle = (long)Math.Floor(position); double phase = position - cycle;
                        uint random = Hash(seed ^ (uint)(row * 18 + col) * 0x9E3779B9u ^ (uint)cycle * 0x85EBCA6Bu ^ (uint)region.Index);
                        if (Fraction(random) >= Math.Min(1, region.Density / 100 * starDensity)) continue;
                        color = Gradient(region, Fraction(Hash(random)) * 100);
                        opacity *= Math.Pow(Math.Sin(Math.PI * phase), 2);
                    }
                    else
                    {
                        foreach (Pulse p in active)
                        {
                            if (!region.Mask[p.Row, p.Col]) continue;
                            double age = seconds - p.Time; if (age < 0 || age > rippleLife) continue;
                            double radius = age / rippleLife * 22;
                            double distance = Math.Sqrt((col - p.Col) * (col - p.Col) + (row - p.Row) * (row - p.Row));
                            double width = Math.Max(.3, region.Width / 100);
                            double behind = radius - distance;
                            if (behind < 0 || behind > width) continue;
                            Color ripple = Gradient(region, region.Stops[0] + behind / width * (region.Stops[region.Stops.Length - 1] - region.Stops[0]));
                            Blend(rgb, row, col, ripple, opacity * (1 - age / rippleLife));
                        }
                        continue;
                    }
                    Blend(rgb, row, col, color, opacity);
                }
            }
            byte[][] result = new byte[6][];
            for (int row = 0; row < 6; row++)
            {
                result[row] = new byte[54];
                for (int col = 0; col < 18; col++) for (int channel = 0; channel < 3; channel++)
                    result[row][col * 3 + channel] = (byte)Math.Max(0, Math.Min(255, Math.Round(rgb[row, col, channel])));
            }
            return result;
        }
        public void NotifyKey(int virtualKey)
        {
            int row, col; if (!TryGetKeyPosition(virtualKey, out row, out col)) return;
            lock (pulseGate) { if (pulses.Count >= 24) pulses.RemoveAt(0); pulses.Add(new Pulse { Row = row, Col = col, Time = lastSeconds }); }
        }
        private static void Blend(double[,,] rgb, int row, int col, Color color, double opacity)
        {
            double a = Math.Max(0, Math.Min(1, color.A * opacity));
            rgb[row, col, 0] = rgb[row, col, 0] * (1 - a) + color.R * a;
            rgb[row, col, 1] = rgb[row, col, 1] * (1 - a) + color.G * a;
            rgb[row, col, 2] = rgb[row, col, 2] * (1 - a) + color.B * a;
        }
        private static Color Gradient(Region region, double at)
        {
            int last = region.Colors.Length - 1; if (at <= region.Stops[0]) return region.Colors[0]; if (at >= region.Stops[last]) return region.Colors[last];
            int high = 1; while (region.Stops[high] < at) high++;
            Color a = region.Colors[high - 1], b = region.Colors[high]; double f = (at - region.Stops[high - 1]) / (region.Stops[high] - region.Stops[high - 1]);
            double alpha = a.A * (1 - f) + b.A * f;
            return new Color { A = alpha, R = alpha == 0 ? 0 : (a.R * a.A * (1 - f) + b.R * b.A * f) / alpha, G = alpha == 0 ? 0 : (a.G * a.A * (1 - f) + b.G * b.A * f) / alpha, B = alpha == 0 ? 0 : (a.B * a.A * (1 - f) + b.B * b.A * f) / alpha };
        }
        private static double ClampSetting(double value, double min, double max) { if (double.IsNaN(value) || double.IsInfinity(value)) return min; return Math.Max(min, Math.Min(max, value)); }
        private static uint Hash(uint x) { unchecked { x ^= x >> 16; x *= 0x7FEB352Du; x ^= x >> 15; x *= 0x846CA68Bu; return x ^ (x >> 16); } }
        private static double Fraction(uint x) { return x / 4294967296.0; }

        private static XmlElement One(XmlElement parent, string name, bool required)
        {
            XmlElement found = null; foreach (XmlElement child in Children(parent, name)) { if (found != null) throw new InvalidDataException("Duplicate XML field: " + name); found = child; }
            if (required && found == null) throw new InvalidDataException("Missing XML field: " + name); return found;
        }
        private static IEnumerable<XmlElement> Children(XmlElement parent, string name)
        { if (parent != null) foreach (XmlNode node in parent.ChildNodes) { XmlElement element = node as XmlElement; if (element != null && element.Name == name) yield return element; } }
        private static string Get(XmlElement node, string name, string fallback) { XmlElement child = One(node, name, false); return child == null ? fallback : child.InnerText; }
        private static double Number(XmlElement node, string name, double fallback, double min, double max)
        {
            string raw = Get(node, name, null); double value = fallback;
            if (raw != null && !double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out value)) throw new InvalidDataException("Invalid number: " + name);
            if (double.IsNaN(value) || double.IsInfinity(value) || value < min || value > max) throw new InvalidDataException("Out-of-range number: " + name); return value;
        }
        private static bool Bool(XmlElement node, string name, bool fallback) { string raw = Get(node, name, null); bool value; if (raw == null) return fallback; if (!bool.TryParse(raw, out value)) throw new InvalidDataException("Invalid boolean: " + name); return value; }
        private static int Integer(XmlElement node, string name, int fallback, int min, int max) { double value = Number(node, name, fallback, min, max); if (value != Math.Floor(value)) throw new InvalidDataException("Expected integer: " + name); return (int)value; }
        private static void ValidateTree(XmlElement element, int depth)
        {
            if (depth > 32 || element.NamespaceURI.Length != 0) throw new InvalidDataException("Unsupported XML namespace or depth.");
            foreach (XmlNode node in element.ChildNodes) { XmlElement child = node as XmlElement; if (child != null) ValidateTree(child, depth + 1); }
        }
        private static byte[] ReadZipXml(byte[] bytes)
        {
            int end = -1;
            for (int p = bytes.Length - 22; p >= Math.Max(0, bytes.Length - 65557); p--) if (U32(bytes, p) == 0x06054B50 && p + 22 + U16(bytes, p + 20) == bytes.Length) { end = p; break; }
            if (end < 0 || U16(bytes, end + 4) != 0 || U16(bytes, end + 6) != 0) throw new InvalidDataException("Invalid or multi-disk ZIP.");
            int count = U16(bytes, end + 10); if (count < 1 || count > 16 || count != U16(bytes, end + 8)) throw new InvalidDataException("ZIP must contain 1 to 16 entries.");
            long offset = U32(bytes, end + 16), size = U32(bytes, end + 12); if (offset + size != end || offset > int.MaxValue) throw new InvalidDataException("Invalid ZIP central directory.");
            int cursor = (int)offset; byte[] selected = null; HashSet<string> names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < count; i++)
            {
                CheckRange(bytes, cursor, 46); if (U32(bytes, cursor) != 0x02014B50) throw new InvalidDataException("Invalid ZIP entry.");
                int flags = U16(bytes, cursor + 8), method = U16(bytes, cursor + 10), nameLength = U16(bytes, cursor + 28), extra = U16(bytes, cursor + 30), comment = U16(bytes, cursor + 32);
                uint crc = U32(bytes, cursor + 16), compressed = U32(bytes, cursor + 20), plain = U32(bytes, cursor + 24), local = U32(bytes, cursor + 42);
                if ((flags & ~0x808) != 0 || (method != 0 && method != 8) || U16(bytes, cursor + 34) != 0 || compressed > MaxArchive || plain > MaxXml) throw new InvalidDataException("Unsupported/encrypted or oversized ZIP entry.");
                CheckRange(bytes, cursor + 46, nameLength + extra + comment);
                string name = new UTF8Encoding(false, true).GetString(bytes, cursor + 46, nameLength); ValidateEntryName(name);
                if (!names.Add(name)) throw new InvalidDataException("Duplicate ZIP entry.");
                if (name.EndsWith(".xml", StringComparison.OrdinalIgnoreCase))
                {
                    if (selected != null) throw new InvalidDataException("Profile ZIP must contain exactly one XML file.");
                    if (local > int.MaxValue) throw new InvalidDataException("Invalid ZIP local offset."); int loc = (int)local; CheckRange(bytes, loc, 30);
                    if (U32(bytes, loc) != 0x04034B50 || U16(bytes, loc + 6) != flags || U16(bytes, loc + 8) != method) throw new InvalidDataException("ZIP local header mismatch.");
                    if ((flags & 8) == 0 && (U32(bytes, loc + 14) != crc || U32(bytes, loc + 18) != compressed || U32(bytes, loc + 22) != plain)) throw new InvalidDataException("ZIP local size/checksum mismatch.");
                    int localName = U16(bytes, loc + 26), localExtra = U16(bytes, loc + 28); CheckRange(bytes, loc + 30, localName + localExtra);
                    if (new UTF8Encoding(false, true).GetString(bytes, loc + 30, localName) != name) throw new InvalidDataException("ZIP filename mismatch.");
                    long data = loc + 30L + localName + localExtra; if (data + compressed > offset) throw new InvalidDataException("ZIP payload overlaps its directory.");
                    CheckRange(bytes, (int)data, (int)compressed);
                    using (MemoryStream input = new MemoryStream(bytes, (int)data, (int)compressed, false))
                    using (Stream decode = method == 8 ? (Stream)new DeflateStream(input, CompressionMode.Decompress) : input)
                    {
                        selected = new byte[(int)plain]; ReadExactly(decode, selected, 0, selected.Length);
                        if (decode.ReadByte() != -1) throw new InvalidDataException("ZIP decompressed size mismatch.");
                    }
                    if (Crc32(selected) != crc) throw new InvalidDataException("ZIP XML checksum mismatch.");
                }
                cursor += 46 + nameLength + extra + comment;
            }
            if (cursor != end || selected == null) throw new InvalidDataException("ZIP has no unique XML profile."); return selected;
        }
        private static void ValidateEntryName(string name)
        {
            if (name.Length == 0 || name.Length > 260 || name.IndexOf('\\') >= 0 || name.IndexOf(':') >= 0 || name.IndexOf('\0') >= 0 || name.StartsWith("/", StringComparison.Ordinal)) throw new InvalidDataException("Unsafe ZIP entry path.");
            foreach (string part in name.Split('/')) if (part == ".." || part == ".") throw new InvalidDataException("Unsafe ZIP entry path.");
        }
        private static void ReadExactly(Stream stream, byte[] bytes, int offset, int count) { while (count > 0) { int read = stream.Read(bytes, offset, count); if (read == 0) throw new InvalidDataException("Truncated profile data."); offset += read; count -= read; } }
        private static void CheckRange(byte[] bytes, int offset, int length) { if (offset < 0 || length < 0 || offset > bytes.Length - length) throw new InvalidDataException("Invalid ZIP bounds."); }
        private static int U16(byte[] b, int p) { CheckRange(b, p, 2); return b[p] | b[p + 1] << 8; }
        private static uint U32(byte[] b, int p) { CheckRange(b, p, 4); return (uint)(b[p] | b[p + 1] << 8 | b[p + 2] << 16 | b[p + 3] << 24); }
        private static uint Crc32(byte[] bytes) { uint crc = 0xFFFFFFFF; foreach (byte b in bytes) { crc ^= b; for (int bit = 0; bit < 8; bit++) crc = (crc >> 1) ^ ((crc & 1) == 0 ? 0 : 0xEDB88320); } return crc ^ 0xFFFFFFFF; }

        // Named target layout and source adaptation are defined below from the published TE matrix.
        private static readonly string[,] keyNames = BuildTargetNames();
        public static string[,] TargetKeyNames { get { return (string[,])keyNames.Clone(); } }
        public static string GetKeyName(int row, int col) { if (row < 0 || row >= 6 || col < 0 || col >= 18) throw new ArgumentOutOfRangeException(); return keyNames[row, col]; }
        private static string[,] BuildTargetNames()
        {
            string[,] names = new string[6, 18];
            string[][] rows = new[]
            {
                new[] { "", "Esc", "", "F1", "F2", "F3", "F4", "F5", "F6", "F7", "F8", "F9", "F10", "F11", "F12", "Print Screen", "Scroll Lock", "Pause" },
                new[] { "", "`", "1", "2", "3", "4", "5", "6", "7", "8", "9", "0", "-", "=", "Backspace", "Insert", "Home", "Page Up" },
                new[] { "", "Tab", "Q", "W", "E", "R", "T", "Y", "U", "I", "O", "P", "[", "]", "\\", "Delete", "End", "Page Down" },
                new[] { "", "Caps Lock", "A", "S", "D", "F", "G", "H", "J", "K", "L", ";", "'", "", "Enter", "", "", "" },
                new[] { "", "Left Shift", "", "Z", "X", "C", "V", "B", "N", "M", ",", ".", "/", "", "Right Shift", "", "Up", "" },
                new[] { "", "Left Ctrl", "Left Win", "Left Alt", "", "", "", "Space", "", "", "", "Right Alt", "Fn", "Menu", "Right Ctrl", "Left", "Down", "Right" }
            };
            for (int row = 0; row < 6; row++) for (int col = 0; col < 18; col++) names[row, col] = rows[row][col]; return names;
        }
        private static bool MapCynosaCell(int sourceRow, int sourceCol, out int row, out int col)
        {
            row = sourceRow; col = sourceCol;
            if (row < 0 || row > 5 || sourceCol >= 18) return false;
            // Cynosa uses 0-based main keys in rows 1/2, and differs at Esc/modifier/space cells.
            if (row == 0) col = sourceCol == 0 ? 1 : sourceCol;
            else if (row == 1 || row == 2) col = sourceCol <= 13 ? sourceCol + 1 : sourceCol;
            else if (row == 3) col = sourceCol == 13 ? 14 : sourceCol;
            else if (row == 4) col = sourceCol >= 2 && sourceCol <= 11 ? sourceCol + 1 : sourceCol;
            else if (row == 5)
            {
                if (sourceCol <= 2) col = sourceCol + 1;
                else if (sourceCol == 6) col = 7;
                else col = sourceCol;
            }
            return col >= 0 && col < 18 && !string.IsNullOrEmpty(keyNames[row, col]);
        }
        internal static bool TryGetKeyPosition(int vk, out int row, out int col)
        {
            string name = null;
            if (vk >= 0x41 && vk <= 0x5A) name = ((char)vk).ToString();
            else if (vk >= 0x30 && vk <= 0x39) name = ((char)vk).ToString();
            else if (vk >= 0x70 && vk <= 0x7B) name = "F" + (vk - 0x6F);
            else
            {
                switch (vk)
                {
                    case 0x1B: name = "Esc"; break; case 0x09: name = "Tab"; break; case 0x08: name = "Backspace"; break;
                    case 0x0D: name = "Enter"; break; case 0x20: name = "Space"; break; case 0x14: name = "Caps Lock"; break;
                    case 0x10: case 0xA0: name = "Left Shift"; break; case 0xA1: name = "Right Shift"; break;
                    case 0x11: case 0xA2: name = "Left Ctrl"; break; case 0xA3: name = "Right Ctrl"; break;
                    case 0x12: case 0xA4: name = "Left Alt"; break; case 0xA5: name = "Right Alt"; break;
                    case 0x5B: name = "Left Win"; break; case 0x5D: name = "Menu"; break;
                    case 0x25: name = "Left"; break; case 0x26: name = "Up"; break; case 0x27: name = "Right"; break; case 0x28: name = "Down"; break;
                    case 0x2D: name = "Insert"; break; case 0x2E: name = "Delete"; break; case 0x24: name = "Home"; break; case 0x23: name = "End"; break;
                    case 0x21: name = "Page Up"; break; case 0x22: name = "Page Down"; break; case 0x2C: name = "Print Screen"; break;
                    case 0x91: name = "Scroll Lock"; break; case 0x13: name = "Pause"; break;
                    case 0xC0: name = "`"; break; case 0xBD: name = "-"; break; case 0xBB: name = "="; break; case 0xDB: name = "["; break;
                    case 0xDD: name = "]"; break; case 0xDC: name = "\\"; break; case 0xBA: name = ";"; break; case 0xDE: name = "'"; break;
                    case 0xBC: name = ","; break; case 0xBE: name = "."; break; case 0xBF: name = "/"; break;
                }
            }
            for (row = 0; row < 6; row++) for (col = 0; col < 18; col++) if (name != null && keyNames[row, col] == name) return true;
            row = col = -1; return false;
        }
    }
}
