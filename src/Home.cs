// SPDX-License-Identifier: GPL-2.0-or-later
using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using System.Web.Script.Serialization;

namespace RazerLocal
{
    internal sealed partial class MainForm
    {
        private readonly Color mint=Color.FromArgb(118,237,195), muted=Color.FromArgb(165,179,201);
        private TabControl pages;
        private readonly List<Button> navigation=new List<Button>();
        private Button reconnect,pause,undo,fill,apply,map,importButton,tuning,paint;
        private TextBox scope;
        private Label keyTitle,keyHint,modeHint;
        private byte[][] canvas;
        private readonly Stack<byte[][]> undoPaint=new Stack<byte[][]>();
        private readonly Timer previewClock=new Timer {Interval=125};
        private double seconds;
        private int assignmentEpoch;
        private LightingEffects sample;
        private static string KeyLabel(int key) {return key==93 ? "Menu" : ((Keys)key).ToString();}
        private void BuildHome()
        {
            var heading=LabelAt(this,"Huntsman Local",26,13,300,38);
            heading.Font=new Font("Segoe UI",20,FontStyle.Bold);
            deviceLabel=LabelAt(this,"Huntsman Tournament Edition   /   Connecting",29,55,465,24);
            deviceLabel.ForeColor=muted;
            LabelAt(this,"Current profile",490,14,212).ForeColor=muted;
            profiles=ComboAt(this,490,40,233,new string[0]);
            profiles.SelectedIndexChanged+=delegate {
                if(loading || profiles.SelectedItem==null) return;
                try { SwitchProfile((LocalProfile)profiles.SelectedItem,true,false); }
                catch(Exception ex) { loading=true;profiles.SelectedItem=profile;loading=false;Status(ex.Message); }
            };
            Controls.Add(ButtonAt("Save profile",736,35,117,SaveCurrent));
            pause=ButtonAt("Pause all",864,35,115,delegate {if(manuallyPaused) ResumeAll(); else PauseAll();});
            Controls.Add(pause);
            pages=new TabControl { Location=new Point(25,134),Size=new Size(960,536),Appearance=TabAppearance.FlatButtons,
                ItemSize=new Size(0,1),SizeMode=TabSizeMode.Fixed,Multiline=true,TabStop=false };
            Controls.Add(pages);
            // Mask the system tab frame behind the custom section navigation.
            pages.Region=new Region(new Rectangle(4,5,952,527));
            string[] labels={"Keyboard","Macros","Remaps","Actions","Profiles","Settings"};
            for(int i=0;i<labels.Length;i++) {
                int target=i;
                Tab(pages,labels[i]);
                Button nav=ButtonAt(labels[i],29+i*114,90,108,delegate {Navigate(target);});
                navigation.Add(nav);Controls.Add(nav);
            }
            pages.SelectedIndexChanged+=delegate {HighlightPage();};
            reconnect=ButtonAt("Reconnect",864,90,115,delegate {
                Connect(); if(keyboard!=null && lightingWanted && !manuallyPaused) ApplyLighting();
            });
            Controls.Add(reconnect);
            status=LabelAt(this,"Click a key to inspect it. Lighting changes stay in the preview until you apply them.",29,686,950,42);
            status.ForeColor=mint;
            TabPage home=pages.TabPages[0];
            preview=new KeyboardPreview {Location=new Point(16,15),Width=920,Height=262};
            home.Controls.Add(preview);
            preview.Picked+=delegate(Keycap k) {
                try {
                    if(mode.Text=="Custom") {
                        EnsurePixels(); PushPaint(); PreviewFrame.Paint(canvas,k,primary.BackColor); preview.Invalidate();
                    }
                    if(sample!=null) sample.NotifyKey(k.Code);
                    if(mode.Text=="Imported" && imported!=null) imported.NotifyKey(k.Code);
                    Inspect();
                } catch(Exception ex) { Status(ex.Message); }
            };
            keyTitle=LabelAt(home,"Explore the keyboard",20,289,650,26);
            keyTitle.Font=new Font("Segoe UI",11,FontStyle.Bold);
            keyHint=LabelAt(home,"Select any key to see its shortcuts or change its function.",20,317,665,28);
            keyHint.ForeColor=muted;
            map=ButtonAt("Remap key",682,295,113,QuickMap);home.Controls.Add(map);
            paint=ButtonAt("Paint keys",808,295,126,delegate {mode.Text=mode.Text=="Custom"?"Static":"Custom";});
            home.Controls.Add(paint);
            home.Controls.Add(new Panel {BackColor=Color.FromArgb(51,59,77),Bounds=new Rectangle(20,351,912,1)});
            LabelAt(home,"Lighting",20,365,115).ForeColor=muted;
            mode=ComboAt(home,20,392,171,new string[] {"Wave","Static","Breathing","Spectrum","Off","Custom","Imported","Reactive","Ripple","Starlight","Fire","Wheel","Audio meter","Ambient"});
            brightnessLabel=LabelAt(home,"Brightness",210,365,190);
            brightness=new TrackBar {Minimum=0,Maximum=255,SmallChange=3,LargeChange=26,TickStyle=TickStyle.None,Location=new Point(205,391),Width=196,AccessibleName="Brightness"};
            home.Controls.Add(brightness);
            primary=ButtonAt("Color",416,386,94,delegate{PickColor(primary);RefreshHome();});
            secondary=ButtonAt("Second",518,386,94,delegate{PickColor(secondary);RefreshHome();});
            home.Controls.Add(primary);home.Controls.Add(secondary);
            speed=new NumericUpDown {Minimum=1,Maximum=4,Value=2,Location=new Point(634,391),Width=54,AccessibleName="Speed"};
            home.Controls.Add(speed);
            reverse=new CheckBox {Text="Reverse",Location=new Point(700,389),Width=101,Height=28};home.Controls.Add(reverse);
            gameMode=new CheckBox {Text="Game mode  ·  Lock Windows key",Location=new Point(416,388),Size=new Size(278,30)};
            gameMode.CheckedChanged+=delegate { if(!loading) {Status("Select Apply to keyboard to update Game mode.");} };
            home.Controls.Add(gameMode);
            apply=ButtonAt("Apply to keyboard",760,469,173,ApplyLighting);
            apply.BackColor=mint; apply.ForeColor=background;apply.Font=new Font("Segoe UI",10,FontStyle.Bold);
            home.Controls.Add(apply);
            home.Controls.Add(ButtonAt("Restore Wave",813,386,120,delegate {
                if(keyboard==null) {
                    Status("Keyboard unavailable. Use Lighting check to preview Wave on screen.");
                    return;
                }
                mode.Text="Wave"; brightness.Value=PreviewFrame.WaveBrightness; reverse.Checked=false;
                if(manuallyPaused) {lightingWanted=true;ResumeAll();} else ApplyLighting();
            }));
            home.Controls.Add(ButtonAt("Lighting check",760,427,173,ShowLightingCheck));
            undo=ButtonAt("Undo",416,432,94,delegate { if(undoPaint.Count>0) {canvas=undoPaint.Pop();preview.Pixels=canvas;undo.Enabled=undoPaint.Count>0;preview.Invalidate();} });
            fill=ButtonAt("Fill all",518,432,94,delegate {EnsurePixels();PushPaint();canvas=PreviewFrame.Solid(primary.BackColor);preview.Pixels=canvas;preview.Invalidate();});
            home.Controls.Add(undo);home.Controls.Add(fill);
            importButton=ButtonAt("Import lighting",20,458,148,ChooseImport);home.Controls.Add(importButton);
            tuning=ButtonAt("Tune",177,458,76,TuneImported);home.Controls.Add(tuning);
            modeHint=LabelAt(home,"",181,450,558,64);modeHint.ForeColor=muted;
            brightness.ValueChanged+=delegate { if(!loading) DrawSample(); };
            speed.ValueChanged+=delegate { if(!loading) RefreshHome(); };
            reverse.CheckedChanged+=delegate { if(!loading) RefreshHome(); };
            mode.SelectedIndexChanged+=delegate {
                if(loading) return;
                try {
                    if(animationActive) {StopAnimation(); ConfigureAutomation();}
                    if(!previewOnly) { lightingWanted=false;recoveryWanted=false; }
                    RefreshHome();
                } catch(Exception ex) {Status(ex.Message);}
            };
            previewClock.Tick+=delegate {
                if(Visible && pages.SelectedIndex==0 && !manuallyPaused && !animationActive && mode.Text!="Custom" &&
                    mode.Text!="Off" && mode.Text!="Static" && (mode.Text!="Imported" || imported!=null)) {seconds+=.125;DrawSample();}
            };
        }

