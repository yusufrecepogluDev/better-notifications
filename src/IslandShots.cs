using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;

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
            var none = new DiscordState { Status = DiscordStatus.Ready };
            var setup = new DiscordState { Status = DiscordStatus.NoSetup };

            var shots = new[]
            {
                new Shot("notch", IslandMode.Notch, false, IslandPage.Media, IslandMenu.None, null, none, false),
                new Shot("notch-playing", IslandMode.Notch, false, IslandPage.Media, IslandMenu.None, playing, none, false),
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
            };
            using (var back = Image.FromStream(typeof(IslandShots).Assembly.GetManifestResourceStream("scene.jpg")))
                foreach (var light in new[] { false, true })
                    foreach (var s in shots)
                    {
                        var cfg = new Settings { Island = s.Mode, IslandMedia = true, IslandDiscord = true, IslandHub = true };
                        using (var f = new IslandForm(cfg, a => a(), memory, Path.Combine(dir, "none.dat")))
                        {
                            f.ChannelSource = Channels;
                            f.ShowServer(s.Guild);
                            f.SetOutputs(fakeOutputs, false);
                            f.SetHub(fakeHub);
                            using (var bmp = f.Preview(s.Open, s.Page, s.Menu, s.State, s.Media, fake, 1.5f, .72f, .5f, s.Hover))
                            using (var canvas = new Bitmap(520, Math.Max(150, bmp.Height + 40)))
                            using (var g = Graphics.FromImage(canvas))
                            {
                                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                                if (light) using (var br = new LinearGradientBrush(new Rectangle(0, 0, canvas.Width, canvas.Height), Color.FromArgb(236, 240, 245), Color.FromArgb(205, 214, 226), 90f)) g.FillRectangle(br, 0, 0, canvas.Width, canvas.Height);
                                else g.DrawImage(back, new Rectangle(0, 0, canvas.Width, canvas.Height), new Rectangle(0, 0, back.Width, Math.Min(back.Height, back.Width * canvas.Height / canvas.Width)), GraphicsUnit.Pixel);
                                g.DrawImage(bmp, (canvas.Width - bmp.Width) / 2, 9);
                                canvas.Save(Path.Combine(dir, s.Name + (light ? "-light" : "") + ".png"), System.Drawing.Imaging.ImageFormat.Png);
                            }
                        }
                    }
            File.Delete(memory);
        }

        sealed class Shot
        {
            public string Guild = ""; public string Name; public IslandMode Mode; public bool Open; public IslandPage Page; public IslandMenu Menu; public MediaInfo Media; public DiscordState State; public bool Hover;
            public Shot(string name, IslandMode mode, bool open, IslandPage page, IslandMenu menu, MediaInfo media, DiscordState state, bool hover)
            { Name = name; Mode = mode; Open = open; Page = page; Menu = menu; Media = media; State = state; Hover = hover; }
        }
    }
}
