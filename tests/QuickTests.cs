using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;

namespace BetterNotifications
{
    /// <summary>The page "quick" with a made-up computer: no setting of the real one is ever changed here.</summary>
    static partial class Tests
    {
        static void QuickTests()
        {
            string lang = Lang.Code;
            var log = Log.Folder;
            try
            {
                foreach (var test in new Action[] { QuickRegistry, QuickPresence, QuickLoading, QuickRadios, QuickDoubleClick, QuickDarkMicAlerts,
                    QuickSliders, QuickScreens, QuickLate, QuickPower, QuickButtons, QuickAwake, QuickClosed, QuickInIsland, QuickSlowClicks, QuickReadFails, QuickOldJobs, QuickReread, QuickAwakeStuck, QuickWhichScreen, QuickSteps, QuickRadioRight, QuickTray, QuickFits })
                {
                    Lang.Use("en");
                    try { test(); }
                    catch (Exception e) { Eq("", e.GetType().Name + " " + e.Message + " " + e.StackTrace, test.Method.Name); }      // the others still run
                }
            }
            finally { Lang.Use(lang); }
        }

        /// <summary>A computer whose every part is made up, and counts what is asked of it.</summary>
        sealed class QuickPc : IQuickRadios, IQuickTheme, IQuickScreens, IQuickSystem, IQuickApp, ISound
        {
            public RadioNow Wifi = new RadioNow { Present = true, On = true }, Bt = new RadioNow { Present = true };
            public ThemeNow Theme = new ThemeNow { Present = true };
            public List<ScreenNow> Screens = new List<ScreenNow> { new ScreenNow { Id = "in", Level = 60 } };
            public readonly List<string> Did = new List<string>();
            public bool Refuse, Ignore, Unreadable, AwakeStuck, Sleeps = true, HasOutput = true, HasMic = true;
            public Action RadioHeard, ThemeHeard;
            public Action<string, int> ScreenHeard;
            public Action<int> SoundChanged;
            public int Watches, Reads;      // Reads: all that was asked of it, however short
            void Reading() { Reads++; if (Unreadable) throw new TimeoutException(); }
            sealed class Handle : IDisposable { public Action Gone; public void Dispose() { if (Gone != null) Gone(); Gone = null; } }
            IDisposable Watched(Action gone) { Watches++; return new Handle { Gone = () => { Watches--; gone(); } }; }

            void IQuickRadios.Read(out RadioNow wifi, out RadioNow bt) { Reading(); wifi = Wifi; bt = Bt; }
            bool IQuickRadios.Set(bool wifi, bool on)
            {
                Did.Add((wifi ? "wifi " : "bt ") + on);
                if (Refuse) return false;
                if (!Ignore) { if (wifi) Wifi.On = on; else Bt.On = on; }
                return true;
            }
            IDisposable IQuickRadios.Watch(Action changed) { Reads++; RadioHeard = changed; return Watched(() => RadioHeard = null); }
            ThemeNow IQuickTheme.Read() { Reads++; return Theme; }
            bool IQuickTheme.Set(bool dark)
            {
                Did.Add("dark " + dark);
                if (Refuse) return false;
                if (!Ignore) Theme.AppsDark = Theme.WindowsDark = dark;
                return true;
            }
            IDisposable IQuickTheme.Watch(Action changed) { Reads++; ThemeHeard = changed; return Watched(() => ThemeHeard = null); }
            ScreenNow[] IQuickScreens.Read() { Reading(); return Screens.ToArray(); }
            bool IQuickScreens.Set(string id, int percent)
            {
                Did.Add("light " + id + " " + percent);
                int index = Screens.FindIndex(s => s.Id == id);
                if (Refuse || index < 0) return false;
                int step = Math.Max(1, Screens[index].Step);
                if (!Ignore) Screens[index] = new ScreenNow { Id = id, Step = Screens[index].Step, Level = percent / step * step };
                return true;
            }
            IDisposable IQuickScreens.Watch(Action<string, int> heard) { Reads++; ScreenHeard = heard; return Watched(() => ScreenHeard = null); }
            bool IQuickSystem.CanSleep { get { return Sleeps; } }
            bool IQuickSystem.Awake(bool on) { Did.Add("awake " + on); return !Refuse && !(AwakeStuck && !on); }
            bool IQuickSystem.Run(QuickAct act) { Did.Add(act.ToString()); return !Refuse; }
            bool IQuickSystem.Open(string uri) { Did.Add("open " + uri); return true; }
            public bool Muted { get; set; }
            public DateTime MutedUntil { get; set; }
            void IQuickApp.Mute(bool on) { Did.Add("alerts " + on); Muted = on; MutedUntil = on ? new DateTime(2030, 3, 14, 22, 47, 0) : DateTime.MaxValue; if (Changed != null) Changed(); }
            public event Action Changed;
            public bool Listened { get { return Changed != null; } }

            // sound: 0 the output, 1 the microphone
            sealed class Device : SoundDevice
            {
                public QuickPc Pc; public int Flow; public Action<float, bool, bool> Heard;
                public override void SetLevel(float v) { Pc.Did.Add("level " + Flow + " " + (int)Math.Round(v * 100)); if (!Pc.Refuse && !Pc.Ignore) Pc.Levels[Flow] = v; }
                public override void SetMuted(bool m) { Pc.Did.Add("mute " + Flow + " " + m); if (!Pc.Refuse && !Pc.Ignore) Pc.Mutes[Flow] = m; }
                public override bool ReadNow(out float level, out bool muted) { level = Pc.Levels[Flow]; muted = Pc.Mutes[Flow]; return true; }
                public override void Dispose() { Pc.Watches--; Pc.Open_[Flow] = null; }
            }
            public float[] Levels = { .5f, .8f };
            public bool[] Mutes = { false, false };
            readonly Device[] Open_ = new Device[2];
            void ISound.Watch(Action<int> changed) { SoundChanged = changed; }
            SoundDevice ISound.Open(int flow, Action<float, bool, bool> heard)
            {
                Reads++;
                if (flow == 0 ? !HasOutput : !HasMic) return null;
                Watches++;
                return Open_[flow] = new Device { Pc = this, Flow = flow, Heard = heard, Level = Levels[flow], Muted = Mutes[flow], Id = "d" + flow };
            }
            void IDisposable.Dispose() { SoundChanged = null; }
            public void Hear(int flow) { Open_[flow].Heard(Levels[flow], Mutes[flow], false); }
        }

