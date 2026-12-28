using System;
using System.Collections.Generic;
using System.Drawing;

namespace BetterNotifications
{
    /// <summary>A page the island can have. Everything that lists pages (the picker, the settings, the memory) works from this.</summary>
    sealed class PanelInfo
    {
        /// <summary>Stable name in the settings and the memory: small letters and digits. Its texts are "island.KEY" and "island.KEY.help".</summary>
        public readonly string Key;
        public readonly bool OnByDefault;
        public readonly Func<IslandPanel> Make;                     // null: one of the pages that live in IslandForm itself
        public readonly IslandPage Page = IslandPage.Panel;
        public readonly Glyph Glyph;

        public PanelInfo(string key, bool onByDefault, Func<IslandPanel> make) { Key = key; OnByDefault = onByDefault; Make = make; }
        public PanelInfo(string key, IslandPage page, Glyph glyph) { Key = key; OnByDefault = true; Page = page; Glyph = glyph; }
        public string NameKey { get { return "island." + Key; } }
    }

    /// <summary>All pages, in the order of the picker. A new page is one line here, one file with its IslandPanel, and its two texts in every language.</summary>
    static class IslandPanels
    {
        public static readonly PanelInfo[] All =
        {
            new PanelInfo("media", IslandPage.Media, Glyph.Note),
            new PanelInfo("lyrics", false, () => new LyricsPanel()),
            new PanelInfo("search", true, () => new SearchPanel()),
            new PanelInfo("notifications", true, () => new RecentPanel()),
            new PanelInfo("discord", IslandPage.Discord, Glyph.Headset),
            new PanelInfo("hub", IslandPage.Hub, Glyph.Hub),
            new PanelInfo("quick", true, () => new QuickPanel()),
            new PanelInfo("tasks", true, () => new TasksPanel()),
            new PanelInfo("time", false, () => new ScreenTimePanel()),
            new PanelInfo("reminders", true, () => new ReminderPanel()),
            new PanelInfo("notes", true, () => new NotesPanel()),
            new PanelInfo("calendar", true, () => new CalendarPanel()),
            new PanelInfo("tools", false, () => new ToolsPanel()),
            new PanelInfo("clipboard", false, () => new ClipPanel()),
            new PanelInfo("shelf", true, () => new ShelfPanel()),
            new PanelInfo("weather", true, () => new WeatherPanel()),
            new PanelInfo("wallpaper", false, () => new WallpaperPanel()),
        };

        public static PanelInfo Find(string key) { return Array.Find(All, p => p.Key == key); }

        /// <summary>Keys go into the settings file, so nothing in them may break a line.</summary>
        public static bool ValidKey(string key)
        {
            if (string.IsNullOrEmpty(key) || key.Length > 24) return false;
            foreach (char c in key) if (!(c >= 'a' && c <= 'z' || c >= '0' && c <= '9')) return false;
            return true;
        }
    }

    /// <summary>What a panel may ask of the island. UI thread only, except Post.</summary>
    interface IIslandHost
    {
        Settings Settings { get; }
        void Rebuild(IslandPanel panel);
        void Redraw(IslandPanel panel);
        void CloseIsland();
        void OpenSettings(string page);
        void EndTyping();
        void Post(Action action);
        /// <summary>The island can be hidden from screen capture and is (LayeredForm.CaptureProtected).</summary>
        bool CaptureProtected { get; }
    }

    enum DragStep { Start, Move, End }