        private void ShowLightingCheck()
        {
            string description=mode.Text=="Imported" && imported==null
                ? ProfileLightingFile.ImportHint(importedIssue)
                : "Original preview · "+profile.Name+" · "+mode.Text;
            var session=new LightingCheckSession(preview.Pixels,description);
            using(var window=new LightingCheckWindow(session)) window.ShowDialog(this);
        }

        private void BuildHelp(TabPage help)
        {
            LabelAt(help,"Keyboard shortcuts",20,68,600,32).Font=new Font("Segoe UI",12,FontStyle.Bold);
            LabelAt(help,"Fn + Menu      Switch onboard slots. Hold Fn to see the current color on Menu.\n"+
                "Fn + F10         Toggle Game mode             Fn + F11 / F12       Adjust brightness\n"+
                "Fn + F1 – F3   Mute or change volume     Fn + F5 – F7           Control playback",20,108,890,79);
            LabelAt(help,"Device and privacy",20,194,600,32).Font=new Font("Segoe UI",12,FontStyle.Bold);
            LabelAt(help,"Local profiles stay on this PC. The app cannot program onboard slots or change physical Fn.\n"+
                "Remaps affect all keyboards. Pause all stops software input and animation. Minimize for the tray.\n"+
                "Ambient samples the primary screen in memory. Audio meter reads output levels. Both are optional.\n"+
                "Custom frames can appear dark on some setups. Restore Wave returns to a built-in effect.",20,233,906,90);
            var game=new CheckBox {Text="Lock Windows key in Game mode",Location=new Point(487,451),Size=new Size(405,30)};
            game.CheckedChanged+=delegate {if(game.Checked!=gameMode.Checked) gameMode.Checked=game.Checked;};
            gameMode.CheckedChanged+=delegate {game.Checked=gameMode.Checked;};
            help.Controls.Add(game);
        }
        private void Navigate(int page) {pages.SelectedIndex=page;HighlightPage(); if(page==0 && preview!=null && mode!=null) RefreshHome();}
        private void HighlightPage() {
            for(int i=0;i<navigation.Count;i++) {
                navigation[i].BackColor=i==pages.SelectedIndex ? Color.FromArgb(39,67,66) : background;
                navigation[i].ForeColor=i==pages.SelectedIndex ? mint : muted;
            }
        }
        private void StyleFields(Control root) {
            foreach(Control c in root.Controls) {
                if(c is TextBox || c is ComboBox || c is ListBox || c is NumericUpDown) {
                    c.BackColor=Color.FromArgb(37,45,60); c.ForeColor=foreground;
                    if(c is ComboBox) {
                        ComboBox list=(ComboBox)c;
                        list.FlatStyle=FlatStyle.Flat;
                        list.DrawMode=DrawMode.OwnerDrawFixed;
                        list.ItemHeight=23;
                        list.DrawItem+=delegate(object sender,DrawItemEventArgs e) {
                            if(e.Index<0 || e.Index>=list.Items.Count) return;
                            bool active=(e.State&DrawItemState.Selected)!=0 && list.DroppedDown;
                            using(var brush=new SolidBrush(active ? Color.FromArgb(47,82,81) : list.BackColor)) e.Graphics.FillRectangle(brush,e.Bounds);
                            var area=e.Bounds;area.X+=5;area.Width-=6;
                            TextRenderer.DrawText(e.Graphics,list.GetItemText(list.Items[e.Index]),list.Font,area,active?mint:foreground,
                                TextFormatFlags.EndEllipsis|TextFormatFlags.VerticalCenter|TextFormatFlags.SingleLine|TextFormatFlags.NoPrefix);
                        };
                    }
                    if(c is TextBox) ((TextBox)c).BorderStyle=BorderStyle.FixedSingle;
                    if(c is ListBox) ((ListBox)c).BorderStyle=BorderStyle.None;
                }
                if(c is TabPage || c is TabControl) StyleFields(c);
            }
        }
        private void PauseAll() {
            manuallyPaused=true;recoveryWanted=false;assignmentEpoch++;engine.Stop();StopAnimation();
            pause.Text="Resume";apply.Enabled=false;Status("Software controls paused. Your keyboard keeps its last hardware effect.");
        }
        private void ResumeAll() {
            manuallyPaused=false;pause.Text="Pause all";RefreshHome();
            ConfigureAutomation();if(lightingWanted) ApplyLighting();else Status("Controls resumed.");
        }
        private void NewProfile() {
            string name=AskName("Create a profile","New profile");
            if(name==null) return;
            if(settings.Profiles.Any(x=>String.Equals(x.Name,name,StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException("That profile name is already in use.");
            var next=new LocalProfile {Name=name};
            SaveCurrent(); settings.Profiles.Add(next); SwitchProfile(next,false,false); Navigate(0);
            Status("New profile saved. Choose your lighting, then apply it.");
        }
        private void DuplicateProfile() {
            string name=AskName("Duplicate profile",profile.Name+" copy");
            if(name==null) return;
            if(settings.Profiles.Any(x=>String.Equals(x.Name,name,StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException("That profile name is already in use.");
            SaveCurrent();
            var json=new JavaScriptSerializer();
            LocalProfile copy=json.Deserialize<LocalProfile>(json.Serialize(profile));
            copy.Name=name;copy.Applications.Clear();copy.AutomationEnabled=false;copy.ApplyAtLaunch=false;
            settings.Profiles.Add(copy);SwitchProfile(copy,false,false);Status("Copy saved. App links and automation are off.");
        }
        private void ChooseImport() {
            using(OpenFileDialog dialog=new OpenFileDialog {Filter="Chroma lighting|*.ChromaEffects",CheckFileExists=true})
                if(dialog.ShowDialog(this)==DialogResult.OK) Import(dialog.FileName);
        }
        private void PushPaint() {
            if(undoPaint.Count>=512) undoPaint.Clear();
            undoPaint.Push(PreviewFrame.Copy(canvas));undo.Enabled=true;
        }
        private void Inspect() {
            Keycap k=preview.Selected;
            bool custom=mode.Text=="Custom";
            keyTitle.Text=k==null ? (custom ? "Paint individual keys" : "Explore the keyboard") : k.Name;
            keyHint.Text=k==null ? (custom ? "Pick a color below, then click any key to paint it." : "Click a key to see its shortcuts or change its function.") : k.Hint();
            map.Enabled=k!=null && k.CanMap;
            paint.Text=custom ? "Exit paint" : "Paint keys";
            preview.Mapped.Clear();
            foreach(KeyRemap r in profile.Macros.Remaps) {
                preview.Mapped.Add(r.SourceKey);
                if(k!=null && k.Code==r.SourceKey) keyTitle.Text+="   →   "+(r.TargetKey==0 ? "Disabled" : KeyLabel(r.TargetKey))+
                    (profile.AutomationEnabled ? "" : "   (inactive)");
            }
            preview.Invalidate();
        }
        private void QuickMap() {
            Keycap k=preview.Selected;
            if(k==null || !k.CanMap) return;
            using(Form dialog=new Form {Text="Remap "+k.Name,ClientSize=new Size(460,233),StartPosition=FormStartPosition.CenterParent,
                FormBorderStyle=FormBorderStyle.FixedDialog,Font=Font,BackColor=panel,ForeColor=foreground,MaximizeBox=false,MinimizeBox=false}) {
                LabelAt(dialog,"When I press "+k.Name,20,17,415,30).Font=new Font("Segoe UI",12,FontStyle.Bold);
                var choice=ComboAt(dialog,20,58,420,new string[] {"Default","Disabled"}.Concat(KeyNames().Where(x=>ParseKey(x)!=k.Code)).ToArray());
                var old=profile.Macros.Remaps.Find(r=>r.SourceKey==k.Code);
                if(old!=null) choice.SelectedItem=old.TargetKey==0 ? "Disabled" : KeyNames().FirstOrDefault(x=>ParseKey(x)==old.TargetKey);
                var enabled=new CheckBox {Text="Enable all macros and remaps for this profile",Location=new Point(20,98),Size=new Size(420,25),Checked=automation.Checked};
                dialog.Controls.Add(enabled);
                LabelAt(dialog,"Applies to all keyboards on this PC while the app runs.",20,131,422,35).ForeColor=muted;
                Button ok=ButtonAt("Save remap",292,178,148,delegate{dialog.DialogResult=DialogResult.OK;});
                ok.BackColor=mint;ok.ForeColor=background;dialog.Controls.Add(ok);
                var cancel=ButtonAt("Cancel",175,178,102,delegate{dialog.DialogResult=DialogResult.Cancel;});dialog.Controls.Add(cancel);
                dialog.AcceptButton=ok;dialog.CancelButton=cancel;StyleFields(dialog);
                if(dialog.ShowDialog(this)!=DialogResult.OK) return;
                var json=new JavaScriptSerializer();var check=json.Deserialize<MacroConfiguration>(json.Serialize(profile.Macros));
                check.Remaps.RemoveAll(r=>r.SourceKey==k.Code);
                if(choice.Text!="Default") {
                    if(check.Bindings.Any(b=>b.TriggerKey==k.Code && b.Modifiers==MacroModifiers.None))
                        throw new InvalidOperationException("This key already runs a macro. Remove its single-key trigger first.");
                    check.Remaps.Add(new KeyRemap {SourceKey=k.Code,TargetKey=choice.Text=="Disabled" ? 0 : ParseKey(choice.Text)});
                }
                using(var v=new MacroEngine(new DrySender(),false)) v.Configure(check);
                profile.Macros=check; automation.Checked=enabled.Checked;
                RefreshRemaps(); ConfigureAutomation(); SaveCurrent(); Inspect();
                Status(choice.Text=="Default" ? k.Name+" restored." : enabled.Checked ? "Remap saved. Choose Default to undo it." : "Remap saved. Enable it under Macros when ready.");
            }
        }
    }
}
