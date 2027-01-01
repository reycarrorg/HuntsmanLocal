// SPDX-License-Identifier: GPL-2.0-or-later
using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using RazerLocal;

// No hardware, foreground-window lookup, hooks, screen capture, or personal profiles.
class CompanionTests
{
    static int count;
    static void Check(bool ok, string name)
    {
        if (!ok) throw new Exception(name);
        count++;
    }
    static void Reject(Action action, string name)
    {
        try { action(); }
        catch (InvalidDataException) { count++; return; }
        catch (ArgumentException) { count++; return; }
        catch (System.Xml.XmlException) { count++; return; }
        throw new Exception("Accepted " + name);
    }
    static void Layout()
    {
        var keys = Keycap.Keys;
        Check(keys.Count == 87 && keys.Select(k=>k.Name).Distinct().Count() == 87, "ANSI key count");
        Check(keys.Select(k=>k.Code).Distinct().Count() == 87, "Unique Windows keys plus Fn");
        for (int i=0; i<keys.Count; i++) {
            Keycap k = keys[i];
            Check(ChromaProfile.GetKeyName(k.Row,k.Col) == k.Name, "Matrix map " + k.Name);
            RectangleF rect = k.Bounds(920,262);
            Check(rect.Left >= 0 && rect.Top >= 0 && rect.Right <= 920 && rect.Bottom <= 262
                && rect.Width > 20 && rect.Height > 20, "Hit target " + k.Name);
            Check(!keys.Take(i).Any(other=>rect.IntersectsWith(other.Bounds(920,262))), "Overlap " + k.Name);
        }
        Keycap menu = keys.Single(k=>k.Name=="Menu"), fn = keys.Single(k=>k.Name=="Fn");
        Check(menu.Code==93 && menu.CanMap && MainForm.ParseKey("Menu")==93, "Menu must target Apps, never Alt");
        Check(fn.Code==0 && !fn.CanMap && menu.Row==fn.Row && menu.Col==fn.Col+1, "Physical Fn and Menu");
        Check(!keys.Single(k=>k.Name=="F4").CanMap && !keys.Single(k=>k.Name=="Esc").CanMap, "Reserved keys");
    }
    sealed class DryPointer : IMacroInputSender, IMacroPointerSender
    {
        public readonly List<int> Events = new List<int>();
        public void EnsureTargetAllowed() {}
        public void SendMouseButton(int key, bool down) { Events.Add(down ? key : -key); }
        public void SendMouseWheel(int delta) { throw new InvalidOperationException(); }
        public void SendKey(int key, bool down) { throw new InvalidOperationException(); }
        public void SendText(string text) { throw new InvalidOperationException(); }
    }
    static MacroBinding ExampleBinding()
    {
        return new MacroBinding { Name="Side buttons", TriggerKey=93, Modifiers=MacroModifiers.Control,
            Steps=MainForm.ParseSteps("CLICK Mouse4\nCLICK Mouse5") };
    }
    static void Assignments()
    {
        Check(MacroEngine.NormalizeScope("  editor.EXE  ") == "editor", "Process normalization");
        Check(MacroEngine.NormalizeScope(null) == "", "Legacy unscoped macro");
        Reject(delegate { MacroEngine.NormalizeScope("some/folder/editor.exe"); }, "path as process name");
        Reject(delegate { MacroEngine.NormalizeScope(".exe"); }, "empty scoped name");
        DryPointer dry = new DryPointer();
        using (var engine = new MacroEngine(dry,false)) {
            var binding = ExampleBinding();
            engine.Start();
            engine.Play(binding);
            Check(SpinWait.SpinUntil(()=>!engine.IsPlaying,2500), "Playback timeout");
            Check(dry.Events.SequenceEqual(new int[] {5,-5,6,-6}), "Side-button press and release order");
            dry.Events.Clear();
            binding.Steps.RemoveAt(3);
            engine.Play(binding);
            Check(SpinWait.SpinUntil(()=>!engine.IsPlaying,2500), "Release timeout");
            Check(dry.Events.SequenceEqual(new int[] {5,-5,6,-6}), "Unclosed side button released");
        }
    }
    static void StartupProfiles()
    {
        var json=new JavaScriptSerializer();
        var settings=json.Deserialize<AppSettings>(
            @"{""Profiles"":[{""Macros"":null},{""Macros"":{""Bindings"":null,""Remaps"":null,""LayerRemaps"":null}}]}");
        foreach(LocalProfile item in settings.Profiles) {
            MainForm.ValidateStartupProfile(item);
            Check(item.Macros.Bindings.Count==0 && item.Macros.Remaps.Count==0 &&
                item.Macros.LayerRemaps.Count==0 && item.Applications.Count==0, "Normalize legacy startup lists");
            Check(!item.Macros.AllowBareMacroHotkeys, "Empty list does not opt into bare hotkeys");
        }

        var profile=new LocalProfile { AutomationEnabled=true };
        var binding=ExampleBinding();
        profile.Macros.Bindings.Add(binding);
        MainForm.ValidateStartupProfile(profile);
        Check(profile.AutomationEnabled && !profile.Macros.AllowBareMacroHotkeys, "Preserve ordinary hotkeys");
        binding.Modifiers=MacroModifiers.None;
        MainForm.ValidateStartupProfile(profile);
        Check(!profile.AutomationEnabled && profile.Macros.AllowBareMacroHotkeys, "Pause legacy bare hotkeys");
        profile.AutomationEnabled=true;
        MainForm.ValidateStartupProfile(profile);
        Check(profile.AutomationEnabled, "Preserve explicit bare-key choice");

        profile.Macros.Bindings.Add(null);
        try { MainForm.ValidateStartupProfile(profile); throw new Exception("Accepted missing binding"); }
        catch(InvalidDataException) { count++; }
        try { MainForm.ValidateStartupProfile(null); throw new Exception("Accepted missing profile"); }
        catch(InvalidDataException) { count++; }
    }

