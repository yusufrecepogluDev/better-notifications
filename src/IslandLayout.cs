using System;
using System.Collections.Generic;
using System.Drawing;

namespace BetterNotifications
{
    enum IslandPage { Media, Discord, Hub }
    enum IslandMenu { None, Sounds, Edit, Windows, Channels, Outputs }
    enum Kind
    {
        Cover, Title, Artist, Line, Prev, Play, Next, Seek, MuteApp, VolApp, MutePc, VolPc, PageMedia, PageDiscord, PageHub,
        Mic, Deaf, Sounds, Share, Setup, EditToggle, Sound, SoundRow, WindowRow, Empty,
        Channels, Join, Leave, ChannelRow, ChannelStar, OpenDiscord, Outputs, OutputRow, HubRow,
    }

    sealed class Item
    {
        public Kind Kind;
        public Rectangle Rect;
        public bool Enabled = true;
        public int Index;
        public bool Mirror = true;       // right-to-left languages swap the sides, except for the transport keys
    }

    sealed class Layout
    {
        public Size Size;
        public readonly List<Item> Items = new List<Item>();

        public Item At(Point p)
        {
            for (int i = Items.Count - 1; i >= 0; i--) if (Items[i].Rect.Contains(p) && Items[i].Kind != Kind.Line && Items[i].Kind != Kind.Empty && ((Items[i].Kind != Kind.Title && Items[i].Kind != Kind.Artist && Items[i].Kind != Kind.Cover && Items[i].Kind != Kind.Seek) || Items[i].Enabled)) return Items[i];
            return null;
        }

        public Item Find(Kind k) { foreach (var i in Items) if (i.Kind == k) return i; return null; }
    }

    /// <summary>Everything that decides what the opened island looks like.</summary>
    sealed class IslandView
    {
        public IslandPage Page;
        public bool ShowMedia, ShowDiscord, ShowHub;      // which pages are switched on; the switch is shown with two or more
        public int PageCount { get { return (ShowMedia ? 1 : 0) + (ShowDiscord ? 1 : 0) + (ShowHub ? 1 : 0); } }
        public bool Rtl;
        public bool HasMedia, CanPrev, CanNext, CanToggle, HasSeek, CanSeek, AppVolume;
        public DiscordStatus Discord;
        public bool InVoice, Streaming;
        public bool ShareOk;                    // Discord tells us about sharing, so the button can be trusted
        public bool StopKnown;                  // we know which program is shared, so it can be stopped from here
        public IslandMenu Menu;
        public int FavCount, SoundCount, WindowCount, ChannelCount, OutputCount, HubCount, Scroll;
        public bool CanOpenApp;                 // the app that plays is known, so its cover and title can bring it to the front
    }

    /// <summary>Sizes and places of everything on the island, in pixels. No drawing here, so it can be tested.</summary>
    static class IslandLayout
    {
        public const int Width = 300, Rows = 5, HubRows = 7, RowHeight = 22, Cells = 8, Columns = 4;

        static int SwitchWidth(IslandView v) { int n = v.PageCount; return n >= 2 ? n * 24 : 0; }

        static int S(float v, float k) { return (int)Math.Round(v * k); }
        /// <summary>Both edges are rounded, not the size, so rows that touch at 100 % still touch at 125 %.</summary>
        static Rectangle R(float x, float y, float w, float h, float k) { int x0 = S(x, k), y0 = S(y, k); return new Rectangle(x0, y0, S(x + w, k) - x0, S(y + h, k) - y0); }

        /// <summary>The notch, the compact bar or the one with the title. Playing media only changes the last two.</summary>
        public static Size RestSize(IslandMode mode, bool playing, float k, bool hover)
        {
            float w = 46, h = 13;
            if (playing && mode == IslandMode.Compact) { w = 120; h = 26; }
            else if (playing && mode == IslandMode.Title) { w = 196; h = 28; }
            if (hover) { w *= 1.12f; h *= 1.12f; }
            return new Size(S(w, k), S(h, k));
        }

        public static int Radius(Size s) { return s.Height / 2; }

