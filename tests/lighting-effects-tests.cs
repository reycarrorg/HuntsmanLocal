using System;
using System.Threading;
using RazerLocal;
class LightingEffectsTests
{
    static int assertions;
    static byte[] Red = { 255, 0, 0 }, Blue = { 0, 0, 255 };
    static void Check(bool condition, string message) { assertions++; if (!condition) throw new Exception(message); }
    static bool Same(byte[][] a, byte[][] b)
    { for (int r = 0; r < 6; r++) for (int c = 0; c < 54; c++) if (a[r][c] != b[r][c]) return false; return true; }
    static int Total(byte[][] a)
    { int sum = 0; foreach (byte[] row in a) foreach (byte b in row) sum += b; return sum; }
    static void Reject(Action action)
    { bool rejected = false; try { action(); } catch (ArgumentException) { rejected = true; } Check(rejected, "Invalid argument was accepted."); }
    static void Main()
    {
        foreach (string effect in new[] { "Reactive", "Ripple", "Starlight", "Fire", "Wheel", "Audio meter" })
        {
            LightingEffects e = new LightingEffects(effect, Red, Blue, 2, false); e.AudioLevel = 0.65;
            e.NotifyKey(0x41);
            byte[][] first = e.Render(1);
            Check(first.Length == 6, "Frame row count.");
            Check(Same(first, e.Render(1)), "Same state and time must be deterministic: " + effect);
            for (int r = 0; r < 6; r++)
            {
                Check(first[r].Length == 54, "Frame row width.");
                for (int c = 0; c < 18; c++) if (string.IsNullOrEmpty(ChromaProfile.GetKeyName(r, c)))
                    Check(first[r][c * 3] + first[r][c * 3 + 1] + first[r][c * 3 + 2] == 0, "Gap lit: " + effect);
            }
            first[0][3] ^= 127;
            Check(!Same(first, e.Render(1)), "Caller frame mutation must not change renderer.");
        }
        LightingEffects reactive = new LightingEffects("Reactive", Red, Blue, 2, false);
        Check(Total(reactive.Render(0)) == 0, "Reactive idle must be black.");
        reactive.NotifyKey(0x41); byte[][] pressed = reactive.Render(1);
        Check(pressed[3][2 * 3] == 255 && Total(pressed) == 255, "Reactive A must light only A.");
        Check(Total(reactive.Render(2)) < 255, "Reactive must fade.");
        Check(Total(reactive.Render(10)) == 0, "Reactive must expire.");
        reactive.NotifyKey(0xDE); Check(reactive.Render(11)[3][12 * 3] == 255, "OEM quote mapping.");
        reactive.NotifyKey(0x1000); Check(Same(reactive.Render(11), reactive.Render(11)), "Unknown keys must be harmless.");
        Check(Total(reactive.Render(0)) == 0, "Time rewind must clear transient pulses.");
        LightingEffects ripple = new LightingEffects("Ripple", Red, Blue, 2, false);
        ripple.NotifyKey(0x41); Check(ripple.Render(0)[3][6] == 255, "Ripple origin must light.");
        Check(ripple.Render(0.3)[3][4 * 3] > 0, "Ripple must expand into nearby cells.");
        LightingEffects stars = new LightingEffects("Starlight", Red, Blue, 2, false);
        LightingEffects stars2 = new LightingEffects("Starlight", Red, Blue, 2, false);
        Check(Same(stars.Render(1), stars2.Render(1)), "Starlight seed must be stable.");
        Check(Total(stars.Render(1)) > 0 && !Same(stars.Render(1), stars.Render(2)), "Starlight must sparkle over time.");
        foreach (string effect in new[] { "Fire", "Wheel" })
        {
            LightingEffects e = new LightingEffects(effect, Red, Blue, 2, false);
            Check(Total(e.Render(0)) > 0 && !Same(e.Render(0), e.Render(0.5)), effect + " must animate.");
            Check(!Same(e.Render(1), new LightingEffects(effect, Red, Blue, 2, true).Render(1)), effect + " reverse must change direction.");
        }
        LightingEffects audio = new LightingEffects("Audio", Red, Blue, 2, false);
        Check(Total(audio.Render(0)) == 0, "Audio without measurement must remain black.");
        audio.AudioLevel = 1; byte[][] full = audio.Render(0);
        for (int r = 0; r < 6; r++) for (int c = 0; c < 18; c++) if (!string.IsNullOrEmpty(ChromaProfile.GetKeyName(r, c)))
            Check(full[r][c * 3] + full[r][c * 3 + 2] >= 254, "Full audio must reach every key.");
        audio.AudioLevel = 8; Check(audio.AudioLevel == 1, "Audio upper clamp."); audio.AudioLevel = -8; Check(audio.AudioLevel == 0, "Audio lower clamp.");
        Reject(delegate { audio.AudioLevel = double.NaN; }); Reject(delegate { audio.Render(double.PositiveInfinity); }); Reject(delegate { audio.Render(-1); });
        Reject(delegate { new LightingEffects("unknown", Red, Blue, 1, false); }); Reject(delegate { new LightingEffects("Fire", Red, Blue, 0, false); });
        byte[] p = { 255, 0, 0 }; LightingEffects copy = new LightingEffects("Reactive", p, Blue, 1, false); p[0] = 0; copy.NotifyKey(0x41); Check(Total(copy.Render(0)) == 255, "Palette defensive copy.");
        Exception threadError = null;
        Thread producer = new Thread(delegate() { try { for (int i = 0; i < 10000; i++) { reactive.NotifyKey(0x41 + i % 26); reactive.AudioLevel = i % 100 / 100.0; } } catch (Exception ex) { threadError = ex; } });
        producer.Start(); for (int i = 0; i < 200; i++) reactive.Render(i / 10.0); producer.Join(); Check(threadError == null, "Concurrent event producer.");
        Check(reactive.Render(21).Length == 6, "Bounded queued events must render.");
        Console.WriteLine("PASS: " + assertions + " assertions; pure renderer, no hooks, audio capture or hardware I/O.");
    }
}
