using System;
using System.Collections.Generic;
using System.Drawing;

namespace BetterNotifications
{
    enum IslandPage { Media, Discord, Hub, Panel }       // Panel: any page in a file of its own, see IslandPanel
    enum IslandMenu { None, Sounds, Edit, Windows, Channels, Outputs }
    enum Kind
    {
        Cover, Title, Artist, Line, Prev, Play, Next, Seek, MuteApp, VolApp, MutePc, VolPc, Elapsed, Length,
        Mic, Deaf, Sounds, Share, Setup, EditToggle, Sound, SoundRow, WindowRow, Empty,
        Channels, Join, Leave, ChannelRow, ChannelStar, OpenDiscord, Outputs, OutputRow, HubRow,
        Page,       // one in the picker; Index counts the pages that are on
        Panel,      // belongs to an IslandPanel; Id and Index are its own
    }

    sealed class Item
    {
        public Kind Kind;
        public Rectangle Rect;
        public bool Enabled = true;
        public int Index;
        public int Id;
        public bool Quiet;               // only a place to draw into, not for the mouse
        public bool CanDrag;
        public bool DragsOut;            // can be pulled out of the island as a file, see IslandPanel.DragOut
        public IslandTextField Field;    // a text box
        public bool KeepsTyping;         // a button that belongs to the text box: a click on it leaves the keyboard there
        public object Tag = null;               // free for the panel
        public bool Mirror = true;       // right-to-left languages swap the sides, except for the transport keys
    }

    sealed class Layout
    {
        public Size Size;
        public readonly List<Item> Items = new List<Item>();
        public PanelLayout Panel;               // for a page in a file of its own
        public Rectangle[] Picker;              // the places of all pages, also those out of sight; null: no picker
        public Rectangle PickerRow;             // only an icon that is whole inside it is drawn and can be clicked
        public bool PickerScrolls;
        public int Top, Bottom;                 // between these the page has its content; the row of pages is above

        public Item At(Point p)
        {
            for (int i = Items.Count - 1; i >= 0; i--)
            {
                var it = Items[i];
                if (!it.Rect.Contains(p) || it.Quiet || it.Kind == Kind.Panel && (p.Y < Top || p.Y >= Bottom)) continue;       // what did not fit is not drawn, so it cannot be clicked
                if (it.Kind == Kind.Line || it.Kind == Kind.Empty || it.Kind == Kind.Elapsed || it.Kind == Kind.Length) continue;
                if (!it.Enabled && (it.Kind == Kind.Title || it.Kind == Kind.Artist || it.Kind == Kind.Cover || it.Kind == Kind.Seek)) continue;
                return it;
            }
            return null;
        }

        public Item Find(Kind k) { foreach (var i in Items) if (i.Kind == k) return i; return null; }
    }

    /// <summary>Everything that decides what the opened island looks like.</summary>
    sealed class IslandView
    {
        public IslandPage Page;
        public int Pages = 1, Current;           // how many are switched on, and which one is open; the picker is shown with two or more
        public float NameWidth;                  // of the open page, in pixels
        public Func<PanelLayout, float> Build;   // for IslandPage.Panel: IslandPanel.Build
        public float Room = 2000;                // height of the screen for the opened island, in units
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
        public const int Width = 360, Margin = 16, Rows = 5, HubRows = 7, RowHeight = 28, Cells = 8, Columns = 4, SliderPad = 6;
        const int Inner = Width - 2 * Margin, End = Width - Margin;

        public static int S(float v, float k) { return (int)Math.Round(v * k); }
        /// <summary>Both edges are rounded, not the size, so rows that touch at 100 % still touch at 125 %.</summary>
        public static Rectangle R(float x, float y, float w, float h, float k) { int x0 = S(x, k), y0 = S(y, k); return new Rectangle(x0, y0, S(x + w, k) - x0, S(y + h, k) - y0); }

        /// <summary>The notch, the compact bar or the one with the title. Playing media only changes the last two.</summary>
        public static Size RestSize(IslandMode mode, bool playing, float k, bool hover)
        {
            return RestSize(mode, playing, k, hover, 0);
        }

