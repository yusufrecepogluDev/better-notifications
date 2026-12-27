using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace BetterNotifications
{
    /// <summary>Tests of who has the keyboard, of pages that misbehave, and of short messages. The island runs without a window, the windows are made up.</summary>
    static partial class Tests
    {
        static void FocusSteps()
        {
            Step("focus", FocusRules); Step("text box emoji", TextBoxEmoji); Step("island run", IslandRuns); Step("bad pages", BadPages); Step("flash", Flashes); Step("log", LogIsPrivate);
        }

        sealed class FakeWorld : IFocusWorld
        {
            public static readonly IntPtr Island = new IntPtr(1), Game = new IntPtr(2), Mail = new IntPtr(3), Desktop = new IntPtr(9);
            public IntPtr Now = Game;
            public HashSet<IntPtr> Gone = new HashSet<IntPtr>(), Refuse = new HashSet<IntPtr>();
            public List<IntPtr> Asked = new List<IntPtr>();
            public IntPtr Self { get { return Island; } }
            public IntPtr Front { get { return Now; } }
            public Point Mouse { get { return At; } }
            public Point At = new Point(-500, -500);
            public bool Ask(IntPtr w) { Asked.Add(w); if (Gone.Contains(w) || Refuse.Contains(w)) return false; Now = w; return true; }
            public bool Usable(IntPtr w) { return !Gone.Contains(w); }
            public IEnumerable<IntPtr> Others() { return new[] { Game, Mail, Desktop }.Where(w => !Gone.Contains(w)); }
        }

        static void FocusRules()
        {
            var w = new FakeWorld(); var f = new IslandFocus(w);
            Eq(true, f.OutsideCloses, "a click outside closes the island");
            Eq("True 1", f.Begin() + " " + w.Now, "a text box gets the keyboard");
            Eq(false, f.OutsideCloses, "while writing it does not: the emoji panel is outside too");
            f.End(); Eq("2 True", w.Now + " " + f.OutsideCloses, "the window before gets it back");

            f.Begin(); w.Gone.Add(FakeWorld.Game); f.End();
            Eq(FakeWorld.Mail, w.Now, "that window is gone: the next one");
            w = new FakeWorld { Now = IntPtr.Zero }; f = new IslandFocus(w);
            f.Begin(); f.End(); Eq(FakeWorld.Game, w.Now, "nobody had it: the next window");
            w = new FakeWorld(); f = new IslandFocus(w); f.Begin(); w.Refuse.Add(FakeWorld.Game); w.Refuse.Add(FakeWorld.Mail); f.End();
            Eq(FakeWorld.Desktop, w.Now, "Windows refuses: on to the next, at last the desktop");

            w = new FakeWorld(); w.Refuse.Add(FakeWorld.Island); f = new IslandFocus(w);
            Eq("False False 2", f.Begin() + " " + f.Typing + " " + w.Now, "Windows does not give it to us: nobody writes");

            w = new FakeWorld(); f = new IslandFocus(w); f.Begin(); w.Now = FakeWorld.Mail; f.Lost(); w.Asked.Clear(); f.End(); f.EndNow();
            Eq("3 0", w.Now + " " + w.Asked.Count, "the user went to another window: nothing is taken from there");
            f.Begin(); w.Now = FakeWorld.Game; w.Asked.Clear(); f.End();
            Eq("2 0", w.Now + " " + w.Asked.Count, "also when we were not told yet");

            Func<int, bool, KeyValuePair<IntPtr, bool>> win = (h, top) => new KeyValuePair<IntPtr, bool>(new IntPtr(h), top);
            Eq("5 7 4 6 9", string.Join(" ", FocusWorld.Order(new List<KeyValuePair<IntPtr, bool>> { win(4, true), win(5, false), win(6, true), win(7, false) }, new IntPtr(9))), "windows that are always on top come after the usual ones, the desktop last");

            // The key that ends it
            w = new FakeWorld(); f = new IslandFocus(w); f.Begin();
            Eq("True False False", f.Down(Keys.Escape) + " " + f.Down(Keys.Escape) + " " + f.Down(Keys.Escape), "a held Esc counts once");
            f.End(); Eq("1 True", w.Now + " " + f.Waiting, "it is still down: its repeats must not reach the game");
            Eq("False 1", f.Down(Keys.Escape) + " " + w.Now, "they stay here");
            f.Up(Keys.Escape); Eq("2 False", w.Now + " " + f.Waiting, "up: the game has the keyboard");
            f.Begin(); f.Down(Keys.Enter); f.End(); f.Down(Keys.A); Eq(FakeWorld.Game, w.Now, "another key does not wait for one whose release was lost");
            f.Begin(); f.Down(Keys.Enter); f.End(); f.Begin(); f.Up(Keys.Enter); Eq("1 True", w.Now + " " + f.Typing, "a new text box in between keeps it");
            f.End(); Eq(FakeWorld.Game, w.Now, "and still knows where it came from");
            f.Begin(); f.Down(Keys.A); f.End(); f.EndNow(); Eq(FakeWorld.Game, w.Now, "an island that goes away does not wait");
            Eq("True True", f.Begin() + " " + (f.Down(Keys.A) && f.Down(Keys.A)), "other keys repeat");
            f.Up(Keys.A); f.End(); f.Begin(); f.Down(Keys.A); f.Down(Keys.Enter); f.End(); f.Up(Keys.A);
            Eq("1 True", w.Now + " " + f.Waiting, "the release of a key pressed before does not count: Enter is still held");
            f.Up(Keys.Enter); Eq(FakeWorld.Game, w.Now, "its own does");
            f.Begin(); f.Down(Keys.ProcessKey); f.End(); f.Up(Keys.A); Eq(FakeWorld.Game, w.Now, "with an input method the release has another name");
            f.Begin(); f.Down(Keys.ShiftKey); f.End(); Eq(FakeWorld.Game, w.Now, "Shift alone is not waited for");
            w.Now = FakeWorld.Island; f.Down(Keys.A); Eq(FakeWorld.Game, w.Now, "a key nobody wants: the keyboard goes away from here");
        }

        static void TextBoxEmoji()
        {
            var t = new IslandTextField { MaxLength = 5, Text = "abcd" };
            t.Char('\uD83C'); Eq("abcd", t.Text, "half an emoji waits for the other half");
            t.Char('\uDF38'); Eq("abcd", t.Text, "there is no room for both, so for neither");
            t.Text = "abc"; t.Char('\uD83C'); t.Char('\uDF38'); Eq("abc\U0001F338", t.Text, "with room it comes whole");
            t.Text = ""; t.Char('\uD83C'); t.Char('x'); t.Char('\uDF38'); Eq("x", t.Text, "lonely halves are dropped");
            t.Insert("a\uD83Cb\uDF38"); Eq("xab", t.Text, "also from the clipboard");

            var box = new Rectangle(10, 10, 300, 32);
            using (var bmp = new Bitmap(320, 60)) using (var g = Graphics.FromImage(bmp))
            {
                var c = new IslandCanvas { G = g };
                t = new IslandTextField { Text = string.Concat(Enumerable.Repeat("word \U0001F338 ", 60)) };
                t.Focused = true;
                t.Draw(c, box, false);
                var w = System.Diagnostics.Stopwatch.StartNew();
                for (int i = 0; i < 100; i++) t.Draw(c, box, false);
                Eq(true, w.ElapsedMilliseconds < 500, "drawing a long text with emoji again is cheap: " + w.ElapsedMilliseconds / 100.0 + " ms");
                w.Restart(); t.PointAt(100, box, 1f, false);
                Eq(true, w.ElapsedMilliseconds < 1500, "a click into it too: " + w.ElapsedMilliseconds + " ms");
                t.Draw(c, box, false); Eq(true, Math.Abs(t.CaretAt.X - 100) <= 12, "and finds the letter");
                t.Focused = false;
            }
        }

        /// <summary>A page that does what it is told to, also the wrong things.</summary>
        sealed class TrialPanel : IslandPanel
        {
            public readonly List<string> Log = new List<string>();
            public readonly IslandTextField Field = new IslandTextField(), Second = new IslandTextField();
            public string Fail = "";
            public bool Files;
            public Action OnClick, OnDragEnd, OnBuild, OnDraw, OnOpened, OnClosed;
            public float High = 120, Most;
            public int Again;
            void Do(string what) { Log.Add(what); if (Fail == what || Fail == "all") throw new InvalidOperationException("private words"); }
            public int Count(string what) { return Log.Count(x => x == what); }
            public override void Start() { Do("Start"); }
            public override void SettingsChanged(Settings s) { Do("SettingsChanged"); }
            public override void Opened() { Do("Opened"); if (OnOpened != null) OnOpened(); }
            public override void Closed() { Do("Closed"); if (OnClosed != null) OnClosed(); }
            public override void Dispose() { Do("Dispose"); }
            public override void DrawIcon(Graphics g, RectangleF r, Color c) { Do("DrawIcon"); }
            public override float Build(PanelLayout l)
            {
                Do("Build"); Most = l.MostHeight;
                l.Field(1, Field, 0, 0, 200, 30); l.Field(2, Second, 0, 34, 200, 30); l.Add(3, 0, 0, 68, 100, 20); l.Slider(4, 0, 0, 90, 200, 20); l.Add(5, 0, 0, 1500, 100, 20);
                if (OnBuild != null) OnBuild();
                return High;
            }
            public override void Draw(IslandCanvas c, PanelLayout l) { Do("Draw"); if (Again > 0) c.Again(Again); if (OnDraw != null) OnDraw(); }
            public override void Click(Item it) { Do("Click"); if (OnClick != null) OnClick(); }
            public override bool TakesFiles { get { return Files; } }
            public override bool Wheel(Item it, int steps) { Do("Wheel"); return true; }
            public override void Drag(Item it, Point at, DragStep step) { Do("Drag" + step); if (step == DragStep.End && OnDragEnd != null) OnDragEnd(); if (Fail == "Drag") throw new InvalidOperationException("private words"); }
            public void Change() { OnChanged(); }
            public void Again_() { Redraw(); }
            public void End() { EndTyping(); }
            public void Shut() { CloseIsland(); }
        }

        sealed class Rig : IDisposable
        {
            public readonly FakeWorld World = new FakeWorld();
            public readonly List<string> Said = new List<string>();
            public readonly Queue<Action> Posted = new Queue<Action>();
            public readonly IslandForm Form;
            public TrialPanel Page = new TrialPanel(), Other = new TrialPanel();
            readonly string dir = Path.Combine(Path.GetTempPath(), "bn-test-" + Guid.NewGuid().ToString("N"));

            public Rig(bool animations = false, Action<TrialPanel> before = null, bool music = false)
            {
                if (before != null) before(Page);
                Form = new IslandForm(new Settings { Island = IslandMode.Compact, IslandMedia = music }, a => Posted.Enqueue(a), Path.Combine(dir, "i.ini"), Path.Combine(dir, "d.dat"), World);
                Form.Complain = Said.Add;
                Form.Registry = new[] { new PanelInfo("outputs", true, () => Page), new PanelInfo("clock", true, () => Other) };
                Form.RunHeadless(animations);
            }
            public Item Item(int id) { return Form.CurrentLayout.Items.Find(i => i.Kind == Kind.Panel && i.Id == id); }
            public int Pump() { int n = 0; while (Posted.Count > 0 && n < 50) { Posted.Dequeue()(); n++; } return n; }
            public void Dispose()
            {
                Form.Dispose();
                System.Threading.Thread.Sleep(20);       // the open page is saved in the background
                try { Directory.Delete(dir, true); } catch (Exception) { }
            }
        }

        static void IslandRuns()
        {
            using (var r = new Rig())
            {
                Eq("Start SettingsChanged", string.Join(" ", r.Page.Log.Where(x => x != "DrawIcon")), "a new page hears the settings once, right after its start");
                r.Form.Open_();
                Eq("Opened Build Draw", string.Join(" ", r.Page.Log.Skip(2).Where(x => x != "DrawIcon")), "opened, then laid out, then drawn");
                Eq(r.Form.CurrentLayout.Size, r.Form.Now, "without animations it is open at once");

                // Writing, and the ways out of it
                r.Form.Type_(r.Item(1));
                Eq("1 True", r.World.Now + " " + r.Page.Field.Focused, "a click into a text box");
                r.Form.Type_(r.Item(2)); Eq("False True", r.Page.Field.Focused + " " + r.Page.Second.Focused, "on to the next one");
                r.Form.Key_(Keys.Escape, true); Eq("False 1", r.Page.Second.Focused + " " + r.World.Now, "Esc ends it");
                r.Form.Key_(Keys.Escape, true); r.Form.Key_(Keys.Escape, false); Eq("2 True", r.World.Now + " " + r.Form.Expanded, "its release gives the keyboard back; the island stays open");
                r.Form.Type_(r.Item(1)); r.Page.End(); Eq("False 2", r.Page.Field.Focused + " " + r.World.Now, "the page can end it");
                r.Form.Type_(r.Item(1)); r.Form.Turn_("clock"); Eq("False 2", r.Page.Field.Focused + " " + r.World.Now, "so does another page");
                r.Form.Turn_("outputs"); r.Form.Type_(r.Item(1)); r.World.Now = FakeWorld.Mail; r.Form.LostKeyboard();
                Eq("False 3 True", r.Page.Field.Focused + " " + r.World.Now + " " + r.Form.ClosingSoon, "a click elsewhere: the other window keeps the keyboard, the island closes");
                r.World.Refuse.Add(FakeWorld.Island); r.Form.Type_(r.Item(1)); Eq(false, r.Page.Field.Focused, "Windows refuses: the box does not look as if it could be written in");
                r.World.Refuse.Clear(); r.Form.Type_(r.Item(1));
                int drawn = r.Page.Count("Draw");
                r.Form.Collapse();
                Eq("3 False", r.World.Now + " " + r.Form.Expanded, "closing gives the keyboard back");
                Eq(drawn, r.Page.Count("Draw"), "a closed page is not drawn again");
                r.Form.Open_(); r.Form.Type_(r.Item(1)); r.Form.Key_(Keys.Enter, true); r.Page.Shut(); Eq("1 True", r.World.Now + " " + r.Form.Keyboard.Waiting, "closed with a key that is still down: it waits");
                r.Form.Hide_(); Eq(FakeWorld.Mail, r.World.Now, "but not if the island disappears");
            }

            using (var r = new Rig(true))
            {
                r.Page.OnClosed = r.Page.Change;       // a page that calls when it should not
                r.Form.Open_(); System.Threading.Thread.Sleep(20);
                int drawn = r.Page.Count("Draw");
                r.Form.Collapse(); r.Page.Change(); r.Page.Again_(); r.Pump();
                Eq(drawn, r.Page.Count("Draw"), "while the island closes, the closed page is only a picture");
                Eq(true, r.Form.NextFrame > 0, "and it goes on closing");
            }

            using (var r = new Rig())
            {
                r.Form.Open_();
                r.Page.Again = 250; r.Page.Again_(); Eq(250, r.Form.NextFrame, "Redraw keeps Again going");
                r.Page.Again = 0; r.Page.Again_(); Eq(0, r.Form.NextFrame, "and stops when it is not asked for");

                r.Form.Press_(r.Item(4)); r.Form.Turn_("clock");
                Eq("DragStart DragEnd Closed", string.Join(" ", r.Page.Log.Where(x => x.StartsWith("Drag") || x == "Closed")), "leaving the page ends a drag, before it is closed");
                r.Form.Turn_("outputs");
                int built = r.Page.Count("Build"); r.Form.Wheel_(r.Item(3), 1); Eq(built + 1, r.Page.Count("Build"), "a wheel that changed something lays the page out again");

                // Asking for changes at the wrong time
                r.Page.OnBuild = r.Page.Change; built = r.Page.Count("Build"); r.Page.Change();
                Eq(built + 1, r.Page.Count("Build"), "from inside Build it is put off");
                Eq(1, r.Pump(), "until after it");
                Eq(built + 2, r.Page.Count("Build"), "and done once, not forever");
                r.Page.OnBuild = null; r.Page.OnDraw = () => { r.Page.Again_(); r.Page.Change(); }; r.Page.Change();
                Eq(true, r.Pump() <= 2, "the same from inside Draw");
                r.Page.OnDraw = r.Page.Shut; r.Page.Change(); Eq(true, r.Form.Expanded, "closing from inside Draw waits too"); r.Pump(); Eq(false, r.Form.Expanded, "and then happens");
                r.Page.OnDraw = null; r.Page.OnOpened = r.Page.Shut; r.Form.Open_(); Eq(false, r.Form.Expanded, "a page may close the island as it opens");
                r.Page.OnOpened = null;

                // Closing the island while the page is being left
                r.Page.OnClosed = r.Page.Shut; r.Form.Open_(); int others = r.Other.Count("Opened");
                r.Form.Turn_("clock"); Eq("False False " + others, r.Form.Expanded + " " + r.Other.IsOpen + " " + r.Other.Count("Opened"), "a page that closes the island as it is left: the next one is not opened");
                Eq(false, r.Form.Ticking, "and no timer is left running");
                r.Page.OnClosed = null; r.Page.OnDragEnd = r.Page.Shut; r.Form.Open_(); r.Form.Press_(r.Item(4)); r.Form.Turn_("clock");
                Eq("False False", r.Form.Expanded + " " + r.Other.IsOpen, "the same at the end of a drag");
                r.Page.OnDragEnd = null;

                // Esc, whatever the page does with it
                r.Form.Open_(); Action fail = () => { throw new InvalidOperationException("private words"); };
                r.Page.Field.Cancelled += fail; r.Form.Type_(r.Item(1)); r.Form.Key_(Keys.Escape, true); r.Form.Key_(Keys.Escape, false);
                Eq("False 2", r.Page.Field.Focused + " " + r.World.Now, "Esc ends writing also when the page fails in it");
                r.Page.Field.Cancelled -= fail; r.Form.Collapse();

                r.Form.FakeRoom = 400; r.Form.Open_(); r.Page.High = 3000; r.Page.Change();
                Eq(true, r.Page.Most > 200 && r.Form.CurrentLayout.Size.Height <= 400, "a page is not taller than the screen, and can ask how tall it may be");
                var low = r.Item(5); Eq(null, r.Form.CurrentLayout.At(new Point(low.Rect.X + 2, low.Rect.Y + 2)), "what does not fit cannot be clicked");
                r.Page.High = float.NaN; r.Page.Change(); Eq(true, r.Form.CurrentLayout.Size.Height > 0 && r.Form.CurrentLayout.Size.Height < 120, "a height that is no number is none");
            }

            // A frame that cannot be drawn must not leave it half open
            using (var r = new Rig(true))
            {
                r.Form.Open_(); r.Form.Collapse();
                int fails = 1; r.Form.FailPaint = () => { if (fails-- > 0) throw new InvalidOperationException("private words"); };
                r.Page.Again_(); r.Form.Kick_();
                Eq(new Size(r.Form.RestNow.Width, r.Form.RestNow.Height), r.Form.Now, "one bad frame: straight to the end");
                Eq(true, r.Said.Count == 1 && !r.Said[0].Contains("private"), "with a word in the log, without the text of the error");
                r.Form.Open_(); fails = 100; r.Form.Kick_();
                Eq("False False", r.Form.Expanded + " " + r.Form.OnScreen, "nothing can be drawn at all: it goes away");
            }
        }

        static void BadPages()
        {
            foreach (string fail in new[] { "Start", "SettingsChanged", "Opened", "Closed", "Dispose", "Build", "Draw", "DrawIcon", "Click", "Wheel", "Drag", "all" })
            {
                Rig r = null;
                try
                {
                    r = new Rig(false, p => p.Fail = fail);
                    r.Form.Open_();
                    if (r.Item(4) != null) { r.Form.Press_(r.Item(4)); r.Form.Wheel_(r.Item(3), 1); }
                    r.Page.Change();
                    Eq(true, r.Form.Expanded, "the island opens with a page that fails in " + fail);
                    r.Form.Turn_("clock"); Eq(true, r.Other.IsOpen, "another page can be reached, " + fail);
                    r.Form.Turn_("outputs"); r.Form.Collapse(); Eq(false, r.Form.Expanded, "and it closes, " + fail);
                }
                finally { if (r != null) r.Dispose(); }
                Eq(true, fail == "Click" || r.Said.Count > 0, "it is in the log, " + fail);
                Eq(true, r.Said.Distinct().Count() == r.Said.Count && r.Said.All(x => x.Contains("InvalidOperationException") && !x.Contains("private")), "once, and only its type, " + fail);
            }
            Exception early = null;
            try { new EarlyPanel(); } catch (Exception ex) { early = ex; }
            Eq(true, early is InvalidOperationException && early.Message.Contains("Start"), "using the island in the constructor says what to do instead");
            using (var r = new Rig())
            {
                r.Form.Registry = r.Form.Registry.Concat(new[] { new PanelInfo("link", true, () => new EarlyPanel()) }).ToArray();
                r.Form.RunHeadless(false); r.Form.Open_();
                Eq(2, r.Form.CurrentLayout.Picker.Length, "a page that cannot be made is left out");
            }
        }

        sealed class EarlyPanel : IslandPanel
        {
            public EarlyPanel() { CloseIsland(); }
            public override float Build(PanelLayout l) { return 0; }
            public override void Draw(IslandCanvas c, PanelLayout l) { }
        }

        static void Flashes()
        {
            var volume = new FlashInfo { Kind = "volume", Glyph = Glyph.Speaker, Text = "100 %", Level = 1 };
            using (var r = new Rig())
            {
                var rest = r.Form.Now;
                Eq(true, r.Form.Flash(volume), "a message on the closed island");
                var wide = r.Form.Now; Eq(true, wide.Width > rest.Width && wide.Height > rest.Height, "makes it larger");
                r.Form.Flash(new FlashInfo { Kind = "volume", Glyph = Glyph.Speaker, Text = "5 %", Level = .05f });
                Eq("5 % " + wide, r.Form.FlashText + " " + r.Form.Now, "the same kind changes in place, without shaking");
                r.Form.Flash(new FlashInfo { Kind = "caps", Glyph = Glyph.Caps, Text = "Caps Lock" });
                Eq("Caps Lock", r.Form.FlashText, "the newest wins"); Eq(true, r.Form.Now.Width < wide.Width, "with a size of its own");
                r.Form.EndFlash_(); Eq(rest + " ", r.Form.Now + " " + r.Form.FlashText, "and back");
                r.Form.Flash(volume); r.Form.Open_();
                Eq("", r.Form.FlashText, "opening the island ends it");
                Eq(false, r.Form.Flash(volume), "an open island shows none");
                r.Form.Collapse(); Eq(rest, r.Form.Now, "nothing of it is left");
                r.Form.Flash(volume); r.Form.Hide_(); Eq("False ", r.Form.Flash(volume) + " " + r.Form.FlashText, "nor does a hidden one");
            }
            using (var r = new Rig(true))
            {
                var rest = r.Form.Now; r.Form.Flash(volume);
                Eq(true, r.Form.Now.Width < rest.Width + 60 && r.Form.NextFrame == 15, "it grows softly");
            }
            using (var r = new Rig(true))
            {
                r.Form.Flash(volume); System.Threading.Thread.Sleep(200); r.Form.Kick_();
                r.Form.Open_();
                Eq("100 % True", r.Form.FlashText + " " + (r.Form.FlashSeen > .9f), "opening during a message: it is still there in the first frame");
                System.Threading.Thread.Sleep(320); r.Form.Kick_(); Eq("", r.Form.FlashText, "and gone once the island is open");
                r.Form.Collapse(); System.Threading.Thread.Sleep(320); r.Form.Kick_();
                r.Form.Flash(volume); System.Threading.Thread.Sleep(200); r.Form.Kick_(); r.Form.Open_(); r.Form.Collapse();
                Eq(true, r.Form.FlashSeen > .5f, "opened and closed at once: it does not vanish in one frame");
                System.Threading.Thread.Sleep(320); r.Form.Kick_(); Eq(r.Form.RestNow + " ", r.Form.Now + " " + r.Form.FlashText, "it is not left behind");
            }
            using (var r = new Rig(false, null, true))
            {
                r.Form.FakeNow = new DateTime(2030, 3, 14, 9, 59, 0); r.Form.ClockTick(); var rest = r.Form.Now;
                r.Form.Flash(volume); var size = r.Form.Now;
                r.Form.Music_(new MediaInfo { AppId = "a", Title = "Song", Artist = "Band", Playing = true });
                Eq("100 % " + size, r.Form.FlashText + " " + r.Form.Now, "music that starts does not disturb a message");
                r.Form.FakeNow = new DateTime(2030, 3, 14, 20, 48, 0); r.Form.ClockTick();
                Eq("100 % " + size, r.Form.FlashText + " " + r.Form.Now, "nor does the clock");
                r.Form.EndFlash_();
                Eq(true, r.Form.FlashText == "" && r.Form.Now == r.Form.RestNow && r.Form.Now.Width > rest.Width, "after it, the island has the size for the music and the new time");
            }
            using (var r = new Rig())
            {
                var rest = r.Form.Now;
                r.Form.Flash(new FlashInfo { Kind = "caps", Text = "Caps Lock", Ms = 300 });
                var wait = System.Diagnostics.Stopwatch.StartNew();
                while (r.Form.FlashText != "" && wait.ElapsedMilliseconds < 3000) { Application.DoEvents(); System.Threading.Thread.Sleep(10); }
                Eq(true, wait.ElapsedMilliseconds >= 250 && wait.ElapsedMilliseconds < 3000 && r.Form.Now == rest, "a message ends by itself");
            }
            Eq("a b c d e ", new FlashInfo { Text = "a\r\nb\tc\nd\u2028e\r" }.Text, "a message is one line");
            Eq("", new FlashInfo { Text = null }.Text, "no text is an empty one");
            foreach (bool rtl in new[] { false, true })
                foreach (float k in new[] { 1f, 1.5f })
                {
                    Rectangle icon, text, bar;
                    var s = FlashLayout.Size(40 * k, true, k, 0);
                    FlashLayout.Place(s, true, k, rtl, out icon, out text, out bar);
                    Eq(true, new[] { icon, text, bar }.All(x => new Rectangle(Point.Empty, s).Contains(x)) && !icon.IntersectsWith(text) && !text.IntersectsWith(bar) && text.Width >= 40 * k, "picture, text and bar have their places");
                    Eq(rtl, icon.X > bar.X, "the other way round in right-to-left");
                }
            Eq(true, FlashLayout.Size(5000, false, 1, 0).Width <= 330, "a long text is cut");
        }

        static void LogIsPrivate()
        {
            string s = "";
            try { try { throw new InvalidOperationException("private words"); } catch (Exception ex) { throw new ArgumentException("more private words", ex); } }
            catch (Exception ex) { s = Log.Describe(ex); }
            Eq(true, s.StartsWith("ArgumentException in Tests.LogIsPrivate") && s.Contains("<- InvalidOperationException in Tests.LogIsPrivate") && !s.Contains("private words"), "an error in the log: kinds and methods, no text");
            Eq("", Log.Describe(null), "nothing to describe");

            Eq(IslandClock.Time, new Settings().IslandClock, "new users see the time");
            Eq("Time Time Time Off", string.Join(" ", new[] { "", "Language=tr", "Island=Sideways", "island = notch" }.Select(x => Settings.Parse(x).IslandClock.ToString())), "a file that says nothing about the island is no choice of the notch");
            Eq("Off Time Time Time", string.Join(" ", new[] { "Island=Notch", "Island=Compact", "Island=Title", "Island=Notch\r\nIslandClock=Time" }.Select(x => Settings.Parse(x).IslandClock.ToString())), "who had chosen the bare notch before keeps it");
            var shape = new Rectangle(1724, 8, 196, 52); var whole = IslandShadow.Whole(shape, 1f);
            Eq(true, whole.Contains(shape) && whole.Right > 1920 && whole.X + whole.Width / 2 == shape.X + shape.Width / 2, "the shadow reaches past the shape on both sides alike; Follow cuts it at the screen");
        }
    }
}
