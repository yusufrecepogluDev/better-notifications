using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;

namespace BetterNotifications
{
    /// <summary>Developer tool (build.ps1 -Assets style): pictures of every state of the island, with made-up songs and sounds only.</summary>
    static class IslandShots
    {
        static Bitmap Cover()
        {
            var b = new Bitmap(96, 96);
            using (var g = Graphics.FromImage(b))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                using (var br = new LinearGradientBrush(new Rectangle(0, 0, 96, 96), Color.FromArgb(255, 94, 98), Color.FromArgb(90, 60, 200), 55f)) g.FillRectangle(br, 0, 0, 96, 96);
                using (var br = new SolidBrush(Color.FromArgb(70, 255, 255, 255))) g.FillEllipse(br, 14, 40, 70, 70);
            }
            return b;
        }

        static DiscordState Voice(bool muted, bool deaf, bool streaming, bool inVoice)
        {
            var s = new DiscordState { Status = DiscordStatus.Ready, ShareKnown = true, InVoice = inVoice, Muted = muted, Deafened = deaf, Streaming = streaming, Channel = inVoice ? "Squad" : "", StreamName = streaming ? "Racing game" : "" };
            s.Sounds = new[]
            {
                new DiscordSound { Id = "1", Name = "Airhorn" }, new DiscordSound { Id = "2", Name = "Quack" }, new DiscordSound { Id = "3", Name = "Cricket" },
                new DiscordSound { Id = "4", Name = "Clap" }, new DiscordSound { Id = "5", Name = "Drum roll" }, new DiscordSound { Id = "6", Name = "Sad trombone" },
                new DiscordSound { Id = "7", Name = "Rimshot" },
            };
            s.Guilds = new[] { new DiscordGuild { Id = "10", Name = "Squad" }, new DiscordGuild { Id = "20", Name = "Study group" }, new DiscordGuild { Id = "30", Name = "Board games" } };
            if (inVoice) { s.ChannelId = "101"; s.GuildId = "10"; }
            return s;
        }

        static DiscordState Said(DiscordNotice n)
        {
            var s = Voice(false, false, false, true);
            s.Notice = n;
            s.Sounds[1].Available = s.Sounds[3].Available = false;       // drawn dim
            return s;
        }

        static DiscordChannel[] Channels(string guild)
        {
            return new[]
            {
                new DiscordChannel { Guild = guild, Id = "101", Name = "General", Type = 2 }, new DiscordChannel { Guild = guild, Id = "102", Name = "Raid night", Type = 2 },
                new DiscordChannel { Guild = guild, Id = "103", Name = "Quiet corner", Type = 2 }, new DiscordChannel { Guild = guild, Id = "104", Name = "Stage", Type = 13 },
            };
        }