        /// <summary>Where the cover and the text go on the compact bar and the one with the title.</summary>
        public static Rectangle RestCover(Size s, float k) { int c = s.Height - S(8, k); return new Rectangle(S(5, k), (s.Height - c) / 2, c, c); }
        public static Rectangle RestBars(Size s, float k) { return new Rectangle(s.Width - S(5 + 14, k), S(7, k), S(14, k), s.Height - S(14, k)); }
        public static Rectangle RestText(Size s, float k) { int x = S(5, k) + s.Height - S(8, k) + S(7, k); return new Rectangle(x, 0, s.Width - x - S(12, k), s.Height); }

        /// <summary>Fraction (0..1) along a slider or seek bar for a mouse x, mirrored in right-to-left languages.</summary>
        public static float SliderValue(Rectangle r, int x, float k, bool rtl)
        {
            int pad = S(6, k);
            float f = (x - (r.X + pad)) / (float)Math.Max(1, r.Width - pad * 2);
            f = Math.Max(0, Math.Min(1, f));
            return rtl ? 1 - f : f;
        }

        /// <summary>Position along the track that a mouse x on the seek bar asks for.</summary>
        public static TimeSpan SeekValue(Rectangle r, int x, TimeSpan length, float k, bool rtl)
        {
            if (length <= TimeSpan.Zero) return TimeSpan.Zero;
            return TimeSpan.FromTicks((long)Math.Round(length.Ticks * (double)SliderValue(r, x, k, rtl)));
        }

        public static Layout Expanded(IslandView v, float k)
        {
            var l = new Layout();
            var items = l.Items;
            int h;
            if (v.Page == IslandPage.Media) h = MediaItems(v, k, items);
            else if (v.Page == IslandPage.Hub) h = HubItems(v, k, items);
            else h = DiscordItems(v, k, items);
            int sw = SwitchWidth(v);
            if (sw > 0)
            {
                int x = Width - 10 - sw;
                if (v.ShowMedia) { items.Add(new Item { Kind = Kind.PageMedia, Rect = R(x, 8, 24, 18, k) }); x += 24; }
                if (v.ShowDiscord) { items.Add(new Item { Kind = Kind.PageDiscord, Rect = R(x, 8, 24, 18, k) }); x += 24; }
                if (v.ShowHub) items.Add(new Item { Kind = Kind.PageHub, Rect = R(x, 8, 24, 18, k) });
            }
            l.Size = new Size(S(Width, k), S(h, k));
            if (v.Rtl)
                foreach (var i in items)
                    if (i.Mirror) i.Rect = new Rectangle(l.Size.Width - i.Rect.Right, i.Rect.Y, i.Rect.Width, i.Rect.Height);
            return l;
        }

        static int MediaItems(IslandView v, float k, List<Item> items)
        {
            int sw = SwitchWidth(v), switchLeft = Width - 10 - sw;
            if (v.Menu == IslandMenu.Outputs)
            {
                int outX = sw > 0 ? switchLeft - 6 - 24 : 266;
                items.Add(new Item { Kind = Kind.Line, Rect = R(10, 10, outX - 16, 18, k) });
                items.Add(new Item { Kind = Kind.Outputs, Rect = R(outX, 8, 24, 22, k) });
                int bottom = 36, count = v.OutputCount, shown = Math.Max(1, Math.Min(Rows, count));
                if (count == 0) items.Add(new Item { Kind = Kind.Empty, Rect = R(10, bottom, 280, 28, k) });
                int first = Math.Max(0, Math.Min(v.Scroll, count - Rows));
                for (int i = 0; i < Math.Min(Rows, count); i++)
                    items.Add(new Item { Kind = Kind.OutputRow, Index = first + i, Rect = R(10, bottom + i * RowHeight, 280, RowHeight, k) });
                return bottom + (count == 0 ? 28 : shown * RowHeight) + 8;
            }
            bool showOutputs = v.OutputCount >= 2;
            if (!v.HasMedia)
            {
                int outX = sw > 0 ? switchLeft - 6 - 24 : 266;
                int lineW = showOutputs ? outX - 16 : (sw > 0 ? switchLeft - 16 : 280);
                items.Add(new Item { Kind = Kind.Line, Rect = R(10, 12, lineW, 20, k) });
                if (showOutputs) items.Add(new Item { Kind = Kind.Outputs, Rect = R(outX, 10, 24, 22, k) });
                AddVolumes(v, k, items, 40);
                return 40 + 18 + 8;
            }
            int textW = sw > 0 ? switchLeft - 70 - 2 : 220;
            items.Add(new Item { Kind = Kind.Cover, Rect = R(10, 10, 52, 52, k), Enabled = v.CanOpenApp });
            items.Add(new Item { Kind = Kind.Title, Rect = R(70, 8, textW, 18, k), Enabled = v.CanOpenApp });
            items.Add(new Item { Kind = Kind.Artist, Rect = R(70, 26, textW, 16, k), Enabled = v.CanOpenApp });
            // The keys keep their usual order in every language, but sit under the text, which is on the other side
            float x = (Width - 84) / 2f;        // in the middle of the island, with room above and below
            items.Add(new Item { Kind = Kind.Prev, Rect = R(x, 47, 24, 22, k), Enabled = v.CanPrev, Mirror = false });
            items.Add(new Item { Kind = Kind.Play, Rect = R(x + 28, 45, 28, 26, k), Enabled = v.CanToggle, Mirror = false });
            items.Add(new Item { Kind = Kind.Next, Rect = R(x + 60, 47, 24, 22, k), Enabled = v.CanNext, Mirror = false });
            if (showOutputs) items.Add(new Item { Kind = Kind.Outputs, Rect = R(266, 47, 24, 22, k) });
            int volY = 75;
            if (v.HasSeek)
            {
                items.Add(new Item { Kind = Kind.Seek, Rect = R(10, 73, 280, 12, k), Enabled = v.CanSeek });
                volY = 86;
            }
            AddVolumes(v, k, items, volY);
            return volY + 18 + 3;
        }

