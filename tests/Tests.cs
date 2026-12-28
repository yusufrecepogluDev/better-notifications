using System;
using System.Drawing;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace BetterNotifications
{
    /// <summary>Plain console tests, run with: build.ps1 -Test. All names are made up.</summary>
    static partial class Tests
    {
        static int failed, passed;
        const string WA = AppCatalog.WhatsAppId, DC = "com.squirrel.Discord.Discord", OP = "OperaSoftware.OperaGXWebBrowser.1";

        static void Eq<T>(T expected, T actual, string what)
        {
            if (EqualityComparer<T>.Default.Equals(expected, actual)) { passed++; return; }
            failed++;
            Console.WriteLine("FAIL " + what + ": expected <" + expected + ">, got <" + actual + ">");
        }

        static string WaXml(string chat, string title, string body, string extra)
        {
            return "<toast launch=\"action=Click&amp;key=msg%3Afalse_" + chat + "_ABC&amp;tag=x\"><visual><binding template=\"ToastGeneric\"><text>" + title + "</text><text>" + body + "</text>" + extra
                + "<image src=\"https://media-ist1-2.cdn.whatsapp.net/v/a.jpg?x=1&amp;y=2\" placement=\"appLogoOverride\" hint-crop=\"circle\"/></binding></visual></toast>";
        }

        static Toast P(string app, string xml, string tag = null) { return ToastParser.Parse(1, app, "App", xml, tag, null); }

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern int GetGuiResources(IntPtr process, int what);

        /// <summary>For a form in a test: runs what is posted at once, but only on this thread. What a worker thread posts is left out: two threads must never draw at the same time.</summary>
        static Action<Action> HereOnly()
        {
            int here = System.Threading.Thread.CurrentThread.ManagedThreadId;
            return a => { if (System.Threading.Thread.CurrentThread.ManagedThreadId == here) a(); };
        }

        static int Main(string[] args)
        {
            // Parts that share nothing, so build.ps1 can run them side by side, each in a process of its own. No part: everything.
            // The tests of the ring window use one file in the settings folder, so they stay together.
            string part = args.Length > 1 ? args[1] : "";
            Log.Folder = Path.Combine(Path.GetTempPath(), "bn-test-log-" + Guid.NewGuid().ToString("N"));      // never the real log
            Net.Transport = (r, ct) => { throw new InvalidOperationException("no test may go online"); };
            try { return Run(args, part); }
            finally { try { Directory.Delete(Log.Folder, true); } catch (Exception) { } }
        }

        static string LangFolder = "src\\lang";

        static int Run(string[] args, string part)
        {
            if (args.Length > 0) LangFolder = args[0];
            if (part == "" || part == "cards") { WhatsApp(); Discord(); Browser(); Filters(); Kinds(); ManyEmojiCards(); Config(); MoreSettings(); Languages(args.Length > 0 ? args[0] : "src\\lang"); Pictures(); Clicks(); BadgePlace(); GlassTint(); }
            if (part == "" || part == "ring") { RingWindow(); RingWindowMoves(); RingWindowSlow(); RingCard(); }
            if (part == "" || part == "island") Island();
            if (part == "" || part == "clip") Clips();
            if (part == "" || part == "reminders") ReminderTests();
            if (part == "" || part == "reminderpage") ReminderPageTests();
            if (part == "" || part == "toprow") TopRow();
            if (part == "" || part == "status") Status();
            if (part == "" || part == "popups") Popups();
            if (part == "" || part == "recent") RecentTests();
            if (part == "" || part == "clippage") ClipPageTests();
            if (part == "" || part == "shelfpage") ShelfPageTests();
            if (part == "" || part == "net") NetTests(args.Length > 0 ? args[0] : "src\\lang");
            if (part == "" || part == "weather") WeatherTests();
            if (part == "" || part == "weatherwindow") WeatherWindowTests();
            if (part == "" || part == "wallpaper") WallpaperTests();
            if (part == "" || part == "preview") PreviewTests();
            if (part == "" || part == "lyrics") LyricsTests();
            if (part == "" || part == "update") UpdateTests(args.Length > 0 ? args[0] : "src\\lang");
            if (part == "" || part == "quick") QuickTests();
            if (part == "" || part == "notespage") NotesPageTests();
            if (part == "" || part == "calendar") CalendarPageTests();
            if (part == "" || part == "dock") DockTests();
            if (part == "" || part == "tasks") TasksTests();
            if (part == "" || part == "time") ScreenTimeTests();
            if (part == "" || part == "search") SearchTests();
            if (part == "" || part == "tools") ToolsTests();
            int link;
            if (part == "") IslandLink(-1);
            else if (part.StartsWith("link") && int.TryParse(part.Substring(4), out link)) IslandLink(link);
            if (part == "count") { Console.WriteLine(Links.Length); return 0; }
            if (passed + failed == 0) { Console.WriteLine("No tests in part " + part); return 2; }
            Console.WriteLine(passed + " passed, " + failed + " failed");
            return failed == 0 ? 0 : 1;
        }

        static void WhatsApp()
        {
            var t = P(WA, WaXml("123%40lid", "Deniz", "hi: there", "<group><subgroup><text>3 unread</text></subgroup></group>"));
            Eq(ToastKind.Direct, t.Kind, "person kind");
            Eq("Deniz", t.Title, "person title");
            Eq("hi: there", t.Body, "person body keeps colon, drops footer");
            Eq("https://media-ist1-2.cdn.whatsapp.net/v/a.jpg?x=1&y=2", t.ImageSrc, "picture address");

            t = P(WA, WaXml("120363%40g.us", "Raid night", "Mert: ready?", ""));
            Eq(ToastKind.Group, t.Kind, "group kind");
            Eq("Raid night", t.Title, "group title");
            Eq("Mert", t.Sender, "group sender");
            Eq("ready?", t.Body, "group body");
            // A group message whose key also carries the writer's own id is still a group
            Eq(ToastKind.Group, P(WA, WaXml("120363%40g.us_XYZ_55%40lid", "G", "A: b", "")).Kind, "group with participant id");

            string call = "<toast launch=\"todo\" scenario=\"incomingCall\"><visual><binding template=\"ToastGeneric\"><text>Deniz</text><text>Voice call</text></binding></visual></toast>";
            Eq(ToastKind.Call, P(WA, call).Kind, "call by scenario");
            Eq(ToastKind.Call, P(WA, call.Replace(" scenario=\"incomingCall\"", ""), "VoipToast.Incoming").Kind, "call by tag");
            Eq(true, P(WA, call).Ringing, "an incoming call rings");
            Eq(true, P("com.squirrel.Discord.Discord", call).Ringing, "so does one from another app");
            Eq(false, P(WA, call, "VoipToast.AcceptedElsewhere").Ringing, "a call answered elsewhere does not ring");
            var missed = P(WA, call.Replace(" scenario=\"incomingCall\"", "").Replace("Voice call", "Missed voice call"), "VoipToast.Missed");
            Eq("Call False", missed.Kind + " " + missed.Ringing, "a missed call does not ring");
            string head, line;
            OverlayForm.CardText(missed, CardContent.Sender, true, out head, out line);
            Eq("Deniz|Missed voice call", head + "|" + line, "a missed call is not shown as an incoming one");
            Eq(true, P(WA, call, "VoipToast.AcceptedElsewhere").Skip, "answered elsewhere is skipped");

            t = ToastParser.Parse(1, WA, "WhatsApp", null, null, new[] { "Deniz", "hi" });
            Eq("Deniz", t.Title, "texts from API when there is no XML");
            Eq("hi", ToastParser.Parse(1, WA, "WhatsApp", "<toast><broken", null, new[] { "Deniz", "hi" }).Body, "broken XML falls back");
            Eq("", P(WA, "<!DOCTYPE a [<!ENTITY x \"y\">]><toast><visual><binding><text>&x;</text></binding></visual></toast>").Title, "DTD refused");
        }

        static void Discord()
        {
            Func<string, string> x = title => "<?xml version=\"1.0\"?><toast><visual><binding template=\"ToastGeneric\"><text>" + title + "</text><text>hello</text><image placement=\"appLogoOverride\" src=\"C:\\a.png\"/></binding></visual></toast>";
            var t = P(DC, x("\u2068Mert\u2069 (\u2068#general\u2069, \u2068Text channels\u2069)"));
            Eq(ToastKind.Group, t.Kind, "server kind");
            Eq("#general", t.Title, "channel");
            Eq("Mert", t.Sender, "channel writer");
            Eq("C:\\a.png", t.ImageSrc, "picture file");
            Eq(ToastKind.Direct, P(DC, x("Mert")).Kind, "DM kind");
            Eq(ToastKind.Direct, P(DC, x("Mert (he/him)")).Kind, "DM with brackets in the name");
        }

        static void Browser()
        {
            Func<string, string> x = url => "<toast launch=\"0|1|Default|Opera|0|" + url + "|n#x\"><visual><binding template=\"ToastGeneric\"><text>T</text><text>B</text><text placement=\"attribution\">site</text></binding></visual></toast>";
            var t = P(OP, x("https://www.youtube.com/"));
            Eq("youtube.com", t.Host, "host without www");
            Eq("B", t.Body, "attribution is not body");
            Eq("youtube.com", t.Source, "unknown site shown by address");
            t = P(OP, x("https://web.whatsapp.com/|n#https://web.whatsapp.com#120363@g.us"));
            Eq(ToastKind.Group, t.Kind, "WhatsApp Web group");
            Eq("WhatsApp Web", t.Source, "known site name");
        }

        static void Filters()
        {
            var s = new Settings();
            var wa = Settings.DefaultRule(WA, "WhatsApp"); s.Apps[WA] = wa;
            var person = P(WA, WaXml("1%40lid", "İrem Işık", "a", "")); var group = P(WA, WaXml("1%40g.us", "Raid night", "Mert: a", ""));
            Eq(null, Filter.Check(s, person), "person shown by default");
            Eq(null, Filter.Check(s, group), "group shown by default");
            wa.Group = false;
            Eq("groups off", Filter.Check(s, group), "groups off");
            Eq(null, Filter.Check(s, person), "groups off leaves people alone");
            wa.Group = true; wa.Direct = false;
            Eq("direct messages off", Filter.Check(s, person), "people off");
            Eq(null, Filter.Check(s, group), "people off leaves groups alone");
            wa.Direct = true;
            wa.Only.Add("irem");
            Eq(null, Filter.Check(s, person), "only-list, Turkish dotted I");
            Eq("not on the only-show list", Filter.Check(s, group), "only-list hides others");
            wa.Only[0] = "mert";
            Eq(null, Filter.Check(s, group), "only-list matches the writer in a group");
            wa.Only.Clear(); wa.Hide.Add("raid");
            Eq("on the hide list", Filter.Check(s, group), "hide list");
            wa.Hide.Clear(); wa.Alert = AlertLevel.CardOnly; s.Vip.Add("ISIK");
            Filter.Check(s, person); Filter.Check(s, group);
            Eq(AlertLevel.Full, person.Alert, "important person gets the full alert");
            Eq(AlertLevel.CardOnly, group.Alert, "others keep the app's level");
            wa.On = false;
            Eq("app off", Filter.Check(s, person), "app off beats important people");

            var yt = new Toast { AppId = OP, Host = "youtube.com", Title = "x" }; var web = new Toast { AppId = OP, Host = "web.whatsapp.com", Title = "x" };
            Eq("site off", Filter.Check(s, yt), "ordinary sites start off");
            Eq(null, Filter.Check(s, web), "messaging sites start on");
            Eq(null, Filter.Check(s, new Toast { AppId = OP, Host = "canary.discord.com", Title = "x" }), "subdomain of a messaging site starts on");
            Eq("site off", Filter.Check(s, new Toast { AppId = OP, Host = "notdiscord.com", Title = "x" }), "lookalike is not a messaging site");
            var op = Settings.DefaultRule(OP, "Opera"); op.Sites["youtube.com"] = true; op.Sites["web.whatsapp.com"] = false; s.Apps[OP] = op;
            Eq(null, Filter.Check(s, yt), "site switched on");
            Eq("site off", Filter.Check(s, web), "site switched off");
            Eq("app off", Filter.Check(s, new Toast { AppId = "com.nvidia.nvapp", Title = "x" }), "other apps start off");
        }

        static void Kinds()
        {
            foreach (var id in new[] { WA, DC, "org.whispersystems.signal-desktop", "TelegramMessengerLLP.TelegramDesktop_t4vj0pshhgkwm!Telegram.TelegramDesktop.Store", "MSTeams_8wekyb3d8bbwe!MSTeams" })
                Eq(AppKind.Chat, AppCatalog.KindOf(id), "chat: " + id);
            foreach (var id in new[] { OP, "Chrome", "MSEdge", "308046B0AF4A39CB", "Brave" })
                Eq(AppKind.Browser, AppCatalog.KindOf(id), "browser: " + id);
            foreach (var id in new[] { "com.squirrel.SignalRgb.SignalRgb", "SignalRGB", "com.hoyoverse.ZenlessZoneZero", "Cooperation.Game", "com.nvidia.nvapp", "SquareEnix.BravelyDefault", "ChromeRunner.Game", "SlackerSim" })
                Eq(AppKind.Other, AppCatalog.KindOf(id), "other: " + id);
        }

        static void ManyEmojiCards()
        {
            // The text cache must never throw away a picture the current card still needs
            string error = "";
            using (var bmp = new System.Drawing.Bitmap(800, 300))
            using (var g = System.Drawing.Graphics.FromImage(bmp))
            using (var o = new OverlayForm(new Settings()))
                try
                {
                    for (int i = 0; i < 80; i++)
                        o.DrawForScreenshot(g, new System.Drawing.Rectangle(0, 0, 800, 300), new Toast { AppName = "App", Title = "Deniz \U0001F338", Body = "message " + i, Kind = ToastKind.Direct },
                            null, new Settings { Content = CardContent.Message, Style = CardStyle.Solid }, null);
                }
                catch (Exception ex) { error = ex.GetType().Name; }
            Eq("", error, "80 cards from a name with an emoji");
        }

        static void Config()
        {
            var s = new Settings { Position = CardPosition.TopLeft, Content = CardContent.Message, Edge = 0, Volume = 30, Seconds = 15, Sound = SoundKind.Drop, Language = "tr", Theme = "dark" };
            s.Vip.AddRange(new[] { "Ayşe", "Can" });
            var r = Settings.DefaultRule("Chrome._crx_x=y", "A = B"); r.Sites["youtube.com"] = true; r.Group = false; r.Only.Add("Ali Veli"); r.Alert = AlertLevel.CardOnly;
            s.Apps[r.Id] = r;
            Eq(s.Serialize(), Settings.Parse(s.Serialize()).Serialize(), "settings survive save and load");
            Eq("A = B", Settings.Parse(s.Serialize()).Apps[r.Id].Name, "name with an equals sign");
            var bad = Settings.Parse("Position=Nowhere\nSeconds=999\nEdge=-4\nSize=x\n[app ]\ngarbage\n");
            Eq(CardPosition.Bottom, bad.Position, "unknown value keeps the default");
            Eq(60, bad.Seconds, "number is kept in range");
            Eq(0, bad.Edge, "negative number is kept in range");
            Eq(CardPosition.Bottom, Settings.Parse("Position=77").Position, "undefined enum number");

            var old = Settings.FromOld("Kisiler=Ayşe\nSadeceKisiler=1\nSes=0\nKenarEfekti=1\nEfektGucu=2\nKonum=UstSag\nSure=5");
            Eq("Ayşe", old.Vip.Single(), "old names become important people");
            Eq("Ayşe", old.Apps[WA].Only.Single(), "old only-these-people carries over");
            Eq(SoundKind.Off, old.Sound, "old sound off");
            Eq(3, old.Edge, "old effect strength");
            Eq(CardPosition.TopRight, old.Position, "old position");
            Eq(0, Settings.FromOld("Kisiler=\nSadeceKisiler=1").Apps.Count, "old empty list does not hide everyone");
        }

        static void MoreSettings()
        {
            var s = new Settings();
            Eq("False 1380 480 Active False", s.Quiet + " " + s.QuietFrom + " " + s.QuietTo + " " + s.Screen + " " + s.IslandHover, "the newer settings change nothing until chosen");
            var day = new DateTime(2026, 3, 5);
            Eq(false, s.IsQuiet(day.AddHours(2)), "quiet hours are off by default");
            s.Quiet = true;
            Eq("False True True True False False", s.IsQuiet(day.AddMinutes(22 * 60 + 59)) + " " + s.IsQuiet(day.AddHours(23)) + " " + s.IsQuiet(day) + " " + s.IsQuiet(day.AddMinutes(7 * 60 + 59)) + " " + s.IsQuiet(day.AddHours(8)) + " " + s.IsQuiet(day.AddHours(12)), "quiet hours past midnight");
            s.QuietFrom = 13 * 60 + 15; s.QuietTo = 14 * 60;
            Eq("False True False", s.IsQuiet(day.AddHours(13)) + " " + s.IsQuiet(day.AddMinutes(13 * 60 + 15)) + " " + s.IsQuiet(day.AddHours(14)), "quiet hours within a day");
            s.Screen = CardScreen.Main; s.IslandHover = true;
            var wa = Settings.DefaultRule(AppCatalog.WhatsAppId, "WhatsApp"); wa.Sound = SoundKind.Knock; s.Apps[wa.Id] = wa;
            var dc = Settings.DefaultRule("com.squirrel.Discord.Discord", "Discord"); s.Apps[dc.Id] = dc;
            var back = Settings.Parse(s.Serialize());
            Eq("True 795 840 Main True", back.Quiet + " " + back.QuietFrom + " " + back.QuietTo + " " + back.Screen + " " + back.IslandHover, "the newer settings survive save and load");
            Eq("Knock Bell Bell", back.SoundFor(wa.Id) + " " + back.SoundFor(dc.Id) + " " + back.SoundFor(""), "an app's own sound, else the general one");
            Eq(false, back.Apps[dc.Id].Sound.HasValue, "no own sound stays that way");
            back.Sound = SoundKind.Off;
            Eq("Knock Off", back.SoundFor(wa.Id) + " " + back.SoundFor(dc.Id), "an app can ring while the rest is silent");
            var odd = Settings.Parse("Quiet=1\nQuietFrom=25:90\nQuietTo=\nScreen=5\n[app x]\nSound=nonsense\n");
            Eq("1380 480 Active", odd.QuietFrom + " " + odd.QuietTo + " " + odd.Screen, "broken values keep the default");
            Eq(false, odd.Apps["x"].Sound.HasValue, "an unknown sound is no own sound");
            odd.QuietTo = odd.QuietFrom;
            Eq(false, odd.IsQuiet(day.AddMinutes(odd.QuietFrom)), "the same start and end is never quiet");

            var v = new Settings(); v.Vip.Add("Deniz");
            var t = TrayApp.SampleToast(); t.Title = "Deniz";
            Filter.Check(v, t);
            Eq(true, t.Important, "an important person is known as one");
            t = TrayApp.SampleToast(); t.Title = "Can";
            Filter.Check(v, t);
            Eq(false, t.Important, "others are not");

            Eq(day.AddHours(8), TrayApp.NextMorning(day.AddHours(1)), "after midnight: this morning");
            Eq(day.AddHours(32), TrayApp.NextMorning(day.AddHours(8)), "at eight: tomorrow");
            Eq(day.AddHours(32), TrayApp.NextMorning(day.AddHours(22)), "in the evening: tomorrow");

            Lang.Use("en");
            var q = new Settings { Quiet = true };
            string end = day.AddHours(8).ToShortTimeString();
            Eq("Quiet hours until " + end, TrayApp.StatusText(q, false, DateTime.MaxValue, WatcherState.Listening, 3, day.AddHours(23)), "quiet hours are named");
            Eq("3 unread", TrayApp.StatusText(q, false, DateTime.MaxValue, WatcherState.Listening, 3, day.AddHours(12)), "outside them the count is back");
            Eq("Paused until " + end, TrayApp.StatusText(q, true, day.AddHours(8), WatcherState.Listening, 0, day), "a pause with an end says when");
            Eq("Paused", TrayApp.StatusText(q, true, DateTime.MaxValue, WatcherState.Listening, 0, day), "a pause without one does not");
            Eq(Lang.T("status.permission"), TrayApp.StatusText(q, false, DateTime.MaxValue, WatcherState.NoPermission, 0, day), "a problem is not hidden by quiet hours");
        }

        static void Languages(string dir)
        {
            foreach (var f in Directory.GetFiles(dir, "*.ini"))
            {
                string code = Path.GetFileNameWithoutExtension(f);
                Lang.Use(code);
                Eq(code, Lang.Code, code + " can be chosen");
                Eq(code == "ar", Lang.RightToLeft, code + " direction");
            }
            Lang.Use("xx");
            Eq("en", Lang.Code, "unknown language falls back to English");
            Eq(true, Lang.StartsRightToLeft("(1) مرحبا"), "Arabic text");
            Eq(false, Lang.StartsRightToLeft("Deniz مرحبا"), "Latin text with Arabic in it");
            Eq(false, Lang.StartsRightToLeft("你好"), "Chinese text");
            Eq(15, Directory.GetFiles(dir, "*.ini").Length, "languages in the folder");
            var en = Lang.Parse(File.ReadAllText(Path.Combine(dir, "en.ini"), Encoding.UTF8));
            foreach (var f in Directory.GetFiles(dir, "*.ini"))
            {
                var l = Lang.Parse(File.ReadAllText(f, Encoding.UTF8));
                string n = Path.GetFileName(f);
                Eq("", string.Join(" ", en.Keys.Except(l.Keys).ToArray()), n + " missing keys");
                Eq("", string.Join(" ", l.Keys.Except(en.Keys).ToArray()), n + " unknown keys");
                foreach (var k in en.Keys.Where(l.ContainsKey)) Eq(en[k].Contains("{0}"), l[k].Contains("{0}"), n + " {0} in " + k);
            }
        }

        static void Pictures()
        {
            Eq(true, Avatars.IsAllowedUrl("https://media-ist1-2.cdn.whatsapp.net/v/a.jpg"), "WhatsApp picture server");
            foreach (var u in new[] { "http://media.cdn.whatsapp.net/a", "https://evil.com/a", "https://whatsapp.net.evil.com/a", "https://evilwhatsapp.net/a", "https://a.whatsapp.net:8443/a", "file:///c:/a", "", "C:\\a.png" })
                Eq(false, Avatars.IsAllowedUrl(u), "refused: " + u);
            Eq("DI", Avatars.Initials("Deniz ışık").Replace('İ', 'I'), "initials");
            Eq("?", Avatars.Initials("🔥"), "initials of an emoji name");
        }

        static void Clicks()
        {
            Eq(true, OverlayForm.CanClick(true, true, false, true, 0), "cursor moved onto the card");
            Eq(false, OverlayForm.CanClick(false, true, false, true, 9), "game hides the cursor");
            Eq(false, OverlayForm.CanClick(true, false, false, true, 9), "cursor beside the card");
            Eq(false, OverlayForm.CanClick(true, true, true, true, 9), "dragging across the card");
            Eq(false, OverlayForm.CanClick(true, true, false, false, 0.3), "card came up under the cursor");

            const string id = "local_01234567-89ab-cdef-0123-456789abcdef", claude = "Claude_pzs8sxrjxfjjc!Claude";
            Eq("claude://claude.ai/epitaxy/" + id, Opener.ClaudeLink(P(claude, "<toast/>", "idle-" + id)), "Claude session from the tag");
            Eq("claude://claude.ai/epitaxy/" + id, Opener.ClaudeLink(P(claude, "<toast launch='type=click&amp;tag=idle-" + id + "'/>")), "Claude session from the launch data");
            Eq(null, Opener.ClaudeLink(P(claude, "<toast/>", "idle-local_01234567-89ab~0011223344556677")), "cut off Claude session");
            Eq(null, Opener.ClaudeLink(P(WA, "<toast/>", "idle-" + id)), "other apps do not open Claude");

            var t = P(WA, "<toast launch='https://example.com/a' activationType='protocol'/>");
            Eq(true, t.Protocol && Opener.SafeLink(t.Launch), "web link");
            Eq(true, Opener.SafeLink("ms-settings:display"), "app link");
            foreach (var bad in new[] { "", "calc.exe", "C:\\Windows\\a.exe", "file:///C:/a.exe", "\\\\server\\a.exe", "shell:startup", "javascript:alert(1)" }) Eq(false, Opener.SafeLink(bad), "not a safe link: " + bad);
        }

        static void BadgePlace()
        {
            Eq(24, OverlayForm.BadgeTop(24, false, 500, 10), "badge stays in its corner");
            Eq(true, BadgeForm.TakesClicks(true, false, false), "badge: on the desktop it takes clicks");
            Eq(true, BadgeForm.TakesClicks(true, true, true), "badge: over a game with a visible cursor too");
            Eq(false, BadgeForm.TakesClicks(true, true, false), "badge: a game that hides the cursor gets its clicks");
            Eq(false, BadgeForm.TakesClicks(false, false, true), "badge: clicks switched off");
            Eq(112, OverlayForm.BadgeTop(24, true, 102, 10), "badge sits under a card in the same corner");
            Eq(24, OverlayForm.BadgeTop(24, true, -60, 10), "badge waits in the corner until the card reaches it");
        }

        static void GlassTint()
        {
            // Settings window and tray talk through windows; an app the tray has just seen must not undo a change made in the window
            string heard = "";
            using (var other = new Link((n, text) => heard = n + ":" + text))
            {
                Eq(true, Link.Send(other.Handle, Note.Change, "Ada ışık 🔥\n=1"), "message arrives");
                Eq("Change:Ada ışık 🔥\n=1", heard, "message is unchanged");
            }
            Eq(false, Link.Send(new IntPtr(1), Note.Show, ""), "message to a window that is gone");
            var mine = Settings.Parse("[app A]\nOn=0\nSite.x.com=0\n");
            Eq(true, Ui.SettingsProcess.Merge(mine, Settings.Parse("[app A]\nOn=1\nSite.x.com=1\nSite.y.com=1\n[app B]\nOn=1\n")), "something new was seen");
            Eq("False False True True", mine.Apps["A"].On + " " + mine.Apps["A"].Sites["x.com"] + " " + mine.Apps["A"].Sites["y.com"] + " " + mine.Apps["B"].On, "only the new parts are taken over");

            // Cards must not leave anything behind
            using (var bmp = new Bitmap(900, 300))
            using (var g = Graphics.FromImage(bmp))
            using (var o = new OverlayForm(new Settings()))
            using (var me = System.Diagnostics.Process.GetCurrentProcess())
            {
                int start = 0; long memory = 0;
                for (int i = 0; i < 220; i++)
                {
                    if (i == 20) { GC.Collect(); GC.WaitForPendingFinalizers(); me.Refresh(); start = GetGuiResources(me.Handle, 0); memory = me.PrivateMemorySize64; }
                    o.DrawForScreenshot(g, new Rectangle(0, 0, 900, 300), new Toast { AppName = "WhatsApp", Kind = ToastKind.Direct, Ringing = i % 3 == 0, Title = "Ada " + i, Body = "x", Count = 1 }, new Bitmap(160, 160),
                        new Settings { Style = i % 2 == 0 ? CardStyle.Glass : CardStyle.Solid }, bmp);
                }
                GC.Collect(); GC.WaitForPendingFinalizers(); me.Refresh();
                Eq(true, GetGuiResources(me.Handle, 0) - start <= 5, "200 cards leave no graphics objects behind");
                Eq(true, me.PrivateMemorySize64 - memory < 8 << 20, "200 cards leave no memory behind");
            }
            Eq(true, Glass.TintFor(40) < .2f, "dark game: the glass stays clear");
            foreach (float light in new[] { 130f, 180f, 255f })
            {
                float t = Glass.TintFor(light);
                Eq(true, light * (1 - t) + 31 * t <= 107, "bright game: dark enough for white text, " + light);
            }
        }

        // ------------------------------------------------------------------ WhatsApp's own ring window

        delegate void Edit(ref WinInfo w);

        static WinInfo Win_(Edit change)
        {
            var w = new WinInfo { Process = "WhatsApp.Root", Class = "WinUIDesktopWin32WindowClass", Width = 420, Height = 300, Scale = 1.25f, Visible = true, Buttons = 2, Accept = true, Decline = true };
            change(ref w);
            return w;
        }

        static bool Ring(Edit change) { string why; return RingRules.IsRing(Win_(change), out why); }

        static void RingWindow()
        {
            Eq(true, Ring((ref WinInfo w) => { }), "two labelled buttons in a small window is a ring");
            Eq(true, Ring((ref WinInfo w) => { w.Process = "whatsapp.root.exe"; }), "process name with .exe and other case");
            Eq(false, Ring((ref WinInfo w) => { w.Process = "msedgewebview2"; }), "another process");
            Eq(false, Ring((ref WinInfo w) => { w.Process = ""; }), "unknown process");
            Eq(false, Ring((ref WinInfo w) => { w.Visible = false; }), "not visible");
            Eq(false, Ring((ref WinInfo w) => { w.Minimized = true; }), "minimized");
            Eq(false, Ring((ref WinInfo w) => { w.Width = 1400; w.Height = 900; }), "the main window is too big");
            Eq(false, Ring((ref WinInfo w) => { w.Width = 1100; w.Height = 700; w.Scale = 1; w.Accept = false; w.Decline = false; w.Buttons = 0; }), "the main window has no call buttons");
            Eq(false, Ring((ref WinInfo w) => { w.Width = 40; w.Height = 30; }), "tiny window");
            Eq(false, Ring((ref WinInfo w) => { w.Accept = false; }), "only one of the two buttons");
            Eq(false, Ring((ref WinInfo w) => { w.Decline = false; }), "only one of the two buttons, the other way");
            Eq(false, Ring((ref WinInfo w) => { w.Accept = false; w.Decline = false; w.Buttons = 0; }), "no buttons at all");
            Eq(false, Ring((ref WinInfo w) => { w.Buttons = 6; }), "a call in progress has more buttons");
            Eq(true, Ring((ref WinInfo w) => { w.Buttons = 3; }), "answer with video makes three");
            Eq(true, Ring((ref WinInfo w) => { w.Accept = false; w.Decline = false; w.RingAddress = true; }), "the ring address alone is evidence");
            Eq(false, Ring((ref WinInfo w) => { w.Accept = false; w.Decline = false; w.RingAddress = true; w.Width = 1400; w.Height = 900; }), "the ring address does not make a big window a ring");
            Eq(true, Ring((ref WinInfo w) => { w.Width = 525; w.Height = 375; w.Scale = 1.25f; }), "size is judged in logical units: bigger screens, bigger pixels");
            Eq(false, Ring((ref WinInfo w) => { w.Width = 525; w.Height = 375; w.Scale = 0.5f; }), "and not in pixels");
            string why;
            RingRules.IsRing(Win_((ref WinInfo w) => { }), out why);
            Eq(true, why.Contains("class=WinUIDesktopWin32WindowClass") && why.Contains("buttons=2") && why.Contains("accept=True"), "the log says what was seen");

            Eq("accept", RingRules.RoleOf("AcceptButton", ""), "accept by id");
            Eq("decline", RingRules.RoleOf("btn_decline", "x"), "decline by id");
            Eq("decline", RingRules.RoleOf("", "Hang up"), "hang up");
            foreach (var n in new[] { "Accept", "Answer call", "Yanıtla", "Aceptar", "Atender", "Accepter", "Annehmen", "Accetta", "Принять", "接听", "応答", "수락", "Terima", "Chấp nhận", "स्वीकार", "قبول" })
                Eq("accept", RingRules.RoleOf("", n), "accept label: " + n);
            foreach (var n in new[] { "Decline", "Reddet", "Rechazar", "Recusar", "Refuser", "Ablehnen", "Rifiuta", "Отклонить", "拒绝", "拒否", "거절", "Tolak", "Từ chối", "अस्वीकार", "رفض" })
                Eq("decline", RingRules.RoleOf("", n), "decline label: " + n);
            Eq("", RingRules.RoleOf("Mute", "Mute microphone"), "mute is neither");
            Eq(true, RingRules.IsTitleBarPart("Close") && RingRules.IsTitleBarPart("minimize") && !RingRules.IsTitleBarPart("Accept"), "caption buttons are not offered");

            Eq("Deniz", RingRules.PickName(new[] { "WhatsApp", "00:03", "Deniz", "Incoming" }, new[] { "Accept" }), "caller is the first real text");
            Eq("", RingRules.PickName(new[] { "WhatsApp", "12:30", "Accept" }, new[] { "Accept" }), "no caller found");
            Eq("", RingRules.PickName(new[] { new string('x', 90) }, new string[0]), "a long text is not a name");

            // Calls get the rules of any other notification, and a card even without a name
            var ring = TrayApp.RingToast(new RingInfo { Id = 0x80000001u, CanAct = true });
            var s = new Settings();
            Eq("WhatsApp|Incoming call|True", ring.Source + "|" + ring.Body + "|" + ring.Buttons, "ring toast without a name");
            Eq(null, Filter.Check(s, ring), "an unnamed ring is not filtered out as empty");
            var named = TrayApp.RingToast(new RingInfo { Id = 0x80000002u, Caller = "Deniz" });
            Eq(false, named.Buttons, "no buttons unless both can be pressed");
            string head, line;
            OverlayForm.CardText(named, CardContent.Sender, true, out head, out line);
            Eq("Deniz|Incoming call", head + "|" + line, "card of a named ring");
            var rule = Settings.DefaultRule(WA, "WhatsApp"); s.Apps[WA] = rule;
            rule.Calls = false;
            Eq("calls off", Filter.Check(s, named), "calls off hides the ring card too");
            rule.Calls = true; rule.Hide.Add("deniz");
            Eq("on the hide list", Filter.Check(s, named), "hide list works on the caller read from the window");
            rule.Hide.Clear(); rule.Only.Add("Mert");
            Eq("not on the only-show list", Filter.Check(s, named), "only list too");
            rule.Only.Clear(); rule.On = false;
            Eq("app off", Filter.Check(s, named), "app off");

            // One call, one card
            var toast = new Toast { AppId = WA, Kind = ToastKind.Call, Ringing = true, Id = 7 };
            Eq(true, TrayApp.SameCall(toast, named), "notification and window of one call");
            Eq(true, TrayApp.SameCall(toast, ring), "and without a name");
            Eq(false, TrayApp.SameCall(null, named), "no card up");
            Eq(false, TrayApp.SameCall(new Toast { AppId = WA, Kind = ToastKind.Call, Ringing = false }, named), "a missed call does not hold the next one back");
            Eq(false, TrayApp.SameCall(new Toast { AppId = DC, Kind = ToastKind.Call, Ringing = true }, named), "another app's call is another call");
            Eq(false, TrayApp.SameCall(new Toast { AppId = WA, Kind = ToastKind.Direct, Ringing = false }, named), "a message is not a call");

            // The card of "Show a test call" (no id) must never stand in for a real ring
            Eq(false, TrayApp.SameCall(new Toast { AppId = WA, Kind = ToastKind.Call, Ringing = true, Id = 0 }, named), "a test call does not swallow a real one");

            // The window may only be hidden when the user can really press our buttons now
            Eq(true, TrayApp.MayHideRing(true, true, false), "buttons and a visible cursor: hide");
            Eq(false, TrayApp.MayHideRing(false, true, false), "no buttons: the pop-out is the only way to answer");
            Eq(false, TrayApp.MayHideRing(true, false, false), "game hides the cursor: nothing can be clicked");
            Eq(false, TrayApp.MayHideRing(true, true, true), "exclusive fullscreen: the card may not be seen");

            // Answer with video / decline and message must not be mistaken for the plain buttons
            bool exact;
            Eq("accept", RingRules.Role("", "Answer", out exact), "plain answer"); Eq(true, exact, "plain answer is exact");
            Eq("accept", RingRules.Role("", "Answer with video", out exact), "answer with video is still an answer"); Eq(false, exact, "but not exact");
            Eq("decline", RingRules.Role("", "Decline and message", out exact), "decline and message"); Eq(false, exact, "not exact either");
            Eq(1, RingRules.Choose(new[] { false, true, false }), "one exact candidate wins");
            Eq(-1, RingRules.Choose(new[] { true, true }), "two exact candidates: no buttons");
            Eq(-1, RingRules.Choose(new[] { false }), "a loose match is never pressed, even alone");
            Eq(-1, RingRules.Choose(new[] { false, false }), "two loose candidates: no buttons");
            Eq(-1, RingRules.Choose(new bool[0]), "no candidates");

            // The cursor must be out of reach three times in a row before the window comes back
            Eq("0 1 2 0 1 2 3", string.Join(" ", new[] { TrayApp.NextBad(5, true), TrayApp.NextBad(0, false), TrayApp.NextBad(1, false), TrayApp.NextBad(2, true), TrayApp.NextBad(0, false), TrayApp.NextBad(1, false), TrayApp.NextBad(2, false) }.Select(n => n.ToString()).ToArray()), "bad samples count in a row");
            Eq(3, TrayApp.BadLimit, "three samples");

            // A change of screen scale changes pixels, not the window
            Eq(false, RingRules.SizeChanged(336, 240, 336.5, 240), "same logical size");
            Eq(true, RingRules.SizeChanged(336, 240, 900, 700), "a call in progress is much bigger");
            Eq(false, RingRules.SizeChanged(420 / 1.25, 300 / 1.25, 630 / 1.75, 450 / 1.75), "moved to a screen with other scaling");
            Eq("100,50", HiddenRecord.Clamp(100, 50, 300, 200, new Rectangle(0, 0, 1920, 1040)).X + "," + HiddenRecord.Clamp(100, 50, 300, 200, new Rectangle(0, 0, 1920, 1040)).Y, "a window on a screen stays");
            var c = HiddenRecord.Clamp(4000, -900, 300, 200, new Rectangle(0, 0, 1920, 1040));
            Eq("1620,0", c.X + "," + c.Y, "a window left on a screen that is gone is pulled back");

            Eq(true, new Settings().HideCallWindow, "hiding the ring window is on by default");
            Eq(false, Settings.Parse(new Settings { HideCallWindow = false }.Serialize()).HideCallWindow, "the choice survives saving");
            Eq(true, Settings.Parse("Position=Top\n").HideCallWindow, "an old file keeps the default");

            Eq(AfterAct.RevealAndShow, CallWindow.Outcome(true, false), "answer that did not work: show the window");
            Eq(AfterAct.RevealAndShow, CallWindow.Outcome(false, false), "decline that did not work: show the window");
            Eq(AfterAct.Reveal, CallWindow.Outcome(true, true), "after answering the call window comes back");
            Eq(AfterAct.WaitForClose, CallWindow.Outcome(false, true), "after declining it closes by itself");
            Eq(true, CallWindow.HoldMax > OverlayForm.MaxRing, "a window is held longer than a card rings, never shorter");
        }

        static void RingWindowMoves()
        {
            var rec = new HiddenRecord { Hwnd = 1234567, Class = "A|B".Replace("|", "_"), OldX = -5, OldY = 40, NewX = -900, NewY = 40 };
            var back = HiddenRecord.Parse(rec.Format());
            Eq(rec.Format(), back == null ? "" : back.Format(), "a hidden window is remembered in a file");
            foreach (var bad in new[] { "", "x", "0|a|1|2|3|4", "5|a|1|2|3", "5|a|1|2|3|z" }) Eq(true, HiddenRecord.Parse(bad) == null, "not a record: " + bad);
            Eq(true, rec.StillThere("A_B", -900, 40), "still where we left it");
            Eq(false, rec.StillThere("A_B", 100, 40), "somebody moved it: not ours to touch");
            Eq(false, rec.StillThere("Other", -900, 40), "a different window under the same number");

            // A real window of this process that is never shown: made, moved out of sight, and put back
            var np = new System.Windows.Forms.NativeWindow();
            np.CreateHandle(new System.Windows.Forms.CreateParams { ClassName = "STATIC", X = 120, Y = 80, Width = 300, Height = 200, Style = 0 });
            try
            {
                Win.RECT r;
                var held = CallWindow.MoveAway(np.Handle);
                Eq(true, held != null, "window moved");
                Win.GetWindowRect(np.Handle, out r);
                Eq(true, r.Right <= System.Windows.Forms.SystemInformation.VirtualScreen.Left, "it is left of every screen");
                Eq(true, System.IO.File.Exists(System.IO.Path.Combine(Settings.Dir, "held-window.txt")), "the way back is written down while it is hidden");
                Eq(true, CallWindow.BringBack(held), "window put back");
                Win.GetWindowRect(np.Handle, out r);
                Eq("120,80,300,200", r.Left + "," + r.Top + "," + (r.Right - r.Left) + "," + (r.Bottom - r.Top), "same place and size as before");
                Eq(false, System.IO.File.Exists(System.IO.Path.Combine(Settings.Dir, "held-window.txt")), "nothing is left in the file");
                CallWindow.BringBack(held);
                Win.GetWindowRect(np.Handle, out r);
                Eq("120,80", r.Left + "," + r.Top, "putting back twice changes nothing");

                held = CallWindow.MoveAway(np.Handle);
                Native.SetWindowPos(np.Handle, IntPtr.Zero, 700, 500, 0, 0, Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);      // the app moved it itself
                Eq(false, CallWindow.BringBack(held), "a window the app moved is left alone");
                Win.GetWindowRect(np.Handle, out r);
                Eq("700,500", r.Left + "," + r.Top, "and stays where the app put it");

                held = CallWindow.MoveAway(np.Handle);
                CallWindow.RestoreHeld();       // exit or crash
                Win.GetWindowRect(np.Handle, out r);
                Eq("700,500", r.Left + "," + r.Top, "restore on exit puts it back");
                Eq(null, CallWindow.MoveAway((IntPtr)0x7FFFFFF0), "a window that is gone cannot be hidden");
            }
            finally { np.DestroyHandle(); CallWindow.RestoreHeld(); }
        }

        static void RingWindowSlow()
        {
            // The window's thread does not pump for a while: the move away is still waiting when we ask for it back
            IntPtr h = IntPtr.Zero; var made = new System.Threading.ManualResetEvent(false); bool pump = false, done = false;
            var th = new System.Threading.Thread(() =>
            {
                var w = new System.Windows.Forms.NativeWindow();
                w.CreateHandle(new System.Windows.Forms.CreateParams { ClassName = "STATIC", X = 150, Y = 90, Width = 300, Height = 200, Style = 0 });
                h = w.Handle; made.Set();
                while (!done) { if (pump) System.Windows.Forms.Application.DoEvents(); System.Threading.Thread.Sleep(10); }
                w.DestroyHandle();
            });
            th.IsBackground = true; th.Start(); made.WaitOne();
            try
            {
                var held = CallWindow.MoveAway(h);
                Eq(true, held != null, "move posted to a window that is not pumping");
                Eq(true, CallWindow.BringBack(held), "the way back is posted too, even though the move has not landed");
                Win.RECT r; Win.GetWindowRect(h, out r);
                Eq(true, System.IO.File.Exists(System.IO.Path.Combine(Settings.Dir, "held-window.txt")), "the record stays while it is not certain");
                pump = true;
                for (int i = 0; i < 100 && System.IO.File.Exists(System.IO.Path.Combine(Settings.Dir, "held-window.txt")); i++) System.Threading.Thread.Sleep(100);
                Win.GetWindowRect(h, out r);
                Eq("150,90", r.Left + "," + r.Top, "after both messages were handled the window is where it was");
                Eq(false, System.IO.File.Exists(System.IO.Path.Combine(Settings.Dir, "held-window.txt")), "and only then the record is dropped");
            }
            finally { done = true; th.Join(2000); CallWindow.RestoreHeld(); }
        }

        static void RingCard()
        {
            foreach (float scale in new[] { 1f, 1.25f, 2f })
                foreach (bool rtl in new[] { false, true })
                {
                    var card = new Rectangle(100, 50, (int)(176 * scale), (int)(262 * scale));
                    var r = OverlayForm.ActionRects(card, scale, rtl);
                    Eq(2, r.Length, "two buttons");
                    Eq(true, card.Contains(r[0]) && card.Contains(r[1]) && !r[0].IntersectsWith(r[1]), "buttons inside the card and apart, scale " + scale);
                    Eq(rtl, r[0].X > r[1].X, "decline comes first in reading order, rtl=" + rtl);
                }
            // The same rectangles for drawing and for clicking, so a click lands on what was drawn
            using (var bmp = new Bitmap(900, 400))
            using (var g = Graphics.FromImage(bmp))
            using (var o = new OverlayForm(new Settings()))
            {
                var t = TrayApp.RingToast(new RingInfo { Id = 0x80000003u, Caller = "Deniz", CanAct = true });
                string error = "";
                try
                {
                    foreach (var rtl in new[] { false, true })
                    {
                        Lang.Use(rtl ? "ar" : "en");
                        o.DrawForScreenshot(g, new Rectangle(0, 0, 900, 400), t, null, new Settings { Style = CardStyle.Solid }, null);
                        o.DrawForScreenshot(g, new Rectangle(0, 0, 900, 400), t, null, new Settings { Style = CardStyle.Glass }, bmp);
                    }
                }
                catch (Exception ex) { error = ex.GetType().Name; }
                Lang.Use("en");
                Eq("", error, "a card with buttons can be drawn, both directions and both styles");
            }
        }
    }
}
