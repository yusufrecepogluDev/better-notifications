using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace BetterNotifications
{
    /// <summary>The page "notes". A made-up clock and a folder of its own; no window.</summary>
    static partial class Tests
    {
        static void NotesPageTests()
        {
            JsonFile.Report = m => Reports.Add(m);      // never the real log
            string lang = Lang.Code;
            IslandPanel.DoubleClickTime = () => 200;        // not this computer's
            try
            {
                foreach (var test in new Action[] { NotesTyping, NotesShownIsSaved, NotesList, NotesShort, NotesWrongRow, NotesLoading, NotesSwitch, NotesMidnight, NotesInIsland, NotesLanguages, NotesClickSave, NotesTimeKept, NotesDayShown, NotesDayDropped, NotesOneStep, NotesCut, NotesVeryLong, NotesBlankLines, NotesDrafts, NotesDoubleClick, NotesLoadingQuiet, NotesKeyboard, NotesOldDraft, NotesDraftGone })
                {
                    Lang.Use("en");
                    try { test(); }
                    catch (Exception e) { Eq("", e.GetType().Name, test.Method.Name); }      // the others still run
                }
            }
            finally { Lang.Use(lang); }
        }

        sealed class Pad : IDisposable
        {
            public readonly string Dir = Path.Combine(Path.GetTempPath(), "bn-test-" + Guid.NewGuid().ToString("N"));
            public DateTime Now = Sunday;
            public TimeSpan Uptime = TimeSpan.FromHours(3);
            public TimeZoneInfo Zone = TimeZoneInfo.Utc;
            public NoteService Service;
            public NotesPanel Page;
            public Pad(bool on = true) { Open(on); }
            void Open(bool on)
            {
                Service = new NoteService(Dir, a => a());
                if (on) Service.Switch(true);
                Page = new NotesPanel(Service, () => Zone, () => Now, () => Uptime);
            }
            public void Restart() { Page.Dispose(); Service.Dispose(); Open(true); }
            public void Pass(double seconds) { Now = Now.AddSeconds(seconds); Uptime += TimeSpan.FromSeconds(seconds); }
            public PanelLayout Lay(float most = 2000) { var l = new PanelLayout(1f, Lang.RightToLeft) { MostHeight = most }; Page.Build(l); return l; }
            public void Type(string s) { Page.Field.Text = ""; Page.Field.Insert(s); }
            public void Enter() { Page.Field.Key(Keys.Enter, false, false); }
            public void Add(string s) { Type(s); Lay(); Enter(); }
            public void Press(int id, int index = 0) { Page.Click(Lay().Find(id, index)); }
            public void Tab(int which) { Press(NotesPanel.Tab, which); }
            public string Rows() { Lay(); return string.Join(",", Page.Shown.Select(r => r.Text)); }
            public void Dispose()
            {
                Page.Dispose(); Service.Dispose();
                try { Directory.Delete(Dir, true); } catch (IOException) { }
            }
        }

        static void NotesClickSave()
        {
            using (var d = new Pad())
            {
                d.Add("first");
                d.Type("second tomorrow"); d.Press(NotesPanel.Preview);
                d.Pass(.15);
                d.Press(NotesPanel.Check, 0); d.Press(NotesPanel.Remove, 0);
                Eq("first,second False", d.Rows() + " " + d.Service.Store.Todos[0].Done, "the second click of a double click on the line under the box does nothing to the rows");
                d.Pass(.4); d.Press(NotesPanel.Check, 0);
                Eq(true, d.Service.Store.Todos[0].Done, "a moment later it does");
                d.Add("third tomorrow"); d.Press(NotesPanel.Check, 0);
                Eq(false, d.Service.Store.Todos[0].Done, "after Enter nothing has to settle");
            }
        }

        static void NotesTimeKept()
        {
            using (var d = new Pad())
            {
                d.Add("dentist tomorrow 9:30");
                var t = d.Service.Store.Todos.Single();
                Eq("dentist tomorrow 9:30 2026-12-28", t.Text + " " + (t.Day.HasValue ? t.Day.Value.ToString("yyyy-MM-dd") : "-"), "a time is not thrown away: the words stay, the day is added");
            }
        }

        static void NotesDayShown()
        {
            using (var d = new Pad())
            {
                d.Type(string.Join(" ", Enumerable.Repeat("long", 30)) + " tomorrow"); 
                var line = d.Lay().Find(NotesPanel.Preview);
                string p = d.Page.PreviewText;
                Eq(true, p.StartsWith(Lang.T("rem.tomorrow") + " \u00B7 long") && p.Contains("\u2026") && p.EndsWith(Lang.T("rem.click", "")), "the day comes first and only the text is cut: " + p);
                using (var f = new Font("Segoe UI", 12.5f, FontStyle.Regular, GraphicsUnit.Pixel))
                    Eq(true, TextRun.Measure(p, f) <= line.Rect.Width - 20, "and it fits");
            }
        }

        static void NotesDayDropped()
        {
            using (var d = new Pad())
            {
                d.Type("buy Friday night lights dvd");
                var l = d.Lay();
                Eq(true, l.Find(NotesPanel.DropDay) != null, "a found day can be dropped");
                var before = l.Find(NotesPanel.Preview).Rect.Y;
                d.Press(NotesPanel.DropDay);
                l = d.Lay();
                Eq(Lang.T("rem.click", "buy Friday night lights dvd"), d.Page.PreviewText, "then it is offered as typed");
                Eq(true, l.Find(NotesPanel.DropDay) == null && l.Find(NotesPanel.Preview).Rect.Y == before, "the line stays where it was");
                d.Press(NotesPanel.Preview);
                Eq(0, d.Service.Store.Todos.Count, "a double click on the cross saves nothing");
                d.Page.Field.Insert(" box");
                d.Pass(1); d.Press(NotesPanel.Preview);
                var t = d.Service.Store.Todos.Single();
                Eq("buy Friday night lights dvd box False", t.Text + " " + t.Day.HasValue, "it stays dropped while the text only grows");
                d.Add("call friday");
                Eq(true, d.Service.Store.Todos[1].Day.HasValue, "the next line has its day again");
                d.Type("x friday"); d.Press(NotesPanel.DropDay);
                d.Type("y friday"); d.Lay(); d.Enter();
                Eq(true, d.Service.Store.Todos[2].Day.HasValue, "other words: the day counts again");
            }
        }

        static void NotesOneStep()
        {
            using (var d = new Pad())
            {
                var store = d.Service.Store;
                store.Note = "a";
                string seen = null;
                bool waited = false;
                var other = new System.Threading.Thread(() => seen = store.Note);
                store.ChangeNote(n => { other.Start(); waited = !other.Join(200); return n + "\nb"; });
                other.Join();
                Eq("True a\nb a\nb", waited + " " + seen + " " + store.Note, "read, change and write are one step");
            }
        }

        static void NotesCut()
        {
            using (var d = new Pad())
            {
                d.Tab(1);
                d.Type("short");
                Eq(null, d.Lay().Find(NotesPanel.Full), "nothing to say");
                d.Type(new string('x', 500));
                Eq(true, d.Lay().Find(NotesPanel.Full) != null, "a paste over the limit says so");
                d.Page.Field.Key(Keys.Back, false, false);
                Eq(null, d.Lay().Find(NotesPanel.Full), "until something is taken away");
                d.Page.Field.Insert("y");
                int told = 0; d.Page.Changed += () => told++;
                d.Page.Field.Insert("z");
                Eq(true, told > 0 && d.Lay().Find(NotesPanel.Full) != null, "also when nothing at all fits");
                d.Enter();
                Eq(null, d.Lay().Find(NotesPanel.Full), "gone with the text");
            }
        }

        static void NotesVeryLong()
        {
            using (var d = new Pad())
            {
                var words = string.Join(" ", Enumerable.Repeat("word", 2000));
                d.Service.Store.Note = words;
                d.Service.Store.Add(words, (DateTime?)null);
                foreach (int tab in new[] { 0, 1 })
                {
                    d.Tab(tab); d.Lay();
                    var lines = d.Page.Shown.Single().Lines;
                    Eq(true, lines.Length == 6 && lines[5].EndsWith("\u2026") && lines[5].Length < 80, "a line too long to show is marked as longer, tab " + tab);
                }
            }
        }

        static void NotesBlankLines()
        {
            using (var d = new Pad())
            {
                d.Service.Store.Note = "a\n\nb";
                d.Tab(1); d.Add("c");
                Eq("a\n\nb\nc", d.Service.Store.Note, "blank lines survive an add");
                d.Pass(1); d.Press(NotesPanel.Remove, 1);
                Eq("a\n\nc", d.Service.Store.Note, "and a remove");
                d.Pass(1); d.Press(NotesPanel.Undo);
                Eq("a\n\nb\nc", d.Service.Store.Note, "and an undo");
                Eq("a,b,c", d.Rows(), "they are no rows");
            }
        }

        static void NotesDrafts()
        {
            using (var d = new Pad())
            {
                d.Page.Field.Insert("half a to-do");
                d.Tab(1); d.Page.Field.Insert("half a note");
                d.Page.Dispose();
                d.Service.Switch(false); d.Service.Switch(true);
                d.Page = new NotesPanel(d.Service, () => d.Zone, () => d.Now, () => d.Uptime);
                d.Lay();
                Eq("half a to-do", d.Page.Field.Text, "a draft survives the page going off and on");
                d.Restart(); d.Lay();
                Eq("half a to-do", d.Page.Field.Text, "and an app exit");
                d.Tab(1);
                Eq("half a note", d.Page.Field.Text, "both of them");
                d.Enter(); d.Restart(); d.Tab(1);
                Eq("", d.Page.Field.Text, "a saved one is no draft");
            }
        }

        static void NotesDoubleClick()
        {
            using (var d = new Pad())
            {
                IslandPanel.DoubleClickTime = () => 900;
                try
                {
                    d.Add("a"); d.Add("b"); d.Add("c"); d.Pass(2);
                    d.Press(NotesPanel.Remove, 0);
                    d.Pass(.7); d.Press(NotesPanel.Remove, 0);
                    Eq("b,c", d.Rows(), "Windows' double click time counts when it is longer");
                    d.Pass(.3); d.Press(NotesPanel.Remove, 0);
                    Eq("c", d.Rows(), "after it, clicks count");
                }
                finally { IslandPanel.DoubleClickTime = () => 200; }
            }
        }

        static void NotesLoadingQuiet()
        {
            using (var d = new Pad())
            {
                d.Add("x"); d.Service.Flush(); d.Page.Dispose(); d.Service.Dispose();
                using (new FileStream(Path.Combine(d.Dir, "notes.json"), FileMode.Open, FileAccess.Read, FileShare.None))
                {
                    d.Service = new NoteService(d.Dir, a => a());
                    d.Service.Switch(true);
                    d.Page = new NotesPanel(d.Service, () => d.Zone, () => d.Now, () => d.Uptime);
                    var l = d.Lay();
                    Eq(true, l.Find(NotesPanel.Loading) != null && l.Find(NotesPanel.Empty) == null, "while loading it does not say that there is nothing");
                }
            }
        }

        static void NotesKeyboard()
        {
            using (var d = new Pad())
            using (var f = new IslandForm(new Settings { Island = IslandMode.Compact, IslandMedia = false, IslandDiscord = false, IslandHub = false }, HereOnly(), Path.Combine(d.Dir, "i.ini"), Path.Combine(d.Dir, "d.dat"), new FakeWorld()))
            {
                f.Registry = new[] { new PanelInfo("notes", true, () => d.Page) };
                f.RunHeadless(false);
                f.Open_();
                Action<int> click = id => { var it = f.CurrentLayout.Panel.Find(id); f.Press_(it); f.Release_(it); };
                Func<string> line = () => { using (var b = f.Snapshot()) return d.Page.PreviewText; };
                string day = Lang.T("rem.tomorrow") + " \u00B7 milk";

                d.Page.Field.Insert("milk tomorrow");
                Eq(Lang.T("rem.click", day), line(), "without the keyboard it does not say Enter");
                click(NotesPanel.DropDay);
                Eq(false, d.Page.Field.Focused, "and a click on the cross takes no keyboard");
                d.Pass(1); click(NotesPanel.Preview);
                Eq(1, d.Service.Store.Todos.Count, "a click saves");

                f.Type_(f.CurrentLayout.Panel.Find(NotesPanel.Box));
                d.Page.Field.Insert("milk tomorrow");
                Eq(Lang.T("rem.set", day), line(), "in the box: press Enter");
                click(NotesPanel.DropDay);
                Eq(true, d.Page.Field.Focused, "the cross leaves the keyboard in the box");
                Eq(Lang.T("rem.set", "milk tomorrow"), line(), "so Enter still arrives");
                d.Pass(1); click(NotesPanel.Preview);
                Eq(true, d.Page.Field.Focused && d.Service.Store.Todos.Count == 2, "and so does the line itself");
                d.Page.Field.Insert("x tomorrow");
                d.Page.Field.Key(Keys.Escape, false, false);
                Eq(Lang.T("rem.click", Lang.T("rem.tomorrow") + " \u00B7 x"), line(), "after Esc: click");
                f.Type_(f.CurrentLayout.Panel.Find(NotesPanel.Box));
                d.Pass(1); click(NotesPanel.Tab);
                Eq(false, d.Page.Field.Focused, "any other button ends the typing as before");
            }
        }

        static void NotesOldDraft()
        {
            using (var d = new Pad())
            {
                d.Page.Field.Insert("old to-do");
                d.Tab(1); d.Page.Field.Insert("old note");
                d.Page.Dispose(); d.Service.Dispose();
                using (new FileStream(Path.Combine(d.Dir, "notes.json"), FileMode.Open, FileAccess.Read, FileShare.None))
                {
                    d.Service = new NoteService(d.Dir, a => a());
                    d.Service.Switch(true);
                    d.Page = new NotesPanel(d.Service, () => d.Zone, () => d.Now, () => d.Uptime);
                    d.Lay(); d.Page.Field.Insert("new to-do");
                    d.Tab(1); d.Page.Field.Insert("new note");
                }
                d.Service.Flush(); d.Lay();
                Eq("new note|old note", d.Page.Field.Text + "|" + d.Service.Store.Note, "a saved draft is kept beside what was typed while it could not be read");
                Eq("old to-do", string.Join(",", d.Service.Store.Todos.Select(t => t.Text)), "also the to-do one");
                d.Restart(); d.Lay();
                Eq("new to-do 1 old note", d.Page.Field.Text + " " + d.Service.Store.Todos.Count + " " + d.Service.Store.Note, "once");
            }
        }

        static void NotesDraftGone()
        {
            using (var d = new Pad())
            {
                Func<string, bool> has = what => Directory.GetFiles(d.Dir).Any(f => File.ReadAllText(f).Contains(what));
                d.Add("kept");
                d.Page.Field.Insert("secret"); d.Service.Flush();
                d.Page.Field.Insert(" more"); d.Service.Flush();
                for (int i = d.Page.Field.Text.Length; i > 0; i--) d.Page.Field.Key(Keys.Back, false, false);
                d.Service.Flush();
                Eq(false, has("secret"), "a deleted draft is in no file, the .bak neither");
                Eq(true, File.ReadAllText(Path.Combine(d.Dir, "notes.json.bak")).Contains("kept"), "which is still a copy of the rest");
                d.Tab(1);
                d.Page.Field.Insert("private tomorrow"); d.Service.Flush();
                d.Enter(); d.Service.Flush();
                Eq(false, File.ReadAllText(Path.Combine(d.Dir, "notes.json.bak")).Contains("\"noteDraft\":\"private"), "nor after it was submitted");
                Lang.Use("en");
                Eq(true, Lang.T("island.notes.help").Contains("not yet added"), "the help says that unfinished text is kept");
            }
        }

        static void NotesTyping()
        {
            using (var d = new Pad())
            {
                Eq(true, d.Lay().Find(NotesPanel.Empty) != null && d.Lay().Find(NotesPanel.Box) != null, "an empty page: a box and a line that says so");
                d.Type("buy milk tomorrow"); d.Lay();
                Eq(Lang.T("rem.click", Lang.T("rem.tomorrow") + " \u00B7 buy milk"), d.Page.PreviewText, "the day is shown before saving");
                d.Enter(); d.Lay();
                var t = d.Service.Store.Todos.Single();
                Eq("buy milk 2026-12-28 ", t.Text + " " + t.Day.Value.ToString("yyyy-MM-dd") + " " + d.Page.Field.Text, "saved as shown, box empty");
                Eq(Lang.T("rem.tomorrow"), d.Page.Shown[0].Sub, "the row says the day");
                d.Type("plain line"); d.Lay();
                Eq("", d.Page.PreviewText, "no day, no line under the box");
                d.Enter();
                Eq(false, d.Service.Store.Todos[1].Day.HasValue, "and no day saved");
                d.Add("tomorrow");
                Eq("tomorrow False", d.Service.Store.Todos[2].Text + " " + d.Service.Store.Todos[2].Day.HasValue, "a line that is only a day is a to-do called that");
                d.Add("   ");
                Eq(3, d.Service.Store.Todos.Count, "spaces are nothing");
                Lang.Use("tr");
                d.Add("s\u00FCt al yar\u0131n");
                Eq("s\u00FCt al 2026-12-28", d.Service.Store.Todos[3].Text + " " + d.Service.Store.Todos[3].Day.Value.ToString("yyyy-MM-dd"), "in Turkish");
            }
        }

        static void NotesShownIsSaved()
        {
            using (var d = new Pad())
            {
                d.Now = Sunday.Date.AddHours(23).AddMinutes(59);
                d.Type("call tomorrow"); d.Lay();
                d.Pass(120);        // past midnight: "tomorrow" means another day now
                d.Enter();
                Eq("0 call tomorrow", d.Service.Store.Todos.Count + " " + d.Page.Field.Text, "not what was shown: shown again first");
                d.Lay(); d.Enter();
                Eq("2026-12-29", d.Service.Store.Todos.Single().Day.Value.ToString("yyyy-MM-dd"), "the next Enter saves");
                d.Type("x tomorrow"); d.Lay();
                d.Page.Field.Text = "y friday";
                d.Enter();
                Eq(1, d.Service.Store.Todos.Count, "other text than was shown: show it first");
                d.Type("z tomorrow"); d.Lay(); d.Press(NotesPanel.Preview);
                Eq("z", d.Service.Store.Todos.Last().Text, "a click on the line under the box saves too");
            }
        }

        static void NotesList()
        {
            using (var d = new Pad())
            {
                d.Add("one"); d.Add("two"); d.Add("three");
                Eq("one,two,three", d.Rows(), "in the order given");
                var l = d.Lay();
                Eq(d.Service.Store.Todos[1].Id, l.Find(NotesPanel.Check, 1).Tag as string, "a button knows its entry");
                Eq(false, l.Find(NotesPanel.Undo).Enabled || l.Find(NotesPanel.Clear).Enabled, "nothing to undo or clear");
                d.Press(NotesPanel.Check, 1);
                Eq(true, d.Service.Store.Todos[1].Done, "tick");
                Eq("one,two,three", d.Rows(), "a ticked row stays in its place");
                d.Press(NotesPanel.Check, 1);
                Eq(false, d.Service.Store.Todos[1].Done, "and untick");
                d.Pass(1); d.Press(NotesPanel.Remove, 0);
                Eq("two,three True", d.Rows() + " " + d.Lay().Find(NotesPanel.Undo).Enabled, "remove");
                d.Pass(1); d.Press(NotesPanel.Undo);
                Eq("one,two,three", d.Rows(), "undo puts it back in its place");
                d.Pass(1); d.Press(NotesPanel.Check, 0); d.Press(NotesPanel.Check, 2);
                d.Press(NotesPanel.Clear);
                Eq("two", d.Rows(), "clear ticked ones");
                d.Pass(1); d.Press(NotesPanel.Undo);
                Eq("one,two,three", d.Rows(), "which can be undone");

                for (int i = 0; i < 12; i++) d.Add("n" + i);
                l = d.Lay(300);
                int seen = l.Items.Count(i => i.Id == NotesPanel.Line);
                Eq(true, seen >= 1 && seen < 15 && l.Items.All(i => i.Rect.Bottom <= 300 + 16), "a long list shows what fits: " + seen);
                Eq("n11", d.Page.Shown[d.Page.Shown.Count - 1].Text, "and a new one is in sight");
                Eq(true, d.Page.Wheel(null, -1), "it scrolls");
                int steps = 0; while (d.Page.Wheel(null, -1) && steps < 50) steps++;
                d.Lay(300);
                Eq(0, d.Lay(300).Items.First(i => i.Id == NotesPanel.Line).Index, "to the top");
            }
            using (var d = new Pad())
            {
                d.Service.Store.Add("old", new DateTime(2026, 12, 26));
                d.Service.Store.Add("today", new DateTime(2026, 12, 27));
                d.Service.Store.Add("done old", new DateTime(2026, 12, 1));
                d.Service.Store.SetDone(d.Service.Store.Todos[2].Id, true);
                d.Lay();
                Eq("True False False", string.Join(" ", d.Page.Shown.Select(r => r.Overdue.ToString())), "only what is past and open is overdue");
                Eq(true, d.Page.Shown[0].Sub.StartsWith("Overdue"), "and says so: " + d.Page.Shown[0].Sub);
                d.Service.Store.Add(string.Join(" ", Enumerable.Repeat("long", 39)), (DateTime?)null);
                var l = d.Lay();
                var last = d.Page.Shown.Last();
                Eq(true, last.Lines.Length > 1 && string.Join(" ", last.Lines) == last.Text && l.Find(NotesPanel.Line, 3).Rect.Height > 38, "a long to-do is wrapped, all of it: " + last.Lines.Length);
            }
        }

        static void NotesShort()
        {
            using (var d = new Pad())
            {
                d.Tab(1);
                Eq(true, d.Lay().Find(NotesPanel.Empty) != null && d.Lay().Find(NotesPanel.Clear) == null, "no notes yet, nothing to clear");
                d.Add("wifi is on the fridge"); d.Add("tomorrow 9"); d.Add("x");
                Eq("wifi is on the fridge\ntomorrow 9\nx", d.Service.Store.Note, "a note per line, nothing read into it");
                Eq(0, d.Service.Store.Todos.Count, "and no to-do");
                d.Pass(1); d.Press(NotesPanel.Remove, 1);
                Eq("wifi is on the fridge,x", d.Rows(), "remove");
                d.Pass(1); d.Press(NotesPanel.Undo);
                Eq("wifi is on the fridge,tomorrow 9,x", d.Rows(), "undo");
                Eq(false, d.Lay().Find(NotesPanel.Undo).Enabled, "once");
                d.Page.Field.Insert("half typed");
                d.Tab(0);
                Eq("", d.Page.Field.Text, "each list has its own box");
                d.Page.Field.Insert("half a to-do");
                d.Page.Closed();
                Eq("half a to-do", d.Page.Field.Text, "what is typed survives the island closing");
                d.Tab(1);
                Eq("half typed", d.Page.Field.Text, "and turning to the other list");
                d.Restart();
                d.Tab(1);
                Eq("wifi is on the fridge,tomorrow 9,x", d.Rows(), "saved at exit");

                d.Page.Field.Text = "";
                d.Add(string.Join(" ", Enumerable.Repeat("word", 36)));
                var l = d.Lay();
                Eq(true, d.Page.Shown.Last().Lines.Length > 1 && d.Page.Shown.Last().Lines.Length <= 6, "a long note is wrapped: " + d.Page.Shown.Last().Lines.Length);
                Eq(string.Join(" ", Enumerable.Repeat("word", 36)), string.Join(" ", d.Page.Shown.Last().Lines), "and nothing of it is left out");
                for (int i = 0; i < 9; i++) d.Add(new string((char)('a' + i), 170));
                l = d.Lay(300);
                Eq(true, l.Items.All(i => i.Rect.Bottom <= 300 + 16) && l.Items.Any(i => i.Id == NotesPanel.Line), "tall notes: only what fits");
                Eq(true, d.Page.Shown.Last().Text.StartsWith("i") && l.Items.Any(i => i.Id == NotesPanel.Line && i.Index == d.Page.Shown.Count - 1), "the newest in sight");
            }
        }

        static void NotesWrongRow()
        {
            using (var d = new Pad())
            {
                d.Add("a"); d.Add("b"); d.Add("c");
                d.Pass(1);
                var one = d.Lay().Find(NotesPanel.Remove, 0);
                d.Page.Click(one);
                var next = d.Lay().Find(NotesPanel.Remove, 0);
                d.Pass(.15);
                d.Page.Click(next);
                Eq("b,c", d.Rows(), "a double click on remove does not take the next row");
                d.Pass(.4);
                d.Press(NotesPanel.Remove, 0);
                Eq("c", d.Rows(), "a moment later a click does");
                d.Pass(1);
                var stale = d.Lay().Find(NotesPanel.Remove, 0);
                d.Service.Store.Remove((string)stale.Tag);
                d.Service.Store.Add("d", (DateTime?)null);
                d.Lay(); d.Pass(1);
                d.Page.Click(stale);
                Eq("d", d.Rows(), "a button whose entry is gone does nothing");

                d.Tab(1);
                d.Add("same"); d.Add("same"); d.Add("other");
                d.Pass(1);
                d.Press(NotesPanel.Remove, 0);
                d.Press(NotesPanel.Remove, 0);
                Eq("same,other", d.Rows(), "also with two notes alike");
            }
        }

        static void NotesLoading()
        {
            using (var d = new Pad())
            {
                d.Add("saved");
                d.Tab(1); d.Add("saved note");
                d.Service.Flush();
                d.Page.Dispose(); d.Service.Dispose();
                var held = new FileStream(Path.Combine(d.Dir, "notes.json"), FileMode.Open, FileAccess.Read, FileShare.None);
                NoteService s;
                try
                {
                    s = new NoteService(d.Dir, a => a());
                    s.Switch(true);
                    d.Service = s;
                    d.Page = new NotesPanel(s, () => d.Zone, () => d.Now, () => d.Uptime);
                    Eq(true, s.Store.Loading && d.Lay().Find(NotesPanel.Loading) != null, "held file: the page says so");
                    d.Add("meanwhile");
                    d.Tab(1); d.Add("typed meanwhile");
                }
                finally { held.Dispose(); }
                int told = 0; d.Page.Changed += () => told++;
                s.Flush();
                Eq(true, told > 0 && d.Lay().Find(NotesPanel.Loading) == null, "loaded: the page hears of it");
                Eq("saved note,typed meanwhile", d.Rows(), "both notes");
                d.Tab(0);
                Eq("saved,meanwhile", d.Rows(), "both to-dos");
            }
        }

        static void NotesSwitch()
        {
            using (var d = new Pad(false))
            {
                Eq(true, d.Service.Store == null && !Directory.Exists(d.Dir), "switched off: no file");
                d.Lay(); d.Add("x");
                Eq("x", d.Page.Field.Text, "typed text stays");
                d.Service.Switch(true);
                var store = d.Service.Store;
                d.Add("y");
                d.Service.Switch(false);
                Eq(true, d.Service.Store == null, "off");
                d.Service.Flush();
                Eq(true, File.ReadAllText(Path.Combine(d.Dir, "notes.json")).Contains("\"y\""), "the end of the session saves also while off");
                d.Service.Switch(true);
                Eq(true, ReferenceEquals(store, d.Service.Store), "on again: the same, nothing read anew");
            }
        }

        static void NotesMidnight()
        {
            using (var d = new Pad())
            {
                d.Now = Sunday.Date.AddHours(23).AddMinutes(59);
                d.Service.Store.Add("x", Sunday.Date);
                d.Lay();
                Eq(false, d.Page.Shown[0].Overdue, "today");
                int told = 0; d.Page.Changed += () => told++;
                d.Page.Tick();
                Eq(0, told, "nothing new: nothing is laid out");
                d.Pass(120); d.Page.Tick();
                d.Lay();
                Eq("1 True", told + " " + d.Page.Shown[0].Overdue, "the day turned");
                d.Zone = TimeZoneInfo.CreateCustomTimeZone("minus3", TimeSpan.FromHours(-3), "minus3", "minus3");
                d.Page.Tick(); d.Lay();
                Eq(false, d.Page.Shown[0].Overdue, "the time zone is read anew");
            }
        }

        static void NotesInIsland()
        {
            using (var d = new Pad())
            using (var f = new IslandForm(new Settings { Island = IslandMode.Compact, IslandMedia = false, IslandDiscord = false, IslandHub = false }, HereOnly(), Path.Combine(d.Dir, "i.ini"), Path.Combine(d.Dir, "d.dat"), new FakeWorld()))
            {
                f.Registry = new[] { new PanelInfo("notes", true, () => d.Page) };
                f.RunHeadless(false);
                f.Open_();
                d.Page.Field.Insert("not yet");
                f.Collapse(); f.Open_();
                Eq("not yet", d.Page.Field.Text, "a draft survives the island closing");
                d.Enter();
                using (var b = f.Snapshot()) Eq(true, f.CurrentLayout.Panel.Find(NotesPanel.Line) != null && b.Width > 0, "added and drawn");
                var check = f.CurrentLayout.Panel.Find(NotesPanel.Check);
                f.Press_(check); f.Release_(check);
                Eq(true, d.Service.Store.Todos.Single().Done, "a real press and release reaches the row");
                foreach (var code in new[] { "ar", "tr" })
                    foreach (float k in new[] { 1f, 2f })
                        using (var b = f.Preview(true, "notes", "", IslandMenu.None, new DiscordState { Status = DiscordStatus.Ready }, null, null, k, 0, 0, false))
                        {
                            Lang.Use(code);
                            Eq(true, f.CurrentLayout.Items.All(i => i.Kind == Kind.Page || new Rectangle(Point.Empty, f.CurrentLayout.Size).Contains(i.Rect)), "stays inside, " + code + " " + k);
                        }
            }
        }

        static void NotesLanguages()
        {
            var info = IslandPanels.Find("notes");
            Eq(true, info != null && info.OnByDefault && Array.IndexOf(IslandPanels.All, info) > Array.IndexOf(IslandPanels.All, IslandPanels.Find("reminders")), "a page after reminders, on by default");
            Lang.Use("tr");
            var w = WhenText.ParseDay(Lang.T("notes.hint.todo").Replace("\u00F6rn. ", ""), Sunday, "tr", TimeZoneInfo.Utc);
            Eq("yar\u0131n s\u00FCt al|s\u00FCt al", Lang.T("notes.hint.todo").Replace("\u00F6rn. ", "") + "|" + (w == null ? "" : w.Text), "the Turkish example puts the day first, and it is understood");
            foreach (var code in new[] { "en", "tr" })
            {
                Lang.Use(code);
                Eq(true, WhenText.ParseDay(Lang.T("notes.hint.todo"), Sunday, code, TimeZoneInfo.Utc) != null, "the example shows that a day is understood in " + code);
            }
            foreach (var code in Lang.Available.Select(x => x.Key))
            {
                Lang.Use(code);
                foreach (var scene in new NotesPanel().Scenes)
                {
                    var p = new NotesPanel();
                    p.Fake(scene);
                    var l = new PanelLayout(1f, Lang.RightToLeft);
                    Eq(true, p.Build(l) > 0 && l.Items.Count > 0, "scene " + scene + " in " + code);
                }
            }
        }
    }
}