    /// <summary>
    /// One page of the island. It only lays out, draws and reacts; the window, the animation, the picker and the keyboard
    /// belong to IslandForm. All calls come on the UI thread. An exception out of any of them is caught and logged by its type
    /// only; the page then does nothing, or stays empty, and the island goes on.
    ///   constructor  touch nothing real yet: the pictures and tests make panels too
    ///   Start        switched on in the settings: from here on it may listen to Windows (events, no polling)
    ///   SettingsChanged  once right after Start, then after every change in the settings
    ///   Opened       this page comes on screen, before it is laid out; Closed: it is not any more, and is not drawn again.
    ///                Drop what is only needed while open
    ///   Dispose      switched off, or the app ends
    /// </summary>
    abstract class IslandPanel : IDisposable
    {
        internal static Func<int> DoubleClickTime = () => System.Windows.Forms.SystemInformation.DoubleClickTime;
        /// <summary>How long after rows have moved a click is taken for the second of a double click, and ignored.</summary>
        protected internal static TimeSpan SettleTime { get { return TimeSpan.FromMilliseconds(Math.Max(400, DoubleClickTime())); } }
        IIslandHost host;
        /// <summary>The island. Not there yet in the constructor: use Start, Opened or a later call.</summary>
        internal IIslandHost Host
        {
            get { if (host == null) throw new InvalidOperationException("A page has no island yet while it is made. Use Start or Opened."); return host; }
            set { host = value; }
        }
        public string Key { get; internal set; }
        /// <summary>The page is on screen.</summary>
        public bool IsOpen { get; internal set; }
        /// <summary>The content changed: the island is laid out and drawn again (if this page is open). From inside Build or Draw this is put off, and done once.</summary>
        public event Action Changed;

        /// <summary>The picture in the picker. Override DrawIcon instead to draw one of your own.</summary>
        public virtual Glyph Glyph { get { return Glyph.Hub; } }
        public virtual void DrawIcon(Graphics g, RectangleF r, Color c) { IslandIcons.Draw(g, Glyph, r, c, false, false); }

        public virtual void Start() { }
        public virtual void SettingsChanged(Settings s) { }
        public virtual void Opened() { }
        public virtual void Closed() { }
        public virtual void Dispose() { }
        /// <summary>
        /// The mouse came over the opened island (true) or left the whole of it (false); the picker counts too. For pages that
        /// change by themselves: until the mouse has left, nothing may move and the height may not change, except by the
        /// user's own wheel: what is under the mouse must still be there when it clicks. After Closed the mouse counts as away,
        /// without a call. A click only reaches an item with the same Id, Index and Tag (Equals) as the one that was pressed,
        /// so put into Tag what a row stands for.
        /// </summary>
        public virtual void MouseOver(bool over) { }
        /// <summary>The page has nothing on it now: the island does not choose to open on it by itself.</summary>
        public virtual bool NothingToShow { get { return false; } }

        /// <summary>Adds the items of the page to <paramref name="l"/>; nothing is drawn here.</summary>
        /// <returns>the height of the content, in units (pixels at 100 %). More than l.MostHeight does not fit on the screen and is cut off: scroll instead</returns>
        public abstract float Build(PanelLayout l);
        public abstract void Draw(IslandCanvas c, PanelLayout l);

        /// <summary>The mouse button went down on an enabled item that is not dragged; Click follows if it is let go there. Null: it went down elsewhere on the island.</summary>
        public virtual void Press(Item it) { }
        /// <summary>A click on an enabled item (not on a text field, which gets the keyboard by itself).</summary>
        public virtual void Click(Item it) { }
        /// <param name="it">what is under the mouse, or null</param>
        /// <param name="steps">1 is one notch down, -1 one up</param>
        /// <returns>true if something changed: the page is then laid out and drawn again, as after OnChanged</returns>
        public virtual bool Wheel(Item it, int steps) { return false; }
        /// <summary>For items with CanDrag, which get this instead of Click. The point is in the pixels of Item.Rect.
        /// Every Start is followed by one End, also when the page is left or another window takes the mouse; End then has the last point.</summary>
        public virtual void Drag(Item it, Point at, DragStep step) { }

        /// <summary>Files can be dropped onto the island for this page; a drag over it opens it here.</summary>
        public virtual bool TakesFiles { get { return false; } }
        public virtual void DropFiles(string[] paths) { }
        /// <summary>For items with DragsOut, once the mouse has pulled one: the files to drag, or null.</summary>
        public virtual string[] DragOut(Item it) { return null; }