    static void ProfileReferences()
    {
        List<MacroStep> steps=MainForm.ParseSteps(
            "PROFILE Work Desk\nPROFILE   Work Desk \nPROFILE  \tWork Desk\n"+
            "PROFILE Work Desk Extra\nPROFILE work desk\nTEXT PROFILE Work Desk\nLIGHTING Work Desk");
        var owner=new LocalProfile {Name="Shortcut owner"};
        owner.Macros.Bindings.Add(new MacroBinding {Steps=steps});
        var profiles=new[] {owner};
        var references=MainForm.FindProfileReferences(profiles,"Work Desk").ToList();
        Check(references.SequenceEqual(steps.Take(3)), "Find all exact profile targets with valid argument spacing");

        foreach(MacroStep step in references) step.Text="PROFILE New Desk";
        Check(!MainForm.FindProfileReferences(profiles,"Work Desk").Any()
            && MainForm.FindProfileReferences(profiles,"New Desk").SequenceEqual(references),
            "Rename all matching profile actions without changing similar targets");
        Check(steps[3].Text=="PROFILE Work Desk Extra" && steps[4].Text=="PROFILE work desk"
            && steps[5].Text=="PROFILE Work Desk" && steps[6].Text=="LIGHTING Work Desk",
            "Preserve other profile names, typed text and lighting actions");
    }
    static void Profiles(string root)
    {
        string path=Path.Combine(root,"example.huntsman.json");
        var json = new JavaScriptSerializer();
        var source = new LocalProfile { Name="Sample", Mode="Custom", Brightness=180,
            CustomRows=Enumerable.Range(0,6).Select(row=>new byte[54]).ToArray(),
            ApplyAtLaunch=true, AutomationEnabled=true, Applications=new List<string>{"private-link"} };
        source.CustomRows[5][39]=197;
        var macro = ExampleBinding();
        macro.ForegroundProcess="editor.exe";
        source.Macros.Bindings.Add(macro);
        source.Macros.Remaps.Add(new KeyRemap { SourceKey=65, TargetKey=66 });
        ProfileTransfer.Export(source,path);
        Check(!File.ReadAllText(path).Contains("private-link"), "Desktop links excluded");
        Check(source.Applications.Count==1 && source.AutomationEnabled && source.ApplyAtLaunch, "Unchanged original profile");
        var package=json.Deserialize<ProfilePackage>(File.ReadAllText(path));
        package.Profile.AutomationEnabled=true;
        package.Profile.ApplyAtLaunch=true;
        package.Profile.Applications=new List<string>{"editor"};
        package.Profile.ImportedPath="nonportable-file";
        File.WriteAllText(path,json.Serialize(package));
        LocalProfile copy=ProfileTransfer.Import(path,root);
        Check(!copy.AutomationEnabled && !copy.ApplyAtLaunch && copy.Applications.Count==0 && copy.ImportedPath==null,
            "Imported activation, links and external path discarded");
        Check(copy.CustomRows[5][39]==197 && copy.Brightness==180, "Custom colors and brightness");
        Check(copy.Macros.Bindings.Single().ForegroundProcess=="editor" && copy.Macros.Remaps.Single().TargetKey==66,
            "Keep per-macro restrictions and remaps");
        package.Profile.Macros.Bindings=null;
        package.Profile.Macros.Remaps=null;
        package.Profile.Macros.LayerRemaps=null;
        File.WriteAllText(path,json.Serialize(package));
        copy=ProfileTransfer.Import(path,root);
        Check(copy.Macros.Bindings.Count+copy.Macros.Remaps.Count+copy.Macros.LayerRemaps.Count==0, "Null legacy lists");
        File.WriteAllText(path,"{\"FormatVersion\":1,\"Application\":\"Huntsman Local\",\"Profile\":{\"Name\":\"Legacy\",\"Mode\":\"Wave\"}}");
        Check(ProfileTransfer.Import(path,root).Macros.Bindings.Count==0, "Minimal legacy profile");
        package.FormatVersion=2;
        File.WriteAllText(path,json.Serialize(package));
        Reject(delegate { ProfileTransfer.Import(path,root); }, "unknown package format");
        Reject(delegate { ProfileTransfer.Validate(new LocalProfile { Name="two\nlines" }); }, "multiline name");
        Reject(delegate { ProfileTransfer.Validate(new LocalProfile { Brightness=256 }); }, "invalid brightness");
        Reject(delegate { ProfileTransfer.Validate(new LocalProfile { WaveWidthScale=Double.NaN }); }, "nonfinite timing");
        Reject(delegate { ProfileTransfer.Validate(new LocalProfile { CustomRows=new byte[6][] }); }, "incomplete RGB data");
        Reject(delegate { ProfileTransfer.Validate(new LocalProfile { Mode="unknown" }); }, "unknown effect");
    }
    static string Layer(string name,string cells)
    {
        return "<EffectLayer><Effect>"+name+"</Effect><Regions><EffectRegion><Cells><Item><Key><Device>"+
            "<Name>RAZER CYNOSA CHROMA</Name><Type>2</Type><Product_ID>554</Product_ID><Layout>1</Layout>"+
            "</Device></Key><Value><ArrayOfDeviceCell>"+cells+"</ArrayOfDeviceCell></Value></Item></Cells>"+
            "<Colors><RzColor><Blue>255</Blue></RzColor><RzColor><Red>200</Red><Blue>255</Blue></RzColor>"+
            "</Colors><Angle>45</Angle><Density>40</Density></EffectRegion></Regions></EffectLayer>";
    }
    // A single uncompressed ZIP entry, so the tests need no external fixtures or ZIP dependencies.
    static byte[] Archive(string xml, string name)
    {
        byte[] payload=Encoding.UTF8.GetBytes(xml), filename=Encoding.ASCII.GetBytes(name);
        uint crc=UInt32.MaxValue;
        foreach (byte value in payload) {
            crc^=value;
            for (int bit=0;bit<8;bit++) crc=(crc>>1)^((crc&1)==0 ? 0u : 0xEDB88320u);
        }
        using (var stream=new MemoryStream())
        using (var writer=new BinaryWriter(stream)) {
            int directory=0;
            foreach (bool central in new[] {false,true}) {
                if (central) directory=(int)stream.Position;
                writer.Write(central ? 0x02014B50 : 0x04034B50);
                if (central) writer.Write((ushort)20);
                writer.Write((ushort)20); writer.Write(0); writer.Write(0);
                writer.Write(~crc); writer.Write(payload.Length); writer.Write(payload.Length);
                writer.Write((ushort)filename.Length); writer.Write((ushort)0);
                if (central) writer.Write(new byte[14]);
                writer.Write(filename);
                if (!central) writer.Write(payload);
            }
            int size=(int)stream.Position-directory;
            writer.Write(0x06054B50); writer.Write(0); writer.Write((ushort)1); writer.Write((ushort)1);
            writer.Write(size); writer.Write(directory); writer.Write((ushort)0);
            return stream.ToArray();
        }
    }
    static void Lighting(string root)
    {
        StringBuilder cells = new StringBuilder();
        for (int r=0;r<6;r++) for (int c=0;c<22;c++)
            cells.AppendFormat("<DeviceCell><Row>{0}</Row><Col>{1}</Col></DeviceCell>",r,c);
        string grid=cells.ToString();
        string xml="<LightingEffects><Version>3</Version><Mode>advanced</Mode><Name>Example</Name><EffectLayers>"+
            Layer("static",grid)+Layer("wave",grid)+Layer("starlight",grid)+Layer("ripple",grid).Replace("<Blue>255</Blue>","<Green>255</Green>")+
            "</EffectLayers></LightingEffects>";
        string source=Path.Combine(root,"synthetic.ChromaEffects"), bundle=Path.Combine(root,"lights.huntsman.json");
        File.WriteAllText(source,xml);
        var profile=ChromaProfile.Load(source);
        var other=ChromaProfile.Load(source);
        Check(profile.SourceLayerCount==4 && profile.KeyboardRegionCount==4 && profile.SourceXml==xml,"Synthetic layers");
        byte[][] frame=profile.Render(0);
        RecoveryPreview(root,source,frame);
        LightingSourceSwitch(root,source,frame);
        StandaloneFileLabel(root,xml);
        for (int row=0;row<6;row++) for (int col=0;col<18;col++) {
            int blue=frame[row][col*3+2];
            Check(blue==(String.IsNullOrEmpty(ChromaProfile.GetKeyName(row,col)) ? 0 : 255), "Mapped cell or gap");
        }
        Check(!frame.SelectMany(x=>x).SequenceEqual(profile.Render(.5).SelectMany(x=>x)), "Wave animates");
        Check(other.Render(.5).SelectMany(x=>x).SequenceEqual(profile.Render(.5).SelectMany(x=>x)), "Repeatable starlight");
        profile.NotifyKey(65);
        Check(profile.Render(.51)[3][7]>0 && other.Render(.51)[3][7]==0, "A-key ripple");
        Check(profile.Render(5).SelectMany(x=>x).SequenceEqual(other.Render(5).SelectMany(x=>x)), "Expired ripple");
        profile.NotifyKey(0x60);
        Check(profile.Render(5).SelectMany(x=>x).SequenceEqual(other.Render(5).SelectMany(x=>x)), "Numpad excluded");
        ProfileTransfer.Export(new LocalProfile {Name="Test", Mode="Imported", ImportedPath=source},bundle);
        var imported=ProfileTransfer.Import(bundle,root);
        Check(imported.ImportedPath==Path.Combine(root,"Imported",profile.SourceSha256+".ChromaEffects")
            && File.ReadAllText(imported.ImportedPath)==xml,"Content-addressed embedded copy");
        Check(ProfileTransfer.Import(bundle,root).ImportedPath==imported.ImportedPath,"Deduplicate intact copy");
        File.WriteAllText(imported.ImportedPath,"changed");
        Reject(delegate { ProfileTransfer.Import(bundle,root); }, "overwriting altered local lighting");
        Check(File.ReadAllText(imported.ImportedPath)=="changed","Preserve existing lighting");
        File.WriteAllText(bundle,File.ReadAllText(bundle).Replace(profile.SourceSha256,new string('0',64)));
        Reject(delegate { ProfileTransfer.Import(bundle,root); }, "checksum mismatch");
        foreach (string separator in new[] { "&#10;", "&#13;&#10;&#9;", "&#127;" }) {
            string original=xml.Replace("Example","Work"+separator+"Night");
            File.WriteAllText(source,original);
            var lighting=ChromaProfile.Load(source);
            var local=new LocalProfile { Name=lighting.Name, Mode="Imported", ImportedPath=source };
            MainForm.ValidateStartupProfile(local);
            Check(local.Name=="Work Night", "Single-line imported profile name");
            Check(lighting.SourceXml==original && File.ReadAllText(source)==original, "Preserve original lighting XML");
        }
        foreach (string bad in new[] { xml.Replace("<Version>3","<Version>4"), xml.Replace("<Blue>255","<Blue>256"),
            xml.Replace("Example","Work"+new string('\t',253)),
            xml.Replace("<Layout>1","<Layout>2"), "<!DOCTYPE LightingEffects>"+xml }) {
            File.WriteAllText(source,bad);
            Reject(delegate { ChromaProfile.Load(source); }, "unsupported XML");
        }
        byte[] archive=Archive(xml,"profile.xml");
        File.WriteAllBytes(source,archive);
        Check(ChromaProfile.Load(source).SourceXml==xml, "Chroma ZIP decoding");
        archive[45]^=1;
        File.WriteAllBytes(source,archive);
        Reject(delegate { ChromaProfile.Load(source); }, "damaged archive");
        File.WriteAllBytes(source,Archive(xml,"../profile.xml"));
        Reject(delegate { ChromaProfile.Load(source); }, "unsafe archive name");
    }

