// IdleHide - hides desktop icons and the taskbar after a "true" idle period.
// True idle = no keyboard/mouse input AND no audio playing AND no app using the
// mic/webcam (e.g. Discord call) AND no fullscreen app in the foreground.
// Also fades the Windows 11 taskbar's background and icons (two separate sliders), using
// IdleHideTap.<version>.dll, which is loaded into explorer.exe. Source and notes: src-tap\.
// "Liquid glass" for the taskbar is drawn by IdleHideGlass.exe (src-glass\), which this program
// starts and stops by itself.
// Build: src-tap\build.cmd does everything. The exe alone is two passes, so it can render its own icon:
//   csc.exe /target:winexe /out:IdleHide.exe IdleHide.cs
//   IdleHide.exe --export-icon IdleHide.ico
//   csc.exe /target:winexe /win32icon:IdleHide.ico /out:IdleHide.exe IdleHide.cs

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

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
                    // Already running: open its taskbar window. This is also the way back in
                    // when the icons (including our own tray icon) are fully invisible.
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
        public int TaskbarBackground = 0; // transparency %, 0 = normal, 100 = invisible
        public int TaskbarIcons = 0;
        public bool GlassOn = false;
        public readonly int[] Glass = (int[])GlassLook.Presets[0].Values.Clone(); // see GlassLook

        static string Dir { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "IdleHide"); } }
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

        public const int SW_HIDE = 0, SW_SHOWNA = 8;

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
        static List<IntPtr> hidden = new List<IntPtr>();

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

        static List<IntPtr> Targets()
        {
            var list = new List<IntPtr>();
            var tray = Native.FindWindow("Shell_TrayWnd", null);
            if (tray != IntPtr.Zero) list.Add(tray);
            IntPtr w = IntPtr.Zero;
            while ((w = Native.FindWindowEx(IntPtr.Zero, w, "Shell_SecondaryTrayWnd", null)) != IntPtr.Zero)
                list.Add(w); // taskbars on other monitors
            var icons = FindDesktopIcons();
            if (icons != IntPtr.Zero) list.Add(icons);
            return list;
        }

        public static bool IsHidden { get { return hidden.Count > 0; } }

        public static void Hide()
        {
            foreach (var h in Targets())
            {
                if (Native.IsWindowVisible(h))
                {
                    Native.ShowWindow(h, Native.SW_HIDE);
                    hidden.Add(h);
                }
            }
        }

        public static void Show()
        {
            foreach (var h in hidden) Native.ShowWindow(h, Native.SW_SHOWNA);
            hidden.Clear();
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
        const string TapVersion = "v2";
        const string Prefix = "Local\\IdleHide_" + TapVersion + "_";
        const int ErrorNotFound = unchecked((int)0x80070490);
        const int MaxTriesPerExplorer = 5;

        static MemoryMappedFile map;
        static MemoryMappedViewAccessor view;
        static EventWaitHandle changed;
        static int background, icons;

        static uint explorerPid;        // explorer process the fields below are about
        static int tries;
        static uint lastTryTick;
        static int quickRestarts;       // explorer died soon after we attached
        static volatile bool attaching;
        static volatile int lastResult;

        public static string Status { get; private set; }

        public static void Set(int backgroundTransparency, int iconTransparency)
        {
            background = backgroundTransparency;
            icons = iconTransparency;
            if (view == null)
            {
                map = MemoryMappedFile.CreateOrOpen(Prefix + "TaskbarState", 12);
                view = map.CreateViewAccessor(0, 12);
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
            if (background == 0 && icons == 0) { Status = ""; return; } // nothing to do: stay out of explorer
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
            if (quickRestarts >= 2) { Status = "Turned off: Explorer kept restarting."; return; }
            if (tries > 0 && now - lastTryTick < 5000) return;
            if (tries >= MaxTriesPerExplorer)
            {
                Status = "Couldn't change the taskbar (error 0x" + lastResult.ToString("X8") + ").";
                return;
            }
            string dll = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "IdleHideTap." + TapVersion + ".dll");
            if (!File.Exists(dll)) { Status = Path.GetFileName(dll) + " is missing from the IdleHide folder."; return; }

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

    // ---------------------------------------------------------------- retro look
    // The Windows 95 style of Datalink Sync (its Retro.cs): same colours, fonts and bevels.
    static class Retro
    {
        public static readonly Color Face = Color.FromArgb(192, 192, 192), Shadow = Color.FromArgb(128, 128, 128),
            Teal = Color.FromArgb(0, 128, 128), Navy = Color.FromArgb(0, 0, 128);

        // "MS Sans Serif" is a bitmap font that GDI+ can't draw, so text goes through GDI.
        public static readonly IntPtr Bold = MakeFont(700), Plain = MakeFont(400);

        static IntPtr MakeFont(int weight)
        {
            return CreateFont(-11, 0, 0, 0, weight, 0, 0, 0, 1, 0, 0, 3 /* not smoothed */, 0, "MS Sans Serif");
        }

        [DllImport("gdi32.dll", CharSet = CharSet.Unicode)]
        static extern IntPtr CreateFont(int height, int width, int escapement, int orientation, int weight, uint italic,
            uint underline, uint strike, uint charset, uint outPrecision, uint clip, uint quality, uint pitch, string face);
        [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
        [DllImport("gdi32.dll")] static extern int SetBkMode(IntPtr dc, int mode);
        [DllImport("gdi32.dll")] static extern int SetTextColor(IntPtr dc, int color);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int DrawText(IntPtr dc, string s, int n, ref Native.RECT r, uint format);

        public const uint Left = 0, Center = 1, Middle = 0x24 /* centred on one line */, Wrap = 0x10;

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

        string Describe() { return !Enabled ? "Glass" : value == 0 ? Zero : value == 100 ? Full : value + "%"; }

        protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }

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
            Retro.Text(g, Describe(), Retro.Bold, inside, Enabled ? Color.Black : Retro.Shadow, Retro.Middle | Retro.Center);
            if (!Enabled) { Retro.Sunken(g, ClientRectangle); return; }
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
                for (int i = 0; i < 7; i++) g.FillRectangle(Brushes.Black, 3 + i, y + (i < 3 ? 5 + i : 9 - i), 1, 3);
            var text = new Rectangle(18, 0, Width - 18, Height);
            Retro.Text(g, Text, Retro.Bold, text, Color.Black, Retro.Middle);
            if (Focused) ControlPaint.DrawFocusRectangle(g, new Rectangle(16, 1, Width - 17, Height - 2), Color.Black, Retro.Face);
        }
    }

    class TaskbarForm : Form
    {
        readonly Settings settings;
        readonly RetroSlider background, icons;
        readonly RetroCheck glass, shine, ripple;
        readonly RetroSlider[] glassSliders = new RetroSlider[GlassLook.Count]; // gaps where the option is no slider
        readonly RetroButton tintColor;
        bool loading;
        readonly Bitmap moon = MoonIcon.Render(16, true);
        readonly System.Windows.Forms.Timer poll = new System.Windows.Forms.Timer { Interval = 500 };
        static readonly Rectangle StatusArea = new Rectangle(14, 466, 352, 28);
        string status = "";

        public TaskbarForm(Settings s)
        {
            settings = s;
            Text = "IdleHide - Taskbar transparency";
            FormBorderStyle = FormBorderStyle.None;   // we draw our own frame and title bar
            AutoScaleMode = AutoScaleMode.None;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(380, 536);
            BackColor = Retro.Face;
            DoubleBuffered = true;
            TopMost = true;
            Icon = MoonIcon.MakeIcon(32, true);

            background = new RetroSlider("Background", settings.TaskbarBackground) { Bounds = new Rectangle(24, 56, 332, 24) };
            icons = new RetroSlider("Icons, tray and clock", settings.TaskbarIcons) { Bounds = new Rectangle(24, 128, 332, 24) };
            var reset = new RetroButton("Reset", false) { Bounds = new Rectangle(204, 500, 76, 25) };
            var close = new RetroButton("Close", false) { Bounds = new Rectangle(290, 500, 76, 25) };
            var closeBox = new RetroButton("", true) { Bounds = new Rectangle(359, 5, 16, 14) };
            reset.Click += (o, e) => { glass.Checked = false; background.Value = 0; icons.Value = 0; };

            glass = new RetroCheck("Use glass", settings.GlassOn) { Bounds = new Rectangle(24, 194, 90, 18) };
            shine = new RetroCheck("Shine", settings.Glass[GlassLook.Shine] != 0) { Bounds = new Rectangle(134, 194, 66, 18) };
            ripple = new RetroCheck("Ripple with mouse", settings.Glass[GlassLook.Ripple] != 0) { Bounds = new Rectangle(218, 194, 138, 18) };
            for (int i = 0; i < GlassLook.Presets.Length; i++)
            {
                var preset = GlassLook.Presets[i];
                var button = new RetroButton(preset.Name, false) { Bounds = new Rectangle(24 + i * 56, 220, 52, 23) };
                button.Click += (o, e) => UsePreset(preset);
                Controls.Add(button);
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
            tintColor = new RetroButton("Colour", false) { Bounds = new Rectangle(300, glassSliders[GlassLook.Tint].Top - 1, 56, 20) };
            tintColor.Click += (o, e) => PickTint();
            glass.CheckedChanged += (o, e) => Apply();
            shine.CheckedChanged += (o, e) => Apply();
            ripple.CheckedChanged += (o, e) => Apply();
            Controls.AddRange(new Control[] { glass, shine, ripple, tintColor });
            background.Enabled = !settings.GlassOn;
            close.Click += (o, e) => Close();
            closeBox.Click += (o, e) => Close();
            Controls.AddRange(new Control[] { background, icons, reset, close, closeBox });
            CancelButton = close;

            background.ValueChanged += (o, e) => Apply();
            icons.ValueChanged += (o, e) => Apply();
            Activated += (o, e) => Invalidate();
            Deactivate += (o, e) => Invalidate();
            poll.Tick += (o, e) => ShowStatus();
            poll.Start();
            FormClosed += (o, e) => { poll.Dispose(); moon.Dispose(); };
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
            Retro.Frame(g, new Rectangle(12, 36, 356, 58), background.Text);
            Retro.Frame(g, new Rectangle(12, 108, 356, 58), icons.Text);
            Retro.Frame(g, new Rectangle(12, 180, 356, 274), "Liquid glass background");
            foreach (var slider in glassSliders)
                if (slider != null) Retro.Text(g, slider.Text, Retro.Bold, new Rectangle(24, slider.Top, 94, slider.Height), Color.Black, Retro.Middle);
            Retro.Text(g, status, Retro.Plain, StatusArea, Color.Black, Retro.Wrap);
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
            var slider = new RetroSlider(name, settings.Glass[option]) { Bounds = new Rectangle(120, 252 + row * 24, 236, 18), Zero = "Off", Full = "100%" };
            slider.ValueChanged += (o, e) => Apply();
            glassSliders[option] = slider;
            Controls.Add(slider);
        }

        // Also turns the glass on.
        void UsePreset(GlassLook.Preset preset)
        {
            loading = true;
            for (int i = 0; i < GlassLook.Count; i++)
                if (glassSliders[i] != null && (i <= GlassLook.Fringe || preset.Shape)) glassSliders[i].Value = preset.Values[i];
            shine.Checked = preset.Values[GlassLook.Shine] != 0;
            glass.Checked = true;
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

        void Apply()
        {
            if (loading) return;
            settings.TaskbarBackground = background.Value;
            settings.TaskbarIcons = icons.Value;
            settings.GlassOn = glass.Checked;
            for (int i = 0; i < GlassLook.Count; i++)
                if (glassSliders[i] != null) settings.Glass[i] = glassSliders[i].Value;
            settings.Glass[GlassLook.Shine] = shine.Checked ? 1 : 0;
            settings.Glass[GlassLook.Ripple] = ripple.Checked ? 1 : 0;
            background.Enabled = !settings.GlassOn;
            settings.Save();
            TrayApp.ApplyTaskbar(settings);
            ShowStatus();
        }

        void ShowStatus()
        {
            string text = TaskbarLook.Status ?? "";
            if (text == "") text = GlassLook.Status ?? "";
            if (text == "" && icons.Value >= 90)
                text = "Hidden icons still work. To get back here, press Win+R and run:\n%LocalAppData%\\Programs\\IdleHide\\IdleHide.exe";
            if (text == status) return;
            status = text;
            Invalidate(StatusArea);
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
        TaskbarForm taskbarForm;

        readonly Settings settings = Settings.Load();
        readonly NotifyIcon tray = new NotifyIcon();
        readonly System.Windows.Forms.Timer slow = new System.Windows.Forms.Timer { Interval = 1000 };
        readonly System.Windows.Forms.Timer fast = new System.Windows.Forms.Timer { Interval = 100 };

        ToolStripMenuItem statusItem, enabledItem, timeoutItem, startupItem;
        Icon iconOn, iconOff;

        uint lastActivityTick = Native.GetTickCount(); // last input OR media activity
        uint inputAtHide;
        uint hideNowAt; // tick when a "Hide now" should fire (0 = none)
        string lastBlocker = "";

        public TrayApp()
        {
            int traySize = Math.Max(16, SystemInformation.SmallIconSize.Width);
            iconOn = MoonIcon.MakeIcon(traySize, true);
            iconOff = MoonIcon.MakeIcon(traySize, false);

            var menu = new ContextMenuStrip();
            statusItem = new ToolStripMenuItem("Status") { Enabled = false };
            enabledItem = new ToolStripMenuItem("Enabled", null, (s, e) => SetEnabled(!settings.Enabled));
            timeoutItem = new ToolStripMenuItem("Idle timeout");
            foreach (var m in new[] { 1, 2, 3, 5, 10, 15, 20, 30, 60 })
            {
                int mins = m;
                timeoutItem.DropDownItems.Add(new ToolStripMenuItem(mins + (mins == 1 ? " minute" : " minutes"), null, (s, e) => SetTimeout(mins)) { Tag = mins });
            }
            timeoutItem.DropDownItems.Add(new ToolStripSeparator());
            timeoutItem.DropDownItems.Add(new ToolStripMenuItem("Custom...", null, (s, e) => CustomTimeout()));
            startupItem = new ToolStripMenuItem("Start with Windows", null, (s, e) => ToggleStartup());
            var hideNow = new ToolStripMenuItem("Hide now (in 3 s)", null, (s, e) => { hideNowAt = Native.GetTickCount() + 3000; });

            menu.Items.Add(statusItem);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(enabledItem);
            menu.Items.Add(timeoutItem);
            menu.Items.Add(startupItem);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(new ToolStripMenuItem("Taskbar transparency...", null, (s, e) => ShowTaskbarForm()));
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(hideNow);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(new ToolStripMenuItem("Exit", null, (s, e) => ExitApp()));
            menu.Opening += (s, e) => RefreshMenu();

            tray.ContextMenuStrip = menu;
            tray.DoubleClick += (s, e) => SetEnabled(!settings.Enabled);
            tray.Visible = true;

            ApplyTaskbar(settings);

            slow.Tick += SlowTick;
            fast.Tick += FastTick;
            slow.Start();
            fast.Start();

            SystemEvents.SessionEnding += (s, e) => Shell.Show();
            AppDomain.CurrentDomain.ProcessExit += (s, e) => Shell.Show();
            Application.ThreadException += (s, e) => Shell.Show();

            RefreshMenu();
        }

        // Fast loop: restore instantly on any input; fire "Hide now".
        void FastTick(object sender, EventArgs e)
        {
            if (showEvent.WaitOne(0)) ShowTaskbarForm();
            if (Shell.IsHidden)
            {
                if (Native.LastInputTick() != inputAtHide) Restore();
                return;
            }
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
            if (Shell.IsHidden || !settings.Enabled) { UpdateTooltip(); return; }

            uint now = Native.GetTickCount();
            uint lastInput = Native.LastInputTick();
            if (unchecked((int)(lastInput - lastActivityTick)) > 0) lastActivityTick = lastInput;

            string blocker = MediaBlocker();
            lastBlocker = blocker;
            if (blocker != null) lastActivityTick = now;

            uint idleMs = now - lastActivityTick;
            if (idleMs >= (uint)settings.TimeoutMinutes * 60000u) DoHide();
            UpdateTooltip();
        }

        static string MediaBlocker()
        {
            if (Capture.InUse()) return "mic/camera in use";
            if (Audio.IsPlaying()) return "audio playing";
            if (FullscreenForeground()) return "fullscreen app";
            return null;
        }

        static bool FullscreenForeground()
        {
            var fg = Native.GetForegroundWindow();
            if (fg == IntPtr.Zero || fg == Native.GetShellWindow()) return false;
            var cls = Native.ClassOf(fg);
            if (cls == "Progman" || cls == "WorkerW" || cls == "Shell_TrayWnd") return false;
            Native.RECT r;
            if (!Native.GetWindowRect(fg, out r)) return false;
            var screen = Screen.FromHandle(fg).Bounds;
            return r.Left <= screen.Left && r.Top <= screen.Top && r.Right >= screen.Right && r.Bottom >= screen.Bottom;
        }

        void DoHide()
        {
            inputAtHide = Native.LastInputTick();
            Shell.Hide();
            UpdateTooltip();
        }

        void Restore()
        {
            Shell.Show();
            lastActivityTick = Native.GetTickCount();
            UpdateTooltip();
        }

        void SetEnabled(bool on)
        {
            settings.Enabled = on;
            settings.Save();
            if (!on && Shell.IsHidden) Restore();
            lastActivityTick = Native.GetTickCount();
            RefreshMenu();
        }

        void SetTimeout(int mins)
        {
            settings.TimeoutMinutes = mins;
            settings.Save();
            RefreshMenu();
        }

        void CustomTimeout()
        {
            using (var f = new Form { Text = "IdleHide timeout", FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false, StartPosition = FormStartPosition.CenterScreen, ClientSize = new Size(260, 90), TopMost = true })
            {
                var lbl = new Label { Text = "Minutes of idle before hiding:", Left = 12, Top = 14, AutoSize = true };
                var num = new NumericUpDown { Left = 12, Top = 38, Width = 80, Minimum = 1, Maximum = 1440, Value = settings.TimeoutMinutes };
                var ok = new Button { Text = "OK", Left = 170, Top = 36, Width = 75, DialogResult = DialogResult.OK };
                f.Controls.AddRange(new Control[] { lbl, num, ok });
                f.AcceptButton = ok;
                if (f.ShowDialog() == DialogResult.OK) SetTimeout((int)num.Value);
            }
        }

        // The glass lies under the taskbar, so the taskbar's own background has to go while it shows.
        public static void ApplyTaskbar(Settings s)
        {
            GlassLook.Set(s.GlassOn, s.Glass);
            TaskbarLook.Set(GlassLook.Showing ? 100 : s.TaskbarBackground, s.TaskbarIcons);
        }

        void ShowTaskbarForm()
        {
            if (taskbarForm == null)
            {
                taskbarForm = new TaskbarForm(settings);
                taskbarForm.FormClosed += (s, e) => { taskbarForm = null; };
                taskbarForm.Show();
            }
            taskbarForm.Activate();
        }

        void ToggleStartup()
        {
            try { Startup.Set(!Startup.IsEnabled()); }
            catch (Exception ex) { MessageBox.Show("Couldn't change startup setting:\n" + ex.Message, "IdleHide"); }
            RefreshMenu();
        }

        void RefreshMenu()
        {
            enabledItem.Checked = settings.Enabled;
            startupItem.Checked = Startup.IsEnabled();
            timeoutItem.Text = "Idle timeout (" + settings.TimeoutMinutes + " min)";
            foreach (ToolStripItem it in timeoutItem.DropDownItems)
            {
                var mi = it as ToolStripMenuItem;
                if (mi != null && mi.Tag is int) mi.Checked = (int)mi.Tag == settings.TimeoutMinutes;
            }
            UpdateTooltip();
        }

        void UpdateTooltip()
        {
            string status;
            if (!settings.Enabled) status = "Disabled";
            else if (Shell.IsHidden) status = "Hidden (move mouse to restore)";
            else if (!string.IsNullOrEmpty(lastBlocker)) status = "Not idle: " + lastBlocker;
            else
            {
                uint idle = Native.GetTickCount() - lastActivityTick;
                long left = Math.Max(0, (long)settings.TimeoutMinutes * 60000 - idle) / 1000;
                status = string.Format("Hiding in {0}:{1:00}", left / 60, left % 60);
            }
            statusItem.Text = status;
            tray.Icon = settings.Enabled ? iconOn : iconOff;
            var tip = "IdleHide - " + status;
            tray.Text = tip.Length > 63 ? tip.Substring(0, 63) : tip;
        }

        void ExitApp()
        {
            slow.Stop(); fast.Stop();
            GlassLook.Set(false, settings.Glass);
            TaskbarLook.Reset();
            Shell.Show();
            tray.Visible = false;
            tray.Dispose();
            ExitThread();
        }
    }
}