        /// <summary>The service and its page over such a computer. Work waits in lanes until it is run; time and timers are ours.</summary>
        sealed class QuickDesk : IDisposable
        {
            public readonly QuickPc Pc = new QuickPc();
            public readonly QuickPc Outer = new QuickPc { Screens = new List<ScreenNow>() };
            public TimeSpan Time = TimeSpan.FromDays(2);
            public readonly List<List<Action>> Lanes = new List<List<Action>>();
            sealed class Due : IDisposable { public TimeSpan At; public Action What; public bool Gone; public void Dispose() { Gone = true; } }
            readonly List<Due> due = new List<Due>();
            public readonly QuickService Service;
            public readonly QuickPanel Page;
            public readonly FakeIsland Island = new FakeIsland();
            readonly Func<int> doubleClick = IslandPanel.DoubleClickTime;
            PanelLayout last;

            public QuickDesk()
            {
                IslandPanel.DoubleClickTime = () => 500;
                Service = new QuickService(a => a(), Pc, Pc, () => Pc, Pc, Outer, Pc, Pc,
                    () => { var q = new List<Action>(); Lanes.Add(q); return q.Add; },
                    () => Time,
                    (ms, what) => { var d = new Due { At = Time + TimeSpan.FromMilliseconds(ms), What = what }; due.Add(d); return d; });
                Page = new QuickPanel(Service) { Host = Island };
            }

            /// <summary>Runs the work that waits, also what that work adds.</summary>
            public void Work(Predicate<int> only = null)
            {
                for (bool more = true; more;)
                {
                    more = false;
                    for (int i = 0; i < Lanes.Count; i++)
                        if ((only == null || only(i)) && Lanes[i].Count > 0) { var a = Lanes[i][0]; Lanes[i].RemoveAt(0); a(); more = true; }
                }
            }
            public int Waiting { get { return Lanes.Sum(l => l.Count); } }
            public int Timers { get { return due.Count(d => !d.Gone); } }

            public void Pass(double seconds)
            {
                var end = Time + TimeSpan.FromSeconds(seconds);
                while (true)
                {
                    var next = due.Where(d => !d.Gone && d.At <= end).OrderBy(d => d.At).FirstOrDefault();
                    if (next == null) break;
                    Time = next.At; next.Gone = true; next.What();
                }
                Time = end;
                Page.Tick();
            }

            public PanelLayout Lay() { last = new PanelLayout(1f, Lang.RightToLeft); Height = Page.Build(last); return last; }
            public float Height;
            public void Open() { Page.IsOpen = true; Page.Opened(); Lay(); }
            public void Close() { Page.IsOpen = false; Page.Closed(); }
            /// <summary>Opened, everything read, and long enough ago that clicks count.</summary>
            public void Ready() { Open(); Work(); Lay(); Pass(1); Lay(); }
            public void Click(Item it) { Page.Press(it); Page.Click(it); Work(); Lay(); }
            public Item Tile(int t) { return Lay().Find(QuickPanel.Tile, t); }
            public Item Level(int target) { return Lay().Find(QuickPanel.Level, target + 2); }
            public Item Power(int i) { return Lay().Find(QuickPanel.PowerKey, i); }
            public string Says(int t) { Lay(); return Page.State(t); }
            public Point At(Item it, float v) { var r = it.Rect; return new Point(r.X + IslandLayout.SliderPad + (int)Math.Round((r.Width - 2 * IslandLayout.SliderPad) * v), r.Y + 2); }

            public void Dispose()
            {
                Page.Dispose(); Service.Dispose();
                IslandPanel.DoubleClickTime = doubleClick;
            }
        }

        static void QuickRegistry()
        {
            var info = IslandPanels.Find("quick");
            int at = Array.IndexOf(IslandPanels.All, info);
            Eq(true, info != null && info.OnByDefault && new Settings().PageOn(info) && IslandPanels.All[at - 1].Key == "hub", "a page after the hub, on by default");
        }

        static void QuickPresence()
        {
            using (var d = new QuickDesk())
            {
                d.Pc.Bt = new RadioNow(); d.Pc.Screens.Clear(); d.Pc.HasMic = false; d.Pc.Sleeps = false;
                d.Ready();
                Eq(true, d.Tile(QuickPanel.Bluetooth) == null && d.Tile(QuickPanel.Mic) == null && d.Level(QuickService.MicLevel) == null && d.Level(0) == null, "what the computer lacks is not there");
                Eq(true, d.Tile(QuickPanel.Wifi) != null && d.Level(QuickService.Volume) != null && d.Power(0) == null && d.Power(1) != null, "what it has is; no sleep where it cannot");
                d.Close(); d.Open();
                Eq(true, d.Tile(QuickPanel.Bluetooth) == null && d.Level(0) == null, "known the next time: no empty place while it reads");
                d.Close();
                d.Pc.Wifi = new RadioNow(); d.Open(); d.Work(); d.Lay();
                Eq(true, d.Lay().Find(QuickPanel.Link, 2) == null && d.Lay().Find(QuickPanel.Link, 0) != null, "no radios: no airplane mode to open");
            }
        }

        static void QuickLoading()
        {
            using (var d = new QuickDesk())
            {
                d.Open();
                Eq("… … … … …", string.Join(" ", new[] { 0, 1, 2, 3 }.Select(t => d.Says(t)).ToArray()) + " " + (d.Level(QuickService.Volume).Enabled ? "on" : "…"), "nothing read: not shown as off");
                d.Pass(1);
                d.Page.Click(d.Tile(QuickPanel.Wifi)); d.Page.Click(d.Tile(QuickPanel.Dark));
                d.Page.Drag(d.Level(QuickService.Volume), d.At(d.Level(QuickService.Volume), 1), DragStep.Start);
                d.Work();
                Eq("", string.Join(",", d.Pc.Did.ToArray()), "and nothing can be pressed");
            }
        }

