// IdleHide - after a "true" idle period, hides any of: desktop icons, taskbar, the tray's
// hidden icon menu, the mouse cursor, open windows, notifications (or shows those in a window of its own).
// True idle = no keyboard/mouse input AND no audio playing AND no app using the
// mic/webcam (e.g. Discord call) AND no fullscreen app on any monitor.
// Also fades the Windows 11 taskbar's background and icons (two separate sliders), using
// IdleHideTap.<version>.dll, which is loaded into explorer.exe. Source and notes: src-tap\.
// "Liquid glass" for the taskbar is drawn by IdleHideGlass.exe (src-glass\), which this program
// starts and stops by itself.
// While things are hidden, IdleHideGuard.exe (src-guard\) watches over this program and brings them back
// if it can't.
// Build: src-tap\build.cmd does everything. The exe is compiled twice, because it renders its own icon
// (IdleHide.exe --export-icon IdleHide.ico). The installer, setup\Setup.cs, is compiled together with this file.

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;
using Windows.UI.Notifications;
using Windows.UI.Notifications.Management;

[assembly: AssemblyTitle("IdleHide")]
[assembly: AssemblyProduct("IdleHide")]
[assembly: AssemblyVersion("1.2.0.0")]
[assembly: AssemblyFileVersion("1.2.0.0")]
[assembly: AssemblyInformationalVersion("1.2.0")]

namespace IdleHide
{
    static class Program
    {
        [STAThread]
        static void Main(string[] args)
        {
            // Never hold a user folder (e.g. the Desktop) open as our working directory:
            // it locks that folder against renames/deletes for as long as we run.
            try { Environment.CurrentDirectory = AppDomain.CurrentDomain.BaseDirectory; } catch { }

            // Build helper: IdleHide.exe --export-icon <path.ico>  (used to embed the app icon)
            if (args.Length == 2 && args[0] == "--export-icon")
            {
                MoonIcon.WriteIco(args[1], true);
                return;
            }

            bool created;
            using (var mutex = new Mutex(true, "Local\\IdleHide_SingleInstance", out created))
            {
                if (!created)
                {
                    // Already running: open its settings window. This is also the way back in
                    // when the icons (including our own tray icon) are fully invisible.
                    Native.AllowSetForegroundWindow(-1); // lets that window come to the front
                    try { using (var ev = EventWaitHandle.OpenExisting(TrayApp.ShowEventName)) ev.Set(); } catch { }
                    return;
                }
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.Run(new TrayApp());
            }
        }
    }

    // ---------------------------------------------------------------- settings
    class Settings
    {
        public bool Enabled = true;
        public int TimeoutMinutes = 5;
        public bool HideIcons = true, HideTaskbar = true, HideWindows = false;
        public bool HideOverflow = true; // the tray's "Show hidden icons" pop-up
        public bool HideCursor = true;
        public int Notifications = IdleHide.Notifications.Standard; // what happens to them while hidden
        public bool RestoreWindows = true; // bring minimized windows back on wake
        public int TaskbarBackground = 0; // transparency %, 0 = normal, 100 = invisible
        public int TaskbarIcons = 0;
        public bool GlassOn = false;
        public readonly int[] Glass = (int[])GlassLook.Presets[0].Values.Clone(); // see GlassLook

