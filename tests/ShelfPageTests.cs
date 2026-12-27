using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace BetterNotifications
{
    /// <summary>The page "shelf", dropping onto the island and dragging out of it. No real drag, nothing is opened.</summary>
    static partial class Tests
    {
        static void ShelfPageTests() { Step("shelf page", ShelfPage); Step("shelf island", ShelfInIsland); Step("shelf truth", ShelfTruth); ShelfReview(); }

        static void ShelfPage()
        {
            string lang = Lang.Code;
            Lang.Use("en");
            try
            {
                WithFolder(dir =>
                {
                    string a = Path.Combine(dir, "a.txt"), b = Path.Combine(dir, "b.txt"), sub = Path.Combine(dir, "sub");
                    File.WriteAllText(a, "a"); File.WriteAllText(b, "b"); Directory.CreateDirectory(sub);
                    var opened = new List<string>();
                    var waiting = new List<Action>();
                    var service = new ShelfService(new FileShelf(), x => x(), waiting.Add, (p, show) => opened.Add((show ? "show " : "open ") + Path.GetFileName(p)));
                    var host = new Island1 { Settings = new Settings(), CaptureProtected = true };
                    var page = new ShelfPanel(service) { Host = host };
                    int changed = 0; page.Changed += () => changed++;
                    page.Start(); page.SettingsChanged(host.Settings); page.IsOpen = true; page.Opened();
                    PanelLayout lay = null;
                    Func<PanelLayout> build = () => { lay = new PanelLayout(1f, false); page.Build(lay); return lay; };
                    Func<string> rows = () => string.Join(" ", build().Items.Where(i => i.Id == ShelfPanel.RowId).Select(i => ((ShelfItem)i.Tag).Name).ToArray());
                    Func<int, string, Item> of = (id, name) => build().Items.First(i => i.Id == id && ((ShelfItem)i.Tag).Name == name);

                    Eq(true, build().Find(ShelfPanel.EmptyId) != null && page.NothingToShow && page.TakesFiles, "empty: says what to do, takes files");
                    page.DropFiles(new[] { a, sub });
                    page.DropFiles(new[] { b, a });
                    Eq("b.txt a.txt sub", rows(), "newest first, one drop in its own order, once each");
                    Eq(true, changed > 0 && of(ShelfPanel.RowId, "sub").DragsOut, "told, and a row can be pulled out");
                    Draws(page, build());

                    page.Click(of(ShelfPanel.RowId, "a.txt"));
                    page.Click(of(ShelfPanel.ShowId, "sub"));
                    Action drain = () => { while (waiting.Count > 0) { var w = waiting[0]; waiting.RemoveAt(0); w(); } };
                    drain();
                    Eq("open a.txt|show sub", string.Join("|", opened.ToArray()), "a click opens, the second button shows it in its folder");
                    Eq(2, host.Closed, "either closes the island: a window comes up");
                    Eq(a, page.DragOut(of(ShelfPanel.RowId, "a.txt")).Single(), "pulled out: its path");

                    File.Delete(a);
                    page.Closed(); page.Opened();
                    Eq(false, of(ShelfPanel.RowId, "a.txt").Tag == null || ((ShelfItem)of(ShelfPanel.RowId, "a.txt").Tag).Missing, "not looked at on the UI thread");
                    int before = changed;
                    drain();
                    Eq(true, ((ShelfItem)of(ShelfPanel.RowId, "a.txt").Tag).Missing && changed > before, "looked at away from it, then shown as missing");
                    Draws(page, build());
                    opened.Clear();
                    page.Click(of(ShelfPanel.RowId, "a.txt")); page.Click(of(ShelfPanel.ShowId, "a.txt"));
                    Eq(true, opened.Count == 0 && page.DragOut(of(ShelfPanel.RowId, "a.txt")) == null, "a missing one is neither opened nor pulled");
                    Eq(null, page.DragOut(build().Items.First(i => i.Id == ShelfPanel.DropId)), "only rows are pulled");

                    page.Click(of(ShelfPanel.DropId, "b.txt"));
                    Eq(true, rows() == "a.txt sub" && File.Exists(b), "removed from the list only");
                    page.Click(build().Find(ShelfPanel.ClearId));
                    Eq(true, rows() == "" && File.Exists(b) && Directory.Exists(sub), "cleared; no file is touched");
                    page.Closed(); page.Dispose();
                });
            }
            finally { Lang.Use(lang); }
        }

        /// <summary>Hidden means hidden, a full shelf says so, and "empty" only when it is so.</summary>
        static void ShelfTruth()
        {
            WithFolder(dir =>
            {
                var service = new ShelfService(new FileShelf(), x => x(), x => x(), (p, show) => { });
                var host = new Island1 { Settings = new Settings() };
                var page = new ShelfPanel(service) { Host = host };
                long ms = 1000;
                page.Uptime = () => ms;
                page.Start(); page.SettingsChanged(new Settings { HideFromCapture = true }); page.IsOpen = true; page.Opened();
                page.DropFiles(Enumerable.Range(0, FileShelf.Limit + 1).Select(i => Path.Combine(dir, "f" + i)).ToArray());
                var lay = new PanelLayout(1f, false); page.Build(lay);
                Eq(true, service.Shelf.Items.Count == FileShelf.Limit && lay.Items.Count == 1 && lay.Items[0].Tag == null, "seen by capture against the user's wish: no names; drops are still taken");
                host.CaptureProtected = true;
                lay = new PanelLayout(1f, false); page.Build(lay);
                Eq(true, lay.Find(ShelfPanel.NoticeId) != null && page.TickMs > 0, "full: said");
                ms += 10000; page.Tick();
                lay = new PanelLayout(1f, false); page.Build(lay);
                Eq(true, lay.Find(ShelfPanel.NoticeId) == null && page.TickMs == 0, "and gone, nothing left running");
                page.Dispose();

                string store = Path.Combine(dir, "store");
                Directory.CreateDirectory(store);
                File.WriteAllText(Path.Combine(store, FileShelf.FileName), "{\"paths\":[]}");
                using (new FileStream(Path.Combine(store, FileShelf.FileName), FileMode.Open, FileAccess.Read, FileShare.None))
                using (var shelf = new FileShelf(store, 100000, x => { }, (t, a) => { }))
                {
                    var away = new ShelfPanel(new ShelfService(shelf, x => x(), x => x(), (p, show) => { })) { Host = host };
                    away.Start(); away.IsOpen = true; away.Opened();
                    lay = new PanelLayout(1f, false); away.Build(lay);
                    Eq(true, shelf.Loading && lay.Find(ShelfPanel.EmptyId) == null, "being read: not called empty");
                    away.Dispose();
                }
            });
        }

        static void ShelfInIsland()
        {
            Eq(true, IslandPanels.Find("shelf").OnByDefault, "on by default");
            Eq("Copy Link None None", string.Join(" ", new[] { DragDropEffects.All, DragDropEffects.Link | DragDropEffects.Move, DragDropEffects.Move, DragDropEffects.None }.Select(e => IslandForm.TakeEffect(e).ToString()).ToArray()),
                "never a move: the source would delete the file");
            WithFolder(dir =>
            {
                string a = Path.Combine(dir, "a.txt");
                File.WriteAllText(a, "a");
                var opened = new List<string>();
                var service = new ShelfService(new FileShelf(), x => x(), x => x(), (p, show) => opened.Add(p));
                var cfg = new Settings { Island = IslandMode.Compact, IslandMedia = false, IslandDiscord = false, IslandHub = false, HideFromCapture = false };
                using (var f = new IslandForm(cfg, x => x(), Path.Combine(dir, "i.ini"), Path.Combine(dir, "d.dat")))
                {
                    var pulled = new List<string>();
                    f.StartDrag = files => { pulled.AddRange(files); Eq(false, f.FilesOver(), "our own drag does not count"); };
                    f.Registry = new[] { new PanelInfo("outputs", true, () => new DemoPanel(Glyph.Star)), new PanelInfo("shelf", true, () => new ShelfPanel(service)) };
                    f.RunHeadless(false);
                    Eq(false, f.Expanded, "closed");
                    Eq(true, f.FilesOver(), "files over the closed island");
                    Eq("True shelf", f.Expanded + " " + f.PageNow, "it opens on the shelf");
                    f.FilesGone();
                    Eq(true, f.ClosingSoon, "dragged away again: it closes");
                    Eq(true, f.FilesOver() && !f.ClosingSoon, "back: it stays");
                    f.FilesDropped(new[] { a });
                    Eq(1, service.Shelf.Items.Count, "dropped");
                    f.Collapse(); f.Open_(); f.Turn_("outputs");
                    f.FilesOver();
                    Eq("shelf", f.PageNow, "open on another page: turns to the shelf");

                    Func<Item> row = () => f.CurrentLayout.Items.First(i => i.Kind == Kind.Panel && i.Id == ShelfPanel.RowId);
                    var at = row();
                    f.Press_(at); f.Pull_(at, 1);
                    Eq(0, pulled.Count, "a shaking hand is no drag");
                    f.Pull_(at, 40);
                    Eq(a, string.Join("|", pulled.ToArray()), "pulled out as a file");
                    f.Release_(row());
                    Eq(0, opened.Count, "and that was not a click");
                    f.Press_(row()); f.Release_(row());
                    Eq(a, string.Join("|", opened.ToArray()), "a click opens");
                }
                var off = new Settings { Island = IslandMode.Compact };
                off.SetPage("shelf", false);
                using (var f = new IslandForm(off, x => x(), Path.Combine(dir, "i.ini"), Path.Combine(dir, "d.dat")))
                {
                    f.RunHeadless(false);
                    Eq(false, f.FilesOver() || f.Expanded, "page off: files are not taken");
                }
            });
        }
    }
}
