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
// Ui.cs is how its windows look: the styles, the colours and the controls.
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
[assembly: AssemblyVersion("1.3.1.0")]
[assembly: AssemblyFileVersion("1.3.1.0")]
[assembly: AssemblyInformationalVersion("1.3.1")]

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

            // For scripts: IdleHide.exe --wake brings the screen back, and does nothing if IdleHide isn't running.
            if (args.Length == 1 && args[0] == "--wake")
            {
                try { using (var ev = EventWaitHandle.OpenExisting(TrayApp.WakeEventName)) ev.Set(); } catch { }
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
        // How IdleHide's own windows look; see Ui.
        public bool ModernStyle = false;
        public int Mode = Ui.Light;
        public int WindowColor = Ui.Default, AccentColor = Ui.Default; // else 0xRRGGBB
        public bool WakeForDisplay = false;            // when an app asks Windows to keep the display on
        public bool WakeForApps = false;               // when one of these starts
        public string[] WakeApps = new string[0];      // process names
        public int[] ShapeBefore = null;               // tint, rounding and gap from before a preset that sets them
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
                    else if (k == "wakefordisplay") s.WakeForDisplay = v == "1";
                    else if (k == "wakeforapps") s.WakeForApps = v == "1";
                    else if (k == "wakeapps") s.WakeApps = v.Split(new[] { '|' }, StringSplitOptions.RemoveEmptyEntries);
                    else if (k == "glassshapebefore")
                    {
                        var parts = v.Split(',');
                        var shape = new int[GlassLook.Shape.Length];
                        bool good = parts.Length == shape.Length;
                        for (int j = 0; good && j < shape.Length; j++) good = int.TryParse(parts[j], out shape[j]) && shape[j] >= 0 && shape[j] <= 100;
                        if (good) s.ShapeBefore = shape;
                    }
                    else if (k == "modernstyle") s.ModernStyle = v == "1";
                    else if (k == "mode" && int.TryParse(v, out n) && n >= 0 && n <= 2) s.Mode = n;
                    else if (k == "windowcolor" && int.TryParse(v, out n) && n >= -1 && n <= 0xFFFFFF) s.WindowColor = n;
                    else if (k == "accentcolor" && int.TryParse(v, out n) && n >= -1 && n <= 0xFFFFFF) s.AccentColor = n;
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
                    "glass=" + (GlassOn ? "1" : "0"),
                    "modernstyle=" + (ModernStyle ? "1" : "0"),
                    "mode=" + Mode,
                    "windowcolor=" + WindowColor,
                    "accentcolor=" + AccentColor
                };
                lines.Add("wakefordisplay=" + (WakeForDisplay ? "1" : "0"));
                lines.Add("wakeforapps=" + (WakeForApps ? "1" : "0"));
                lines.Add("wakeapps=" + string.Join("|", WakeApps));
                if (ShapeBefore != null) lines.Add("glassshapebefore=" + string.Join(",", ShapeBefore));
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

        // Waits until Explorer has hidden the window, but not for long, so that a hanging Explorer can't make us hang.
        // Returns false if it didn't answer in time.
        static bool HideAndWait(IntPtr h, int ms)
        {
            return System.Threading.Tasks.Task.Run(() => Native.ShowWindow(h, Native.SW_HIDE)).Wait(ms);
        }

        // Hiding the main taskbar makes Explorer show the ones on the other monitors again, so they are hidden
        // only after it is done with the main one.
        static void HideTaskbars(List<IntPtr> bars)
        {
            bool answers = true;
            foreach (var h in bars)
            {
                if (answers) answers = HideAndWait(h, 1000);
                else Native.ShowWindowAsync(h, Native.SW_HIDE);
            }
        }

        // Asked once a second while hidden: Explorer can show taskbars again, for example when it restarts or a
        // monitor is connected.
        public static void KeepHidden()
        {
            if (!IsHidden || !state.Taskbars) return;
            foreach (var h in Taskbars())
                if (Native.IsWindowVisible(h)) Native.ShowWindowAsync(h, Native.SW_HIDE);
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
                HideTaskbars(bars); // the main taskbar comes first in the list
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

        // The programs that have a window, minimized or not, by process name.
        public static List<string> Names()
        {
            string[] system = { "IdleHide", "explorer", "ApplicationFrameHost", "TextInputHost", "SystemSettings", "ShellExperienceHost", "StartMenuExperienceHost", "SearchHost" };
            var names = new List<string>();
            foreach (var p in System.Diagnostics.Process.GetProcesses())
                using (p)
                    try { if (p.MainWindowHandle != IntPtr.Zero && p.MainWindowTitle != "" && Array.IndexOf(system, p.ProcessName) < 0) names.Add(p.ProcessName); }
                    catch { } // just ended
            return names;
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

        // What only a preset with Shape sets.
        public static readonly int[] Shape = { Tint, Rounding, Gap };

        // liquidGL's own presets, converted to 0-100. They leave the tint, rounding, gap and ripple alone, or put them
        // back to what they were before "Pill".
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
            popup.FormClosed += (s, e) => { popup = null; TrayApp.Tidy = true; };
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
        const int W = 420, MaxBody = 112;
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
            if (note.Icon == null) note.Icon = SystemIcons.Information.ToBitmap();
            int left = note.Picture != null ? 76 : 14, w = W - left - 16;
            title = new Rectangle(left, 34, w, Math.Min(40, Ui.MeasureWrapped(note.Title, Ui.NoteTitle, w)));
            int y = title.Height > 0 ? title.Bottom + 5 : title.Top;
            body = new Rectangle(left, y, w, Math.Min(MaxBody, Ui.MeasureWrapped(note.Body, Ui.NoteBody, w)));
            int h = Math.Max(body.Bottom, note.Picture != null ? 34 + NoteArt.Size : 0) + 14;
            var screen = Screen.PrimaryScreen.Bounds;
            Bounds = new Rectangle(screen.X + (screen.Width - W) / 2, screen.Y + (screen.Height - h) / 2, W, h);

            var closeBox = new UiButton("", true);
            closeBox.Click += (s, e) => Close();
            Controls.Add(closeBox);
            closeBox.Place(W);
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
                note.Icon.Dispose();
                if (note.Picture != null) note.Picture.Dispose();
            };
        }

        void OpenApp()
        {
            if (note.AppId == null) return;
            try { System.Diagnostics.Process.Start("shell:AppsFolder\\" + note.AppId); }
            catch { } // not an app that can be started
        }

        protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); Ui.Dress(this); }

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
            Ui.Window(g, ClientSize, note.Icon, note.App, true);
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            if (note.Picture != null) g.DrawImage(note.Picture, new Rectangle(14, 34, NoteArt.Size, NoteArt.Size));
            Ui.Write(g, note.Title, Ui.NoteTitle, title, Ui.Text, Ui.Wrap | Ui.Ellipsis);
            Ui.Write(g, note.Body, Ui.NoteBody, body, Ui.Text, Ui.Wrap | Ui.Ellipsis);
        }
    }

    // ---------------------------------------------------------------- settings window
    class SettingsForm : Form
    {
        const string Title = "IdleHide";

        readonly TrayApp app;
        readonly Settings settings;
        readonly UiPage idlePage = new UiPage("Idle"), taskbarPage = new UiPage("Taskbar"), lookPage = new UiPage("Appearance");
        readonly UiPage plainPart = new UiPage(null), glassPart = new UiPage(null); // of the taskbar page
        readonly UiTabs tabs;
        readonly UiButton close;
        readonly UiCheck enabled, hideIcons, hideTaskbar, hideOverflow, hideCursor, hideWindows, restoreWindows, startup, wakeForDisplay, wakeForApps;
        readonly UiSpinner minutes;
        readonly UiSlider background, icons;
        readonly UiOption plain, glass;
        readonly UiOption[] notify = new UiOption[3]; // by Notifications.Standard, None and Own
        readonly UiCheck shine, ripple;
        readonly UiOption retro, modern;
        readonly UiOption[] modes = new UiOption[3]; // by Ui.Light, Dark and MatchWindows
        readonly UiSwatch[] windowColors, accentColors;    // the default, the presets, and one of your own
        readonly UiButton closeBox;
        readonly UiSlider[] glassSliders = new UiSlider[GlassLook.Count]; // gaps where the option is no slider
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
            BackColor = Ui.Face;
            DoubleBuffered = true;
            Icon = MoonIcon.MakeIcon(32, true);

            // ---- Idle
            var p = idlePage;
            p.Group("When to hide", 12, 16, 338, 48);
            enabled = p.Put(new UiCheck("Hide after", s.Enabled), 24, 31, 88, 18);
            minutes = p.Put(new UiSpinner("Minutes", s.TimeoutMinutes, 1, 1440), 116, 28, 58, 23);
            p.Label("minutes without input", 182, 31, 130, 18);
            p.Put(new UiInfo("Never hides while:\n- sound is playing\n- the microphone or camera is in use\n- an app is fullscreen on any monitor"), 318, 33, 13, 13);
            p.Group("What to hide", 12, 80, 338, 156);
            hideIcons = p.Put(new UiCheck("Desktop icons", s.HideIcons), 24, 94, 200, 18);
            hideTaskbar = p.Put(new UiCheck("Taskbar", s.HideTaskbar), 24, 116, 200, 18);
            hideOverflow = p.Put(new UiCheck("Hidden icon menu", s.HideOverflow), 24, 138, 300, 18);
            hideCursor = p.Put(new UiCheck("Mouse cursor", s.HideCursor), 24, 160, 300, 18);
            hideWindows = p.Put(new UiCheck("Open windows (minimizes them all)", s.HideWindows), 24, 182, 300, 18);
            restoreWindows = p.Put(new UiCheck("Bring them back when I return", s.RestoreWindows), 44, 204, 280, 18);
            p.Group("Notifications while hidden", 12, 252, 338, 90);
            notify[Notifications.Standard] = p.Put(new UiOption("Standard Windows notifications", s.Notifications == Notifications.Standard), 24, 266, 250, 18);
            notify[Notifications.Own] = p.Put(new UiOption("IdleHide style", s.Notifications == Notifications.Own), 24, 288, 250, 18);
            notify[Notifications.None] = p.Put(new UiOption("No notifications", s.Notifications == Notifications.None), 24, 310, 120, 18);
            p.Put(new UiInfo("You still find them in the notification centre afterwards.\nAlarms always show."), 146, 313, 13, 13);
            p.Put(new UiButton("Preview", false), 280, 286, 60, 21).Click += (o, e) => Notifications.Preview();
            p.Group("Wake without input", 12, 358, 338, 68);
            wakeForDisplay = p.Put(new UiCheck("Wake for apps that keep the screen on", s.WakeForDisplay), 24, 372, 250, 18);
            p.Put(new UiInfo("Apps that ask Windows to keep the display on, such as video players and remote desktop."), 318, 374, 13, 13);
            wakeForApps = p.Put(new UiCheck("Also wake for these apps", s.WakeForApps), 24, 394, 200, 18);
            p.Put(new UiButton("Choose...", false), 270, 392, 70, 21).Click += (o, e) =>
            {
                using (var d = new AppsForm(settings.WakeApps))
                {
                    if (d.ShowDialog(this) != DialogResult.OK) return;
                    settings.WakeApps = d.Chosen;
                    Apply();
                }
            };
            startup = p.Put(new UiCheck("Start with Windows", Startup.IsEnabled()), 24, 445, 160, 18);
            var hideNow = p.Put(new UiButton("Hide now", false), 262, 442, 88, 25);
            hideNow.Click += (o, e) => app.HideSoon();

            // ---- Taskbar
            p = taskbarPage;
            p.Group("Icons, tray and clock", 12, 16, 338, 48);
            p.Label("Transparency", 24, 31, 80, 18);
            p.Put(new UiInfo("Invisible icons can still be clicked, but you won't see the IdleHide icon either.\nTo open this window again, press Win+R and run:\n%LocalAppData%\\Programs\\IdleHide\\IdleHide.exe"), 105, 33, 13, 13);
            icons = p.Put(new UiSlider("Icons, tray and clock", s.TaskbarIcons), 122, 31, 218, 18);
            plain = p.Put(new UiOption("Plain", !s.GlassOn), 24, 94, 64, 18);
            glass = p.Put(new UiOption("Liquid glass", s.GlassOn), 122, 94, 110, 18);
            p.Put(plainPart, 14, 116, 330, 24);
            p.Put(glassPart, 14, 116, 330, 248);

            plainPart.Label("Transparency", 10, 3, 92, 18);
            background = plainPart.Put(new UiSlider("Background", s.TaskbarBackground), 108, 3, 218, 18);

            p = glassPart;
            for (int i = 0; i < GlassLook.Presets.Length; i++)
            {
                var preset = GlassLook.Presets[i];
                p.Put(new UiButton(preset.Name, false), 10 + i * 53, 2, 51, 23).Click += (o, e) => UsePreset(preset);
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
            shine = p.Put(new UiCheck("Shine", s.Glass[GlassLook.Shine] != 0), 10, 227, 66, 18);
            ripple = p.Put(new UiCheck("Ripple with mouse", s.Glass[GlassLook.Ripple] != 0), 108, 227, 138, 18);
            p.Put(new UiButton("Colour", false), 270, glassSliders[GlassLook.Tint].Top - 1, 56, 20).Click += (o, e) => PickTint();

            // ---- Appearance. Options only exclude others in the same part.
            p = lookPage;
            p.Group("Style", 12, 16, 338, 48);
            var part = p.Put(new UiPage(null), 14, 28, 330, 24);
            retro = part.Put(new UiOption("Retro", !s.ModernStyle), 10, 3, 90, 18);
            modern = part.Put(new UiOption("Modern", s.ModernStyle), 108, 3, 90, 18);
            p.Group("Mode", 12, 80, 338, 48);
            part = p.Put(new UiPage(null), 14, 92, 330, 24);
            modes[Ui.Light] = part.Put(new UiOption("Light", s.Mode == Ui.Light), 10, 3, 90, 18);
            modes[Ui.Dark] = part.Put(new UiOption("Dark", s.Mode == Ui.Dark), 108, 3, 90, 18);
            modes[Ui.MatchWindows] = part.Put(new UiOption("Match Windows", s.Mode == Ui.MatchWindows), 206, 3, 120, 18);
            p.Group("Window colour", 12, 144, 338, 48);
            windowColors = AddSwatches(156, WindowPresets, s.WindowColor, c => settings.WindowColor = c);
            p.Group("Accent colour", 12, 208, 338, 48);
            accentColors = AddSwatches(220, AccentPresets, s.AccentColor, c => settings.AccentColor = c);

            // ---- around the pages
            var pages = new[] { idlePage, taskbarPage, lookPage };
            tabs = new UiTabs(pages) { Bounds = new Rectangle(9, 28, 362, 22) };
            Controls.Add(tabs);
            Controls.AddRange(pages);
            close = new UiButton("Close", false);
            closeBox = new UiButton("", true);
            close.Click += (o, e) => Close();
            closeBox.Click += (o, e) => Close();
            Controls.AddRange(new Control[] { close, closeBox });
            CancelButton = close;
            Fit();
            tabs.Chosen += (o, e) => Fit();
            glass.CheckedChanged += (o, e) => Fit();

            foreach (var check in new[] { enabled, hideIcons, hideTaskbar, hideOverflow, hideCursor, hideWindows, restoreWindows, shine, ripple, wakeForDisplay, wakeForApps })
                check.CheckedChanged += (o, e) => Apply();
            glass.CheckedChanged += (o, e) => Apply();
            foreach (var option in notify) option.CheckedChanged += (o, e) => { if (((RadioButton)o).Checked) Apply(); };
            startup.CheckedChanged += (o, e) => SetStartup();
            modern.CheckedChanged += (o, e) => { settings.ModernStyle = modern.Checked; SaveTheme(); };
            for (int i = 0; i < modes.Length; i++)
            {
                int chosen = i;
                modes[i].Click += (o, e) =>
                {
                    if (settings.Mode == chosen && settings.WindowColor == Ui.Default) return;
                    settings.Mode = chosen;
                    settings.WindowColor = Ui.Default; // a colour of your own is neither light nor dark
                    SaveTheme();
                };
            }
            minutes.ValueChanged += (o, e) => Apply();
            background.ValueChanged += (o, e) => Apply();
            icons.ValueChanged += (o, e) => Apply();

            Activated += (o, e) => Invalidate();
            Deactivate += (o, e) => Invalidate();
            Shown += (o, e) => tabs.Focus();
            poll.Tick += (o, e) => ShowStatus();
            poll.Start();
            FormClosed += (o, e) => { poll.Dispose(); moon.Dispose(); Icon.Dispose(); };
            ShowColors();
            loading = false;
            ShowStatus();
        }

        static readonly int[] WindowPresets = { 0xE8DCC4, 0xC9D8C5, 0xC5D6E6, 0xE8D0D6, 0x1E2A3E, 0x35243F, 0x1F3329 };
        static readonly string[] WindowNames = { "Sand", "Sage", "Sky", "Rose", "Midnight", "Plum", "Forest" };
        static readonly int[] AccentPresets = { 0xC0392B, 0xD9730D, 0xE0B000, 0x2E8B57, 0x2F6FDE, 0x7E57C2, 0xD6458B };
        static readonly string[] AccentNames = { "Red", "Orange", "Yellow", "Green", "Blue", "Purple", "Pink" };

        UiSwatch[] AddSwatches(int y, int[] presets, int current, Action<int> set)
        {
            var names = presets == WindowPresets ? WindowNames : AccentNames;
            var part = lookPage.Put(new UiPage(null), 14, y, 330, 26);
            var all = new UiSwatch[presets.Length + 2];
            for (int i = 0; i < all.Length; i++)
            {
                var swatch = new UiSwatch(i == 0 ? "Default" : i <= presets.Length ? names[i - 1] : "Your colour", Color.Gray);
                all[i] = part.Put(swatch, 8 + i * 27, 1, 24, 24);
                if (i > 0 && i <= presets.Length) swatch.Color = Ui.FromRgb(presets[i - 1]);
                bool isDefault = i == 0;
                swatch.CheckedChanged += (o, e) =>
                {
                    if (loading || !swatch.Checked) return;
                    set(isDefault ? Ui.Default : swatch.Color.ToArgb() & 0xFFFFFF);
                    SaveTheme();
                };
            }
            part.Put(new UiButton("Other", false), 262, 2, 64, 22).Click += (o, e) =>
            {
                using (var d = new ColorDialog { FullOpen = true, Color = Array.Find(all, x => x.Checked).Color })
                {
                    if (d.ShowDialog(this) != DialogResult.OK) return;
                    set(d.Color.ToArgb() & 0xFFFFFF);
                    SaveTheme();
                }
            };
            return all;
        }

        // Makes the swatches follow the settings.
        void ShowColors()
        {
            windowColors[0].Color = Ui.WindowDefault;
            accentColors[0].Color = Ui.AccentDefault;
            ShowColor(windowColors, WindowPresets, settings.WindowColor);
            ShowColor(accentColors, AccentPresets, settings.AccentColor);
        }

        static void ShowColor(UiSwatch[] all, int[] presets, int color)
        {
            int at = color == Ui.Default ? 0 : Array.IndexOf(presets, color) + 1;
            var own = all[all.Length - 1];
            if (color != Ui.Default && at == 0) { at = all.Length - 1; own.Color = Ui.FromRgb(color); }
            own.Visible = at == all.Length - 1;
            all[at].Checked = true;
        }

        void SaveTheme()
        {
            if (loading) return;
            settings.Save();
            Ui.Use(settings);
            TakeTheme();
        }

        // After Ui.Use.
        public void TakeTheme()
        {
            loading = true;
            ShowColors();
            loading = false;
            Ui.Refresh(this);
            Fit();
        }

        protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); Ui.Dress(this); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            Ui.Window(g, ClientSize, moon, Text, ActiveForm == this);
            if (!Ui.Modern) Ui.Sunken(g, statusBox);
            var text = new Rectangle(statusBox.X + 6, statusBox.Y + 1, statusBox.Width - 8, statusBox.Height - 2);
            if (problem) Ui.Write(g, status, Ui.Plain, text, Ui.Text, Ui.Wrap); // up to two lines
            else Ui.Write(g, status, Ui.Normal, text, Ui.Text, Ui.Middle);
        }

        // Shows the options of the chosen background, and makes the window as tall as the page needs.
        void Fit()
        {
            bool tall = glass.Checked && tabs.Page == taskbarPage;
            SuspendLayout();
            glassPart.Visible = glass.Checked;
            plainPart.Visible = !glass.Checked;
            taskbarPage.Group("Background", 12, 80, 338, glass.Checked ? 288 : 64);
            int height = tall ? 380 : tabs.Page == taskbarPage ? 245 : tabs.Page == lookPage ? 270 : 479, y = 50 + height + 8;
            idlePage.Bounds = taskbarPage.Bounds = lookPage.Bounds = new Rectangle(9, 50, 362, height);
            statusBox = new Rectangle(9, y, 276, 28);
            close.Bounds = new Rectangle(295, y + 1, 76, 26);
            ClientSize = new Size(380, y + 28 + 9);
            closeBox.Place(380);
            ResumeLayout();
            var screen = Screen.FromControl(this).WorkingArea;
            if (Visible && Bottom > screen.Bottom) Top = Math.Max(screen.Top, screen.Bottom - Height);
            Invalidate();
        }

        // Lets the title bar drag the window.
        protected override void WndProc(ref Message m)
        {
            if (Ui.IsTitleDoubleClick(m)) return; // no maximizing
            base.WndProc(ref m);
            Ui.DragByTitle(this, ref m);
        }

        void AddGlassSlider(int option, string name, int row)
        {
            int y = 33 + row * 24;
            glassPart.Label(name, 10, y, 92, 18);
            var slider = new UiSlider(name, settings.Glass[option]) { Zero = "Off", Full = "100%" };
            slider.ValueChanged += (o, e) => Apply();
            glassSliders[option] = glassPart.Put(slider, 108, y, 218, 18);
        }

        void UsePreset(GlassLook.Preset preset)
        {
            loading = true;
            for (int i = 0; i <= GlassLook.Fringe; i++) glassSliders[i].Value = preset.Values[i];
            if (preset.Shape)
            {
                if (settings.ShapeBefore == null) settings.ShapeBefore = IsShapeOf(preset) ? new int[GlassLook.Shape.Length] : Array.ConvertAll(GlassLook.Shape, i => glassSliders[i].Value);
                SetShape(Array.ConvertAll(GlassLook.Shape, i => preset.Values[i]));
            }
            else
            {
                // Versions before 1.3 didn't remember the shape, so there it goes back to a plain bar.
                if (settings.ShapeBefore == null && Array.Exists(GlassLook.Presets, x => x.Shape && IsShapeOf(x))) settings.ShapeBefore = new int[GlassLook.Shape.Length];
                if (settings.ShapeBefore != null) SetShape(settings.ShapeBefore);
                settings.ShapeBefore = null;
            }
            shine.Checked = preset.Values[GlassLook.Shine] != 0;
            loading = false;
            Apply();
        }

        bool IsShapeOf(GlassLook.Preset preset) { return Array.TrueForAll(GlassLook.Shape, i => glassSliders[i].Value == preset.Values[i]); }

        void SetShape(int[] values)
        {
            for (int i = 0; i < values.Length; i++) glassSliders[GlassLook.Shape[i]].Value = values[i];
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
            settings.WakeForDisplay = wakeForDisplay.Checked;
            settings.WakeForApps = wakeForApps.Checked;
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

    // Chooses among the apps that have a window right now, the ones chosen before, and any other program.
    class AppsForm : Form
    {
        readonly CheckedListBox list = new CheckedListBox { BorderStyle = BorderStyle.None, CheckOnClick = true, IntegralHeight = false };
        readonly Bitmap moon = MoonIcon.Render(16, true);
        static readonly Rectangle Frame = new Rectangle(12, 34, 276, 196);

        public string[] Chosen
        {
            get
            {
                var names = new List<string>();
                foreach (string name in list.CheckedItems) names.Add(name);
                return names.ToArray();
            }
        }

        public AppsForm(string[] chosen)
        {
            Text = "Choose apps";
            FormBorderStyle = FormBorderStyle.None;
            AutoScaleMode = AutoScaleMode.None;
            StartPosition = FormStartPosition.CenterParent;
            ShowInTaskbar = false;
            ClientSize = new Size(300, 274);
            BackColor = Ui.Face;
            DoubleBuffered = true;

            list.AccessibleName = "Apps";
            list.BackColor = Ui.Field;
            list.ForeColor = Ui.FieldText;
            list.Font = new Font(Ui.Modern ? "Segoe UI" : "Microsoft Sans Serif", Ui.Modern ? 12 : 11, GraphicsUnit.Pixel);
            list.Bounds = Rectangle.Inflate(Frame, -4, -4);
            var names = new SortedSet<string>(AppWindows.Names(), StringComparer.OrdinalIgnoreCase);
            names.UnionWith(chosen);
            foreach (var name in names) list.Items.Add(name, Array.Exists(chosen, c => c.Equals(name, StringComparison.OrdinalIgnoreCase)));

            var other = new UiButton("Other", false) { Bounds = new Rectangle(12, 238, 70, 25) };
            var ok = new UiButton("OK", false) { Bounds = new Rectangle(132, 238, 74, 25), DialogResult = DialogResult.OK };
            var cancel = new UiButton("Cancel", false) { Bounds = new Rectangle(214, 238, 74, 25), DialogResult = DialogResult.Cancel };
            var closeBox = new UiButton("", true) { DialogResult = DialogResult.Cancel };
            other.Click += (s, e) =>
            {
                using (var d = new OpenFileDialog { Filter = "Programs|*.exe" })
                {
                    if (d.ShowDialog(this) != DialogResult.OK) return;
                    string name = Path.GetFileNameWithoutExtension(d.FileName);
                    int at = list.FindStringExact(name);
                    if (at < 0) at = list.Items.Add(name);
                    list.SetItemChecked(at, true);
                    list.SelectedIndex = at;
                }
            };
            Controls.AddRange(new Control[] { list, other, ok, cancel, closeBox });
            closeBox.Place(300);
            AcceptButton = ok;
            CancelButton = cancel;
            Disposed += (s, e) => { moon.Dispose(); list.Font.Dispose(); };
        }

        protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); Ui.Dress(this); }

        protected override void OnPaint(PaintEventArgs e)
        {
            Ui.Window(e.Graphics, ClientSize, moon, Text, true);
            if (Ui.Modern) Ui.Pill(e.Graphics, Frame, 4, Ui.Field, Ui.Line);
            else { Ui.Fill(e.Graphics, Ui.Field, Frame); Ui.Sunken(e.Graphics, Frame); }
        }

        protected override void WndProc(ref Message m)
        {
            if (Ui.IsTitleDoubleClick(m)) return;
            base.WndProc(ref m);
            Ui.DragByTitle(this, ref m);
        }
    }

    // ---------------------------------------------------------------- icon
    // Windows 95 style pixel art to match the window: a small teal desktop at night, with a
    // yellow moon and a grey taskbar. No smoothing; big sizes are the 32 px drawing enlarged.
    // Drawn all in greys when IdleHide is disabled.
    static class MoonIcon
    {
        static readonly Color Face = Color.FromArgb(192, 192, 192), Shadow = Color.FromArgb(128, 128, 128),
            Teal = Color.FromArgb(0, 128, 128), Navy = Color.FromArgb(0, 0, 128);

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
                if (x >= 2 && x < 2 + bw && y > top + pad && y < last - pad) return on ? Navy : Shadow;
                return Face;
            }

            // The moon sits in a centred square above the taskbar.
            double side = top - 1, left = (n - side) / 2;
            double mx = (x + 0.5 - left) / side, my = (y + 0.5 - 1) / side, step = 1 / side;
            if (InMoon(mx, my))
            {
                bool shade = n >= 24 && !InMoon(mx + step * 0.5, my + step * 1.2);
                if (on) return shade ? Color.Olive : Color.Yellow;
                return shade ? Shadow : Color.White;
            }
            // A small star in the moon's opening.
            int sx = (int)Math.Round(left + side * 0.74), sy = 1 + (int)Math.Round(side * 0.30);
            if (n >= 24 ? Math.Abs(x - sx) + Math.Abs(y - sy) <= 1 : x == sx && y == sy) return Color.White;
            return on ? Teal : Color.FromArgb(96, 96, 96);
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

    // ---------------------------------------------------------------- Claude Code
    // Every running session keeps a small file with its process and what it is doing. Only those are read.
    // Undocumented: if the files change, sessions just don't count any more.
    static class ClaudeCode
    {
        static readonly System.Text.RegularExpressions.Regex Busy = new System.Text.RegularExpressions.Regex("\"status\"\\s*:\\s*\"busy\""),
            Pid = new System.Text.RegularExpressions.Regex("\"pid\"\\s*:\\s*(\\d{1,9})\\b"),
            Started = new System.Text.RegularExpressions.Regex("\"startedAt\"\\s*:\\s*(\\d{1,15})\\b");
        static bool working;
        static uint checkedAt;

        public static bool IsWorking(bool fresh = false)
        {
            uint now = Native.GetTickCount();
            if (!fresh && checkedAt != 0 && now - checkedAt < 5000) return working;
            checkedAt = now;
            return working = Check();
        }

        static bool Check()
        {
            try
            {
                string dir = Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR");
                if (string.IsNullOrEmpty(dir)) dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude");
                dir = Path.Combine(dir, "sessions");
                if (!Directory.Exists(dir)) return false;
                foreach (var file in Directory.GetFiles(dir, "*.json"))
                    if (IsWorking(file)) return true;
            }
            catch { }
            return false;
        }

        static bool IsWorking(string file)
        {
            try
            {
                string text;
                using (var f = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var reader = new StreamReader(f)) text = reader.ReadToEnd();
                var pid = Pid.Match(text);
                var started = Started.Match(text);
                if (!pid.Success || !started.Success || !Busy.IsMatch(text)) return false;
                // A session that crashed leaves its file behind, and another program may get its number later.
                using (var p = System.Diagnostics.Process.GetProcessById(int.Parse(pid.Groups[1].Value)))
                    return p.StartTime.ToUniversalTime() <= new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddMilliseconds(long.Parse(started.Groups[1].Value) + 5000);
            }
            catch { return false; } // not running any more, or just being written
        }
    }

    // ---------------------------------------------------------------- waking without input
    // Only something that starts while the screen is hidden brings it back. What was already going on then doesn't,
    // or "Hide now" would undo itself.
    static class Wake
    {
        [DllImport("powrprof.dll")]
        static extern uint CallNtPowerInformation(int level, IntPtr input, int inputSize, out uint output, int outputSize);

        static bool claude, display;
        static HashSet<string> apps;
        static uint appsAt;

        // An app has asked Windows to keep the display on ("powercfg /requests" shows which).
        public static bool DisplayKeptOn()
        {
            uint state;
            return CallNtPowerInformation(16 /* SystemExecutionState */, IntPtr.Zero, 0, out state, 4) == 0 && (state & 2 /* ES_DISPLAY_REQUIRED */) != 0;
        }

        // Call right before hiding.
        public static void Begin(Settings s)
        {
            claude = ClaudeCode.IsWorking(true);
            display = DisplayKeptOn();
            apps = Running(s);
            appsAt = Native.GetTickCount();
        }

        public static bool IsNeeded(Settings s)
        {
            bool claudeBefore = claude, displayBefore = display;
            claude = ClaudeCode.IsWorking();
            display = DisplayKeptOn();
            bool needed = (claude && !claudeBefore) || (s.WakeForDisplay && display && !displayBefore);
            if (s.WakeForApps && s.WakeApps.Length > 0 && Native.GetTickCount() - appsAt >= 2000)
            {
                var before = apps;
                apps = Running(s);
                appsAt = Native.GetTickCount();
                if (!apps.IsSubsetOf(before)) needed = true;
            }
            return needed;
        }

        // Which of the chosen apps run now.
        static HashSet<string> Running(Settings s)
        {
            var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (!s.WakeForApps || s.WakeApps.Length == 0) return found;
            foreach (var p in System.Diagnostics.Process.GetProcesses())
                using (p)
                    try { if (Array.Exists(s.WakeApps, a => a.Equals(p.ProcessName, StringComparison.OrdinalIgnoreCase))) found.Add(p.ProcessName); }
                    catch { } // just ended
            return found;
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
        public const string WakeEventName = "Local\\IdleHide_Wake";
        readonly EventWaitHandle wakeEvent = new EventWaitHandle(false, EventResetMode.AutoReset, WakeEventName);
        SettingsForm settingsForm;
        public static bool Tidy; // a window was closed: give its memory back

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

            Ui.Use(settings);
            var menu = new ContextMenuStrip { Renderer = new UiMenuRenderer() };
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
            SystemEvents.UserPreferenceChanged += (s, e) =>
            {
                if (settings.Mode != Ui.MatchWindows || e.Category != UserPreferenceCategory.General) return;
                Ui.Use(settings);
                if (settingsForm != null) settingsForm.TakeTheme();
            };
            AppDomain.CurrentDomain.ProcessExit += (s, e) => Shell.Show();
            AppDomain.CurrentDomain.UnhandledException += (s, e) => Shell.Show();
            Application.ThreadException += (s, e) => Shell.Show();
        }

        // Fast loop: restore instantly on any input; fire "Hide now".
        void FastTick(object sender, EventArgs e)
        {
            if (exitEvent.WaitOne(0)) { ExitApp(); return; }
            if (showEvent.WaitOne(0)) ShowSettings();
            if (wakeEvent.WaitOne(0))
            {
                if (Shell.IsHidden) Restore();
                lastActivityTick = Native.GetTickCount();
            }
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
            if (Tidy && settingsForm == null) { Tidy = false; GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect(); }
            bool glassWasShowing = GlassLook.Showing;
            GlassLook.KeepRunning();
            if (GlassLook.Showing != glassWasShowing) ApplyTaskbar(settings);
            TaskbarLook.EnsureAttached();
            if (Shell.IsHidden && (!Shell.Guarded(inputAtHide) || Wake.IsNeeded(settings))) Restore();
            Shell.KeepHidden();
            if (Shell.IsHidden || !settings.Enabled) { UpdateTooltip(); return; }

            uint now = Native.GetTickCount();
            uint lastInput = Native.LastInputTick();
            if (unchecked((int)(lastInput - lastActivityTick)) > 0) lastActivityTick = lastInput;

            string blocker = Blocker(settings);
            lastBlocker = blocker;
            if (blocker != null) lastActivityTick = now;

            uint idleMs = now - lastActivityTick;
            if (idleMs >= (uint)settings.TimeoutMinutes * 60000u) DoHide();
            UpdateTooltip();
        }

        static string Blocker(Settings settings)
        {
            if (!Native.OnOurDesktop()) return "screen locked";
            if (Capture.InUse()) return "mic/camera in use";
            if (Audio.IsPlaying()) return "audio playing";
            if (AppWindows.AnyFullscreen()) return "fullscreen app";
            if (settings.WakeForDisplay && Wake.DisplayKeptOn()) return "an app keeps the screen on";
            if (ClaudeCode.IsWorking()) return ""; // counts as activity, without a reason in the status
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
            Wake.Begin(settings);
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
                settingsForm.FormClosed += (s, e) => { settingsForm = null; Tidy = true; };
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
