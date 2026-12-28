using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml;

namespace BetterNotifications
{
    enum ToastKind { Direct, Group, Call, Other }

    /// <summary>One notification, reduced to what we need. Built from the XML the sending app gave to Windows.</summary>
    class Toast
    {
        public uint Id;
        public string AppId = "";
        public string AppName = "";
        public string Host = "";        // web site, for browser notifications
        public string Title = "";       // person, group or channel
        public string Sender = "";      // who wrote, inside a group
        public string Body = "";
        public ToastKind Kind = ToastKind.Other;
        public string ImageSrc = "";
        public string Launch = "";      // what the app wants back when the notification is clicked
        public bool Protocol;           // Launch is a link
        public string Tag = "", Group = "";
        public bool Ringing;            // a call that has not been answered yet
        public bool Skip;               // not worth an alert (e.g. "call answered on another device")
        public bool FromWindow;         // a call that was found in WhatsApp's own ring window, see CallWindow
        public bool Buttons;            // the card can answer and decline it
        public double AgeSeconds;
        public int Count = 1;           // unread from the same source
        public AlertLevel Alert = AlertLevel.Full;
        public bool Important;          // from someone on the list of important people
        public string Own, OwnAlone;    // a card of the app itself (a reminder): its second line, and the one when no name may be shown
        public string Page;             // of such a card: the settings page a click opens

        /// <summary>The name shown to the user as the source: "WhatsApp", "youtube.com".</summary>
        public string Source
        {
            get
            {
                string known = AppCatalog.SiteName(Host);
                if (known != null) return known;
                return Host.Length > 0 ? Host : AppName;
            }
        }
        public string CountKey { get { return AppId + "|" + Host + "|" + Title; } }
    }

    static class ToastParser
    {
        static readonly Regex UrlHost = new Regex(@"https?://([^/|#?\s:]+)", RegexOptions.IgnoreCase);
        static readonly Regex DiscordChannel = new Regex(@"^(.+?) \((#[^,)]+)(?:, .+)?\)$");

        /// <param name="xml">toast XML, or null if it could not be read</param>
        /// <param name="tag">toast tag, or null</param>
        /// <param name="apiTexts">texts from the notification API, used when there is no XML</param>
        public static Toast Parse(uint id, string appId, string appName, string xml, string tag, IList<string> apiTexts)
        {
            var t = new Toast { Id = id, AppId = appId ?? "", AppName = appName ?? "", Tag = tag ?? "" };
            string launch = "", scenario = "", attribution = "", actions = "";
            var texts = new List<string>();

            if (!string.IsNullOrEmpty(xml))
            {
                try
                {
                    var doc = new XmlDocument { XmlResolver = null };
                    using (var r = XmlReader.Create(new System.IO.StringReader(xml.Trim('\0', ' ', '\r', '\n', '\uFEFF')),
                        new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, CheckCharacters = false }))
                        doc.Load(r);
                    var root = doc.DocumentElement;
                    t.Launch = launch = root.GetAttribute("launch");
                    t.Protocol = root.GetAttribute("activationType") == "protocol";
                    scenario = root.GetAttribute("scenario");
                    foreach (XmlElement e in root.GetElementsByTagName("text"))
                    {
                        string v = CleanText(e.InnerText);
                        if (v.Length == 0) continue;
                        if (e.GetAttribute("placement") == "attribution") { attribution = v; continue; }
                        // Text inside a group is a footer ("3 unread messages"), not the message
                        if (e.ParentNode != null && e.ParentNode.Name == "binding") texts.Add(v);
                    }
                    foreach (XmlElement e in root.GetElementsByTagName("image"))
                    {
                        string src = e.GetAttribute("src");
                        if (src.Length == 0) continue;
                        if (e.GetAttribute("placement") == "appLogoOverride") { t.ImageSrc = src; break; }
                        if (t.ImageSrc.Length == 0 && e.GetAttribute("placement").Length == 0) t.ImageSrc = src;
                    }
                    foreach (XmlElement e in root.GetElementsByTagName("action")) actions += " " + e.GetAttribute("arguments");
                }
                catch (XmlException) { texts.Clear(); }
            }
            if (texts.Count == 0 && apiTexts != null)
                foreach (var a in apiTexts) { string v = CleanText(a); if (v.Length > 0) texts.Add(v); }

            if (texts.Count > 0) t.Title = texts[0];
            if (texts.Count > 1) t.Body = string.Join("\n", texts.GetRange(1, texts.Count - 1).ToArray());

            if (AppCatalog.KindOf(t.AppId) == AppKind.Browser) t.Host = FindHost(launch, attribution);

            if (AppCatalog.IsWhatsApp(t.AppId) || t.Host == "web.whatsapp.com")
                ReadWhatsApp(t, launch, actions, scenario, tag ?? "");
            else if (AppCatalog.IsDiscord(t.AppId) || AppCatalog.SiteName(t.Host) == "Discord")
                ReadDiscord(t);
            if (scenario == "incomingCall") t.Kind = ToastKind.Call;
            t.Ringing = t.Kind == ToastKind.Call && !t.Skip && (scenario == "incomingCall" || t.Tag.IndexOf("Incoming", StringComparison.OrdinalIgnoreCase) >= 0);
            return t;
        }