        // Programs every Windows has, so that the pictures of the Hub show real icons
        static string Sys(string name) { return System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), name); }
        static string Edge() { return System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), @"Microsoft\Edge\Application\msedge.exe"); }

        public static void Make(string dir, string scene)
        {
            Directory.CreateDirectory(dir);
            string memory = Path.Combine(dir, "island-memory.tmp");
            File.WriteAllText(memory, "Page=Media\r\nSounds=0:1|0:2|0:4|0:6\r\nChannels=10|101|General 20|201|Homework%20room\r\nRecent=10|102|Raid%20night 30|301|Chess\r\n");
            var fake = new List<ShareWindow>
            {
                new ShareWindow { Pid = 1, Title = "Racing game" }, new ShareWindow { Pid = 2, Title = "Notes" },
                new ShareWindow { Pid = 3, Title = "Photo editor - holiday.png" }, new ShareWindow { Pid = 4, Title = "Browser" },
            };
            var fakeOutputs = new[]
            {
                new AudioDevice { Id = "1", Name = "Headphones (USB Audio)", Default = true },
                new AudioDevice { Id = "2", Name = "Speakers (Built-in)" },
                new AudioDevice { Id = "3", Name = "Monitor Audio" },
            };
            var fakeHub = new[]
            {
                new HubRow { Handle = new IntPtr(1), Title = "Downloads", Path = Sys("explorer.exe") },
                new HubRow { Handle = new IntPtr(2), Title = "shopping list - Notepad", Path = Sys(@"System32\notepad.exe") },
                new HubRow { Handle = new IntPtr(3), Title = "Calculator", Path = Sys(@"System32\calc.exe") },
                new HubRow { Handle = new IntPtr(4), Title = "Weather forecast", IsTab = true, Path = Edge() },
                new HubRow { Handle = new IntPtr(5), Title = "A very long browser tab title that ends with an ellipsis when it does not fit", IsTab = true, Path = Edge() },
            };
            var playing = new MediaInfo { AppId = "Fake.Player", Title = "Midnight Drive", Artist = "The Example Band", Playing = true, CanToggle = true, CanPrev = true, CanNext = true, CanSeek = true, Position = TimeSpan.FromSeconds(82), Length = TimeSpan.FromSeconds(214), PositionAt = DateTime.UtcNow, Cover = Cover() };
            var paused = new MediaInfo { AppId = "Fake.Player", Title = "Midnight Drive", Artist = "The Example Band", Playing = false, CanToggle = true, CanNext = true, CanSeek = true, Position = TimeSpan.FromSeconds(82), Length = TimeSpan.FromSeconds(214), Cover = playing.Cover };
            var longTitle = new MediaInfo { AppId = "Fake.Player", Title = "A very long song title that cannot fit into the small bar at once", Artist = "The Example Band", Playing = true, CanToggle = true, Cover = playing.Cover };
            var hour = new MediaInfo { AppId = "Fake.Player", Title = "A very long song title that cannot fit into the small bar at once", Artist = "Somebody with quite a long name as well, and friends", Playing = true, CanToggle = true, CanPrev = true, CanNext = true, Position = TimeSpan.FromSeconds(4082), Length = TimeSpan.FromSeconds(7714), PositionAt = DateTime.UtcNow };
            var none = new DiscordState { Status = DiscordStatus.Ready };
            var setup = new DiscordState { Status = DiscordStatus.NoSetup };

            var shots = new[]
            {
                new Shot("notch", IslandMode.Notch, false, IslandPage.Media, IslandMenu.None, null, none, false) { Clock = IslandClock.Off },
                new Shot("notch-playing", IslandMode.Notch, false, IslandPage.Media, IslandMenu.None, playing, none, false),
                new Shot("clock", IslandMode.Notch, false, IslandPage.Media, IslandMenu.None, null, none, false),
                new Shot("clock-date", IslandMode.Notch, false, IslandPage.Media, IslandMenu.None, null, none, false) { Clock = IslandClock.Date },
                new Shot("compact", IslandMode.Compact, false, IslandPage.Media, IslandMenu.None, playing, none, false),
                new Shot("compact-hover", IslandMode.Compact, false, IslandPage.Media, IslandMenu.None, playing, none, true),
                new Shot("title", IslandMode.Title, false, IslandPage.Media, IslandMenu.None, playing, none, false),
                new Shot("title-long", IslandMode.Title, false, IslandPage.Media, IslandMenu.None, longTitle, none, false),
                new Shot("media", IslandMode.Compact, true, IslandPage.Media, IslandMenu.None, playing, none, false),
                new Shot("media-paused", IslandMode.Compact, true, IslandPage.Media, IslandMenu.None, paused, none, false),
                new Shot("media-nothing", IslandMode.Compact, true, IslandPage.Media, IslandMenu.None, null, none, false),
                new Shot("outputs", IslandMode.Compact, true, IslandPage.Media, IslandMenu.Outputs, playing, none, false),
                new Shot("discord", IslandMode.Compact, true, IslandPage.Discord, IslandMenu.None, playing, Voice(false, false, false, true), false),
                new Shot("discord-muted-streaming", IslandMode.Compact, true, IslandPage.Discord, IslandMenu.None, playing, Voice(true, false, true, true), false),
                new Shot("discord-not-in-voice", IslandMode.Compact, true, IslandPage.Discord, IslandMenu.None, playing, Voice(false, false, false, false), false),
                new Shot("discord-setup", IslandMode.Compact, true, IslandPage.Discord, IslandMenu.None, playing, setup, false),
                new Shot("discord-join", IslandMode.Compact, true, IslandPage.Discord, IslandMenu.None, playing, Voice(false, false, false, false), false),
                new Shot("discord-voice", IslandMode.Compact, true, IslandPage.Discord, IslandMenu.None, playing, Voice(false, false, false, true), false),
                new Shot("channels", IslandMode.Compact, true, IslandPage.Discord, IslandMenu.Channels, playing, Voice(false, false, false, true), false),
                new Shot("channels-server", IslandMode.Compact, true, IslandPage.Discord, IslandMenu.Channels, playing, Voice(false, false, false, true), false) { Guild = "10" },
                new Shot("soundboard", IslandMode.Compact, true, IslandPage.Discord, IslandMenu.Sounds, playing, Voice(false, false, false, true), false),
                new Shot("soundboard-edit", IslandMode.Compact, true, IslandPage.Discord, IslandMenu.Edit, playing, Voice(false, false, false, true), false),
                new Shot("discord-share-failed", IslandMode.Compact, true, IslandPage.Discord, IslandMenu.None, playing, Said(DiscordNotice.ShareRefused), false),
                new Shot("soundboard-elsewhere", IslandMode.Compact, true, IslandPage.Discord, IslandMenu.Sounds, playing, Said(DiscordNotice.SoundElsewhere), false),
                new Shot("stream-list", IslandMode.Compact, true, IslandPage.Discord, IslandMenu.Windows, playing, Voice(false, false, false, true), false),
                new Shot("hub", IslandMode.Compact, true, IslandPage.Hub, IslandMenu.None, playing, none, false),
                new Shot("media-hour", IslandMode.Compact, true, IslandPage.Media, IslandMenu.None, hour, none, false),
                new Shot("discord-grey", IslandMode.Compact, true, IslandPage.Discord, IslandMenu.None, null, Voice(false, false, false, true), false),
                new Shot("pages-1", IslandMode.Compact, true, IslandPage.Media, IslandMenu.None, playing, none, false) { Pages = 1 },
                new Shot("pages-15-first", IslandMode.Compact, true, IslandPage.Media, IslandMenu.None, playing, none, false) { Pages = 15 },
                new Shot("pages-15-middle", IslandMode.Compact, true, IslandPage.Panel, IslandMenu.None, playing, none, false) { Pages = 15, Key = "outputs" },
                new Shot("pages-15-typing", IslandMode.Compact, true, IslandPage.Panel, IslandMenu.None, null, none, false) { Pages = 15, Key = "outputs", Typing = true },
            };
            // The row of pages as it fills up, with made-up extra pages
            foreach (int count in new[] { 5, 8, 10, 12, 14 })
                shots = shots.Concat(new[] { new Shot("row-" + count, IslandMode.Compact, true, IslandPage.Panel, IslandMenu.None, null, none, false) { Row = count, Key = "notifications" } }).ToArray();
            shots = shots.Concat(new[] { new Shot("row-14-hover", IslandMode.Compact, true, IslandPage.Media, IslandMenu.None, playing, none, false) { Row = 14, Hint = 11 } }).ToArray();
            Action<string, FlashInfo> said = (name, info) => shots = shots.Concat(new[] { new Shot("flash-" + name, IslandMode.Compact, false, IslandPage.Media, IslandMenu.None, null, none, false) { Flash = info } }).ToArray();
            Action<string, StatusKind, float, bool> state = (name, kind, level, on) => said(name, StatusFlash.Of(new StatusChange { Kind = kind, Level = level, On = on, Name = "Headphones (USB Audio)" }));
            state("volume", StatusKind.Volume, .7f, true); state("volume-low", StatusKind.Volume, .2f, true); state("volume-zero", StatusKind.Volume, 0, true);
            state("muted", StatusKind.Volume, .4f, false); state("output", StatusKind.Output, .4f, true);
            state("mic-on", StatusKind.Microphone, 0, true); state("mic-off", StatusKind.Microphone, 0, false);
            state("caps-on", StatusKind.CapsLock, 0, true); state("caps-off", StatusKind.CapsLock, 0, false);
            state("num-on", StatusKind.NumLock, 0, true); state("num-off", StatusKind.NumLock, 0, false);
            state("charger-in", StatusKind.Charger, .64f, true); state("charger-out", StatusKind.Charger, .64f, false);
            state("battery-low", StatusKind.BatteryLow, .1f, false); state("brightness", StatusKind.Brightness, .7f, true);
            said("reminder", new FlashInfo { Kind = "reminder", Glyph = Glyph.Bell, On = true, Text = "Take the washing out of the machine before the match begins" });
            var panels = new List<Shot>();
            foreach (var info in IslandPanels.All)
                if (info.Make != null)
                    using (var p = info.Make())
                        foreach (var sc in p.Scenes) panels.Add(new Shot("page-" + info.Key + (sc.Length > 0 ? "-" + sc : ""), IslandMode.Compact, true, IslandPage.Panel, IslandMenu.None, null, none, false) { Key = info.Key, Scene = sc });
            using (var back = Image.FromStream(typeof(IslandShots).Assembly.GetManifestResourceStream("scene.jpg")))
                foreach (var light in new[] { false, true })
                    foreach (var s in shots.Concat(panels))
                    {
                        var cfg = new Settings { Island = s.Mode, IslandMedia = true, IslandDiscord = s.Pages != 1, IslandHub = s.Pages != 1, IslandClock = s.Clock };
                        if (s.Key != null) cfg.SetPage(s.Key, true);       // also a page that is off until asked for
                        using (var f = new IslandForm(cfg, a => a(), memory, Path.Combine(dir, "none.dat")) { FakeNow = new DateTime(2030, 3, 14, 21, 47, 0) })
                        {
                            if (s.Pages == 15) f.Registry = IslandPanels.All.Where(p => p.Make == null).Concat(DemoPanel.Pages(12)).ToArray();
                            if (s.Row > 0) f.Registry = IslandPanels.All.Concat(DemoPanel.Pages(6)).Take(s.Row).ToArray();
                            f.ChannelSource = Channels;
                            f.ShowServer(s.Guild);
                            f.SetOutputs(fakeOutputs, false);
                            f.SetHub(fakeHub);
                            var bmp = f.Preview(s.Open, s.Key ?? (s.Page == IslandPage.Media ? "media" : s.Page == IslandPage.Discord ? "discord" : "hub"), s.Scene, s.Menu, s.State, s.Media, fake, Scale, .72f, .5f, s.Hover);
                            if (s.Typing) { bmp.Dispose(); f.Focus_(f.CurrentLayout.Items.Find(i => i.Field != null).Field); bmp = f.Snapshot(); }
                            if (s.Hint >= 0) { bmp.Dispose(); f.Hint_(s.Hint); bmp = f.Snapshot(); }
                            if (s.Flash != null) { bmp.Dispose(); bmp = f.PreviewFlash(s.Flash, 5000); }
                            using (bmp) Save(bmp, light ? null : back, Path.Combine(dir, s.Name + (light ? "-light" : "") + ".png"));
                        }
                    }
            File.Delete(memory);
        }

        const float Scale = 1.5f;

        /// <summary>The island as it looks on a screen, with its shadow.</summary>
        internal static void Save(Bitmap bmp, Image back, string path)
        {
            using (var canvas = new Bitmap(620, Math.Max(150, bmp.Height + 60)))
            using (var g = Graphics.FromImage(canvas))
            {
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                if (back == null) using (var br = new LinearGradientBrush(new Rectangle(0, 0, canvas.Width, canvas.Height), Color.FromArgb(236, 240, 245), Color.FromArgb(205, 214, 226), 90f)) g.FillRectangle(br, 0, 0, canvas.Width, canvas.Height);
                else g.DrawImage(back, new Rectangle(0, 0, canvas.Width, canvas.Height), new Rectangle(0, 0, back.Width, Math.Min(back.Height, back.Width * canvas.Height / canvas.Width)), GraphicsUnit.Pixel);
                int x = (canvas.Width - bmp.Width) / 2;
                Point at;
                using (var shade = IslandShadow.Picture(bmp.Size, Math.Min(bmp.Height / 2f, 22 * Scale), Scale, out at)) g.DrawImage(shade, new Rectangle(x - at.X, 12 - at.Y, shade.Width, shade.Height));
                g.DrawImage(bmp, new Rectangle(x, 12, bmp.Width, bmp.Height));
                canvas.Save(path, System.Drawing.Imaging.ImageFormat.Png);
            }
        }

        sealed class Shot
        {
            public string Guild = "", Scene = "", Key; public int Pages = 3, Row, Hint = -1; public bool Typing; public FlashInfo Flash; public IslandClock Clock = IslandClock.Time; public string Name; public IslandMode Mode; public bool Open; public IslandPage Page; public IslandMenu Menu; public MediaInfo Media; public DiscordState State; public bool Hover;
            public Shot(string name, IslandMode mode, bool open, IslandPage page, IslandMenu menu, MediaInfo media, DiscordState state, bool hover)
            { Name = name; Mode = mode; Open = open; Page = page; Menu = menu; Media = media; State = state; Hover = hover; }
        }
    }

    /// <summary>A made-up page for the pictures and tests: a text box, a list and a slider. Also the shortest example of a page.</summary>
    sealed class DemoPanel : IslandPanel
    {
        const int Box = 1, Line = 2, Level = 3, Head = 4;
        readonly Glyph glyph;
        public readonly List<string> Lines = new List<string>();
        public readonly IslandTextField Field = new IslandTextField();
        public readonly List<string> Log = new List<string>();         // what the island asked of it, for tests
        public float Value = .4f;
        int first;

        public DemoPanel(Glyph glyph)
        {
            this.glyph = glyph;
            Field.Hint = Lang.T("island.id");
            Field.Submitted += delegate { if (Field.Text.Length == 0) return; Lines.Add(Field.Text); Field.Text = ""; OnChanged(); };
        }

        /// <summary>Keys that have a name in every language.</summary>
        public static PanelInfo[] Pages(int n)
        {
            var keys = new[] { "clock", "pages", "game", "outputs", "link", "portal", "secret", "id", "setup", "mode", "hover", "connect" };
            var glyphs = new[] { Glyph.Check, Glyph.Pencil, Glyph.Star, Glyph.Outputs, Glyph.Share, Glyph.Open, Glyph.Mic, Glyph.Monitor, Glyph.Enter, Glyph.Headphones, Glyph.Speaker, Glyph.Exit };
            return keys.Take(n).Select((key, i) => new PanelInfo(key, true, () => new DemoPanel(glyphs[i]))).ToArray();
        }

        public override Glyph Glyph { get { return glyph; } }
        public override void Start() { Log.Add("start"); }
        public override void Opened() { Log.Add("open"); }
        public override void Closed() { Log.Add("close"); }
        public override void Dispose() { Log.Add("dispose"); }
        public override void Fake(string scene) { Lines.Clear(); Lines.AddRange(new[] { "Buy milk", "Call the bank", "Water the plants", "Book the dentist", "Pack for the trip", "Return the books" }); }

        public override float Build(PanelLayout l)
        {
            l.Text(Head, 0, 0, 0, PanelLayout.Width, 20);
            l.Field(Box, Field, 0, 28, PanelLayout.Width, 32);
            int n = Math.Min(3, Lines.Count);
            first = Math.Max(0, Math.Min(first, Lines.Count - n));        // the list may have become shorter
            for (int i = 0; i < n; i++) l.Add(Line, first + i, 0, 68 + i * PanelLayout.Row, PanelLayout.Width, PanelLayout.Row);
            float y = 68 + n * PanelLayout.Row + 6;
            l.Slider(Level, 0, -IslandLayout.SliderPad, y, PanelLayout.Width + 2 * IslandLayout.SliderPad, 20);
            return y + 20;
        }

        public override void Draw(IslandCanvas c, PanelLayout l)
        {
            foreach (var it in l.Items)
                switch (it.Id)
                {
                    case Head: c.Label(Lang.T("island." + Key), it.Rect, IslandCanvas.Body, true, 235); break;
                    case Box: c.Field(it); break;
                    case Line:
                        Rectangle text;
                        c.Row(it);
                        c.Icon(Glyph.Check, c.Lead(it.Rect, 14, out text), 14, c.Accent);
                        c.Label(Lines[it.Index], text, 12.5f, false, 230);
                        break;
                    case Level: c.Slider(it.Rect, Value, true, c.Lit(it)); break;
                }
        }

        public override void Click(Item it) { if (it.Id == Line) { Lines.RemoveAt(it.Index); OnChanged(); } }
        public override bool Wheel(Item it, int steps) { return Scroll(ref first, Lines.Count, 3, steps); }
        public override void Drag(Item it, Point at, DragStep step) { Value = it.Rect.Width > 0 ? IslandLayout.SliderValue(it.Rect, at.X, it.Rect.Height / 20f, Lang.RightToLeft) : Value; Redraw(); }
    }
}
