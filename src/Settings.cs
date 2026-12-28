using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using Microsoft.Win32;

namespace BetterNotifications
{
    enum CardPosition { TopLeft, Top, TopRight, BottomLeft, Bottom, BottomRight }
    enum CardContent { AppOnly, Sender, Message }
    enum CardStyle { Glass, Solid }
    enum AlertLevel { Full, CardAndSound, CardOnly }
    enum SoundKind { Off, Bell, Drop, Knock, Custom }
    enum CardScreen { Active, Main }
    enum IslandMode { Off, Notch, Compact, Title }
    enum IslandInGame { Hide, Show, Playing }
    enum IslandClock { Off, Time, Date }      // on the closed island while nothing plays; Date: time and date

    /// <summary>What to do with one app's notifications.</summary>
    class AppRule
    {
        public string Id;
        public string Name = "";
        public bool On = true;
        public AlertLevel Alert = AlertLevel.Full;
        public SoundKind? Sound;     // null: the same as everywhere
        public bool Direct = true;   // messages from a person
        public bool Group = true;    // group chats, server channels
        public bool Calls = true;
        public List<string> Only = new List<string>();   // if not empty: show nobody else
        public List<string> Hide = new List<string>();
        public SortedDictionary<string, bool> Sites = new SortedDictionary<string, bool>(StringComparer.OrdinalIgnoreCase);

        public AppRule Clone()
        {
            var r = (AppRule)MemberwiseClone();
            r.Only = new List<string>(Only);
            r.Hide = new List<string>(Hide);
            r.Sites = new SortedDictionary<string, bool>(Sites, StringComparer.OrdinalIgnoreCase);
            return r;
        }
    }

    /// <summary>
    /// User settings, stored as a plain INI file so it can be read and edited by hand.
    /// The UI owns one instance; other threads only ever get a Clone().
    /// </summary>
    class Settings
    {
        public string Language = "auto";
        public string Theme = "auto";    // settings window: auto, light, dark
        public bool OnlyInGame = false;
        public CardPosition Position = CardPosition.Bottom;
        public CardScreen Screen = CardScreen.Active;     // with more than one screen
        public CardContent Content = CardContent.Sender;
        public CardStyle Style = CardStyle.Glass;
        public int Size = 1;             // 0 small, 1 normal, 2 large
        public int Seconds = 6;
        public int Edge = 2;             // 0 off, 1 light, 2 medium, 3 strong
        public bool Badge = true;
        public bool ClickOpens = true;   // a click on the card opens the notification
        public bool HideFromCapture = true;
        public bool HideCallWindow = true;   // while a call rings on our card, WhatsApp's own ring window stays out of sight
        public SoundKind Sound = SoundKind.Bell;
        public int Volume = 70;          // percent
        public string SoundFile = "";
        public bool Quiet = false;       // quiet hours: only important people get through
        public int QuietFrom = 23 * 60, QuietTo = 8 * 60;      // minutes after midnight
        public List<string> Vip = new List<string>();
        public IslandMode Island = IslandMode.Notch;     // the small bar at the top centre, see IslandForm
        public bool IslandMedia = true, IslandDiscord = true, IslandHub = true;
        public SortedDictionary<string, bool> IslandPages = new SortedDictionary<string, bool>(StringComparer.Ordinal);      // the other pages of the island that were switched by the user, by key; see PageOn
        public IslandClock IslandClock = IslandClock.Time;
        public bool ClipboardKeep = false;     // the clipboard page's list is also saved, encrypted; the page itself is a PageOn
        public bool IslandHover = false;       // opens when the mouse rests on it, not only on a click
        public IslandInGame IslandGame = IslandInGame.Hide;     // over a game or video that fills the screen
        // The island's short messages, see StatusFlash. Lock keys are off: for them Windows sends the app every key press
        public bool IslandSound = true, IslandMic = true, IslandLocks = false, IslandBattery = true, IslandBrightness = true;
        public string DiscordId = "";          // the user's own Discord application; not a secret (the secret is in DiscordVault, never here)
        public bool Internet = true;           // off: nothing goes online, see Net
        public bool InternetDamaged = false;   // it is off because the file was damaged: said in the settings until the switch is touched
        public UpdateMode Updates = UpdateMode.Tell;     // new versions of the app
        public string WeatherName = "", WeatherArea = "", WeatherLat = "", WeatherLon = "";      // the place of the weather page; never to the log