        static void AddVolumes(IslandView v, float k, List<Item> items, int y)
        {
            items.Add(new Item { Kind = Kind.MuteApp, Rect = R(10, y, 18, 18, k), Enabled = v.AppVolume });
            items.Add(new Item { Kind = Kind.VolApp, Rect = R(32, y, 108, 18, k), Enabled = v.AppVolume });
            items.Add(new Item { Kind = Kind.MutePc, Rect = R(158, y, 18, 18, k) });
            items.Add(new Item { Kind = Kind.VolPc, Rect = R(180, y, 110, 18, k) });
        }

        static int DiscordItems(IslandView v, float k, List<Item> items)
        {
            int sw = SwitchWidth(v), switchLeft = Width - 10 - sw;
            // A small quiet button to Discord itself, on every state of the page
            items.Add(new Item { Kind = Kind.OpenDiscord, Rect = R(262, 30, 28, 20, k) });
            if (v.Discord != DiscordStatus.Ready)
            {
                int w = sw > 0 ? switchLeft - 16 : 240;
                items.Add(new Item { Kind = Kind.Line, Rect = R(10, 12, w, 18, k) });
                bool setup = v.Discord == DiscordStatus.NoSetup || v.Discord == DiscordStatus.SignIn || v.Discord == DiscordStatus.Denied;
                if (setup) items.Add(new Item { Kind = Kind.Setup, Rect = R(10, 38, 140, 26, k) });
                return setup ? 74 : 56;
            }
            bool voice = v.InVoice;
            int btnW = sw > 48 ? 36 : 40, btnStep = sw > 48 ? 41 : 46;
            for (int i = 0; i < 5; i++)
            {
                var kind = i == 0 ? Kind.Mic : i == 1 ? Kind.Deaf : i == 2 ? Kind.Sounds : i == 3 ? Kind.Share : voice ? Kind.Leave : Kind.Channels;      // a door out while there is a channel to leave, else the way in
                bool on = i < 2 || i == 4 || (kind == Kind.Sounds && voice) || (kind == Kind.Share && (v.Streaming ? v.StopKnown : voice && v.ShareOk));
                items.Add(new Item { Kind = kind, Rect = R(10 + i * btnStep, 10, btnW, 34, k), Enabled = on });
            }
            int bottom = 50;
            if (v.Menu == IslandMenu.None)
            {
                // The line is the way into the list of channels; in a channel there is also a way out
                items.Add(new Item { Kind = Kind.Join, Rect = R(10, 52, voice ? 218 : 280, 17, k) });
                if (voice) items.Add(new Item { Kind = Kind.Leave, Index = 1, Rect = R(236, 50, 54, 20, k) });
                return 76;
            }
            // Above the list of channels the line closes it again
            items.Add(new Item { Kind = v.Menu == IslandMenu.Channels ? Kind.Join : Kind.Line, Rect = R(10, 52, 240, 17, k) });
            if (v.Menu == IslandMenu.Sounds || v.Menu == IslandMenu.Edit) items.Add(new Item { Kind = Kind.EditToggle, Rect = R(262, 50, 28, 20, k) });
            bottom = 74;
            if (v.Menu == IslandMenu.Sounds)
            {
                int n = Math.Min(Cells, v.FavCount), rows = Math.Max(1, (n + Columns - 1) / Columns);
                if (n == 0) items.Add(new Item { Kind = Kind.Empty, Rect = R(10, bottom, 280, 28, k) });
                for (int i = 0; i < n; i++)
                    items.Add(new Item { Kind = Kind.Sound, Index = i, Rect = R(10 + (i % Columns) * 70, bottom + (i / Columns) * 32, 66, 28, k) });
                return bottom + rows * 32 + 8;
            }
            int count = v.Menu == IslandMenu.Edit ? v.SoundCount : v.Menu == IslandMenu.Channels ? v.ChannelCount : v.WindowCount, shown = Math.Max(1, Math.Min(Rows, count));
            if (count == 0) items.Add(new Item { Kind = Kind.Empty, Rect = R(10, bottom, 280, 28, k) });
            int first = Math.Max(0, Math.Min(v.Scroll, count - Rows));
            for (int i = 0; i < Math.Min(Rows, count); i++)
            {
                int y = bottom + i * RowHeight;
                if (v.Menu == IslandMenu.Channels)
                {
                    items.Add(new Item { Kind = Kind.ChannelStar, Index = first + i, Rect = R(10, y, 24, RowHeight, k) });
                    items.Add(new Item { Kind = Kind.ChannelRow, Index = first + i, Rect = R(34, y, 256, RowHeight, k) });
                }
                else items.Add(new Item { Kind = v.Menu == IslandMenu.Edit ? Kind.SoundRow : Kind.WindowRow, Index = first + i, Rect = R(10, y, 280, RowHeight, k) });
            }
            return bottom + (count == 0 ? 28 : shown * RowHeight) + 8;
        }

