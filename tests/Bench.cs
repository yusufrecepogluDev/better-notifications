using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace BetterNotifications
{
    /// <summary>
    /// Measures what the app costs. build.ps1 -Bench
    ///   Bench.exe memory   memory and CPU: in the tray, with Settings open, and after closing it
    ///   Bench.exe app      the app without its single-instance check, paused; takes "open" and "quit" from standard input
    /// </summary>
    static class Bench
    {
        [STAThread]
        static void Main(string[] a)
        {
            Application.EnableVisualStyles();
            if (Ui.SettingsProcess.IsFor(a)) { Ui.SettingsProcess.Run(a); return; }
            Program.GameFirst();
            if (a[0] == "memory") Memory();
            else if (a[0] == "app") App();
        }

        static void App()
        {
            var app = new TrayApp(true);
            app.TogglePause();
            var ui = System.Threading.SynchronizationContext.Current;
            new Thread(() =>
            {
                for (string line; (line = Console.ReadLine()) != null; )
                {
                    string l = line;
                    ui.Post(delegate { if (l == "open") app.OpenSettings(); else app.ExitThread(); }, null);
                }
            }) { IsBackground = true }.Start();
            Application.Run(app);
        }

        static double Cpu() { using (var p = Process.GetCurrentProcess()) return p.TotalProcessorTime.TotalMilliseconds; }

        static void Say(string what)
        {
            using (var p = Process.GetCurrentProcess())
                Console.WriteLine("{0,-34} private {1,6:0.0} MB   working set {2,6:0.0} MB   managed {3,5:0.0} MB   handles {4}   threads {5}",
                    what, p.PrivateMemorySize64 / 1048576.0, p.WorkingSet64 / 1048576.0, GC.GetTotalMemory(false) / 1048576.0, p.HandleCount, p.Threads.Count);
        }

        static void Memory()
        {
            var app = new TrayApp(false);
            app.TogglePause();          // no cards for real notifications while measuring
            Application.DoEvents();
            for (int i = 0; i < 5; i++) Wait(1000);
            Say("tray, settings never opened");
            double c = Cpu(); Wait(20000);
            Console.WriteLine("idle CPU: {0:0.0} ms per second", (Cpu() - c) / 20);
            var ui = typeof(TrayApp).GetField("ui", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
            for (int i = 1; i <= 4; i++)
            {
                var w = Stopwatch.StartNew();
                app.OpenSettings();
                var p = (Process)ui.GetValue(app);
                while (p.MainWindowHandle == IntPtr.Zero && w.ElapsedMilliseconds < 15000) { Wait(20); p.Refresh(); }
                Console.WriteLine("settings window up after {0} ms", w.ElapsedMilliseconds);
                Wait(3000); p.Refresh();
                Console.WriteLine("   its own process: private {0:0.0} MB", p.PrivateMemorySize64 / 1048576.0);
                if (i == 1) Say("settings open");
                p.CloseMainWindow();
                for (int n = 0; n < 100 && !p.HasExited; n++) Wait(50);
                if (!p.HasExited) Console.WriteLine("   DID NOT CLOSE");
                Wait(3000);
                Say("settings closed, time " + i);
            }
            for (int i = 0; i < 5; i++) { app.Test(); Wait(2500); }
            Wait(12000);
            Say("after 5 test cards");
            c = Cpu(); Wait(10000);
            Console.WriteLine("idle CPU: {0:0.0} ms per second", (Cpu() - c) / 10);
            Environment.Exit(0);
        }

        [DllImport("user32.dll")]
        static extern int MsgWaitForMultipleObjectsEx(int n, IntPtr handles, int ms, int wake, int flags);

        /// <summary>Sleeps until there is a message, so timers run as they do in the app and nothing spins.</summary>
        static void Wait(int ms)
        {
            var w = Stopwatch.StartNew();
            for (long left; (left = ms - w.ElapsedMilliseconds) > 0; )
            {
                MsgWaitForMultipleObjectsEx(0, IntPtr.Zero, (int)left, 0x4FF, 4);
                Application.DoEvents();
            }
        }
    }
}
