using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;

namespace RazerLocal
{
    [Flags] public enum MacroModifiers { None = 0, Control = 1, Alt = 2, Shift = 4, Windows = 8 }
    public enum MacroStepKind { KeyDown, KeyUp, Delay, Text, MouseDown, MouseUp, MouseWheel, Action }
    public sealed class MacroStep
    {
        public MacroStepKind Kind { get; set; }
        public int VirtualKey { get; set; }
        public int DelayMilliseconds { get; set; }
        public string Text { get; set; }
        public int MouseData { get; set; }
    }
    public sealed class MacroBinding
    {
        public string Name { get; set; }
        public string ForegroundProcess { get; set; }
        public int TriggerKey { get; set; }
        public MacroModifiers Modifiers { get; set; }
        public int RepeatCount { get; set; }
        public List<MacroStep> Steps { get; set; }
        public MacroBinding() { RepeatCount = 1; Steps = new List<MacroStep>(); }
    }
    public sealed class KeyRemap
    {
        public int SourceKey { get; set; }
        public int TargetKey { get; set; }
    }
    public sealed class MacroConfiguration
    {
        public bool BlockWindowsKey { get; set; }
        public bool AllowBareMacroHotkeys { get; set; }
        public int LayerKey { get; set; }
        public List<MacroBinding> Bindings { get; set; }
        public List<KeyRemap> Remaps { get; set; }
        public List<KeyRemap> LayerRemaps { get; set; }
        public MacroConfiguration() { Bindings = new List<MacroBinding>(); Remaps = new List<KeyRemap>(); LayerRemaps = new List<KeyRemap>(); }
    }

    // A dry-run sender may be injected for tests. Native input uses SendInput and checks elevation.
    public interface IMacroInputSender
    {
        void EnsureTargetAllowed();
        void SendKey(int virtualKey, bool down);
        void SendText(string text);
    }
    public interface IMacroPointerSender
    {
        void SendMouseButton(int button, bool down);
        void SendMouseWheel(int delta);
    }