        /// <summary>The page shows what plays: it is laid out again, and TickMs asked again, when that or its place changes.</summary>
        public virtual bool FollowsMedia { get { return false; } }

        /// <summary>While the page is open, Tick runs this often. 0: never.</summary>
        public virtual int TickMs { get { return 0; } }
        public virtual void Tick() { Redraw(); }

        /// <summary>Made-up states for the pictures and tests; every one of them gets a picture from --make-island.</summary>
        public virtual string[] Scenes { get { return new[] { "" }; } }
        /// <summary>Fill the page with made-up content for a scene. Called instead of Start.</summary>
        public virtual void Fake(string scene) { }

        protected void OnChanged() { if (Changed != null) Changed(); }
        protected void Redraw() { if (host != null) host.Redraw(this); }
        protected void CloseIsland() { Host.CloseIsland(); }
        protected void OpenSettings(string page) { Host.OpenSettings(page); }
        /// <summary>Gives the keyboard back to the window that had it.</summary>
        protected void EndTyping() { Host.EndTyping(); }
        /// <summary>From any thread: runs it on the UI thread.</summary>
        protected void Post(Action a) { Host.Post(a); }

        /// <summary>For lists: moves the first visible row, within its limits.</summary>
        /// <returns>true if it moved</returns>
        protected static bool Scroll(ref int first, int count, int visible, int steps)
        {
            int next = Math.Max(0, Math.Min(Math.Max(0, count - visible), first + steps));
            if (next == first) return false;
            first = next;
            return true;
        }
    }

    /// <summary>
    /// Collects the items of a panel. Places are in units (pixels at 100 %) from the top left corner of the content; the
    /// margins of the island are added here, and in right-to-left languages the sides are swapped here too.
    /// </summary>
    sealed class PanelLayout
    {
        /// <summary>Width of the content in units.</summary>
        public const float Width = IslandLayout.Width - 2 * IslandLayout.Margin;
        /// <summary>The usual height of a row in a list.</summary>
        public const float Row = IslandLayout.RowHeight;
        public readonly float K;
        public readonly bool Rtl;
        public readonly List<Item> Items = new List<Item>();
        /// <summary>The tallest content that fits on this screen, in units. A list can take as many rows as fit into it.</summary>
        public float MostHeight = 2000;
        /// <summary>Pixels: the row of pages is above the content.</summary>
        internal int Down;

        public PanelLayout(float k, bool rtl) { K = k; Rtl = rtl; }

        /// <summary>Something that can be clicked. Id and index are the panel's own.</summary>
        public Item Add(int id, int index, float x, float y, float w, float h, bool mirror = true)
        {
            var r = IslandLayout.R(x + IslandLayout.Margin, y + IslandLayout.Margin, w, h, K);
            r.Y += Down;
            if (Rtl && mirror) r.X = IslandLayout.S(IslandLayout.Width, K) - r.Right;
            var it = new Item { Kind = Kind.Panel, Id = id, Index = index, Rect = r, Mirror = mirror };
            Items.Add(it);
            return it;
        }

        /// <summary>A place to draw into; the mouse does not see it.</summary>
        public Item Text(int id, int index, float x, float y, float w, float h) { var it = Add(id, index, x, y, w, h); it.Quiet = true; return it; }

        /// <summary>A text box. A click into it asks for the keyboard. 30 units is a good height.</summary>
        public Item Field(int id, IslandTextField field, float x, float y, float w, float h) { var it = Add(id, 0, x, y, w, h); it.Field = field; return it; }

        /// <summary>An item with a slider: Drag gets the mouse, and SliderValue tells the value.</summary>
        public Item Slider(int id, int index, float x, float y, float w, float h) { var it = Add(id, index, x, y, w, h); it.CanDrag = true; return it; }

        /// <summary>0..1 for a mouse on a slider.</summary>
        public float SliderValue(Item it, Point at) { return IslandLayout.SliderValue(it.Rect, at.X, K, Rtl); }

        public Item Find(int id, int index = 0) { return Items.Find(i => i.Id == id && i.Index == index); }
    }
}