        /// <param name="clock">width of the time in pixels, shown while nothing plays; 0: no clock</param>
        public static Size RestSize(IslandMode mode, bool playing, float k, bool hover, float clock)
        {
            float w = 46, h = 13;
            if (playing && mode == IslandMode.Compact) { w = 124; h = 28; }
            else if (playing && mode == IslandMode.Title) { w = 210; h = 30; }
            else if (!playing && clock > 0) { w = clock / k + 28; h = 28; }
            if (hover) { w *= 1.12f; h *= 1.12f; }
            return new Size(S(w, k), S(h, k));
        }

        /// <summary>Where the cover and the text go on the compact bar and the one with the title.</summary>
        public static Rectangle RestCover(Size s, float k) { int c = s.Height - S(8, k); return new Rectangle(S(5, k), (s.Height - c) / 2, c, c); }
        public static Rectangle RestBars(Size s, float k) { return new Rectangle(s.Width - S(10 + 15, k), S(8, k), S(15, k), s.Height - S(16, k)); }
        public static Rectangle RestText(Size s, float k) { int x = S(5, k) + s.Height - S(8, k) + S(8, k); return new Rectangle(x, 0, s.Width - x - S(14, k), s.Height); }

        /// <summary>Fraction (0..1) along a slider or seek bar for a mouse x, mirrored in right-to-left languages.</summary>
        public static float SliderValue(Rectangle r, int x, float k, bool rtl)
        {
            int pad = S(SliderPad, k);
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
            const float Foot = 6;           // below the 8 to 10 that every page leaves under its last line
            float h, above = v.Pages < 2 ? 0 : IslandPicker.Height;
            int down = S(above, k);
            if (v.Page == IslandPage.Panel)
            {
                var p = l.Panel = new PanelLayout(k, v.Rtl) { Down = down, MostHeight = Math.Max(80, v.Room - above - Margin - 10 - Foot) };
                float want = v.Build(p);
                h = Margin + (want > 0 ? Math.Min(want, p.MostHeight) : 0) + 10;       // also what is not a number is 0
            }
            else h = v.Page == IslandPage.Media ? MediaItems(v, k, items) : v.Page == IslandPage.Hub ? HubItems(v, k, items) : DiscordItems(v, k, items);
            foreach (var i in items)
                i.Rect = new Rectangle(v.Rtl && i.Mirror ? S(Width, k) - i.Rect.Right : i.Rect.X, i.Rect.Y + down, i.Rect.Width, i.Rect.Height);
            if (l.Panel != null) items.AddRange(l.Panel.Items);       // moved and mirrored already
            l.Bottom = down + S(h, k);
            l.Size = new Size(S(Width, k), S(above + h + Foot, k));
            if (v.Pages < 2) return l;
            bool more;
            int top = S(IslandPicker.Top, k);
            l.Picker = IslandPicker.Place(v.Pages, v.Current, v.NameWidth, top, k, v.Rtl, out more);
            l.PickerScrolls = more;
            l.PickerRow = IslandPicker.Window(v.Pages, top, k);
            l.Top = l.PickerRow.Bottom;
            for (int i = 0; i < l.Picker.Length; i++)
                if (IslandPicker.Whole(l.Picker[i], l.PickerRow)) items.Add(new Item { Kind = Kind.Page, Index = i, Rect = l.Picker[i] });
            return l;
        }

