using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace BetterNotifications
{
    /// <summary>The page "search", with made-up apps and files: nothing real is listed, asked or opened, and no clipboard is touched.</summary>
    static partial class Tests
    {
        static void SearchTests()
        {
            Step("search names", SearchNames); Step("sums", Sums); Step("index questions", IndexQuestions); Step("programs", ProgramFiles);
            Step("search engine", SearchEngine); Step("search opening", SearchOpening); Step("search page", SearchPage); Step("search pictures", SearchPictures); Step("search texts", SearchTexts);
        }

        static Found App(string name) { return new Found { Kind = FoundKind.App, Name = name, Target = "x!" + name }; }
        static Found AFile(string name) { return new Found { Kind = FoundKind.File, Name = name, Target = @"C:\made-up\" + name, Detail = @"C:\made-up" }; }

        static void SearchNames()
        {
            Eq("istanbul istanbul istanbul istanbul", string.Join(" ", new[] { "İstanbul", "ISTANBUL", "ıstanbul", "istanbul" }.Select(SearchMatch.Fold)), "one i for the Turkish four");
            Eq("cagri oge sut", SearchMatch.Fold("ÇAĞRI Öğe Şüt"), "without accents");
            Eq(true, SearchMatch.Fold("Й") != SearchMatch.Fold("Щ") && SearchMatch.Fold("Ключ") == "ключ", "Cyrillic");
            Func<string, string, int> rank = (name, text) => SearchMatch.Rank(SearchMatch.Fold(name), SearchMatch.Fold(text));
            Eq("0 1 2 -1", rank("Calendar", "cal") + " " + rank("My calendar", "CAL") + " " + rank("Vocal", "cal") + " " + rank("Notes", "cal"), "beginning, a word, inside, not there");
            Eq("1 1 2 -1", rank("Local calendar", "cal") + " " + rank("Visual Studio Code", "vis code") + " " + rank("Visual Studio Code", "ode vis") + " " + rank("Visual Studio Code", "vis x"), "a later word counts; several words");
            Eq("0", rank("Işık Ayarları", "isik") + "", "typed without the Turkish letters");
            var best = SearchMatch.Best(new[] { AFile("cal.txt"), App("Vocal"), App("Calendar app"), App("My cal"), App("Calendar"), App("calendar") }, " cal ", 7);
            Eq("Calendar|Calendar app|cal.txt|My cal|Vocal", string.Join("|", best.Select(f => f.Name).ToArray()), "the best first, an app before a file, the same thing once");
            Eq(2, SearchMatch.Best(best, "cal", 2).Count, "no more than asked for");
        }

        static void Sums()
        {
            string lang = Lang.Code;
            Lang.Use("en");
            try
            {
                Func<string, string> of = s => { var v = SumText.Of(s); return v == null ? "-" : SumText.Say(v.Value); };
                foreach (var pair in new[]
                {
                    "12*3,5=42", "12*3.5=42", "1+2*3=7", "(1+2)*3=9", "10/4=2.5", "2^10=1024", "2^3^2=512", "-2^2=-4", "2^-1=0.5", "7-10=-3", "2*-3=-6", "0.1+0.2=0.3", ",5+.5=1", "1 / 3=0.333333333333",
                    "200+10%=220", "200-10%=180", "200*10%=20", "50%=0.5", "10%+10%=0.11", "(5+5)%=0.1", "1.234,5+0=1234.5", "1,234.5+0=1234.5", "1.234.567+1=1234568", "1.234+0=1.234", "3×4=12", "12÷4=3", "3x4=12", "12:4=3", "5−2=3", "9^0.5=3", "\u0661\u0662+1=13",
                }) { int at = pair.LastIndexOf('='); Eq(pair.Substring(at + 1), of(pair.Substring(0, at)), pair.Substring(0, at)); }
                Eq("8", of("5+3="), "an equals sign at the end");
                foreach (var s in new[] { "", "12", "-5", "abc", "1+", "*3", "(1+2", "1+2)", "1/0", "5/(3-3)", "0^-1", "1..2+1", "12.34.5+1", "2 3+1", "x", "3x", "1+alert(1)", "10^400", "99999999999999999999999999999999+1", "()", "%", "1e5+1", "(-8)^0.5" }) Eq("-", of(s), "no sum: " + s);
                Eq("-", of(new string('(', 90) + "1+1" + new string(')', 90)), "too deep");
                Eq("-", of("2" + string.Concat(Enumerable.Repeat("^1", 80).ToArray())), "too deep the other way");
                Eq("12", SumText.Say(SumText.Value("12").Value), "a number alone has a value");
                Lang.Use("tr");
                Eq("2,5", of("10/4"), "written as the language does");
            }
            finally { Lang.Use(lang); }
        }

        static void IndexQuestions()
        {
            Eq("re'' [%][_][[]x]", FileIndex.Pattern("RE' %_[X]").Replace("[eéèêë]", "e"), "signs stand for themselves, a quote cannot end the text");
            Eq(true, FileIndex.Pattern("i") == FileIndex.Pattern("İ") && FileIndex.Pattern("i") == FileIndex.Pattern("ı") && FileIndex.Pattern("i").Contains("ı"), "all four i");
            Eq("щ한\u30AC", FileIndex.Pattern("щ한\u30AC"), "other scripts as they are");
            foreach (var evil in new[] { "' OR 1=1 --", "a'; DROP TABLE x", "''", "'", "\\'", "%' OR 'a' LIKE '%" })
                foreach (var q in FileIndex.Queries(evil))
                {
                    // What is left of the question without its quoted texts must be the same as for a harmless one
                    Func<string, string> bones = x => System.Text.RegularExpressions.Regex.Replace(x, "'(?:[^']|'')*'", "?");
                    var plain = FileIndex.Queries(string.Join(" ", evil.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries).Select(w => "a").ToArray()));
                    Eq(true, plain.Any(p => bones(p) == bones(q)), "nothing gets out of the quotes: " + evil);
                }
            var f = FileIndex.Of("file:C:/made-up/a b/100% #1.txt", 32);
            Eq(@"File|100% #1.txt|C:\made-up\a b|C:\made-up\a b\100% #1.txt", f.Kind + "|" + f.Name + "|" + f.Detail + "|" + f.Target, "the real path");
            Eq(FoundKind.Folder, FileIndex.Of("file:C:/made-up/sub", 16).Kind, "a folder");
            Eq(@"\\server\share\a.txt", FileIndex.Of("file://server/share/a.txt", 0).Target, "on the network");
            Eq(true, FileIndex.Of("file:C:/made-up/a", 2) == null && FileIndex.Of("file:C:/made-up/a", 36) == null && FileIndex.Of("mapi://x/a", 0) == null && FileIndex.Of(null, 0) == null, "neither hidden, nor the system's, nor anything but files");
        }

        static void ProgramFiles()
        {
            foreach (var s in new[] { "a.exe", "a.EXE", "a.bat", "a.cmd", "a.ps1", "a.vbs", "a.js", "a.lnk", "a.url", "a.msi", "a.scr", "a.pdf.exe", "a.exe ", "a.exe.", "a.hta", "a.reg", "a.jar", "a.com", "a.PIF" }) Eq(true, FileNames.IsProgram(@"C:\made-up\" + s), "a program: " + s);
            foreach (var s in new[] { "a.pdf", "a.txt", "a.docx", "a.png", "exe", "a", "a.exe.txt" }) Eq(false, FileNames.IsProgram(@"C:\made-up.exe\" + s), "none: " + s);
        }

        /// <summary>A world whose jobs and clock the test runs by hand.</summary>
        sealed class SearchRig
        {
            public readonly List<Action> Jobs = new List<Action>();
            public readonly List<KeyValuePair<int, Action>> Timers = new List<KeyValuePair<int, Action>>();
            public readonly List<string> Asked = new List<string>(), Opened = new List<string>();
            public List<Found> Files = new List<Found>(), Apps = new List<Found> { App("Calendar"), App("Calculator"), App("Notes") };
            public string Stamp = "1";
            public int Read;
            public bool There = true, Folder;
            public TimeSpan Now = TimeSpan.FromSeconds(100);
            public readonly SearchWorld World;
            public readonly SearchService Service;

            public SearchRig()
            {
                World = new SearchWorld
                {
                    Stamp = () => Stamp, Apps = () => { Read++; return Apps; }, Files = t => { Asked.Add(t); return Files; }, Picture = f => null,
                    IsFile = p => There && !Folder, IsFolder = p => There && Folder, OpenPath = (p, show) => Opened.Add((show ? "show " : "open ") + p),
                    StartApp = (id, done) => { Opened.Add("start " + id); done(true); }, OpenSetting = s => Opened.Add("setting " + s),
                    Work = Jobs.Add, Later = (ms, a) => Timers.Add(new KeyValuePair<int, Action>(ms, a)), Uptime = () => Now,
                };
                Service = new SearchService(a => a(), World);
            }

            public void Job(int i = 0) { var a = Jobs[i]; Jobs.RemoveAt(i); a(); }
            public void Wait() { var all = Timers.ToArray(); Timers.Clear(); foreach (var t in all) t.Value(); }
            public void Drain() { while (Jobs.Count > 0) Job(); }
            public void Settle() { Wait(); Drain(); }
            public string Rows { get { return string.Join("|", Service.Rows.Select(f => f.Name).ToArray()); } }
        }

        static void SearchEngine()
        {
            string lang = Lang.Code;
            Lang.Use("en");
            try
            {
                var r = new SearchRig { Files = new List<Found> { AFile("cal.txt"), AFile("local.txt") } };
                Eq(0, r.Jobs.Count + r.Timers.Count, "made: nothing runs");
                r.Service.Open();
                Eq("1 0", r.Jobs.Count + " " + r.Read, "opened: the apps are read away from the UI thread");
                r.Drain();
                r.Service.Type("c"); r.Service.Type("ca"); r.Service.Type("cal");
                Eq("150 150 150 0", string.Join(" ", r.Timers.Select(t => t.Key.ToString()).ToArray()) + " " + r.Jobs.Count, "each letter waits");
                r.Wait();
                Eq("2 0", r.Jobs.Count + " " + r.Asked.Count, "only the last one is searched for: names, and files");
                Eq(true, r.Service.Busy && r.Service.Stale, "and says that it is busy");
                r.Job();
                Eq("Calendar|Calculator True False", r.Rows + " " + r.Service.Busy + " " + r.Service.Stale, "apps first, without waiting for the files");
                r.Job();
                Eq("Calendar|Calculator|cal.txt|local.txt False cal", r.Rows + " " + r.Service.Busy + " " + string.Join(",", r.Asked.ToArray()), "then the files");

                r.Service.Type("calc"); r.Wait();
                Eq(2, r.Jobs.Count, "names and files again");
                var slow = r.Jobs[1]; r.Jobs.RemoveAt(1);
                r.Drain();
                Eq("Calculator", r.Rows, "of the old files only what still fits stays");
                r.Files = new List<Found> { AFile("notes.txt") };
                r.Service.Type("notes"); r.Wait(); r.Drain();
                Eq("Notes True", r.Rows + " " + r.Service.Busy, "a second question waits for the slow one");
                slow();
                Eq("Notes True", r.Rows + " " + r.Service.Busy, "a late answer changes nothing");
                r.Drain();
                Eq("Notes|notes.txt False", r.Rows + " " + r.Service.Busy, "then the newest text is asked for");
                Eq("cal,calc,notes", string.Join(",", r.Asked.ToArray()), "one question for each");

                r.Service.Type("display"); r.Files = null; r.Settle();
                Eq("Display True", r.Rows + " " + r.Service.NoFiles, "a settings page; no index: no files, and it is known");
                r.Files = new List<Found>();
                r.Service.Type("n"); r.Settle();
                Eq(4, r.Asked.Count, "one letter is no question for the index");
                r.Service.Type("no"); r.Service.Now();
                Eq(true, r.Jobs.Count == 2, "without waiting, when asked to");
                r.Wait();
                Eq(2, r.Jobs.Count, "and not twice");
                r.Drain();

                r.Service.Type("cale"); r.Wait();
                r.Service.Close();
                r.Drain(); r.Wait();
                Eq("|0|0", r.Rows + "|" + r.Jobs.Count + "|" + r.Timers.Count, "closed: late answers are dropped and nothing runs");
                r.Service.Open(); r.Drain();
                Eq(1, r.Read, "opened again: the same folders, the list is kept");
                r.Service.Close(); r.Stamp = "2"; r.Service.Open(); r.Drain();
                Eq(2, r.Read, "the folders changed: read again");
                r.Service.Close(); r.Now += TimeSpan.FromHours(1); r.Service.Open();
                r.Service.Type("new"); r.Apps = new List<Found> { App("New one") };
                var read = r.Jobs[0]; r.Jobs.RemoveAt(0);
                r.Settle();
                Eq("", r.Rows, "old after a while: read again");
                read(); r.Drain();
                Eq("New one", r.Rows, "and what is typed is looked for in the new list");

                var early = new SearchRig();
                early.Service.Open(); early.Service.Type("cal"); early.Wait();
                read = early.Jobs[0]; early.Jobs.RemoveAt(0); early.Drain();
                Eq(true, early.Service.Rows.Count == 0 && early.Service.Busy, "the apps are not read yet: busy, not empty");
                read(); early.Drain();
                Eq("Calendar|Calculator False", early.Rows + " " + early.Service.Busy, "they come by themselves");
            }
            finally { Lang.Use(lang); }
        }

        static void SearchOpening()
        {
            var r = new SearchRig();
            Func<Found, bool, string> open = (f, folder) => { r.Opened.Clear(); bool? ok = null; r.Service.Open(f, folder, x => ok = x); r.Drain(); return string.Join(",", r.Opened.ToArray()) + " " + ok; };
            Eq(@"open C:\made-up\a.txt True", open(AFile("a.txt"), false), "a file opens");
            Eq(@"show C:\made-up\a.txt True", open(AFile("a.txt"), true), "or is shown in its folder");
            Eq(@"show C:\made-up\setup.exe True", open(AFile("setup.exe"), false), "a program found as a file is only shown");
            Eq(@"show C:\made-up\a.ps1 True", open(new Found { Kind = FoundKind.Folder, Name = "a.ps1", Target = @"C:\made-up\a.ps1" }, false), "also when it was a folder in the index");
            r.Folder = true;
            Eq(@"open C:\made-up\dir.exe True", open(new Found { Kind = FoundKind.Folder, Name = "dir.exe", Target = @"C:\made-up\dir.exe" }, false), "a folder opens whatever its name");
            r.Folder = false; r.There = false;
            Eq(" False", open(AFile("a.txt"), false), "gone: said, not opened");
            r.There = true;
            Eq("start x!Notes True", open(App("Notes"), false), "an app by its id");
            Eq(@"open C:\made-up\Menu.lnk True", open(new Found { Kind = FoundKind.App, Name = "Menu", Target = @"C:\made-up\Menu.lnk" }, false), "a Start menu shortcut");
            Eq("setting ms-settings:sound True", open(new Found { Kind = FoundKind.Setting, Name = "Sound", Target = "ms-settings:sound" }, false), "a settings page");
            r.Opened.Clear();
            r.Service.Open(AFile("a.txt"), false, x => { }); r.Service.Open(AFile("a.txt"), false, x => { });
            r.Drain();
            Eq(1, r.Opened.Count, "a second try while the first is under way does nothing");
            Eq(true, SearchService.Settings.All(s => System.Text.RegularExpressions.Regex.IsMatch(s, "^[a-z-]+:[a-z]+$")) && SearchService.Settings.Select(s => s.Split(':')[1]).Distinct().Count() == SearchService.Settings.Length, "the settings pages are fixed addresses");
            foreach (var s in SearchService.Settings) Eq(false, Lang.T("set." + s.Split(':')[1]).StartsWith("set."), "it has a name: " + s);
        }

        static void SearchPage()
        {
            string lang = Lang.Code;
            Lang.Use("en");
            var was = IslandPanel.DoubleClickTime;
            IslandPanel.DoubleClickTime = () => 500;
            try
            {
                var info = IslandPanels.Find("search");
                Eq(true, info.OnByDefault && new Settings().PageOn(info), "on by default");
                var r = new SearchRig { Files = new List<Found> { AFile("cal.txt") } };
                var fake = new FakeClipboard();
                var host = new Island1 { Settings = new Settings(), CaptureProtected = true };
                var page = new SearchPanel(r.Service, new ClipOut(a => a(), fake, a => a(), ms => { }), () => r.Now) { Host = host };
                page.Start(); page.SettingsChanged(host.Settings); page.IsOpen = true; page.Opened(); r.Drain();
                PanelLayout lay = null;
                Func<PanelLayout> build = () => { lay = new PanelLayout(1f, false); page.Build(lay); return lay; };
                Action draw = () => Draws(page, build());
                Func<string> rows = () => string.Join("|", build().Items.Where(i => i.Id == SearchPanel.RowId).Select(i => ((Found)i.Tag).Name).ToArray());
                Action<string> type = s => { foreach (char c in s) page.Field.Char(c); draw(); };
                Action<Keys> key = k => { page.Field.Key(k, false, false); draw(); };

                draw();
                Eq("1", build().Items.Count + "", "empty: only the box");
                type("cal");
                Eq(true, build().Items.Any(i => i.Id == SearchPanel.Status && (string)i.Tag == "Searching\u2026"), "searching, not empty");
                r.Settle(); draw();
                Eq("Calendar|Calculator|cal.txt", rows(), "found");
                Eq("Calendar", page.Marked.Name, "the first one is marked");
                key(Keys.Enter);
                Eq(0, r.Opened.Count, "Enter at the moment the row comes opens nothing");
                r.Now += TimeSpan.FromMilliseconds(301);
                key(Keys.Down); key(Keys.Enter);
                Eq("Calculator 0", page.Marked.Name + " " + r.Opened.Count, "nor right after the mark moved");
                r.Now += TimeSpan.FromMilliseconds(301);
                key(Keys.Enter);
                Eq("start x!Calculator 1", string.Join(",", r.Opened.ToArray()) + " " + host.Closed, "once seen it opens what is marked, and the island closes");
                key(Keys.Down); key(Keys.Down); key(Keys.Down);
                Eq("cal.txt", page.Marked.Name, "the mark stops at the end");
                key(Keys.Up); Eq("Calculator", page.Marked.Name, "and goes up");

                // Typed on, and Enter before the answer: the rows still are the old ones
                r.Opened.Clear();
                r.Now += TimeSpan.FromSeconds(1);
                r.Drain();
                type("e");
                key(Keys.Enter);
                Eq("0 2", r.Opened.Count + " " + r.Jobs.Count, "Enter before the answer opens nothing, and searches at once");
                r.Settle(); draw();
                Eq("Calendar Calendar", rows() + " " + page.Marked.Name, "the mark starts at the top again");

                // Clicks
                Func<int, string, Item> of = (id, name) => build().Items.First(i => i.Id == id && ((Found)i.Tag).Name == name);
                key(Keys.Back); r.Settle(); draw();
                page.Click(of(SearchPanel.RowId, "cal.txt"));
                Eq(0, r.Opened.Count, "a row that has just come takes no click");
                r.Now += IslandPanel.SettleTime;
                page.Click(of(SearchPanel.ShowId, "cal.txt")); r.Drain();
                Eq(@"show C:\made-up\cal.txt", string.Join(",", r.Opened.ToArray()), "later it does; the small button shows it in its folder");
                Eq(1, build().Items.Count(i => i.Id == SearchPanel.ShowId), "only files have that button");
                r.There = false; r.Opened.Clear();
                page.Click(of(SearchPanel.RowId, "cal.txt")); r.Drain();
                Eq(true, r.Opened.Count == 0 && build().Items.Any(i => i.Id == SearchPanel.Status && (string)i.Tag == Lang.T("island.shelf.missing")) && page.TickMs > 0, "gone: said");
                r.Now += TimeSpan.FromSeconds(5); page.Tick();
                Eq(0, page.TickMs, "for a moment only");

                // Esc
                int left = 0; page.Field.Leave = () => left++;
                key(Keys.Escape);
                Eq("|0", page.Field.Text + "|" + left, "Esc empties the box");
                Eq("", rows(), "and the list, at once");
                key(Keys.Escape);
                Eq(1, left, "a second one leaves");

                // A sum needs no waiting
                type("12*3,5");
                Eq("42", rows(), "a sum is answered at once");
                key(Keys.Enter);
                Eq("42 False", fake.Written.Text + " " + fake.Written.Secret, "Enter copies it");
                Eq(true, build().Items.Any(i => i.Id == SearchPanel.Status && (string)i.Tag == "Copied"), "and says so");
                r.Settle();
                key(Keys.Escape);

                type("qqq"); r.Files = null; r.Settle(); draw();
                Eq("Nothing found|" + Lang.T("search.nofiles"), string.Join("|", build().Items.Where(i => i.Id == SearchPanel.Status).OrderBy(i => i.Rect.Y).Select(i => (string)i.Tag).ToArray()), "nothing, and why no files");
                Eq(true, build().Items.All(i => i.Id != SearchPanel.RowId), "no row for the web or anything else");

                r.Apps = Enumerable.Range(1, 20).Select(i => App("cal " + i)).ToList(); r.Stamp = "9";
                page.Closed(); page.Opened(); r.Drain();
                Eq("", page.Field.Text, "closed: what was typed is gone");
                type("cal"); r.Settle();
                Eq(7, build().Items.Count(i => i.Id == SearchPanel.RowId), "seven at most");
                var low = new PanelLayout(1f, false) { MostHeight = 150 };
                Eq(true, page.Build(low) <= 150, "fewer on a low screen");

                host.CaptureProtected = false; page.SettingsChanged(new Settings { HideFromCapture = true });
                Eq(true, build().Items.Single().Id == SearchPanel.HiddenId, "hidden from capture means hidden");
                page.Closed(); page.Dispose();
                Eq(0, r.Jobs.Count, "nothing left to run");
            }
            finally { Lang.Use(lang); IslandPanel.DoubleClickTime = was; }
        }

        static void SearchPictures()
        {
            var r = new SearchRig();
            var made = new List<Bitmap>();
            r.World.Picture = f => { var b = new Bitmap(4, 4); made.Add(b); return b; };
            Func<Bitmap, bool> gone = b => { try { return b.Width == 0; } catch (ArgumentException) { return true; } };
            int came = 0; r.Service.PictureCame += () => came++;
            r.Service.Open(); r.Drain(); r.Service.Type("cal"); r.Settle();
            var row = r.Service.Rows[0];
            Eq(true, r.Service.Picture(row) == null && r.Service.Picture(row) == null && r.Jobs.Count == 1, "fetched once, away from the UI thread");
            r.Drain();
            Eq(true, came == 1 && r.Service.Picture(row) == made[0], "then it is there");
            r.Service.Picture(r.Service.Rows[1]);
            r.Service.Close();
            r.Drain();
            Eq(true, made.Count == 2 && made.All(gone) && r.Service.Picture(row) == null, "closed: none is kept, not even a late one");
        }

        /// <summary>No text of the app is cut, in any language and size, and every scene draws inside the island.</summary>
        static void SearchTexts() { PageTexts("search"); }

        static void PageTexts(string key)
        {
            string lang = Lang.Code;
            var cut = new List<string>();
            try
            {
                WithFolder(dir =>
                {
                    var cfg = new Settings { Island = IslandMode.Compact };
                    cfg.SetPage(key, true);
                    foreach (var code in Lang.Available.Select(l => l.Key))
                    {
                        Lang.Use(code);
                        var own = new HashSet<string>(Lang.Parse(System.IO.File.ReadAllText(System.IO.Path.Combine(LangFolder, code + ".ini"), System.Text.Encoding.UTF8)).Values);
                        foreach (float k in new[] { 1f, 1.25f, 1.5f, 2f })
                            using (var page = IslandPanels.Find(key).Make())
                                foreach (var scene in page.Scenes)
                                {
                                    page.Host = new Island1 { Settings = cfg, CaptureProtected = false };
                                    page.Fake(scene);
                                    var l = new PanelLayout(k, Lang.RightToLeft);
                                    page.Build(l);
                                    using (var bmp = new Bitmap(800, 900)) using (var g = Graphics.FromImage(bmp))
                                        page.Draw(new IslandCanvas { G = g, K = k, Cut = s => { if (own.Contains(s) || s.StartsWith(Lang.T("tools.length", "").Trim())) cut.Add(code + " " + k + ": " + s); } }, l);
                                }
                        using (var made = IslandPanels.Find(key).Make())
                            foreach (var scene in made.Scenes)
                                using (var f = new IslandForm(cfg, x => x(), System.IO.Path.Combine(dir, "i.ini"), System.IO.Path.Combine(dir, "d.dat")))
                                {
                                    var complaints = new List<string>(); f.Complain = complaints.Add;
                                    using (f.Preview(true, key, scene, IslandMenu.None, new DiscordState { Status = DiscordStatus.Ready }, null, null, 1.5f, 0, 0, false))
                                        Eq("", string.Join(" ", complaints.ToArray()) + (f.CurrentLayout.Items.All(i => i.Kind == Kind.Page || new Rectangle(Point.Empty, f.CurrentLayout.Size).Contains(i.Rect)) ? "" : "outside"), key + " scene '" + scene + "' draws inside the island, " + code);
                                }
                    }
                });
            }
            finally { Lang.Use(lang); }
            Eq("", string.Join(" | ", cut.Distinct().Take(12).ToArray()), key + ": no text is cut, " + cut.Count);
        }
    }
}
