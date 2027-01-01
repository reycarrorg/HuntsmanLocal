using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Win32;

namespace RazerLocal
{
    public sealed class LocalProfile
    {
        public string Name { get; set; }
        public string Mode { get; set; }
        public int Brightness { get; set; }
        public int Primary { get; set; }
        public int Secondary { get; set; }
        public int Speed { get; set; }
        public bool Reverse { get; set; }
        public bool ApplyAtLaunch { get; set; }
        public double WavePeriodSeconds { get; set; }
        public double WaveWidthScale { get; set; }
        public double StarDensityScale { get; set; }
        public double StarLifetimeSeconds { get; set; }
        public double RippleDurationSeconds { get; set; }
        public string ImportedPath { get; set; }
        public bool AutomationEnabled { get; set; }
        public MacroConfiguration Macros { get; set; }
        public byte[][] CustomRows { get; set; }
        public List<string> Applications { get; set; }
        public bool GameModeEnabled { get; set; }
        public LocalProfile() { Name="Default"; Mode="Wave"; Brightness=180; Primary=Color.FromArgb(90,235,182).ToArgb(); Secondary=Color.Cyan.ToArgb(); Speed=2; Macros=new MacroConfiguration(); WavePeriodSeconds=4; WaveWidthScale=1; StarDensityScale=1; StarLifetimeSeconds=1.5; RippleDurationSeconds=0.8; }
        public override string ToString() { return Name; }
    }
    public sealed class AppSettings
    {
        public string Current { get; set; }
        public List<LocalProfile> Profiles { get; set; }
        public string DefaultProfile { get; set; }
        public bool AutoSwitchEnabled { get; set; }
        public bool RecoveryEnabled { get; set; }
        public bool IdleLightingEnabled { get; set; }
        public int IdleAfterMinutes { get; set; }
        public int IdleBrightnessPercent { get; set; }
        public bool TurnOffWithDisplay { get; set; }
        public AppSettings() { Current="Default"; RecoveryEnabled=true; IdleAfterMinutes=5; IdleBrightnessPercent=10; Profiles=new List<LocalProfile> {new LocalProfile()}; }
    }
    internal static class Store
    {
        internal static readonly string Root=File.Exists(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"portable.flag"))
            ? Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"UserData")
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"HuntsmanLocal");
        internal static readonly string FilePath=Path.Combine(Root,"profiles.json");
        internal static AppSettings Load()
        {
            if(!File.Exists(FilePath)) return new AppSettings();
            AppSettings settings=new JavaScriptSerializer {MaxJsonLength=16*1024*1024}.Deserialize<AppSettings>(File.ReadAllText(FilePath));
            if(settings==null || settings.Profiles==null || settings.Profiles.Count==0) throw new InvalidDataException("Saved local profiles are invalid. They have been preserved.");
            return settings;
        }
        internal static void Save(AppSettings settings)
        {
            Directory.CreateDirectory(Root);
            string temp=FilePath+".tmp";
            File.WriteAllText(temp,new JavaScriptSerializer {MaxJsonLength=16*1024*1024}.Serialize(settings));
            if(File.Exists(FilePath)) File.Replace(temp,FilePath,FilePath+".previous",true);
            else File.Move(temp,FilePath);
        }
    }
    internal sealed partial class MainForm : Form
    {
        private readonly Color background=Color.FromArgb(17,20,28), panel=Color.FromArgb(26,31,42), foreground=Color.FromArgb(230,235,245);
        private AppSettings settings;
        private LocalProfile profile;
        private RazerDevice keyboard;
        private KeyboardState original;
        private readonly MacroEngine engine=new MacroEngine();
        private ChromaProfile imported;
        private string importedIssue;
        private LightingEffects effectRenderer;
        private SystemAudioMeter audioMeter;
        private AmbientLighting ambientRenderer;
        private NotifyIcon tray;
        private readonly System.Windows.Forms.Timer timer=new System.Windows.Forms.Timer { Interval=67 };
        private readonly Stopwatch animationClock=new Stopwatch();
        private int frameBusy,frames,animationGeneration;
        private readonly ManualResetEvent frameIdle=new ManualResetEvent(true);
        private bool loading,closing,animationActive;
        private ComboBox profiles,mode;
        private TrackBar brightness;
        private Label status,deviceLabel,brightnessLabel;
        private Button primary,secondary,record;
        private CheckBox reverse,automation,startup,autoplay;
        private CheckBox gameMode,autoSwitch,recovery,bareHotkeys,layerEdit;
        private ComboBox layerKey;
        private TextBox applicationNames;
        private readonly System.Windows.Forms.Timer contextTimer=new System.Windows.Forms.Timer {Interval=1000};
        private bool recoveryWanted,lightingWanted,manuallyPaused;
        private DateTime nextRecovery=DateTime.MinValue,nextHeartbeat=DateTime.MinValue;
        private int recoveryAttempt;
        private bool displayOff;
        private int idleAppliedBrightness=-1;
        private IntPtr displayNotification;
        private CheckBox idleEnabled,displaySleep;
        private NumericUpDown idleMinutes,idlePercent;
        private NumericUpDown speed,repeats;
        private KeyboardPreview preview;
        private ListBox macroList,remapList;
        private TextBox macroName,hotkey,steps,recordArea;
        private ComboBox fromKey,toKey;
        private readonly string importAtLaunch;
        private readonly bool playAtLaunch,trayAtLaunch;
        private readonly bool previewOnly;
        internal static void ValidateStartupProfile(LocalProfile item)
        {
            if(item==null) throw new InvalidDataException("A saved profile is missing. Your profiles file was preserved.");
            // Older profiles may omit the configuration or store null lists.
            // Validate normalizes those. Only migrate actual saved bindings here.
            if(item.Macros!=null && item.Macros.Bindings!=null) {
                foreach(MacroBinding binding in item.Macros.Bindings) {
                    if(binding==null) throw new InvalidDataException("A saved macro binding is missing. Your profiles file was preserved.");
                    if(binding.Modifiers==MacroModifiers.None && !item.Macros.AllowBareMacroHotkeys) {
                        item.AutomationEnabled=false;
                        item.Macros.AllowBareMacroHotkeys=true;
                    }
                }
            }
            ProfileTransfer.Validate(item);
        }

        internal MainForm(string importPath,bool play,bool quiet,bool previewMode=false)
        {
            importAtLaunch=importPath; playAtLaunch=play; trayAtLaunch=quiet; previewOnly=previewMode;
            settings=previewOnly ? new AppSettings() : Store.Load();
            foreach(LocalProfile item in settings.Profiles) ValidateStartupProfile(item);
            if(String.IsNullOrEmpty(settings.DefaultProfile)) settings.DefaultProfile=settings.Current;
            profile=settings.Profiles.FirstOrDefault(x=>x.Name==settings.DefaultProfile) ?? settings.Profiles[0];
            Text="Huntsman Local"; ClientSize=new Size(1010,735); MinimumSize=new Size(840,560); AutoScroll=true; AutoScaleMode=AutoScaleMode.None;
            BackColor=background; ForeColor=foreground; Font=new Font("Segoe UI",10);
            StartPosition=FormStartPosition.CenterScreen; Icon=SystemIcons.Application;
            if(previewOnly) { ShowInTaskbar=false; StartPosition=FormStartPosition.Manual; Location=new Point(-32000,-32000); Opacity=0; }
            BuildUI();
            tray=new NotifyIcon { Icon=SystemIcons.Application,Text="Huntsman Local",Visible=!previewOnly,ContextMenuStrip=new ContextMenuStrip() };
            tray.ContextMenuStrip.Items.Add("Open keyboard controls",null,delegate { Show(); WindowState=FormWindowState.Normal; Activate(); });
            ToolStripMenuItem quick=new ToolStripMenuItem("Profiles");
            quick.DropDownOpening+=delegate {
                quick.DropDownItems.Clear();
                foreach(LocalProfile p in settings.Profiles) {
                    LocalProfile choice=p;
                    quick.DropDownItems.Add(new ToolStripMenuItem(p.Name,null,delegate {
                        try { SwitchProfile(choice,true,false); } catch(Exception ex) {Status(ex.Message);}
                    }) {Checked=p==profile});
                }
            };
            tray.ContextMenuStrip.Items.Add(quick);
            tray.ContextMenuStrip.Items.Add("Pause macros and animation",null,delegate { try { PauseAll(); } catch(Exception ex) { Status(ex.Message); } });
            tray.ContextMenuStrip.Items.Add("Resume selected profile",null,delegate { try { ResumeAll(); } catch(Exception ex) { Status(ex.Message); } });
            tray.ContextMenuStrip.Items.Add("Quit",null,delegate { Close(); });
            tray.DoubleClick+=delegate { Show(); WindowState=FormWindowState.Normal; Activate(); };
            Resize+=delegate { if(WindowState==FormWindowState.Minimized) Hide(); };
            Deactivate+=delegate { if(engine.IsRecording) FinishRecording(); };
            engine.StatusChanged+=delegate(string message) { UI(delegate { Status(message); }); };
            engine.Error+=delegate(string message) { UI(delegate { Status("Macro: "+message); }); };
            engine.ActionRequested+=delegate(string command) {int epoch=assignmentEpoch;UI(delegate {if(closing || manuallyPaused || epoch!=assignmentEpoch || !profile.AutomationEnabled) return; try {DispatchAction(command);} catch(Exception ex) {Status("Assignment: "+ex.Message);}});};
            engine.PhysicalKeyActivity+=delegate(int key,bool down) { if(down && animationActive) {if(imported!=null && effectRenderer==null && ambientRenderer==null) imported.NotifyKey(key); if(effectRenderer!=null) effectRenderer.NotifyKey(key);} };
            timer.Tick+=delegate { QueueFrame(); };
            contextTimer.Tick+=delegate { ContextTick(); };
            if(!previewOnly) { try {SystemEvents.PowerModeChanged+=OnPowerModeChanged;} catch(InvalidOperationException) { } }
            Shown+=delegate
            {
                if(previewOnly) return;
                previewClock.Start(); Connect();
                bool ok=importAtLaunch==null || Import(importAtLaunch);

                if(ok && (playAtLaunch || profile.ApplyAtLaunch) && (mode.Text!="Imported" || imported!=null)) ApplyLighting();
                try { ConfigureAutomation(); } catch(Exception ex) { Status(ex.Message); }
                contextTimer.Start();
                Guid displayGuid=new Guid("6fe69556-704a-47a0-8f24-c28d936fda47");
                displayNotification=RegisterPowerSettingNotification(Handle,ref displayGuid,0);
                if(trayAtLaunch) BeginInvoke(new Action(delegate { Hide(); }));
            };
            LoadProfile();
        }
        protected override bool ShowWithoutActivation { get { return previewOnly; } }

        private void BuildUI()
        {
            BuildHome();
            TabPage macros=pages.TabPages[1], remaps=pages.TabPages[2], actionsTab=pages.TabPages[3], profileTab=pages.TabPages[4], help=pages.TabPages[5];
            automation=new CheckBox { Text="Enable macros / remaps",Location=new Point(20,18),Width=245 }; macros.Controls.Add(automation);
            automation.CheckedChanged+=delegate { if(!loading) { try {profile.AutomationEnabled=automation.Checked; ConfigureAutomation(); Store.Save(settings);Inspect();}
                catch(Exception ex) {loading=true; automation.Checked=false; loading=false; profile.AutomationEnabled=false; engine.Stop();Status(ex.Message);} } };
            bareHotkeys=new CheckBox {Text="Allow single-key triggers",Location=new Point(20,54),Size=new Size(245,33)};
            bareHotkeys.CheckedChanged+=delegate { if(!loading) {
                bool previous=profile.Macros.AllowBareMacroHotkeys;
                try {profile.Macros.AllowBareMacroHotkeys=bareHotkeys.Checked;using(MacroEngine validation=new MacroEngine(new DrySender(),false)) validation.Configure(profile.Macros);ConfigureAutomation();SaveCurrent();}
                catch(Exception ex) {profile.Macros.AllowBareMacroHotkeys=previous;loading=true;bareHotkeys.Checked=previous;loading=false;Status(ex.Message);}
            } }; macros.Controls.Add(bareHotkeys);
            macroList=new ListBox { Location=new Point(20,90),Size=new Size(240,296) }; macros.Controls.Add(macroList);
            macroList.SelectedIndexChanged+=delegate { LoadMacro(); };
            LabelAt(macros,"Name",283,17); macroName=new TextBox { Location=new Point(283,43),Width=220 }; macros.Controls.Add(macroName);
            LabelAt(macros,"Hotkey  /  press a shortcut",527,17,265); hotkey=new TextBox { Location=new Point(527,43),Width=260 }; macros.Controls.Add(hotkey);
            LabelAt(macros,"Repeats",812,17,94); repeats=new NumericUpDown { Minimum=1,Maximum=100,Value=1,Location=new Point(812,43),Width=80 }; macros.Controls.Add(repeats);
            AttachShortcutRecorder(hotkey);
            LabelAt(macros,"Steps: PRESS C, CHORD Ctrl+C, CLICK LEFT, SCROLL 120, WAIT 100",283,83,640);
            steps=new TextBox { Multiline=true,ScrollBars=ScrollBars.Vertical,Font=new Font("Consolas",10),Location=new Point(283,110),Size=new Size(611,144) }; macros.Controls.Add(steps);
            LabelAt(macros,"Only in app (optional)",283,272,170,26);
            scope=new TextBox { Location=new Point(456,268),Width=196, MaxLength=104 }; macros.Controls.Add(scope);
            LabelAt(macros,"Example   notepad.exe",668,272,235,26);
            recordArea=new TextBox { Multiline=true,ReadOnly=true,Location=new Point(283,311),Size=new Size(611,73),Text="Click Record, enter your sequence in this window, then Stop recording. Keys entered anywhere in this window are recorded. Leaving this window stops recording." }; macros.Controls.Add(recordArea);
            macros.Controls.Add(ButtonAt("New macro",20,402,115,delegate { macroList.ClearSelected(); macroName.Text="New macro"; hotkey.Text="Ctrl+Shift+F8"; steps.Text=""; scope.Clear(); }));
            macros.Controls.Add(ButtonAt("Delete",145,402,115,delegate { if(macroList.SelectedIndex>=0) { profile.Macros.Bindings.RemoveAt(macroList.SelectedIndex); RefreshMacros(); ConfigureAutomation(); SaveCurrent(); } }));
            record=ButtonAt("Record keys",283,402,150,delegate { if(engine.IsRecording) FinishRecording(); else { if(manuallyPaused) throw new InvalidOperationException("Resume before recording."); engine.Stop();engine.Configure(new MacroConfiguration());engine.Start();engine.StartRecording(Handle); record.Text="Stop recording"; recordArea.Focus(); Status("Recording only inside this window. Click Stop recording to keep the sequence."); } }); macros.Controls.Add(record);
            macros.Controls.Add(ButtonAt("Save macro",447,402,140,delegate { SaveMacro(); }));
            macros.Controls.Add(ButtonAt("Cancel playback",600,402,173,delegate { engine.StopPlayback(); }));
            LabelAt(macros,"Esc cancels playback. Blank app scope applies everywhere. You can also use CLICK Mouse4 or CLICK Mouse5.",20,454,905,35);

            LabelAt(remaps,"Remaps affect ordinary, unmodified Windows keyboard input while automation is enabled.",20,20,900,40);
            string[] keyNames=KeyNames();
            LabelAt(remaps,"From key",20,78); fromKey=ComboAt(remaps,20,104,260,keyNames);
            LabelAt(remaps,"To key / action",315,78); toKey=ComboAt(remaps,315,104,260,new string[] {"Disabled"}.Concat(keyNames).ToArray());
            remaps.Controls.Add(ButtonAt("Add remap",610,101,165,delegate {
                MacroConfiguration check=new JavaScriptSerializer().Deserialize<MacroConfiguration>(new JavaScriptSerializer().Serialize(profile.Macros));
                (layerEdit.Checked ? check.LayerRemaps : check.Remaps).Add(new KeyRemap { SourceKey=ParseKey(fromKey.Text),TargetKey=toKey.Text=="Disabled" ? 0 : ParseKey(toKey.Text) });
                try { using(MacroEngine validation=new MacroEngine(new DrySender(),false)) validation.Configure(check); profile.Macros=check; RefreshRemaps(); ConfigureAutomation(); SaveCurrent(); }
                catch(Exception ex) { loading=true;layerKey.Text=profile.Macros.LayerKey==0 ? "None" : KeyLabel(profile.Macros.LayerKey);loading=false;Status(ex.Message); }
            }));
            layerEdit=new CheckBox {Text="Edit secondary layer",Location=new Point(20,150),Size=new Size(265,30)};
            layerEdit.CheckedChanged+=delegate { if(!loading) RefreshRemaps(); }; remaps.Controls.Add(layerEdit);
            layerKey=ComboAt(remaps,315,150,260,new string[] {"None","CapsLock","Menu","Scroll","Insert","Pause"});
            layerKey.SelectedIndexChanged+=delegate { if(!loading) {
                MacroConfiguration check=new JavaScriptSerializer().Deserialize<MacroConfiguration>(new JavaScriptSerializer().Serialize(profile.Macros));
                check.LayerKey=layerKey.Text=="None" ? 0 : ParseKey(layerKey.Text);
                try { using(MacroEngine validation=new MacroEngine(new DrySender(),false)) validation.Configure(check); profile.Macros=check; ConfigureAutomation(); SaveCurrent(); }
                catch(Exception ex) { loading=true; layerKey.Text=profile.Macros.LayerKey==0 ? "None" : KeyLabel(profile.Macros.LayerKey); loading=false; Status(ex.Message); }
            } };
            LabelAt(remaps,"Hold-layer key",610,155,250,25);
            remapList=new ListBox { Location=new Point(20,195),Size=new Size(755,193) }; remaps.Controls.Add(remapList);
            remaps.Controls.Add(ButtonAt("Remove selected",20,407,180,delegate { if(remapList.SelectedIndex>=0) { ActiveRemaps().RemoveAt(remapList.SelectedIndex); RefreshRemaps(); ConfigureAutomation(); SaveCurrent(); } }));
            remaps.Controls.Add(ButtonAt("Manage activation",222,407,180,delegate { Navigate(1);automation.Focus(); }));
            LabelAt(remaps,"These are local software mappings, not new firmware profiles. They apply to other keyboards attached to this PC too.",20,455,900,35);

            profileTab.Controls.Add(ButtonAt("Duplicate",710,103,150,DuplicateProfile));
            BuildProfileTab(profileTab);
            BuildActionsTab(actionsTab);

            startup=new CheckBox { Text="Start quietly with Windows",Location=new Point(20,20),Width=480 };
            help.Controls.Add(startup);
            autoplay=new CheckBox { Text="Apply this lighting profile when the app opens",Location=new Point(490,20),Width=430 };
            autoplay.CheckedChanged+=delegate { if(!loading) { profile.ApplyAtLaunch=autoplay.Checked; Store.Save(settings); } };
            help.Controls.Add(autoplay);
            const string runPath=@"Software\Microsoft\Windows\CurrentVersion\Run";
            if(!previewOnly) {
                try {
                    using(RegistryKey key=Registry.CurrentUser.OpenSubKey(runPath))
                        startup.Checked=key!=null && key.GetValue("Huntsman Local")!=null;
                } catch (System.Security.SecurityException) {startup.Enabled=false;}
                  catch (UnauthorizedAccessException) {startup.Enabled=false;}
            }
            startup.CheckedChanged+=delegate {
                if(loading || previewOnly) return;
                try {
                    using(RegistryKey run=Registry.CurrentUser.CreateSubKey(runPath)) {
                        string own="\""+Application.ExecutablePath+"\" --tray";
                        object existing=run.GetValue("Huntsman Local");
                        if(existing!=null && !String.Equals(existing.ToString(),own,StringComparison.OrdinalIgnoreCase))
                            throw new InvalidOperationException("Another copy already starts with Windows. Its startup entry was preserved.");
                        if(startup.Checked) run.SetValue("Huntsman Local",own);
                        else if(existing!=null) run.DeleteValue("Huntsman Local");
                    }
                } catch(Exception ex) { loading=true;startup.Checked=!startup.Checked;loading=false;Status(ex.Message); }
            };
            BuildHelp(help);
            help.AutoScroll=true;
            LabelAt(help,"IDLE LIGHTING",20,329,860,26);
            idleEnabled=new CheckBox {Text="Dim after inactivity",Location=new Point(20,364),Width=230,Checked=settings.IdleLightingEnabled}; help.Controls.Add(idleEnabled);
            idleMinutes=new NumericUpDown {Minimum=1,Maximum=120,Value=Math.Max(1,Math.Min(120,settings.IdleAfterMinutes)),Location=new Point(270,364),Width=65};help.Controls.Add(idleMinutes); LabelAt(help,"min at brightness",350,366,180,25);
            idlePercent=new NumericUpDown {Minimum=0,Maximum=100,Value=Math.Max(0,Math.Min(100,settings.IdleBrightnessPercent)),Location=new Point(540,364),Width=65};help.Controls.Add(idlePercent);LabelAt(help,"%",615,366,40,25);
            displaySleep=new CheckBox {Text="Turn lighting off while the display is off",Location=new Point(20,404),Width=700,Checked=settings.TurnOffWithDisplay};help.Controls.Add(displaySleep);
            Action saveIdle=delegate {if(!loading){settings.IdleLightingEnabled=idleEnabled.Checked;settings.IdleAfterMinutes=(int)idleMinutes.Value;settings.IdleBrightnessPercent=(int)idlePercent.Value;settings.TurnOffWithDisplay=displaySleep.Checked;Store.Save(settings);}};
            idleEnabled.CheckedChanged+=delegate {saveIdle();};idleMinutes.ValueChanged+=delegate {saveIdle();};idlePercent.ValueChanged+=delegate {saveIdle();};displaySleep.CheckedChanged+=delegate {saveIdle();};
            help.Controls.Add(ButtonAt("Open local profiles",20,450,200,delegate { Directory.CreateDirectory(Store.Root); Process.Start("explorer.exe","\""+Store.Root+"\""); }));
            help.Controls.Add(ButtonAt("Source on GitHub",245,450,220,delegate { Process.Start("https://github.com/reycarrorg/HuntsmanLocal"); }));
            StyleFields(this);
            Navigate(0);
        }

        private TabPage Tab(TabControl tabs,string name) { TabPage tab=new TabPage(name) { BackColor=panel,ForeColor=foreground }; tabs.TabPages.Add(tab); return tab; }
        private Label LabelAt(Control parent,string text,int x,int y,int width=240,int height=23) { Label label=new Label { UseMnemonic=false,Text=text,Location=new Point(x,y),Size=new Size(width,height) }; parent.Controls.Add(label); return label; }
        private Button ButtonAt(string text,int x,int y,int width,Action action) { Button button=new Button { Text=text,Location=new Point(x,y),Size=new Size(width,34),BackColor=Color.FromArgb(44,55,71),ForeColor=foreground,FlatStyle=FlatStyle.Flat,Cursor=Cursors.Hand,UseVisualStyleBackColor=false }; button.FlatAppearance.BorderSize=0; button.Click+=delegate { try { action(); } catch(Exception ex) { Status(ex.Message); } }; return button; }
        private ComboBox ComboAt(Control parent,int x,int y,int width,string[] items) { ComboBox combo=new ComboBox { DropDownStyle=ComboBoxStyle.DropDownList,Location=new Point(x,y),Width=width }; combo.Items.AddRange(items); if(items.Length>0) combo.SelectedIndex=0; parent.Controls.Add(combo); return combo; }
        private void PickColor(Button button) { using(ColorDialog dialog=new ColorDialog { Color=button.BackColor,FullOpen=true }) if(dialog.ShowDialog(this)==DialogResult.OK) { button.BackColor=dialog.Color; button.ForeColor=dialog.Color.GetBrightness()>0.5 ? Color.Black : Color.White; } }
        private void UpdateEffectControls()
        {
            if(primary==null || speed==null || reverse==null) return;
            bool host=IsHostEffect(mode.Text),color=mode.Text=="Static" || mode.Text=="Breathing" || mode.Text=="Custom" || host;
            primary.Enabled=color;secondary.Enabled=mode.Text=="Breathing" || host;speed.Enabled=host;
            reverse.Enabled=mode.Text=="Wave" || mode.Text=="Ripple" || mode.Text=="Wheel" || mode.Text=="Audio meter";
        }
        private void BuildProfileTab(TabPage tab)
        {
            LabelAt(tab,"Local profiles",20,20,690,30).Font=new Font("Segoe UI",13,FontStyle.Bold);
            tab.Controls.Add(ButtonAt("New profile",710,20,150,NewProfile));
            LabelAt(tab,"Each profile keeps lighting, macros, normal assignments and a hold-key layer together.",20,55,890,40);
            tab.Controls.Add(ButtonAt("Rename",20,103,150,delegate {
                string name=AskName("Rename profile",profile.Name);
                if(name==null) return;
                if(settings.Profiles.Any(x=>x!=profile && String.Equals(x.Name,name,StringComparison.OrdinalIgnoreCase))) throw new InvalidOperationException("That profile name is already in use.");
                string before=profile.Name; SaveCurrent(); profile.Name=name;settings.Current=name;
                foreach(MacroStep step in FindProfileReferences(settings.Profiles,before)) step.Text="PROFILE "+name;
                if(settings.DefaultProfile==before) settings.DefaultProfile=name;
                LoadProfile(); ConfigureAutomation(); Store.Save(settings); Status("Profile renamed.");
            }));
            tab.Controls.Add(ButtonAt("Delete",185,103,150,delegate {
                if(settings.Profiles.Count<=1) throw new InvalidOperationException("Keep at least one profile.");
                if(FindProfileReferences(settings.Profiles.Where(p=>p!=profile),profile.Name).Any())
                    throw new InvalidOperationException("Remove shortcuts to this profile before deleting it.");
                if(MessageBox.Show(this,"Delete profile '"+profile.Name+"'? Its original lighting file is preserved.","Delete profile",MessageBoxButtons.YesNo,MessageBoxIcon.Question)!=DialogResult.Yes) return;
                StopAnimation(); engine.Stop(); LocalProfile removed=profile; settings.Profiles.Remove(removed); profile=settings.Profiles[0];
                if(settings.DefaultProfile==removed.Name) settings.DefaultProfile=profile.Name;
                settings.Current=profile.Name; imported=null; LoadProfile(); Store.Save(settings); ConfigureAutomation(); Status("Profile deleted; original imported file preserved.");
            }));
            tab.Controls.Add(ButtonAt("Export profile",350,103,165,delegate {
                SaveCurrent(); using(SaveFileDialog dialog=new SaveFileDialog {Filter="Huntsman profile|*.huntsman.json",FileName=SafeFileName(profile.Name)+".huntsman.json"})
                if(dialog.ShowDialog(this)==DialogResult.OK) {ProfileTransfer.Export(profile,dialog.FileName); Status("Portable profile exported, including its imported lighting and macros.");}
            }));
            tab.Controls.Add(ButtonAt("Import profile",530,103,165,delegate {
                using(OpenFileDialog dialog=new OpenFileDialog {Filter="Huntsman profile|*.huntsman.json",CheckFileExists=true}) if(dialog.ShowDialog(this)==DialogResult.OK) {
                    LocalProfile incoming=ProfileTransfer.Import(dialog.FileName,Store.Root);
                    string originalName=incoming.Name.Length>68 ? incoming.Name.Substring(0,68) : incoming.Name; int suffix=2;
                    while(settings.Profiles.Any(x=>String.Equals(x.Name,incoming.Name,StringComparison.OrdinalIgnoreCase))) incoming.Name=originalName+" ("+(suffix++)+")";
                    StopAnimation(); SaveCurrent(); settings.Profiles.Add(incoming); SwitchProfile(incoming,false,false);
                    Status("Profile imported. Automation and autoplay stay off until you enable them.");
                }
            }));
            LabelAt(tab,"Switch by app",20,168,890,30).Font=new Font("Segoe UI",13,FontStyle.Bold);
            autoSwitch=new CheckBox {Text="Switch profiles when a linked application is active",Location=new Point(20,207),Size=new Size(850,30),Checked=settings.AutoSwitchEnabled};
            autoSwitch.CheckedChanged+=delegate { if(!loading) { settings.AutoSwitchEnabled=autoSwitch.Checked; Store.Save(settings); } }; tab.Controls.Add(autoSwitch);
            LabelAt(tab,"Applications for this profile (process names, separated by commas)",20,251,890,28);
            applicationNames=new TextBox {Location=new Point(20,285),Width=675}; tab.Controls.Add(applicationNames);
            tab.Controls.Add(ButtonAt("Save links",715,281,165,delegate {SaveCurrent(); Status("Application links saved. Your manually selected profile is the fallback.");}));
            LabelAt(tab,"Examples: notepad, code, obs64. Matching is local and checks only the active process name.\nThe profile you select manually returns when you leave linked applications.",20,329,890,62);
            recovery=new CheckBox {Text="Recover lighting after sleep, unplugging or a controller disconnect",Location=new Point(20,412),Size=new Size(870,35),Checked=settings.RecoveryEnabled};
            recovery.CheckedChanged+=delegate { if(!loading) {settings.RecoveryEnabled=recovery.Checked; Store.Save(settings);} }; tab.Controls.Add(recovery);
        }
        private void BuildActionsTab(TabPage tab)
        {
            LabelAt(tab,"Create a shortcut",20,20,880,30).Font=new Font("Segoe UI",13,FontStyle.Bold);
            LabelAt(tab,"Assignments are saved with the selected profile and run only when macros / remaps are enabled.",20,61,880,48);
            LabelAt(tab,"Trigger  ·  press a shortcut",20,123,255); TextBox trigger=new TextBox {Text="Ctrl+Shift+F8",Location=new Point(20,156),Width=250};tab.Controls.Add(trigger);AttachShortcutRecorder(trigger);
            LabelAt(tab,"Action",310,123,250);ComboBox action=ComboAt(tab,310,156,270,new string[] {"Keyboard shortcut","Type text","Mouse click","Mouse wheel","Media key","Launch application","Open website","Switch profile","Switch lighting","Microphone"});
            LabelAt(tab,"Value",20,213,800);TextBox value=new TextBox {Text="Ctrl+C",Location=new Point(20,248),Width=680};tab.Controls.Add(value);
            tab.Controls.Add(ButtonAt("Choose app",720,245,165,delegate {using(OpenFileDialog dialog=new OpenFileDialog {Filter="Applications|*.exe",CheckFileExists=true}) if(dialog.ShowDialog(this)==DialogResult.OK) {action.Text="Launch application";value.Text=dialog.FileName;}}));
            AttachShortcutRecorder(value,delegate {return action.Text=="Keyboard shortcut";});
            LabelAt(tab,"Keyboard shortcut: Ctrl+C. Type text: your message. Mouse click: LEFT / RIGHT / MIDDLE.\nMouse wheel: 120 or -120. Media key: MediaPlayPause / VolumeUp / VolumeMute.\nSwitch profile: exact profile name. Switch lighting: exact effect name.\nMicrophone: TOGGLE / MUTE / UNMUTE / UP / DOWN. Launch uses a selected .exe only.",20,302,880,105);
            action.SelectedIndexChanged+=delegate {value.Text=action.Text=="Mouse click" ? "LEFT" : action.Text=="Mouse wheel" ? "120" : action.Text=="Media key" ? "MediaPlayPause" : action.Text=="Open website" ? "https://" : action.Text=="Switch profile" ? profile.Name : action.Text=="Switch lighting" ? "Static" : action.Text=="Microphone" ? "TOGGLE" : action.Text=="Keyboard shortcut" ? "Ctrl+C" : "";};
            tab.Controls.Add(ButtonAt("Save assignment",20,429,205,delegate {
                string prefix=action.Text=="Keyboard shortcut" ? "CHORD" : action.Text=="Type text" ? "TEXT" : action.Text=="Mouse click" ? "CLICK" : action.Text=="Mouse wheel" ? "SCROLL" : action.Text=="Media key" ? "PRESS" : action.Text=="Launch application" ? "LAUNCH" : action.Text=="Open website" ? "OPENURL" : action.Text=="Switch profile" ? "PROFILE" : action.Text=="Switch lighting" ? "LIGHTING" : "MIC";
                if(prefix=="LAUNCH" || prefix=="OPENURL" || prefix=="PROFILE" || prefix=="LIGHTING" || prefix=="MIC") ValidateAction(prefix+" "+value.Text);
                MacroBinding binding=new MacroBinding {Name=trigger.Text+" - "+action.Text,Steps=ParseSteps(prefix+" "+value.Text)}; ParseHotkey(trigger.Text,binding);
                MacroConfiguration check=new JavaScriptSerializer().Deserialize<MacroConfiguration>(new JavaScriptSerializer().Serialize(profile.Macros));
                int existing=check.Bindings.FindIndex(x=>x.TriggerKey==binding.TriggerKey && x.Modifiers==binding.Modifiers);
                if(existing>=0) {if(MessageBox.Show(this,"Replace the existing assignment on "+trigger.Text+"?","Replace assignment",MessageBoxButtons.YesNo)!=DialogResult.Yes) return;check.Bindings[existing]=binding;} else check.Bindings.Add(binding);
                using(MacroEngine validation=new MacroEngine(new DrySender(),false)) validation.Configure(check);
                profile.Macros=check;RefreshMacros();ConfigureAutomation();SaveCurrent();Status("Assignment saved. Enable macros / remaps to use it; single-key triggers need their explicit checkbox.");
            }));
        }
        private void ValidateAction(string command)
        {
            int split=command.IndexOf(' ');if(split<0) throw new ArgumentException("Action needs a value.");string kind=command.Substring(0,split),value=command.Substring(split+1).Trim();
            if(kind=="LAUNCH") {if(!System.Text.RegularExpressions.Regex.IsMatch(value,@"^[A-Za-z]:[\\/]") || !String.Equals(Path.GetExtension(value),".exe",StringComparison.OrdinalIgnoreCase) || !File.Exists(value)) throw new ArgumentException("Choose an existing application .exe with a full path.");}
            else if(kind=="OPENURL") {Uri uri;if(!Uri.TryCreate(value,UriKind.Absolute,out uri) || (uri.Scheme!="https" && uri.Scheme!="http") || uri.UserInfo.Length>0) throw new ArgumentException("Choose a valid http or https website URL.");}
            else if(kind=="PROFILE") {if(!settings.Profiles.Any(x=>x.Name==value)) throw new ArgumentException("That local profile does not exist.");}
            else if(kind=="LIGHTING") {if(!mode.Items.Contains(value)) throw new ArgumentException("Choose a lighting effect listed in the Lighting tab.");}
            else if(kind=="MIC") {if(Array.IndexOf(new string[] {"TOGGLE","MUTE","UNMUTE","UP","DOWN"},value.ToUpperInvariant())<0) throw new ArgumentException("Microphone action must be TOGGLE, MUTE, UNMUTE, UP or DOWN.");}
            else throw new ArgumentException("Unknown desktop action.");
        }
        internal static IEnumerable<MacroStep> FindProfileReferences(IEnumerable<LocalProfile> profiles,string name)
        {
            const string prefix="PROFILE ";
            foreach(LocalProfile profile in profiles)
                foreach(MacroBinding binding in profile.Macros.Bindings)
                    foreach(MacroStep step in binding.Steps)
                        if(step.Kind==MacroStepKind.Action && step.Text!=null && step.Text.StartsWith(prefix,StringComparison.Ordinal)
                            && String.Equals(step.Text.Substring(prefix.Length).Trim(),name,StringComparison.Ordinal))
                            yield return step;
        }
        private void DispatchAction(string command)
        {
            ValidateAction(command);int split=command.IndexOf(' ');string kind=command.Substring(0,split),value=command.Substring(split+1).Trim();
            if(kind=="LAUNCH") Process.Start(new ProcessStartInfo(value) {UseShellExecute=false,WorkingDirectory=Path.GetDirectoryName(value)});
            else if(kind=="OPENURL") Process.Start(new ProcessStartInfo(new Uri(value).AbsoluteUri) {UseShellExecute=true});
            else if(kind=="PROFILE") SwitchProfile(settings.Profiles.First(x=>x.Name==value),true,false);
            else if(kind=="LIGHTING") {mode.Text=value;ApplyLighting();}
            else if(kind=="MIC") SystemAudioMeter.MicrophoneAction(value);
        }
        private string AskName(string title,string value)
        {
            using(Form dialog=new Form {Text=title,ClientSize=new Size(420,125),FormBorderStyle=FormBorderStyle.FixedDialog,StartPosition=FormStartPosition.CenterParent,MinimizeBox=false,MaximizeBox=false}) {
                TextBox field=new TextBox {Text=value,Location=new Point(18,18),Width=380,MaxLength=80}; dialog.Controls.Add(field);
                Button ok=new Button {Text="Save",DialogResult=DialogResult.OK,Location=new Point(200,68),Width=95}; dialog.Controls.Add(ok);
                Button cancel=new Button {Text="Cancel",DialogResult=DialogResult.Cancel,Location=new Point(305,68),Width=95}; dialog.Controls.Add(cancel); dialog.AcceptButton=ok; dialog.CancelButton=cancel;
                if(dialog.ShowDialog(this)!=DialogResult.OK) return null;
                if(String.IsNullOrWhiteSpace(field.Text)) throw new InvalidOperationException("A profile needs a name.");
                return field.Text.Trim();
            }
        }
        private static void AttachShortcutRecorder(TextBox box,Func<bool> enabled=null)
        {
            box.KeyDown+=delegate(object sender,KeyEventArgs e) {
                if(enabled!=null && !enabled()) return;
                if(e.KeyCode==Keys.Tab || e.KeyCode==Keys.Escape || (e.Alt && e.KeyCode==Keys.F4)) return;
                e.SuppressKeyPress=true;
                if(e.KeyCode==Keys.ControlKey || e.KeyCode==Keys.Menu || e.KeyCode==Keys.ShiftKey || e.KeyCode==Keys.LWin || e.KeyCode==Keys.RWin) return;
                if(e.KeyCode==Keys.Back && e.Modifiers==Keys.None) {box.Clear();return;}
                box.Text=(e.Control?"Ctrl+":"")+(e.Alt?"Alt+":"")+(e.Shift?"Shift+":"")+KeyLabel((int)e.KeyCode);
                box.SelectAll();
            };
        }
        private static string SafeFileName(string text) { foreach(char ch in Path.GetInvalidFileNameChars()) text=text.Replace(ch,'_'); return text; }
        private List<KeyRemap> ActiveRemaps() { return layerEdit.Checked ? profile.Macros.LayerRemaps : profile.Macros.Remaps; }
        private void Status(string text) { status.Text=text; }
        private void SwitchProfile(LocalProfile selected,bool apply,bool automatic)
        {
            StopAnimation(); SaveCurrent(); engine.Stop(); profile=selected; settings.Current=profile.Name;
            if(!automatic) settings.DefaultProfile=profile.Name;
            imported=null; LoadProfile(); ConfigureAutomation(); Store.Save(settings);
            if(apply && keyboard!=null && !manuallyPaused) ApplyLighting();
            else {
                lightingWanted=false;recoveryWanted=false;
                if(apply && keyboard==null)
                    Status("Profile selected for preview. Connect your keyboard before applying it.");
            }
        }
        private static string NormalizeProcessName(string value)
        {
            string name=Path.GetFileName(value.Trim());
            if(name.EndsWith(".exe",StringComparison.OrdinalIgnoreCase)) name=name.Substring(0,name.Length-4);
            if(name.Length>100 || name.Any(ch=>Char.IsControl(ch))) throw new InvalidDataException("Invalid application name.");
            return name;
        }
        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window,out uint pid);
        [StructLayout(LayoutKind.Sequential)] private struct LastInput {public uint Size,Tick;}
        [DllImport("user32.dll")] private static extern bool GetLastInputInfo(ref LastInput info);
        [DllImport("user32.dll")] private static extern IntPtr RegisterPowerSettingNotification(IntPtr recipient,ref Guid setting,int flags);
        [DllImport("user32.dll")] private static extern bool UnregisterPowerSettingNotification(IntPtr handle);
        protected override void WndProc(ref Message message)
        {
            if(message.Msg==0x218 && message.WParam.ToInt64()==0x8013 && message.LParam!=IntPtr.Zero) {
                Guid setting=(Guid)Marshal.PtrToStructure(message.LParam,typeof(Guid));
                if(setting==new Guid("6fe69556-704a-47a0-8f24-c28d936fda47") && Marshal.ReadInt32(message.LParam,16)==4) displayOff=Marshal.ReadInt32(message.LParam,20)==0;
            }
            base.WndProc(ref message);
        }
        private void ContextTick()
        {
            if(closing || previewOnly || manuallyPaused) return;
            try {
                if(settings.RecoveryEnabled && recoveryWanted && DateTime.UtcNow>=nextRecovery) {
                    nextRecovery=DateTime.UtcNow.AddSeconds(Math.Min(30,5*Math.Pow(2,Math.Min(recoveryAttempt++,3))));
                    Connect();
                    if(keyboard!=null) {recoveryWanted=false; if(lightingWanted) ApplyLighting(); ConfigureAutomation();}
                    return;
                }
                if(settings.RecoveryEnabled && lightingWanted && keyboard!=null && !animationActive && DateTime.UtcNow>=nextHeartbeat) {
                    nextHeartbeat=DateTime.UtcNow.AddSeconds(5);
                    try {keyboard.VerifyLightingConnection();} catch(Exception ex) {MarkRecovery(ex.Message);}
                }
                if(keyboard!=null && lightingWanted && !recoveryWanted) {
                    LastInput input=new LastInput {Size=(uint)Marshal.SizeOf(typeof(LastInput))};
                    bool idle=settings.IdleLightingEnabled && GetLastInputInfo(ref input) && unchecked((uint)Environment.TickCount-input.Tick)>=(uint)Math.Max(1,settings.IdleAfterMinutes)*60000U;
                    bool dim=idle || (settings.TurnOffWithDisplay && displayOff);
                    int level=settings.TurnOffWithDisplay && displayOff ? 0 : dim ? profile.Brightness*Math.Max(0,Math.Min(100,settings.IdleBrightnessPercent))/100 : profile.Brightness;
                    if(level!=idleAppliedBrightness) {
                        keyboard.SetBrightness(level);idleAppliedBrightness=level;
                    }
                }
                if(settings.AutoSwitchEnabled && keyboard!=null && !recoveryWanted && !engine.IsRecording && !engine.IsPlaying) {
                    uint pid; GetWindowThreadProcessId(GetForegroundWindow(),out pid);
                    if(pid==0 || pid==(uint)Process.GetCurrentProcess().Id) return;
                    string active; using(Process process=Process.GetProcessById((int)pid)) active=process.ProcessName;
                    LocalProfile selected=settings.Profiles.FirstOrDefault(x=>x.Applications!=null && x.Applications.Any(app=>String.Equals(app,active,StringComparison.OrdinalIgnoreCase)))
                        ?? settings.Profiles.FirstOrDefault(x=>x.Name==settings.DefaultProfile);
                    if(selected!=null && selected!=profile) {SwitchProfile(selected,true,true); Status("Active application profile: "+profile.Name);}
                }
            } catch(ArgumentException) { } catch(System.ComponentModel.Win32Exception) { }
            catch(Exception ex) {Status("Keyboard profile: "+ex.Message);}
        }
        private void MarkRecovery(string message)
        {
            StopAnimation(); ConfigureAutomation(); recoveryWanted=settings.RecoveryEnabled && lightingWanted && !manuallyPaused && File.Exists(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,@"OpenRGB\OpenRGB.exe"));
            nextRecovery=DateTime.UtcNow.AddSeconds(Math.Min(40,5*Math.Pow(2,Math.Min(recoveryAttempt++,3))));
            Status(recoveryWanted ? "Keyboard disconnected. Waiting to reconnect: "+message : "Lighting stopped: "+message);
        }
        private void OnPowerModeChanged(object sender,PowerModeChangedEventArgs e)
        {
            if(e.Mode==PowerModes.Suspend) UI(delegate {StopAnimation(); engine.Stop();});
            else if(e.Mode==PowerModes.Resume) UI(delegate {if(!manuallyPaused) {ConfigureAutomation(); if(settings.RecoveryEnabled && lightingWanted) {recoveryWanted=true; nextRecovery=DateTime.UtcNow.AddSeconds(3);}}});
        }
        private void UI(Action action) { if(!closing && IsHandleCreated) { try { BeginInvoke(action); } catch(InvalidOperationException) { } } }
        private void LoadProfile()
        {
            loading=true; profiles.Items.Clear(); profiles.Items.AddRange(settings.Profiles.ToArray()); profiles.SelectedItem=profile;
            mode.Text=profile.Mode; brightness.Value=Math.Max(0,Math.Min(255,profile.Brightness)); primary.BackColor=Color.FromArgb(profile.Primary); secondary.BackColor=Color.FromArgb(profile.Secondary);
            speed.Value=Math.Max(1,Math.Min(4,profile.Speed)); reverse.Checked=profile.Reverse; automation.Checked=profile.AutomationEnabled;
            autoplay.Checked=profile.ApplyAtLaunch;
            bareHotkeys.Checked=profile.Macros.AllowBareMacroHotkeys;
            layerKey.Text=profile.Macros.LayerKey==0 ? "None" : KeyLabel(profile.Macros.LayerKey);
            gameMode.Checked=profile.GameModeEnabled;
            applicationNames.Text=String.Join(", ",profile.Applications ?? new List<string>());
            RefreshMacros(); RefreshRemaps(); loading=false;
            canvas=PreviewFrame.Copy(profile.CustomRows); undoPaint.Clear(); preview.Selected=null; preview.Pixels=canvas;
            preview.Invalidate();
            imported=ProfileLightingFile.Load(profile.ImportedPath,out importedIssue);
            UpdateEffectControls(); RefreshHome();
        }
        private void SaveCurrent()
        {
            profile.Mode=mode.Text; profile.Brightness=brightness.Value; profile.Primary=primary.BackColor.ToArgb(); profile.Secondary=secondary.BackColor.ToArgb();
            profile.Speed=(int)speed.Value; profile.Reverse=reverse.Checked; profile.AutomationEnabled=automation.Checked; settings.Current=profile.Name;
            profile.ApplyAtLaunch=autoplay.Checked;
            profile.GameModeEnabled=gameMode.Checked;
            profile.Applications=applicationNames.Text.Split(new char[] {',',';'},StringSplitOptions.RemoveEmptyEntries).Select(x=>NormalizeProcessName(x)).Where(x=>x.Length>0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if(canvas!=null) profile.CustomRows=PreviewFrame.Copy(canvas);
            Store.Save(settings); Status("Local profile saved: "+profile.Name);
        }
        private void Connect()
        {
            StopAnimation();
            try
            {
                if(keyboard!=null) keyboard.Dispose();
                keyboard=new RazerDevice(); original=keyboard.ReadState();
                deviceLabel.Text="Huntsman Tournament Edition   /   Connected   /   FW "+original.Firmware;
                deviceLabel.ForeColor=mint; reconnect.Text="Reconnect";
                Status("Connected. Preview your changes here, then select Apply to keyboard.");
            }
            catch(Exception ex) {
                if(keyboard!=null) {try {keyboard.Dispose();} catch { }}
                keyboard=null; deviceLabel.Text="Keyboard unavailable   /   On-screen preview";
                deviceLabel.ForeColor=muted; reconnect.Text="Connect";
                Status(ex.Message+" Use Lighting check to preview on screen.");
            }
        }
        private void Hardware(Action action) {
            for(int i=0;i<100 && Volatile.Read(ref frameBusy)!=0;i++) Thread.Sleep(10);
            if(frameBusy!=0) { Status("Keyboard is busy; reconnect if it does not respond."); return; }
            try { if(keyboard==null) throw new InvalidOperationException("Connect your keyboard first."); action(); } catch(Exception ex) {if(ex is IOException || ex is System.ComponentModel.Win32Exception || ex is ObjectDisposedException) MarkRecovery(ex.Message); else Status(ex.Message);}
        }
        private void ApplyLighting()
        {
            if(previewOnly) return;
            if(manuallyPaused) { Status("Resume controls first.");return; }
            if(mode.Text=="Imported" && imported==null) { Status(ProfileLightingFile.ImportHint(importedIssue)); return; }
            lightingWanted=true; recoveryWanted=false;
            StopAnimation();
            ConfigureAutomation();
            if(keyboard==null) {
                recoveryWanted=settings.RecoveryEnabled;
                if(recoveryWanted) nextRecovery=DateTime.UtcNow.AddSeconds(5);
                Status(recoveryWanted
                    ? "Keyboard unavailable. The app will retry. Use Connect to try now or Lighting check to preview."
                    : "Keyboard unavailable. Choose Connect when it is ready, or use Lighting check to preview.");
                return;
            }
            Hardware(delegate {
                if(mode.Text=="Imported" && imported==null) throw new InvalidOperationException("Choose an animation file first.");
                keyboard.StageBrightness(brightness.Value);
                idleAppliedBrightness=brightness.Value;
                if(original.GameMode!=gameMode.Checked) {
                    keyboard.SetGameMode(gameMode.Checked);
                    original.GameMode=keyboard.ReadState().GameMode;
                    if(original.GameMode!=gameMode.Checked) throw new InvalidOperationException("Game mode did not change. Try Fn + F10.");
                }
                effectRenderer=null;
                if(audioMeter!=null) {audioMeter.Dispose();audioMeter=null;}
                if(mode.Text=="Imported")
                {
                    imported.WavePeriodSeconds=profile.WavePeriodSeconds; imported.WaveWidthScale=profile.WaveWidthScale;
                    imported.StarDensityScale=profile.StarDensityScale; imported.StarLifetimeSeconds=profile.StarLifetimeSeconds; imported.RippleDurationSeconds=profile.RippleDurationSeconds;
                    frames=0; animationActive=true; animationClock.Restart(); timer.Start(); EnsureEngine(); Status("Starting local frames for "+imported.Name+". Physical appearance is not yet confirmed.");
                }
                else if(mode.Text=="Ambient") {
                    ambientRenderer=new AmbientLighting();frames=0;animationActive=true;animationClock.Restart();timer.Start();ConfigureAutomation();
                    Status("Ambient lighting samples the primary display locally, twice per second. No screenshots are saved.");
                }
                else if(IsHostEffect(mode.Text)) {
                    Color a=primary.BackColor,b=secondary.BackColor;
                    effectRenderer=new LightingEffects(mode.Text,new byte[] {a.R,a.G,a.B},new byte[] {b.R,b.G,b.B},(int)speed.Value,reverse.Checked);
                    if(mode.Text=="Audio meter") audioMeter=new SystemAudioMeter();
                    frames=0; animationActive=true; animationClock.Restart(); timer.Start(); ConfigureAutomation(); Status(mode.Text+" is streaming locally. No microphone or recording is used.");
                }
                else if(mode.Text=="Custom")
                { EnsurePixels(); SendFrame(preview.Pixels); Status("Custom key colors sent through "+keyboard.LightingBackendName+". Check the keyboard's appearance."); }
                else {
                    Color a=primary.BackColor,b=secondary.BackColor;
                    keyboard.ApplyEffect(mode.Text,a.R,a.G,a.B,b.R,b.G,b.B,(int)speed.Value,reverse.Checked);
                    Status(mode.Text+" lighting requested through "+keyboard.LightingBackendName+". Check the keyboard's appearance.");
                }
                recoveryAttempt=0; string appliedStatus=status.Text;
                SaveCurrent(); Status(appliedStatus);
            });
        }
        private void EnsurePixels()
        {
            if(canvas==null) canvas=PreviewFrame.Solid(primary.BackColor);
            preview.Pixels=canvas;
        }
        private void SendFrame(byte[][] pixels)
        {
            keyboard.WriteFrame(pixels);
        }
        private void QueueFrame()
        {
            if(!animationActive || (imported==null && effectRenderer==null && ambientRenderer==null) || keyboard==null || Interlocked.CompareExchange(ref frameBusy,1,0)!=0) return;
            frameIdle.Reset();
            double seconds=animationClock.Elapsed.TotalSeconds;
            ChromaProfile renderer=imported;
            LightingEffects hostRenderer=effectRenderer;
            SystemAudioMeter meter=audioMeter;
            AmbientLighting ambient=ambientRenderer;
            RazerDevice device=keyboard;

            int generation=animationGeneration;
            ThreadPool.QueueUserWorkItem(delegate {
                try {
                    if(hostRenderer!=null && meter!=null) hostRenderer.AudioLevel=meter.ReadLevel();
                    byte[][] frame=ambient!=null ? ambient.Render(seconds) : hostRenderer==null ? renderer.Render(seconds) : hostRenderer.Render(seconds); device.WriteFrame(frame); int count=Interlocked.Increment(ref frames);
                    if(count==1 || count%3==0) UI(delegate {
                        if(generation!=animationGeneration || !animationActive) return;
                        preview.Pixels=frame;preview.Invalidate();
                        if(count==1) Status("Streaming "+mode.Text+". If keys stay dark, select Restore Wave.");
                    });

                }
                catch(Exception ex) {
                    string message=ex.Message;
                    UI(delegate { if(generation==animationGeneration) MarkRecovery(message); });
                }
                finally { frameIdle.Set(); Interlocked.Exchange(ref frameBusy,0); }
            });
        }
        private void StopAnimation()
        {
            timer.Stop(); animationActive=false; animationClock.Stop(); animationGeneration++;
            // Workers only enqueue UI updates; they never wait for the UI thread.
            // Do not replace or dispose their renderer/device until the writer drains.
            if(!frameIdle.WaitOne(5000)) throw new InvalidOperationException("The lighting writer is still stopping. Try again shortly; its device and profile were preserved.");
            if(audioMeter!=null) {audioMeter.Dispose();audioMeter=null;}
            if(ambientRenderer!=null) {ambientRenderer.Dispose();ambientRenderer=null;}
        }
        private static bool IsHostEffect(string name) {return Array.IndexOf(new string[] {"Reactive","Ripple","Starlight","Fire","Wheel","Audio meter"},name)>=0;}
        private bool Import(string path)
        {
            try
            {
                ChromaProfile importedProfile=ChromaProfile.Load(path);
                string dir=Path.Combine(Store.Root,"Imported"); Directory.CreateDirectory(dir);
                string copy=Path.Combine(dir,importedProfile.SourceSha256+".ChromaEffects");
                if(!File.Exists(copy)) File.Copy(path,copy,false);
                if(ChromaProfile.Load(copy).SourceSha256!=importedProfile.SourceSha256)
                    throw new InvalidDataException("The existing lighting copy has changed. It was preserved.");
                StopAnimation(); SaveCurrent(); engine.Stop(); lightingWanted=false;recoveryWanted=false; imported=importedProfile;
                LocalProfile existing=settings.Profiles.FirstOrDefault(x=>x.ImportedPath==copy);
                if(existing==null) {
                    string stem=String.IsNullOrWhiteSpace(imported.Name) ? "Imported lighting" : imported.Name.Trim();
                    if(stem.Length>68) stem=stem.Substring(0,68);
                    string name=stem;int suffix=2;
                    while(settings.Profiles.Any(x=>String.Equals(x.Name,name,StringComparison.OrdinalIgnoreCase))) name=stem+" ("+(suffix++)+")";
                    existing=new LocalProfile {Name=name,Mode="Imported",ImportedPath=copy,Brightness=brightness.Value};
                    settings.Profiles.Add(existing);
                }
                existing.Mode="Imported"; profile=existing; settings.Current=settings.DefaultProfile=profile.Name; LoadProfile(); SaveCurrent();
                ConfigureAutomation();
                Status("Imported "+imported.Name+". Select Apply to keyboard to start playback.");return true;
            }
            catch(Exception ex) { Status("Import failed: "+ex.Message);return false; }
        }
        private void EnsureEngine() { if(manuallyPaused) throw new InvalidOperationException("Resume controls before recording."); if(!engine.IsRunning) { ConfigureAutomation(); if(!engine.IsRunning) { engine.Configure(new MacroConfiguration()); engine.Start(); } } }
        private void ConfigureAutomation()
        {
            assignmentEpoch++;
            engine.Stop();
            if(previewOnly || manuallyPaused) return;
            engine.Configure(profile.AutomationEnabled ? profile.Macros : new MacroConfiguration());
            if(profile.AutomationEnabled || (animationActive && (mode.Text=="Imported" || mode.Text=="Reactive" || mode.Text=="Ripple"))) engine.Start();
        }
        private void RefreshMacros() {
            macroList.Items.Clear();scope.Clear();steps.Clear();hotkey.Clear();macroName.Clear();repeats.Value=1;
            foreach(MacroBinding binding in profile.Macros.Bindings) macroList.Items.Add(binding.Name);
            if(macroList.Items.Count>0) macroList.SelectedIndex=0;
        }
        private void RefreshRemaps() { remapList.Items.Clear(); foreach(KeyRemap remap in ActiveRemaps()) remapList.Items.Add(((Keys)remap.SourceKey)+" → "+(remap.TargetKey==0 ? "Disabled" : KeyLabel(remap.TargetKey))); }
        private void LoadMacro()
        {
            if(macroList.SelectedIndex<0) return;
            MacroBinding binding=profile.Macros.Bindings[macroList.SelectedIndex]; macroName.Text=binding.Name;
            scope.Text=binding.ForegroundProcess ?? ""; hotkey.Text=FormatHotkey(binding); repeats.Value=binding.RepeatCount; steps.Text=FormatSteps(binding.Steps);
        }
        private void SaveMacro()
        {
            MacroBinding binding=new MacroBinding { Name=String.IsNullOrWhiteSpace(macroName.Text) ? "Macro" : macroName.Text,RepeatCount=(int)repeats.Value,Steps=ParseSteps(steps.Text) };
            binding.ForegroundProcess=MacroEngine.NormalizeScope(scope.Text);
            ParseHotkey(hotkey.Text,binding);
            foreach(MacroStep step in binding.Steps)
                if(step.Kind==MacroStepKind.Action) ValidateAction(step.Text);
            MacroConfiguration check=new JavaScriptSerializer().Deserialize<MacroConfiguration>(new JavaScriptSerializer().Serialize(profile.Macros));
            if(macroList.SelectedIndex>=0) check.Bindings[macroList.SelectedIndex]=binding; else check.Bindings.Add(binding);
            using(MacroEngine validation=new MacroEngine(new DrySender(),false)) validation.Configure(check);
            profile.Macros=check; RefreshMacros(); macroList.SelectedIndex=check.Bindings.IndexOf(binding); ConfigureAutomation(); SaveCurrent();
        }
        private void FinishRecording()
        {
            List<MacroStep> recorded=engine.StopRecording(); record.Text="Record keys";
            if(recorded.Count>0) steps.Text=FormatSteps(recorded);
            ConfigureAutomation();
            Status("Recording stopped. Save the macro to keep it.");
        }
        private void TuneImported()
        {
            if(imported==null) { Status("Import your animation profile first."); return; }
            using(Form dialog=new Form { Text="Tune animation",ClientSize=new Size(440,355),StartPosition=FormStartPosition.CenterParent,FormBorderStyle=FormBorderStyle.FixedDialog,MaximizeBox=false,MinimizeBox=false,BackColor=panel,ForeColor=foreground,Font=Font })
            {
                string[] labels={"Wave period (seconds)","Wave width multiplier","Twinkle density multiplier","Twinkle lifetime (seconds)","Key ripple duration (seconds)"};
                decimal[] values={(decimal)profile.WavePeriodSeconds,(decimal)profile.WaveWidthScale,(decimal)profile.StarDensityScale,(decimal)profile.StarLifetimeSeconds,(decimal)profile.RippleDurationSeconds};
                NumericUpDown[] knobs=new NumericUpDown[5];
                for(int i=0;i<5;i++) {
                    LabelAt(dialog,labels[i],20,20+i*45,260,27);
                    knobs[i]=new NumericUpDown { DecimalPlaces=2,Minimum=0.1m,Maximum=120,Increment=0.1m,Value=Math.Max(0.1m,Math.Min(120m,values[i])),Location=new Point(290,20+i*45),Width=120 };
                    dialog.Controls.Add(knobs[i]);
                }
                LabelAt(dialog,"Tune the local interpretation; your original profile file stays intact.",20,255,390,38);
                Button ok=ButtonAt("Save tuning",265,307,145,delegate { dialog.DialogResult=DialogResult.OK; dialog.Close(); }); dialog.Controls.Add(ok);
                if(dialog.ShowDialog(this)==DialogResult.OK) {
                    profile.WavePeriodSeconds=(double)knobs[0].Value; profile.WaveWidthScale=(double)knobs[1].Value; profile.StarDensityScale=(double)knobs[2].Value;
                    profile.StarLifetimeSeconds=(double)knobs[3].Value; profile.RippleDurationSeconds=(double)knobs[4].Value;
                    SaveCurrent(); if(animationActive) ApplyLighting();
                }
            }
        }
        internal static int ParseKey(string text)
        {
            text=text.Trim().ToUpperInvariant();
            if(text=="MENU" || text=="APPS") return (int)Keys.Apps;
            if(text=="CTRL") return (int)Keys.ControlKey; if(text=="ALT") return (int)Keys.Menu; if(text=="SHIFT") return (int)Keys.ShiftKey;
            if(text=="WIN") return (int)Keys.LWin; if(text=="ESC") return (int)Keys.Escape;
            if(text.Length==1 && text[0]>='0' && text[0]<='9') return (int)Keys.D0+(text[0]-'0');
            Keys key; if(!Enum.TryParse<Keys>(text,true,out key) || (int)key<1 || (int)key>255) throw new ArgumentException("Unknown key: "+text);
            return (int)key;
        }
        private static string[] KeyNames() { List<string> names=new List<string>(); for(char c='A';c<='Z';c++) names.Add(c.ToString()); for(int i=0;i<10;i++) names.Add(i.ToString()); names.AddRange(new string[] {"Menu","Space","Enter","Tab","Back","CapsLock","PrintScreen","Insert","Delete","Home","End","PageUp","PageDown","Left","Right","Up","Down","F1","F2","F3","F5","F6","F7","F8","F9","F10","F11","F12","VolumeMute","VolumeDown","VolumeUp","MediaNextTrack","MediaPreviousTrack","MediaStop","MediaPlayPause","BrowserBack","BrowserForward","BrowserHome","LaunchMail","SelectMedia","Scroll","Pause","OemMinus","Oemplus","Oemcomma","OemPeriod","OemQuestion","OemSemicolon","OemQuotes","OemOpenBrackets","OemCloseBrackets","OemPipe","Oemtilde"}); return names.ToArray(); }
        private static void ParseHotkey(string text,MacroBinding binding)
        {
            string[] parts=text.Split('+'); if(parts.Length<1 || String.IsNullOrWhiteSpace(parts[parts.Length-1])) throw new ArgumentException("Choose a key or hotkey such as Ctrl+Shift+F8.");
            for(int i=0;i<parts.Length-1;i++) { string p=parts[i].Trim().ToUpperInvariant(); if(p=="CTRL" || p=="CONTROL") binding.Modifiers|=MacroModifiers.Control; else if(p=="ALT") binding.Modifiers|=MacroModifiers.Alt; else if(p=="SHIFT") binding.Modifiers|=MacroModifiers.Shift; else if(p=="WIN") binding.Modifiers|=MacroModifiers.Windows; else throw new ArgumentException("Unknown hotkey modifier."); }
            binding.TriggerKey=ParseKey(parts[parts.Length-1]);
        }
        private static string FormatHotkey(MacroBinding binding)
        { string text=""; if((binding.Modifiers&MacroModifiers.Control)!=0) text+="Ctrl+"; if((binding.Modifiers&MacroModifiers.Alt)!=0) text+="Alt+"; if((binding.Modifiers&MacroModifiers.Shift)!=0) text+="Shift+"; if((binding.Modifiers&MacroModifiers.Windows)!=0) text+="Win+"; return text+KeyLabel(binding.TriggerKey); }
        internal static List<MacroStep> ParseSteps(string text)
        {
            List<MacroStep> result=new List<MacroStep>();
            foreach(string original in text.Replace("\r","").Split('\n'))
            {
                if(String.IsNullOrWhiteSpace(original)) continue;
                int split=original.IndexOf(' '); if(split<0) throw new ArgumentException("Each step needs an action and value.");
                string action=original.Substring(0,split).ToUpperInvariant(),value=original.Substring(split+1);
                if(action=="WAIT") result.Add(new MacroStep { Kind=MacroStepKind.Delay,DelayMilliseconds=Int32.Parse(value) });
                else if(action=="TEXT") result.Add(new MacroStep { Kind=MacroStepKind.Text,Text=value });
                else if(action=="LAUNCH" || action=="OPENURL" || action=="PROFILE" || action=="LIGHTING" || action=="MIC") result.Add(new MacroStep {Kind=MacroStepKind.Action,Text=action+" "+value});
                else if(action=="SCROLL") result.Add(new MacroStep {Kind=MacroStepKind.MouseWheel,MouseData=Int32.Parse(value)});
                else if(action=="CLICK" || action=="MOUSEDOWN" || action=="MOUSEUP") {
                    int button=MouseButton(value);
                    if(action!="MOUSEUP") result.Add(new MacroStep {Kind=MacroStepKind.MouseDown,VirtualKey=button});
                    if(action!="MOUSEDOWN") result.Add(new MacroStep {Kind=MacroStepKind.MouseUp,VirtualKey=button});
                }
                else if(action=="CHORD") {
                    MacroBinding chord=new MacroBinding(); ParseHotkey(value,chord);
                    List<int> modifiers=new List<int>();
                    if((chord.Modifiers&MacroModifiers.Control)!=0) modifiers.Add((int)Keys.ControlKey);
                    if((chord.Modifiers&MacroModifiers.Alt)!=0) modifiers.Add((int)Keys.Menu);
                    if((chord.Modifiers&MacroModifiers.Shift)!=0) modifiers.Add((int)Keys.ShiftKey);
                    if((chord.Modifiers&MacroModifiers.Windows)!=0) modifiers.Add((int)Keys.LWin);
                    foreach(int key in modifiers) result.Add(new MacroStep {Kind=MacroStepKind.KeyDown,VirtualKey=key});
                    result.Add(new MacroStep {Kind=MacroStepKind.KeyDown,VirtualKey=chord.TriggerKey}); result.Add(new MacroStep {Kind=MacroStepKind.KeyUp,VirtualKey=chord.TriggerKey});
                    modifiers.Reverse(); foreach(int key in modifiers) result.Add(new MacroStep {Kind=MacroStepKind.KeyUp,VirtualKey=key});
                }
                else if(action=="DOWN" || action=="UP" || action=="PRESS") { int key=ParseKey(value); if(action!="UP") result.Add(new MacroStep { Kind=MacroStepKind.KeyDown,VirtualKey=key }); if(action!="DOWN") result.Add(new MacroStep { Kind=MacroStepKind.KeyUp,VirtualKey=key }); }
                else throw new ArgumentException("Use PRESS, DOWN, UP, WAIT or TEXT.");
            }
            return result;
        }
        private static int MouseButton(string text) {switch(text.Trim().ToUpperInvariant()){case "LEFT":return 1;case "RIGHT":return 2;case "MIDDLE":return 4;case "MOUSE4":case "X1":return 5;case "MOUSE5":case "X2":return 6;default:throw new ArgumentException("Mouse button must be LEFT, RIGHT, MIDDLE, Mouse4 or Mouse5.");}}
        private static string FormatSteps(List<MacroStep> list)
        { return String.Join(Environment.NewLine,list.Select(x=>x.Kind==MacroStepKind.Delay ? "WAIT "+x.DelayMilliseconds : x.Kind==MacroStepKind.Text ? "TEXT "+x.Text : x.Kind==MacroStepKind.Action ? x.Text : x.Kind==MacroStepKind.MouseWheel ? "SCROLL "+x.MouseData : x.Kind==MacroStepKind.MouseDown || x.Kind==MacroStepKind.MouseUp ? (x.Kind==MacroStepKind.MouseDown ? "MOUSEDOWN " : "MOUSEUP ")+(x.VirtualKey==1 ? "LEFT" : x.VirtualKey==2 ? "RIGHT" : x.VirtualKey==5 ? "Mouse4" : x.VirtualKey==6 ? "Mouse5" : "MIDDLE") : (x.Kind==MacroStepKind.KeyDown ? "DOWN " : "UP ")+((Keys)x.VirtualKey))); }
        private sealed class DrySender : IMacroInputSender { public void EnsureTargetAllowed() {} public void SendKey(int key,bool down) {} public void SendText(string text) {} }
        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            try { StopAnimation(); }
            catch(Exception ex) { e.Cancel=true; Status(ex.Message); base.OnFormClosing(e); return; }
            closing=true; engine.Dispose();
            if(keyboard!=null) keyboard.Dispose(); previewClock.Dispose();
            contextTimer.Stop(); contextTimer.Dispose(); if(!previewOnly) SystemEvents.PowerModeChanged-=OnPowerModeChanged;
            if(displayNotification!=IntPtr.Zero) UnregisterPowerSettingNotification(displayNotification);
            tray.Visible=false; tray.Dispose(); timer.Dispose(); frameIdle.Dispose();
            base.OnFormClosing(e);
        }
        internal void RenderPreview(string path)
        {
            if(imported==null && !String.IsNullOrEmpty(importAtLaunch)) {
                imported=ChromaProfile.Load(importAtLaunch); preview.Pixels=imported.Render(1.5); mode.Text="Imported";
                loading=true; profiles.Items.Clear(); profiles.Items.Add(imported.Name); profiles.SelectedIndex=0; loading=false;
            }
            deviceLabel.Text="Huntsman Tournament Edition   /   Offline preview"; RefreshHome();
            using(Bitmap image=new Bitmap(Width,Height)) { DrawToBitmap(image,new Rectangle(Point.Empty,image.Size)); image.Save(path); }
            TabControl tabs=Controls.OfType<TabControl>().First();
            foreach(TabPage tab in tabs.TabPages) {
                Navigate(tabs.TabPages.IndexOf(tab));Application.DoEvents();
                string file="interface-"+tab.Text.Replace(" & ","-").Replace(" ","-").ToLowerInvariant()+".png";
                using(Bitmap image=new Bitmap(Width,Height)) {DrawToBitmap(image,new Rectangle(Point.Empty,image.Size));image.Save(Path.Combine(Path.GetDirectoryName(path),file));}
            }
        }
    }
    internal static class Entry
    {
        [STAThread] private static int Main(string[] args)
        {
            if(args.Contains("--lighting-check")) {
                try { return LightingCheckWindow.OpenStandalone(args); }
                catch(Exception ex) { Console.Error.WriteLine(ex.Message); return 1; }
            }
            if(args.Contains("--check-profile")) {
                if(args.Length!=2 || args[0]!="--check-profile" || args[1].StartsWith("--",StringComparison.Ordinal)) {
                    Console.Error.WriteLine("Usage: HuntsmanLocal.exe --check-profile example.ChromaEffects");
                    return 2;
                }
                try { return Compatibility.Check(args[1]); }
                catch(Exception ex) { Console.Error.WriteLine(ex.Message); return 1; }
            }
            if(args.Contains("--quit")) {
                try { using(EventWaitHandle quit=EventWaitHandle.OpenExisting(@"Local\HuntsmanLocal.Quit")) quit.Set(); return 0; }
                catch(WaitHandleCannotBeOpenedException) { return 0; }
            }
            string import=null; bool play=false,quiet=false;
            for(int i=0;i<args.Length;i++) { if(args[i]=="--import" && i+1<args.Length) import=args[++i]; if(args[i]=="--play") play=true; if(args[i]=="--tray") quiet=true; }
            bool created;
            using(Mutex mutex=new Mutex(true,@"Local\HuntsmanLocal.Main",out created))
            {
                if(!created) {
                    try { using(EventWaitHandle show=EventWaitHandle.OpenExisting(@"Local\HuntsmanLocal.Show")) show.Set(); } catch(WaitHandleCannotBeOpenedException) { }
                    return 0;
                }
                try {
                    Application.EnableVisualStyles(); Application.SetCompatibleTextRenderingDefault(false);
                    bool previewMode=args.Contains("--ui-preview");
                    using(MainForm form=new MainForm(import,play,quiet,previewMode)) {
                        if(previewMode) { form.Show(); Application.DoEvents(); form.RenderPreview(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"interface-preview.png")); form.Close(); return 0; }
                        using(EventWaitHandle show=new EventWaitHandle(false,EventResetMode.AutoReset,@"Local\HuntsmanLocal.Show"))
                        using(EventWaitHandle quit=new EventWaitHandle(false,EventResetMode.AutoReset,@"Local\HuntsmanLocal.Quit"))
                        using(System.Windows.Forms.Timer commands=new System.Windows.Forms.Timer {Interval=250}) {
                            commands.Tick+=delegate {
                                if(quit.WaitOne(0)) form.Close();
                                else if(show.WaitOne(0)) { form.Show(); form.WindowState=FormWindowState.Normal; form.Activate(); }
                            };
                            commands.Start(); Application.Run(form);
                        }
                    }
                    return 0;
                }
                catch(Exception ex) { if(args.Contains("--ui-preview")) {Console.Error.WriteLine(ex); return 1;} MessageBox.Show(ex.Message,"Huntsman Local",MessageBoxButtons.OK,MessageBoxIcon.Error); return 1; }
                finally { mutex.ReleaseMutex(); }
            }
        }
    }
}
