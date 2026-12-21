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

        static int Main(string[] args)
        {
            WhatsApp(); Discord(); Browser(); Filters(); Kinds(); ManyEmojiCards(); Config(); Languages(args.Length > 0 ? args[0] : "src\\lang"); Pictures(); Clicks(); BadgePlace(); GlassTint(); Island();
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
    }
}