        static int MediaItems(IslandView v, float k, List<Item> items)
        {
            if (v.Menu == IslandMenu.Outputs)
            {
                items.Add(new Item { Kind = Kind.Line, Rect = R(Margin, 14, Inner - 40, 28, k) });
                items.Add(new Item { Kind = Kind.Outputs, Rect = R(End - 32, 14, 32, 28, k) });
                return List(v.OutputCount, Rows, v.Scroll, 50, Kind.OutputRow, k, items);
            }
            bool showOutputs = v.OutputCount >= 2;
            if (!v.HasMedia)
            {
                items.Add(new Item { Kind = Kind.Line, Rect = R(Margin, 14, showOutputs ? Inner - 40 : Inner, 28, k) });
                if (showOutputs) items.Add(new Item { Kind = Kind.Outputs, Rect = R(End - 24, 14, 32, 28, k) });
                AddVolumes(v, k, items, 52);
                return 52 + 24 + 10;
            }
            items.Add(new Item { Kind = Kind.Cover, Rect = R(Margin, Margin, 76, 76, k), Enabled = v.CanOpenApp });
            items.Add(new Item { Kind = Kind.Title, Rect = R(106, 32, End - 106, 24, k), Enabled = v.CanOpenApp });
            items.Add(new Item { Kind = Kind.Artist, Rect = R(106, 56, End - 106, 20, k), Enabled = v.CanOpenApp });
            int keys = 104;
            if (v.HasSeek)
            {
                // The track itself starts and ends at the margins; the hit area is a little larger
                items.Add(new Item { Kind = Kind.Seek, Rect = R(Margin - SliderPad, 98, Inner + 2 * SliderPad, 18, k), Enabled = v.CanSeek });
                items.Add(new Item { Kind = Kind.Elapsed, Rect = R(Margin, 117, 70, 16, k) });
                items.Add(new Item { Kind = Kind.Length, Rect = R(End - 70, 117, 70, 16, k) });
                keys = 124;
            }
            // The keys keep their usual order in every language and sit in the middle of the island
            items.Add(new Item { Kind = Kind.Prev, Rect = R(110, keys + 5, 34, 34, k), Enabled = v.CanPrev, Mirror = false });
            items.Add(new Item { Kind = Kind.Play, Rect = R(158, keys, 44, 44, k), Enabled = v.CanToggle, Mirror = false });
            items.Add(new Item { Kind = Kind.Next, Rect = R(216, keys + 5, 34, 34, k), Enabled = v.CanNext, Mirror = false });
            if (showOutputs) items.Add(new Item { Kind = Kind.Outputs, Rect = R(End - 24, keys + 10, 32, 28, k) });
            AddVolumes(v, k, items, keys + 56);
            return keys + 56 + 24 + 10;
        }

        static void AddVolumes(IslandView v, float k, List<Item> items, int y)
        {
            items.Add(new Item { Kind = Kind.MuteApp, Rect = R(Margin - 2, y, 26, 24, k), Enabled = v.AppVolume });
            items.Add(new Item { Kind = Kind.VolApp, Rect = R(42, y, 134, 24, k), Enabled = v.AppVolume });
            items.Add(new Item { Kind = Kind.MutePc, Rect = R(188, y, 26, 24, k) });
            items.Add(new Item { Kind = Kind.VolPc, Rect = R(216, y, 134, 24, k) });
        }

        /// <summary>The rows of a list that are in sight, or one line that says it is empty.</summary>
        /// <returns>where the content ends</returns>
        static int List(int count, int most, int scroll, int y, Kind row, float k, List<Item> items)
        {
            if (count == 0) { items.Add(new Item { Kind = Kind.Empty, Rect = R(Margin, y, Inner, RowHeight, k) }); return y + RowHeight + 8; }
            int first = Math.Max(0, Math.Min(scroll, count - most)), shown = Math.Min(most, count);
            for (int i = 0; i < shown; i++)
            {
                int at = y + i * RowHeight;
                if (row == Kind.ChannelRow)
                {
                    items.Add(new Item { Kind = Kind.ChannelStar, Index = first + i, Rect = R(Margin, at, 30, RowHeight, k) });
                    items.Add(new Item { Kind = Kind.ChannelRow, Index = first + i, Rect = R(Margin + 30, at, Inner - 30, RowHeight, k) });
                }
                else items.Add(new Item { Kind = row, Index = first + i, Rect = R(Margin, at, Inner, RowHeight, k) });
            }
            return y + shown * RowHeight + 8;
        }