    static bool SameFrame(byte[][] left,byte[][] right)
    {
        return left.SelectMany(row=>row).SequenceEqual(right.SelectMany(row=>row));
    }

    static void RecoveryPreview(string root,string source,byte[][] expected)
    {
        byte[] originalSource=File.ReadAllBytes(source);
        var session=LightingCheckSession.FromFile(source);
        Check(session.Selected==LightingSample.Original && session.Description=="Example" &&
            SameFrame(expected,session.Render(0)), "Start from the imported synthetic frame");

        session.Select(LightingSample.Wave);
        byte[][] wave=session.Render(0);
        Check(!SameFrame(wave,session.Render(.75)), "Wave moves in the preview");
        Check(Keycap.Keys.Count==87 && Keycap.Keys.All(key=>
            wave[key.Row].Skip(key.Col*3).Take(3).Any(value=>value!=0)), "Wave lights all mapped positions");
        Check(wave.SelectMany(row=>row).Max()<=215, "Wave uses the 71% preview brightness");

        session.Select(LightingSample.Magenta);
        byte[][] magenta=session.Render(1);
        for(int row=0;row<6;row++) for(int col=0;col<18;col++) {
            int level=String.IsNullOrEmpty(ChromaProfile.GetKeyName(row,col)) ? 0 : 255;
            Check(magenta[row][col*3]==level && magenta[row][col*3+1]==0 && magenta[row][col*3+2]==level,
                "Magenta colors each mapped position and leaves gaps dark");
        }
        session.Select(LightingSample.Original);
        Check(SameFrame(expected,session.Render(999)), "Return restores the exact starting frame at any time");
        byte[][] returned=session.Render(0);
        returned[0][3]^=255;
        Check(SameFrame(expected,session.Render(0)), "The returned frame is independent of the snapshot");
        Check(File.ReadAllBytes(source).SequenceEqual(originalSource), "Simulation preserves the source file");

        byte[][] editable=PreviewFrame.Solid(Color.Black);
        var editorSession=new LightingCheckSession(editable,"Edited preview");
        PreviewFrame.Paint(editable,Keycap.Keys[0],Color.White);
        editorSession.Select(LightingSample.Wave);
        editorSession.Select(LightingSample.Original);
        Check(editorSession.Render(0).SelectMany(row=>row).All(channel=>channel==0),
            "Returning to an intentionally dark editor frame is distinct from missing lighting");

        string missing=Path.Combine(root,"missing-preview.ChromaEffects");
        var unavailable=LightingCheckSession.FromFile(missing);
        Check(unavailable.Description==ProfileLightingFile.Missing && unavailable.Render(0)==null,
            "Missing lighting has an explicit state and no simulated color frame");
        unavailable.Select(LightingSample.Wave);
        Check(SameFrame(wave,unavailable.Render(0)), "Wave remains available when starting lighting is missing");
        unavailable.Select(LightingSample.Magenta);
        Check(SameFrame(magenta,unavailable.Render(0)), "Magenta remains available when starting lighting is missing");
        unavailable.Select(LightingSample.Original);
        Check(unavailable.Description==ProfileLightingFile.Missing && unavailable.Render(0)==null,
            "Restoring the missing state does not substitute a lighting effect");

        string issue;
        Check(ProfileLightingFile.Load(null,out issue)==null && issue.Contains("no imported lighting file"),
            "Legacy profiles without a lighting path remain usable");
        File.WriteAllText(missing,"<LightingEffects>");
        Check(ProfileLightingFile.Load(missing,out issue)==null && issue.Contains("invalid or unsupported"),
            "Corrupt lighting has actionable feedback");
        Check(!ProfileLightingFile.ImportHint(issue).Contains(missing), "Recovery guidance omits the local file path");
        File.WriteAllBytes(missing,originalSource);
        var repaired=LightingCheckSession.FromFile(missing);
        Check(repaired.Description=="Example" && SameFrame(expected,repaired.Render(0)),
            "Reopening after restoring the original file recovers its frame");
        Check(unavailable.Render(0)==null, "An open session keeps its original missing snapshot");
        Check(LightingCheckSession.FromFile(null).Description=="Sample profile · Solid blue",
            "The standalone check supplies a sample without opening a profile");
    }

