// SPDX-License-Identifier: GPL-2.0-or-later
using System;
using System.Drawing;

namespace RazerLocal
{
    internal sealed partial class MainForm
    {
        private void RefreshHome()
        {
            if(mode==null || loading) return;
            UpdateEffectControls();
            bool custom=mode.Text=="Custom", host=IsHostEffect(mode.Text), file=mode.Text=="Imported";
            primary.Visible=primary.Enabled;secondary.Visible=secondary.Enabled;
            primary.ForeColor=primary.BackColor.GetBrightness()>.53f ? background : foreground;
            secondary.ForeColor=secondary.BackColor.GetBrightness()>.53f ? background : foreground;
            reverse.Visible=reverse.Enabled;speed.Visible=host;
            gameMode.Visible=!primary.Enabled;
            tuning.Visible=file && imported!=null;
            undo.Visible=fill.Visible=custom;undo.Enabled=undoPaint.Count>0;
            modeHint.Left=tuning.Visible?270:181; modeHint.Width=custom?221:748-modeHint.Left;
            modeHint.Text=custom ? "Experimental per-key color.\nUse Wave if keys go dark." :
                file ? (imported==null ? "Import a supported .ChromaEffects archive first." : imported.Name+"   /   Experimental playback. Use Restore Wave if dark.") :
                host || mode.Text=="Ambient" ? (mode.Text=="Ambient" ? "Apply to sample your primary display locally. No images are saved." :
                    mode.Text=="Audio meter" ? "Demo levels shown. Apply to use your playback volume." :
                    "Preview only until applied. Keep the app open for this effect.") :
                mode.Text=="Wave" ? "Built-in wave. Reverse changes the direction of the colors." :
                mode.Text=="Static" ? "Choose one color for the entire keyboard." :
                mode.Text=="Breathing" ? "Choose two colors to fade between." :
                mode.Text=="Off" ? "Apply to turn the lighting off. Restore Wave turns it back on." :
                "Built-in cycle through the color spectrum.";
            modeHint.TextAlign=ContentAlignment.MiddleLeft;
            speed.Visible=host;
            if(host) speed.AccessibleDescription="1 is slow, 4 is fast";
            if(file && imported!=null) {
                imported.WavePeriodSeconds=profile.WavePeriodSeconds;
                imported.WaveWidthScale=profile.WaveWidthScale;
                imported.StarDensityScale=profile.StarDensityScale;
                imported.StarLifetimeSeconds=profile.StarLifetimeSeconds;
                imported.RippleDurationSeconds=profile.RippleDurationSeconds;
            }
            if(host) {
                Color a=primary.BackColor,b=secondary.BackColor;
                sample=new LightingEffects(mode.Text,new byte[]{a.R,a.G,a.B},new byte[]{b.R,b.G,b.B},(int)speed.Value,reverse.Checked);
                sample.NotifyKey(0x47);
            } else sample=null;
            Inspect(); DrawSample();
        }
        private static Color Hue(double t)
        {
            double f=t*Math.PI*2;
            return Color.FromArgb((int)(151+104*Math.Cos(f)),(int)(151+104*Math.Cos(f-2.094)),(int)(151+104*Math.Cos(f+2.094)));
        }
        private static Color Fade(Color a,Color b,double t)
        {
            return Color.FromArgb((int)(a.R+(b.R-a.R)*t),(int)(a.G+(b.G-a.G)*t),(int)(a.B+(b.B-a.B)*t));
        }
        private void DrawSample()
        {
            if(loading || brightness==null) return;
            brightnessLabel.Text="Brightness   "+Math.Round(brightness.Value*100.0/255)+"%";
            brightnessLabel.ForeColor=muted;
            if(animationActive) return;
            if(mode.Text=="Custom") {EnsurePixels();preview.Invalidate();return;}
            byte[][] pixels;
            if(sample!=null) {
                sample.AudioLevel=.5+.4*Math.Sin(4*seconds);
                if((int)(seconds*8)%16==0) sample.NotifyKey(0x41+(int)(seconds/2)%26);
                pixels=sample.Render(seconds);
            } else if(mode.Text=="Imported" && imported!=null) {
                pixels=imported.Render(seconds);
            } else {
                pixels=Flat(Color.Black);
                foreach(Keycap k in Keycap.Keys) {
                    Color color=Color.Black;
                    switch(mode.Text) {
                        case "Wave":color=Hue(.48+k.X/23+seconds*(reverse.Checked?.15:-.15));break;
                        case "Spectrum":color=Hue(seconds*.12);break;
                        case "Static":color=primary.BackColor;break;
                        case "Breathing":color=Fade(primary.BackColor,secondary.BackColor,(1+Math.Sin(seconds*1.7))*.5);break;
                        case "Ambient":color=Fade(Color.SlateBlue,Color.Turquoise,k.X/19);break;
                    }
                    PaintCell(pixels,k,color);
                }
            }
            foreach(byte[] row in pixels) for(int i=0;i<row.Length;i++) row[i]=(byte)(row[i]*Math.Sqrt(brightness.Value/255.0));
            preview.Pixels=pixels;preview.Invalidate();
        }
    }
}
