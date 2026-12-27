using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace BetterNotifications
{
    /// <summary>The page "reminders" and what happens when something is due. A made-up clock and a folder of its own; no window, no sound.</summary>
    static partial class Tests
    {
        static void ReminderPageTests()
        {
            JsonFile.Report = m => Reports.Add(m);      // never the real log
            string lang = Lang.Code;
            IslandPanel.DoubleClickTime = () => 200;        // not this computer's
            try
            {
                foreach (var test in new Action[] { PageTyping, PageLists, PageSwitch, PageDelivery, PageCard, PageInIsland, PageLanguages, PageShownIsSaved, PageLocked, PageNothingLost, PageZone, PageWrongRow, PageReplaced, PageLengthFirst, PageCardLate, PageWords, PageNoWaiting, PageOldRings, PageUnitWords, PagePresetThenPause, PageClickSave, PageDoubleClick, PageKeyboard })
                {
                    Lang.Use("en");
                    try { test(); }
                    catch (Exception e) { Eq("", e.GetType().Name, test.Method.Name); }      // the others still run
                }
            }
            finally { Lang.Use(lang); }
        }

        /// <summary>A service with a made-up clock, in a folder that goes with it.</summary>
        sealed class Desk : IDisposable
        {
            public readonly string Dir = Path.Combine(Path.GetTempPath(), "bn-test-" + Guid.NewGuid().ToString("N"));
            public readonly FakeAlarm Clock = new FakeAlarm { UtcNow = Sunday, Uptime = TimeSpan.FromHours(5) };
            public ReminderService Service;
            public ReminderPanel Page;
            public TimeZoneInfo Zone = TimeZoneInfo.Utc;
            public Desk(bool on = true)
            {
                Open(on);
            }
            void Open(bool on)
            {
                Service = new ReminderService(Dir, () => Clock, a => a());
                if (on) Service.Switch(true);
                Page = new ReminderPanel(Service, () => Zone);
            }
            /// <summary>The app ends, or dies, and starts again later.</summary>
            public void Restart(TimeSpan off, List<Ring> told, bool crash = false)
            {
                Page.Dispose();
                if (!crash) Service.Dispose();
                Clock.UtcNow += off; Clock.Uptime += off;
                Open(false);
                Service.Due += x => told.AddRange(x);
                Service.Switch(true);
            }
            public void Type(string text) { Page.Field.Text = ""; Page.Field.Insert(text); }
            public void Enter() { Page.Field.Key(Keys.Enter, false, false); }
            public PanelLayout Lay(float height = 2000) { var l = new PanelLayout(1f, false) { MostHeight = height }; Page.Build(l); return l; }
            public void Press(int id, int index = 0) { var it = Lay().Find(id, index); Clock.Pass(TimeSpan.FromMilliseconds(500)); Page.Click(it); }
            public string Titles() { Lay(); return string.Join(",", Page.Shown.Select(r => r.Title)); }
            public void Dispose() { Page.Dispose(); Service.Dispose(); try { Directory.Delete(Dir, true); } catch (Exception) { } }
        }

        static void PageTyping()
        {
            using (var d = new Desk())
            {
                Eq(null, d.Lay().Find(ReminderPanel.Preview), "nothing typed: no line under the box");
                d.Type("tea in 20 min");
                var line = d.Lay().Find(ReminderPanel.Preview);
                Eq(true, line != null && !line.Quiet, "an understood time is shown and can be clicked");
                Eq(true, d.Page.PreviewText.Contains("Today") && d.Page.PreviewText.Contains(IslandTime.Time(Sunday.AddMinutes(20), System.Globalization.CultureInfo.CurrentCulture)), "with day and clock time: " + d.Page.PreviewText);
                Eq(0, d.Service.Engine.All.Count, "nothing is saved while typing");
                d.Enter();
                var r = d.Service.Engine.All.Single();
                Eq("tea " + Sunday.AddMinutes(20).ToString("t") + " ", r.Text + " " + r.Due.ToString("t") + " " + d.Page.Field.Text, "Enter saves and empties the box");

                d.Type("call the bank"); d.Lay();
                Eq(Lang.T("rem.notime"), d.Page.PreviewText, "no time: the line says so");
                Eq(true, d.Lay().Find(ReminderPanel.Preview).Quiet, "and cannot be clicked");
                d.Enter();
                Eq("1 call the bank", d.Service.Engine.All.Count + " " + d.Page.Field.Text, "nothing is saved, the text stays");

                d.Type("dinner tomorrow evening"); d.Lay();
                Eq(true, d.Page.PreviewText.Contains("?") && d.Page.PreviewText.Contains("Tomorrow"), "a guessed hour is a question: " + d.Page.PreviewText);
                Eq(1, d.Service.Engine.All.Count, "and is not saved by itself");
                d.Press(ReminderPanel.Preview);
                Eq("2 dinner 19 ", d.Service.Engine.All.Count + " " + d.Service.Engine.All[1].Text + " " + d.Service.Engine.All[1].Due.Hour + " " + d.Page.Field.Text, "a click confirms it");
                d.Type("run tomorrow morning"); d.Lay(); d.Enter();
                Eq(3, d.Service.Engine.All.Count, "so does Enter");

                d.Type("meeting 1.12.2026 at 9"); d.Lay(); d.Enter();
                Eq(true, d.Service.Engine.All.All(x => x.Due > d.Clock.UtcNow), "nothing is saved in the past");

                // The engine takes a length of time at the start without "later" for no time; here it is offered
                d.Page.Field.Text = "";
                d.Type("20 dk \u00E7ay"); d.Lay();
                Eq(true, d.Page.PreviewText.Contains("?"), "\"20 dk \u00E7ay\" is a suggestion: " + d.Page.PreviewText);
                d.Enter();
                var tea = d.Service.Engine.All.Single(x => x.Text == "\u00E7ay");
                Eq(d.Clock.UtcNow.AddMinutes(20), tea.Due, "and confirmed it is in 20 minutes");
                d.Type("2 kilo un al"); d.Lay();
                Eq(Lang.T("rem.notime"), d.Page.PreviewText, "a number alone is not a time");
                d.Page.Field.Text = "";

                // Preset timers; a name from the box if it holds no time
                d.Page.Field.Text = "";
                d.Press(ReminderPanel.Preset, 2);
                Eq("5 ", d.Service.Engine.Timers.Single().Length.TotalMinutes + " " + d.Service.Engine.Timers[0].Text, "a preset starts a timer");
                d.Type("eggs"); d.Press(ReminderPanel.Preset, 0);
                Eq("eggs ", d.Service.Engine.Timers[1].Text + " " + d.Page.Field.Text, "which takes its name from the box");
                d.Type("tea in 20 min"); d.Press(ReminderPanel.Preset, 0);
                Eq(" tea in 20 min", d.Service.Engine.Timers[2].Text + " " + d.Page.Field.Text, "but not a line that waits for Enter");
                Eq(Reminders.Presets.Length, d.Lay().Items.Count(i => i.Id == ReminderPanel.Preset), "every preset of the engine has a button");
            }
        }

        static void PageLists()
        {
            using (var d = new Desk())
            {
                Eq(true, d.Lay().Find(ReminderPanel.Empty) != null && d.Page.TickMs == 0, "empty: says so, nothing ticks");
                d.Service.Engine.Add("dentist", Sunday.AddDays(1));
                d.Lay();
                Eq(0, d.Page.TickMs, "a reminder alone does not tick");
                var pasta = d.Service.Engine.StartTimer(TimeSpan.FromMinutes(10), "pasta");
                d.Lay();
                Eq(true, d.Page.TickMs > 0, "a running timer does");
                Eq("pasta,dentist", d.Titles(), "timers above reminders");
                Eq("10:00", d.Page.Shown[0].Sub, "with the time left");
                d.Clock.Pass(TimeSpan.FromSeconds(61.5)); d.Lay();
                Eq("8:59", d.Page.Shown[0].Sub, "counted in whole seconds, up");
                d.Press(ReminderPanel.Pause);
                Eq(true, d.Service.Engine.Timers[0].Paused && d.Page.TickMs == 0, "pause stops the ticking");
                Eq(true, d.Titles().Length > 0 && d.Page.Shown[0].Sub.Contains(Lang.T("rem.paused")), "and says so");
                d.Press(ReminderPanel.Pause);
                Eq(false, d.Service.Engine.Timers[0].Paused, "the same button goes on");

                // Falling due
                d.Clock.Pass(TimeSpan.FromMinutes(9));
                Eq("0 pasta True", d.Service.Engine.Timers.Count + " " + d.Titles().Split(',')[0] + " " + d.Page.Shown[0].Due, "a timer that rang stays on the page as due");
                d.Press(ReminderPanel.Snooze);
                Eq("1 5", d.Service.Engine.Timers.Count + " " + d.Service.Engine.Timers[0].Length.TotalMinutes, "snooze starts it again for 5 minutes");
                d.Lay(); Eq(false, d.Page.Shown[0].Due, "and it is not due any more");
                d.Clock.Pass(TimeSpan.FromMinutes(6));
                d.Press(ReminderPanel.Done);
                Eq("dentist", d.Titles(), "done takes a rung timer away");

                d.Service.Engine.StartTimer(TimeSpan.FromMinutes(3), "egg");
                d.Press(ReminderPanel.Cancel);
                Eq("0 dentist", d.Service.Engine.Timers.Count + " " + d.Titles(), "cancel");

                d.Clock.Pass(TimeSpan.FromDays(2));
                d.Lay();
                Eq(true, d.Page.Shown[0].Due && d.Page.Shown[0].Sub.StartsWith("Due "), "a reminder whose time has come says when that was: " + d.Page.Shown[0].Sub);
                d.Press(ReminderPanel.Snooze);
                Eq(d.Clock.UtcNow.AddMinutes(5), d.Service.Engine.All[0].Due, "snooze moves it 5 minutes on");
                d.Clock.Pass(TimeSpan.FromMinutes(5));
                d.Press(ReminderPanel.Done);
                d.Lay();
                Eq(true, d.Service.Engine.All[0].Done && d.Page.Shown[0].Done && !d.Page.Shown[0].Due, "ticked off: still there, dimmed");
                d.Press(ReminderPanel.Done);
                Eq(false, d.Service.Engine.All[0].Done, "and can be un-ticked");
                d.Press(ReminderPanel.Done);
                d.Page.Closed();
                Eq(0, d.Service.Engine.All.Count, "what was ticked off goes when the page is left");

                for (int i = 0; i < 12; i++) d.Service.Engine.Add("n" + i, d.Clock.UtcNow.AddHours(i + 1));
                var l = d.Lay(260);
                int seen = l.Items.Count(i => i.Id == ReminderPanel.Line);
                Eq(true, seen >= 1 && seen < 12 && l.Items.All(i => i.Rect.Bottom <= 260 + 16), "a long list shows what fits: " + seen);
                Eq(true, d.Page.Wheel(null, 1), "and scrolls");
                d.Press(ReminderPanel.Remove, 1);
                Eq("11 False", d.Service.Engine.All.Count + " " + d.Service.Engine.All.Any(x => x.Text == "n1"), "a button belongs to the row it is in, also after scrolling");
                d.Lay(260);
                int steps = 0; while (d.Page.Wheel(null, 1) && steps < 50) steps++;
                d.Lay(260);
                Eq(true, steps < 12 && !d.Page.Wheel(null, 1), "to the end and no further");
            }
        }

        static void PageSwitch()
        {
            using (var d = new Desk(false))
            {
                Eq(true, d.Service.Engine == null && !Directory.Exists(d.Dir), "switched off: no engine, no file");
                d.Lay(); d.Type("tea in 20 min"); d.Enter(); d.Press(ReminderPanel.Preset, 0);       // harmless
                d.Service.Switch(true);
                Eq(0, d.Service.Engine.All.Count + d.Service.Engine.Timers.Count, "and nothing was taken");
                d.Service.Engine.Add("water", Sunday.AddMinutes(5));
                var engine = d.Service.Engine;
                d.Service.Switch(true);
                Eq(true, ReferenceEquals(engine, d.Service.Engine), "switching on again keeps the engine");
                d.Service.Switch(false);
                Eq(true, d.Service.Engine == null && d.Clock.Wait == null, "off: the alarm is stopped");
                d.Service.Flush();
                Eq(true, File.Exists(Path.Combine(d.Dir, "reminders.json")), "and what was there is on disk");
                d.Clock.Pass(TimeSpan.FromHours(1));
                var rang = new List<Ring>();
                d.Service.Due += x => rang.AddRange(x);
                d.Service.Switch(true);
                Eq("water True", rang.Count == 1 ? rang[0].Text + " " + rang[0].Missed : rang.Count.ToString(), "switched on again it tells what was missed");
                Eq(true, d.Service.Waiting, "and waits to show it");
            }
        }

        static void PageDelivery()
        {
            // paused, quiet, the session locked, exclusive fullscreen, a call ringing
            Func<bool, bool, bool, bool, bool, CardGate> gate = ReminderService.Gate;
            Eq(CardGate.Show, gate(false, false, false, false, false), "on the desktop and over a game, also with \"only in fullscreen\": the user asked for it");
            Eq(CardGate.Wait, gate(true, false, false, false, false), "paused");
            Eq(CardGate.Wait, gate(false, true, false, false, false), "quiet hours");
            Eq(CardGate.Wait, gate(false, false, false, false, true), "a call has the card");
            Eq(CardGate.SoundOnly, gate(false, false, false, true, false), "a game that nothing can be drawn over");
            Eq(CardGate.Wait, gate(false, true, false, true, false), "quiet is quiet there too");

            using (var d = new Desk())
            {
                var cards = new List<string>(); int sounds = 0;
                Action<CardGate> turn = g => d.Service.Deliver(g, x => { cards.Add(string.Join("+", x.Select(r => r.Text))); return true; }, () => sounds++);
                d.Service.Engine.Add("a", Sunday.AddMinutes(1));
                d.Service.Engine.StartTimer(TimeSpan.FromMinutes(2), "b");
                d.Clock.Pass(TimeSpan.FromMinutes(1));
                turn(CardGate.Wait); turn(CardGate.SoundOnly); turn(CardGate.SoundOnly);
                Eq("0 1", cards.Count + " " + sounds, "held back: no card; over an exclusive game one sound, once");
                d.Clock.Pass(TimeSpan.FromMinutes(1));
                turn(CardGate.SoundOnly);
                Eq(2, sounds, "a new one sounds again");
                turn(CardGate.Show); turn(CardGate.Show);
                Eq("a+b False", string.Join(";", cards) + " " + d.Service.Waiting, "afterwards one card for both, once");

                d.Service.Engine.Add("c", d.Clock.UtcNow.AddMinutes(1));
                d.Service.Engine.StartTimer(TimeSpan.FromMinutes(1), "e");
                d.Clock.Pass(TimeSpan.FromMinutes(1));
                foreach (var r in d.Service.Engine.All.Where(x => x.Text == "c")) d.Service.Done(r.Id, false);
                d.Service.Done(d.Service.Rung.Last().Id, true);
                turn(CardGate.Show);
                Eq("1 False", cards.Count + " " + d.Service.Waiting, "what was dealt with on the page meanwhile is not shown");
            }
        }

        /// <summary>Delivers with a card that works, and remembers what it said.</summary>
        static void Card(Desk d, CardGate gate, List<string> cards, Action sound = null)
        {
            d.Service.Deliver(gate, x => { cards.Add(string.Join("+", x.Select(r => r.Text))); return true; }, sound ?? (() => { }));
        }

        static void PageShownIsSaved()
        {
            using (var d = new Desk())
            {
                d.Type("tea in 20 min"); d.Lay();
                d.Clock.Pass(TimeSpan.FromMinutes(2));
                d.Enter();
                Eq(Sunday.AddMinutes(20), d.Service.Engine.All.Single().Due, "exactly what was shown is saved");

                d.Type("tea in 20 min"); d.Lay();
                int asked = 0; d.Page.Changed += () => asked++;
                d.Page.Field.Text = "soup in 40 min";       // changed, and not laid out since
                d.Enter();
                Eq("1 soup in 40 min True", d.Service.Engine.All.Count + " " + d.Page.Field.Text + " " + (asked > 0), "other text than was shown: show it first");
                d.Lay(); d.Enter();
                Eq("soup 2", d.Service.Engine.All.Last().Text + " " + d.Service.Engine.All.Count, "the next Enter saves");

                d.Type("call in 1 min"); d.Lay();
                d.Clock.Pass(TimeSpan.FromMinutes(5));
                asked = 0; d.Enter();
                Eq("2 True", d.Service.Engine.All.Count + " " + (asked > 0), "the shown time has passed meanwhile: nothing is saved");
                d.Lay(); d.Enter();
                Eq(d.Clock.UtcNow.AddMinutes(1), d.Service.Engine.All.Single(x => x.Text == "call").Due, "and the new understanding on the next Enter");
            }
        }

        /// <summary>Whether anybody can see a card is asked of Windows each time, never remembered.</summary>
        static void PageLocked()
        {
            Eq(CardGate.SoundOnly, ReminderService.Gate(false, false, true, false, false), "locked: the card waits, the sound may play");
            Eq(CardGate.Wait, ReminderService.Gate(true, false, true, false, false), "paused and locked: nothing");
            using (var d = new Desk())
            {
                bool locked = true;      // already so when the app starts
                d.Service.IsLocked = () => locked;
                Eq(CardGate.SoundOnly, d.Service.GateNow(false, false, false, false), "locked");
                locked = false;          // and no event says so
                Eq(CardGate.Show, d.Service.GateNow(false, false, false, false), "unlocked");
            }
            // state 0 is an active session; flags: 0 locked, 1 unlocked, -1 not known
            Eq("False True True False", string.Join(" ", new[] { new[] { 0, 1 }, new[] { 0, 0 }, new[] { 4, 1 }, new[] { 0, -1 } }.Select(x => SessionLock.IsAway(x[0], x[1]).ToString())), "what Windows says");
            // The real call, read only. What it finds depends on the machine; that it makes sense does not
            int state, flags;
            if (SessionLock.Read(out state, out flags)) Eq(true, state >= 0 && state <= 9 && flags >= -1 && flags <= 1, "Windows' answer: state " + state + ", flags " + flags);
        }

        static void PageOldRings()
        {
            using (var d = new Desk())
            {
                d.Service.Engine.StartTimer(TimeSpan.FromMinutes(1), "ignored");
                d.Clock.Pass(TimeSpan.FromMinutes(1));
                Card(d, CardGate.Show, new List<string>());
                d.Lay();
                Eq(Lang.T("rem.timeup"), d.Page.Shown[0].Sub, "just now: time is up");
                d.Clock.Pass(TimeSpan.FromHours(2)); d.Lay();
                Eq("Due " + ReminderService.Moment(Sunday.AddMinutes(1), d.Clock.UtcNow, TimeZoneInfo.Utc), d.Page.Shown[0].Sub, "later: when it was due");
                d.Service.Engine.StartTimer(TimeSpan.FromMinutes(1), "unseen");
                d.Clock.Pass(TimeSpan.FromMinutes(1));
                d.Clock.Pass(TimeSpan.FromHours(23));
                Eq("unseen", d.Titles(), "shown a day ago and ignored: gone; never shown: stays");
                d.Service.Flush();
                Eq(false, File.ReadAllText(Path.Combine(d.Dir, "reminders.json")).Contains("\"ignored\""), "also from the file");
            }
            using (var d = new Desk())
            {
                d.Service.Engine.StartTimer(TimeSpan.FromMinutes(1), "old");
                d.Clock.Pass(TimeSpan.FromMinutes(1));
                Card(d, CardGate.Show, new List<string>());
                var told = new List<Ring>();
                d.Restart(TimeSpan.FromHours(25), told);
                Eq("0 ", told.Count + " " + d.Titles(), "dropped when loaded");

                d.Service.Engine.StartTimer(TimeSpan.FromMinutes(1), "away");
                told.Clear();
                d.Restart(TimeSpan.FromDays(3), told);
                Card(d, CardGate.Show, new List<string>());
                Eq("1 away", told.Count + " " + d.Titles(), "missed for days: told, and listed from when it was seen");
            }
        }

        /// <summary>Turkish words that stop a suggestion are English words too: "call her back".</summary>
        static void PageUnitWords()
        {
            using (var d = new Desk())
            {
                d.Type("20 min call her back"); d.Lay();
                Eq(true, d.Page.PreviewText.Contains("?"), "an English line with \"her\": " + d.Page.PreviewText);
                d.Type("20 dk her g\u00FCn"); d.Lay();
                Eq(Lang.T("rem.notime"), d.Page.PreviewText, "a Turkish repeat");
            }
        }

        static void PageClickSave()
        {
            using (var d = new Desk())
            {
                Action<int, int> click = (id, i) => d.Page.Click(d.Lay().Find(id, i));      // Press waits a moment of its own
                d.Type("tea in 20 min"); click(ReminderPanel.Preview, 0);
                d.Clock.Pass(TimeSpan.FromMilliseconds(150));
                click(ReminderPanel.Preset, 2);
                click(ReminderPanel.Remove, 0);
                Eq("1 0", d.Service.Engine.All.Count + " " + d.Service.Engine.Timers.Count, "the second click of a double click on the line under the box does nothing");
                d.Clock.Pass(TimeSpan.FromMilliseconds(400));
                click(ReminderPanel.Preset, 2);
                Eq(1, d.Service.Engine.Timers.Count, "a moment later it does");
            }
        }

        static void PageDoubleClick()
        {
            using (var d = new Desk())
            {
                IslandPanel.DoubleClickTime = () => 900;
                try
                {
                    foreach (var n in new[] { "a", "b", "c" }) d.Service.Engine.Add(n, Sunday.AddHours(n[0] - 'a' + 1));
                    d.Lay(); d.Clock.Pass(TimeSpan.FromSeconds(2));
                    d.Page.Click(d.Lay().Find(ReminderPanel.Remove, 0)); d.Lay();
                    d.Clock.Pass(TimeSpan.FromMilliseconds(700));
                    d.Page.Click(d.Lay().Find(ReminderPanel.Remove, 0));
                    Eq("b,c", d.Titles(), "Windows' double click time counts when it is longer");
                }
                finally { IslandPanel.DoubleClickTime = () => 200; }
            }
        }

        static void PageKeyboard()
        {
            using (var d = new Desk())
            using (var f = new IslandForm(new Settings { Island = IslandMode.Compact, IslandMedia = false, IslandDiscord = false, IslandHub = false }, HereOnly(), Path.Combine(d.Dir, "i.ini"), Path.Combine(d.Dir, "d.dat"), new FakeWorld()))
            {
                var page = new ReminderPanel(d.Service, () => TimeZoneInfo.Utc);
                f.Registry = new[] { new PanelInfo("reminders", true, () => page) };
                f.RunHeadless(false);
                f.Open_();
                Func<string> line = () => { using (var b = f.Snapshot()) return page.PreviewText; };
                string at = ReminderService.Moment(Sunday.AddMinutes(20), Sunday, TimeZoneInfo.Utc);
                page.Field.Insert("tea in 20 min");
                Eq(Lang.T("rem.click", at), line(), "without the keyboard it does not say Enter");
                f.Type_(f.CurrentLayout.Panel.Find(ReminderPanel.Box));
                Eq(Lang.T("rem.set", at), line(), "in the box it does");
                var it = f.CurrentLayout.Panel.Find(ReminderPanel.Preview);
                f.Press_(it); f.Release_(it);
                Eq(true, page.Field.Focused && d.Service.Engine.All.Count == 1, "a click on the line saves and the keyboard stays");
                page.Field.Insert("dinner tomorrow evening");
                Eq(true, line().Contains("Enter"), "a guess, in the box: " + line());
                page.Field.Key(Keys.Escape, false, false);
                Eq(true, !line().Contains("Enter") && line().Contains("?"), "and outside it: " + line());
            }
        }

        static void PagePresetThenPause()
        {
            using (var d = new Desk())
            {
                d.Service.Engine.Add("x", Sunday.AddHours(1));
                d.Lay();
                d.Clock.Pass(TimeSpan.FromSeconds(1));
                d.Page.Click(d.Lay().Find(ReminderPanel.Preset, 2));
                d.Page.Click(d.Lay().Find(ReminderPanel.Pause, 0));      // at once
                Eq(true, d.Service.Engine.Timers.Single().Paused, "pause right after a preset");
                d.Type("tea in 1 min"); d.Lay(); d.Enter();
                d.Page.Click(d.Lay().Find(ReminderPanel.Pause, 0));
                Eq(false, d.Service.Engine.Timers.Single().Paused, "and right after saving a line");
                d.Page.Click(d.Lay().Find(ReminderPanel.Cancel, 0));
                d.Page.Click(d.Lay().Find(ReminderPanel.Remove, 0));
                Eq(2, d.Service.Engine.All.Count, "but not a second remove right after one");
            }
        }

        static void PageNothingLost()
        {
            foreach (bool crash in new[] { false, true })
                using (var d = new Desk())
                {
                    string how = crash ? " (crash)" : "";
                    d.Service.Engine.Add("water", Sunday.AddMinutes(1));
                    d.Service.Engine.StartTimer(TimeSpan.FromMinutes(1), "egg");
                    d.Clock.Pass(TimeSpan.FromMinutes(1));
                    Card(d, CardGate.Wait, new List<string>());
                    var told = new List<Ring>();
                    d.Restart(TimeSpan.FromHours(1), told, crash);
                    Eq("egg,water True", string.Join(",", told.Select(r => r.Text).OrderBy(x => x)) + " " + told.All(r => r.Missed && r.Due == Sunday.AddMinutes(1)), "rang but never shown: told again, with when it was due" + how);
                    Eq("egg,water", string.Join(",", d.Titles().Split(',').OrderBy(x => x)), "and both on the page" + how);
                    var cards = new List<string>();
                    Card(d, CardGate.Show, cards);
                    Eq(1, cards.Count, "shown now" + how);
                    d.Service.Flush();
                    told.Clear();
                    d.Restart(TimeSpan.FromHours(1), told);
                    Eq("0 egg,water", told.Count + " " + string.Join(",", d.Titles().Split(',').OrderBy(x => x)), "once shown it is not told again, but stays until dealt with" + how);
                    d.Press(ReminderPanel.Snooze, d.Page.Shown.FindIndex(r => r.Title == "egg"));
                    Eq("egg", d.Service.Engine.Timers.Single().Text, "a timer can still be snoozed after a restart" + how);
                }

            using (var d = new Desk())
            {
                d.Service.Engine.StartTimer(TimeSpan.FromMinutes(1), "egg");
                d.Clock.Pass(TimeSpan.FromMinutes(1));
                d.Service.Deliver(CardGate.Show, x => false, () => { });      // the card could not be drawn
                var told = new List<Ring>();
                d.Restart(TimeSpan.Zero, told);
                Eq(1, told.Count, "a card that failed does not count");
                d.Service.Done(told[0].Id, true);
                told.Clear();
                d.Restart(TimeSpan.Zero, told);
                Eq("0 ", told.Count + " " + d.Titles(), "dealt with: gone for good");

                d.Service.Engine.Add("milk", d.Clock.UtcNow.AddMinutes(1));
                d.Clock.Pass(TimeSpan.FromMinutes(1));
                told.Clear();
                d.Service.Switch(false); d.Service.Switch(true);
                Eq("milk True", told.Count == 1 ? told[0].Text + " " + told[0].Missed : told.Count.ToString(), "switching the page on tells what was not shown");
            }

            // a file of the version before has no "shown" and no rung timers
            using (var d = new Desk(false))
            {
                Directory.CreateDirectory(d.Dir);
                File.WriteAllText(Path.Combine(d.Dir, "reminders.json"), "{\"reminders\":[{\"id\":\"a\",\"text\":\"old\",\"due\":\"2026-12-27T09:00:00.0000000Z\",\"done\":false,\"rang\":true}],\"timers\":[]}");
                var told = new List<Ring>();
                d.Service.Due += x => told.AddRange(x);
                d.Service.Switch(true);
                Eq("0 old", told.Count + " " + d.Titles(), "an old file loads, and what rang then is not told again");
                Eq(0, Directory.GetFiles(d.Dir, "*.broken-*").Length, "and is not taken for a broken one");
            }
        }

        static void PageZone()
        {
            using (var d = new Desk())
            {
                d.Service.Engine.Add("dentist", Sunday.AddHours(2));
                d.Lay();
                string before = d.Page.Shown[0].Sub;
                d.Zone = TimeZoneInfo.CreateCustomTimeZone("plus3", TimeSpan.FromHours(3), "plus3", "plus3");
                d.Lay();
                Eq(true, before != d.Page.Shown[0].Sub && d.Page.Shown[0].Sub.Contains(IslandTime.Time(Sunday.AddHours(5), System.Globalization.CultureInfo.CurrentCulture)), "the time zone is read anew: " + d.Page.Shown[0].Sub);
            }
        }

        static void PageWrongRow()
        {
            using (var d = new Desk())
            {
                foreach (var n in new[] { "a", "b", "c" }) d.Service.Engine.Add(n, Sunday.AddHours(n[0] - 'a' + 1));
                var l = d.Lay();
                var remove = l.Find(ReminderPanel.Remove, 0);
                Eq(d.Service.Engine.All[0].Id, remove.Tag as string, "a button knows its entry");
                d.Clock.Pass(TimeSpan.FromSeconds(1));
                d.Service.Engine.Add("first", Sunday.AddMinutes(30));       // comes in above, not by a click
                d.Lay();        // as the island does when told of a change
                d.Page.Click(remove);
                Eq("first,a,b,c", d.Titles(), "rows that have just moved take no click");
                d.Clock.Pass(TimeSpan.FromMilliseconds(500));
                d.Page.Click(remove);
                Eq("first,b,c", d.Titles(), "a moment later the button takes the entry it was made for, wherever it is now");

                d.Clock.Pass(TimeSpan.FromSeconds(1));
                var one = d.Lay().Find(ReminderPanel.Remove, 0);
                d.Page.Click(one);
                var next = d.Lay().Find(ReminderPanel.Remove, 0);
                d.Clock.Pass(TimeSpan.FromMilliseconds(150));
                d.Page.Click(next);
                Eq("b,c", d.Titles(), "a double click on remove does not take the next row");
                d.Clock.Pass(TimeSpan.FromMilliseconds(400));
                d.Page.Click(d.Lay().Find(ReminderPanel.Remove, 0));
                Eq("c", d.Titles(), "a second click after a moment does");
            }
        }

        static bool HasRed(ReminderPanel page)
        {
            using (var b = new Bitmap(32, 32))
            {
                using (var g = Graphics.FromImage(b)) page.DrawIcon(g, new RectangleF(4, 4, 24, 24), Color.White);
                for (int x = 0; x < 32; x++) for (int y = 0; y < 32; y++) { var c = b.GetPixel(x, y); if (c.A > 200 && c.R > 200 && c.G < 140) return true; }
                return false;
            }
        }

        static void PageReplaced()
        {
            using (var d = new Desk())
            {
                Eq(false, HasRed(d.Page), "nothing due: a plain icon");
                using (var mine = new Bitmap(32, 32)) using (var bell = new Bitmap(32, 32))
                {
                    using (var g = Graphics.FromImage(mine)) d.Page.DrawIcon(g, new RectangleF(4, 4, 24, 24), Color.White);
                    using (var g = Graphics.FromImage(bell)) IslandIcons.Draw(g, Glyph.Bell, new RectangleF(4, 4, 24, 24), Color.White, false, false);
                    Eq(true, Enumerable.Range(0, 1024).Any(i => mine.GetPixel(i % 32, i / 32) != bell.GetPixel(i % 32, i / 32)), "the page's picture is not the bell");
                }
                var cards = new List<string>();
                d.Service.Engine.Add("call", Sunday.AddMinutes(1));
                d.Clock.Pass(TimeSpan.FromMinutes(1));
                Card(d, CardGate.Show, cards);
                Eq(true, HasRed(d.Page), "due and not dealt with: the icon has a mark");
                d.Clock.Pass(TimeSpan.FromMinutes(4));
                Eq(false, d.Service.Waiting, "not yet");
                d.Clock.Pass(TimeSpan.FromMinutes(1));
                Eq(true, d.Service.Waiting, "five minutes later it is announced once more");
                Card(d, CardGate.Show, cards);
                d.Clock.Pass(TimeSpan.FromHours(1));
                Card(d, CardGate.Show, cards);
                Eq("call;call False", string.Join(";", cards) + " " + d.Service.Waiting, "one time only");
                d.Service.Done(d.Service.Engine.All[0].Id, false);
                Eq(false, HasRed(d.Page), "done: the mark goes");

                cards.Clear();
                d.Service.Engine.StartTimer(TimeSpan.FromMinutes(1), "egg");
                d.Clock.Pass(TimeSpan.FromMinutes(1));
                Card(d, CardGate.Show, cards);
                d.Service.Done(d.Service.Rung[0].Id, true);
                d.Clock.Pass(TimeSpan.FromMinutes(10));
                Card(d, CardGate.Show, cards);
                Eq("egg", string.Join(";", cards), "dealt with in time: not announced again");
            }
        }

        static void PageLengthFirst()
        {
            using (var d = new Desk())
            {
                foreach (var no in new[] { "20 dk her g\u00FCn", "20 dk \u00F6nce ara", "20 min ago call", "20 min before the match", "20 min tomorrow", "20 dk cuma toplant\u0131", "20 min every day" })
                {
                    d.Type(no); d.Lay(); d.Enter();
                    Eq(Lang.T("rem.notime") + " 0", d.Page.PreviewText + " " + d.Service.Engine.All.Count, "no suggestion for \"" + no + "\"");
                }
            }
        }

        static void PageCardLate()
        {
            var egg = new Ring { Id = "1", Text = "egg", IsTimer = true, Due = Sunday };
            Eq("Time is up", ReminderService.Card(new[] { egg }, Sunday.AddSeconds(50), TimeZoneInfo.Utc).Own, "in time");
            Eq(true, ReminderService.Card(new[] { egg }, Sunday.AddSeconds(90), TimeZoneInfo.Utc).Own.StartsWith("Due "), "more than a minute late: says when it was due");

            var three = new[] { egg, new Ring { Id = "2", Text = "tea", Due = Sunday }, new Ring { Id = "3", Text = "milk", Due = Sunday } };
            var t = ReminderService.Card(three, Sunday, TimeZoneInfo.Utc);
            string head, line;
            OverlayForm.CardText(t, CardContent.Sender, true, out head, out line);
            Eq("egg, tea, milk / Time is up", head + " / " + line, "several: their names");
            OverlayForm.CardText(t, CardContent.AppOnly, true, out head, out line);
            Eq("Reminders / Time is up  +2", head + " / " + line, "without names: how many");
            var many = Enumerable.Range(0, 9).Select(i => new Ring { Id = i.ToString(), Text = "water the plants " + i, Due = Sunday }).ToArray();
            t = ReminderService.Card(many, Sunday, TimeZoneInfo.Utc);
            int named = t.Title.Split(',').Length;
            Eq(true, named >= 1 && named < 9 && t.Own.EndsWith("+" + (9 - named)), "as many as fit, and the rest counted: " + t.Title + " / " + t.Own);
        }

        static void PageWords()
        {
            var tr = File.ReadAllText(Path.Combine("src", "lang", "tr.ini"), System.Text.Encoding.UTF8);
            Eq(false, tr.Contains("atırlatma"), "Turkish has one word for a reminder");
            Lang.Use("tr");
            Eq(false, Lang.T("rem.guess").Contains(" mi?"), "no question particle after a time");
            string m = ReminderService.Moment(new DateTime(2031, 3, 22, 9, 0, 0, DateTimeKind.Utc), Sunday, TimeZoneInfo.Utc);
            Eq(true, m.StartsWith("22 Mar 2031 "), "the year comes right after the month: " + m);
            Lang.Use("en");
            Eq(true, Lang.T("island.reminders.help").Contains("island is off"), "the help says that they ring with the island off");
        }

        /// <summary>Nothing on the UI thread waits for the disk when the page is switched off or the clock changes.</summary>
        static void PageNoWaiting()
        {
            using (var d = new Desk())
            {
                d.Service.Engine.Add("x", Sunday.AddHours(1));
                d.Service.Flush();
                d.Service.Engine.Add("y", Sunday.AddHours(2));
                using (new FileStream(Path.Combine(d.Dir, "reminders.json"), FileMode.Open, FileAccess.Read, FileShare.None))
                {
                    var time = System.Diagnostics.Stopwatch.StartNew();
                    d.Service.Switch(false);
                    Eq(true, time.ElapsedMilliseconds < 300, "switching off with the file held: " + time.ElapsedMilliseconds + " ms");
                }
            }
            using (var alarm = new SystemAlarm())
            using (var done = new System.Threading.ManualResetEvent(false))
            {
                int on = 0;
                alarm.Jumped += () => { on = System.Threading.Thread.CurrentThread.ManagedThreadId; done.Set(); };
                alarm.Jump();
                Eq(true, done.WaitOne(5000) && on != System.Threading.Thread.CurrentThread.ManagedThreadId, "a clock change is handled away from the thread that heard of it");
            }
        }

        static void PageCard()
        {
            var at = new Ring { Id = "1", Text = "call mum", Due = Sunday };
            var t = ReminderService.Card(new[] { at }, Sunday, TimeZoneInfo.Utc);
            string head, line;
            OverlayForm.CardText(t, CardContent.Sender, true, out head, out line);
            Eq(true, head == "call mum" && line.StartsWith("Due Today"), "the card says what and when: " + head + " / " + line);
            Eq("", t.AppId, "it opens no app");
            OverlayForm.CardText(t, CardContent.AppOnly, true, out head, out line);
            Eq(true, head == "Reminders" && line.StartsWith("Due "), "without names: " + head);
            OverlayForm.CardText(t, CardContent.Message, false, out head, out line);
            Eq("Reminders", head, "nor on a stream that cannot be hidden from");

            var timer = new Ring { Id = "2", Text = "", IsTimer = true, Due = Sunday };
            t = ReminderService.Card(new[] { timer, at }, Sunday, TimeZoneInfo.Utc);
            OverlayForm.CardText(t, CardContent.Sender, true, out head, out line);
            Eq("Timer, call mum / Time is up", head + " / " + line, "a timer and a reminder, both named");
            timer.Missed = true;
            t = ReminderService.Card(new[] { timer }, Sunday.AddDays(1), TimeZoneInfo.Utc);
            Eq(true, t.Own.StartsWith("Due ") && !t.Own.Contains("Today"), "missed: when it was due: " + t.Own);
        }

        /// <summary>The page inside the island: the second-by-second refresh runs only while it is open and a timer runs.</summary>
        static void PageInIsland()
        {
            using (var d = new Desk())
            using (var f = new IslandForm(new Settings { Island = IslandMode.Compact, IslandMedia = false, IslandDiscord = false, IslandHub = false }, HereOnly(), Path.Combine(d.Dir, "i.ini"), Path.Combine(d.Dir, "d.dat"), new FakeWorld()))
            {
                var page = new ReminderPanel(d.Service, () => TimeZoneInfo.Utc);
                f.Registry = new[] { new PanelInfo("reminders", true, () => page) };
                f.RunHeadless(false);
                f.Open_();
                Eq(false, f.Ticking, "open, no timer: nothing ticks");
                page.Click(f.CurrentLayout.Panel.Find(ReminderPanel.Preset, 0));
                Eq(true, f.Ticking, "a timer started while open: ticks");
                d.Clock.Pass(TimeSpan.FromSeconds(0.5));
                page.Click(f.CurrentLayout.Panel.Find(ReminderPanel.Pause));
                Eq(false, f.Ticking, "paused: stops");
                page.Click(f.CurrentLayout.Panel.Find(ReminderPanel.Pause));
                f.Collapse();
                Eq(false, f.Ticking, "closed: stops");
                f.Open_();
                Eq(true, f.Ticking, "opened again while it runs");
                string left = page.Shown[0].Sub;
                using (var a = f.Snapshot())
                {
                    d.Clock.Pass(TimeSpan.FromSeconds(20));
                    page.Tick();        // what the island's timer calls
                    using (var b = f.Snapshot())
                    {
                        Eq("0:40", page.Shown[0].Sub, "a tick lays the page out again (it said " + left + ")");
                        Eq(true, Enumerable.Range(0, a.Width * a.Height).Any(i => a.GetPixel(i % a.Width, i / a.Width) != b.GetPixel(i % a.Width, i / a.Width)), "and the drawn text changes");
                    }
                }
                d.Clock.Pass(TimeSpan.FromMinutes(1));
                Eq(false, f.Ticking, "it rang: stops");
            }
        }

        static void PageLanguages()
        {
            var info = IslandPanels.Find("reminders");
            Eq(true, info != null && info.OnByDefault && Array.IndexOf(IslandPanels.All, info) > Array.IndexOf(IslandPanels.All, IslandPanels.Find("hub")), "a page after the hub, on by default");
            foreach (var code in Lang.Available.Select(l => l.Key))
            {
                Lang.Use(code);
                Eq(true, WhenText.Parse(Lang.T("rem.hint"), Sunday, code, TimeZoneInfo.Utc) != null, "the example in the empty box is understood in " + code + ": " + Lang.T("rem.hint"));
            }
            Lang.Use("en");
        }
    }
}
