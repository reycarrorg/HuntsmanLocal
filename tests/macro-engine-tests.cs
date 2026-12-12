using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using RazerLocal;

// These tests install no hook, send no native input, and do not inspect/control the desktop.
class MacroEngineTests
{
    class DrySender : IMacroInputSender
    {
        public readonly List<string> Calls = new List<string>();
        public readonly ManualResetEvent KeyWasPressed = new ManualResetEvent(false);
        public bool RejectTarget;
        public bool FailKeyDown;
        public bool FailKeyUp;
        public void EnsureTargetAllowed() { if (RejectTarget) throw new InvalidOperationException("Elevated target rejected."); }
        public void SendKey(int key, bool down) { lock (Calls) Calls.Add(key + (down ? ":down" : ":up")); if (down) KeyWasPressed.Set(); if ((down && FailKeyDown) || (!down && FailKeyUp)) throw new InvalidOperationException("Partial sender failure."); }
        public void SendText(string text) { lock (Calls) Calls.Add("text:" + text); }
        public string[] Snapshot() { lock (Calls) return Calls.ToArray(); }
    }
    sealed class DryPointerSender : DrySender, IMacroPointerSender
    {
        public bool FailMouseDown;
        public void SendMouseButton(int button, bool down)
        { lock (Calls) Calls.Add("mouse:" + button + (down ? ":down" : ":up")); if (down) KeyWasPressed.Set(); if (down && FailMouseDown) throw new InvalidOperationException("Partial mouse sender failure."); }
        public void SendMouseWheel(int delta) { lock (Calls) Calls.Add("wheel:" + delta); }
    }
    static int assertions;
    static void Check(bool value, string message) { assertions++; if (!value) throw new Exception(message); }
    static MacroBinding Binding(params MacroStep[] steps)
    { return new MacroBinding { Name = "test", TriggerKey = 0x41, Modifiers = MacroModifiers.Control, Steps = new List<MacroStep>(steps) }; }
    static MacroStep Key(int key, bool down) { return new MacroStep { Kind = down ? MacroStepKind.KeyDown : MacroStepKind.KeyUp, VirtualKey = key }; }
    static MacroStep Delay(int ms) { return new MacroStep { Kind = MacroStepKind.Delay, DelayMilliseconds = ms }; }
    static MacroConfiguration Config(MacroBinding binding) { MacroConfiguration c = new MacroConfiguration(); c.Bindings.Add(binding); return c; }
    static void Finish(MacroEngine e)
    { DateTime until = DateTime.UtcNow.AddSeconds(2); while (e.IsPlaying && DateTime.UtcNow < until) Thread.Sleep(5); Check(!e.IsPlaying, "Worker did not finish."); }
    static void Reject(Action action, string message)
    { bool failed = false; try { action(); } catch (ArgumentException) { failed = true; } Check(failed, message); }
    static void Main()
    {
        DrySender s = new DrySender();
        using (MacroEngine e = new MacroEngine(s, false))
        {
            e.Start();
            Check(!e.ProcessKeyEvent(0x41, true, false), "Empty defaults must pass keys.");
            Check(!e.ProcessKeyEvent(0x41, false, false), "Empty defaults must pass releases.");
            Check(s.Snapshot().Length == 0, "Empty defaults sent input.");
            MacroBinding b = Binding(Key(0x42, true), Key(0x42, false));
            MacroConfiguration c = Config(b); e.Configure(c); b.Steps.Clear();
            Check(!e.ProcessKeyEvent(0xA2, true, false), "Ctrl must pass through.");
            Check(e.ProcessKeyEvent(0x41, true, false), "Ctrl+A trigger was not swallowed.");
            Check(e.ProcessKeyEvent(0x41, true, false), "Hotkey repeat was not swallowed.");
            Check(e.ProcessKeyEvent(0x41, false, false), "Trigger release was not swallowed.");
            Thread.Sleep(30); Check(s.Snapshot().Length == 0, "Macro ran while Ctrl was held.");
            e.ProcessKeyEvent(0xA2, false, false); Finish(e);
            Check(string.Join(",", s.Snapshot()) == "66:down,66:up", "Hotkey/config defensive copy failed.");
            Check(!e.ProcessKeyEvent(0x41, true, true), "Injected input must be ignored.");
            e.ProcessKeyEvent(0xA4, true, false);
            Check(!e.ProcessKeyEvent(0x73, true, false), "Alt+F4 must pass through.");
            Check(!e.ProcessKeyEvent(0x73, false, false), "Alt+F4 release must pass through.");
            e.ProcessKeyEvent(0xA4, false, false);
            c = new MacroConfiguration { BlockWindowsKey = true }; e.Configure(c);
            Check(e.ProcessKeyEvent(0x5B, true, false), "Game mode must suppress Win down.");
            Check(e.ProcessKeyEvent(0x5B, false, false), "Game mode must suppress Win up.");
            e.Stop(); Check(!e.ProcessKeyEvent(0x5B, true, false), "Paused hook must pass input.");
        }
        s = new DrySender();
        using (MacroEngine e = new MacroEngine(s, false))
        {
            e.Start(); e.Play(Binding(Key(0xA2, true), Delay(10000)));
            Check(s.KeyWasPressed.WaitOne(1000), "Macro did not start.");
            Check(!e.ProcessKeyEvent(0x1B, true, false), "Cancel Escape must pass through.");
            Finish(e); Check(string.Join(",", s.Snapshot()) == "162:down,162:up", "Escape failed to release held modifier.");
            MacroBinding repeated = Binding(Key(0x43, true)); repeated.RepeatCount = 2;
            e.Play(repeated); Finish(e);
            Check(string.Join(",", s.Snapshot()) == "162:down,162:up,67:down,67:up,67:down,67:up", "Each finite repetition must release held keys.");
        }
        s = new DrySender();
        using (MacroEngine e = new MacroEngine(s, false))
        {
            MacroConfiguration c = new MacroConfiguration(); c.Remaps.Add(new KeyRemap { SourceKey = 0x41, TargetKey = 0x42 }); e.Configure(c); e.Start();
            Check(e.ProcessKeyEvent(0x41, true, false), "Remap source was not swallowed.");
            Check(e.ProcessKeyEvent(0x41, true, false), "Remap repeat was not swallowed.");
            e.Stop(); Check(string.Join(",", s.Snapshot()) == "66:down,66:down,66:up", "Remaps must repeat and Stop must release remapped key.");
            e.Start(); e.ProcessKeyEvent(0xA4, true, false);
            Check(!e.ProcessKeyEvent(0x41, true, false), "Modified system shortcuts must pass through.");
            e.ProcessKeyEvent(0x41, false, false); e.ProcessKeyEvent(0xA4, false, false);
        }
        s = new DrySender();
        using (MacroEngine e = new MacroEngine(s, false))
        {
            MacroConfiguration c = new MacroConfiguration { LayerKey = 0x14 };
            c.Remaps.Add(new KeyRemap { SourceKey = 0x41, TargetKey = 0x42 });
            c.LayerRemaps.Add(new KeyRemap { SourceKey = 0x41, TargetKey = 0x25 });
            e.Configure(c); e.Start();
            Check(e.ProcessKeyEvent(0x14, true, false), "Layer key must be suppressed.");
            Check(e.ProcessKeyEvent(0x41, true, false), "Layer remap must suppress source.");
            Check(e.ProcessKeyEvent(0x14, false, false), "Layer release must be suppressed.");
            Check(e.ProcessKeyEvent(0x41, false, false), "Mapped source release must use original active layer.");
            Check(string.Join(",", s.Snapshot()) == "37:down,37:up", "Layer source must send left arrow and release after layer key release.");
            e.ProcessKeyEvent(0x41, true, false); e.ProcessKeyEvent(0x41, false, false);
            Check(string.Join(",", s.Snapshot()) == "37:down,37:up,66:down,66:up", "Normal map must resume after layer release.");
            e.ProcessKeyEvent(0x14, true, false); e.ProcessKeyEvent(0x41, true, false);
            e.Configure(new MacroConfiguration());
            Check(e.ProcessKeyEvent(0x41, false, false), "Profile reload must suppress already-consumed source release.");
            Check(e.ProcessKeyEvent(0x14, false, false), "Profile reload must suppress already-consumed layer release.");
            Check(s.Snapshot()[s.Snapshot().Length - 1] == "37:up", "Reload must release layer output.");
        }
        s = new DrySender();
        using (MacroEngine e = new MacroEngine(s, false))
        {
            MacroConfiguration c = new MacroConfiguration { AllowBareMacroHotkeys = true };
            MacroBinding b = Binding(Key(0xB3, true), Key(0xB3, false)); b.Modifiers = MacroModifiers.None;
            c.Bindings.Add(b); e.Configure(c); e.Start();
            Check(e.ProcessKeyEvent(0x41, true, false), "Opt-in bare macro must trigger.");
            Check(e.ProcessKeyEvent(0x41, false, false), "Bare trigger release must be suppressed.");
            Finish(e); Check(string.Join(",", s.Snapshot()) == "179:down,179:up", "Media-key macro sequence must survive validation and execute in dry sender.");
            e.ProcessKeyEvent(0xA2, true, false);
            Check(!e.ProcessKeyEvent(0x41, true, false), "Bare macro must not replace Ctrl+A.");
            e.ProcessKeyEvent(0x41, false, false); e.ProcessKeyEvent(0xA2, false, false);
        }
        s = new DrySender();
        using (MacroEngine e = new MacroEngine(s, false))
        {
            MacroConfiguration c = new MacroConfiguration(); c.Remaps.Add(new KeyRemap { SourceKey = 0x41, TargetKey = 0x42 });
            e.Configure(c); e.Start(); e.ProcessKeyEvent(0x41, true, false); s.FailKeyUp = true;
            Check(e.ProcessKeyEvent(0x41, false, false), "Failed synthetic release must still suppress unmatched source-up.");
            s.FailKeyUp = false; e.Stop();
            Check(string.Join(",", s.Snapshot()) == "66:down,66:up,66:up", "Stop must retry failed release even after physical key released.");
        }
        using (MacroEngine e = new MacroEngine(new DrySender(), false))
        {
            Reject(delegate { e.Configure(new MacroConfiguration { LayerKey = 0xA5 }); }, "Modifier layer key accepted.");
            Reject(delegate { e.Configure(new MacroConfiguration { LayerKey = 0x73 }); }, "F4 layer key accepted.");
            MacroConfiguration c = new MacroConfiguration { LayerKey = 0x14 }; c.LayerRemaps.Add(new KeyRemap { SourceKey = 0x14, TargetKey = 0x41 });
            Reject(delegate { e.Configure(c); }, "Layer key remap collision accepted.");
        }
        s = new DrySender();
        using (MacroEngine e = new MacroEngine(s, false))
        {
            MacroConfiguration c = new MacroConfiguration { LayerKey = 0x14 };
            c.Remaps.Add(new KeyRemap { SourceKey = 0x41, TargetKey = 0x42 });
            c.LayerRemaps.Add(new KeyRemap { SourceKey = 0x43, TargetKey = 0x42 });
            e.Configure(c); e.Start();
            e.ProcessKeyEvent(0x41, true, false); e.ProcessKeyEvent(0x14, true, false); e.ProcessKeyEvent(0x43, true, false);
            e.ProcessKeyEvent(0x41, false, false);
            Check(string.Join(",", s.Snapshot()) == "66:down,66:down", "Shared target must remain down while second source is held.");
            e.ProcessKeyEvent(0x43, false, false);
            Check(string.Join(",", s.Snapshot()) == "66:down,66:down,66:up", "Final shared target source must release output.");
            e.ProcessKeyEvent(0x14, false, false);
        }
        s = new DrySender { FailKeyDown = true };
        using (MacroEngine e = new MacroEngine(s, false))
        {
            int errors = 0; e.Error += delegate(string msg) { errors++; }; e.Start();
            e.Play(Binding(Key(0xA0, true))); Finish(e);
            Check(errors == 1, "Sender failure must be reported.");
            Check(string.Join(",", s.Snapshot()) == "160:down,160:up", "Partial failure must still release modifier.");
        }
        s = new DrySender { RejectTarget = true };
        using (MacroEngine e = new MacroEngine(s, false))
        {
            int errors = 0; e.Error += delegate(string msg) { errors++; }; e.Start();
            e.Play(Binding(Key(0x44, true))); Finish(e);
            Check(errors == 1 && s.Snapshot().Length == 0, "Disallowed target must fail clearly without input.");
            MacroConfiguration c = new MacroConfiguration(); c.Remaps.Add(new KeyRemap { SourceKey = 0x41, TargetKey = 0x42 }); e.Configure(c);
            Check(!e.ProcessKeyEvent(0x41, true, false), "Failed remap must allow physical input.");
        }
        using (MacroEngine e = new MacroEngine(new DrySender(), false))
        {
            MacroBinding b = Binding(Key(0x41, true)); b.TriggerKey = 0x73; b.Modifiers = MacroModifiers.Alt;
            Reject(delegate { e.Configure(Config(b)); }, "Alt+F4 binding accepted.");
            b = Binding(Key(0x73, true)); Reject(delegate { e.Configure(Config(b)); }, "F4 injection accepted.");
            b = Binding(Key(0x41, true)); b.RepeatCount = 0; Reject(delegate { e.Configure(Config(b)); }, "Infinite repeat accepted.");
            b = Binding(Delay(60001)); Reject(delegate { e.Configure(Config(b)); }, "Excessive delay accepted.");
            b = Binding(Key(0x41, true)); b.Modifiers = MacroModifiers.None; Reject(delegate { e.Configure(Config(b)); }, "Unmodified macro trigger accepted.");
            MacroConfiguration c = new MacroConfiguration(); c.Remaps.Add(new KeyRemap { SourceKey = 0x73, TargetKey = 0x41 });
            Reject(delegate { e.Configure(c); }, "F4 remap accepted.");
            c.Remaps[0].SourceKey = 0xA4; Reject(delegate { e.Configure(c); }, "Modifier remap accepted.");
            c.Remaps.Clear(); c.Remaps.Add(new KeyRemap { SourceKey = 0x41, TargetKey = 0x43 }); c.Remaps.Add(new KeyRemap { SourceKey = 0x42, TargetKey = 0x43 });
            Reject(delegate { e.Configure(c); }, "Duplicate target remap accepted.");
        }
        Check((int)MacroStepKind.KeyDown == 0 && (int)MacroStepKind.Text == 3 && (int)MacroStepKind.MouseDown == 4, "Existing serialized enum values changed.");
        s = new DrySender();
        using (MacroEngine e = new MacroEngine(s, false))
        {
            MacroConfiguration c = new MacroConfiguration();
            c.Remaps.Add(new KeyRemap { SourceKey = 0x41, TargetKey = 0 });
            c.Remaps.Add(new KeyRemap { SourceKey = 0x42, TargetKey = 0 });
            e.Configure(c); e.Start();
            Check(e.ProcessKeyEvent(0x41, true, false), "Disabled key down must be swallowed.");
            Check(e.ProcessKeyEvent(0x41, true, false), "Disabled key repeats must be swallowed.");
            Check(e.ProcessKeyEvent(0x41, false, false), "Disabled key release must be swallowed.");
            Check(s.Snapshot().Length == 0, "Disabled key must not send native key zero.");
            e.ProcessKeyEvent(0xA2, true, false);
            Check(!e.ProcessKeyEvent(0x41, true, false), "Disabled ordinary key must still preserve Ctrl+A.");
            e.ProcessKeyEvent(0x41, false, false); e.ProcessKeyEvent(0xA2, false, false);
            bool unsupported = false;
            try { e.Play(Binding(new MacroStep { Kind = MacroStepKind.MouseDown, VirtualKey = 1 })); }
            catch (InvalidOperationException) { unsupported = true; }
            Check(unsupported && s.Snapshot().Length == 0, "Non-pointer sender must reject mouse actions before execution.");
            Reject(delegate { e.Configure(Config(Binding(new MacroStep { Kind = MacroStepKind.MouseDown, VirtualKey = 7 }))); }, "Invalid mouse button accepted.");
            Reject(delegate { e.Configure(Config(Binding(new MacroStep { Kind = MacroStepKind.MouseWheel, MouseData = 0 }))); }, "Zero scroll accepted.");
            Reject(delegate { e.Configure(Config(Binding(new MacroStep { Kind = MacroStepKind.MouseWheel, MouseData = -12001 }))); }, "Excessive scroll accepted.");
        }
        DryPointerSender pointer = new DryPointerSender();
        using (MacroEngine e = new MacroEngine(pointer, false))
        {
            e.Start(); e.Play(Binding(new MacroStep { Kind = MacroStepKind.MouseDown, VirtualKey = 1 }, Delay(10000)));
            Check(pointer.KeyWasPressed.WaitOne(1000), "Mouse macro did not start."); e.StopPlayback();
            Check(string.Join(",", pointer.Snapshot()) == "mouse:1:down,mouse:1:up", "Cancellation must release held mouse button.");
            e.Play(Binding(new MacroStep { Kind = MacroStepKind.MouseWheel, MouseData = -120 }, new MacroStep { Kind = MacroStepKind.MouseDown, VirtualKey = 4 }, new MacroStep { Kind = MacroStepKind.MouseUp, VirtualKey = 4 }));
            Finish(e);
            Check(string.Join(",", pointer.Snapshot()) == "mouse:1:down,mouse:1:up,wheel:-120,mouse:4:down,mouse:4:up", "Scroll direction and middle click must survive copy and execution.");
        }
        pointer = new DryPointerSender { FailMouseDown = true };
        using (MacroEngine e = new MacroEngine(pointer, false))
        {
            int errors = 0; e.Error += delegate(string message) { errors++; };
            e.Start(); e.Play(Binding(new MacroStep { Kind = MacroStepKind.MouseDown, VirtualKey = 2 })); Finish(e);
            Check(errors == 1 && string.Join(",", pointer.Snapshot()) == "mouse:2:down,mouse:2:up", "Partial pointer failure must release right button and report error.");
        }
        Check((int)MacroStepKind.Action == 7, "Action enum must append as seven.");
        s = new DrySender();
        using (MacroEngine e = new MacroEngine(s, false))
        {
            e.Start();
            bool noHandler = false; try { e.Play(Binding(new MacroStep { Kind = MacroStepKind.Action, Text = "PROFILE Work" })); }
            catch (InvalidOperationException) { noHandler = true; }
            Check(noHandler && s.Snapshot().Length == 0, "Missing action handler must fail before input.");
            e.ActionRequested += delegate(string command) { lock (s.Calls) s.Calls.Add("action:" + command); };
            e.Play(Binding(Key(0x41, true), new MacroStep { Kind = MacroStepKind.Action, Text = "PROFILE Work" }, Key(0x41, false)));
            Finish(e);
            Check(string.Join(",", s.Snapshot()) == "65:down,action:PROFILE Work,65:up", "Actions must dispatch in macro step order.");
            foreach (string bad in new[] { "SHELL arbitrary", "MIC ", "PROFILE Work\nLAUNCH thing", "OPENURL " + new string('x', 2048) })
                Reject(delegate { e.Configure(Config(Binding(new MacroStep { Kind = MacroStepKind.Action, Text = bad }))); }, "Invalid action accepted.");
        }
        s = new DrySender();
        using (MacroEngine e = new MacroEngine(s, false))
        {
            int errors = 0; string message = null;
            e.Error += delegate(string text) { errors++; message = text; };
            e.ActionRequested += delegate(string command) { throw new InvalidOperationException("Host rejected target."); };
            e.Start(); e.Play(Binding(Key(0xA2, true), new MacroStep { Kind = MacroStepKind.Action, Text = "LAUNCH local.exe" }, Key(0x42, true)));
            Finish(e);
            Check(errors == 1 && message.Contains("Macro action failed"), "Host callback errors must be explicit.");
            Check(string.Join(",", s.Snapshot()) == "162:down,162:up", "Action failure must release keys and stop following steps.");
        }
        s = new DrySender();
        using (MacroEngine e = new MacroEngine(s, false))
        {
            int actions = 0;
            e.ActionRequested += delegate(string command) { actions++; e.StopPlayback(); };
            e.Start(); e.Play(Binding(new MacroStep { Kind = MacroStepKind.Action, Text = "MIC Toggle" }, new MacroStep { Kind = MacroStepKind.Action, Text = "LIGHTING Static" }));
            Finish(e); Check(actions == 1, "Cancellation before next action must prevent dispatch.");
        }
        Type nativeInput = typeof(MacroEngine).GetNestedType("Native", System.Reflection.BindingFlags.NonPublic).GetNestedType("Input", System.Reflection.BindingFlags.NonPublic);
        Check(Marshal.SizeOf(nativeInput) == (IntPtr.Size == 8 ? 40 : 28), "SendInput native layout size is wrong.");
        Console.WriteLine("PASS: " + assertions + " assertions; injected dry-run sender only, no native hooks/input.");
    }
}