        static int HubItems(IslandView v, float k, List<Item> items)
        {
            int sw = SwitchWidth(v), switchLeft = Width - 10 - sw;
            items.Add(new Item { Kind = Kind.Line, Rect = R(10, 10, sw > 0 ? switchLeft - 16 : 280, 18, k) });
            int bottom = 36, count = v.HubCount, shown = Math.Max(1, Math.Min(HubRows, count));
            if (count == 0) items.Add(new Item { Kind = Kind.Empty, Rect = R(10, bottom, 280, 28, k) });
            int first = Math.Max(0, Math.Min(v.Scroll, count - HubRows));
            for (int i = 0; i < Math.Min(HubRows, count); i++)
                items.Add(new Item { Kind = Kind.HubRow, Index = first + i, Rect = R(10, bottom + i * RowHeight, 280, RowHeight, k) });
            return bottom + (count == 0 ? 28 : shown * RowHeight) + 8;
        }
    }
    /// <summary>Slides a long title past, with a pause between passes. Pure, so the timing can be tested.</summary>
    static class Marquee
    {
        public const double PauseMs = 2500, Speed = 40, Gap = 32;     // pixels per second and pixels, at 100 %

        /// <param name="ms">since the pause before this pass began</param>
        /// <param name="wait">how long until the picture changes again (for a pause: how long it lasts)</param>
        /// <returns>how far to the left the text is drawn; a second copy follows after textWidth + gap</returns>
        public static float Offset(double ms, float textWidth, float viewWidth, float k, out bool moving, out double wait)
        {
            moving = false; wait = 0;
            if (textWidth <= viewWidth) return 0;
            double travel = textWidth + Gap * k, run = travel / (Speed * k) * 1000, cycle = PauseMs + run;
            ms = ms % cycle;
            if (ms < PauseMs) { wait = PauseMs - ms; return 0; }
            moving = true;
            return (float)-((ms - PauseMs) / 1000 * Speed * k);
        }

        public static float Period(float textWidth, float k) { return (float)(textWidth + Gap * k); }
    }
}
