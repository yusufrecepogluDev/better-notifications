using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace BetterNotifications
{
    /// <summary>The page "tools". The clipboard is a made-up one.</summary>
    static partial class Tests
    {
        static void ToolsTests()
        {
            Step("units", UnitTools); Step("bases", BaseTools); Step("colours", ColourTools); Step("text tools", TextToolsTest); Step("passwords", PasswordTools);
            Step("copy out", CopyOut); Step("tools page", ToolsPage); Step("tools texts", () => PageTexts("tools"));
        }

        static void UnitTools()
        {
            string lang = Lang.Code;
            Lang.Use("en");
            try
            {
                Func<string, double, string, string, string> of = (group, v, from, to) =>
                {
                    var all = Units.All.First(u => u.Key == group).Value;
                    return SumText.Say(Units.Convert(v, all.First(u => u.Sign == from), all.First(u => u.Sign == to)), 8);
                };
                Eq("1609.344 2.54 100", of("length", 1, "mi", "m") + " " + of("length", 1, "in", "cm") + " " + of("length", .1, "km", "m"), "length");
                Eq("453.59237 16", of("weight", 1, "lb", "g") + " " + of("weight", 1, "lb", "oz"), "weight");
                Eq("212 32 -40 273.15 0", of("temperature", 100, "°C", "°F") + " " + of("temperature", 0, "°C", "°F") + " " + of("temperature", -40, "°F", "°C") + " " + of("temperature", 0, "°C", "K") + " " + of("temperature", 32, "°F", "°C"), "temperature");
                Eq("3.7854118 128 4546.09", of("volume", 1, "gal (US)", "l") + " " + of("volume", 1, "gal (US)", "fl oz (US)") + " " + of("volume", 1, "gal (UK)", "ml"), "volume");
                Eq("10000 640", of("area", 1, "ha", "m²") + " " + of("area", 1, "mi²", "ac"), "area");
                Eq("27.777778 1.852 3.6", of("speed", 100, "km/h", "m/s") + " " + of("speed", 1, "kn", "km/h") + " " + of("speed", 1, "m/s", "km/h"), "speed");
                Eq("1024 953.67432 100", of("data", 1, "GiB", "MiB") + " " + of("data", 1, "GB", "MiB") + " " + of("data", 800, "Mbit", "MB"), "data: thousands and 1024s apart");
                Eq("1440 86400000", of("time", 1, "d", "min") + " " + of("time", 1, "d", "ms"), "time");
                foreach (var g in Units.All) foreach (var a in g.Value) foreach (var b in g.Value) Eq(true, Math.Abs(Units.Convert(Units.Convert(12.5, a, b), b, a) - 12.5) < 1e-6, g.Key + " there and back: " + a.Sign + " " + b.Sign);
                Eq("1.5E+20 0 -0.5", SumText.Say(1.5e20, 8) + " " + SumText.Say(0d, 8) + " " + SumText.Say(-.5, 8), "very large, nothing, less than nothing");
            }
            finally { Lang.Use(lang); }
        }

        static void BaseTools()
        {
            Func<string, int, string> of = (s, radix) => { bool minus; ulong v; return Bases.Read(s, radix, out minus, out v) ? string.Join(" ", new[] { 2, 8, 10, 16 }.Select(r => Bases.Write(minus, v, r)).ToArray()) : "-"; };
            Eq("11111111 377 255 FF", of("255", 10), "255");
            Eq(of("255", 10), of("0xff", 16), "with 0x"); Eq(of("255", 10), of("1111 1111", 2), "with a space"); Eq(of("255", 10), of("0o377", 8), "octal");
            Eq("-1010 -12 -10 -A", of("-10", 10), "negative"); Eq("0 0 0 0", of("-0", 10), "no negative nothing");
            Eq("FFFFFFFFFFFFFFFF", of("18446744073709551615", 10).Split(' ')[3], "the largest");
            foreach (var bad in new[] { "18446744073709551616", "12a", "", "-", "1.5", "99999999999999999999999" }) Eq("-", of(bad, 10), "none: " + bad);
            Eq("- - -", of("2", 2) + " " + of("8", 8) + " " + of("g", 16), "a digit too high");
        }

        static void ColourTools()
        {
            Func<string, string> of = s => { var c = Colours.Read(s); return c == null ? "-" : Colours.AsHex(c.Value) + " " + Colours.AsRgb(c.Value) + " " + Colours.AsHsl(c.Value); };
            Eq("#3B82F6 rgb(59, 130, 246) hsl(217, 91%, 60%)", of("#3b82f6"), "hex");
            Eq(of("#ff8800"), of("f80"), "three digits, no sign"); Eq(of("#3B82F6"), of("rgb(59,130,246)"), "rgb"); Eq(of("#3B82F6"), of("59, 130, 246"), "three numbers");
            Eq("#FF0000", of("hsl(0, 100%, 50%)").Split(' ')[0], "hsl"); Eq("#00FF00", of("HSL(120 100 50)").Split(' ')[0], "loosely written"); Eq("#808080", of("hsl(0,0%,50%)").Split(' ')[0], "grey");
            Eq("hsl(0, 0%, 0%) hsl(0, 0%, 100%)", Colours.AsHsl(Color.Black) + " " + Colours.AsHsl(Color.White), "black and white");
            foreach (var bad in new[] { "", "#12", "#12345", "rgb(256,0,0)", "red-ish", "hsl(400,1%,1%)", "hsl(1,101%,1%)", "#gggggg" }) Eq("-", of(bad), "none: " + bad);
            for (int i = 0; i < 4096; i += 7) { var c = Color.FromArgb((i & 15) * 17, (i >> 4 & 15) * 17, (i >> 8) * 17); var h = Colours.Read(Colours.AsHsl(c)).Value; if (Math.Abs(h.R - c.R) + Math.Abs(h.G - c.G) + Math.Abs(h.B - c.B) > 9) Eq(Colours.AsHex(c), Colours.AsHex(h), "there and back"); }
        }

        static void TextToolsTest()
        {
            string lang = Lang.Code;
            try
            {
                Eq("5 3 3", TextTools.Characters("e\u0301a\nb \U0001F44B") + " " + TextTools.Words("one, two - 3") + " " + TextTools.Lines("a\r\nb\nc"), "characters as they are read, words, lines");
                Eq("0 0 0", TextTools.Characters("") + " " + TextTools.Words(" ") + " " + TextTools.Lines(""), "nothing");
                Lang.Use("tr");
                Eq("IŞIK İĞNE|ışık iğne|Işık İğne", TextTools.Upper("ışık iğne") + "|" + TextTools.Lower("IŞIK İĞNE") + "|" + TextTools.Title("IŞIK iğne"), "Turkish");
                Lang.Use("en");
                Eq("TITLE|title|Big Title", TextTools.Upper("title") + "|" + TextTools.Lower("TITLE") + "|" + TextTools.Title("BIG title"), "English");
            }
            finally { Lang.Use(lang); }
            var f = new IslandTextField { KeepBreaks = true, EscClears = true };
            f.Insert("a\r\nb\rc\nd\te");
            Eq("a\nb\nc\nd e", f.Text, "a box that keeps breaks");
            using (var bmp = new Bitmap(300, 40)) using (var g = Graphics.FromImage(bmp)) f.Draw(new IslandCanvas { G = g }, new Rectangle(0, 0, 300, 30), false);
            var one = new IslandTextField(); one.Insert("a\r\nb");
            Eq("a b", one.Text, "the others do not");
        }

        static void PasswordTools()
        {
            var all = new[] { true, true, true, true };
            var seen = new HashSet<string>();
            for (int i = 0; i < 300; i++)
            {
                string p = Passwords.Make(8 + i % 57, all);
                seen.Add(p);
                if (p.Length != 8 + i % 57 || !Passwords.Sets.All(s => p.Any(c => s.IndexOf(c) >= 0))) Eq("", "bad", "length, and one of every set at least");
            }
            Eq(300, seen.Count, "never the same twice");
            Eq(true, Passwords.Make(20, new[] { false, false, true, false }).All(char.IsDigit), "only what is wanted");
            Eq("8 64", Passwords.Make(1, all).Length + " " + Passwords.Make(1000, all).Length, "within the limits");
            // Every byte once: with folding back, the first ones would come more often
            foreach (int n in new[] { 10, 26, 62, 85 })
            {
                int next = 0; var count = new int[n];
                Action<byte[]> fill = b => b[0] = (byte)(next++);
                while (next < 256 - 256 % n) count[Passwords.Below(n, fill)]++;
                Eq(1, count.Distinct().Count(), "all equally likely, of " + n);
            }
            int at = 0; var bytes = new byte[] { 255, 253, 7 };
            Eq("7 3", Passwords.Below(10, b => b[0] = bytes[at++]) + " " + at, "a byte beyond the last whole ten is thrown away");
        }

        static void CopyOut()
        {
            foreach (var mark in new[] { ClipWatcher.Excluded, ClipWatcher.History, ClipWatcher.ViewerIgnore, "CanUploadToCloudClipboard" }) Eq(true, ClipWatcher.SecretMarks.Contains(mark), "a secret carries " + mark);
            var fake = new FakeClipboard { Busy = 3 };
            int waited = 0; bool? ok = null;
            var o = new ClipOut(a => a(), fake, a => a(), ms => waited += ms);
            o.Copy("words", true, x => ok = x);
            Eq("True words True 170 1", ok + " " + fake.Written.Text + " " + fake.Written.Secret + " " + waited + " " + fake.Closes, "waits while another program has it");
            fake.Busy = 99; fake.Written = null;
            o.Copy("words", false, x => ok = x);
            Eq("False True 1", ok + " " + (fake.Written == null) + " " + fake.Closes, "gives up after a while");
            fake.Busy = 0; fake.WriteFails = true;
            o.Copy("words", false, x => ok = x);
            Eq("False 2", ok + " " + fake.Closes, "refused: said, and the clipboard is let go");
        }

        static void ToolsPage()
        {
            string lang = Lang.Code;
            Lang.Use("en");
            try
            {
                var info = IslandPanels.Find("tools");
                Eq(true, !info.OnByDefault && !new Settings().PageOn(info) && Array.IndexOf(IslandPanels.All, info) == Array.IndexOf(IslandPanels.All, IslandPanels.Find("calendar")) + 1, "after the calendar, off until asked for");
                var now = TimeSpan.FromSeconds(100);
                var fake = new FakeClipboard();
                var late = new List<Action>();
                bool wait = false;
                var host = new Island1 { Settings = new Settings(), CaptureProtected = true };
                var page = new ToolsPanel(new ClipOut(a => { if (wait) late.Add(a); else a(); }, fake, a => a(), ms => { }), () => now) { Host = host };
                page.Start(); page.SettingsChanged(host.Settings); page.IsOpen = true; page.Opened();
                Func<PanelLayout> build = () => { var l = new PanelLayout(1f, false); page.Build(l); Draws(page, l); return l; };
                Action<int, int> click = (id, i) => page.Click(build().Find(id, i));
                Func<string> cells = () => { build(); return string.Join("|", page.Cells.Select(c => c.Head + "=" + c.Value).ToArray()); };
                Action<string> type = s => { page.Field.SelectAll(); page.Field.Insert(s); };

                type("2,5");
                Eq("m=2.5|km=0.0025|cm=250", string.Join("|", cells().Split('|').Take(3).ToArray()), "units while typing");
                click(ToolsPanel.Line, 1);
                Eq("m=2500|km=2.5", string.Join("|", cells().Split('|').Take(2).ToArray()), "a click on a line: that is what is typed in");
                Eq(true, build().Items.Where(i => i.Id == ToolsPanel.Line || i.Id == ToolsPanel.CopyId || i.Id == ToolsPanel.Group).All(i => i.KeepsTyping), "and typing goes on");
                type("2*3");
                Eq("m=6000", cells().Split('|')[0], "a sum will do");
                click(ToolsPanel.CopyId, 0);
                Eq("6000 False", fake.Written.Text + " " + fake.Written.Secret, "copied as it is shown");
                Eq(400, page.TickMs, "told for a moment");
                now += TimeSpan.FromSeconds(2); page.Tick();
                Eq(0, page.TickMs, "then nothing runs");
                click(ToolsPanel.Group, 2);
                Eq("°C=6|°F=42.8|K=279.15", cells(), "temperature");
                type("abc");
                Eq(true, build().Find(ToolsPanel.Bad) != null && !build().Find(ToolsPanel.CopyId, 0).Enabled, "no number: said, nothing to copy");

                click(ToolsPanel.Tab, 1);
                Eq("DEC=255|HEX=FF|BIN=11111111|OCT=377", cells(), "bases");
                click(ToolsPanel.Line, 2); type("101");
                Eq("DEC=5|HEX=5|BIN=101|OCT=5", cells(), "typed in base 2");

                click(ToolsPanel.Tab, 2); type("#f00");
                Eq("=#FF0000|=rgb(255, 0, 0)|=hsl(0, 100%, 50%)", cells(), "colour");
                Eq(true, build().Find(ToolsPanel.Swatch) != null, "with its swatch");

                click(ToolsPanel.Tab, 3); page.Field.Insert("big WORLD\r\nagain");
                Eq("Characters=14|Words=3|Lines=2|=BIG WORLD AGAIN|=big world again|=Big World Again", cells(), "text");
                click(ToolsPanel.CopyId, 5);
                Eq("Big World\r\nAgain", fake.Written.Text, "copied with its lines");

                click(ToolsPanel.Tab, 4);
                string first = page.Password;
                Eq(20, first.Length, "a password");
                build();
                Eq(first, page.Password, "drawing it again keeps it");
                click(ToolsPanel.CopyId, 0);
                Eq(first + " True", fake.Written.Text + " " + fake.Written.Secret, "copied as a secret");
                click(ToolsPanel.New, 0);
                Eq(false, page.Password == first, "a new one");
                foreach (int i in new[] { 0, 1, 3, 2 }) click(ToolsPanel.Set, i);
                Eq(true, page.Password.All(char.IsDigit), "only digits; the last set cannot be switched off");
                var slider = build().Find(ToolsPanel.Length);
                page.Drag(slider, new Point(slider.Rect.Right, slider.Rect.Y), DragStep.Start); page.Drag(slider, new Point(slider.Rect.Right, slider.Rect.Y), DragStep.End);
                Eq(64, page.Password.Length, "as long as wanted");
                build();

                wait = true;
                click(ToolsPanel.CopyId, 0); click(ToolsPanel.New, 0);
                late.ForEach(a => a()); late.Clear();
                Eq(0, page.TickMs, "a late answer for a password that is gone says nothing");
                wait = false; fake.WriteFails = true;
                click(ToolsPanel.CopyId, 0);
                Eq(400, page.TickMs, "it did not work: said");
                build();

                page.Closed();
                Eq(null, page.Password, "closed: the password is gone");
                page.IsOpen = false;
                page.Opened(); page.IsOpen = true;
                Eq(64, page.Password.Length, "opened again: a new one");
                click(ToolsPanel.Tab, 3);
                Eq("|", page.Password + "|" + page.Field.Text, "and the text is not kept either");
                int left = 0; page.Field.Leave = () => left++;
                page.Field.Insert("x"); page.Field.Key(Keys.Escape, false, false); page.Field.Key(Keys.Escape, false, false);
                Eq(1, left, "Esc empties, then leaves");
                page.Dispose();
            }
            finally { Lang.Use(lang); }
        }
    }
}
