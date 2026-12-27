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
            try { Lang.Use("en"); PageTyping(); PageLists(); PageSwitch(); PageDelivery(); PageCard(); PageInIsland(); PageLanguages(); }
            finally { Lang.Use(lang); }
        }

        /// <summary>A service with a made-up clock, in a folder that goes with it.</summary>
        sealed class Desk : IDisposable
        {
            public readonly string Dir = Path.Combine(Path.GetTempPath(), "bn-test-" + Guid.NewGuid().ToString("N"));
            public readonly FakeAlarm Clock = new FakeAlarm { UtcNow = Sunday, Uptime = TimeSpan.FromHours(5) };
            public readonly ReminderService Service;
            public readonly ReminderPanel Page;
            public Desk(bool on = true)
            {
                Service = new ReminderService(Dir, () => Clock, a => a());
                if (on) Service.Switch(true);
                Page = new ReminderPanel(Service, TimeZoneInfo.Utc);
            }
            public void Type(string text) { Page.Field.Text = ""; Page.Field.Insert(text); }
            public void Enter() { Page.Field.Key(Keys.Enter, false, false); }
            public PanelLayout Lay(float height = 2000) { var l = new PanelLayout(1f, false) { MostHeight = height }; Page.Build(l); return l; }
            public void Press(int id, int index = 0) { Page.Click(Lay().Find(id, index)); }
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
            // paused, quiet, only in games, fullscreen, exclusive, a call ringing
            Func<bool, bool, bool, bool, bool, bool, CardGate> gate = ReminderService.Gate;
            Eq(CardGate.Show, gate(false, false, false, false, false, false), "on the desktop");
            Eq(CardGate.Show, gate(false, false, false, true, false, false), "over a game");
            Eq(CardGate.Wait, gate(true, false, false, false, false, false), "paused");
            Eq(CardGate.Wait, gate(false, true, false, false, false, false), "quiet hours");
            Eq(CardGate.Wait, gate(false, false, true, false, false, false), "only in games, on the desktop");
            Eq(CardGate.Show, gate(false, false, true, true, false, false), "only in games, in one");
            Eq(CardGate.Wait, gate(false, false, false, false, false, true), "a call has the card");
            Eq(CardGate.SoundOnly, gate(false, false, false, true, true, false), "a game that nothing can be drawn over");
            Eq(CardGate.Wait, gate(false, true, false, true, true, false), "quiet is quiet there too");

            using (var d = new Desk())
            {
                var cards = new List<string>(); int sounds = 0;
                Action<CardGate> turn = g => d.Service.Deliver(g, x => cards.Add(string.Join("+", x.Select(r => r.Text))), () => sounds++);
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
            Eq("Reminders / Time is up  +1", head + " / " + line, "a timer, and one more");
            timer.Missed = true;
            t = ReminderService.Card(new[] { timer }, Sunday.AddDays(1), TimeZoneInfo.Utc);
            Eq(true, t.Own.StartsWith("Due ") && !t.Own.Contains("Today"), "missed: when it was due: " + t.Own);
        }

        /// <summary>The page inside the island: the second-by-second refresh runs only while it is open and a timer runs.</summary>
        static void PageInIsland()
        {
            using (var d = new Desk())
            using (var f = new IslandForm(new Settings { Island = IslandMode.Compact, IslandMedia = false, IslandDiscord = false, IslandHub = false }, x => x(), Path.Combine(d.Dir, "i.ini"), Path.Combine(d.Dir, "d.dat"), new FakeWorld()))
            {
                var page = new ReminderPanel(d.Service, TimeZoneInfo.Utc);
                f.Registry = new[] { new PanelInfo("reminders", true, () => page) };
                f.RunHeadless(false);
                f.Open_();
                Eq(false, f.Ticking, "open, no timer: nothing ticks");
                page.Click(f.CurrentLayout.Panel.Find(ReminderPanel.Preset, 0));
                Eq(true, f.Ticking, "a timer started while open: ticks");
                page.Click(f.CurrentLayout.Panel.Find(ReminderPanel.Pause));
                Eq(false, f.Ticking, "paused: stops");
                page.Click(f.CurrentLayout.Panel.Find(ReminderPanel.Pause));
                f.Collapse();
                Eq(false, f.Ticking, "closed: stops");
                f.Open_();
                Eq(true, f.Ticking, "opened again while it runs");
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