    static void LightingSourceSwitch(string root,string source,byte[][] expected)
    {
        var session=LightingCheckSession.FromFile(null);
        byte[][] sample=session.Render(0);
        Check(!session.CanReload, "The synthetic default has no file to reload");
        session.Select(LightingSample.Wave);
        byte[][] wave=session.Render(.625);
        Check(!session.ChooseOriginal(null) && session.Selected==LightingSample.Wave &&
            SameFrame(wave,session.Render(.625)), "Canceling file choice preserves a running test");
        session.Select(LightingSample.Original);
        Check(SameFrame(sample,session.Render(0)), "Canceling preserves the previously selected starting frame");

        string path=Path.Combine(root,"switching-source.ChromaEffects");
        byte[] bytes=File.ReadAllBytes(source);
        File.WriteAllBytes(path,bytes);
        Check(session.ChooseOriginal(path) && session.CanReload && session.Selected==LightingSample.Original &&
            SameFrame(expected,session.Render(0)), "Choosing a valid file replaces the starting frame");
        session.Select(LightingSample.Magenta);
        Check(!session.ChooseOriginal(null) && session.Selected==LightingSample.Magenta && session.CanReload,
            "Canceling while comparing magenta keeps the chosen source");

        session.Select(LightingSample.Wave);
        File.Delete(path);
        session.Select(LightingSample.Original);
        Check(SameFrame(expected,session.Render(0)), "A file disappearing leaves the captured frame intact until reload");
        session.Select(LightingSample.Wave);
        session.ReloadOriginal();
        Check(session.OriginalDescription==ProfileLightingFile.Missing && session.Selected==LightingSample.Wave &&
            SameFrame(wave,session.Render(.625)), "Reloading a missing file keeps the active color test");
        session.Select(LightingSample.Magenta);
        session.Select(LightingSample.Original);
        Check(session.Render(0)==null, "Returning after a missing-file reload shows unavailable");

        File.WriteAllBytes(path,bytes);
        session.Select(LightingSample.Wave);
        session.ReloadOriginal();
        Check(session.OriginalDescription=="Example" && session.Selected==LightingSample.Wave &&
            SameFrame(wave,session.Render(.625)), "Reloading a recovered file keeps the active color test");
        for(int i=0;i<3;i++) {
            session.Select(LightingSample.Magenta);
            Check(session.Render(0)[0][3]==255, "Repeated magenta preview remains available");
            session.Select(LightingSample.Original);
            Check(SameFrame(expected,session.Render(i)), "Every return restores the user-chosen starting frame");
            session.Select(LightingSample.Wave);
            Check(SameFrame(wave,session.Render(.625)), "Repeated Wave tests are deterministic at the same time");
        }
        Check(File.ReadAllBytes(path).SequenceEqual(bytes), "Reloading and testing do not edit the source file");
    }

    static void StandaloneFileLabel(string root,string xml)
    {
        const string title="R&D &Wave";
        string path=Path.Combine(root,"literal-title.ChromaEffects");
        File.WriteAllText(path,xml.Replace("<Name>Example</Name>","<Name>R&amp;D &amp;Wave</Name>"));
        var session=LightingCheckSession.FromFile(path);
        using(var window=new LightingCheckWindow(session,true)) {
            Label chosen=window.Controls.OfType<Label>().Single(label=>label.Text==title);
            Check(!chosen.UseMnemonic,"Standalone file label displays literal ampersands");
            Check(!window.Visible && !window.IsHandleCreated && window.Controls.Cast<Control>().All(control=>!control.IsHandleCreated),
                "Standalone label can be checked without a visible or native window");
        }
    }

    [STAThread]
    static void Main()
    {
        string root=Path.Combine(Path.GetTempPath(),"huntsman-offline-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try {
            Layout();
            Assignments();
            StartupProfiles();
            ProfileReferences();
            Profiles(root);
            Lighting(root);
            Console.WriteLine("PASS: "+count+" assertions covering key geometry, assignments, profiles and synthetic lighting.");
        } finally { Directory.Delete(root,true); }
    }
}