        static void QuickRadios()
        {
            using (var d = new QuickDesk())
            {
                d.Ready();
                Eq("On · click disconnects", d.Says(QuickPanel.Wifi), "Wi-Fi says what a click does");
                Eq("Off", d.Says(QuickPanel.Bluetooth), "Bluetooth off");
                d.Page.Click(d.Tile(QuickPanel.Wifi));
                Eq("…", d.Says(QuickPanel.Wifi), "on its way");
                d.Page.Click(d.Tile(QuickPanel.Wifi));
                d.Work();
                Eq("wifi False|Off · click to turn on", string.Join(",", d.Pc.Did.ToArray()) + "|" + d.Says(QuickPanel.Wifi), "once, and read back");

                d.Pass(1); d.Pc.Ignore = true;
                d.Click(d.Tile(QuickPanel.Bluetooth));
                Eq("Didn't work", d.Says(QuickPanel.Bluetooth), "Windows said yes but nothing changed");
                Eq(true, d.Page.TickMs > 0, "said for a moment only");
                d.Pass(4);
                Eq("Off", d.Says(QuickPanel.Bluetooth), "then the true state");
                d.Pc.Ignore = false; d.Pc.Refuse = true; d.Pass(1);
                d.Click(d.Tile(QuickPanel.Bluetooth));
                Eq("Didn't work", d.Says(QuickPanel.Bluetooth), "refused");

                d.Pc.Refuse = false; d.Pc.Wifi = new RadioNow { Present = true, Denied = true, On = true }; d.Pc.RadioHeard(); d.Work(); d.Pass(4);
                Eq("Not allowed", d.Says(QuickPanel.Wifi), "Windows does not allow it");
                d.Pc.Did.Clear(); d.Lay(); d.Pass(1); d.Click(d.Tile(QuickPanel.Wifi));
                Eq("open ms-settings:privacy-radios", string.Join(",", d.Pc.Did.ToArray()), "the click shows where it is allowed");
                d.Pc.Wifi = new RadioNow { Present = true, Disabled = true }; d.Pc.RadioHeard(); d.Work();
                Eq("Blocked", d.Says(QuickPanel.Wifi), "switched off by the computer itself");
            }
        }

        static void QuickDoubleClick()
        {
            using (var d = new QuickDesk())
            {
                d.Ready();
                d.Click(d.Tile(QuickPanel.Bluetooth));
                d.Time += TimeSpan.FromMilliseconds(200);
                d.Click(d.Tile(QuickPanel.Bluetooth));
                Eq("bt True", string.Join(",", d.Pc.Did.ToArray()), "the second click of a double click does not turn it back");
                d.Time += TimeSpan.FromMilliseconds(400);
                d.Click(d.Tile(QuickPanel.Bluetooth));
                Eq("bt True,bt False", string.Join(",", d.Pc.Did.ToArray()), "a later one does");

                d.Pass(1); d.Pc.Did.Clear();
                var down = d.Tile(QuickPanel.Bluetooth);
                d.Pc.Bt.On = true; d.Pc.RadioHeard(); d.Work();
                Eq(false, Equals(down.Tag, d.Tile(QuickPanel.Bluetooth).Tag), "changed between press and release: the island drops the click");
                d.Click(d.Tile(QuickPanel.Bluetooth));
                Eq(0, d.Pc.Did.Count, "and a click right after an outside change does nothing");
            }
        }

        static void QuickDarkMicAlerts()
        {
            using (var d = new QuickDesk())
            {
                d.Pc.Theme.AppsDark = true;
                d.Ready();
                Eq("Partly", d.Says(QuickPanel.Dark), "apps dark, Windows light");
                d.Click(d.Tile(QuickPanel.Dark));
                Eq("dark True|On", string.Join(",", d.Pc.Did.ToArray()) + "|" + d.Says(QuickPanel.Dark), "both become dark");
                d.Pc.Theme.AppsDark = d.Pc.Theme.WindowsDark = false; d.Pc.ThemeHeard(); d.Work();
                Eq("Off", d.Says(QuickPanel.Dark), "changed elsewhere: followed");

                d.Pc.Did.Clear(); d.Pass(1);
                d.Click(d.Tile(QuickPanel.Mic));
                Eq("mute 1 True|Muted", string.Join(",", d.Pc.Did.ToArray()) + "|" + d.Says(QuickPanel.Mic), "microphone muted and read back");
                d.Pass(1); d.Pc.Ignore = true; d.Click(d.Tile(QuickPanel.Mic));
                Eq("Didn't work", d.Says(QuickPanel.Mic), "a mute that does not take is not believed");
                d.Pass(4); d.Pc.Ignore = false;
                Eq("Muted", d.Says(QuickPanel.Mic), "the true state");

                d.Pc.Did.Clear();
                Eq("Mute for 1 h", d.Says(QuickPanel.Alerts), "alerts");
                d.Click(d.Tile(QuickPanel.Alerts));
                Eq(true, d.Says(QuickPanel.Alerts).StartsWith("Until ") && d.Pc.Muted, "muted until a time");
                d.Time += TimeSpan.FromMilliseconds(100); d.Click(d.Tile(QuickPanel.Alerts));
                d.Pass(1); d.Click(d.Tile(QuickPanel.Alerts));
                Eq("alerts True,alerts False", string.Join(",", d.Pc.Did.ToArray()), "a double click counts once; a later click ends it");
                d.Pc.Muted = true; d.Pc.MutedUntil = DateTime.MaxValue;
                Eq("Paused", d.Says(QuickPanel.Alerts), "paused from the tray without an end");
            }
        }

