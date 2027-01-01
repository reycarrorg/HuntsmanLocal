// SPDX-License-Identifier: GPL-2.0-or-later
using System;
using System.Linq;
using System.Reflection;
using System.Collections.Generic;
using System.IO;

[assembly: AssemblyTitle("Huntsman Local")]
[assembly: AssemblyDescription("Independent Windows companion for the Huntsman Tournament Edition")]
[assembly: AssemblyProduct("Huntsman Local")]
[assembly: AssemblyVersion("0.2.0.0")]
[assembly: AssemblyInformationalVersion("0.2.0-preview")]
namespace RazerLocal
{
    // A private, read-only import check. No HID, SDK, hooks, or settings are opened.
    internal static class Compatibility
    {
        internal static int Check(string path)
        {
            ChromaProfile fx;
            try { fx=ChromaProfile.Load(path); }
            catch(FileNotFoundException) { return MissingFile(); }
            catch(DirectoryNotFoundException) { return MissingFile(); }
            var keys=Keycap.Keys;
            var frames=new HashSet<string>();
            int minimum=keys.Count,maximum=0;
            for(int i=0;i<120;i++) {
                byte[][] pixels=fx.Render(i/15.0);
                int lit=keys.Count(k=>pixels[k.Row][k.Col*3]!=0 ||
                    pixels[k.Row][k.Col*3+1]!=0 || pixels[k.Row][k.Col*3+2]!=0);
                minimum=Math.Min(minimum,lit);maximum=Math.Max(maximum,lit);
                frames.Add(Convert.ToBase64String(pixels.SelectMany(row=>row).ToArray()));
            }
            Console.WriteLine(fx.Summary);
            Console.WriteLine("SHA256 "+fx.SourceSha256);
            Console.WriteLine("120 frames, {0} distinct. Lit keys per frame: {1} to {2} of {3}.",frames.Count,minimum,maximum,keys.Count);
            Console.WriteLine("Preview data only. Verify visible output on the keyboard.");
            return 0;
        }

        private static int MissingFile()
        {
            Console.Error.WriteLine(ProfileLightingFile.Missing+" Choose a supported .ChromaEffects file and try again.");
            return 1;
        }
    }
}
