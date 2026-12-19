// The installer: one exe that holds the files of IdleHide as resources. It installs for the current user
// only, so it needs no administrator rights. A copy of it in the IdleHide folder is the uninstaller.
// It is compiled together with IdleHide.cs, for the retro controls. Build: src-tap\build.cmd
//   IdleHideSetup.exe /S    installs or updates without asking
//   Uninstall.exe /S        removes without asking, and keeps the settings

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace IdleHide
{
    static class SetupProgram
    {
        [STAThread]
        static int Main(string[] args)
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            bool remove = Path.GetFileName(Application.ExecutablePath).Equals(Installer.UninstallerName, StringComparison.OrdinalIgnoreCase);
            if (!remove && Installer.WindowsBuild < 22000)
            {
                MessageBox.Show("IdleHide needs Windows 11.", "IdleHide");
                return 1;
            }
            if (args.Length == 1 && args[0].ToUpperInvariant() == "/S")
            {
                try
                {
                    if (remove) Installer.Uninstall(false);
                    else Installer.Install(Installer.IsInstalled ? Startup.IsEnabled() : true);
                    return 0;
                }
                catch (Exception ex) { Console.Error.WriteLine(ex.Message); return 1; }
            }
            Application.Run(new SetupForm(remove));
            return 0;
        }
    }

    static class Installer
    {
        public const string UninstallerName = "Uninstall.exe";
        const string AppName = "IdleHide.exe", Prefix = "file:";
        const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\IdleHide";
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

        static readonly string Dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Programs\IdleHide");
        static readonly string Shortcut = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "IdleHide.lnk");

        public static bool IsInstalled { get { return File.Exists(Path.Combine(Dir, AppName)); } }

        public static int WindowsBuild
        {
            get
            {
                int n;
                var v = Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows NT\CurrentVersion", "CurrentBuildNumber", "0");
                return int.TryParse(v as string, out n) ? n : 0;
            }
        }

        static Dictionary<string, byte[]> Files()
        {
            var files = new Dictionary<string, byte[]>();
            var me = Assembly.GetExecutingAssembly();
            foreach (var name in me.GetManifestResourceNames())
            {
                if (!name.StartsWith(Prefix)) continue;
                using (var from = me.GetManifestResourceStream(name))
                using (var to = new MemoryStream()) { from.CopyTo(to); files[name.Substring(Prefix.Length)] = to.ToArray(); }
            }
            return files;
        }

        public static void Install(bool startWithWindows)
        {
            StopApp();
            Directory.CreateDirectory(Dir);
            var files = Files();
            foreach (var old in Directory.GetFiles(Dir, "IdleHideTap*.dll"))
                if (!files.ContainsKey(Path.GetFileName(old))) Remove(old);
            files[UninstallerName] = File.ReadAllBytes(Application.ExecutablePath);
            long size = 0;
            foreach (var f in files) { Put(Path.Combine(Dir, f.Key), f.Value); size += f.Value.Length; }

            string exe = Path.Combine(Dir, AppName);
            dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
            dynamic link = shell.CreateShortcut(Shortcut);
            link.TargetPath = exe;
            link.WorkingDirectory = Dir;
            link.Description = "Hides the desktop when you are away";
            link.Save();

            using (var k = Registry.CurrentUser.CreateSubKey(RunKey))
                if (startWithWindows) k.SetValue("IdleHide", "\"" + exe + "\"");
                else k.DeleteValue("IdleHide", false);
            using (var k = Registry.CurrentUser.CreateSubKey(UninstallKey))
            {
                string uninstall = "\"" + Path.Combine(Dir, UninstallerName) + "\"";
                k.SetValue("DisplayName", "IdleHide");
                k.SetValue("DisplayVersion", Application.ProductVersion);
                k.SetValue("DisplayIcon", exe);
                k.SetValue("Publisher", "George Kiriazes");
                k.SetValue("URLInfoAbout", "https://github.com/GeorgeKiriazes/IdleHide");
                k.SetValue("InstallLocation", Dir);
                k.SetValue("UninstallString", uninstall);
                k.SetValue("QuietUninstallString", uninstall + " /S");
                k.SetValue("EstimatedSize", (int)(size / 1024), RegistryValueKind.DWord);
                k.SetValue("NoModify", 1, RegistryValueKind.DWord);
                k.SetValue("NoRepair", 1, RegistryValueKind.DWord);
            }
            // Through the shell, so that it doesn't inherit our output, which would keep a script waiting for it.
            Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true, WorkingDirectory = Dir });
        }

        public static void Uninstall(bool settingsToo)
        {
            StopApp();
            using (var k = Registry.CurrentUser.CreateSubKey(RunKey)) k.DeleteValue("IdleHide", false);
            File.Delete(Shortcut);
            foreach (var name in Files().Keys) Remove(Path.Combine(Dir, name));
            if (settingsToo && Directory.Exists(Settings.Dir)) Directory.Delete(Settings.Dir, true);
            Registry.CurrentUser.DeleteSubKeyTree(UninstallKey, false);

            // This exe can only be deleted once it has ended. "rd" leaves the folder alone if anything else is in it.
            Process.Start(new ProcessStartInfo("cmd.exe", "/d /c \"ping -n 3 127.0.0.1 >nul & del \"" + Path.Combine(Dir, UninstallerName) + "\" & rd \"" + Dir + "\"\"")
                { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Path.GetTempPath() });
        }

        // Asks IdleHide to exit, so that it puts back what it hid. Versions before 1.1 can't be asked. If it
        // has to be ended instead, its guard puts things back; and we look ourselves, in case that fails too.
        static void StopApp()
        {
            EventWaitHandle exit;
            if (EventWaitHandle.TryOpenExisting(TrayApp.ExitEventName, out exit))
                using (exit)
                {
                    exit.Set();
                    Wait(AppNames);
                }
            End(AppNames);
            Wait(GuardName);
            End(GuardName);
            HiddenState.Recover();
        }

        static readonly string[] AppNames = { "IdleHide", "IdleHideGlass" }, GuardName = { "IdleHideGuard" };

        static void Wait(string[] names)
        {
            for (int i = 0; i < 50 && Running(names).Count > 0; i++) Thread.Sleep(100);
        }

        static void End(string[] names)
        {
            foreach (var p in Running(names))
                try { p.Kill(); p.WaitForExit(5000); } catch { } // ended by itself
        }

        static List<Process> Running(string[] names)
        {
            var list = new List<Process>();
            int session = Process.GetCurrentProcess().SessionId;
            foreach (var name in names)
                foreach (var p in Process.GetProcessesByName(name)) if (p.SessionId == session) list.Add(p);
            return list;
        }

        static void Put(string path, byte[] data)
        {
            if (File.Exists(path))
            {
                if (path.Equals(Application.ExecutablePath, StringComparison.OrdinalIgnoreCase)) return;
                if (Same(File.ReadAllBytes(path), data)) return;
                Remove(path);
            }
            File.WriteAllBytes(path, data);
        }

        static bool Same(byte[] a, byte[] b)
        {
            if (a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) return false;
            return true;
        }

        // Explorer keeps our DLL loaded. Such a file can't be deleted, but it can be moved out of the way.
        static void Remove(string path)
        {
            if (!File.Exists(path)) return;
            try { File.Delete(path); }
            catch (UnauthorizedAccessException) { MoveAway(path); }
            catch (IOException) { MoveAway(path); }
        }

        static void MoveAway(string path)
        {
            File.Move(path, Path.Combine(Path.GetTempPath(), Path.GetFileName(path) + "." + Guid.NewGuid().ToString("N") + ".old"));
        }
    }

    class SetupForm : Form
    {
        readonly bool remove;
        readonly Bitmap moon = MoonIcon.Render(16, true), bigMoon = MoonIcon.Render(64, true);
        readonly string text;

        public SetupForm(bool remove)
        {
            this.remove = remove;
            bool update = Installer.IsInstalled;
            string version = new Version(Application.ProductVersion).ToString(2);
            Text = remove ? "Remove IdleHide" : "IdleHide " + version + " Setup";
            text = remove ? "This removes IdleHide from your computer."
                : update ? "This updates IdleHide to version " + version + ".\nYour settings are kept."
                : "This installs IdleHide for your account.\nIt lives in the tray, next to the clock.";
            FormBorderStyle = FormBorderStyle.None;
            AutoScaleMode = AutoScaleMode.None;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(360, 170);
            DoubleBuffered = true;
            Icon = MoonIcon.MakeIcon(32, true);

            var option = remove ? new RetroCheck("Also delete my settings", false)
                : new RetroCheck("Start with Windows", !update || Startup.IsEnabled());
            option.SetBounds(96, 82, 200, 18);
            var go = new RetroButton(remove ? "Remove" : update ? "Update" : "Install", false) { Bounds = new Rectangle(172, 130, 84, 26) };
            var cancel = new RetroButton("Cancel", false) { Bounds = new Rectangle(264, 130, 84, 26) };
            var closeBox = new RetroButton("", true) { Bounds = new Rectangle(339, 5, 16, 14) };
            cancel.Click += (s, e) => Close();
            closeBox.Click += (s, e) => Close();
            go.Click += (s, e) =>
            {
                go.Enabled = cancel.Enabled = false;
                Cursor = Cursors.WaitCursor;
                try
                {
                    if (remove) Installer.Uninstall(option.Checked); else Installer.Install(option.Checked);
                    Close();
                }
                catch (Exception ex)
                {
                    MessageBox.Show(this, "That didn't work:\n" + ex.Message, Text);
                    go.Enabled = cancel.Enabled = true;
                    Cursor = Cursors.Default;
                }
            };
            Controls.AddRange(new Control[] { go, cancel, option, closeBox });
            AcceptButton = go;
            CancelButton = cancel;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            Retro.Raised(g, ClientRectangle, false);
            using (var bar = new SolidBrush(Retro.Navy)) g.FillRectangle(bar, 3, 3, Width - 6, 18);
            g.DrawImage(moon, 5, 4, 16, 16);
            Retro.Text(g, Text, Retro.Bold, new Rectangle(25, 3, 300, 18), Color.White, Retro.Middle);
            g.DrawImage(bigMoon, 16, 38, 64, 64);
            Retro.Text(g, text, Retro.Bold, new Rectangle(96, 42, 250, 36), Color.Black, Retro.Wrap);
            g.DrawLine(Pens.Gray, 12, 118, Width - 13, 118);
            g.DrawLine(Pens.White, 12, 119, Width - 13, 119);
        }

        // Lets the title bar drag the window.
        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0xA3 /* WM_NCLBUTTONDBLCLK */) return;
            base.WndProc(ref m);
            if (m.Msg == 0x84 /* WM_NCHITTEST */ && (int)m.Result == 1 /* HTCLIENT */
                && PointToClient(new Point(unchecked((int)m.LParam.ToInt64()))).Y < 21) m.Result = (IntPtr)2; // HTCAPTION
        }
    }
}