        static void QuickSliders()
        {
            using (var d = new QuickDesk())
            {
                d.Ready();
                Func<int, int> shown = t => (int)Math.Round(d.Page.Shown(t) * 100);
                Eq("60 50 80", shown(0) + " " + shown(QuickService.Volume) + " " + shown(QuickService.MicLevel), "read when opened");
                var it = d.Level(QuickService.Volume);
                d.Page.Drag(it, d.At(it, .2f), DragStep.Start);
                d.Page.Drag(it, d.At(it, .3f), DragStep.Move);
                d.Page.Drag(it, d.At(it, .4f), DragStep.Move);
                Eq(40, shown(QuickService.Volume), "follows the mouse");
                d.Work();
                d.Pc.Levels[0] = .9f; d.Pc.Hear(0);
                Eq(40, shown(QuickService.Volume), "nothing moves it while it is held");
                d.Page.Drag(it, d.At(it, .4f), DragStep.End);
                d.Work();
                Eq("level 0 20,level 0 40", string.Join(",", d.Pc.Did.ToArray()), "only the first and the latest are written");
                d.Pc.Levels[0] = .7f; d.Pc.Hear(0);
                Eq(70, shown(QuickService.Volume), "changed elsewhere: followed");

                d.Pc.Did.Clear(); d.Pc.Ignore = true;
                d.Page.Wheel(d.Level(0), -1); d.Work(); d.Pass(1); d.Work();
                Eq("light in 65|60", string.Join(",", d.Pc.Did.ToArray()) + "|" + shown(0), "a step of the wheel; not taken, so shown as it is");
                Eq(true, d.Page.Failed(0), "and said");
                d.Pc.Ignore = false;
                d.Page.Wheel(d.Level(QuickService.MicLevel), 1); d.Work();
                Eq(75, shown(QuickService.MicLevel), "a step down on the microphone");
                d.Pc.ScreenHeard("in", 33);
                Eq(33, shown(0), "the screen's own keys are followed");
                Eq(true, d.Page.Wheel(d.Tile(QuickPanel.Dark), 1) == false, "the wheel elsewhere does nothing");
            }
        }

        static void QuickScreens()
        {
            using (var d = new QuickDesk())
            {
                d.Outer.Screens = new List<ScreenNow> { new ScreenNow { Id = "out", Level = 30 } };
                d.Open();
                d.Work(i => i != 4);       // the outer screens' lane hangs
                Eq(true, d.Says(QuickPanel.Dark) == "Off" && d.Level(0).Enabled && d.Level(QuickService.Volume).Enabled, "a screen that does not answer holds nothing else up");
                Eq(true, d.Level(QuickService.Outer) == null, "it is not there until it answers");
                d.Work(); d.Lay();
                Eq(true, d.Level(QuickService.Outer) != null && (int)Math.Round(d.Page.Shown(QuickService.Outer) * 100) == 30, "then it is");
                d.Pass(1); d.Page.Wheel(d.Level(QuickService.Outer), -1); d.Work();
                Eq("light out 35", string.Join(",", d.Outer.Did.ToArray()), "set on its own lane, by its own number");
                Eq(0, d.Pc.Did.Count, "not the built-in one");
            }
        }

        static void QuickLate()
        {
            using (var d = new QuickDesk())
            {
                d.Pc.Bt = new RadioNow(); d.Pc.Screens.Clear(); d.Pc.HasMic = false;
                d.Open();
                d.Page.MouseOver(true);
                var before = d.Lay().Items.Select(i => i.Id + "/" + i.Index + " " + i.Rect).ToArray();
                float height = d.Height;
                d.Work();
                var after = d.Lay().Items.Select(i => i.Id + "/" + i.Index + " " + i.Rect).ToArray();
                Eq(string.Join(";", before), string.Join(";", after), "answers that come under the mouse move nothing");
                Eq(height, d.Height, "nor change the height");
                Eq("Not available Not available false", d.Says(QuickPanel.Bluetooth) + " " + d.Says(QuickPanel.Mic) + " " + d.Level(0).Enabled.ToString().ToLower(), "what is missing says so meanwhile");
                d.Page.MouseOver(false);
                d.Lay();
                Eq(true, d.Tile(QuickPanel.Bluetooth) == null && d.Level(0) == null && d.Height < height, "arranged once the mouse has left");
                d.Page.Click(d.Tile(QuickPanel.Dark)); d.Work();
                Eq(0, d.Pc.Did.Count, "a click right after things moved does nothing");
                d.Page.Drag(d.Level(QuickService.Volume), d.At(d.Level(QuickService.Volume), 1), DragStep.Start); d.Work();
                Eq(0, d.Pc.Did.Count, "nor a drag");
                d.Pass(1); d.Click(d.Tile(QuickPanel.Dark));
                Eq("dark True", string.Join(",", d.Pc.Did.ToArray()), "later it does");
            }
        }

        static void QuickPower()
        {
            using (var d = new QuickDesk())
            {
                d.Ready();
                Func<int, Item> key = d.Power;
                d.Click(key(2));
                Eq(true, d.Pc.Did.Count == 0 && d.Page.Armed == QuickAct.ShutDown, "the first click only asks");
                d.Time += TimeSpan.FromMilliseconds(200);
                d.Click(key(2));
                Eq(0, d.Pc.Did.Count, "a double click can not do it");
                Eq(5000, d.Page.TickMs, "wakes to go back, counted from the last click");
                d.Time += TimeSpan.FromMilliseconds(400); d.Page.Tick();
                d.Click(key(1));
                Eq(true, d.Pc.Did.Count == 0 && d.Page.Armed == QuickAct.Restart, "another one asks for itself");
                d.Pass(1); d.Click(key(1));
                Eq("Restart", string.Join(",", d.Pc.Did.ToArray()), "the second click does it, once");
                Eq(true, d.Page.Armed == null, "and it is over");
                d.Pc.Did.Clear(); d.Pass(1); d.Click(key(0));
                d.Pass(5.1);
                Eq(true, d.Page.Armed == null, "goes back after 5 s");
                d.Click(key(0)); d.Close(); d.Open(); d.Work(); d.Pass(1);
                Eq(true, d.Page.Armed == null && d.Pc.Did.Count == 0, "and when the page is left");
                d.Click(key(2)); d.Pass(1); d.Click(d.Tile(QuickPanel.Dark));
                Eq(true, d.Page.Armed == null, "a click elsewhere takes it back");
                d.Pc.Did.Clear(); d.Pc.Refuse = true; d.Pass(1); d.Click(key(0)); d.Pass(1); d.Click(key(0));
                Eq("Sleep", string.Join(",", d.Pc.Did.ToArray()), "tried");
                Eq(true, d.Page.Failed(QuickAct.Sleep), "and said when it did not work");
            }
        }