        static int DiscordItems(IslandView v, float k, List<Item> items)
        {
            // A small quiet button to Discord itself, on every state of the page
            bool ready = v.Discord == DiscordStatus.Ready;
            items.Add(new Item { Kind = Kind.OpenDiscord, Rect = R(End - 27, ready ? Margin : 14, 34, ready ? 40 : 28, k) });
            if (!ready)
            {
                items.Add(new Item { Kind = Kind.Line, Rect = R(Margin, 14, Inner - 46, 28, k) });
                bool setup = v.Discord == DiscordStatus.NoSetup || v.Discord == DiscordStatus.SignIn || v.Discord == DiscordStatus.Denied;
                if (setup) items.Add(new Item { Kind = Kind.Setup, Rect = R(Margin, 50, 160, 34, k) });
                return setup ? 94 : 50;
            }
            bool voice = v.InVoice;
            for (int i = 0; i < 5; i++)
            {
                var kind = i == 0 ? Kind.Mic : i == 1 ? Kind.Deaf : i == 2 ? Kind.Sounds : i == 3 ? Kind.Share : voice ? Kind.Leave : Kind.Channels;      // a door out while there is a channel to leave, else the way in
                bool on = i < 2 || i == 4 || (kind == Kind.Sounds && voice) || (kind == Kind.Share && (v.Streaming ? v.StopKnown : voice && v.ShareOk));
                items.Add(new Item { Kind = kind, Rect = R(Margin + i * 58, Margin, 50, 40, k), Enabled = on });
            }
            if (v.Menu == IslandMenu.None)
            {
                // The line is the way into the list of channels; in a channel there is also a way out
                items.Add(new Item { Kind = Kind.Join, Rect = R(Margin, 64, voice ? Inner - 88 : Inner, 30, k) });
                if (voice) items.Add(new Item { Kind = Kind.Leave, Index = 1, Rect = R(End - 80, 65, 80, 28, k) });
                return 102;
            }
            // Above the list of channels the line closes it again
            items.Add(new Item { Kind = v.Menu == IslandMenu.Channels ? Kind.Join : Kind.Line, Rect = R(Margin, 64, v.Menu == IslandMenu.Channels ? Inner : Inner - 40, 28, k) });
            if (v.Menu == IslandMenu.Sounds || v.Menu == IslandMenu.Edit) items.Add(new Item { Kind = Kind.EditToggle, Rect = R(End - 24, 64, 32, 28, k) });
            const int below = 96;
            if (v.Menu == IslandMenu.Sounds)
            {
                int n = Math.Min(Cells, v.FavCount);
                if (n == 0) return List(0, Rows, 0, below, Kind.Sound, k, items);
                for (int i = 0; i < n; i++)
                    items.Add(new Item { Kind = Kind.Sound, Index = i, Rect = R(Margin + (i % Columns) * 84, below + (i / Columns) * 42, 76, 34, k) });
                return below + (n + Columns - 1) / Columns * 42 + 2;
            }
            return v.Menu == IslandMenu.Edit ? List(v.SoundCount, Rows, v.Scroll, below, Kind.SoundRow, k, items)
                : v.Menu == IslandMenu.Channels ? List(v.ChannelCount, Rows, v.Scroll, below, Kind.ChannelRow, k, items)
                : List(v.WindowCount, Rows, v.Scroll, below, Kind.WindowRow, k, items);
        }

        static int HubItems(IslandView v, float k, List<Item> items)
        {
            items.Add(new Item { Kind = Kind.Line, Rect = R(Margin, 14, Inner, 24, k) });
            return List(v.HubCount, HubRows, v.Scroll, 42, Kind.HubRow, k, items);
        }
    }

    /// <summary>
    /// The row of pages at the top, at the same place whatever the page below it: icons, the open one as a pill with its name. When they do not fit, the icons move
    /// closer, then the name is shortened, then left out. Only with more pages than can be shown at once the row scrolls.
    /// </summary>
    static class IslandPicker
    {
        public const float Top = 10, Height = 34;                       // of the row; how much further down a page begins because of it
        public const float PillHeight = 28, Cell = 34, Icon = 16, Mark = 12;
        /// <summary>The narrowest a button gets: Comfort while there is a name that can give way, Least after that.</summary>
        public const float Comfort = 28, Least = 24;
        public const float Chrome = 12 + Icon + 7 + 13;                 // of the pill, around its name
        const float NameMost = 130, NameKept = 64, NameLeast = 32, Side = 12;
        // NameKept: the icons move closer than Comfort to leave the name this much. Side: how close to the edge a full row may come

        /// <summary>The part of the island the row usually uses.</summary>
        public static Rectangle Row(int top, float k) { return Span(IslandLayout.Margin, top, k); }

        static Rectangle Span(float side, int top, float k) { var r = IslandLayout.R(side, 0, IslandLayout.Width - 2 * side, PillHeight, k); r.Y = top; return r; }

        /// <summary>The part it uses for this many pages: a little more when that avoids scrolling; when it scrolls, less, for the marks.</summary>
        public static Rectangle Window(int count, int top, float k)
        {
            const float usual = IslandLayout.Width - 2 * IslandLayout.Margin, most = IslandLayout.Width - 2 * Side;
            return count * Least <= usual ? Row(top, k) : Span(count * Least <= most ? Side : Side + Mark, top, k);
        }

