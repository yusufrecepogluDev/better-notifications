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
                    QuickSliders, QuickScreens, QuickLate, QuickPower, QuickButtons, QuickAwake, QuickClosed, QuickInIsland, QuickFits })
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
            public List<ScreenNow> Screens = new List<ScreenNow> { new ScreenNow { Level = 60 } };
            public readonly List<string> Did = new List<string>();
            public bool Refuse, Ignore, Sleeps = true, HasOutput = true, HasMic = true;
            public Action RadioHeard, ThemeHeard;
            public Action<int> ScreenHeard, SoundChanged;
            public int Watches;
            sealed class Handle : IDisposable { public Action Gone; public void Dispose() { if (Gone != null) Gone(); Gone = null; } }
            IDisposable Watched(Action gone) { Watches++; return new Handle { Gone = () => { Watches--; gone(); } }; }

            void IQuickRadios.Read(out RadioNow wifi, out RadioNow bt) { wifi = Wifi; bt = Bt; }
            bool IQuickRadios.Set(bool wifi, bool on)
            {
                Did.Add((wifi ? "wifi " : "bt ") + on);
                if (Refuse) return false;
                if (!Ignore) { if (wifi) Wifi.On = on; else Bt.On = on; }
                return true;
            }
            IDisposable IQuickRadios.Watch(Action changed) { RadioHeard = changed; return Watched(() => RadioHeard = null); }
            ThemeNow IQuickTheme.Read() { return Theme; }
            bool IQuickTheme.Set(bool dark)
            {
                Did.Add("dark " + dark);
                if (Refuse) return false;
                if (!Ignore) Theme.AppsDark = Theme.WindowsDark = dark;
                return true;
            }
            IDisposable IQuickTheme.Watch(Action changed) { ThemeHeard = changed; return Watched(() => ThemeHeard = null); }
            ScreenNow[] IQuickScreens.Read() { return Screens.ToArray(); }
            bool IQuickScreens.Set(int index, int percent)
            {
                Did.Add("light " + index + " " + percent);
                if (Refuse) return false;
                if (!Ignore) Screens[index] = new ScreenNow { Level = percent };
                return true;
            }
            IDisposable IQuickScreens.Watch(Action<int> heard) { ScreenHeard = heard; return Watched(() => ScreenHeard = null); }
            bool IQuickSystem.CanSleep { get { return Sleeps; } }
            bool IQuickSystem.Awake(bool on) { Did.Add("awake " + on); return !Refuse; }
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
            public void Click(Item it) { Page.Click(it); Work(); Lay(); }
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
                d.Page.Wheel(d.Level(0), -1); d.Work();
                Eq("light 0 65|60", string.Join(",", d.Pc.Did.ToArray()) + "|" + shown(0), "a step of the wheel; not taken, so shown as it is");
                Eq(true, d.Page.Failed(0), "and said");
                d.Pc.Ignore = false;
                d.Page.Wheel(d.Level(QuickService.MicLevel), 1); d.Work();
                Eq(75, shown(QuickService.MicLevel), "a step down on the microphone");
                d.Pc.ScreenHeard(33);
                Eq(33, shown(0), "the screen's own keys are followed");
                Eq(true, d.Page.Wheel(d.Tile(QuickPanel.Dark), 1) == false, "the wheel elsewhere does nothing");
            }
        }

        static void QuickScreens()
        {
            using (var d = new QuickDesk())
            {
                d.Outer.Screens = new List<ScreenNow> { new ScreenNow { Level = 30 } };
                d.Open();
                d.Work(i => i != 4);       // the outer screens' lane hangs
                Eq(true, d.Says(QuickPanel.Dark) == "Off" && d.Level(0).Enabled && d.Level(QuickService.Volume).Enabled, "a screen that does not answer holds nothing else up");
                Eq(true, d.Level(QuickService.Outer) == null, "it is not there until it answers");
                d.Work(); d.Lay();
                Eq(true, d.Level(QuickService.Outer) != null && (int)Math.Round(d.Page.Shown(QuickService.Outer) * 100) == 30, "then it is");
                d.Pass(1); d.Page.Wheel(d.Level(QuickService.Outer), -1); d.Work();
                Eq("light 0 35", string.Join(",", d.Outer.Did.ToArray()), "set on its own lane, by its own number");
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
                var early = key(2);
                d.Time += TimeSpan.FromMilliseconds(200);
                d.Click(key(2));
                Eq(0, d.Pc.Did.Count, "a double click can not do it");
                Eq(true, d.Page.TickMs > 0 && d.Page.TickMs <= 500, "wakes when the second click counts");
                d.Time += TimeSpan.FromMilliseconds(400); d.Page.Tick();
                Eq(false, Equals(early.Tag, key(2).Tag), "a press from before that does not count at its release");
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
                    f.Press_(off()); f.Release_(off()); d.Work();
                    Eq(1, d.Pc.Did.Count(x => x == "ShutDown"), "a real second click");
                    f.Collapse(); d.Work();
                    Eq(false, f.Ticking, "closed: nothing ticks");
                    Eq(0, d.Pc.Watches, "nor listens");
                }
            }
            finally { try { Directory.Delete(dir, true); } catch (Exception) { } }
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