        static void QuickButtons()
        {
            using (var d = new QuickDesk())
            {
                d.Ready();
                d.Click(d.Lay().Find(QuickPanel.Action, 0));
                d.Click(d.Lay().Find(QuickPanel.Action, 2));
                Eq("Lock,Tasks|2", string.Join(",", d.Pc.Did.ToArray()) + "|" + d.Island.Did.Count(x => x == "close"), "lock and task manager at once; the island closes");
                d.Pc.Did.Clear();
                d.Click(d.Lay().Find(QuickPanel.Action, 1));
                Eq(0, d.Pc.Did.Count, "the screenshot waits for the island to be gone");
                d.Close(); d.Pass(1); d.Work();
                Eq("Screenshot", string.Join(",", d.Pc.Did.ToArray()), "then the tool opens");
                d.Pc.Did.Clear(); d.Ready();
                for (int i = 0; i < 3; i++) { d.Click(d.Lay().Find(QuickPanel.Link, i)); }
                Eq("open ms-settings:nightlight,open ms-settings:notifications,open ms-settings:network-airplanemode", string.Join(",", d.Pc.Did.ToArray()), "the rest opens Windows' page");
            }
        }

        static void QuickAwake()
        {
            using (var d = new QuickDesk())
            {
                d.Ready();
                Func<int, Item> chip = i => d.Lay().Find(QuickPanel.Chip, i);
                d.Click(chip(1));
                Eq("awake True|30", string.Join(",", d.Pc.Did.ToArray()) + "|" + d.Service.AwakeMinutes, "for 30 minutes");
                Eq("30 min left", d.Page.AwakeText(), "shown");
                d.Pass(600);
                Eq("20 min left", d.Page.AwakeText(), "counted down");
                d.Close();
                Eq(1, d.Timers, "only its own end is waited for while closed");
                d.Pass(1201);
                Eq("awake True,awake False|0 0", string.Join(",", d.Pc.Did.ToArray()) + "|" + d.Service.AwakeMinutes + " " + d.Timers, "ends on time");
                d.Pc.Did.Clear(); d.Ready();
                d.Click(chip(3));
                Eq("2 h 0 min left", d.Page.AwakeText(), "two hours");
                d.Time += TimeSpan.FromHours(3); d.Service.Check();
                Eq(0, d.Service.AwakeMinutes, "the computer slept past the end: over at once when looked at");
                d.Pass(1); d.Click(chip(4));
                Eq("Until you turn it off", d.Page.AwakeText(), "until switched off");
                Eq(0, d.Timers, "no timer for that");
                d.Pass(100000); Eq(-1, d.Service.AwakeMinutes, "still on");
                d.Click(chip(0));
                Eq("Off 0", d.Page.AwakeText() + " " + d.Service.AwakeMinutes, "off");
                d.Pc.Refuse = true; d.Pass(1); d.Click(chip(4));
                Eq("Didn't work 0", d.Page.AwakeText() + " " + d.Service.AwakeMinutes, "refused: not shown as on");
                d.Pc.Refuse = false; d.Pass(4); d.Click(chip(4)); d.Pc.Did.Clear();
                d.Service.Allow(false);
                Eq("awake False 0", string.Join(",", d.Pc.Did.ToArray()) + " " + d.Service.AwakeMinutes, "the page switched off in the settings: nothing stays awake");
                d.Service.Allow(true); d.Pass(1); d.Click(chip(2)); d.Pc.Did.Clear();
                d.Service.Dispose();
                Eq("awake False", string.Join(",", d.Pc.Did.ToArray()), "nor after the app ends");
            }
        }

        static void QuickClosed()
        {
            using (var d = new QuickDesk())
            {
                d.Open();
                d.Close();
                d.Work();
                Eq("0 0 False", d.Pc.Watches + " " + d.Timers + " " + d.Pc.Listened, "closed before the answers: nothing is left listening");
                Eq(0, d.Page.TickMs, "and nothing ticks");
                d.Ready();
                Eq(true, d.Pc.Watches > 0 && d.Pc.Listened, "open: it listens");
                var heard = d.Pc.RadioHeard;
                d.Close(); d.Work();
                Eq("0 False", d.Pc.Watches + " " + d.Pc.Listened, "closed: it does not");
                heard(); d.Work();
                Eq(0, d.Waiting, "a late event starts nothing");

                d.Ready(); d.Pc.Did.Clear();
                var it = d.Level(QuickService.Volume);
                d.Page.Drag(it, d.At(it, .1f), DragStep.Start);
                d.Page.Drag(it, d.At(it, .3f), DragStep.Move);
                d.Page.Drag(it, d.At(it, .3f), DragStep.End);
                d.Close(); d.Work();
                Eq("level 0 10,level 0 30", string.Join(",", d.Pc.Did.ToArray()), "the last wish is still written");
            }
        }