        /// <summary>An icon is never shown in part.</summary>
        public static bool Whole(RectangleF place, Rectangle window) { return place.Left >= window.Left - .5f && place.Right <= window.Right + .5f; }

        /// <param name="nameWidth">pixels</param>
        /// <param name="more">not all of them fit; some of the places are then outside the window</param>
        public static Rectangle[] Place(int count, int current, float nameWidth, int top, float k, bool rtl, out bool more)
        {
            var window = Window(count, top, k);
            float name = Math.Min(nameWidth, NameMost * k), chrome = Chrome * k, cell = Cell * k, pill = name + chrome, x;
            more = count * Least > IslandLayout.Width - 2 * Side;
            if (more)
            {
                // Whole buttons only, all alike, the open one in the middle
                int seen = (int)((IslandLayout.Width - 2 * (Side + Mark)) / Least);
                cell = pill = window.Width / (float)seen;
                x = window.X - Math.Max(0, Math.Min(count - seen, current - seen / 2)) * cell;
            }
            else
            {
                if ((count - 1) * cell + pill > window.Width)
                {
                    float room = window.Width - pill, kept = Math.Min(name, NameKept * k) + chrome;
                    cell = room / (count - 1);
                    if (cell < Comfort * k) { cell = Comfort * k; pill = window.Width - (count - 1) * cell; }
                    if (pill < kept) { pill = kept; cell = (window.Width - pill) / (count - 1); }
                    if (cell < Least * k) { cell = Least * k; pill = window.Width - (count - 1) * cell; }
                    if (pill < Math.Min(name, NameLeast * k) + chrome - .5f) cell = pill = window.Width / (float)count;       // no room for a name worth reading
                }
                x = window.X + (window.Width - (count - 1) * cell - pill) / 2;
            }
            var res = new Rectangle[count];
            for (int i = 0; i < count; i++)
            {
                float w = i == current ? pill : cell;
                int a = (int)Math.Round(x), b = (int)Math.Round(x + w);
                res[i] = new Rectangle(rtl ? window.X + window.Right - b : a, top, b - a, window.Height);
                x += w;
            }
            return res;
        }

        /// <summary>Where a button is while the row changes from one page to another; now: 0..1.</summary>
        public static RectangleF Between(Rectangle from, Rectangle to, float now) { return new RectangleF(from.X + (to.X - from.X) * now, to.Y, from.Width + (to.Width - from.Width) * now, to.Height); }

        /// <summary>The label with a page's name: below its button, over the page, inside the island.</summary>
        public static Rectangle Label(RectangleF place, float textWidth, int islandWidth, float k)
        {
            int edge = IslandLayout.S(8, k), h = IslandLayout.S(20, k), w = Math.Min(islandWidth - 2 * edge, (int)Math.Ceiling(textWidth + 16 * k));
            int x = Math.Max(edge, Math.Min(islandWidth - edge - w, (int)Math.Round(place.X + (place.Width - w) / 2)));
            return new Rectangle(x, (int)Math.Ceiling(place.Bottom) + IslandLayout.S(4, k), w, h);
        }
    }

    /// <summary>Which page's name is shown for a resting mouse. Pure: the time is given.</summary>
    sealed class PickerTip
    {
        public const double Ms = 450;
        int over = -1;
        double since;
        bool shown, done;       // done: a click or another page put it away until the mouse comes to another button

        public int Shown { get { return shown ? over : -1; } }

        /// <summary>The mouse is on this button, or on none (-1).</summary>
        /// <returns>true if a label went away</returns>
        public bool Over(int index, double now)
        {
            if (index == over) return false;
            bool was = shown;
            over = index; since = now; shown = done = false;
            return was;
        }

        /// <returns>true if the label appears now</returns>
        public bool Due(double now)
        {
            if (Wait(now) != 0) return false;
            return shown = true;
        }

        /// <summary>Milliseconds until it appears; -1: no timer is needed.</summary>
        public double Wait(double now) { return over < 0 || shown || done ? -1 : Math.Max(0, since + Ms - now); }

        /// <returns>true if a label went away</returns>
        public bool Dismiss()
        {
            bool was = shown;
            shown = false; done = true;
            return was;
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
