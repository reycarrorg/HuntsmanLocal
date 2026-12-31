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
                file ? (imported==null ? ProfileLightingFile.ImportHint(importedIssue) : imported.Name+"   /   Experimental playback. Use Restore Wave if dark.") :
                host || mode.Text=="Ambient" ? (mode.Text=="Ambient" ? "Apply to sample your primary display locally. No images are saved." :
                    mode.Text=="Audio meter" ? "Demo levels shown. Apply to use your playback volume." :
                    "Preview only until applied. Keep the app open for this effect.") :
                mode.Text=="Wave" ? "Built-in wave. Reverse changes the direction of the colors." :
                mode.Text=="Static" ? "Choose one color for the entire keyboard." :
                mode.Text=="Breathing" ? "Choose two colors to fade between." :
                mode.Text=="Off" ? "Apply to turn the lighting off. Restore Wave turns it back on." :
                "Built-in cycle through the color spectrum.";
            modeHint.TextAlign=ContentAlignment.MiddleLeft;
            apply.Enabled=!previewOnly && !manuallyPaused && (!file || imported!=null);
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
        private void DrawSample()
        {
            if(loading || brightness==null) return;
            brightnessLabel.Text="Brightness   "+Math.Round(brightness.Value*100.0/255)+"%";
            brightnessLabel.ForeColor=muted;
            if(animationActive) return;
            if(mode.Text=="Custom") {EnsurePixels();preview.Invalidate();return;}
            if(mode.Text=="Imported" && imported==null) {
                preview.Pixels=null;
                preview.Invalidate();
                return;
            }
            byte[][] pixels;
            if(sample!=null) {
                sample.AudioLevel=.5+.4*Math.Sin(4*seconds);
                if((int)(seconds*8)%16==0) sample.NotifyKey(0x41+(int)(seconds/2)%26);
                pixels=sample.Render(seconds);
            } else if(mode.Text=="Imported") {
                pixels=imported.Render(seconds);
            } else {
                pixels=PreviewFrame.BuiltIn(mode.Text,primary.BackColor,secondary.BackColor,reverse.Checked,seconds);
            }
            preview.Pixels=PreviewFrame.Scale(pixels,brightness.Value);preview.Invalidate();
        }
    }
}