        static void QuickInIsland()
        {
            string dir = Path.Combine(Path.GetTempPath(), "bn-test-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                using (var d = new QuickDesk())
                using (var f = new IslandForm(new Settings { Island = IslandMode.Compact, IslandMedia = false, IslandDiscord = false, IslandHub = false }, x => x(), Path.Combine(dir, "i.ini"), Path.Combine(dir, "d.dat"), new FakeWorld()))
                {
                    var page = new QuickPanel(d.Service);
                    f.Registry = new[] { new PanelInfo("quick", true, () => page) };
                    f.RunHeadless(false);
                    Eq(0, d.Waiting, "the island closed: nothing is read");
                    f.Open_();
                    d.Work();
                    d.Time += TimeSpan.FromSeconds(1);
                    Func<Item> off = () => f.CurrentLayout.Items.Find(i => i.Id == QuickPanel.PowerKey && i.Index == 2);
                    var it = off();
                    f.Press_(it); f.Release_(it); d.Work();
                    var again = off();
                    f.Press_(again); d.Time += TimeSpan.FromMilliseconds(600); d.Pass(0); page.Tick(); f.Release_(off()); d.Work();
                    Eq(0, d.Pc.Did.Count(x => x == "ShutDown"), "pressed during the pause and let go after it: nothing");
                    d.Time += TimeSpan.FromMilliseconds(600);
                    f.Press_(off()); f.Release_(off()); d.Work();
                    Eq(1, d.Pc.Did.Count(x => x == "ShutDown"), "a real second click");
                    f.Collapse(); d.Work();
                    Eq(false, f.Ticking, "closed: nothing ticks");
                    Eq(0, d.Pc.Watches, "nor listens");
                }
            }
            finally { try { Directory.Delete(dir, true); } catch (Exception) { } }
        }

        /// <summary>The page in a real island, opened and at rest.</summary>
        static void QuickIsland(Action<QuickDesk, IslandForm, QuickPanel> test)
        {
            string dir = Path.Combine(Path.GetTempPath(), "bn-test-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                using (var d = new QuickDesk())
                using (var f = new IslandForm(new Settings { Island = IslandMode.Compact, IslandMedia = false, IslandDiscord = false, IslandHub = false }, x => x(), Path.Combine(dir, "i.ini"), Path.Combine(dir, "d.dat"), new FakeWorld()))
                {
                    var page = new QuickPanel(d.Service);
                    f.Registry = new[] { new PanelInfo("quick", true, () => page) };
                    f.RunHeadless(false);
                    f.Open_(); d.Work(); d.Time += TimeSpan.FromSeconds(1);
                    test(d, f, page);
                }
            }
            finally { try { Directory.Delete(dir, true); } catch (Exception) { } }
        }

        /// <summary>However many clicks follow each other: without a full pause before it, none of them does it.</summary>
        static void QuickSlowClicks()
        {
            var wrong = new List<string>();
            foreach (int held in new[] { 0, 60, 200 })
                foreach (int apart in new[] { 100, 200, 260, 300, 400, 450, 490, 499, 600, 710 })
                    if (held < apart)
                        for (int clicks = 2; clicks <= 6; clicks++)
                            QuickIsland((d, f, page) =>
                            {
                                Func<Item> off = () => f.CurrentLayout.Items.Find(i => i.Id == QuickPanel.PowerKey && i.Index == 2);
                                Action<int> pass = ms =>       // with the page's own ticks
                                {
                                    var end = d.Time + TimeSpan.FromMilliseconds(ms);
                                    while (page.TickMs > 0 && d.Time + TimeSpan.FromMilliseconds(page.TickMs) <= end) { d.Time += TimeSpan.FromMilliseconds(page.TickMs); page.Tick(); }
                                    d.Time = end;
                                };
                                for (int i = 0; i < clicks; i++)
                                {
                                    if (i > 0) pass(apart - held);
                                    f.Press_(off()); pass(held); f.Release_(off()); d.Work();
                                }
                                // the pause runs from one release to the next press; the double click time here is 500 ms
                                int expected = apart - held >= 500 ? clicks / 2 : 0, did = d.Pc.Did.Count(x => x == "ShutDown");
                                if (did != expected) wrong.Add(clicks + " clicks, " + apart + " ms apart, held " + held + ": " + did);
                                if (expected > 0) return;
                                pass(600); f.Press_(off()); f.Release_(off()); d.Work();
                                if (d.Pc.Did.Count(x => x == "ShutDown") != 1) wrong.Add("after a pause it does not work any more: " + clicks + "/" + apart + "/" + held);
                            });
            Eq("", string.Join("; ", wrong.Take(5).ToArray()), "impatient clicks never switch the computer off");
            QuickIsland((d, f, page) =>
            {
                Func<Item> off = () => f.CurrentLayout.Items.Find(i => i.Id == QuickPanel.PowerKey && i.Index == 2);
                f.Press_(off()); f.Release_(off());
                Eq(true, off().Enabled, "the key stays a key while it waits");
                d.Pass(.3); f.Press_(off()); f.Release_(off()); d.Pass(5.1); page.Tick();
                Eq(true, page.Armed == null, "and still goes back after 5 s");
            });
            // A click that misses the key, or a press dragged off it, is no second thought either
            foreach (string between in new[] { "beside", "tile", "dragged off" })
                foreach (double apart in new[] { .1, .26, .4 })
                    QuickIsland((d, f, page) =>
                    {
                        Func<Item> off = () => f.CurrentLayout.Items.Find(i => i.Id == QuickPanel.PowerKey && i.Index == 2);
                        Func<Item> gap = () => new Item { Rect = new Rectangle(off().Rect.X - 6, off().Rect.Y, 4, 4) };
                        Action<Item, Item> click = (down, up) => { f.Press_(down); f.Release_(up); d.Work(); };
                        click(off(), off());
                        d.Pass(between == "dragged off" ? .6 : apart);
                        if (between == "beside") click(gap(), gap());
                        else if (between == "tile") { var t = f.CurrentLayout.Items.Find(i => i.Id == QuickPanel.Tile && i.Index == QuickPanel.Dark); click(t, t); }
                        else click(off(), gap());
                        d.Pass(apart);
                        click(off(), off());
                        Eq(false, d.Pc.Did.Contains("ShutDown"), "not after a click " + between + ", " + apart + " s");
                        d.Pass(.6); click(off(), off());
                        if (between == "dragged off") { d.Pass(.6); click(off(), off()); }       // cancelled: it asks again from the start
                        Eq(true, d.Pc.Did.Contains("ShutDown"), "but after a pause, " + between);
                    });
            // The sound device goes and another comes while the page is open
            QuickIsland((d, f, page) =>
            {
                d.Service.Out.Unread = true;
                d.Pc.SoundChanged(0); d.Work();
                Eq(false, d.Service.Failed(QuickService.Volume), "a level that is read again is not marked as failed any more");
            });
        }