        public static string Dir { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "IdleHide"); } }
        static string FilePath { get { return Path.Combine(Dir, "settings.ini"); } }

        public static Settings Load()
        {
            var s = new Settings();
            try
            {
                if (!File.Exists(FilePath)) return s;
                foreach (var line in File.ReadAllLines(FilePath))
                {
                    var i = line.IndexOf('=');
                    if (i < 0) continue;
                    var k = line.Substring(0, i).Trim().ToLowerInvariant();
                    var v = line.Substring(i + 1).Trim();
                    int n;
                    if (k == "enabled") s.Enabled = v == "1" || v.ToLowerInvariant() == "true";
                    else if (k == "timeoutminutes" && int.TryParse(v, out n) && n >= 1 && n <= 1440) s.TimeoutMinutes = n;
                    else if (k == "hideicons") s.HideIcons = v == "1";
                    else if (k == "hidetaskbar") s.HideTaskbar = v == "1";
                    else if (k == "hideoverflow") s.HideOverflow = v == "1";
                    else if (k == "hidecursor") s.HideCursor = v == "1";
                    else if (k == "notifications" && int.TryParse(v, out n) && n >= 0 && n <= 2) s.Notifications = n;
                    else if (k == "hidewindows") s.HideWindows = v == "1";
                    else if (k == "restorewindows") s.RestoreWindows = v == "1";
                    else if (k == "taskbarbackgroundtransparency" && int.TryParse(v, out n) && n >= 0 && n <= 100) s.TaskbarBackground = n;
                    else if (k == "taskbaricontransparency" && int.TryParse(v, out n) && n >= 0 && n <= 100) s.TaskbarIcons = n;
                    else if (k == "glass") s.GlassOn = v == "1";
                    else
                    {
                        int at = Array.IndexOf(GlassLook.Keys, k);
                        if (at >= 0 && int.TryParse(v, out n) && n >= 0 && n <= (at == GlassLook.TintColor ? 0xFFFFFF : 100)) s.Glass[at] = n;
                    }
                }
            }
            catch { }
            return s;
        }

        public void Save()
        {
            try
            {
                Directory.CreateDirectory(Dir);
                var lines = new List<string> {
                    "enabled=" + (Enabled ? "1" : "0"),
                    "timeoutminutes=" + TimeoutMinutes,
                    "hideicons=" + (HideIcons ? "1" : "0"),
                    "hidetaskbar=" + (HideTaskbar ? "1" : "0"),
                    "hideoverflow=" + (HideOverflow ? "1" : "0"),
                    "hidecursor=" + (HideCursor ? "1" : "0"),
                    "notifications=" + Notifications,
                    "hidewindows=" + (HideWindows ? "1" : "0"),
                    "restorewindows=" + (RestoreWindows ? "1" : "0"),
                    "taskbarbackgroundtransparency=" + TaskbarBackground,
                    "taskbaricontransparency=" + TaskbarIcons,
                    "glass=" + (GlassOn ? "1" : "0")
                };
                for (int i = 0; i < Glass.Length; i++) lines.Add(GlassLook.Keys[i] + "=" + Glass[i]);
                File.WriteAllLines(FilePath, lines);
            }
            catch { }
        }
    }

    // ---------------------------------------------------------------- startup
    static class Startup
    {
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        const string Name = "IdleHide";

        public static bool IsEnabled()
        {
            using (var k = Registry.CurrentUser.OpenSubKey(RunKey))
                return k != null && k.GetValue(Name) != null;
        }

        public static void Set(bool on)
        {
            using (var k = Registry.CurrentUser.CreateSubKey(RunKey))
            {
                if (on) k.SetValue(Name, "\"" + Application.ExecutablePath + "\"");
                else k.DeleteValue(Name, false);
            }
        }
    }

    // ---------------------------------------------------------------- native
    static class Native
    {
        [StructLayout(LayoutKind.Sequential)]
        public struct LASTINPUTINFO { public uint cbSize; public uint dwTime; }
        [StructLayout(LayoutKind.Sequential)]
        public struct RECT { public int Left, Top, Right, Bottom; }

        [DllImport("user32.dll")] public static extern bool GetLastInputInfo(ref LASTINPUTINFO plii);
        [DllImport("kernel32.dll")] public static extern uint GetTickCount();
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr FindWindow(string cls, string title);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string cls, string title);
        [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
        [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr hWnd);
        [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr hWnd, out RECT r);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetClassName(IntPtr hWnd, System.Text.StringBuilder sb, int max);
        [DllImport("user32.dll")] public static extern IntPtr GetShellWindow();
        [DllImport("user32.dll")] public static extern bool DestroyIcon(IntPtr h);
        [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
        [DllImport("Windows.UI.Xaml.dll", CharSet = CharSet.Unicode)]
        public static extern int InitializeXamlDiagnosticsEx(string endPointName, uint pid, string xamlDiagnosticsDll, string tapDll, Guid tapClsid, string initData);

        public delegate bool EnumProc(IntPtr hWnd, IntPtr l);
        [DllImport("user32.dll")] public static extern bool EnumWindows(EnumProc p, IntPtr l);
        [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr hWnd);
        [DllImport("user32.dll")] public static extern bool IsZoomed(IntPtr hWnd);
        [DllImport("user32.dll")] public static extern bool ShowWindowAsync(IntPtr hWnd, int nCmdShow);
        [DllImport("user32.dll")] public static extern int GetWindowLong(IntPtr hWnd, int index);
        [DllImport("user32.dll")] public static extern IntPtr GetWindow(IntPtr hWnd, uint cmd);
        [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr hWnd);
        [DllImport("user32.dll")] public static extern bool AllowSetForegroundWindow(int processId);
        [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr hWnd, IntPtr after, int x, int y, int w, int h, uint flags);
        [DllImport("user32.dll")] public static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr w, IntPtr l);
        [DllImport("dwmapi.dll")] public static extern int DwmGetWindowAttribute(IntPtr hWnd, int attr, out int value, int size);

        public const int SW_HIDE = 0, SW_SHOWNA = 8, SW_SHOWMINNOACTIVE = 7, SW_RESTORE = 9;

        [DllImport("user32.dll")] static extern IntPtr OpenInputDesktop(uint flags, bool inherit, uint access);
        [DllImport("user32.dll")] static extern bool CloseDesktop(IntPtr desktop);
        [DllImport("user32.dll", EntryPoint = "GetUserObjectInformationW", CharSet = CharSet.Unicode)]
        static extern bool GetUserObjectInformation(IntPtr o, int index, System.Text.StringBuilder info, int bytes, out int needed);

        // False while the lock screen, an administrator prompt, Ctrl+Alt+Del or a screen saver is up, or
        // another user is signed in. We can't see input there.
        public static bool OnOurDesktop()
        {
            var d = OpenInputDesktop(0, false, 1 /* DESKTOP_READOBJECTS */);
            if (d == IntPtr.Zero) return false;
            try
            {
                int needed;
                var name = new System.Text.StringBuilder(64);
                return !GetUserObjectInformation(d, 2 /* UOI_NAME */, name, 128, out needed) || name.ToString().Equals("Default", StringComparison.OrdinalIgnoreCase);
            }
            finally { CloseDesktop(d); }
        }

        public static uint LastInputTick()
        {
            var lii = new LASTINPUTINFO { cbSize = (uint)Marshal.SizeOf(typeof(LASTINPUTINFO)) };
            return GetLastInputInfo(ref lii) ? lii.dwTime : GetTickCount();
        }

        public static string ClassOf(IntPtr h)
        {
            var sb = new System.Text.StringBuilder(256);
            GetClassName(h, sb, sb.Capacity);
            return sb.ToString();
        }
    }

    // ---------------------------------------------------------------- audio (Core Audio COM)
    static class Audio
    {
        [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")] class MMDeviceEnumeratorCom { }

        [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IMMDeviceEnumerator
        {
            [PreserveSig] int EnumAudioEndpoints(int dataFlow, int stateMask, out IMMDeviceCollection devices);
        }

        [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IMMDeviceCollection
        {
            [PreserveSig] int GetCount(out uint count);
            [PreserveSig] int Item(uint index, out IMMDevice device);
        }

        [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IMMDevice
        {
            [PreserveSig] int Activate(ref Guid iid, int clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object iface);
        }

        [ComImport, Guid("C02216F6-8C67-4B5B-9D00-D008E73E0064"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IAudioMeterInformation
        {
            [PreserveSig] int GetPeakValue(out float peak);
        }

        // True if any active playback device is currently outputting sound.
        public static bool IsPlaying()
        {
            IMMDeviceEnumerator en = null;
            IMMDeviceCollection col = null;
            try
            {
                en = (IMMDeviceEnumerator)new MMDeviceEnumeratorCom();
                if (en.EnumAudioEndpoints(0 /*eRender*/, 1 /*ACTIVE*/, out col) != 0) return false;
                uint count; col.GetCount(out count);
                var iid = typeof(IAudioMeterInformation).GUID;
                for (uint i = 0; i < count; i++)
                {
                    IMMDevice dev = null; object o = null;
                    try
                    {
                        if (col.Item(i, out dev) != 0) continue;
                        if (dev.Activate(ref iid, 23 /*CLSCTX_ALL*/, IntPtr.Zero, out o) != 0) continue;
                        float peak;
                        if (((IAudioMeterInformation)o).GetPeakValue(out peak) == 0 && peak > 0.0005f) return true;
                    }
                    finally
                    {
                        if (o != null) Marshal.ReleaseComObject(o);
                        if (dev != null) Marshal.ReleaseComObject(dev);
                    }
                }
            }
            catch { }
            finally
            {
                if (col != null) Marshal.ReleaseComObject(col);
                if (en != null) Marshal.ReleaseComObject(en);
            }
            return false;
        }
    }

    // ---------------------------------------------------------------- mic / camera in use
    static class Capture
    {
        const string Base = @"Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\";

        // Windows records LastUsedTimeStop = 0 while an app holds the mic/camera open.
        public static bool InUse()
        {
            return Check("microphone") || Check("webcam");
        }

        static bool Check(string cap)
        {
            try
            {
                using (var root = Registry.CurrentUser.OpenSubKey(Base + cap))
                {
                    if (root == null) return false;
                    if (CheckChildren(root)) return true;
                    using (var np = root.OpenSubKey("NonPackaged"))
                        if (np != null && CheckChildren(np)) return true;
                }
            }
            catch { }
            return false;
        }

        static bool CheckChildren(RegistryKey parent)
        {
            foreach (var name in parent.GetSubKeyNames())
            {
                if (name == "NonPackaged") continue;
                using (var k = parent.OpenSubKey(name))
                {
                    if (k == null) continue;
                    var start = k.GetValue("LastUsedTimeStart");
                    var stop = k.GetValue("LastUsedTimeStop");
                    if (start is long && stop is long && (long)start != 0 && (long)stop == 0) return true;
                }
            }
            return false;
        }
    }

    // ---------------------------------------------------------------- shell hide/show
    static class Shell
    {
        static IntPtr FindDesktopIcons()
        {
            // Win11 24H2+: SHELLDLL_DefView lives under Progman. Older: under a WorkerW.
            var progman = Native.FindWindow("Progman", null);
            var defView = Native.FindWindowEx(progman, IntPtr.Zero, "SHELLDLL_DefView", null);
            if (defView != IntPtr.Zero) return defView;
            IntPtr w = IntPtr.Zero;
            while ((w = Native.FindWindowEx(IntPtr.Zero, w, "WorkerW", null)) != IntPtr.Zero)
            {
                defView = Native.FindWindowEx(w, IntPtr.Zero, "SHELLDLL_DefView", null);
                if (defView != IntPtr.Zero) return defView;
            }
            return IntPtr.Zero;
        }

        static List<IntPtr> Taskbars()
        {
            var list = new List<IntPtr>();
            var tray = Native.FindWindow("Shell_TrayWnd", null);
            if (tray != IntPtr.Zero) list.Add(tray);
            IntPtr w = IntPtr.Zero;
            while ((w = Native.FindWindowEx(IntPtr.Zero, w, "Shell_SecondaryTrayWnd", null)) != IntPtr.Zero)
                list.Add(w); // taskbars on other monitors
            return list;
        }

        // The menu behind the tray's "Show hidden icons" arrow. It stays up if you leave it open. It is only
        // hidden, never put back: the arrow opens it again as usual.
        static void CloseOverflow()
        {
            foreach (var cls in new[] { "TopLevelWindowForOverflowXamlIsland", "NotifyIconOverflowWindow" /* before 22H2 */ })
            {
                var h = Native.FindWindow(cls, null);
                if (h != IntPtr.Zero && Native.IsWindowVisible(h)) Native.ShowWindowAsync(h, Native.SW_HIDE);
            }
        }

        // Looked up again each time, because Explorer may have restarted since. "Async" everywhere, so that
        // a hanging Explorer can't make us hang too.
        public static void ShowTaskbars()
        {
            foreach (var h in Taskbars())
                if (!Native.IsWindowVisible(h)) Native.ShowWindowAsync(h, Native.SW_SHOWNA);
        }

        public static void ShowIcons()
        {
            var h = FindDesktopIcons();
            if (h != IntPtr.Zero && !Native.IsWindowVisible(h)) Native.ShowWindowAsync(h, Native.SW_SHOWNA);
        }

        public static bool IsHidden { get; private set; }
        public static string Problem { get; private set; } // why the last Hide did nothing
        static HiddenState state;

        // Hides nothing unless what is needed to undo it has been written down and the guard is running.
        public static bool Hide(Settings s, uint inputAtHide)
        {
            var bars = new List<IntPtr>();
            if (s.HideTaskbar) foreach (var h in Taskbars()) if (Native.IsWindowVisible(h)) bars.Add(h);
            var icons = s.HideIcons ? FindDesktopIcons() : IntPtr.Zero;
            if (!Native.IsWindowVisible(icons)) icons = IntPtr.Zero;
            var windows = s.HideWindows ? AppWindows.Open() : new List<IntPtr>();
            state = new HiddenState
            {
                Taskbars = bars.Count > 0, Icons = icons != IntPtr.Zero, RestoreWindows = s.RestoreWindows,
                Foreground = Native.GetForegroundWindow(), Quiet = s.Notifications != Notifications.Standard
            };
            state.Windows.AddRange(windows);
            Problem = "";
            try { state.Save(); }
            catch (Exception ex) { Problem = "Not hiding: " + ex.Message; HiddenState.Forget(); return false; }
            if (!Guard.Start(inputAtHide)) { Problem = "Not hiding: IdleHideGuard.exe is missing or blocked."; HiddenState.Forget(); return false; }

            IsHidden = true;
            try
            {
                TaskbarLook.SetHidden(bars.Count > 0, icons != IntPtr.Zero);
                Notifications.Begin(s.Notifications);
                AppWindows.Minimize(windows);
                if (s.HideOverflow) CloseOverflow();
                foreach (var h in bars) Native.ShowWindowAsync(h, Native.SW_HIDE);
                if (icons != IntPtr.Zero) Native.ShowWindowAsync(icons, Native.SW_HIDE);
                if (s.HideCursor) CursorCover.Cover();
            }
            catch { Show(); throw; }
            return true;
        }

        public static void Show()
        {
            if (!IsHidden) return;
            IsHidden = false;
            try { CursorCover.Uncover(); } catch { }
            try { Notifications.End(); } catch { }
            state.Restore();
            TaskbarLook.SetHidden(false, false);
            Guard.Done();
        }

        // Asked once a second while hidden: without a guard we don't stay hidden.
        public static bool Guarded(uint inputAtHide) { return Guard.IsAlive || Guard.Start(inputAtHide); }
    }

    // What has been hidden. It is kept in a file too, for the guard, for the next start, and for the next
    // sign-in if the PC goes down meanwhile.
    class HiddenState
    {
        public bool Taskbars, Icons, RestoreWindows = true, Quiet;
        public readonly List<IntPtr> Windows = new List<IntPtr>(); // front to back
        public IntPtr Foreground;
        bool quietWasOff;

        static string FilePath { get { return Path.Combine(Settings.Dir, "hidden"); } }
        const string RunOnceKey = @"Software\Microsoft\Windows\CurrentVersion\RunOnce", RunOnceName = "IdleHideRecover";

        static uint ProcessOf(IntPtr h) { uint pid; return Native.GetWindowThreadProcessId(h, out pid) == 0 ? 0 : pid; }

        public void Save()
        {
            var lines = new List<string> { "taskbars=" + (Taskbars ? 1 : 0), "icons=" + (Icons ? 1 : 0), "restorewindows=" + (RestoreWindows ? 1 : 0),
                "quiet=" + (Quiet ? 1 : 0), "foreground=" + Foreground.ToInt64() };
            foreach (var h in Windows) lines.Add("window=" + h.ToInt64() + "/" + ProcessOf(h));
            Directory.CreateDirectory(Settings.Dir);
            File.WriteAllLines(FilePath, lines);
            using (var k = Registry.CurrentUser.CreateSubKey(RunOnceKey))
                k.SetValue(RunOnceName, "\"" + Guard.Exe + "\" --recover");
        }

        public static HiddenState Load()
        {
            // If the file can't be read, everything that could be hidden is taken to be.
            var s = new HiddenState { Taskbars = true, Icons = true, Quiet = true };
            try
            {
                foreach (var line in File.ReadAllLines(FilePath))
                {
                    var i = line.IndexOf('=');
                    if (i < 0) continue;
                    string k = line.Substring(0, i), v = line.Substring(i + 1);
                    long n;
                    if (k == "taskbars") s.Taskbars = v != "0";
                    else if (k == "icons") s.Icons = v != "0";
                    else if (k == "quiet") s.Quiet = v != "0";
                    else if (k == "restorewindows") s.RestoreWindows = v != "0";
                    else if (k == "foreground" && long.TryParse(v, out n)) s.Foreground = new IntPtr(n);
                    else if (k == "window")
                    {
                        var part = v.Split('/');
                        uint pid;
                        // Handles get reused, by other windows.
                        if (part.Length == 2 && long.TryParse(part[0], out n) && uint.TryParse(part[1], out pid) && pid != 0 && ProcessOf(new IntPtr(n)) == pid)
                            s.Windows.Add(new IntPtr(n));
                    }
                }
            }
            catch { }
            s.quietWasOff = Notifications.IsOff;
            return s;
        }

        // Every step on its own, so that one that fails doesn't stop the others.
        public void Restore()
        {
            if (Taskbars) try { Shell.ShowTaskbars(); } catch { }
            if (Icons) try { Shell.ShowIcons(); } catch { }
            if (RestoreWindows) try { AppWindows.Restore(Windows, Foreground); } catch { }
            if (Quiet) Notifications.Recover(quietWasOff);
            Forget();
        }

        // For programs that end right afterwards: sees it through. Explorer may be busy, or just starting.
        public void MakeSure()
        {
            for (int i = 0; i < 20; i++)
            {
                Application.DoEvents(); // for the timer in AppWindows.Restore
                Thread.Sleep(100);
                if (i % 5 != 4) continue;
                if (File.Exists(FilePath)) return; // hidden again in the meantime
                if (Taskbars) Shell.ShowTaskbars();
                if (Icons) Shell.ShowIcons();
            }
        }

        public static void Forget()
        {
            try { File.Delete(FilePath); } catch { }
            try { using (var k = Registry.CurrentUser.CreateSubKey(RunOnceKey)) k.DeleteValue(RunOnceName, false); } catch { }
        }

        // Undoes what a crash or power cut left behind, if anything.
        public static void Recover()
        {
            Notifications.Recover(false);
            if (!File.Exists(FilePath)) { Forget(); return; }
            var s = Load();
            s.Restore();
            s.MakeSure();
        }
    }

    // Starts and stops IdleHideGuard.exe (src-guard\Guard.cs). Each time something is hidden gets its own.
    static class Guard
    {
        public static readonly string Exe = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "IdleHideGuard.exe");
        static EventWaitHandle shown;
        static string id;

        public static string AliveName(string id) { return "Local\\IdleHide_Guard_" + id; }
        public static string ReadyName(string id) { return "Local\\IdleHide_GuardReady_" + id; }
        public static string ShownName(string id) { return "Local\\IdleHide_Shown_" + id; }

        public static bool Start(uint inputAtHide)
        {
            try
            {
                Done();
                id = Guid.NewGuid().ToString("N");
                shown = new EventWaitHandle(false, EventResetMode.ManualReset, ShownName(id));
                using (var ready = new EventWaitHandle(false, EventResetMode.ManualReset, ReadyName(id)))
                {
                    string args = "--start " + id + " " + System.Diagnostics.Process.GetCurrentProcess().Id + " " + inputAtHide;
                    using (System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Exe, args) { UseShellExecute = false })) { }
                    if (ready.WaitOne(8000)) return true;
                }
            }
            catch { }
            Done();
            return false;
        }

        public static bool IsAlive
        {
            get
            {
                Mutex m;
                if (id == null || !Mutex.TryOpenExisting(AliveName(id), out m)) return false;
                m.Dispose();
                return true;
            }
        }

        public static void Done()
        {
            if (shown == null) return;
            shown.Set();
            shown.Dispose();
            shown = null;
            id = null;
        }
    }

    // Hides the mouse cursor: a small, practically invisible window under it that shows none. Blanking the
    // system cursors instead would outlast a crash. This can't: without us the window is gone, and even if
    // we hang, the cursor is back as soon as it leaves the window.
    class CursorCover : Form
    {
        const int Side = 64;
        static CursorCover cover;
        static IntPtr handle;

        [DllImport("user32.dll")] static extern IntPtr SetCursor(IntPtr cursor);

        CursorCover()
        {
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            AutoScaleMode = AutoScaleMode.None;
            ShowInTaskbar = false;
            BackColor = Color.Black;
            Opacity = 1 / 255.0; // at 0 it would not be under the mouse
        }

        public static void Cover()
        {
            if (cover == null) cover = new CursorCover();
            var at = Cursor.Position;
            cover.Bounds = new Rectangle(at.X - Side / 2, at.Y - Side / 2, Side, Side);
            handle = cover.Handle;
            cover.Show();
            Raise();
        }

        // Back on top, after another window of ours came up.
        public static void Raise()
        {
            if (cover != null && cover.Visible) Native.SetWindowPos(handle, new IntPtr(-1), 0, 0, 0, 0, 0x10 | 0x2 | 0x1);
        }

        public static void Uncover()
        {
            if (cover == null) return;
            if (cover.InvokeRequired) Native.ShowWindowAsync(handle, Native.SW_HIDE); // we are exiting
            else cover.Hide();
        }

        protected override bool ShowWithoutActivation { get { return true; } }

        protected override CreateParams CreateParams
        {
            get
            {
                var p = base.CreateParams;
                p.ExStyle |= 0x8 /* topmost */ | 0x80 /* not in Alt+Tab */ | 0x8000000 /* no activation */;
                return p;
            }
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x20 /* WM_SETCURSOR */) { SetCursor(IntPtr.Zero); m.Result = (IntPtr)1; return; }
            if (m.Msg == 0x21 /* WM_MOUSEACTIVATE */) { m.Result = (IntPtr)3 /* don't */; return; }
            base.WndProc(ref m);
        }
    }

    // ---------------------------------------------------------------- app windows
    static class AppWindows
    {
        const int GWL_STYLE = -16, GWL_EXSTYLE = -20;
        const int WS_CAPTION = 0xC00000, WS_THICKFRAME = 0x40000;
        const int WS_EX_TOPMOST = 0x8, WS_EX_TRANSPARENT = 0x20, WS_EX_TOOLWINDOW = 0x80, WS_EX_APPWINDOW = 0x40000, WS_EX_NOACTIVATE = 0x8000000;

        // The windows a person would call open, front to back: what has a taskbar button and isn't
        // minimized. Leaves out overlays, the shell, and windows on other virtual desktops.
        public static List<IntPtr> Open()
        {
            var list = new List<IntPtr>();
            Native.EnumWindows((h, l) =>
            {
                if (!Native.IsWindowVisible(h) || Native.IsIconic(h)) return true;
                if (Native.GetWindow(h, 4 /* GW_OWNER */) != IntPtr.Zero) return true; // goes along with its owner
                int ex = Native.GetWindowLong(h, GWL_EXSTYLE), cloaked;
                if ((ex & (WS_EX_TRANSPARENT | WS_EX_NOACTIVATE)) != 0) return true;
                if ((ex & WS_EX_TOOLWINDOW) != 0 && (ex & WS_EX_APPWINDOW) == 0) return true;
                if (Native.DwmGetWindowAttribute(h, 14 /* DWMWA_CLOAKED */, out cloaked, 4) == 0 && cloaked != 0) return true;
                Native.RECT r;
                if (!Native.GetWindowRect(h, out r) || r.Right <= r.Left || r.Bottom <= r.Top) return true;
                if (!IsShell(h)) list.Add(h);
                return true;
            }, IntPtr.Zero);
            return list;
        }

        static bool IsShell(IntPtr h)
        {
            var cls = Native.ClassOf(h);
            return h == Native.GetShellWindow() || cls == "Progman" || cls == "WorkerW" || cls == "Shell_TrayWnd" || cls == "Shell_SecondaryTrayWnd";
        }

        static bool FillsMonitor(IntPtr h)
        {
            Native.RECT r;
            if (!Native.GetWindowRect(h, out r)) return false;
            var screen = Screen.FromHandle(h).Bounds;
            return r.Left <= screen.Left && r.Top <= screen.Top && r.Right >= screen.Right && r.Bottom >= screen.Bottom;
        }

        // True if an app is fullscreen on any monitor, whether or not it is the active one.
        public static bool AnyFullscreen()
        {
            var fg = Native.GetForegroundWindow();
            if (fg != IntPtr.Zero && !IsShell(fg) && FillsMonitor(fg)) return true;
            foreach (var h in Open())
            {
                // Where no taskbar takes up space, an ordinary maximized window fills the monitor too.
                var screen = Screen.FromHandle(h);
                if (screen.WorkingArea == screen.Bounds && Native.IsZoomed(h) && (Native.GetWindowLong(h, GWL_STYLE) & (WS_CAPTION | WS_THICKFRAME)) != 0) continue;
                if (FillsMonitor(h)) return true;
            }
            return false;
        }

        public static void Minimize(List<IntPtr> windows)
        {
            foreach (var h in windows) Native.ShowWindowAsync(h, Native.SW_SHOWMINNOACTIVE);
        }

        // Puts back what Minimize took away, except windows that were closed or opened since.
        public static void Restore(List<IntPtr> minimized, IntPtr active)
        {
            var restored = new List<IntPtr>();
            foreach (var h in minimized) if (Native.IsIconic(h)) restored.Add(h);
            if (restored.Count == 0) return;
            for (int i = restored.Count - 1; i >= 0; i--) Native.ShowWindowAsync(restored[i], Native.SW_RESTORE); // back to front

            // Apps restore at their own pace, so put the order right once they have had a moment.
            int left = 3;
            var settle = new System.Windows.Forms.Timer { Interval = 150 };
            settle.Tick += (s, e) =>
            {
                const uint KeepPlaceAndFocus = 0x4000 /* async */ | 0x10 | 0x2 | 0x1;
                if (left == 3 && restored.Contains(active)) Native.SetForegroundWindow(active);
                // Going behind an always-on-top window makes a window always-on-top itself, so the two
                // kinds are kept apart.
                IntPtr lastTop = IntPtr.Zero, lastNormal = IntPtr.Zero;
                foreach (var h in restored)
                {
                    bool top = (Native.GetWindowLong(h, GWL_EXSTYLE) & WS_EX_TOPMOST) != 0;
                    var after = top ? lastTop : lastNormal;
                    if (after != IntPtr.Zero) Native.SetWindowPos(h, after, 0, 0, 0, 0, KeepPlaceAndFocus);
                    if (top) lastTop = h; else lastNormal = h;
                }
                if (--left == 0) settle.Dispose();
            };
            settle.Start();
        }
    }

    // ---------------------------------------------------------------- taskbar transparency
    // The Win11 taskbar is XAML inside explorer.exe, so its parts can only be faded from in there.
    // IdleHideTap.dll does that; we load it once per explorer process and pass it the two values
    // through shared memory. It restores the taskbar by itself if this process goes away.
    // The names, the CLSID and the memory layout must match src-tap\IdleHideTap.cpp.
    static class TaskbarLook
    {
        static readonly Guid TapClsid = new Guid("7B0E6C0A-52C4-4C7E-9A53-1D1E1D6A11DE");
        const string TapVersion = "v3";
        const string Prefix = "Local\\IdleHide_" + TapVersion + "_";
        const int ErrorNotFound = unchecked((int)0x80070490);
        const int MaxTriesPerExplorer = 5;

        static MemoryMappedFile map;
        static MemoryMappedViewAccessor view;
        static EventWaitHandle changed;
        static int background, icons;
        static bool forSafety;          // only loaded to bring things back if we are ended; see Rescue in the DLL

        static uint explorerPid;        // explorer process the fields below are about
        static int tries;
        static uint lastTryTick;
        static int quickRestarts;       // explorer died soon after we attached
        static volatile bool attaching;
        static volatile int lastResult;

        public static string Status { get; private set; }

        // What is hidden right now, for the DLL to show again if we and the guard are both ended.
        public static void SetHidden(bool taskbars, bool desktopIcons)
        {
            if (view != null) view.Write(12, (taskbars ? 1 : 0) | (desktopIcons ? 2 : 0));
        }

        public static void Set(int backgroundTransparency, int iconTransparency, bool hidesShell)
        {
            forSafety = hidesShell;
            background = backgroundTransparency;
            icons = iconTransparency;
            if (view == null)
            {
                map = MemoryMappedFile.CreateOrOpen(Prefix + "TaskbarState", 16);
                view = map.CreateViewAccessor(0, 16);
                changed = new EventWaitHandle(false, EventResetMode.AutoReset, Prefix + "TaskbarChanged");
            }
            view.Write(4, background);
            view.Write(8, icons);
            view.Write(0, System.Diagnostics.Process.GetCurrentProcess().Id);
            changed.Set();
            EnsureAttached();
        }

        // Called every second too, so a restarted explorer gets picked up again.
        public static void EnsureAttached()
        {
            if (background == 0 && icons == 0)
            {
                Status = "";
                if (!forSafety) return; // nothing to do: stay out of explorer
            }
            if (attaching) return;

            uint pid;
            var tray = Native.FindWindow("Shell_TrayWnd", null);
            if (tray == IntPtr.Zero || Native.GetWindowThreadProcessId(tray, out pid) == 0) return;

            uint now = Native.GetTickCount();
            if (pid != explorerPid)
            {
                if (tries > 0 && now - lastTryTick < 60000) quickRestarts++;
                explorerPid = pid;
                tries = 0;
            }
            EventWaitHandle ready;
            if (EventWaitHandle.TryOpenExisting(Prefix + "TapReady_" + pid, out ready))
            {
                ready.Dispose();
                Status = "";
                return;
            }
            bool visible = background != 0 || icons != 0; // else a failure is nothing to bother the user with
            if (quickRestarts >= 2) { if (visible) Status = "Turned off: Explorer kept restarting."; return; }
            if (tries > 0 && now - lastTryTick < 5000) return;
            if (tries >= MaxTriesPerExplorer)
            {
                if (visible) Status = "Couldn't change the taskbar (error 0x" + lastResult.ToString("X8") + ").";
                return;
            }
            string dll = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "IdleHideTap." + TapVersion + ".dll");
            if (!File.Exists(dll)) { if (visible) Status = Path.GetFileName(dll) + " is missing from the IdleHide folder."; return; }

            tries++;
            lastTryTick = now;
            attaching = true;
            ThreadPool.QueueUserWorkItem(_ =>
            {
                try
                {
                    int hr = ErrorNotFound;
                    // The endpoint number has to be a free one; "not found" means try the next.
                    for (int i = 1; i <= 100 && hr == ErrorNotFound; i++)
                        hr = Native.InitializeXamlDiagnosticsEx("VisualDiagConnection" + i, pid, "", dll, TapClsid, "");
                    lastResult = hr;
                }
                catch (Exception ex) { lastResult = Marshal.GetHRForException(ex); }
                finally { attaching = false; }
            });
        }

        // Back to the normal taskbar (on exit).
        public static void Reset()
        {
            if (view == null) return;
            view.Write(4, 0);
            view.Write(8, 0);
            changed.Set();
        }
    }

    // ---------------------------------------------------------------- liquid glass
    // Runs IdleHideGlass.exe while the glass is on and passes it the options through shared memory.
    // The order of the values and the Local\ names must match src-glass\IdleHideGlass.cpp.
    static class GlassLook
    {
        public const int Refraction = 0, BevelDepth = 1, BevelWidth = 2, Frost = 3, Fringe = 4, Tint = 5, TintColor = 6,
            Rounding = 7, Gap = 8, Shine = 9, Ripple = 10, Count = 11;

        // Names in settings.ini, in the order above.
        public static readonly string[] Keys = { "glassrefraction", "glassbeveldepth", "glassbevelwidth", "glassfrost", "glassfringe",
            "glasstint", "glasstintcolor", "glassrounding", "glassgap", "glassshine", "glassripple" };

        public class Preset
        {
            public string Name;
            public int[] Values;
            public bool Shape;  // also sets the tint, rounding and gap
        }

        // liquidGL's own presets, converted to 0-100. They leave the tint, rounding, gap and ripple alone.
        // "Pill" is our own: a clearer, floating bar.
        public static readonly Preset[] Presets = {
            new Preset { Name = "Default", Values = new[] { 0, 26, 42, 25, 0, 0, 0x008080, 0, 0, 1, 0 } },
            new Preset { Name = "Alien",   Values = new[] { 73, 100, 31, 25, 0, 0, 0x008080, 0, 0, 0, 0 } },
            new Preset { Name = "Pulse",   Values = new[] { 30, 0, 55, 0, 0, 0, 0x008080, 0, 0, 0, 0 } },
            new Preset { Name = "Frost",   Values = new[] { 0, 18, 24, 11, 0, 0, 0x008080, 0, 0, 1, 0 } },
            new Preset { Name = "Edge",    Values = new[] { 47, 68, 15, 25, 0, 0, 0x008080, 0, 0, 0, 0 } },
            new Preset { Name = "Pill",    Values = new[] { 20, 20, 80, 4, 40, 0, 0x008080, 100, 40, 1, 0 }, Shape = true },
        };

        static MemoryMappedFile map;
        static MemoryMappedViewAccessor view;
        static EventWaitHandle changed;
        static System.Diagnostics.Process process;
        static bool on;
        static uint startedAt;
        static int failures;

        public static string Status { get; private set; }

        // True while the renderer is up, so the taskbar's own background can be taken away.
        public static bool Showing { get { return on && process != null; } }

        public static void Set(bool enabled, int[] values)
        {
            if (view == null)
            {
                if (!enabled) return;
                map = MemoryMappedFile.CreateOrOpen("Local\\IdleHide_GlassState", 8 + 4 * Count);
                view = map.CreateViewAccessor(0, 8 + 4 * Count);
                changed = new EventWaitHandle(false, EventResetMode.AutoReset, "Local\\IdleHide_GlassChanged");
            }
            if (enabled && !on) failures = 0;
            on = enabled;
            view.Write(0, System.Diagnostics.Process.GetCurrentProcess().Id);
            view.Write(4, enabled ? 1 : 0);
            view.WriteArray(8, values, 0, Count);
            changed.Set();
            if (!enabled) { Forget(); Status = ""; }
            KeepRunning();
        }

        static void Forget()
        {
            if (process != null) process.Dispose();
            process = null;
        }

        // Called every second too: starts the renderer again if it stopped (after a display driver reset, say).
        public static void KeepRunning()
        {
            if (!on) return;
            uint now = Native.GetTickCount();
            if (process != null)
            {
                if (!process.HasExited)
                {
                    if (now - startedAt > 30000) failures = 0;
                    return;
                }
                Status = "The glass stopped working (code 0x" + process.ExitCode.ToString("X") + ").";
                failures++;
                Forget();
            }
            if (failures >= 4) return;  // Status says why; turning the glass off and on tries again
            string exe = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "IdleHideGlass.exe");
            if (!File.Exists(exe)) { Status = "IdleHideGlass.exe is missing from the IdleHide folder."; return; }
            try
            {
                process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(exe) { UseShellExecute = false });
                startedAt = now;
                Status = "";
            }
            catch (Exception ex) { failures++; Status = "Couldn't start the glass: " + ex.Message; }
        }
    }

    // ---------------------------------------------------------------- notifications while hidden
    // Windows' own banners are kept away by turning on Do Not Disturb, so everything still arrives in the
    // notification centre. For our own pop-ups we read what arrives there. Do Not Disturb has no official
    // API; this COM interface is what the Settings app uses.
    static class Notifications
    {
        public const int Standard = 0, None = 1, Own = 2;

        public class Note
        {
            public string App = "Notification", AppId, Title = "", Body = "";
            public Bitmap Icon;    // the app's
            public Bitmap Picture; // the notification's own, such as who sent a message; often null
        }

        [ComImport, Guid("F53321FA-34F8-4B7F-B9A3-361877CB94CF")] class QuietHoursCom { }

        [ComImport, Guid("6BFF4732-81EC-4FFB-AE67-B6C1BC29631F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IQuietHours
        {
            [PreserveSig] int GetProfile([MarshalAs(UnmanagedType.LPWStr)] out string id);
            [PreserveSig] int SetProfile([MarshalAs(UnmanagedType.LPWStr)] string id);
        }

        const string Off = "Microsoft.QuietHoursProfile.Unrestricted";
        const string On = "Microsoft.QuietHoursProfile.AlarmsOnly"; // the strictest one
        const int MaxWaiting = 5;

        // Exists while Do Not Disturb is on because of us, in case we never get to turn it off.
        static string Marker { get { return Path.Combine(Settings.Dir, "do-not-disturb-is-ours"); } }

        static bool active;          // we turned on Do Not Disturb
        static DateTimeOffset since; // only show what arrived after this
        static volatile int session; // tells a late worker that its results are no longer wanted
        static volatile bool reading;
        static System.Windows.Forms.Timer poll;
        static readonly HashSet<string> seen = new HashSet<string>();
        static readonly List<Note> waiting = new List<Note>(); // also the lock for both
        static NotePopup popup;

        public static string Status { get; private set; }

        static string Profile
        {
            get
            {
                string id;
                var quiet = (IQuietHours)new QuietHoursCom();
                try { Marshal.ThrowExceptionForHR(quiet.GetProfile(out id)); return id; }
                finally { Marshal.ReleaseComObject(quiet); }
            }
            set
            {
                var quiet = (IQuietHours)new QuietHoursCom();
                try { Marshal.ThrowExceptionForHR(quiet.SetProfile(value)); }
                finally { Marshal.ReleaseComObject(quiet); }
            }
        }

        public static bool IsOff { get { try { return Profile == Off; } catch { return false; } } }

        // Undoes our Do Not Disturb if it is still on. The caller may know it is ours; otherwise the marker tells.
        public static void Recover(bool isOurs)
        {
            if (isOurs || File.Exists(Marker)) TurnOff();
        }

        static void TurnOff()
        {
            // On a thread of its own, because COM refuses calls while Windows is announcing a shutdown to us.
            var t = new Thread(() =>
            {
                try
                {
                    if (Profile == On) Profile = Off;
                    if (File.Exists(Marker)) File.Delete(Marker);
                }
                catch { } // the marker stays, so the next start tries again
            });
            t.SetApartmentState(ApartmentState.MTA);
            t.IsBackground = true;
            t.Start();
            t.Join(3000);
        }

        // Whether Windows lets us read notifications; sets Status if not.
        public static bool CheckAccess(int mode)
        {
            Status = "";
            if (mode != Own) return true;
            try
            {
                if (UserNotificationListener.Current.GetAccessStatus() == UserNotificationListenerAccessStatus.Allowed) return true;
                var asking = UserNotificationListener.Current.RequestAccessAsync(); // may ask the user
                Status = "Windows blocks access to notifications. Allow it in Settings > Privacy & security > Notifications.";
            }
            catch (Exception ex) { Status = "Can't read notifications: " + ex.Message; }
            return false;
        }

        public static void Begin(int mode)
        {
            if (active || mode == Standard || !CheckAccess(mode)) return;
            try
            {
                if (Profile != Off) return; // the user's own Do Not Disturb: nothing would pop up anyway
                Directory.CreateDirectory(Settings.Dir);
                File.WriteAllText(Marker, "");
                active = true;
                Profile = On;
            }
            catch (Exception ex)
            {
                End();
                Status = "Couldn't turn off Windows' notifications: " + ex.Message;
                return;
            }
            if (mode != Own) return;
            since = DateTimeOffset.Now;
            if (poll == null)
            {
                poll = new System.Windows.Forms.Timer { Interval = 400 };
                poll.Tick += (s, e) => Poll();
            }
            poll.Start();
        }

        public static void End()
        {
            if (!active) return;
            active = false;
            session++;
            if (poll != null) poll.Stop();
            lock (waiting) { waiting.Clear(); seen.Clear(); } // all still in the notification centre
            TurnOff();
        }

        static void Poll()
        {
            if (popup == null)
            {
                Note next = null;
                bool more;
                lock (waiting)
                {
                    if (waiting.Count > 0) { next = waiting[0]; waiting.RemoveAt(0); }
                    more = waiting.Count > 0;
                }
                if (next != null) Show(next, more);
            }
            if (reading) return;
            reading = true;
            int mine = session;
            var from = since;
            ThreadPool.QueueUserWorkItem(_ =>
            {
                try { Read(mine, from); }
                catch { } // try again next time
                finally { reading = false; }
            });
        }

        static T Wait<T>(Windows.Foundation.IAsyncOperation<T> op)
        {
            for (int i = 0; op.Status == Windows.Foundation.AsyncStatus.Started; i++)
            {
                if (i == 300) { op.Cancel(); throw new TimeoutException(); }
                Thread.Sleep(10);
            }
            return op.GetResults();
        }

        static void Read(int mine, DateTimeOffset from)
        {
            var arrived = new List<UserNotification>(Wait(UserNotificationListener.Current.GetNotificationsAsync(NotificationKinds.Toast)));
            arrived.Sort((a, b) => a.CreationTime.CompareTo(b.CreationTime));
            foreach (var n in arrived)
            {
                if (n.CreationTime < from) continue;
                lock (waiting)
                    if (mine != session || !seen.Add(n.Id + "/" + n.CreationTime.Ticks)) continue;
                Note note;
                try { note = Describe(n); }
                catch { continue; } // withdrawn by its app in the meantime
                lock (waiting)
                {
                    if (mine != session) return;
                    if (waiting.Count == MaxWaiting) waiting.RemoveAt(0);
                    waiting.Add(note);
                }
            }
        }

        static Note Describe(UserNotification n)
        {
            var note = new Note();
            try
            {
                note.AppId = n.AppInfo.AppUserModelId;
                note.App = n.AppInfo.DisplayInfo.DisplayName;
            }
            catch { } // not every app has a name
            note.Icon = NoteArt.AppIcon(note.AppId);
            note.Picture = NoteArt.Picture(n.Id);
            var binding = n.Notification.Visual.GetBinding("ToastGeneric");
            if (binding == null) return note;
            var body = new List<string>();
            bool first = true;
            foreach (var t in binding.GetTextElements())
            {
                if (first) note.Title = t.Text; else if (t.Text.Length > 0) body.Add(t.Text);
                first = false;
            }
            note.Body = string.Join("\n", body);
            return note;
        }

        // Shows a sample, for the settings window.
        public static void Preview()
        {
            if (popup != null) popup.Close();
            Show(new Note { App = "IdleHide", Icon = MoonIcon.Render(48, true), Title = "This is a notification", Body = "While your screen is hidden, notifications look like this. Click one to open its app." }, false);
        }

        static void Show(Note note, bool more)
        {
            int seconds;
            if (!SystemParametersInfo(0x2016 /* SPI_GETMESSAGEDURATION */, 0, out seconds, 0) || seconds < 1) seconds = 5;
            popup = new NotePopup(note, more ? Math.Min(seconds, 3) : seconds);
            popup.FormClosed += (s, e) => popup = null;
            popup.Show();
            CursorCover.Raise();
            // Some apps, such as Discord, play their own sound.
            if (!Audio.IsPlaying()) PlaySound("Notification.Default", IntPtr.Zero, 0x10000 /* alias */ | 2 /* no fallback */ | 1 /* async */);
        }

        [DllImport("user32.dll")] static extern bool SystemParametersInfo(uint action, uint param, out int value, uint flags);
        [DllImport("winmm.dll", CharSet = CharSet.Unicode)] static extern bool PlaySound(string sound, IntPtr module, uint flags);
    }

    // The pictures for a notification. The API that gives us its text has neither of these for desktop apps.
    static class NoteArt
    {
        public const int Size = 48;

        [ComImport, Guid("BCC18B79-BA16-442F-80C4-8A59C30C463B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IShellItemImageFactory
        {
            [PreserveSig] int GetImage(long size, int flags, out IntPtr bitmap);
        }

        [StructLayout(LayoutKind.Sequential)]
        struct BITMAPINFOHEADER
        {
            public int Size, Width, Height;
            public short Planes, BitCount;
            public int Compression, SizeImage, XPerMeter, YPerMeter, Used, Important;
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        static extern int SHCreateItemFromParsingName(string name, IntPtr bind, ref Guid iid, [MarshalAs(UnmanagedType.Interface)] out IShellItemImageFactory item);
        [DllImport("gdi32.dll")] static extern int GetDIBits(IntPtr dc, IntPtr bitmap, uint start, uint lines, int[] bits, ref BITMAPINFOHEADER info, uint usage);
        [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr o);

        // The same icon as in the Start menu.
        public static Bitmap AppIcon(string appId)
        {
            if (string.IsNullOrEmpty(appId)) return null;
            IShellItemImageFactory item = null;
            var h = IntPtr.Zero;
            try
            {
                var iid = typeof(IShellItemImageFactory).GUID;
                if (SHCreateItemFromParsingName("shell:AppsFolder\\" + appId, IntPtr.Zero, ref iid, out item) != 0) return null;
                if (item.GetImage(Size | ((long)Size << 32), 4 /* SIIGBF_ICONONLY */, out h) != 0) return null;
                // Image.FromHbitmap would lose the transparency.
                var pixels = new int[Size * Size];
                var info = new BITMAPINFOHEADER { Size = 40, Width = Size, Height = -Size, Planes = 1, BitCount = 32 };
                using (var g = Graphics.FromHwnd(IntPtr.Zero))
                {
                    var dc = g.GetHdc();
                    GetDIBits(dc, h, 0, Size, pixels, ref info, 0);
                    g.ReleaseHdc(dc);
                }
                // Some icons come with premultiplied colours, where none can exceed the alpha, and some without.
                bool straight = Array.Exists(pixels, p => { var c = Color.FromArgb(p); return Math.Max(c.R, Math.Max(c.G, c.B)) > c.A; });
                var bmp = new Bitmap(Size, Size, straight ? System.Drawing.Imaging.PixelFormat.Format32bppArgb : System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
                var data = bmp.LockBits(new Rectangle(0, 0, Size, Size), System.Drawing.Imaging.ImageLockMode.WriteOnly, bmp.PixelFormat);
                Marshal.Copy(pixels, 0, data.Scan0, pixels.Length);
                bmp.UnlockBits(data);
                return bmp;
            }
            catch { return null; }
            finally
            {
                if (h != IntPtr.Zero) DeleteObject(h);
                if (item != null) Marshal.ReleaseComObject(item);
            }
        }

        // SQLite comes with Windows under this name.
        const string Sqlite = "winsqlite3.dll";
        [DllImport(Sqlite)] static extern int sqlite3_open_v2(byte[] path, out IntPtr db, int flags, IntPtr vfs);
        [DllImport(Sqlite)] static extern int sqlite3_busy_timeout(IntPtr db, int ms);
        [DllImport(Sqlite)] static extern int sqlite3_prepare_v2(IntPtr db, byte[] sql, int length, out IntPtr query, IntPtr tail);
        [DllImport(Sqlite)] static extern int sqlite3_step(IntPtr query);
        [DllImport(Sqlite)] static extern IntPtr sqlite3_column_blob(IntPtr query, int column);
        [DllImport(Sqlite)] static extern int sqlite3_column_bytes(IntPtr query, int column);
        [DllImport(Sqlite)] static extern int sqlite3_finalize(IntPtr query);
        [DllImport(Sqlite)] static extern int sqlite3_close(IntPtr db);

        // The XML the app sent, from Windows' own list of notifications. Undocumented, so it may stop working.
        static string Payload(uint id)
        {
            string path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Microsoft\Windows\Notifications\wpndatabase.db");
            IntPtr db, query = IntPtr.Zero;
            var utf8 = System.Text.Encoding.UTF8;
            try
            {
                if (sqlite3_open_v2(utf8.GetBytes(path + "\0"), out db, 1 /* read only */, IntPtr.Zero) != 0) { sqlite3_close(db); return null; }
                try
                {
                    sqlite3_busy_timeout(db, 500);
                    if (sqlite3_prepare_v2(db, utf8.GetBytes("SELECT Payload FROM Notification WHERE Type = 'toast' AND Id = " + id + "\0"), -1, out query, IntPtr.Zero) != 0) return null;
                    if (sqlite3_step(query) != 100 /* SQLITE_ROW */) return null;
                    var blob = sqlite3_column_blob(query, 0);
                    var bytes = new byte[sqlite3_column_bytes(query, 0)];
                    if (bytes.Length == 0) return null;
                    Marshal.Copy(blob, bytes, 0, bytes.Length);
                    return utf8.GetString(bytes);
                }
                finally { sqlite3_finalize(query); sqlite3_close(db); }
            }
            catch { return null; }
        }

        // The picture an app put in place of its logo. Only files on this PC: never fetches anything.
        public static Bitmap Picture(uint id)
        {
            try
            {
                string payload = Payload(id);
                if (payload == null) return null;
                var xml = new System.Xml.XmlDocument { XmlResolver = null };
                xml.LoadXml(payload.TrimStart('\uFEFF'));
                var image = xml.SelectSingleNode("//binding/image[@placement='appLogoOverride']") as System.Xml.XmlElement;
                if (image == null) return null;
                string path = image.GetAttribute("src");
                if (path.StartsWith("file:", StringComparison.OrdinalIgnoreCase)) path = new Uri(path).LocalPath;
                if (path.Length < 3 || !char.IsLetter(path[0]) || path[1] != ':' || !File.Exists(path)) return null;
                using (var stream = new MemoryStream(File.ReadAllBytes(path)))
                using (var full = Image.FromStream(stream))
                {
                    var bmp = new Bitmap(Size, Size);
                    using (var g = Graphics.FromImage(bmp))
                    {
                        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                        int side = Math.Min(full.Width, full.Height); // the middle, if it isn't square
                        g.DrawImage(full, new Rectangle(0, 0, Size, Size), new Rectangle((full.Width - side) / 2, (full.Height - side) / 2, side, side), GraphicsUnit.Pixel);
                    }
                    if (image.GetAttribute("hint-crop") != "circle") return bmp;
                    var round = new Bitmap(Size, Size);
                    using (bmp)
                    using (var brush = new TextureBrush(bmp))
                    using (var g = Graphics.FromImage(round))
                    {
                        g.SmoothingMode = SmoothingMode.AntiAlias;
                        g.FillEllipse(brush, 0, 0, Size - 1, Size - 1);
                    }
                    return round;
                }
            }
            catch { return null; }
        }
    }

    // One notification in the middle of the main monitor. It never takes the focus.
    class NotePopup : Form
    {
        const int W = 420, TextLeft = 76, MaxBody = 112;
        readonly Notifications.Note note;
        readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer { Interval = 100 };
        readonly Rectangle title, body;

        public NotePopup(Notifications.Note note, int seconds)
        {
            this.note = note;
            Text = note.App;
            FormBorderStyle = FormBorderStyle.None;
            AutoScaleMode = AutoScaleMode.None;
            StartPosition = FormStartPosition.Manual;
            ShowInTaskbar = false;
            DoubleBuffered = true;
            int w = W - TextLeft - 16;
            title = new Rectangle(TextLeft, 34, w, Math.Min(40, Retro.MeasureWrapped(note.Title, Retro.BigBold, w)));
            int y = title.Height > 0 ? title.Bottom + 5 : title.Top;
            body = new Rectangle(TextLeft, y, w, Math.Min(MaxBody, Retro.MeasureWrapped(note.Body, Retro.BigPlain, w)));
            int h = Math.Max(body.Bottom, 34 + NoteArt.Size) + 14;
            var screen = Screen.PrimaryScreen.Bounds;
            Bounds = new Rectangle(screen.X + (screen.Width - W) / 2, screen.Y + (screen.Height - h) / 2, W, h);

            var closeBox = new RetroButton("", true) { Bounds = new Rectangle(W - 21, 5, 16, 14) };
            closeBox.Click += (s, e) => Close();
            Controls.Add(closeBox);
            Click += (s, e) => { OpenApp(); Close(); };
            if (note.AppId != null) Cursor = Cursors.Hand;
            closeBox.Cursor = Cursors.Default;

            uint start = Native.GetTickCount();
            timer.Tick += (s, e) =>
            {
                if (Native.GetTickCount() - start < seconds * 1000) return;
                // Stays while someone points at it, but not for a mouse that was left lying there.
                if (!Shell.IsHidden && Bounds.Contains(Cursor.Position)) return;
                Close();
            };
            timer.Start();
            Disposed += (s, e) => {
                timer.Dispose();
                if (note.Icon != null) note.Icon.Dispose();
                if (note.Picture != null) note.Picture.Dispose();
            };
        }

        void OpenApp()
        {
            if (note.AppId == null) return;
            try { System.Diagnostics.Process.Start("shell:AppsFolder\\" + note.AppId); }
            catch { } // not an app that can be started
        }

        protected override bool ShowWithoutActivation { get { return true; } }

        protected override CreateParams CreateParams
        {
            get
            {
                var p = base.CreateParams;
                p.ExStyle |= 0x8 /* topmost */ | 0x80 /* not in Alt+Tab */ | 0x8000000 /* no activation */;
                return p;
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            Retro.Raised(g, ClientRectangle, false);
            using (var bar = new SolidBrush(Retro.Navy)) g.FillRectangle(bar, 3, 3, Width - 6, 18);
            Retro.Text(g, note.App, Retro.Bold, new Rectangle(note.Icon != null ? 25 : 7, 3, Width - 52, 18), Color.White, Retro.Middle | Retro.Ellipsis);
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            if (note.Icon != null) g.DrawImage(note.Icon, 5, 4, 16, 16);
            var art = new Rectangle(14, 34, NoteArt.Size, NoteArt.Size);
            if ((note.Picture ?? note.Icon) != null) g.DrawImage(note.Picture ?? note.Icon, art);
            else g.DrawIcon(SystemIcons.Information, art);
            Retro.Text(g, note.Title, Retro.BigBold, title, Color.Black, Retro.Wrap | Retro.Ellipsis);
            Retro.Text(g, note.Body, Retro.BigPlain, body, Color.Black, Retro.Wrap | Retro.Ellipsis);
        }
    }

    // ---------------------------------------------------------------- retro look
    // The Windows 95 style of Datalink Sync (its Retro.cs): same colours, fonts and bevels.
    static class Retro
    {
        public static readonly Color Face = Color.FromArgb(192, 192, 192), Shadow = Color.FromArgb(128, 128, 128),
            Teal = Color.FromArgb(0, 128, 128), Navy = Color.FromArgb(0, 0, 128);

        // "MS Sans Serif" is a bitmap font that GDI+ can't draw, so text goes through GDI.
        public static readonly IntPtr Bold = MakeFont(11, 700), Plain = MakeFont(11, 400),
            BigBold = MakeFont(16, 700), BigPlain = MakeFont(13, 400); // for notifications

        static IntPtr MakeFont(int size, int weight)
        {
            return CreateFont(-size, 0, 0, 0, weight, 0, 0, 0, 1, 0, 0, 3 /* not smoothed */, 0, "MS Sans Serif");
        }

        [DllImport("gdi32.dll", CharSet = CharSet.Unicode)]
        static extern IntPtr CreateFont(int height, int width, int escapement, int orientation, int weight, uint italic,
            uint underline, uint strike, uint charset, uint outPrecision, uint clip, uint quality, uint pitch, string face);
        [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
        [DllImport("gdi32.dll")] static extern int SetBkMode(IntPtr dc, int mode);
        [DllImport("gdi32.dll")] static extern int SetTextColor(IntPtr dc, int color);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int DrawText(IntPtr dc, string s, int n, ref Native.RECT r, uint format);

        public const uint Left = 0, Center = 1, Middle = 0x24 /* centred on one line */, Wrap = 0x10, Ellipsis = 0x8000 | 0x2000 /* only whole lines */;

        public static void Text(Graphics g, string s, IntPtr font, Rectangle r, Color color, uint format)
        {
            IntPtr dc = g.GetHdc();
            try
            {
                IntPtr old = SelectObject(dc, font);
                SetBkMode(dc, 1);
                SetTextColor(dc, ColorTranslator.ToWin32(color));
                var rect = new Native.RECT { Left = r.Left, Top = r.Top, Right = r.Right, Bottom = r.Bottom };
                DrawText(dc, s, s.Length, ref rect, format | 0x800 /* "&" is just a character */);
                SelectObject(dc, old);
            }
            finally { g.ReleaseHdc(dc); }
        }

        public static int Measure(string s, IntPtr font)
        {
            using (var g = Graphics.FromHwnd(IntPtr.Zero))
            {
                IntPtr dc = g.GetHdc(), old = SelectObject(dc, font);
                var rect = new Native.RECT();
                DrawText(dc, s, s.Length, ref rect, 0x400 /* only measure */ | 0x20 | 0x800);
                SelectObject(dc, old);
                g.ReleaseHdc(dc);
                return rect.Right;
            }
        }

        public static int MeasureWrapped(string s, IntPtr font, int width)
        {
            if (s.Length == 0) return 0;
            using (var g = Graphics.FromHwnd(IntPtr.Zero))
            {
                IntPtr dc = g.GetHdc(), old = SelectObject(dc, font);
                var rect = new Native.RECT { Right = width };
                DrawText(dc, s, s.Length, ref rect, 0x400 /* only measure */ | Wrap | 0x2000 | 0x800);
                SelectObject(dc, old);
                g.ReleaseHdc(dc);
                return rect.Bottom;
            }
        }

        static void Edge(Graphics g, Rectangle r, Pen topLeft, Pen bottomRight)
        {
            g.DrawLine(topLeft, r.Left, r.Top, r.Right - 2, r.Top);
            g.DrawLine(topLeft, r.Left, r.Top, r.Left, r.Bottom - 2);
            g.DrawLine(bottomRight, r.Right - 1, r.Top, r.Right - 1, r.Bottom - 1);
            g.DrawLine(bottomRight, r.Left, r.Bottom - 1, r.Right - 1, r.Bottom - 1);
        }

        public static void Sunken(Graphics g, Rectangle r) { Edge(g, r, Pens.Gray, Pens.White); }

        public static void Raised(Graphics g, Rectangle r, bool down)
        {
            using (var face = new SolidBrush(Face)) g.FillRectangle(face, r);
            if (down) { Edge(g, r, Pens.Black, Pens.White); Edge(g, Rectangle.Inflate(r, -1, -1), Pens.Gray, Pens.Silver); }
            else { Edge(g, r, Pens.White, Pens.Black); Edge(g, Rectangle.Inflate(r, -1, -1), Pens.Gainsboro, Pens.Gray); }
        }

        // An etched group box with its title in the top line.
        public static void Frame(Graphics g, Rectangle r, string title)
        {
            g.DrawRectangle(Pens.White, r.X + 1, r.Y + 1, r.Width - 2, r.Height - 2);
            g.DrawRectangle(Pens.Gray, r.X, r.Y, r.Width - 2, r.Height - 2);
            int w;
            using (var f = new Font("Microsoft Sans Serif", 11, FontStyle.Bold, GraphicsUnit.Pixel))
                w = TextRenderer.MeasureText(title, f, Size.Empty, TextFormatFlags.NoPadding).Width + 6;
            using (var face = new SolidBrush(Face)) g.FillRectangle(face, r.X + 7, r.Y, w, 2);
            Text(g, title, Bold, new Rectangle(r.X + 10, r.Y - 6, w, 14), Color.Black, Left);
        }
    }

    class RetroButton : Button
    {
        readonly bool closeBox;
        bool down;

        public RetroButton(string text, bool closeBox)
        {
            Text = text;
            this.closeBox = closeBox;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
            if (closeBox) { SetStyle(ControlStyles.Selectable, false); TabStop = false; AccessibleName = "Close"; }
            MouseDown += (s, e) => { down = e.Button == MouseButtons.Left; Invalidate(); };
            MouseUp += (s, e) => { down = false; Invalidate(); };
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            Retro.Raised(g, ClientRectangle, down);
            int push = down ? 1 : 0;
            if (closeBox)
            {
                for (int i = 0; i < 7; i++)
                {
                    g.FillRectangle(Brushes.Black, 4 + i + push, 3 + i + push, 2, 1);
                    g.FillRectangle(Brushes.Black, 10 - i + push, 3 + i + push, 2, 1);
                }
                return;
            }
            Retro.Text(g, Text, Retro.Bold, new Rectangle(push, push, Width, Height), Color.Black, Retro.Middle | Retro.Center);
            if (Focused) ControlPaint.DrawFocusRectangle(g, Rectangle.Inflate(ClientRectangle, -4, -4), Color.Black, Retro.Face);
        }
    }

    // A slider drawn as Datalink Sync's teal gauge, with a raised thumb to drag.
    class RetroSlider : Control
    {
        const int Thumb = 11;
        int value;
        public string Zero = "Normal", Full = "Invisible"; // shown in place of 0% and 100%
        public event EventHandler ValueChanged;

        public RetroSlider(string name, int value)
        {
            this.value = value;
            Text = name;
            AccessibleName = name + " transparency";
            AccessibleRole = AccessibleRole.Slider;
            BackColor = Retro.Face;
            TabStop = true;
            SetStyle(ControlStyles.Selectable | ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
        }

        public int Value
        {
            get { return value; }
            set
            {
                int v = Math.Max(0, Math.Min(100, value));
                if (v == this.value) return;
                this.value = v;
                Invalidate();
                AccessibilityNotifyClients(AccessibleEvents.ValueChange, -1);
                if (ValueChanged != null) ValueChanged(this, EventArgs.Empty);
            }
        }

        string Describe() { return value == 0 ? Zero : value == 100 ? Full : value + "%"; }

        int Travel { get { return Width - 2 - Thumb; } }

        void FromMouse(int x) { Value = (int)Math.Round((x - 1 - Thumb / 2) * 100.0 / Travel); }

        protected override void OnMouseDown(MouseEventArgs e) { Focus(); if (e.Button == MouseButtons.Left) FromMouse(e.X); base.OnMouseDown(e); }
        protected override void OnMouseMove(MouseEventArgs e) { if (e.Button == MouseButtons.Left) FromMouse(e.X); base.OnMouseMove(e); }
        protected override void OnMouseWheel(MouseEventArgs e) { Value += Math.Sign(e.Delta) * 2; base.OnMouseWheel(e); }
        protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
        protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }

        protected override bool IsInputKey(Keys k)
        {
            return k == Keys.Left || k == Keys.Right || k == Keys.Up || k == Keys.Down || base.IsInputKey(k);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            switch (e.KeyCode)
            {
                case Keys.Right: case Keys.Up: Value++; break;
                case Keys.Left: case Keys.Down: Value--; break;
                case Keys.PageUp: Value += 10; break;
                case Keys.PageDown: Value -= 10; break;
                case Keys.Home: Value = 0; break;
                case Keys.End: Value = 100; break;
            }
            base.OnKeyDown(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Retro.Face);
            var inside = Rectangle.Inflate(ClientRectangle, -1, -1);
            int x = (int)Math.Round(Travel * value / 100.0);
            Retro.Text(g, Describe(), Retro.Bold, inside, Color.Black, Retro.Middle | Retro.Center);
            if (x > 0)
            {
                // As on the original gauge, the text turns white where the bar covers it.
                using (var part = new Bitmap(inside.Width, inside.Height))
                {
                    using (var p = Graphics.FromImage(part))
                    {
                        p.Clear(Retro.Teal);
                        Retro.Text(p, Describe(), Retro.Bold, new Rectangle(0, 0, inside.Width, inside.Height), Color.White, Retro.Middle | Retro.Center);
                    }
                    g.DrawImage(part, new Rectangle(inside.X, inside.Y, x, inside.Height), 0, 0, x, inside.Height, GraphicsUnit.Pixel);
                }
            }
            Retro.Sunken(g, ClientRectangle);
            var thumb = new Rectangle(inside.X + x, inside.Y, Thumb, inside.Height);
            Retro.Raised(g, thumb, false);
            if (Focused) ControlPaint.DrawFocusRectangle(g, Rectangle.Inflate(thumb, -3, -3), Color.Black, Retro.Face);
        }
    }

    class RetroCheck : CheckBox
    {
        public RetroCheck(string text, bool on)
        {
            Text = text;
            Checked = on;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Retro.Face);
            int y = (Height - 13) / 2;
            g.FillRectangle(Brushes.White, 0, y, 13, 13);
            Retro.Sunken(g, new Rectangle(0, y, 13, 13));
            g.DrawLine(Pens.Black, 1, y + 1, 10, y + 1);
            g.DrawLine(Pens.Black, 1, y + 1, 1, y + 10);
            if (Checked)
                for (int i = 0; i < 7; i++) g.FillRectangle(Enabled ? Brushes.Black : Brushes.Gray, 3 + i, y + (i < 3 ? 5 + i : 9 - i), 1, 3);
            var text = new Rectangle(18, 0, Width - 18, Height);
            Retro.Text(g, Text, Retro.Bold, text, Enabled ? Color.Black : Retro.Shadow, Retro.Middle);
            if (Focused) ControlPaint.DrawFocusRectangle(g, new Rectangle(16, 1, Width - 17, Height - 2), Color.Black, Retro.Face);
        }
    }

    // A round option button.
    class RetroOption : RadioButton
    {
        static readonly string[] Dots = { // # grey, b black, w white, s silver, o where the dot goes
            "    ####    ", "  ##bbbb##  ", " #bbwwwwbbw ", " #bwwwwwwsw ", "#bwwwoowwwsw", "#bwwoooowwsw",
            "#bwwoooowwsw", "#bwwwoowwwsw", " #bwwwwwwsw ", " #sswwwwssw ", "  wwsssswww ", "    wwww    " };

        public RetroOption(string text, bool on)
        {
            Text = text;
            Checked = on;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Retro.Face);
            int top = (Height - 12) / 2;
            for (int y = 0; y < 12; y++)
                for (int x = 0; x < 12; x++)
                {
                    char c = Dots[y][x];
                    if (c == ' ') continue;
                    var brush = c == '#' ? Brushes.Gray : c == 'b' || (c == 'o' && Checked) ? Brushes.Black : c == 's' ? Brushes.Silver : Brushes.White;
                    g.FillRectangle(brush, x, top + y, 1, 1);
                }
            Retro.Text(g, Text, Retro.Bold, new Rectangle(17, 0, Width - 17, Height), Color.Black, Retro.Middle);
            if (Focused) ControlPaint.DrawFocusRectangle(g, new Rectangle(15, 1, Width - 16, Height - 2), Color.Black, Retro.Face);
        }
    }

    // A small (i) that explains something while the mouse is over it.
    class RetroInfo : Control
    {
        static readonly string[] Circle = {
            "    #####    ", "  ##     ##  ", " #         # ", " #    i    # ", "#           #", "#    ii     #", "#     i     #",
            "#     i     #", "#     i     #", " #   iii   # ", " #         # ", "  ##     ##  ", "    #####    " };
        readonly ToolTip tip = new ToolTip { OwnerDraw = true, InitialDelay = 100, ReshowDelay = 100, AutoPopDelay = 30000, UseAnimation = false, UseFading = false };

        public RetroInfo(string text)
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
            TabStop = false;
            AccessibleName = text;
            var lines = text.Split('\n');
            tip.Popup += (s, e) =>
            {
                int w = 0;
                foreach (var line in lines) w = Math.Max(w, Retro.Measure(line, Retro.Plain));
                e.ToolTipSize = new Size(w + 12, lines.Length * 14 + 8);
            };
            tip.Draw += (s, e) =>
            {
                e.Graphics.FillRectangle(Brushes.LightYellow, e.Bounds);
                e.Graphics.DrawRectangle(Pens.Black, 0, 0, e.Bounds.Width - 1, e.Bounds.Height - 1);
                for (int i = 0; i < lines.Length; i++)
                    Retro.Text(e.Graphics, lines[i], Retro.Plain, new Rectangle(6, 4 + i * 14, e.Bounds.Width, 14), Color.Black, Retro.Middle);
            };
            tip.SetToolTip(this, text);
            Disposed += (s, e) => tip.Dispose();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(Retro.Face);
            using (var navy = new SolidBrush(Retro.Navy))
                for (int y = 0; y < 13; y++)
                    for (int x = 0; x < 13; x++)
                        if (Circle[y][x] != ' ') e.Graphics.FillRectangle(navy, x, y, 1, 1);
        }
    }

    // A number box with up and down arrows.
    class RetroSpinner : Control
    {
        readonly TextBox box = new TextBox { BorderStyle = BorderStyle.None };
        readonly System.Windows.Forms.Timer repeat = new System.Windows.Forms.Timer();
        readonly int min, max;
        int value, held;
        public event EventHandler ValueChanged;

        public RetroSpinner(string name, int value, int min, int max)
        {
            this.min = min; this.max = max; this.value = value;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
            BackColor = Color.White;
            TabStop = false; // the box inside takes the focus
            box.AccessibleName = name;
            box.Text = value.ToString();
            box.MaxLength = 4;
            box.HandleCreated += (s, e) => Native.SendMessage(box.Handle, 0x30 /* WM_SETFONT */, Retro.Bold, (IntPtr)1);
            box.TextChanged += (s, e) =>
            {
                int v;
                if (int.TryParse(box.Text, out v) && v >= min && v <= max) Change(v);
            };
            box.Leave += (s, e) => box.Text = this.value.ToString();
            box.KeyDown += (s, e) =>
            {
                if (e.KeyCode != Keys.Up && e.KeyCode != Keys.Down) return;
                Value += e.KeyCode == Keys.Up ? 1 : -1;
                e.Handled = true;
            };
            box.MouseWheel += (s, e) => Value += Math.Sign(e.Delta);
            Controls.Add(box);
            repeat.Tick += (s, e) => { repeat.Interval = 60; Value += held; };
            Disposed += (s, e) => repeat.Dispose();
        }

        public int Value
        {
            get { return value; }
            set
            {
                int v = Math.Max(min, Math.Min(max, value));
                if (box.Text != v.ToString()) box.Text = v.ToString(); // calls Change
                Change(v);
            }
        }

        void Change(int v)
        {
            if (v == value) return;
            value = v;
            if (ValueChanged != null) ValueChanged(this, EventArgs.Empty);
        }

        Rectangle Arrows { get { return new Rectangle(Width - 17, 2, 15, Height - 4); } }

        protected override void OnLayout(LayoutEventArgs e) { box.SetBounds(5, 5, Width - 25, Height - 8); base.OnLayout(e); }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            box.Focus();
            if (!Arrows.Contains(e.Location)) return;
            held = e.Y < Height / 2 ? 1 : -1;
            Value += held;
            repeat.Interval = 350;
            repeat.Start();
        }

        protected override void OnMouseUp(MouseEventArgs e) { repeat.Stop(); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Color.White);
            Retro.Sunken(g, ClientRectangle);
            var b = Arrows;
            using (var face = new SolidBrush(Retro.Face)) g.FillRectangle(face, b);
            g.DrawRectangle(Pens.Black, b.X, b.Y, b.Width - 1, b.Height - 1);
            int mid = b.Y + b.Height / 2, cx = b.X + 7;
            g.DrawLine(Pens.Black, b.X + 1, mid, b.Right - 2, mid);
            for (int i = 0; i < 4; i++)
            {
                g.FillRectangle(Brushes.Black, cx - i, mid - 6 + i, 2 * i + 1, 1);
                g.FillRectangle(Brushes.Black, cx - i, mid + 6 - i, 2 * i + 1, 1);
            }
        }
    }

    // One tab's contents, or a part of one: controls, plus frames and text that are only drawn.
    class RetroPage : Panel
    {
        public readonly string Title; // null for a part, which has no border
        readonly Dictionary<string, Rectangle> frames = new Dictionary<string, Rectangle>();
        readonly List<KeyValuePair<Rectangle, string>> labels = new List<KeyValuePair<Rectangle, string>>();

        public RetroPage(string title)
        {
            Title = title;
            BackColor = Retro.Face;
            DoubleBuffered = true;
        }

        public void Frame(string text, int x, int y, int w, int h) { frames[text] = new Rectangle(x, y, w, h); Invalidate(); }
        public void Label(string text, int x, int y, int w, int h) { labels.Add(new KeyValuePair<Rectangle, string>(new Rectangle(x, y, w, h), text)); }

        public T Put<T>(T control, int x, int y, int w, int h) where T : Control
        {
            control.SetBounds(x, y, w, h);
            Controls.Add(control);
            return control;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            if (Title != null)
            {
                int r = Width - 1, b = Height - 1;
                g.DrawLine(Pens.White, 0, 0, 0, b);
                g.DrawLine(Pens.Black, r, 0, r, b); g.DrawLine(Pens.Black, 0, b, r, b);
                g.DrawLine(Pens.Gray, r - 1, 0, r - 1, b - 1); g.DrawLine(Pens.Gray, 1, b - 1, r - 1, b - 1);
            }
            foreach (var f in frames) Retro.Frame(g, f.Value, f.Key);
            foreach (var l in labels) Retro.Text(g, l.Value, Retro.Bold, l.Key, Color.Black, Retro.Middle);
        }
    }

    // The row of tabs; shows the chosen page under it.
    class RetroTabs : Control
    {
        const int TabWidth = 78;
        readonly RetroPage[] pages;
        int selected;
        public event EventHandler Chosen;
        public RetroPage Page { get { return pages[selected]; } }

        public RetroTabs(RetroPage[] pages)
        {
            this.pages = pages;
            SetStyle(ControlStyles.Selectable | ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
            TabStop = true;
            Text = AccessibleName = "Pages";
            AccessibleRole = AccessibleRole.PageTabList;
            Choose(0);
        }

        void Choose(int i)
        {
            selected = Math.Max(0, Math.Min(pages.Length - 1, i));
            pages[selected].Visible = true;
            for (int k = 0; k < pages.Length; k++) if (k != selected) pages[k].Visible = false;
            Invalidate();
            if (Chosen != null) Chosen(this, EventArgs.Empty);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            Focus();
            int i = (e.X - 2) / TabWidth;
            if (i >= 0 && i < pages.Length) Choose(i);
        }

        protected override bool IsInputKey(Keys k) { return k == Keys.Left || k == Keys.Right || base.IsInputKey(k); }
        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Left) Choose(selected - 1);
            if (e.KeyCode == Keys.Right) Choose(selected + 1);
            base.OnKeyDown(e);
        }
        protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
        protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Retro.Face);
            int bottom = Height - 1;
            g.DrawLine(Pens.White, 0, bottom, Width - 2, bottom);
            for (int i = 0; i < pages.Length; i++) if (i != selected) DrawTab(g, i, bottom);
            DrawTab(g, selected, bottom);
        }

        void DrawTab(Graphics g, int i, int bottom)
        {
            bool on = i == selected;
            // The chosen tab is a little larger and open at the bottom.
            int x = 2 + i * TabWidth - (on ? 2 : 0), y = on ? 0 : 2, r = x + TabWidth - 1 + (on ? 4 : 0), b = on ? bottom : bottom - 1;
            using (var face = new SolidBrush(Retro.Face)) g.FillRectangle(face, x, y, r - x + 1, b - y + 1);
            g.DrawLine(Pens.White, x, y + 2, x, b);
            g.FillRectangle(Brushes.White, x + 1, y + 1, 1, 1);
            g.DrawLine(Pens.White, x + 2, y, r - 2, y);
            g.FillRectangle(Brushes.Black, r - 1, y + 1, 1, 1);
            g.DrawLine(Pens.Black, r, y + 2, r, b);
            g.DrawLine(Pens.Gray, r - 1, y + 2, r - 1, b);
            var text = new Rectangle(x, y + 1, r - x, bottom - y - 1);
            Retro.Text(g, pages[i].Title, Retro.Bold, text, Color.Black, Retro.Middle | Retro.Center);
            if (on && Focused) ControlPaint.DrawFocusRectangle(g, Rectangle.Inflate(text, -5, -3), Color.Black, Retro.Face);
        }
    }

    class SettingsForm : Form
    {
        const string Title = "IdleHide";

        readonly TrayApp app;
        readonly Settings settings;
        readonly RetroPage idlePage = new RetroPage("Idle"), taskbarPage = new RetroPage("Taskbar");
        readonly RetroPage plainPart = new RetroPage(null), glassPart = new RetroPage(null); // of the taskbar page
        readonly RetroTabs tabs;
        readonly RetroButton close;
        readonly RetroCheck enabled, hideIcons, hideTaskbar, hideOverflow, hideCursor, hideWindows, restoreWindows, startup;
        readonly RetroSpinner minutes;
        readonly RetroSlider background, icons;
        readonly RetroOption plain, glass;
        readonly RetroOption[] notify = new RetroOption[3]; // by Notifications.Standard, None and Own
        readonly RetroCheck shine, ripple;
        readonly RetroSlider[] glassSliders = new RetroSlider[GlassLook.Count]; // gaps where the option is no slider
        bool loading = true;
        readonly Bitmap moon = MoonIcon.Render(16, true);
        readonly System.Windows.Forms.Timer poll = new System.Windows.Forms.Timer { Interval = 250 };
        Rectangle statusBox;
        string status = "";
        bool problem; // the status is about something that went wrong

        public SettingsForm(TrayApp app, Settings s)
        {
            this.app = app;
            settings = s;
            Text = Title;
            FormBorderStyle = FormBorderStyle.None;   // we draw our own frame and title bar
            AutoScaleMode = AutoScaleMode.None;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(380, 340);
            BackColor = Retro.Face;
            DoubleBuffered = true;
            Icon = MoonIcon.MakeIcon(32, true);

            // ---- Idle
            var p = idlePage;
            p.Frame("When to hide", 12, 16, 338, 48);
            enabled = p.Put(new RetroCheck("Hide after", s.Enabled), 24, 31, 88, 18);
            minutes = p.Put(new RetroSpinner("Minutes", s.TimeoutMinutes, 1, 1440), 116, 28, 58, 23);
            p.Label("minutes without input", 182, 31, 130, 18);
            p.Put(new RetroInfo("Never hides while:\n- sound is playing\n- the microphone or camera is in use\n- an app is fullscreen on any monitor"), 318, 33, 13, 13);
            p.Frame("What to hide", 12, 80, 338, 156);
            hideIcons = p.Put(new RetroCheck("Desktop icons", s.HideIcons), 24, 94, 200, 18);
            hideTaskbar = p.Put(new RetroCheck("Taskbar", s.HideTaskbar), 24, 116, 200, 18);
            hideOverflow = p.Put(new RetroCheck("Hidden icon menu", s.HideOverflow), 24, 138, 300, 18);
            hideCursor = p.Put(new RetroCheck("Mouse cursor", s.HideCursor), 24, 160, 300, 18);
            hideWindows = p.Put(new RetroCheck("Open windows (minimizes them all)", s.HideWindows), 24, 182, 300, 18);
            restoreWindows = p.Put(new RetroCheck("Bring them back when I return", s.RestoreWindows), 44, 204, 280, 18);
            p.Frame("Notifications while hidden", 12, 252, 338, 90);
            notify[Notifications.Standard] = p.Put(new RetroOption("Standard Windows notifications", s.Notifications == Notifications.Standard), 24, 266, 250, 18);
            notify[Notifications.Own] = p.Put(new RetroOption("IdleHide style", s.Notifications == Notifications.Own), 24, 288, 250, 18);
            notify[Notifications.None] = p.Put(new RetroOption("No notifications", s.Notifications == Notifications.None), 24, 310, 120, 18);
            p.Put(new RetroInfo("You still find them in the notification centre afterwards.\nAlarms always show."), 146, 313, 13, 13);
            p.Put(new RetroButton("Preview", false), 280, 286, 60, 21).Click += (o, e) => Notifications.Preview();
            startup = p.Put(new RetroCheck("Start with Windows", Startup.IsEnabled()), 24, 361, 160, 18);
            var hideNow = p.Put(new RetroButton("Hide now", false), 262, 358, 88, 25);
            hideNow.Click += (o, e) => app.HideSoon();

            // ---- Taskbar
            p = taskbarPage;
            p.Frame("Icons, tray and clock", 12, 16, 338, 48);
            p.Label("Transparency", 24, 31, 80, 18);
            p.Put(new RetroInfo("Invisible icons can still be clicked, but you won't see the IdleHide icon either.\nTo open this window again, press Win+R and run:\n%LocalAppData%\\Programs\\IdleHide\\IdleHide.exe"), 105, 33, 13, 13);
            icons = p.Put(new RetroSlider("Icons, tray and clock", s.TaskbarIcons), 122, 31, 218, 18);
            plain = p.Put(new RetroOption("Plain", !s.GlassOn), 24, 94, 64, 18);
            glass = p.Put(new RetroOption("Liquid glass", s.GlassOn), 122, 94, 110, 18);
            p.Put(plainPart, 14, 116, 330, 24);
            p.Put(glassPart, 14, 116, 330, 248);

            plainPart.Label("Transparency", 10, 3, 92, 18);
            background = plainPart.Put(new RetroSlider("Background", s.TaskbarBackground), 108, 3, 218, 18);

            p = glassPart;
            for (int i = 0; i < GlassLook.Presets.Length; i++)
            {
                var preset = GlassLook.Presets[i];
                p.Put(new RetroButton(preset.Name, false), 10 + i * 53, 2, 51, 23).Click += (o, e) => UsePreset(preset);
            }
            AddGlassSlider(GlassLook.BevelDepth, "Edge bend", 0);
            AddGlassSlider(GlassLook.BevelWidth, "Edge width", 1);
            AddGlassSlider(GlassLook.Refraction, "Refraction", 2);
            AddGlassSlider(GlassLook.Frost, "Frost", 3);
            AddGlassSlider(GlassLook.Fringe, "Colour fringe", 4);
            AddGlassSlider(GlassLook.Tint, "Tint", 5);
            AddGlassSlider(GlassLook.Rounding, "Round corners", 6);
            AddGlassSlider(GlassLook.Gap, "Gap around", 7);
            glassSliders[GlassLook.Tint].Width -= 62;
            shine = p.Put(new RetroCheck("Shine", s.Glass[GlassLook.Shine] != 0), 10, 227, 66, 18);
            ripple = p.Put(new RetroCheck("Ripple with mouse", s.Glass[GlassLook.Ripple] != 0), 108, 227, 138, 18);
            p.Put(new RetroButton("Colour", false), 270, glassSliders[GlassLook.Tint].Top - 1, 56, 20).Click += (o, e) => PickTint();

            // ---- around the pages
            var pages = new[] { idlePage, taskbarPage };
            tabs = new RetroTabs(pages) { Bounds = new Rectangle(9, 28, 362, 22) };
            Controls.Add(tabs);
            Controls.AddRange(pages);
            close = new RetroButton("Close", false);
            var closeBox = new RetroButton("", true) { Bounds = new Rectangle(359, 5, 16, 14) };
            close.Click += (o, e) => Close();
            closeBox.Click += (o, e) => Close();
            Controls.AddRange(new Control[] { close, closeBox });
            CancelButton = close;
            Fit();
            tabs.Chosen += (o, e) => Fit();
            glass.CheckedChanged += (o, e) => Fit();

            foreach (var check in new[] { enabled, hideIcons, hideTaskbar, hideOverflow, hideCursor, hideWindows, restoreWindows, shine, ripple })
                check.CheckedChanged += (o, e) => Apply();
            glass.CheckedChanged += (o, e) => Apply();
            foreach (var option in notify) option.CheckedChanged += (o, e) => { if (((RadioButton)o).Checked) Apply(); };
            startup.CheckedChanged += (o, e) => SetStartup();
            minutes.ValueChanged += (o, e) => Apply();
            background.ValueChanged += (o, e) => Apply();
            icons.ValueChanged += (o, e) => Apply();

            Activated += (o, e) => Invalidate();
            Deactivate += (o, e) => Invalidate();
            Shown += (o, e) => tabs.Focus();
            poll.Tick += (o, e) => ShowStatus();
            poll.Start();
            FormClosed += (o, e) => { poll.Dispose(); moon.Dispose(); };
            loading = false;
            ShowStatus();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            Retro.Raised(g, ClientRectangle, false);
            using (var bar = new SolidBrush(ActiveForm == this ? Retro.Navy : Retro.Shadow))
                g.FillRectangle(bar, 3, 3, Width - 6, 18);
            g.DrawImage(moon, 5, 4, 16, 16);
            Retro.Text(g, Text, Retro.Bold, new Rectangle(25, 3, 300, 18), Color.White, Retro.Middle);
            Retro.Sunken(g, statusBox);
            var text = new Rectangle(statusBox.X + 6, statusBox.Y + 1, statusBox.Width - 8, statusBox.Height - 2);
            if (problem) Retro.Text(g, status, Retro.Plain, text, Color.Black, Retro.Wrap); // up to two lines
            else Retro.Text(g, status, Retro.Bold, text, Color.Black, Retro.Middle);
        }

        // Shows the options of the chosen background, and makes the window as tall as the page needs.
        void Fit()
        {
            bool tall = glass.Checked && tabs.Page == taskbarPage;
            SuspendLayout();
            glassPart.Visible = glass.Checked;
            plainPart.Visible = !glass.Checked;
            taskbarPage.Frame("Background", 12, 80, 338, glass.Checked ? 288 : 64);
            int height = tall ? 380 : tabs.Page == taskbarPage ? 245 : 395, y = 50 + height + 8;
            idlePage.Bounds = taskbarPage.Bounds = new Rectangle(9, 50, 362, height);
            statusBox = new Rectangle(9, y, 276, 28);
            close.Bounds = new Rectangle(295, y + 1, 76, 26);
            ClientSize = new Size(380, y + 28 + 9);
            ResumeLayout();
            var screen = Screen.FromControl(this).WorkingArea;
            if (Visible && Bottom > screen.Bottom) Top = Math.Max(screen.Top, screen.Bottom - Height);
            Invalidate();
        }

        // Lets the title bar drag the window.
        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0xA3 /* WM_NCLBUTTONDBLCLK */) return; // no maximizing
            base.WndProc(ref m);
            if (m.Msg == 0x84 /* WM_NCHITTEST */ && (int)m.Result == 1 /* HTCLIENT */)
            {
                var pt = PointToClient(new Point(unchecked((int)m.LParam.ToInt64())));
                if (pt.Y >= 0 && pt.Y < 21) m.Result = (IntPtr)2; // HTCAPTION
            }
        }

        void AddGlassSlider(int option, string name, int row)
        {
            int y = 33 + row * 24;
            glassPart.Label(name, 10, y, 92, 18);
            var slider = new RetroSlider(name, settings.Glass[option]) { Zero = "Off", Full = "100%" };
            slider.ValueChanged += (o, e) => Apply();
            glassSliders[option] = glassPart.Put(slider, 108, y, 218, 18);
        }

        void UsePreset(GlassLook.Preset preset)
        {
            loading = true;
            for (int i = 0; i < GlassLook.Count; i++)
                if (glassSliders[i] != null && (i <= GlassLook.Fringe || preset.Shape)) glassSliders[i].Value = preset.Values[i];
            shine.Checked = preset.Values[GlassLook.Shine] != 0;
            loading = false;
            Apply();
        }

        void PickTint()
        {
            using (var d = new ColorDialog { FullOpen = true, Color = Color.FromArgb(255, Color.FromArgb(settings.Glass[GlassLook.TintColor])) })
            {
                if (d.ShowDialog(this) != DialogResult.OK) return;
                settings.Glass[GlassLook.TintColor] = d.Color.ToArgb() & 0xFFFFFF;
                if (glassSliders[GlassLook.Tint].Value == 0) glassSliders[GlassLook.Tint].Value = 40; // or nothing would show
                Apply();
            }
        }

        void SetStartup()
        {
            if (loading) return;
            try { Startup.Set(startup.Checked); }
            catch (Exception ex)
            {
                MessageBox.Show(this, "Couldn't change the startup setting:\n" + ex.Message, Title);
                loading = true; startup.Checked = Startup.IsEnabled(); loading = false;
            }
        }

        void Apply()
        {
            if (loading) return;
            settings.TimeoutMinutes = minutes.Value;
            settings.HideIcons = hideIcons.Checked;
            settings.HideTaskbar = hideTaskbar.Checked;
            settings.HideOverflow = hideOverflow.Checked;
            settings.HideCursor = hideCursor.Checked;
            settings.HideWindows = hideWindows.Checked;
            int mode = Array.FindIndex(notify, o => o.Checked);
            if (mode != settings.Notifications) Notifications.CheckAccess(mode);
            settings.Notifications = mode;
            settings.RestoreWindows = restoreWindows.Checked;
            settings.TaskbarBackground = background.Value;
            settings.TaskbarIcons = icons.Value;
            settings.GlassOn = glass.Checked;
            for (int i = 0; i < GlassLook.Count; i++)
                if (glassSliders[i] != null) settings.Glass[i] = glassSliders[i].Value;
            settings.Glass[GlassLook.Shine] = shine.Checked ? 1 : 0;
            settings.Glass[GlassLook.Ripple] = ripple.Checked ? 1 : 0;
            if (settings.Enabled != enabled.Checked) app.SetEnabled(enabled.Checked); // saves too
            else settings.Save();
            TrayApp.ApplyTaskbar(settings);
            ShowStatus();
        }

        void ShowStatus()
        {
            // The tray menu can change this one as well.
            if (enabled.Checked != settings.Enabled) { loading = true; enabled.Checked = settings.Enabled; loading = false; }
            restoreWindows.Enabled = hideWindows.Checked;

            string text = TaskbarLook.Status;
            if (string.IsNullOrEmpty(text)) text = GlassLook.Status;
            if (string.IsNullOrEmpty(text)) text = Notifications.Status;
            if (string.IsNullOrEmpty(text)) text = Shell.Problem;
            bool bad = !string.IsNullOrEmpty(text);
            if (!bad) text = app.Status;
            if (text == status && bad == problem) return;
            status = text;
            problem = bad;
            Invalidate(statusBox);
        }
    }

    // ---------------------------------------------------------------- icon
    // Windows 95 style pixel art to match the window: a small teal desktop at night, with a
    // yellow moon and a grey taskbar. No smoothing; big sizes are the 32 px drawing enlarged.
    // Drawn all in greys when IdleHide is disabled.
    static class MoonIcon
    {
        static bool InCircle(double x, double y, double cx, double cy, double r)
        {
            return (x - cx) * (x - cx) + (y - cy) * (y - cy) <= r * r;
        }

        static bool InMoon(double x, double y)
        {
            return InCircle(x, y, 0.45, 0.52, 0.42) && !InCircle(x, y, 0.70, 0.36, 0.36);
        }

        static Color Pixel(int x, int y, int n, bool on)
        {
            int last = n - 1;
            bool edgeX = x == 0 || x == last, edgeY = y == 0 || y == last;
            if (edgeX && edgeY) return Color.Transparent;
            if (edgeX || edgeY) return Color.Black;

            int bar = Math.Max(3, (int)Math.Round(n * 0.22)); // taskbar height
            int top = last - bar;
            if (y >= top)
            {
                if (y == top) return Color.White;
                int bw = (int)Math.Round(n * 0.28), pad = n >= 24 ? 1 : 0;
                if (x >= 2 && x < 2 + bw && y > top + pad && y < last - pad) return on ? Retro.Navy : Retro.Shadow;
                return Retro.Face;
            }

            // The moon sits in a centred square above the taskbar.
            double side = top - 1, left = (n - side) / 2;
            double mx = (x + 0.5 - left) / side, my = (y + 0.5 - 1) / side, step = 1 / side;
            if (InMoon(mx, my))
            {
                bool shade = n >= 24 && !InMoon(mx + step * 0.5, my + step * 1.2);
                if (on) return shade ? Color.Olive : Color.Yellow;
                return shade ? Retro.Shadow : Color.White;
            }
            // A small star in the moon's opening.
            int sx = (int)Math.Round(left + side * 0.74), sy = 1 + (int)Math.Round(side * 0.30);
            if (n >= 24 ? Math.Abs(x - sx) + Math.Abs(y - sy) <= 1 : x == sx && y == sy) return Color.White;
            return on ? Retro.Teal : Color.FromArgb(96, 96, 96);
        }

        public static Bitmap Render(int size, bool on)
        {
            int n = size >= 64 && size % 32 == 0 ? 32 : size, scale = size / n;
            var bmp = new Bitmap(size, size, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            for (int y = 0; y < size; y++)
                for (int x = 0; x < size; x++)
                    bmp.SetPixel(x, y, Pixel(x / scale, y / scale, n, on));
            return bmp;
        }

        public static Icon MakeIcon(int size, bool on)
        {
            using (var bmp = Render(size, on))
            {
                var h = bmp.GetHicon();
                var icon = (Icon)Icon.FromHandle(h).Clone();
                Native.DestroyIcon(h);
                return icon;
            }
        }

        // Multi-size .ico with PNG-compressed images (Vista+ format).
        public static void WriteIco(string path, bool on)
        {
            int[] sizes = { 16, 20, 24, 32, 40, 48, 64, 128, 256 };
            var pngs = new List<byte[]>();
            foreach (var s in sizes)
                using (var bmp = Render(s, on))
                using (var ms = new MemoryStream()) { bmp.Save(ms, System.Drawing.Imaging.ImageFormat.Png); pngs.Add(ms.ToArray()); }
            using (var w = new BinaryWriter(File.Create(path)))
            {
                w.Write((ushort)0); w.Write((ushort)1); w.Write((ushort)sizes.Length);
                int offset = 6 + 16 * sizes.Length;
                for (int i = 0; i < sizes.Length; i++)
                {
                    w.Write((byte)(sizes[i] >= 256 ? 0 : sizes[i])); w.Write((byte)(sizes[i] >= 256 ? 0 : sizes[i]));
                    w.Write((byte)0); w.Write((byte)0); w.Write((ushort)1); w.Write((ushort)32);
                    w.Write((uint)pngs[i].Length); w.Write((uint)offset);
                    offset += pngs[i].Length;
                }
                foreach (var p in pngs) w.Write(p);
            }
        }
    }

    // ---------------------------------------------------------------- tray app
    class TrayApp : ApplicationContext
    {
        public const string ShowEventName = "Local\\IdleHide_ShowTaskbarWindow";
        readonly EventWaitHandle showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName);
        // Set by the installer, so that we put everything back before we go.
        public const string ExitEventName = "Local\\IdleHide_Exit";
        readonly EventWaitHandle exitEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ExitEventName);
        SettingsForm settingsForm;

        readonly Settings settings = Settings.Load();
        readonly NotifyIcon tray = new NotifyIcon();
        readonly System.Windows.Forms.Timer slow = new System.Windows.Forms.Timer { Interval = 1000 };
        readonly System.Windows.Forms.Timer fast = new System.Windows.Forms.Timer { Interval = 100 };

        ToolStripMenuItem statusItem, enabledItem;
        Icon iconOn, iconOff;

        uint lastActivityTick = Native.GetTickCount(); // last input OR media activity
        uint inputAtHide;
        volatile bool restoreSoon; // the PC was locked, put to sleep or the like
        uint hideNowAt; // tick when a "Hide now" should fire (0 = none)
        string lastBlocker = "";

        public TrayApp()
        {
            int traySize = Math.Max(16, SystemInformation.SmallIconSize.Width);
            iconOn = MoonIcon.MakeIcon(traySize, true);
            iconOff = MoonIcon.MakeIcon(traySize, false);

            var menu = new ContextMenuStrip();
            statusItem = new ToolStripMenuItem("Status") { Enabled = false };
            enabledItem = new ToolStripMenuItem("Hide when idle", null, (s, e) => SetEnabled(!settings.Enabled));
            var open = new ToolStripMenuItem("Settings...", null, (s, e) => ShowSettings());
            open.Font = new Font(open.Font, FontStyle.Bold); // what a double-click does
            menu.Items.Add(statusItem);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(open);
            menu.Items.Add(enabledItem);
            menu.Items.Add(new ToolStripMenuItem("Hide now (in 3 s)", null, (s, e) => HideSoon()));
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(new ToolStripMenuItem("Exit", null, (s, e) => ExitApp()));
            menu.Opening += (s, e) => UpdateTooltip();

            tray.ContextMenuStrip = menu;
            tray.DoubleClick += (s, e) => ShowSettings();
            UpdateTooltip();
            tray.Visible = true;

            HiddenState.Recover();
            Notifications.CheckAccess(settings.Notifications);
            ApplyTaskbar(settings);

            slow.Tick += SlowTick;
            fast.Tick += FastTick;
            slow.Start();
            fast.Start();

            // Ending may still be cancelled, and other apps may ask about unsaved work, so bring everything back.
            SystemEvents.SessionEnding += (s, e) => Shell.Show();
            SystemEvents.SessionEnded += (s, e) => exitEvent.Set(); // also how installers ask us to close
            SystemEvents.SessionSwitch += (s, e) => restoreSoon = true;
            SystemEvents.PowerModeChanged += (s, e) => { if (e.Mode != PowerModes.StatusChange) restoreSoon = true; };
            AppDomain.CurrentDomain.ProcessExit += (s, e) => Shell.Show();
            AppDomain.CurrentDomain.UnhandledException += (s, e) => Shell.Show();
            Application.ThreadException += (s, e) => Shell.Show();
        }

        // Fast loop: restore instantly on any input; fire "Hide now".
        void FastTick(object sender, EventArgs e)
        {
            if (exitEvent.WaitOne(0)) { ExitApp(); return; }
            if (showEvent.WaitOne(0)) ShowSettings();
            if (Shell.IsHidden)
            {
                if (Native.LastInputTick() != inputAtHide || restoreSoon || !Native.OnOurDesktop()) Restore();
                return;
            }
            restoreSoon = false;
            if (hideNowAt != 0 && unchecked((int)(Native.GetTickCount() - hideNowAt)) >= 0)
            {
                hideNowAt = 0;
                DoHide();
            }
        }

        // Slow loop: figure out true idle time.
        void SlowTick(object sender, EventArgs e)
        {
            bool glassWasShowing = GlassLook.Showing;
            GlassLook.KeepRunning();
            if (GlassLook.Showing != glassWasShowing) ApplyTaskbar(settings);
            TaskbarLook.EnsureAttached();
            if (Shell.IsHidden && !Shell.Guarded(inputAtHide)) Restore();
            if (Shell.IsHidden || !settings.Enabled) { UpdateTooltip(); return; }

            uint now = Native.GetTickCount();
            uint lastInput = Native.LastInputTick();
            if (unchecked((int)(lastInput - lastActivityTick)) > 0) lastActivityTick = lastInput;

            string blocker = Blocker();
            lastBlocker = blocker;
            if (blocker != null) lastActivityTick = now;

            uint idleMs = now - lastActivityTick;
            if (idleMs >= (uint)settings.TimeoutMinutes * 60000u) DoHide();
            UpdateTooltip();
        }

        static string Blocker()
        {
            if (!Native.OnOurDesktop()) return "screen locked";
            if (Capture.InUse()) return "mic/camera in use";
            if (Audio.IsPlaying()) return "audio playing";
            if (AppWindows.AnyFullscreen()) return "fullscreen app";
            return null;
        }

        bool NothingToHide { get { return !settings.HideIcons && !settings.HideTaskbar && !settings.HideOverflow && !settings.HideCursor && !settings.HideWindows
            && settings.Notifications == Notifications.Standard; } }

        public void HideSoon() { hideNowAt = Native.GetTickCount() + 3000; }

        void DoHide()
        {
            if (NothingToHide || !Native.OnOurDesktop()) return;
            inputAtHide = Native.LastInputTick();
            restoreSoon = false;
            if (!Shell.Hide(settings, inputAtHide)) lastActivityTick = Native.GetTickCount(); // try again later
            UpdateTooltip();
        }

        void Restore()
        {
            Shell.Show();
            lastActivityTick = Native.GetTickCount();
            UpdateTooltip();
        }

        public void SetEnabled(bool on)
        {
            settings.Enabled = on;
            settings.Save();
            if (!on && Shell.IsHidden) Restore();
            lastActivityTick = Native.GetTickCount();
            UpdateTooltip();
        }

        // The glass lies under the taskbar, so the taskbar's own background has to go while it shows.
        public static void ApplyTaskbar(Settings s)
        {
            GlassLook.Set(s.GlassOn, s.Glass);
            TaskbarLook.Set(GlassLook.Showing ? 100 : s.TaskbarBackground, s.TaskbarIcons, s.HideTaskbar || s.HideIcons);
        }

        void ShowSettings()
        {
            if (settingsForm == null)
            {
                settingsForm = new SettingsForm(this, settings);
                settingsForm.FormClosed += (s, e) => { settingsForm = null; };
                settingsForm.Show();
            }
            if (settingsForm.WindowState == FormWindowState.Minimized) settingsForm.WindowState = FormWindowState.Normal;
            settingsForm.Activate();
        }

        public string Status
        {
            get
            {
                if (Shell.IsHidden) return "Hidden (move mouse to restore)";
                if (hideNowAt != 0)
                    return "Hiding in " + Math.Max(1, (unchecked((int)(hideNowAt - Native.GetTickCount())) + 999) / 1000) + "...";
                if (!settings.Enabled) return "Idle hiding is off";
                if (NothingToHide) return "Nothing chosen to hide";
                if (!string.IsNullOrEmpty(lastBlocker)) return "Not idle: " + lastBlocker;
                uint idle = Native.GetTickCount() - lastActivityTick;
                long left = Math.Max(0, (long)settings.TimeoutMinutes * 60000 - idle) / 1000;
                return string.Format("Hiding in {0}:{1:00}", left / 60, left % 60);
            }
        }

        void UpdateTooltip()
        {
            string status = Status;
            statusItem.Text = status;
            enabledItem.Checked = settings.Enabled;
            tray.Icon = settings.Enabled ? iconOn : iconOff;
            var tip = "IdleHide - " + status;
            tray.Text = tip.Length > 63 ? tip.Substring(0, 63) : tip;
        }

        void ExitApp()
        {
            slow.Stop(); fast.Stop();
            Shell.Show();
            GlassLook.Set(false, settings.Glass);
            TaskbarLook.Reset();
            tray.Visible = false;
            tray.Dispose();
            ExitThread();
        }
    }
}