        /// <summary>null: none chosen.</summary>
        public WeatherPlace Weather
        {
            get
            {
                double lat, lon;
                if (WeatherName.Length == 0 || !double.TryParse(WeatherLat, NumberStyles.Float, CultureInfo.InvariantCulture, out lat) || !(Math.Abs(lat) <= 90)
                    || !double.TryParse(WeatherLon, NumberStyles.Float, CultureInfo.InvariantCulture, out lon) || !(Math.Abs(lon) <= 180)) return null;
                return new WeatherPlace(WeatherName, WeatherArea, lat, lon);
            }
            set
            {
                WeatherName = value == null ? "" : value.Name; WeatherArea = value == null ? "" : value.Area;
                WeatherLat = value == null ? "" : WeatherData.Number(value.Lat); WeatherLon = value == null ? "" : WeatherData.Number(value.Lon);
            }
        }
        public bool Dock = false;              // the strip of app icons at the bottom, see DockForm
        public DockMode DockMode = DockMode.Auto;
        public int DockSize = 1;               // 0 small, 1 medium, 2 large
        public List<DockPin> DockPins = new List<DockPin>();      // in order; a pin is never changed, only replaced
        public Dictionary<string, AppRule> Apps = new Dictionary<string, AppRule>(StringComparer.OrdinalIgnoreCase);

        /// <summary>The file is there and could not be read: these are stand-ins, and nothing may be written or erased because of them.</summary>
        public bool Unread;
        /// <summary>The file was found damaged: stored data is not erased for the defaults that took its place, until the page is switched off by hand.</summary>
        public bool KeepStored;