        static void QuickReadFails()
        {
            using (var d = new QuickDesk())
            {
                d.Outer.Screens.Add(new ScreenNow { Id = "out", Level = 30 });
                d.Ready(); d.Close(); d.Work();
                d.Pc.Unreadable = d.Outer.Unreadable = true;
                d.Ready();
                Eq(true, d.Tile(QuickPanel.Wifi) != null && d.Tile(QuickPanel.Bluetooth) != null, "radios that cannot be read now are still there");
                Eq("Didn't work Didn't work", d.Says(QuickPanel.Wifi) + " " + d.Says(QuickPanel.Bluetooth), "and say so");
                Eq(true, d.Level(0) != null && d.Level(QuickService.Outer) != null && d.Page.Failed(0) && d.Page.Failed(QuickService.Outer), "screens too");
                Eq(60, (int)Math.Round(d.Page.Shown(0) * 100), "with the last level known");
                d.Pass(10);
                Eq("Didn't work", d.Says(QuickPanel.Wifi), "an old state is never shown as the present one");
                d.Pc.Unreadable = false; d.Pc.RadioHeard(); d.Work();
                Eq("On · click disconnects", d.Says(QuickPanel.Wifi), "read again: the state is back");
                d.Pass(1); d.Pc.Unreadable = true;
                d.Click(d.Tile(QuickPanel.Bluetooth));
                Eq(true, d.Tile(QuickPanel.Bluetooth) != null && d.Says(QuickPanel.Bluetooth) == "Didn't work", "switched but not read back: it stays, and says so");
            }
            using (var d = new QuickDesk())
            {
                d.Pc.Unreadable = true; d.Ready();
                Eq("Didn't work False", d.Says(QuickPanel.Wifi) + " " + d.Tile(QuickPanel.Wifi).Enabled, "never read: not called missing, nor to be pressed");
            }
        }

        static void QuickOldJobs()
        {
            using (var d = new QuickDesk())
            {
                for (int i = 0; i < 5; i++) { d.Open(); d.Close(); }
                d.Work();
                Eq("0 0", d.Pc.Reads + " " + d.Outer.Reads, "openings that are over ask the computer nothing");
                d.Ready(); d.Pc.Reads = 0;
                d.Page.Click(d.Tile(QuickPanel.Bluetooth)); d.Page.Click(d.Tile(QuickPanel.Dark)); d.Page.Wheel(d.Level(0), -1);
                d.Close(); d.Work();
                Eq("bt True,dark True,light in 65|0", string.Join(",", d.Pc.Did.ToArray()) + "|" + d.Pc.Reads, "what was clicked is still done, but not read back");
            }
        }

        static void QuickReread()
        {
            using (var d = new QuickDesk())
            {
                d.Ready(); d.Pc.Ignore = true;
                d.Page.Wheel(d.Level(0), -1); d.Work();
                Eq("False 65", d.Page.Failed(0) + " " + (int)Math.Round(d.Page.Shown(0) * 100), "not there yet: a slow screen gets a moment");
                d.Pc.Screens[0] = new ScreenNow { Id = "in", Level = 65 }; d.Pass(1); d.Work();
                Eq("False 65", d.Page.Failed(0) + " " + (int)Math.Round(d.Page.Shown(0) * 100), "it followed: nothing failed");
                d.Page.Wheel(d.Level(0), -1); d.Work(); d.Pass(1); d.Work();
                Eq("True 65", d.Page.Failed(0) + " " + (int)Math.Round(d.Page.Shown(0) * 100), "still not: said, with the true level");
                int timers = d.Timers;
                d.Page.Wheel(d.Level(0), -1); d.Work(); d.Close(); d.Work(); d.Pc.Reads = 0; d.Pass(5); d.Work();
                Eq("0 0 0", timers + " " + d.Timers + " " + d.Pc.Reads, "closed: nobody looks again");
            }
        }

        static void QuickAwakeStuck()
        {
            using (var d = new QuickDesk())
            {
                d.Ready(); d.Click(d.Lay().Find(QuickPanel.Chip, 1)); d.Close(); d.Work();
                d.Pc.AwakeStuck = true; d.Pass(1800);
                Eq(30, d.Service.AwakeMinutes, "Windows did not take it back: it is still awake, and says so");
                d.Pc.AwakeStuck = false; d.Pass(61);
                Eq("0 0", d.Service.AwakeMinutes + " " + d.Timers, "tried again a minute later");
                d.Service.SetAwake(-1); d.Pc.AwakeStuck = true; d.Service.StopAwake(); d.Service.Check();
                Eq("-1 1", d.Service.AwakeMinutes + " " + d.Timers, "the same when it had no end");
                d.Pc.AwakeStuck = false; d.Pass(61);
                Eq("0 0", d.Service.AwakeMinutes + " " + d.Timers, "and it ends");
                d.Pc.AwakeStuck = true; d.Service.SetAwake(-1); d.Service.StopAwake(); d.Service.SetAwake(-1); d.Pass(120);
                Eq("-1 0", d.Service.AwakeMinutes + " " + d.Timers, "asked for again meanwhile: it stays on");
                d.Service.StopAwake(); d.Service.Dispose();
                Eq(0, d.Timers, "nothing runs after the app has ended");
            }
        }

