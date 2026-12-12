// SPDX-License-Identifier: GPL-2.0-or-later
using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Web.Script.Serialization;

namespace RazerLocal
{
    public sealed class ProfilePackage
    {
        public int FormatVersion { get; set; }
        public string Application { get; set; }
        public LocalProfile Profile { get; set; }
        public string ChromaBase64 { get; set; }
        public string ChromaSha256 { get; set; }
    }
    public static class ProfileTransfer
    {
        private static JavaScriptSerializer Json() { return new JavaScriptSerializer {MaxJsonLength=16*1024*1024,RecursionLimit=64}; }
        public static void Export(LocalProfile profile,string path)
        {
            LocalProfile copy=Json().Deserialize<LocalProfile>(Json().Serialize(profile));
            ProfilePackage package=new ProfilePackage {FormatVersion=1,Application="Huntsman Local",Profile=copy};
            if(!String.IsNullOrEmpty(copy.ImportedPath)) {
                ChromaProfile chroma=ChromaProfile.Load(copy.ImportedPath);
                byte[] bytes=File.ReadAllBytes(copy.ImportedPath);
                package.ChromaBase64=Convert.ToBase64String(bytes); package.ChromaSha256=chroma.SourceSha256;
            }
            // Keep desktop links and automatic activation local to the originating PC.
            // Macro actions are still part of the user's export and may include paths.
            copy.ImportedPath=null;
            copy.Applications=new List<string>();
            copy.ApplyAtLaunch=false;
            copy.AutomationEnabled=false;
            File.WriteAllText(path,Json().Serialize(package));
        }
        public static LocalProfile Import(string path,string localRoot)
        {
            FileInfo file=new FileInfo(path);
            if(file.Length<1 || file.Length>16*1024*1024) throw new InvalidDataException("Profile package must be smaller than 16 MB.");
            ProfilePackage package=Json().Deserialize<ProfilePackage>(File.ReadAllText(path));
            if(package==null || package.FormatVersion!=1 || package.Application!="Huntsman Local" || package.Profile==null) throw new InvalidDataException("This is not a supported Huntsman Local profile package.");
            LocalProfile profile=package.Profile;
            Validate(profile);
            profile.ImportedPath=null;
            if(!String.IsNullOrEmpty(package.ChromaBase64)) {
                byte[] bytes=Convert.FromBase64String(package.ChromaBase64);
                if(bytes.Length<1 || bytes.Length>8*1024*1024) throw new InvalidDataException("Imported lighting file is too large.");
                string hash; using(SHA256 sha=SHA256.Create()) hash=BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-","").ToLowerInvariant();
                if(!String.Equals(hash,package.ChromaSha256,StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("Lighting file checksum does not match the package.");
                string folder=Path.Combine(localRoot,"Imported"); Directory.CreateDirectory(folder);
                string temp=Path.Combine(folder,Guid.NewGuid().ToString("N")+".tmp");
                try {
                    File.WriteAllBytes(temp,bytes); ChromaProfile.Load(temp);
                    string dest=Path.Combine(folder,hash+".ChromaEffects");
                    if(File.Exists(dest)) {
                        byte[] existing=File.ReadAllBytes(dest); string existingHash;
                        using(SHA256 sha=SHA256.Create()) existingHash=BitConverter.ToString(sha.ComputeHash(existing)).Replace("-","").ToLowerInvariant();
                        if(existingHash!=hash) throw new InvalidDataException("An existing lighting copy has changed; it was preserved.");
                    } else File.Move(temp,dest);
                    profile.ImportedPath=dest;
                } finally { if(File.Exists(temp)) File.Delete(temp); }
            }
            if(profile.Mode=="Imported" && profile.ImportedPath==null) throw new InvalidDataException("The package is missing its imported lighting file.");
            // Importing data never opts a new profile into automatic input or application takeover.
            profile.AutomationEnabled=false; profile.ApplyAtLaunch=false; profile.Applications=new List<string>();
            return profile;
        }
        public static void Validate(LocalProfile profile)
        {
            if(profile==null || String.IsNullOrWhiteSpace(profile.Name) || profile.Name.Trim().Length>80) throw new InvalidDataException("Choose a profile name of 1 to 80 characters.");
            profile.Name=profile.Name.Trim();
            foreach(char c in profile.Name)
                if(Char.IsControl(c)) throw new InvalidDataException("Use a single line for the profile name.");
            string[] modes={"Off","Static","Spectrum","Wave","Breathing","Custom","Imported","Reactive","Ripple","Starlight","Fire","Wheel","Audio meter","Ambient"};
            if(Array.IndexOf(modes,profile.Mode)<0) throw new InvalidDataException("Unsupported lighting effect.");
            if(profile.Brightness<0 || profile.Brightness>255 || profile.Speed<1 || profile.Speed>4) throw new InvalidDataException("Invalid brightness or effect speed.");
            if(!Finite(profile.WavePeriodSeconds,0.1,120) || !Finite(profile.WaveWidthScale,0.1,120) || !Finite(profile.StarDensityScale,0,120) || !Finite(profile.StarLifetimeSeconds,0.1,120) || !Finite(profile.RippleDurationSeconds,0.1,120)) throw new InvalidDataException("Invalid animation timing.");
            if(profile.CustomRows!=null) { if(profile.CustomRows.Length!=6) throw new InvalidDataException("Custom layout needs six rows."); foreach(byte[] row in profile.CustomRows) if(row==null || row.Length!=54) throw new InvalidDataException("Custom layout needs eighteen colors per row."); }
            if(profile.Macros==null) profile.Macros=new MacroConfiguration();
            // Legacy profiles can omit these lists. Explicit JSON null must also be safe
            // for the profile editor, which enumerates them even with automation off.
            if(profile.Macros.Bindings==null) profile.Macros.Bindings=new List<MacroBinding>();
            if(profile.Macros.Remaps==null) profile.Macros.Remaps=new List<KeyRemap>();
            if(profile.Macros.LayerRemaps==null) profile.Macros.LayerRemaps=new List<KeyRemap>();
            using(MacroEngine engine=new MacroEngine(new NoInput(),false)) engine.Configure(profile.Macros);
            foreach(MacroBinding binding in profile.Macros.Bindings)
            {
                if(String.IsNullOrWhiteSpace(binding.Name)) binding.Name="Macro";
                binding.ForegroundProcess=MacroEngine.NormalizeScope(binding.ForegroundProcess);
            }
            if(profile.Applications==null) profile.Applications=new List<string>();
        }
        private static bool Finite(double value,double min,double max) { return !Double.IsNaN(value) && !Double.IsInfinity(value) && value>=min && value<=max; }
        private sealed class NoInput : IMacroInputSender { public void EnsureTargetAllowed(){} public void SendKey(int key,bool down){} public void SendText(string text){} }
    }
}