        public static string Dir
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "BetterNotifications"); }
        }
        public static string FilePath { get { return Path.Combine(Dir, "settings.ini"); } }

        public Settings Clone()
        {
            var c = (Settings)MemberwiseClone();
            c.Vip = new List<string>(Vip);
            c.DockPins = new List<DockPin>(DockPins);
            c.IslandPages = new SortedDictionary<string, bool>(IslandPages, StringComparer.Ordinal);
            c.Apps = new Dictionary<string, AppRule>(StringComparer.OrdinalIgnoreCase);
            foreach (var kv in Apps) c.Apps[kv.Key] = kv.Value.Clone();
            return c;
        }

        /// <summary>The rule for an app; unknown apps get the default for their kind (not stored).</summary>
        public AppRule RuleFor(string id, string name)
        {
            AppRule r;
            if (Apps.TryGetValue(id, out r)) return r;
            return DefaultRule(id, name);
        }

        public static AppRule DefaultRule(string id, string name)
        {
            var kind = AppCatalog.KindOf(id);
            // Browsers start on, but each site inside them has its own switch.
            return new AppRule { Id = id, Name = name ?? "", On = kind != AppKind.Other };
        }

        /// <summary>Whether a page of the island is switched on. The first three have fields of their own, from before there were more.</summary>
        public bool PageOn(PanelInfo page)
        {
            string key = page.Key;
            if (key == "media") return IslandMedia;
            if (key == "discord") return IslandDiscord;
            if (key == "hub") return IslandHub;
            bool on;
            return IslandPages.TryGetValue(key, out on) ? on : page.OnByDefault;
        }

        public void SetPage(string key, bool on)
        {
            if (key == "media") IslandMedia = on;
            else if (key == "discord") IslandDiscord = on;
            else if (key == "hub") IslandHub = on;
            else if (IslandPanels.ValidKey(key)) IslandPages[key] = on;
        }

        public SoundKind SoundFor(string id)
        {
            AppRule r;
            return Apps.TryGetValue(id, out r) && r.Sound.HasValue ? r.Sound.Value : Sound;
        }

        /// <summary>The hours may run past midnight. The end is no longer quiet; the same start and end means no quiet hours at all.</summary>
        public bool IsQuiet(DateTime now)
        {
            if (!Quiet || QuietFrom == QuietTo) return false;
            int m = now.Hour * 60 + now.Minute;
            return QuietFrom < QuietTo ? m >= QuietFrom && m < QuietTo : m >= QuietFrom || m < QuietTo;
        }

        // ------------------------------------------------------------------ load / save

        /// <summary>A choice made by hand. Switched off, nothing that was stored stays, what a damaged file left too.</summary>
        public void TurnClipboardPage(bool on)
        {
            if (!on && PageOn(IslandPanels.Find("clipboard"))) KeepStored = false;
            SetPage("clipboard", on);
        }

        public void TurnClipboardKeep(bool on)
        {
            if (!on && ClipboardKeep) KeepStored = false;
            ClipboardKeep = on;
        }

        const string StandIns = "# stand-ins\n";      // first line of a message about settings that were not read; never in the file

        /// <summary>What the tray and the settings window send each other.</summary>
        public string ForWindow() { return (Unread ? StandIns : "") + Serialize(); }

        /// <summary>What holds after a change from the settings window, or null if it is refused: nothing is changed by or on stand-ins.</summary>
        public static Settings Take(Settings current, string fromWindow)
        {
            if (current.Unread || fromWindow.StartsWith(StandIns, StringComparison.Ordinal)) return null;
            var s = Parse(fromWindow);
            var page = IslandPanels.Find("clipboard");
            s.KeepStored = current.KeepStored && s.KeepStored      // the window may drop it, never bring it back
                && !(current.PageOn(page) && !s.PageOn(page)) && !(current.ClipboardKeep && !s.ClipboardKeep);
            return s;
        }

        /// <returns>the settings from the file, if ours are stand-ins and it can be read now; else null</returns>
        public static Settings Reread(Settings current, string path = null)
        {
            if (!current.Unread) return null;
            var read = Load(path, true);
            return read.Unread ? null : read;
        }

        public static Settings Load(string path = null, bool quiet = false)
        {
            string file = path ?? FilePath;
            try
            {
                if (File.Exists(file))
                {
                    int known;
                    var text = File.ReadAllText(file, Encoding.UTF8);
                    bool zeros = text.IndexOf('\0') >= 0;       // a write cut off by a power cut, maybe only in part
                    if (zeros) text = WhatHolds(text);
                    var s = Parse(text, out known);
                    if (known == 0) return Damaged(file);      // zeros, empty, rubbish
                    if (zeros)
                    {
                        Damaged(file); s.KeepStored = true;      // what could be read holds
                        if (!Array.Exists(text.Split('\n'), l => l.TrimStart('\uFEFF', ' ').StartsWith("Internet=", StringComparison.OrdinalIgnoreCase))) { s.Internet = false; s.InternetDamaged = true; }
                    }
                    return s;
                }
                return MigrateOld() ?? new Settings();
            }
            catch (Exception ex)
            {
                bool held = ex is IOException || ex is UnauthorizedAccessException;
                if (!held || !quiet) Log.Write("Settings could not be read: " + ex.GetType().Name);
                return held ? new Settings { Unread = true, Internet = false } : Damaged(file);      // not online until we know that we may
            }
        }

        /// <summary>Keeps a copy of what was there; returns defaults, saved like any others. No secret is ever in the file.</summary>
        static Settings Damaged(string file)
        {
            Log.Write("The settings file is damaged; defaults apply to what could not be read.");
            try { if (!File.Exists(file + ".bad")) File.Copy(file, file + ".bad"); }
            catch (Exception ex) { Log.Write("No copy of it could be kept: " + ex.GetType().Name); }
            return new Settings { KeepStored = true, Internet = false, InternetDamaged = true };       // it may have been switched off
        }

        /// <summary>
        /// The lines without NULs. A lost line may have been the header of an app, and its rows would then count for the app above:
        /// once among the apps, what follows a lost line is left out up to the next header.
        /// </summary>
        static string WhatHolds(string text)
        {
            var kept = new List<string>();
            bool apps = false, lost = false;
            foreach (var raw in text.Split('\n'))
            {
                if (raw.IndexOf('\0') >= 0) { lost = apps; continue; }
                var line = raw.Trim().TrimStart('\uFEFF');
                if (line.Length > 1 && line[0] == '[' && line[line.Length - 1] == ']') { apps = true; lost = false; }
                if (!lost) kept.Add(raw);
            }
            return string.Join("\n", kept);
        }

        public static Settings Parse(string text) { int known; return Parse(text, out known); }

        /// <param name="known">how many settings of ours it held</param>
        static Settings Parse(string text, out int known)
        {
            known = 0;
            var s = new Settings { Unread = text.StartsWith(StandIns, StringComparison.Ordinal) };
            AppRule app = null;
            bool clock = false, notch = false;
            foreach (var raw in text.Split('\n'))
            {
                var line = raw.Trim().TrimStart('\uFEFF');
                if (line.Length == 0 || line[0] == '#' || line[0] == ';') continue;
                if (line[0] == '[' && line[line.Length - 1] == ']')
                {
                    string sec = line.Substring(1, line.Length - 2);
                    app = null;
                    if (sec.StartsWith("app ", StringComparison.OrdinalIgnoreCase) && sec.Length > 4)
                    {
                        string id = sec.Substring(4).Trim();
                        app = DefaultRule(id, "");
                        s.Apps[id] = app;
                    }
                    continue;
                }
                int eq = line.IndexOf('=');
                if (eq <= 0) continue;
                string k = line.Substring(0, eq).Trim(), v = line.Substring(eq + 1).Trim();
                if (app != null) { SetApp(app, k, v); continue; }
                if (s.Set(k, v)) known++;
                if (k.Equals("IslandClock", StringComparison.OrdinalIgnoreCase)) clock = true;
                if (k.Equals("Island", StringComparison.OrdinalIgnoreCase)) notch = v.Equals("Notch", StringComparison.OrdinalIgnoreCase);
            }
            if (!clock && notch) s.IslandClock = IslandClock.Off;       // from before there was a clock: who chose the bare notch keeps it
            return s;
        }

        bool Set(string k, string v)
        {
            if (k.StartsWith("IslandPage.", StringComparison.OrdinalIgnoreCase)) { SetPage(k.Substring(11).ToLowerInvariant(), Bool(v, false)); return true; }      // also pages this version does not know: they are kept
            switch (k.ToLowerInvariant())
            {
                case "language": Language = v.Length > 0 ? v : "auto"; break;
                case "theme": Theme = v.ToLowerInvariant() == "light" || v.ToLowerInvariant() == "dark" ? v.ToLowerInvariant() : "auto"; break;
                case "onlyingame": OnlyInGame = Bool(v, OnlyInGame); break;
                case "position": Position = Enum_(v, Position); break;
                case "screen": Screen = Enum_(v, Screen); break;
                case "content": Content = Enum_(v, Content); break;
                case "style": Style = Enum_(v, Style); break;
                case "size": Size = Int(v, Size, 0, 2); break;
                case "seconds": Seconds = Int(v, Seconds, 2, 60); break;
                case "edge": Edge = Int(v, Edge, 0, 3); break;
                case "badge": Badge = Bool(v, Badge); break;
                case "clickopens": ClickOpens = Bool(v, ClickOpens); break;
                case "hidefromcapture": HideFromCapture = Bool(v, HideFromCapture); break;
                case "hidecallwindow": HideCallWindow = Bool(v, HideCallWindow); break;
                case "sound": Sound = Enum_(v, Sound); break;
                case "volume": Volume = Int(v, Volume, 0, 100); break;
                case "soundfile": SoundFile = v; break;
                case "quiet": Quiet = Bool(v, Quiet); break;
                case "quietfrom": QuietFrom = Clock(v, QuietFrom); break;
                case "quietto": QuietTo = Clock(v, QuietTo); break;
                case "important": Vip = SplitNames(v); break;
                case "island": Island = Enum_(v, Island); break;
                case "islandmedia": IslandMedia = Bool(v, IslandMedia); break;
                case "islanddiscord": IslandDiscord = Bool(v, IslandDiscord); break;
                case "islandhub": IslandHub = Bool(v, IslandHub); break;
                case "clipboardkeep": ClipboardKeep = Bool(v, ClipboardKeep); break;
                case "islandclock": IslandClock = Enum_(v, IslandClock); break;
                case "islandhover": IslandHover = Bool(v, IslandHover); break;
                case "islandgame": IslandGame = Enum_(v, IslandGame); break;
                case "islandsound": IslandSound = Bool(v, IslandSound); break;
                case "islandmic": IslandMic = Bool(v, IslandMic); break;
                case "islandlocks": IslandLocks = Bool(v, IslandLocks); break;
                case "islandbattery": IslandBattery = Bool(v, IslandBattery); break;
                case "islandbrightness": IslandBrightness = Bool(v, IslandBrightness); break;
                case "internet": Internet = Bool(v, Internet); break;
                case "updates": Updates = Enum_(v, Updates); break;
                case "internetdamaged": InternetDamaged = Bool(v, InternetDamaged); break;
                case "weatherplace": WeatherName = v; break;
                case "weatherarea": WeatherArea = v; break;
                case "weatherlat": WeatherLat = v; break;
                case "weatherlon": WeatherLon = v; break;
                case "discordid": DiscordId = DiscordLink.ValidId(v) ? v : ""; break;
                case "dock": Dock = Bool(v, Dock); break;
                case "dockmode": DockMode = Enum_(v, DockMode); break;
                case "docksize": DockSize = Int(v, DockSize, 0, 2); break;
                case "dockpin": { var pin = DockPin.Parse(v); if (pin != null && DockPins.Count < DockService.MostPins && !DockPins.Exists(pin.Same)) DockPins.Add(pin); break; }
                case "keepstored": KeepStored = Bool(v, KeepStored); break;
                default: return false;
            }
            return true;
        }

        static void SetApp(AppRule a, string k, string v)
        {
            if (k.StartsWith("Site.", StringComparison.OrdinalIgnoreCase)) { a.Sites[k.Substring(5)] = Bool(v, false); return; }
            switch (k.ToLowerInvariant())
            {
                case "name": a.Name = v; break;
                case "on": a.On = Bool(v, a.On); break;
                case "alert": a.Alert = Enum_(v, a.Alert); break;
                case "sound": { SoundKind own; a.Sound = Enum.TryParse(v, true, out own) && Enum.IsDefined(typeof(SoundKind), own) ? own : (SoundKind?)null; break; }     // "Default" is none of them
                case "direct": a.Direct = Bool(v, a.Direct); break;
                case "group": a.Group = Bool(v, a.Group); break;
                case "calls": a.Calls = Bool(v, a.Calls); break;
                case "only": a.Only = SplitNames(v); break;
                case "hide": a.Hide = SplitNames(v); break;
            }
        }

        public string Serialize()
        {
            var sb = new StringBuilder();
            sb.AppendLine("# Better Notifications settings");
            sb.AppendLine("Language=" + Language);
            sb.AppendLine("Theme=" + Theme);
            sb.AppendLine("OnlyInGame=" + B(OnlyInGame));
            sb.AppendLine("Position=" + Position);
            sb.AppendLine("Screen=" + Screen);
            sb.AppendLine("Content=" + Content);
            sb.AppendLine("Style=" + Style);
            sb.AppendLine("Size=" + Size);
            sb.AppendLine("Seconds=" + Seconds);
            sb.AppendLine("Edge=" + Edge);
            sb.AppendLine("Badge=" + B(Badge));
            sb.AppendLine("ClickOpens=" + B(ClickOpens));
            sb.AppendLine("HideFromCapture=" + B(HideFromCapture));
            sb.AppendLine("HideCallWindow=" + B(HideCallWindow));
            if (KeepStored) sb.AppendLine("KeepStored=1");
            sb.AppendLine("Sound=" + Sound);
            sb.AppendLine("Volume=" + Volume);
            sb.AppendLine("SoundFile=" + SoundFile);
            sb.AppendLine("Quiet=" + B(Quiet));
            sb.AppendLine("QuietFrom=" + Clock(QuietFrom));
            sb.AppendLine("QuietTo=" + Clock(QuietTo));
            sb.AppendLine("Important=" + string.Join(", ", Vip));
            sb.AppendLine("Island=" + Island);
            sb.AppendLine("IslandMedia=" + B(IslandMedia));
            sb.AppendLine("IslandDiscord=" + B(IslandDiscord));
            sb.AppendLine("IslandHub=" + B(IslandHub));
            foreach (var p in IslandPages) sb.AppendLine("IslandPage." + p.Key + "=" + B(p.Value));
            sb.AppendLine("IslandClock=" + IslandClock);
            sb.AppendLine("ClipboardKeep=" + B(ClipboardKeep));
            sb.AppendLine("IslandHover=" + B(IslandHover));
            sb.AppendLine("IslandGame=" + IslandGame);
            sb.AppendLine("IslandSound=" + B(IslandSound));
            sb.AppendLine("IslandMic=" + B(IslandMic));
            sb.AppendLine("IslandLocks=" + B(IslandLocks));
            sb.AppendLine("IslandBattery=" + B(IslandBattery));
            sb.AppendLine("IslandBrightness=" + B(IslandBrightness));
            sb.AppendLine("DiscordId=" + DiscordId);
            sb.AppendLine("Internet=" + B(Internet));
            sb.AppendLine("Updates=" + Updates);
            if (InternetDamaged) sb.AppendLine("InternetDamaged=1");
            if (Weather != null)
            {
                sb.AppendLine("WeatherPlace=" + Weather.Name);
                sb.AppendLine("WeatherArea=" + Weather.Area);
                sb.AppendLine("WeatherLat=" + WeatherData.Number(Weather.Lat));
                sb.AppendLine("WeatherLon=" + WeatherData.Number(Weather.Lon));
            }
            sb.AppendLine("Dock=" + B(Dock));
            sb.AppendLine("DockMode=" + DockMode);
            sb.AppendLine("DockSize=" + DockSize);
            foreach (var p in DockPins) sb.AppendLine("DockPin=" + p.Line());
            foreach (var a in Apps.Values)
            {
                sb.AppendLine();
                sb.AppendLine("[app " + a.Id + "]");
                sb.AppendLine("Name=" + OneLine(a.Name));
                sb.AppendLine("On=" + B(a.On));
                sb.AppendLine("Alert=" + a.Alert);
                sb.AppendLine("Sound=" + (a.Sound.HasValue ? a.Sound.Value.ToString() : "Default"));
                sb.AppendLine("Direct=" + B(a.Direct));
                sb.AppendLine("Group=" + B(a.Group));
                sb.AppendLine("Calls=" + B(a.Calls));
                sb.AppendLine("Only=" + string.Join(", ", a.Only));
                sb.AppendLine("Hide=" + string.Join(", ", a.Hide));
                foreach (var site in a.Sites) sb.AppendLine("Site." + site.Key + "=" + B(site.Value));
            }
            return sb.ToString();
        }

        public void Save(string path = null)
        {
            if (Unread) return;      // never over a file that was not read
            try
            {
                string file = path ?? FilePath;
                Directory.CreateDirectory(Path.GetDirectoryName(file));
                // Write next to the old file first, so a crash never leaves half a settings file.
                string tmp = file + ".tmp";
                File.WriteAllText(tmp, Serialize(), new UTF8Encoding(true));
                if (File.Exists(file)) File.Replace(tmp, file, null);
                else File.Move(tmp, file);
            }
            catch (Exception ex) { Log.Write("Settings could not be saved: " + ex.GetType().Name); }
        }

        // ------------------------------------------------------------------ upgrade from the first version ("Fisilti")

        static Settings MigrateOld()
        {
            string old = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), @"Fisilti\ayarlar.ini");
            if (!File.Exists(old)) return null;
            var s = FromOld(File.ReadAllText(old, Encoding.UTF8));
            Log.Write("Settings carried over from the previous version.");
            return s;
        }

        public static Settings FromOld(string text)
        {
            var s = new Settings();
            bool only = false, edge = true, sound = true; int strength = 1;
            foreach (var raw in text.Split('\n'))
            {
                var line = raw.Trim();
                int eq = line.IndexOf('=');
                if (eq <= 0 || line[0] == '#') continue;
                string v = line.Substring(eq + 1).Trim();
                switch (line.Substring(0, eq).Trim().ToLowerInvariant())
                {
                    case "kisiler": s.Vip = SplitNames(v); break;
                    case "sadecekisiler": only = Bool(v, false); break;
                    case "yayinkorumasi": s.HideFromCapture = Bool(v, true); break;
                    case "ses": sound = Bool(v, true); break;
                    case "sesdosyasi": s.SoundFile = v; break;
                    case "rozet": s.Badge = Bool(v, true); break;
                    case "kenarefekti": edge = Bool(v, true); break;
                    case "efektgucu": strength = Int(v, 1, 0, 2); break;
                    case "sure": s.Seconds = Int(v, s.Seconds, 2, 60); break;
                    case "konum":
                        if (v == "UstOrta") s.Position = CardPosition.Top;
                        else if (v == "UstSag") s.Position = CardPosition.TopRight;
                        else if (v == "UstSol") s.Position = CardPosition.TopLeft;
                        break;
                }
            }
            s.Edge = edge ? strength + 1 : 0;
            s.Sound = !sound ? SoundKind.Off : s.SoundFile.Length > 0 ? SoundKind.Custom : SoundKind.Bell;
            if (only && s.Vip.Count > 0)
            {
                var wa = DefaultRule(AppCatalog.WhatsAppId, "WhatsApp");
                wa.Only = new List<string>(s.Vip);
                s.Apps[wa.Id] = wa;
            }
            return s;
        }

        // ------------------------------------------------------------------ helpers

        public static List<string> SplitNames(string v)
        {
            var list = new List<string>();
            foreach (var part in (v ?? "").Split(new[] { ',', ';', '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries))
            {
                var t = part.Trim();
                if (t.Length > 0 && !list.Contains(t)) list.Add(t);
            }
            return list;
        }

        static string OneLine(string s) { return (s ?? "").Replace('\r', ' ').Replace('\n', ' '); }
        static string B(bool b) { return b ? "1" : "0"; }
        static bool Bool(string v, bool def)
        {
            v = v.Trim().ToLowerInvariant();
            if (v == "1" || v == "true" || v == "on" || v == "yes") return true;
            if (v == "0" || v == "false" || v == "off" || v == "no") return false;
            return def;
        }
        static string Clock(int minutes) { return (minutes / 60).ToString("00") + ":" + (minutes % 60).ToString("00"); }
        static int Clock(string v, int def)
        {
            DateTime t;
            return DateTime.TryParseExact(v, "H:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out t) ? t.Hour * 60 + t.Minute : def;
        }
        static int Int(string v, int def, int min, int max)
        {
            int n;
            return int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out n) ? Math.Max(min, Math.Min(max, n)) : def;
        }
        static T Enum_<T>(string v, T def) where T : struct
        {
            T r;
            return Enum.TryParse(v, true, out r) && Enum.IsDefined(typeof(T), r) ? r : def;
        }

        // ------------------------------------------------------------------ start with Windows

        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        const string RunName = "BetterNotifications";

        internal static string RunCommand(string self) { return "\"" + UpdateFiles.RealExe(self) + "\""; }

        public static bool Autostart
        {
            get
            {
                try { using (var k = Registry.CurrentUser.OpenSubKey(RunKey)) return k != null && k.GetValue(RunName) != null; }
                catch { return false; }
            }
            set
            {
                try
                {
                    using (var k = Registry.CurrentUser.CreateSubKey(RunKey))
                    {
                        if (value) k.SetValue(RunName, RunCommand(UpdateFiles.Self));
                        else k.DeleteValue(RunName, false);
                    }
                }
                catch (Exception ex) { Log.Write("Start with Windows could not be changed: " + ex.GetType().Name); }
            }
        }

        /// <summary>If the old version, or this one before its file was moved, starts with Windows, start this file instead.</summary>
        public static void MigrateAutostart()
        {
            try
            {
                using (var k = Registry.CurrentUser.CreateSubKey(RunKey))
                {
                    var here = k.GetValue(RunName) as string;
                    bool moved = here != null && !File.Exists(here.Trim('"'));
                    if (k.GetValue("Fisilti") == null && !moved) return;
                    k.DeleteValue("Fisilti", false);
                }
                Autostart = true;
            }
            catch (Exception ex) { Log.Write("Old autostart entry could not be moved: " + ex.GetType().Name); }
        }
    }

    static class Log
    {
        static readonly object Gate = new object();
        internal static string Folder = null;      // the tests point this elsewhere
        public static string FilePath { get { return Path.Combine(Folder ?? Settings.Dir, "log.txt"); } }

        /// <summary>An exception without its message, which may hold a text or a name: the kinds of it and the methods it went through.</summary>
        public static string Describe(Exception e)
        {
            var sb = new StringBuilder();
            for (int depth = 0; e != null && depth < 5; e = e.InnerException, depth++)
            {
                if (depth > 0) sb.Append(" <- ");
                sb.Append(e.GetType().Name);
                var frames = new System.Diagnostics.StackTrace(e, false).GetFrames();
                if (frames == null) continue;
                for (int i = 0; i < frames.Length && i < 20; i++)
                {
                    var m = frames[i].GetMethod();
                    if (m != null) sb.Append(i == 0 ? " in " : " < ").Append(m.DeclaringType == null ? "" : m.DeclaringType.Name + ".").Append(m.Name);
                }
            }
            return sb.ToString();
        }

        // Privacy: never write message text or people's names here.
        public static void Write(string msg)
        {
            try
            {
                // Windows folder names often contain the person's own name
                msg = msg.Replace(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "~");
                lock (Gate)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
                    var fi = new FileInfo(FilePath);
                    if (fi.Exists && fi.Length > 512 * 1024) fi.Delete();
                    File.AppendAllText(FilePath, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + "  " + msg + Environment.NewLine, Encoding.UTF8);
                }
            }
            catch { }
        }
    }
}
