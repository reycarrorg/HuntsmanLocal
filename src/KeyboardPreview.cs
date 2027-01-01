// SPDX-License-Identifier: GPL-2.0-or-later
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace RazerLocal
{
    // The SDK matrix is sparse. Key widths and positions below are in ANSI key units.
    internal sealed class Keycap
    {
        internal int Row, Col, Code;
        internal string Name, Legend;
        internal float X,Y,Width;
        internal static readonly List<Keycap> Keys = Build();

        static List<Keycap> Build()
        {
            List<Keycap> keys = new List<Keycap>();
            Dictionary<string,string> shortNames = new Dictionary<string,string> {
                {"Print Screen","PrtSc"},{"Scroll Lock","ScrLk"},{"Page Up","PgUp"},{"Page Down","PgDn"},
                {"Insert","Ins"},{"Delete","Del"},{"Backspace","Back"},{"Caps Lock","Caps"},
                {"Left Ctrl","Ctrl"},{"Right Ctrl","Ctrl"},{"Left Alt","Alt"},{"Right Alt","Alt"},
                {"Left Win","Win"},{"Left Shift","Shift"},{"Right Shift","Shift"},{"Space",""},
                {"Left","←"},{"Right","→"},{"Up","↑"},{"Down","↓"}
            };
            for (int r=0;r<6;r++) {
                float x=0;
                for (int c=0;c<18;c++) {
                    string n=ChromaProfile.GetKeyName(r,c);
                    if (String.IsNullOrEmpty(n)) continue;
                    float width=1;
                    if (r==0 && c==3) x=2;
                    if (r==0 && (c==7 || c==11)) x+=.5f;
                    if (c>=15) x=15.4f+c-15;
                    else if (r==5) width=n=="Space" ? 6.25f : 1.25f;
                    else if (n=="Backspace") width=2;
                    else if (n=="Tab" || n=="\\") width=1.5f;
                    else if (n=="Caps Lock") width=1.75f;
                    else if (n=="Enter" || n=="Left Shift") width=2.25f;
                    else if (n=="Right Shift") width=2.75f;
                    Keycap k=new Keycap { Name=n, Legend=shortNames.ContainsKey(n) ? shortNames[n] : n,
                        Row=r, Col=c, X=x, Y=r==0 ? 0 : r+.38f, Width=width };
                    for (int vk=8;vk<255;vk++) {
                        int row,col;
                        if (ChromaProfile.TryGetKeyPosition(vk,out row,out col) && row==r && col==c) k.Code=vk;
                    }
                    keys.Add(k);
                    x+=width;
                }
            }
            return keys;
        }
        internal RectangleF Bounds(int w,int h)
        {
            float dx=(w-24)/18.4f, dy=(h-24)/6.38f;
            return new RectangleF(14+X*dx,14+Y*dy,Width*dx-5,dy-5);
        }
        internal string Hint()
        {
            switch(Name) {
                case "Menu":return "Right-click the selected item. Fn + Menu cycles the five onboard profiles.";
                case "Fn":return "Hold with Menu to switch onboard profiles, or F11 / F12 for brightness.";
                case "Esc":return "Cancels macro playback. Escape stays available to your app.";
                case "F1":return "Fn + F1 toggles mute.";
                case "F2":return "Fn + F2 lowers the volume.";
                case "F3":return "Fn + F3 raises the volume.";
                case "F4":return "Alt + F4 closes a window. This shortcut stays reserved.";
                case "F5":return "Fn + F5 skips to the previous track.";
                case "F6":return "Fn + F6 plays or pauses media.";
                case "F7":return "Fn + F7 skips to the next track.";
                case "F10":return "Fn + F10 toggles Game mode.";
                case "F11":return "Fn + F11 lowers keyboard brightness.";
                case "F12":return "Fn + F12 raises keyboard brightness.";
                case "Pause":return "Fn + Pause puts the PC to sleep.";
                default:return CanMap ? "Choose a new function or use this key in a shortcut." : "Modifier keys keep their standard function.";
            }
        }
        internal bool CanMap {get {return Code!=0 && Code!=27 && Code!=115 && Code!=91 && (Code<160 || Code>165);}}
    }

    internal sealed class KeyboardPreview : Control
    {
        internal byte[][] Pixels;
        internal Keycap Selected;
        internal event Action<Keycap> Picked;
        internal readonly HashSet<int> Mapped=new HashSet<int>();
        private Keycap hover;
        private readonly bool interactive;
        private readonly ToolTip tip=new ToolTip {InitialDelay=450,ReshowDelay=200};
        internal KeyboardPreview(bool interactive=true) {
            this.interactive=interactive;
            DoubleBuffered=true; BackColor=Color.FromArgb(11,14,20);
            AccessibleName=interactive ? "Huntsman keyboard. Use arrow keys to move, Enter to select." : "Simulated Huntsman lighting";
            SetStyle(ControlStyles.Selectable,interactive);
            TabStop=interactive; Cursor=interactive ? Cursors.Hand : Cursors.Default;
        }
        protected override void Dispose(bool disposing) { if(disposing) tip.Dispose(); base.Dispose(disposing); }
        internal static GraphicsPath Round(RectangleF r,float radius) {
            GraphicsPath p=new GraphicsPath(); float d=radius*2;
            p.AddArc(r.Left,r.Top,d,d,180,90); p.AddArc(r.Right-d,r.Top,d,d,270,90);
            p.AddArc(r.Right-d,r.Bottom-d,d,d,0,90); p.AddArc(r.Left,r.Bottom-d,d,d,90,90);
            p.CloseFigure(); return p;
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            Graphics g=e.Graphics; g.SmoothingMode=SmoothingMode.AntiAlias;
            using(Font face=new Font("Segoe UI",9.75f,FontStyle.Bold,GraphicsUnit.Pixel))
            using(Font symbol=new Font("Segoe UI",15,FontStyle.Regular,GraphicsUnit.Pixel))
            using(StringFormat center=new StringFormat { Alignment=StringAlignment.Center,LineAlignment=StringAlignment.Center,FormatFlags=StringFormatFlags.NoWrap }) {
                foreach(Keycap k in Keycap.Keys) {
                    Color rgb=Pixels==null ? Color.FromArgb(116,137,159) :
                        Color.FromArgb(Pixels[k.Row][k.Col*3],Pixels[k.Row][k.Col*3+1],Pixels[k.Row][k.Col*3+2]);
                    RectangleF r=k.Bounds(Width,Height);
                    using(GraphicsPath key=Round(r,5))
                    using(SolidBrush baseBrush=new SolidBrush(Color.FromArgb(29,34,44)))
                    using(SolidBrush tint=new SolidBrush(Color.FromArgb(k==hover ? 95 : 47,rgb)))
                    using(Pen border=new Pen(k==Selected ? Color.White : k==hover ? Color.Silver : Color.FromArgb(135,rgb),k==Selected?2:1))
                    using(SolidBrush ink=new SolidBrush(Color.FromArgb(176+rgb.R*79/255,176+rgb.G*79/255,176+rgb.B*79/255)))
                    using(Pen accent=new Pen(rgb,2.2f)) {
                        g.FillPath(baseBrush,key); g.FillPath(tint,key); g.DrawPath(border,key);
                        g.DrawLine(accent,r.Left+6,r.Bottom-1,r.Right-6,r.Bottom-1);
                        if(Mapped.Contains(k.Code)) g.FillEllipse(Brushes.White,r.Right-8,r.Top+3,4,4);
                        g.DrawString(k.Legend,k.Legend.Length==1 && k.Legend[0]>127 ? symbol : face,ink,r,center);
                    }
                }
            }
            if(Focused) ControlPaint.DrawFocusRectangle(g,new Rectangle(3,3,Width-6,Height-6),Color.White,BackColor);
        }
        private Keycap Hit(Point p) { return Keycap.Keys.Find(k=>k.Bounds(Width,Height).Contains(p)); }
        protected override void OnMouseMove(MouseEventArgs e) {
            base.OnMouseMove(e);
            if(!interactive) return;
            Keycap next=Hit(e.Location);
            if(next!=hover) {hover=next;tip.SetToolTip(this,hover==null ? "" : hover.Name+"   "+hover.Hint());Invalidate();}
        }
        protected override void OnMouseLeave(EventArgs e){base.OnMouseLeave(e);hover=null;Invalidate();}
        protected override void OnMouseClick(MouseEventArgs e){base.OnMouseClick(e);if(interactive && e.Button==MouseButtons.Left) Pick(Hit(e.Location));}
        private void Pick(Keycap k) { if(k==null) return; Selected=k; Invalidate(); if(Picked!=null) Picked(k); }
        protected override bool IsInputKey(Keys key) {return (key>=Keys.Left && key<=Keys.Down) || key==Keys.Enter || base.IsInputKey(key);}
        protected override void OnKeyDown(KeyEventArgs e) {
            base.OnKeyDown(e);
            if(e.KeyCode==Keys.Enter) { Pick(Selected??Keycap.Keys[0]);e.Handled=true;return; }
            if(e.KeyCode<Keys.Left || e.KeyCode>Keys.Down) return;
            Keycap origin=Selected??Keycap.Keys[0],best=null;
            double distance=Double.MaxValue;
            foreach(Keycap k in Keycap.Keys) {
                float dx=k.X+k.Width/2-origin.X-origin.Width/2,dy=k.Y-origin.Y;
                bool hor=e.KeyCode==Keys.Left || e.KeyCode==Keys.Right;
                if(hor ? dy!=0 || (e.KeyCode==Keys.Left ? dx>=0 : dx<=0) : (e.KeyCode==Keys.Up ? dy>=0 : dy<=0)) continue;
                double score=dx*dx+dy*dy*20;
                if(score<distance) {distance=score;best=k;}
            }
            Selected=best??origin;AccessibleName=Selected.Name;Invalidate();e.Handled=true;
        }
    }
}
