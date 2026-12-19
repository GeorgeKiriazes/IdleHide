// IdleHideGuard.exe - runs only while IdleHide has things hidden, and brings them back if IdleHide can't:
// because it crashed, was ended, or hangs. IdleHide doesn't hide anything unless this is running.
// Compiled together with IdleHide.cs. Build: src-tap\build.cmd
//   --start <id> <pid> <input>   starts --watch and exits, so that the guard isn't a child of IdleHide and
//                                isn't ended along with it ("End process tree")
//   --watch <id> <pid> <input>   the guard itself
//   --recover                    run by Windows at the next sign-in (RunOnce) if the PC went down meanwhile

using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Windows.Forms;

namespace IdleHide
{
    static class GuardProgram
    {
        const int HangMs = 3000;

        [STAThread]
        static void Main(string[] args)
        {
            try { Environment.CurrentDirectory = AppDomain.CurrentDomain.BaseDirectory; } catch { }
            if (args.Length == 1 && args[0] == "--recover") { HiddenState.Recover(); return; }
            if (args.Length != 4) return;
            if (args[0] == "--start")
                Process.Start(new ProcessStartInfo(Application.ExecutablePath, "--watch " + args[1] + " " + args[2] + " " + args[3]) { UseShellExecute = false });
            else if (args[0] == "--watch") Watch(args[1], int.Parse(args[2]), uint.Parse(args[3]));
        }

        static void Watch(string id, int pid, uint inputAtHide)
        {
            // Everything needed later is read now: the files may be gone by then.
            var state = HiddenState.Load();
            using (var alive = new Mutex(true, Guard.AliveName(id)))
            using (var shown = new EventWaitHandle(false, EventResetMode.ManualReset, Guard.ShownName(id)))
            {
                Process app;
                WaitHandle ended;
                try
                {
                    app = Process.GetProcessById(pid);
                    ended = new ManualResetEvent(false) { SafeWaitHandle = new Microsoft.Win32.SafeHandles.SafeWaitHandle(app.Handle, false) };
                }
                catch { state.Restore(); state.MakeSure(); return; } // gone already

                EventWaitHandle ready;
                if (EventWaitHandle.TryOpenExisting(Guard.ReadyName(id), out ready)) { ready.Set(); ready.Dispose(); }

                var waits = new[] { shown, ended };
                uint lateSince = 0;
                bool restored = false;
                while (true)
                {
                    int i = WaitHandle.WaitAny(waits, 200);
                    if (i == 0) { state.MakeSure(); return; }
                    if (i == 1) { state.Restore(); state.MakeSure(); return; }

                    // The user is back, but IdleHide doesn't react.
                    if (Native.LastInputTick() == inputAtHide && Native.OnOurDesktop()) { lateSince = 0; continue; }
                    uint now = Math.Max(1, Native.GetTickCount());
                    if (lateSince == 0) { lateSince = now; continue; }
                    if (now - lateSince < HangMs) continue;
                    if (!restored)
                    {
                        state.Restore();
                        restored = true;
                        lateSince = now; // it gets one more chance
                        continue;
                    }
                    try
                    {
                        app.Kill();
                        app.WaitForExit(5000);
                        Process.Start(new ProcessStartInfo(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "IdleHide.exe")) { UseShellExecute = false });
                    }
                    catch { }
                    state.MakeSure();
                    return;
                }
            }
        }
    }
}