        static void QuickWhichScreen()
        {
            using (var d = new QuickDesk())
            {
                d.Pc.Screens.Add(new ScreenNow { Id = "in2", Level = 20 });
                d.Outer.Screens = new List<ScreenNow> { new ScreenNow { Id = "a", Level = 30 }, new ScreenNow { Id = "b", Level = 40 } };
                d.Ready();
                Func<int, int> shown = t => (int)Math.Round(d.Page.Shown(t) * 100);
                d.Pc.ScreenHeard("in2", 25);
                Eq("60 25", shown(0) + " " + shown(1), "a screen's own keys move its own slider");
                d.Pc.ScreenHeard("other", 90);
                Eq("60 25", shown(0) + " " + shown(1), "one that is not shown moves none");
                d.Outer.Screens.RemoveAt(0);       // the first is switched off or does not answer
                d.Page.Wheel(d.Level(QuickService.Outer + 1), -1); d.Work();
                Eq("45", string.Join(",", d.Outer.Screens.Select(s => s.Level.ToString()).ToArray()), "the second is still the second");
                d.Page.Wheel(d.Level(QuickService.Outer), -1); d.Work();
                Eq("45 True", string.Join(",", d.Outer.Screens.Select(s => s.Level.ToString()).ToArray()) + " " + d.Page.Failed(QuickService.Outer), "the one that is gone failed, and no other was touched");
                Eq("30 45", shown(QuickService.Outer) + " " + shown(QuickService.Outer + 1), "nor is another's level shown for it");
            }
        }

        static void QuickSteps()
        {
            using (var d = new QuickDesk())
            {
                d.Pc.Screens[0] = new ScreenNow { Id = "in", Level = 60, Step = 10 };
                d.Ready();
                var it = d.Level(0);
                foreach (var step in new[] { DragStep.Start, DragStep.End }) d.Page.Drag(it, d.At(it, .78f), step);
                d.Work(); d.Pass(1); d.Work();
                Eq("70 False", (int)Math.Round(d.Page.Shown(0) * 100) + " " + d.Page.Failed(0), "rounded to the screen's own step: shown as it is, not failed");
            }
            Eq("10 7 0 0", BuiltInScreens.StepOf(new byte[] { 0, 10, 20, 25, 0, 0 }, 4) + " " + BuiltInScreens.StepOf(new byte[] { 100, 93, 90 }, 3) + " "
                + BuiltInScreens.StepOf(null, 0) + " " + BuiltInScreens.StepOf(new byte[] { 50 }, 1), "the widest gap between two levels");
        }

        static void QuickRadioRight()
        {
            int asked = 0; bool allow = false;
            var r = new RadioRight(() => { asked++; return allow; });
            r.Opened();
            Eq("0 False", asked + " " + r.Refused, "looking asks for nothing");
            r.Ask(); r.Ask();
            Eq("1 True", asked + " " + r.Refused, "asked at the first change, then remembered");
            allow = true; r.Opened();
            Eq(false, r.Refused, "the user may have allowed it since: a refusal ends with the opening");
            r.Ask(); r.Opened(); r.Ask();
            Eq("2 False", asked + " " + r.Refused, "a yes is remembered");
            r.TakenBack();
            Eq(true, r.Refused, "until Windows says otherwise");
            using (var d = new QuickDesk())
            {
                d.Ready(); d.Pc.Refuse = true;
                d.Page.Click(d.Tile(QuickPanel.Bluetooth)); d.Pc.Bt.Denied = true; d.Work();
                Eq("Not allowed", d.Says(QuickPanel.Bluetooth), "refused by the privacy settings: said so at once");
            }
        }

        static void QuickTray()
        {
            using (var d = new QuickDesk())
            {
                var now = new DateTime(2030, 3, 14, 22, 0, 0);
                Eq(true, TrayApp.AwakeItem(null, now) == null && TrayApp.AwakeItem(d.Service, now) == null, "nothing in the tray's menu while nothing keeps it awake");
                d.Service.SetAwake(30); d.Pass(600);
                using (var item = TrayApp.AwakeItem(d.Service, now))
                {
                    Eq("Keeping the PC awake until " + now.AddMinutes(20).ToShortTimeString() + " · click to end", item.Text, "the tray's menu tells until when, without the page");
                    item.PerformClick();
                    Eq("0 0", d.Service.AwakeMinutes + " " + d.Timers, "and ends it");
                }
                d.Service.SetAwake(-1);
                using (var item = TrayApp.AwakeItem(d.Service, now)) Eq("Keeping the PC awake · click to end", item.Text, "without an end");
                d.Service.SetAwake(30); d.Time += TimeSpan.FromHours(1);
                Eq(true, TrayApp.AwakeItem(d.Service, now) == null, "slept past its end: over");
            }
            foreach (var code in Lang.Available.Select(x => x.Key))
            {
                Lang.Use(code);
                // An ending that depends on how the number is spoken cannot be right for all of them
                Eq(false, System.Text.RegularExpressions.Regex.IsMatch(Lang.T("quick.until", "13:05") + " " + Lang.T("tray.awake.until", "13:05"), "05['’]|las 13|alle 13"), code + ": right for every time");
            }
        }

        static void QuickFits()
        {
            const float k = 1.5f;
            var cut = new List<string>();
            foreach (var code in Lang.Available.Select(x => x.Key))
            {
                Lang.Use(code);
                using (var page = new QuickPanel((QuickService)null))
                    foreach (var scene in page.Scenes)
                    {
                        page.Fake(scene);
                        var l = new PanelLayout(k, Lang.RightToLeft);
                        float h = page.Build(l);
                        using (var bmp = new Bitmap(600, (int)(h * k) + 40))
                        using (var g = Graphics.FromImage(bmp)) page.Draw(new IslandCanvas { G = g, K = k, Cut = t => cut.Add(code + " " + scene + ": " + t) }, l);
                    }
            }
            Lang.Use("en");
            foreach (var t in cut.Distinct()) Console.WriteLine("  cut " + t);
            Eq(0, cut.Distinct().Count(), "no text of the page is cut");
        }
    }
}