    /// <summary>
    /// Opt-in software keyboard automation. Empty configuration has no bindings or remaps.
    /// Construct/configure, then Start on the WinForms UI thread (its message loop owns the hook).
    /// Stop pauses everything and releases synthetic keys. Dispose before closing the form.
    /// Events can come from a worker: marshal to the UI with BeginInvoke.
    /// Recording requires this process's foreground window, and never records other applications.
    /// </summary>
    public sealed class MacroEngine : IDisposable
    {
        private readonly object gate = new object();
        private readonly object sendGate = new object();
        private readonly IMacroInputSender sender;
        private readonly bool nativeHook;
        private readonly Native.HookProc hookProc;
        private MacroConfiguration configuration = new MacroConfiguration();
        private readonly HashSet<int> physicalDown = new HashSet<int>();
        private readonly HashSet<int> swallowed = new HashSet<int>();
        private readonly Dictionary<int, int> remappedDown = new Dictionary<int, int>();
        private readonly HashSet<int> syntheticDown = new HashSet<int>();
        private readonly HashSet<int> syntheticMouseDown = new HashSet<int>();
        private readonly HashSet<int> pendingRemapReleases = new HashSet<int>();
        private CancellationTokenSource playbackCancel;
        private Thread playback;
        private IntPtr hook;
        private bool started, disposed;
        private IntPtr recordingWindow;
        private List<MacroStep> recording;
        private readonly Stopwatch recordingClock = new Stopwatch();
        private long lastRecorded;
        public event Action<string> StatusChanged;
        public event Action<string> Error;
        // Explicit commands are dispatched to the host application, which owns target validation.
        // Subscribers must enqueue UI work without synchronously waiting for the UI thread.
        public event Action<string> ActionRequested;
        // Transient physical activity for optional reactive lighting; never persisted by this engine.
        public event Action<int, bool> PhysicalKeyActivity;
        public bool IsRunning { get { lock (gate) return started; } }
        public bool IsPlaying { get { lock (gate) return playback != null && playback.IsAlive; } }
        public bool IsRecording { get { lock (gate) return recording != null; } }
        public MacroEngine() : this(new NativeInputSender(), true) { }
        public MacroEngine(IMacroInputSender inputSender, bool installNativeHook)
        {
            if (inputSender == null) throw new ArgumentNullException("inputSender");
            sender = inputSender; nativeHook = installNativeHook; hookProc = HookCallback;
        }
        public void Configure(MacroConfiguration value)
        {
            MacroConfiguration copy = CopyAndValidate(value);
            StopPlayback();
            ReleaseRemaps();
            lock (gate) { ThrowIfDisposed(); configuration = copy; }
        }
        public void Start()
        {
            lock (gate)
            {
                ThrowIfDisposed(); if (started) return;
                if (nativeHook)
                {
                    hook = Native.SetWindowsHookEx(13, hookProc, Native.GetModuleHandle(null), 0);
                    if (hook == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error(), "Keyboard hook could not start.");
                }
                physicalDown.Clear(); swallowed.Clear();
                if (nativeHook)
                    foreach (int modifier in new[] { 0xA0, 0xA1, 0xA2, 0xA3, 0xA4, 0xA5, 0x5B, 0x5C })
                        if ((Native.GetAsyncKeyState(modifier) & 0x8000) != 0) physicalDown.Add(modifier);
                started = true;
            }
            Notify("Keyboard automation enabled.");
        }
        public void Stop()
        {
            IntPtr old;
            lock (gate) { started = false; old = hook; hook = IntPtr.Zero; recording = null; recordingWindow = IntPtr.Zero; recordingClock.Stop(); }
            if (old != IntPtr.Zero) Native.UnhookWindowsHookEx(old);
            StopPlayback(); ReleaseRemaps();
            lock (gate) { physicalDown.Clear(); swallowed.Clear(); }
            Notify("Keyboard automation paused; recording stopped.");
        }
        public void Dispose() { Stop(); lock (gate) { disposed = true; if (playbackCancel != null) { playbackCancel.Dispose(); playbackCancel = null; } } }
        public void StopPlayback()
        {
            Thread worker;
            lock (gate) { if (playbackCancel != null) playbackCancel.Cancel(); worker = playback; }
            if (worker != null && worker != Thread.CurrentThread) worker.Join();
            ReleasePlaybackKeys();
        }
        public void Play(MacroBinding binding)
        {
            MacroConfiguration check = new MacroConfiguration();
            lock (gate) check.AllowBareMacroHotkeys = configuration.AllowBareMacroHotkeys;
            check.Bindings.Add(binding);
            MacroBinding copy = CopyAndValidate(check).Bindings[0];
            foreach (MacroStep step in copy.Steps)
            {
                if ((step.Kind == MacroStepKind.MouseDown || step.Kind == MacroStepKind.MouseUp || step.Kind == MacroStepKind.MouseWheel) && !(sender is IMacroPointerSender))
                    throw new InvalidOperationException("This input sender does not support mouse actions.");
                if (step.Kind == MacroStepKind.Action && ActionRequested == null)
                    throw new InvalidOperationException("This application has not registered a macro action handler.");
            }
            lock (gate)
            {
                ThrowIfDisposed(); if (!started) throw new InvalidOperationException("Enable keyboard automation first.");
                if (recording != null) throw new InvalidOperationException("Stop recording before playback.");
                if (playback != null && playback.IsAlive) return;
                if (playbackCancel != null) playbackCancel.Dispose();
                playbackCancel = new CancellationTokenSource();
                CancellationToken token = playbackCancel.Token;
                playback = new Thread(delegate() { RunMacro(copy, token); });
                playback.IsBackground = true; playback.Name = "Razer local macro"; playback.Start();
            }
        }
        public void StartRecording(IntPtr companionWindow)
        {
            if (!nativeHook) throw new InvalidOperationException("Recording requires a native companion window.");
            uint owner; Native.GetWindowThreadProcessId(companionWindow, out owner);
            if (companionWindow == IntPtr.Zero || owner != (uint)Process.GetCurrentProcess().Id || Native.GetForegroundWindow() != companionWindow)
                throw new InvalidOperationException("Recording is allowed only in this application's foreground window.");
            StopPlayback(); ReleaseRemaps();
            lock (gate)
            {
                ThrowIfDisposed(); if (!started) throw new InvalidOperationException("Enable keyboard automation first.");
                recordingWindow = companionWindow; recording = new List<MacroStep>();
                physicalDown.Clear(); recordingClock.Restart(); lastRecorded = 0;
            }
            Notify("Recording keys in this window only. Stop recording before entering private information.");
        }
        public List<MacroStep> StopRecording()
        {
            lock (gate)
            {
                List<MacroStep> result = recording ?? new List<MacroStep>();
                recording = null; recordingWindow = IntPtr.Zero; recordingClock.Stop();
                // Ensure a recorded sequence ends with releases even if Stop was clicked while a key was held.
                HashSet<int> down = new HashSet<int>();
                foreach (MacroStep step in result) { if (step.Kind == MacroStepKind.KeyDown) down.Add(step.VirtualKey); else if (step.Kind == MacroStepKind.KeyUp) down.Remove(step.VirtualKey); }
                foreach (int key in down) result.Add(new MacroStep { Kind = MacroStepKind.KeyUp, VirtualKey = key });
                return result;
            }
        }
        // Public deterministic event adapter for dry-run tests. Return true means suppress physical event.
        // Never call with real input from another adapter while the native hook is installed.
        public bool ProcessKeyEvent(int virtualKey, bool down, bool injected)
        {
            MacroBinding trigger = null;
            try
            {
                lock (gate)
                {
                    if (!started || injected) return false;
                    bool fresh = down ? physicalDown.Add(virtualKey) : physicalDown.Remove(virtualKey);
                    if (fresh)
                    {
                        Action<int, bool> activity = PhysicalKeyActivity;
                        if (activity != null) try { activity(virtualKey, down); } catch { }
                    }
                    MacroModifiers modifiers = CurrentModifiers();
                    // Preserve the system close shortcut. Never consume, remap, trigger, or record it.
                    if (virtualKey == 0x73 && (modifiers & MacroModifiers.Alt) != 0) return false;
                    if (recording != null)
                    {
                        if (Native.GetForegroundWindow() != recordingWindow)
                        { recording = null; recordingWindow = IntPtr.Zero; recordingClock.Stop(); Notify("Recording stopped because this window lost focus."); return false; }
                        if (fresh && virtualKey != 0x01 && recording.Count < 2000)
                        {
                            long now = recordingClock.ElapsedMilliseconds;
                            int delay = (int)Math.Min(60000, now - lastRecorded);
                            if (delay > 0) recording.Add(new MacroStep { Kind = MacroStepKind.Delay, DelayMilliseconds = delay });
                            recording.Add(new MacroStep { Kind = down ? MacroStepKind.KeyDown : MacroStepKind.KeyUp, VirtualKey = virtualKey });
                            lastRecorded = now;
                        }
                        return false;
                    }
                    // Escape cancels playback and itself remains available to the foreground application.
                    if (down && virtualKey == 0x1B && playbackCancel != null) playbackCancel.Cancel();
                    if (!down)
                    {
                        int target;
                        if (remappedDown.TryGetValue(virtualKey, out target))
                        {
                            remappedDown.Remove(virtualKey); ReleaseRemapKey(target); return true;
                        }
                        if (swallowed.Remove(virtualKey)) return true;
                    }
                    if (configuration.LayerKey != 0 && virtualKey == configuration.LayerKey)
                    { if (down) swallowed.Add(virtualKey); return true; }
                    if (configuration.BlockWindowsKey && IsWindowsKey(virtualKey))
                    { if (down) swallowed.Add(virtualKey); return true; }
                    if (!down) return false;
                    int repeatingTarget;
                    if (remappedDown.TryGetValue(virtualKey, out repeatingTarget))
                    {
                        if (repeatingTarget == 0) return true;
                        // Forward Windows' physical repeat events without manufacturing a repeat timer.
                        try { sender.EnsureTargetAllowed(); SendRemap(repeatingTarget, true); }
                        catch (Exception ex) { ReportError(ex.Message); }
                        return true;
                    }
                    if (swallowed.Contains(virtualKey)) return true;
                    bool layerHeld = configuration.LayerKey != 0 && physicalDown.Contains(configuration.LayerKey);
                    List<KeyRemap> activeRemaps = layerHeld ? configuration.LayerRemaps : configuration.Remaps;
                    // An explicitly mapped layer key takes priority over an ordinary macro trigger.
                    if (layerHeld && modifiers == MacroModifiers.None)
                        foreach (KeyRemap remap in activeRemaps)
                            if (remap.SourceKey == virtualKey) return BeginRemap(virtualKey, remap.TargetKey);
                    foreach (MacroBinding binding in configuration.Bindings)
                        if (binding.TriggerKey == virtualKey && binding.Modifiers == modifiers && InScope(binding.ForegroundProcess))
                        { swallowed.Add(virtualKey); if (fresh) trigger = binding; break; }
                    if (trigger == null)
                    {
                        // Let system shortcuts containing any modifier pass through unchanged.
                        if (modifiers != MacroModifiers.None) return false;
                        foreach (KeyRemap remap in activeRemaps)
                            if (remap.SourceKey == virtualKey)
                                return BeginRemap(virtualKey, remap.TargetKey);
                        return false;
                    }
                }
                Play(trigger); return true;
            }
            catch (Exception ex) { ReportError(ex.Message); return false; }
        }
        private MacroModifiers CurrentModifiers()
        {
            MacroModifiers result = MacroModifiers.None;
            if (HasAny(0x11, 0xA2, 0xA3)) result |= MacroModifiers.Control;
            if (HasAny(0x12, 0xA4, 0xA5)) result |= MacroModifiers.Alt;
            if (HasAny(0x10, 0xA0, 0xA1)) result |= MacroModifiers.Shift;
            if (HasAny(0x5B, 0x5C, 0x5B)) result |= MacroModifiers.Windows;
            return result;
        }
        private bool HasAny(int a, int b, int c) { return physicalDown.Contains(a) || physicalDown.Contains(b) || physicalDown.Contains(c); }
        private static bool IsWindowsKey(int key) { return key == 0x5B || key == 0x5C; }
        private static bool IsModifier(int key) { return key == 0x10 || key == 0x11 || key == 0x12 || (key >= 0xA0 && key <= 0xA5) || IsWindowsKey(key); }
        private void SendRemap(int key, bool down) { lock (sendGate) sender.SendKey(key, down); }
        private bool BeginRemap(int source, int target)
        {
            if (target == 0) { remappedDown[source] = 0; return true; }
            sender.EnsureTargetAllowed();
            remappedDown[source] = target;
            try { SendRemap(target, true); }
            catch
            {
                remappedDown.Remove(source); ReleaseRemapKey(target); throw;
            }
            return true;
        }
        private void ReleaseRemapKey(int key)
        {
            if (key == 0) return;
            // Two simultaneously held sources can reach one target across normal/layer maps.
            // Keep it down until the final source is released.
            if (remappedDown.ContainsValue(key)) return;
            pendingRemapReleases.Add(key);
            try { SendRemap(key, false); pendingRemapReleases.Remove(key); }
            catch (Exception ex) { ReportError("Could not release remapped key " + key + "; Stop will retry: " + ex.Message); }
        }
        private void ReleaseRemaps()
        {
            lock (gate)
            {
                foreach (KeyValuePair<int, int> remap in remappedDown)
                { swallowed.Add(remap.Key); if (remap.Value != 0) pendingRemapReleases.Add(remap.Value); }
                remappedDown.Clear();
                foreach (int key in new List<int>(pendingRemapReleases)) ReleaseRemapKey(key);
            }
        }
        internal static string NormalizeScope(string raw)
        {
            string value = (raw ?? "").Trim();
            if (value.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                value = value.Substring(0,value.Length-4);
            if ((value.Length == 0 && !String.IsNullOrWhiteSpace(raw)) || value.Length > 100 ||
                value.IndexOfAny(System.IO.Path.GetInvalidFileNameChars()) >= 0)
                throw new ArgumentException("Use a process name such as notepad.exe, without a path.");
            return value;
        }
        internal static bool InScope(string processName)
        {
            if (String.IsNullOrEmpty(processName)) return true;
            try {
                uint pid;
                Native.GetWindowThreadProcessId(Native.GetForegroundWindow(), out pid);
                using (Process app = Process.GetProcessById((int)pid))
                    return String.Equals(app.ProcessName, processName, StringComparison.OrdinalIgnoreCase);
            } catch { return false; }
        }
        private void RunMacro(MacroBinding binding, CancellationToken token)
        {
            try
            {
                sender.EnsureTargetAllowed();
                // Do not inject while the trigger modifiers are physically held: they would alter the macro.
                Stopwatch releaseWait = Stopwatch.StartNew();
                while (true)
                {
                    token.ThrowIfCancellationRequested(); bool held;
                    lock (gate) held = CurrentModifiers() != MacroModifiers.None;
                    if (!held) break;
                    if (releaseWait.ElapsedMilliseconds >= 5000) throw new InvalidOperationException("Release the hotkey modifiers within five seconds, then try again.");
                    if (token.WaitHandle.WaitOne(10)) token.ThrowIfCancellationRequested();
                }
                Notify("Playing " + (binding.Name ?? "macro") + ". Press Escape or Stop to cancel.");
                for (int repeat = 0; repeat < binding.RepeatCount; repeat++)
                {
                    foreach (MacroStep step in binding.Steps)
                    {
                        token.ThrowIfCancellationRequested();
                        if (!InScope(binding.ForegroundProcess)) throw new OperationCanceledException();
                        if (step.Kind == MacroStepKind.Delay)
                        { if (token.WaitHandle.WaitOne(step.DelayMilliseconds)) token.ThrowIfCancellationRequested(); }
                        else if (step.Kind == MacroStepKind.Action)
                        {
                            token.ThrowIfCancellationRequested();
                            Action<string> action = ActionRequested;
                            if (action == null) throw new InvalidOperationException("The macro action handler is no longer available.");
                            try { action(step.Text); }
                            catch (Exception ex) { throw new InvalidOperationException("Macro action failed: " + step.Text + ". " + ex.Message, ex); }
                        }
                        else
                        {
                            lock (sendGate)
                            {
                                token.ThrowIfCancellationRequested(); sender.EnsureTargetAllowed();
                                if (step.Kind == MacroStepKind.Text) sender.SendText(step.Text ?? "");
                                else if (step.Kind == MacroStepKind.MouseWheel) ((IMacroPointerSender)sender).SendMouseWheel(step.MouseData);
                                else if (step.Kind == MacroStepKind.MouseDown || step.Kind == MacroStepKind.MouseUp)
                                {
                                    bool down = step.Kind == MacroStepKind.MouseDown;
                                    if (down) syntheticMouseDown.Add(step.VirtualKey);
                                    ((IMacroPointerSender)sender).SendMouseButton(step.VirtualKey, down);
                                    if (!down) syntheticMouseDown.Remove(step.VirtualKey);
                                }
                                else
                                {
                                    bool down = step.Kind == MacroStepKind.KeyDown;
                                    // Track before sending so partial native failure still receives a release.
                                    if (down) syntheticDown.Add(step.VirtualKey);
                                    sender.SendKey(step.VirtualKey, down);
                                    if (!down) syntheticDown.Remove(step.VirtualKey);
                                }
                            }
                        }
                    }
                    ReleasePlaybackKeys();
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { ReportError(ex.Message); }
            finally { ReleasePlaybackKeys(); Notify("Playback stopped."); }
        }
        private void ReleasePlaybackKeys()
        {
            lock (sendGate)
            {
                List<int> released = new List<int>();
                foreach (int key in syntheticDown)
                    try { sender.SendKey(key, false); released.Add(key); }
                    catch (Exception ex) { ReportError("Could not release key " + key + "; Stop will retry: " + ex.Message); }
                foreach (int key in released) syntheticDown.Remove(key);
                IMacroPointerSender pointer = sender as IMacroPointerSender;
                if (pointer != null)
                {
                    List<int> releasedButtons = new List<int>();
                    foreach (int button in syntheticMouseDown)
                        try { pointer.SendMouseButton(button, false); releasedButtons.Add(button); }
                        catch (Exception ex) { ReportError("Could not release mouse button " + button + "; Stop will retry: " + ex.Message); }
                    foreach (int button in releasedButtons) syntheticMouseDown.Remove(button);
                }
            }
        }
        private IntPtr HookCallback(int code, IntPtr message, IntPtr data)
        {
            if (code >= 0)
            {
                int msg = message.ToInt32();
                if (msg == 0x100 || msg == 0x104 || msg == 0x101 || msg == 0x105)
                {
                    Native.KeyboardHook info = (Native.KeyboardHook)Marshal.PtrToStructure(data, typeof(Native.KeyboardHook));
                    if (ProcessKeyEvent((int)info.vkCode, msg == 0x100 || msg == 0x104, (info.flags & 0x10) != 0)) return new IntPtr(1);
                }
            }
            return Native.CallNextHookEx(hook, code, message, data);
        }
        private static MacroConfiguration CopyAndValidate(MacroConfiguration value)
        {
            if (value == null) throw new ArgumentNullException("value");
            MacroConfiguration copy = new MacroConfiguration { BlockWindowsKey = value.BlockWindowsKey, AllowBareMacroHotkeys = value.AllowBareMacroHotkeys, LayerKey = value.LayerKey };
            if (copy.LayerKey != 0 && !IsOrdinaryRemapKey(copy.LayerKey))
                throw new ArgumentException("The software layer key must be an ordinary key such as Caps Lock; modifiers, F4, and Escape are reserved.");
            HashSet<string> triggers = new HashSet<string>();
            foreach (MacroBinding binding in value.Bindings ?? new List<MacroBinding>())
            {
                if (binding == null || binding.TriggerKey < 1 || binding.TriggerKey > 254 || IsModifier(binding.TriggerKey) || binding.TriggerKey == 0x1B)
                    throw new ArgumentException("Choose a non-modifier trigger key; Escape is reserved for cancellation.");
                if ((!value.AllowBareMacroHotkeys && binding.Modifiers == MacroModifiers.None) || (binding.Modifiers & ~(MacroModifiers.Control | MacroModifiers.Alt | MacroModifiers.Shift | MacroModifiers.Windows)) != 0)
                    throw new ArgumentException("A macro hotkey must include Ctrl, Alt, Shift, or Windows.");
                if (binding.TriggerKey == 0x73 && (binding.Modifiers & MacroModifiers.Alt) != 0)
                    throw new ArgumentException("Alt+F4 is reserved for closing windows.");
                if (binding.TriggerKey == copy.LayerKey) throw new ArgumentException("The software layer key cannot also trigger a macro.");
                if (!triggers.Add(binding.Modifiers + ":" + binding.TriggerKey)) throw new ArgumentException("Duplicate macro hotkey.");
                if (binding.RepeatCount < 1 || binding.RepeatCount > 100) throw new ArgumentException("Repeat count must be between 1 and 100.");
                if (binding.Steps == null || binding.Steps.Count == 0 || binding.Steps.Count > 4000) throw new ArgumentException("A macro needs 1 to 4000 steps.");
                MacroBinding item = new MacroBinding { Name = binding.Name, TriggerKey = binding.TriggerKey, ForegroundProcess = NormalizeScope(binding.ForegroundProcess), Modifiers = binding.Modifiers, RepeatCount = binding.RepeatCount };
                HashSet<int> held = new HashSet<int>(); long duration = 0;
                foreach (MacroStep step in binding.Steps)
                {
                    if (step == null || !Enum.IsDefined(typeof(MacroStepKind), step.Kind)) throw new ArgumentException("Invalid macro step.");
                    if (step.Kind == MacroStepKind.Delay)
                    { if (step.DelayMilliseconds < 0 || step.DelayMilliseconds > 60000) throw new ArgumentException("Delay must be 0 to 60000 ms."); duration += step.DelayMilliseconds; }
                    else if (step.Kind == MacroStepKind.Text)
                    { if ((step.Text ?? "").Length > 4096) throw new ArgumentException("Text step exceeds 4096 characters."); }
                    else if (step.Kind == MacroStepKind.Action)
                    {
                        if (string.IsNullOrWhiteSpace(step.Text) || step.Text.Length > 2048 || step.Text.IndexOfAny(new[] { '\r', '\n', '\0' }) >= 0)
                            throw new ArgumentException("An action needs one command line of up to 2048 characters.");
                        bool approved = false;
                        foreach (string prefix in new[] { "LAUNCH ", "OPENURL ", "PROFILE ", "LIGHTING ", "MIC " })
                            if (step.Text.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(step.Text.Substring(prefix.Length))) { approved = true; break; }
                        if (!approved) throw new ArgumentException("Action commands must begin with LAUNCH, OPENURL, PROFILE, LIGHTING, or MIC, followed by an argument.");
                    }
                    else if (step.Kind == MacroStepKind.MouseDown || step.Kind == MacroStepKind.MouseUp)
                    { if (step.VirtualKey != 1 && step.VirtualKey != 2 && step.VirtualKey != 4 && step.VirtualKey != 5 && step.VirtualKey != 6) throw new ArgumentException("Choose Left, Right, Middle, Mouse4 or Mouse5."); }
                    else if (step.Kind == MacroStepKind.MouseWheel)
                    { if (step.MouseData == 0 || step.MouseData < -12000 || step.MouseData > 12000) throw new ArgumentException("Scroll delta must be nonzero and between -12000 and 12000; 120 is one normal wheel step."); }
                    else
                    {
                        if (step.VirtualKey < 8 || step.VirtualKey > 254) throw new ArgumentException("Invalid virtual key.");
                        if (step.VirtualKey == 0x73) throw new ArgumentException("F4 playback is reserved to protect Alt+F4.");
                        if (step.Kind == MacroStepKind.KeyDown) held.Add(step.VirtualKey); else held.Remove(step.VirtualKey);
                        if (held.Contains(0x73) && (held.Contains(0x12) || held.Contains(0xA4) || held.Contains(0xA5))) throw new ArgumentException("Macro playback cannot send Alt+F4.");
                    }
                    item.Steps.Add(new MacroStep { Kind = step.Kind, VirtualKey = step.VirtualKey, DelayMilliseconds = step.DelayMilliseconds, Text = step.Text, MouseData = step.MouseData });
                }
                if (duration * binding.RepeatCount > 3600000) throw new ArgumentException("Total macro delay must not exceed one hour.");
                copy.Bindings.Add(item);
            }
            CopyRemaps(value.Remaps, copy.Remaps, copy.LayerKey);
            CopyRemaps(value.LayerRemaps, copy.LayerRemaps, copy.LayerKey);
            return copy;
        }
        private static bool IsOrdinaryRemapKey(int key)
        { return key >= 8 && key <= 254 && !IsModifier(key) && key != 0x73 && key != 0x1B; }
        private static void CopyRemaps(List<KeyRemap> source, List<KeyRemap> destination, int layerKey)
        {
            HashSet<int> sources = new HashSet<int>(), targets = new HashSet<int>();
            foreach (KeyRemap remap in source ?? new List<KeyRemap>())
            {
                if (remap == null || !IsOrdinaryRemapKey(remap.SourceKey) || (remap.TargetKey != 0 && !IsOrdinaryRemapKey(remap.TargetKey)))
                    throw new ArgumentException("Remaps must use ordinary keys; modifiers, F4, and Escape are reserved.");
                if (layerKey != 0 && (remap.SourceKey == layerKey || remap.TargetKey == layerKey)) throw new ArgumentException("The software layer key cannot be a remap source or target.");
                if (!sources.Add(remap.SourceKey)) throw new ArgumentException("Duplicate remap source key.");
                if (remap.TargetKey != 0 && !targets.Add(remap.TargetKey)) throw new ArgumentException("Remaps must have distinct target keys.");
                destination.Add(new KeyRemap { SourceKey = remap.SourceKey, TargetKey = remap.TargetKey });
            }
        }
        private void ThrowIfDisposed() { if (disposed) throw new ObjectDisposedException("MacroEngine"); }
        private void Notify(string text) { Action<string> handler = StatusChanged; if (handler != null) try { handler(text); } catch { } }
        private void ReportError(string text) { Action<string> handler = Error; if (handler != null) try { handler(text); } catch { } }

        private sealed class NativeInputSender : IMacroInputSender, IMacroPointerSender
        {
            public void EnsureTargetAllowed()
            {
                uint pid; Native.GetWindowThreadProcessId(Native.GetForegroundWindow(), out pid);
                if (pid == 0) throw new InvalidOperationException("No foreground input target is available.");
                if (!IsElevated((uint)Process.GetCurrentProcess().Id) && IsElevated(pid))
                    throw new InvalidOperationException("The foreground application runs as administrator. Pause macros there, or run the companion at the same level explicitly.");
            }
            private static bool IsElevated(uint pid)
            {
                IntPtr process = Native.OpenProcess(0x1000, false, pid);
                if (process == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error(), "Cannot inspect the input target's permission level.");
                IntPtr token = IntPtr.Zero;
                try
                {
                    if (!Native.OpenProcessToken(process, 8, out token)) throw new Win32Exception(Marshal.GetLastWin32Error());
                    int elevation, needed;
                    if (!Native.GetTokenInformation(token, 20, out elevation, 4, out needed)) throw new Win32Exception(Marshal.GetLastWin32Error());
                    return elevation != 0;
                }
                finally { if (token != IntPtr.Zero) Native.CloseHandle(token); Native.CloseHandle(process); }
            }
            public void SendKey(int virtualKey, bool down)
            {
                uint flags = down ? 0u : 2u;
                if (virtualKey == 0x21 || virtualKey == 0x22 || virtualKey == 0x23 || virtualKey == 0x24 || (virtualKey >= 0x25 && virtualKey <= 0x28) || virtualKey == 0x2D || virtualKey == 0x2E || virtualKey == 0xA3 || virtualKey == 0xA5 || IsWindowsKey(virtualKey) || virtualKey == 0x5D || virtualKey == 0x6F || virtualKey == 0x90) flags |= 1;
                Send(new Native.Input { type = 1, union = new Native.InputUnion { keyboard = new Native.KeyboardInput { wVk = (ushort)virtualKey, dwFlags = flags } } });
            }
            public void SendText(string text)
            {
                foreach (char ch in text)
                {
                    try { Send(new Native.Input { type = 1, union = new Native.InputUnion { keyboard = new Native.KeyboardInput { wScan = ch, dwFlags = 4 } } }); }
                    finally { Send(new Native.Input { type = 1, union = new Native.InputUnion { keyboard = new Native.KeyboardInput { wScan = ch, dwFlags = 6 } } }); }
                }
            }
            public void SendMouseButton(int button, bool down)
            {
                uint flags;
                switch (button)
                {
                    case 1: flags = down ? 0x0002u : 0x0004u; break;
                    case 2: flags = down ? 0x0008u : 0x0010u; break;
                    case 4: flags = down ? 0x0020u : 0x0040u; break;
                    case 5: case 6: flags = down ? 0x0080u : 0x0100u; break;
                    default: throw new ArgumentException("Unsupported mouse button.", "button");
                }
                Send(new Native.Input { type = 0, union = new Native.InputUnion { mouse = new Native.MouseInput { flags = flags, mouseData = button == 5 ? 1u : button == 6 ? 2u : 0u } } });
            }
            public void SendMouseWheel(int delta)
            {
                Send(new Native.Input { type = 0, union = new Native.InputUnion { mouse = new Native.MouseInput { flags = 0x0800, mouseData = unchecked((uint)delta) } } });
            }
            private static void Send(Native.Input input)
            {
                if (Native.SendInput(1, new[] { input }, Marshal.SizeOf(typeof(Native.Input))) != 1)
                    throw new Win32Exception(Marshal.GetLastWin32Error(), "Windows rejected keyboard input. Elevated targets require equal permissions.");
            }
        }
        private static class Native
        {
            internal delegate IntPtr HookProc(int code, IntPtr wParam, IntPtr lParam);
            [StructLayout(LayoutKind.Sequential)] internal struct KeyboardHook { public uint vkCode, scanCode, flags, time; public UIntPtr extra; }
            [StructLayout(LayoutKind.Sequential)] internal struct KeyboardInput { public ushort wVk, wScan; public uint dwFlags, time; public UIntPtr dwExtraInfo; }
            [StructLayout(LayoutKind.Sequential)] internal struct MouseInput { public int dx, dy; public uint mouseData, flags, time; public UIntPtr extra; }
            [StructLayout(LayoutKind.Explicit)] internal struct InputUnion { [FieldOffset(0)] public KeyboardInput keyboard; [FieldOffset(0)] public MouseInput mouse; }
            [StructLayout(LayoutKind.Sequential)] internal struct Input { public uint type; public InputUnion union; }
            [DllImport("user32.dll", SetLastError = true)] internal static extern IntPtr SetWindowsHookEx(int id, HookProc callback, IntPtr module, uint thread);
            [DllImport("user32.dll")] internal static extern bool UnhookWindowsHookEx(IntPtr hook);
            [DllImport("user32.dll")] internal static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr message, IntPtr data);
            [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] internal static extern IntPtr GetModuleHandle(string name);
            [DllImport("user32.dll", SetLastError = true)] internal static extern uint SendInput(uint count, Input[] inputs, int size);
            [DllImport("user32.dll")] internal static extern IntPtr GetForegroundWindow();
            [DllImport("user32.dll")] internal static extern short GetAsyncKeyState(int key);
            [DllImport("user32.dll")] internal static extern uint GetWindowThreadProcessId(IntPtr window, out uint pid);
            [DllImport("kernel32.dll", SetLastError = true)] internal static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
            [DllImport("advapi32.dll", SetLastError = true)] internal static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);
            [DllImport("advapi32.dll", SetLastError = true)] internal static extern bool GetTokenInformation(IntPtr token, int infoClass, out int info, int length, out int needed);
            [DllImport("kernel32.dll")] internal static extern bool CloseHandle(IntPtr handle);
        }
    }
}
