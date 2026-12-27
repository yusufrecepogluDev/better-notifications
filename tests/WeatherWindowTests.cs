using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace BetterNotifications
{
    /// <summary>The weather page in the real window of the island: real messages for mouse and keys, on a desktop of its own that nobody sees. The web is made up and slow.</summary>
    static partial class Tests
    {
        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern IntPtr CreateDesktop(string name, IntPtr device, IntPtr mode, int flags, uint access, IntPtr security);
        [DllImport("user32.dll", SetLastError = true)] static extern bool SetThreadDesktop(IntPtr desktop);
        [DllImport("user32.dll")] static extern bool CloseDesktop(IntPtr desktop);
        [DllImport("user32.dll", EntryPoint = "PostMessageW")] static extern bool PostInput(IntPtr w, int msg, IntPtr wp, IntPtr lp);

        /// <summary>Runs on a thread of its own, on a desktop that is never on screen.</summary>
        static void Unseen(Action test)
        {
            Exception error = null;
            var t = new Thread(() =>
            {
                IntPtr desk = CreateDesktop("bn-test-" + Guid.NewGuid().ToString("N"), IntPtr.Zero, IntPtr.Zero, 0, 0x10000000, IntPtr.Zero);
                if (desk == IntPtr.Zero || !SetThreadDesktop(desk)) { error = new InvalidOperationException("no hidden desktop"); return; }      // never on the one the user sees
                try { test(); } catch (Exception ex) { error = ex; }
                CloseDesktop(desk);
            });
            t.SetApartmentState(ApartmentState.MTA);       // an STA thread has a window from its start, and then it cannot change its desktop
            t.Start();
            t.Join();
            if (error != null) throw error;
        }

        /// <summary>Windows gives no window on a hidden desktop the keyboard, so who is in front is made up; the rest is real.</summary>
        sealed class UnseenWorld : IFocusWorld
        {
            public Control Island;
            public IntPtr Before = new IntPtr(2), Now = new IntPtr(2);
            public Point At = new Point(-500, -500);
            public IntPtr Self { get { return Island.Handle; } }
            public IntPtr Front { get { return Now; } }
            public Point Mouse { get { return At; } }
            public bool Ask(IntPtr w) { Now = w; return true; }
            public bool Usable(IntPtr w) { return true; }
            public IEnumerable<IntPtr> Others() { return new[] { Before }; }
        }

        sealed class WeatherWindow : IDisposable
        {
            readonly string dir = Path.Combine(Path.GetTempPath(), "bn-test-" + Guid.NewGuid().ToString("N"));
            public readonly UnseenWorld World = new UnseenWorld();
            public readonly IslandForm Form;
            public readonly OverlayForm Overlay = new OverlayForm(new Settings());
            public readonly WeatherService Service;
            public readonly WeatherPanel Page;
            public readonly List<string> Asked = new List<string>(), Said = new List<string>();
            public Func<string, string> Answer = url => url.Contains("/search") ? SearchJson : ForecastJson();
            public int Delay = 150;
            public Settings Settings = new Settings { Island = IslandMode.Compact, IslandMedia = false, IslandDiscord = false, IslandHub = false };
            public TimeSpan Later;       // the service's clock runs this much ahead
            readonly Func<NetRequest, CancellationToken, Task<NetAnswer>> web = Net.Transport;

            /// <summary>As TrayApp.OnUi.</summary>
            void OnUi(Action a) { try { if (!Overlay.IsDisposed) Overlay.BeginInvoke(a); } catch (InvalidOperationException) { } }

            public WeatherWindow(bool overlayReady = true)
            {
                Directory.CreateDirectory(dir);
                Net.Switch(true);
                Net.Transport = async (r, ct) => { lock (Asked) Asked.Add(r.Url); await Task.Delay(Delay, ct).ConfigureAwait(false); return FakeWeb.Ok(Answer(r.Url)); };
                if (overlayReady) GC.KeepAlive(Overlay.Handle);
                Service = new WeatherService(OnUi, p => { Settings.Weather = p; Service.Use(Settings); Form.Update(Settings.Clone()); }, () => TimeSpan.FromMilliseconds(Recent.Ticks()) + Later, () => "TR");       // the made-up weather is in degrees Celsius, wherever this runs
                Form = new IslandForm(Settings.Clone(), OnUi, Path.Combine(dir, "i.ini"), Path.Combine(dir, "d.dat"), World);
                World.Island = Form;
                Form.Complain = Said.Add;
                Page = new WeatherPanel(Service, x => { });
                Form.Registry = new[] { new PanelInfo("weather", true, () => Page) };
                Form.Update(Settings.Clone());
                Form.Open_();
                Wait(500);       // it grows, and what has just appeared takes clicks
            }

            public static void Wait(int ms) { WaitFor(() => false, ms); }
            public static bool WaitFor(Func<bool> what, int ms = 3000)
            {
                var t = Stopwatch.StartNew();
                while (!what()) { if (t.ElapsedMilliseconds > ms) return false; Application.DoEvents(); Thread.Sleep(5); }
                return true;
            }
            public void Send(int msg, long wp, long lp) { PostInput(Form.Handle, msg, (IntPtr)wp, (IntPtr)lp); }
            public void Click(Item it)
            {
                int x = it.Rect.X + it.Rect.Width / 3 + (Form.Now.Width - Form.CurrentLayout.Size.Width) / 2, y = it.Rect.Y + it.Rect.Height / 2;
                long at = (long)y << 16 | (uint)x;
                Send(0x201, 1, at); Send(0x202, 0, at);
                Application.DoEvents();
            }
            /// <summary>A letter as the keyboard sends it, but with the character given, so that it does not depend on the layout of this computer.</summary>
            public void Type(string text) { foreach (char c in text) { Send(0x100, 0xE7, 1); Send(0x102, c, 1); Send(0x101, 0xE7, 0xC0000001); } Application.DoEvents(); }
            public void Down(Keys k, bool again = false) { Send(0x100, (int)k, again ? 0x40000001 : 1); Application.DoEvents(); }
            public void Up(Keys k) { Send(0x101, (int)k, 0xC0000001); Application.DoEvents(); }
            public void Press(Keys k) { Down(k); Up(k); }
            public Item Find(int id, int index = 0) { return Form.CurrentLayout.Panel.Find(id, index); }
            public void Dispose()
            {
                Form.Dispose(); Service.Dispose(); Overlay.Dispose();
                Net.Transport = web;
                try { Directory.Delete(dir, true); } catch (Exception) { }
            }
        }

        static void WeatherWindowTests()
        {
            string lang = Lang.Code;
            try { Lang.Use("en"); Unseen(WeatherWindowSteps); }
            finally { Lang.Use(lang); }
        }

        /// <summary>What the server says to a well-known city: one row is it, the others only begin with its name.</summary>
        const string CityJson = "{\"results\":[{\"name\":\"\u0130stanbul\",\"country\":\"T\",\"latitude\":41.01,\"longitude\":28.95},{\"name\":\"\u0130stanbul Havaliman\u0131\",\"country\":\"T\",\"latitude\":41.2,\"longitude\":28.7},"
            + "{\"name\":\"Istanbul Old Town\",\"country\":\"T\",\"latitude\":41,\"longitude\":28.9}]}";

        static void WeatherWindowSteps()
        {
            foreach (var typed in new[] { "\u0130stanbul", "istanbul", "ISTANBUL", "\u0131stanbul" })
                using (var w = new WeatherWindow { Answer = url => url.Contains("/search") ? CityJson : ForecastJson() })
                {
                    Eq(true, w.Form.CurrentLayout.Panel.Items.Max(i => i.Rect.Bottom) - w.Find(WeatherPanel.Box).Rect.Y <= IslandLayout.S(70, w.Form.CurrentLayout.Panel.K), "typing a city takes little room");
                    w.Click(w.Find(WeatherPanel.Box));
                    Eq("True True", w.Page.Field.Focused + " " + w.Form.Keyboard.Typing, "a click gives the box the keyboard");
                    w.Type(typed);
                    Eq(typed, w.Page.Field.Text, "typed");
                    w.Down(Keys.Enter); w.Down(Keys.Enter, true); w.Down(Keys.Enter, true);
                    Eq(true, WeatherWindow.WaitFor(() => w.Service.Forecast != null), "one Enter leads to the weather");
                    Eq("\u0130stanbul", w.Settings.Weather == null ? "" : w.Settings.Weather.Name, "of the city with that name");
                    Eq(true, w.Find(WeatherPanel.Current) != null && !w.Page.Field.Focused, "shown, and the box is gone");
                    w.Up(Keys.Enter);
                    Eq(w.World.Before, w.World.Now, "the window before has the keyboard again");
                    if (typed != "istanbul") continue;
                    Eq(true, w.Form.CurrentLayout.Panel.Items.Max(i => i.Rect.Bottom) - w.Form.CurrentLayout.Panel.Items.Min(i => i.Rect.Y) <= IslandLayout.S(130, w.Form.CurrentLayout.Panel.K), "the weather is compact");
                    WeatherWindow.Wait(900);
                    Eq(true, w.Form.Expanded, "the mouse is elsewhere: the island stays open for the answer");
                    Eq(true, w.Form.ClosingIn > 3000 && w.Form.ClosingIn <= 5000, "for a while, not for ever");
                }
            using (var w = new WeatherWindow())
            {
                w.Click(w.Find(WeatherPanel.Box)); w.Type("Springfield");
                w.Down(Keys.Enter); w.Up(Keys.Enter); w.Press(Keys.Enter);
                Eq(1, w.Asked.Count, "Enter again on the way does not start all over");
                WeatherWindow.WaitFor(() => w.Service.Found != null);
                Eq("2 False", w.Service.Found.Length + " " + (w.Settings.Weather != null), "two of that name: a list");
                w.Press(Keys.Down); w.Press(Keys.Down); w.Press(Keys.Up); w.Press(Keys.Down);
                Eq("Springfield", w.Page.Field.Text, "the arrows leave the text alone");
                w.Press(Keys.Enter);
                Eq("Canada", w.Settings.Weather == null ? "" : w.Settings.Weather.Area, "the arrows move the mark, Enter chooses it");
            }
            using (var w = new WeatherWindow())
            {
                w.Click(w.Find(WeatherPanel.Box)); w.Type("Springfield");
                w.Down(Keys.Enter);
                WeatherWindow.WaitFor(() => w.Service.Found != null);
                w.Down(Keys.Enter, true); w.Down(Keys.Enter, true);
                Eq("False 1", (w.Settings.Weather != null) + " " + w.Asked.Count, "an Enter that is held down does not choose");
                w.Up(Keys.Enter); w.Press(Keys.Enter);
                Eq("Illinois, United States", w.Settings.Weather == null ? "" : w.Settings.Weather.Area, "the next one chooses the first row");
            }
            using (var w = new WeatherWindow())
            {
                w.Click(w.Find(WeatherPanel.Box)); w.Type("Springfield"); w.Press(Keys.Enter);
                WeatherWindow.WaitFor(() => w.Service.Found != null);
                w.Later += TimeSpan.FromSeconds(1);
                w.Click(w.Find(WeatherPanel.Result, 1));
                Eq("Canada", w.Settings.Weather == null ? "" : w.Settings.Weather.Area, "a click on a row");
            }
            // The answer never gets to this thread
            using (var w = new WeatherWindow(false))
            {
                w.Click(w.Find(WeatherPanel.Box)); w.Type("Springfield"); w.Press(Keys.Enter);
                WeatherWindow.Wait(300);
                Eq(true, w.Service.Searching && w.Form.Ticking, "lost: still searching, but a timer looks after it");
                w.Later += TimeSpan.FromSeconds(13); w.Page.Tick();
                Eq("False True", w.Service.Searching + " " + w.Service.SearchFailed, "never for ever");
                GC.KeepAlive(w.Overlay.Handle);
                w.Press(Keys.Enter);
                Eq(true, WeatherWindow.WaitFor(() => w.Service.Found != null) && w.Asked.Count == 2, "and Enter tries again");
                Eq(0, w.Said.Count, "nothing went wrong in the page");
            }
        }
    }
}