        static string FindHost(string launch, string attribution)
        {
            var m = UrlHost.Match(launch);
            string h = m.Success ? m.Groups[1].Value : attribution;
            h = h.Trim().ToLowerInvariant();
            if (h.IndexOf(' ') >= 0 || h.IndexOf('.') < 0) return "";
            return h.StartsWith("www.") ? h.Substring(4) : h;
        }

        static void ReadWhatsApp(Toast t, string launch, string actions, string scenario, string tag)
        {
            string l = Uri.UnescapeDataString(launch);
            if (tag.IndexOf("Elsewhere", StringComparison.Ordinal) >= 0) { t.Kind = ToastKind.Call; t.Skip = true; return; }
            if (scenario == "incomingCall" || tag.StartsWith("VoipToast", StringComparison.Ordinal)
                || actions.IndexOf("Voip", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                t.Kind = ToastKind.Call;
                return;
            }
            // The chat id is part of the launch data: ...@g.us is always a group, ...@lid / @c.us a person
            bool message = l.IndexOf('@') >= 0;
            if (l.IndexOf("@g.us", StringComparison.OrdinalIgnoreCase) >= 0 || l.IndexOf("@newsletter", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                t.Kind = ToastKind.Group;
                SplitSender(t);
            }
            else t.Kind = message ? ToastKind.Direct : ToastKind.Other;
        }

        static void ReadDiscord(Toast t)
        {
            var m = DiscordChannel.Match(t.Title);
            if (!m.Success) { t.Kind = ToastKind.Direct; return; }
            t.Kind = ToastKind.Group;
            t.Sender = m.Groups[1].Value;
            t.Title = m.Groups[2].Value;
        }

        /// <summary>Group messages read "Name: message"; split them.</summary>
        static void SplitSender(Toast t)
        {
            int c = t.Body.IndexOf(": ", StringComparison.Ordinal);
            int nl = t.Body.IndexOf('\n');
            if (c <= 0 || c > 60 || (nl >= 0 && nl < c)) return;
            t.Sender = t.Body.Substring(0, c).Trim();
            t.Body = t.Body.Substring(c + 2).Trim();
        }

        /// <summary>Removes the invisible direction marks some apps wrap names in.</summary>
        internal static string CleanText(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            var sb = new System.Text.StringBuilder(s.Length);
            foreach (char ch in s)
                if (!((ch >= '\u2066' && ch <= '\u2069') || (ch >= '\u202A' && ch <= '\u202E') || ch == '\u200E' || ch == '\u200F')) sb.Append(ch);
            return sb.ToString().Trim();
        }
    }

    static class Filter
    {
        static readonly CompareInfo Cmp = CultureInfo.GetCultureInfo("tr-TR").CompareInfo;
        static readonly CompareInfo Inv = CultureInfo.InvariantCulture.CompareInfo;

        /// <summary>Returns null if the notification should be shown (and sets its alert level), otherwise the reason it is hidden.</summary>
        public static string Check(Settings s, Toast t)
        {
            if (t.Skip) return "not an alert";
            if (t.Title.Length == 0 && t.Body.Length == 0) return "empty";
            var r = s.RuleFor(t.AppId, t.AppName);
            if (!r.On) return "app off";
            if (t.Host.Length > 0)
            {
                bool on;
                if (!r.Sites.TryGetValue(t.Host, out on)) on = AppCatalog.IsChatSite(t.Host);
                if (!on) return "site off";
            }
            else if (AppCatalog.KindOf(t.AppId) == AppKind.Browser) return "browser, unknown site";

            if (t.Kind == ToastKind.Direct && !r.Direct) return "direct messages off";
            if (t.Kind == ToastKind.Group && !r.Group) return "groups off";
            if (t.Kind == ToastKind.Call && !r.Calls) return "calls off";
            if (MatchAny(t, r.Hide)) return "on the hide list";
            if (r.Only.Count > 0 && !MatchAny(t, r.Only)) return "not on the only-show list";

            t.Important = MatchAny(t, s.Vip);
            t.Alert = t.Important ? AlertLevel.Full : r.Alert;
            return null;
        }

        static bool MatchAny(Toast t, List<string> names)
        {
            foreach (var n in names) if (Has(t.Title, n) || Has(t.Sender, n)) return true;
            return false;
        }

        /// <summary>Partial match that ignores case and accents. Turkish i/I rules and the common ones both count.</summary>
        internal static bool Has(string source, string value)
        {
            if (string.IsNullOrEmpty(source) || string.IsNullOrEmpty(value)) return false;
            const CompareOptions o = CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace;
            return Cmp.IndexOf(source, value, o) >= 0 || Inv.IndexOf(source, value, o) >= 0;
        }
    }
}
