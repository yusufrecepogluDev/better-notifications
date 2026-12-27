using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace BetterNotifications
{
    /// <summary>What was found in a typed line: the rest of the words, and when.</summary>
    sealed class When
    {
        public string Text = "";
        /// <summary>The moment, in UTC. Not set when only a day was asked for.</summary>
        public DateTime Utc;
        /// <summary>The same on the wall clock. For a day without a time, midnight.</summary>
        public DateTime Local;
    }

    /// <summary>
    /// Finds the time in what somebody types: "çay 10 dk sonra", "dentist tomorrow 9:30". Pure: "now" and the time zone come in.
    /// Turkish and English always work. The other languages of the app add a few simple forms of their own.
    /// Matching runs on a folded copy of the same length, so what is found can be cut out of the original.
    /// </summary>
    static class WhenText
    {
        /// <returns>null when there is no time in the line</returns>
        public static When Parse(string input, DateTime nowUtc, string lang, TimeZoneInfo zone)
        {
            var f = Find(input, nowUtc, lang, zone);
            return f.HasTime ? f.Result : null;
        }

        /// <summary>For to-dos, which have a day at most: "yarın süt al", "report friday".</summary>
        /// <returns>null when there is neither a day nor a time</returns>
        public static When ParseDay(string input, DateTime nowUtc, string lang, TimeZoneInfo zone)
        {
            var f = Find(input, nowUtc, lang, zone);
            if (f.HasTime) { f.Result.Local = f.Result.Local.Date; f.Result.Utc = default(DateTime); return f.Result; }
            return f.HasDay ? f.Result : null;
        }

        sealed class Found { public bool HasTime, HasDay; public When Result = new When(); }

        const string L = @"(?<![\p{L}\p{M}\d_'])", R = @"(?![\p{L}\p{M}\d_])";
        // Turkish case endings on a time or a day: 8'de, 9:30da, cumaya, yarına
        const string Suffix = @"(?:'?(?:de|da|te|ta|ye|ya)" + R + ")?";

        // ---- how long from now ----

        const string Number = @"(?:\d{1,5}(?:[.,]\d)?(?: bucuk)?|bir bucuk|yarim|bir|iki|uc|dort|bes|on bes|onbes|on|yirmi|otuz|kirk|half an|half a|an|a|one|two|three|four|five|ten|fifteen|twenty|thirty)";
        const string Unit = @"(?:saniye|seconds?|secs?|sn|dakika|dakka|minutes?|mins?|dak|dk|m|saat|hours?|hrs?|sa|h|gun|days?|d|hafta|weeks?|wk)";
        // a case ending may follow the unit: "5 dk'ya", "bir saate"
        const string Ending = @"(?:'?(?:ya|ye)|(?<=saat|gun)e)?";
        const string Part = "(?<n>" + Number + @") ?(?<u>" + Unit + ")(?=" + Ending + @"(?![\p{L}\p{M}]))";
        // "1h30m": the second number may touch the first unit
        const string Span = L + Part + @"(?:(?: ?, ?| ve | and | )?(?<![\d_'.,])" + Part + ")*";

        static readonly Regex[] Relative =
        {
            new Regex(Span + @"(?:'?(?:ya|ye|a|e))? (?:sonra(?:ya|da)?|icinde)" + R),
            new Regex(L + @"(?:in|after) " + Span),
            new Regex(Span + @" (?:later|from now)" + R),
            new Regex(Span + @"(?:'?(?:ya|ye)|(?<=saat|gun)e)" + R),       // "in ten minutes" said with the ending alone
            new Regex(@"^\s*" + Span + @"\s*$"),                            // nothing but "10 dk"
        };

        static readonly Dictionary<string, double> Words = new Dictionary<string, double>
        {
            { "bir bucuk", 1.5 }, { "yarim", .5 }, { "bir", 1 }, { "iki", 2 }, { "uc", 3 }, { "dort", 4 }, { "bes", 5 }, { "on bes", 15 }, { "onbes", 15 }, { "on", 10 },
            { "yirmi", 20 }, { "otuz", 30 }, { "kirk", 40 }, { "half an", .5 }, { "half a", .5 }, { "an", 1 }, { "a", 1 }, { "one", 1 }, { "two", 2 }, { "three", 3 },
            { "four", 4 }, { "five", 5 }, { "ten", 10 }, { "fifteen", 15 }, { "twenty", 20 }, { "thirty", 30 }
        };

        // ---- the other languages: minute words, hour words, day words, words before and after ----

        sealed class Tongue
        {
            public string Minutes, Hours, ShortHour, Before, After, ClockLead, ClockTail, Clock;      // ShortHour counts only after Before: "dans 2 h", while "14h" is a clock
            public bool Spaced = true;      // Chinese, Japanese and Korean put no space around words
        }

        static readonly Dictionary<string, Tongue> Tongues = new Dictionary<string, Tongue>
        {
            { "ar", new Tongue { Minutes = "دقيقة|دقائق|دقيقه", Hours = "ساعة|ساعات|ساعه", Before = "بعد", ClockLead = "(?:في )?الساعة|الساعه", Clock = @"(?:في )?(?:الساعة|الساعه) (?<h>\d{1,2})(?::(?<m>\d\d))?" } },
            { "de", new Tongue { Minutes = "minuten|minute|min", Hours = "stunden|stunde|std|h", Before = "in|nach", ClockLead = "um", ClockTail = "uhr", Clock = @"(?:um )?(?<h>\d{1,2})(?:[.:](?<m>\d\d))? ?uhr(?: (?<m>\d\d))?" } },
            { "es", new Tongue { ShortHour = "h", Minutes = "minutos|minuto|min", Hours = "horas|hora", Before = "dentro de|en", ClockLead = "a las|a la", Clock = @"(?:a las|a la) (?<h>\d{1,2})(?:[:.h](?<m>\d\d))?(?: ?h)?|(?<h>\d{1,2}) ?h(?: ?(?<m>\d\d))?" } },
            { "fr", new Tongue { ShortHour = "h", Minutes = "minutes|minute|min|mn", Hours = "heures|heure", Before = "dans", ClockLead = "à", Clock = @"(?:à )?(?<h>\d{1,2}) ?h(?: ?(?<m>\d\d))?|à (?<h>\d{1,2})(?: heures?)" } },
            { "hi", new Tongue { Minutes = "मिनट", Hours = "घंटे|घंटा|घण्टे", After = "बाद|में", ClockTail = "बजे", Clock = @"(?<h>\d{1,2})(?::(?<m>\d\d))? ?बजे" } },
            { "id", new Tongue { Minutes = "menit|mnt", Hours = "jam", Before = "dalam", After = "lagi", ClockLead = "jam|pukul", Clock = @"(?:jam|pukul) (?<h>\d{1,2})(?:[.:](?<m>\d\d))?" } },
            { "it", new Tongue { Minutes = "minuti|minuto|min", Hours = "ore|ora", Before = "tra|fra", ClockLead = "alle ore|alle", Clock = @"(?:alle ore|alle) (?<h>\d{1,2})(?:[:.](?<m>\d\d))?" } },
            { "ja", new Tongue { Minutes = "分後に|分後|分", Hours = "時間後に|時間後|時間", ClockTail = "に", Clock = @"(?<h>\d{1,2})時(?!間)(?:(?<m>\d{1,2})分)?に?", Spaced = false } },
            { "ko", new Tongue { Minutes = "분 ?후에|분 ?뒤에|분 ?후|분 ?뒤|분", Hours = "시간 ?후에|시간 ?뒤에|시간 ?후|시간 ?뒤|시간", ClockTail = "에", Clock = @"(?<h>\d{1,2}) ?시(?!간)(?: ?(?<m>\d{1,2}) ?분)?에?", Spaced = false } },
            { "pt", new Tongue { ShortHour = "h", Minutes = "minutos|minuto|min", Hours = "horas|hora", Before = "daqui a|em", ClockLead = "às|as", Clock = @"(?:às|as) (?<h>\d{1,2})(?:[:.h](?<m>\d\d))?(?: ?h)?|(?<h>\d{1,2}) ?h(?: ?(?<m>\d\d))?" } },
            { "ru", new Tongue { Minutes = "минуты|минуту|минута|минут|мин", Hours = "часов|часа|час|ч", Before = "через", ClockLead = "в", Clock = @"в (?<h>\d{1,2})(?:[:.](?<m>\d\d))?(?: час(?:ов|а)?)?" } },
            { "vi", new Tongue { Minutes = "phút", Hours = "tiếng|giờ", Before = "sau", After = "nữa|sau", ClockLead = "lúc", Clock = @"(?:lúc )?(?<h>\d{1,2}) ?(?:giờ|h)(?! ?nữa)(?: ?(?<m>\d\d))?" } },
            { "zh", new Tongue { Minutes = "分钟后|分鐘後|分钟|分鐘|分后|分", Hours = "个小时后|個小時後|小时后|小時後|个小时|個小時|小时|小時", Clock = @"(?<h>\d{1,2})[点點](?:(?<m>\d{1,2})分?)?", Spaced = false } },
        };

        // ---- days ----

        static readonly string[] Months =
        {
            "ocak|january|jan", "subat|february|feb", "mart|march|mar", "nisan|april|apr", "mayis|may", "haziran|june|jun",
            "temmuz|july|jul", "agustos|august|aug", "eylul|september|sept|sep", "ekim|october|oct", "kasim|november|nov", "aralik|december|dec"
        };
        static readonly string MonthWord = "(?<mo>" + string.Join("|", Months) + ")";
        const string DateTail = @"(?:'?(?:de|da|te|ta|ye|ya|e|a))?" + R;
        static readonly Regex Numeric = new Regex(@"(?:" + L + @"on )?(?<![\p{L}\d.,/:])(?<d>\d{1,2})(?<s>[./])(?<mo>\d{1,2})(?:\k<s>(?<y>\d{4}|\d\d))?(?![./:]?\d)" + DateTail);
        static readonly Regex[] Named =
        {
            new Regex(@"(?:" + L + @"on )?" + L + @"(?<d>\d{1,2})(?:st|nd|rd|th)? " + MonthWord + @"(?: (?<y>20\d\d))?" + DateTail),
            new Regex(@"(?:" + L + @"on )?" + L + MonthWord + @" (?<d>\d{1,2})(?:st|nd|rd|th)?(?![:.]?\d)(?:,? (?<y>20\d\d))?" + DateTail),
        };

        static readonly Regex DayWord = new Regex(L + @"(?:(?<two>obur gun|yarindan sonra|(?:the )?day after tomorrow)|(?<one>yarin(?:a|ki|da)?|tomorrow|tmrw|tmr)|(?<zero>bugun(?:e|ku)?|today)|(?<week>haftaya|gelecek hafta|next week))" + R);

        static readonly Regex Weekday = new Regex(L + @"(?:(?<pre>haftaya|gelecek hafta|next week|onumuzdeki|gelecek|bu|next|on|this) )?"
            + @"(?<w>pazartesi|sali|carsamba|persembe|cumartesi|cuma|pazar(?!a? (?:alisveris|yeri|arabasi|filesi|git|ugra))|monday|tuesday|wednesday|thursday|friday|saturday|sunday|(?<short>mon|tues|tue|wed|thurs|thur|thu|fri|sat|sun))"
            + @"(?:'?(?:ye|ya|yi|e|a))?(?: gunu(?:ne)?)?" + R);

        // ---- the clock ----

        const string AmPm = @"(?<ap>a\.m\.|p\.m\.|am|pm)(?![\p{L}\p{M}])";
        const string Half = @"(?<half> bucuk)?";
        const string Lead = @"(?:" + L + @"(?:saat|at) )?";
        const string PartOfDay = @"(?:(?:this|bu) )?(?:ogleden sonra|oglen|ogle|sabahleyin|sabah|aksamustu|aksam|gece|(?:in the )?morning|(?:in the )?afternoon|(?:in the )?evening|at night|tonight|night)";

        static readonly Regex Colon = new Regex(Lead + @"(?<![\p{L}\d:.,])(?<h>\d{1,2}):(?<m>\d\d)(?![:\d])(?: ?" + AmPm + @"|(?![a-z])|(?=')|(?=(?:de|da|te|ta|ye|ya)" + R + "))" + Suffix);
        static readonly Regex Meridiem = new Regex(Lead + @"(?<![\p{L}\d:.,])(?<h>\d{1,2})(?:[.:](?<m>\d\d))? ?" + AmPm);
        static readonly Regex Marked = new Regex(L + @"(?:saat|at) (?<h>\d{1,2})(?:[.](?<m>\d\d))?" + Half + @"(?![.,:/]?\d)(?!'?(?:inci|nci|uncu|st|nd|rd|th))(?: ?'?(?:de|da|te|ta|ye|ya))?" + R);
        static readonly Regex Ended = new Regex(@"(?<![\p{L}\d:.,/])(?<h>\d{1,2})(?:[.](?<m>\d\d))?" + Half + @"'?(?:de|da|te|ta)" + R);
        static readonly Regex AfterPart = new Regex(L + @"(?=" + PartOfDay + @" \d)(?<none>)(?<pod>" + PartOfDay + @") (?<h>\d{1,2})(?:[.](?<m>\d\d))?" + Half + @"(?![.,:/]?\d)(?: ?'?(?:de|da|te|ta|ye|ya))?" + R);
        static readonly Regex BeforePart = new Regex(@"(?<![\p{L}\d:.,/])(?<h>\d{1,2})(?= (?:tonight|in the |at night))");
        static readonly Regex Dotted = new Regex(@"(?<![\p{L}\d:.,/])(?<h>\d{1,2})\.(?<m>\d\d)(?![.,:/]?\d)(?!\s*(?:tl|lira|usd|eur|gb|mb|km|kg|cm|[$€%₺]))" + R);
        static readonly Regex Noon = new Regex(L + @"(?:at )?(?<w>noon|midnight)" + R);
        static readonly Regex PartBefore = new Regex(L + "(?<pod>" + PartOfDay + @")(?: saat| at)? ?$");
        // Turkish says the part of the day first: in "12'de öğle yemeği" it is lunch
        static readonly Regex PartAfter = new Regex(@"^ ?(?<pod>tonight|in the morning|in the afternoon|in the evening|at night)" + R);

        // ---- reading ----

        /// <summary>Lower case and without Turkish marks, so that YARIN, yarın and yarin are one word. Every character stays where it was.</summary>
        static string Fold(string s)
        {
            var b = new StringBuilder(s.Length);
            foreach (char c in s)
            {
                if (char.IsDigit(c)) b.Append((char)('0' + (int)char.GetNumericValue(c)));
                else if (char.IsWhiteSpace(c)) b.Append(' ');
                else switch (c)
                {
                    case 'İ': case 'I': case 'ı': case 'î': case 'Î': b.Append('i'); break;
                    case 'ç': case 'Ç': b.Append('c'); break;
                    case 'ğ': case 'Ğ': b.Append('g'); break;
                    case 'ö': case 'Ö': b.Append('o'); break;
                    case 'ş': case 'Ş': b.Append('s'); break;
                    case 'ü': case 'Ü': b.Append('u'); break;
                    case 'â': case 'Â': b.Append('a'); break;
                    case '：': b.Append(':'); break;
                    case '’': case '‘': case 'ʼ': case '´': b.Append('\''); break;
                    default: b.Append(char.ToLowerInvariant(c)); break;
                }
            }
            return b.ToString();
        }

        /// <summary>The folded line; what has been understood is blanked so that nothing reads it twice.</summary>
        sealed class Line
        {
            public char[] Left;
            public readonly List<KeyValuePair<int, int>> Cut = new List<KeyValuePair<int, int>>();
            public string Text { get { return new string(Left); } }
            public void Take(int from, int length)
            {
                if (length <= 0) return;
                Cut.Add(new KeyValuePair<int, int>(from, length));
                for (int i = from; i < from + length; i++) Left[i] = '\u0001';
            }
        }

        static int Num(Group g) { return g.Success ? int.Parse(g.Value, CultureInfo.InvariantCulture) : 0; }

        static Found Find(string input, DateTime nowUtc, string lang, TimeZoneInfo zone)
        {
            var found = new Found();
            input = (input ?? "").Replace("i\u0307", "i");
            try { input = input.Normalize(NormalizationForm.FormC); }
            catch (ArgumentException) { }      // half of a surrogate pair
            var line = new Line { Left = Fold(input).ToCharArray() };
            lang = (lang ?? "en").ToLowerInvariant();
            if (lang.Length > 2) lang = lang.Substring(0, 2);
            Tongue tongue;
            Tongues.TryGetValue(lang, out tongue);
            var now = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(nowUtc, DateTimeKind.Utc), zone);
            var today = now.Date;

            // 1. From now: minutes and hours are a length of time, days and weeks are a page of the calendar
            double seconds = 0;
            int days = 0;
            bool relative = (tongue != null && TongueSpan(line, tongue, out seconds)) || FromNow(line, out seconds, out days);
            if (relative && seconds > 0)
            {
                var utc = nowUtc.AddSeconds(seconds).AddDays(days);
                return Finish(found, input, line, utc, TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), zone));
            }

            // 2. A date
            DateTime? date = relative ? today.AddDays(days) : (DateTime?)null;
            bool yearly = false, weekday = false, nextWeek = false;
            if (date == null) date = Date(line, today, out yearly);

            // 3. The clock
            int hour = -1, minute = 0, shift = 0;
            bool loose = false;          // "at 6": morning or evening is open
            string pod = "";
            Clock(line, tongue, date != null || DayWord.IsMatch(line.Text) || Weekday.IsMatch(line.Text), ref hour, ref minute, ref loose, ref pod, ref shift);

            // 4. Words for a day
            if (date == null)
            {
                var m = Weekday.Matches(line.Text).Cast<Match>().FirstOrDefault(x => !x.Groups["short"].Success || Beside(line, x));
                if (m != null)
                {
                    var names = new[] { "pazar", "pazartesi", "sali", "carsamba", "persembe", "cuma", "cumartesi" };
                    var w = m.Groups["w"].Value;
                    int day = Array.IndexOf(names, w);
                    if (day < 0) day = Array.IndexOf(new[] { "sun", "mon", "tue", "wed", "thu", "fri", "sat" }, w.Substring(0, 3));
                    var pre = m.Groups["pre"].Value;
                    nextWeek = pre == "haftaya" || pre == "gelecek hafta" || pre == "next week";
                    // "haftaya cuma" is the one in next week, weeks starting on Monday
                    date = nextWeek ? today.AddDays(7 - ((int)today.DayOfWeek + 6) % 7 + (day + 6) % 7) : today.AddDays((day - (int)today.DayOfWeek + 7) % 7);
                    weekday = !nextWeek;
                    line.Take(m.Index, m.Length);
                }
            }
            var words = DayWord.Match(line.Text);
            if (date == null && words.Success)
            {
                date = today.AddDays(words.Groups["two"].Success ? 2 : words.Groups["one"].Success ? 1 : words.Groups["week"].Success ? 7 : 0);
                line.Take(words.Index, words.Length);
            }
            bool said = date != null;
            if (date == null && (pod.Contains("tonight") || pod.StartsWith("this ") || pod.StartsWith("bu "))) date = today;

            if (hour < 0 && !relative)
            {
                if (said) { found.HasDay = true; found.Result.Local = date.Value; found.Result.Text = Rest(input, line); }
                return found;
            }
            if (hour < 0) { hour = now.Hour; minute = now.Minute; }      // "3 days later": the same time of day

            // 5. Which moment that is: never one that has passed
            var on = date ?? today;
            DateTime? at = null;
            if (loose && on == today)
            {
                // the next time the clock shows it
                foreach (int h in new[] { hour, hour + 12 })
                    if (at == null) at = Ahead(on.AddHours(h).AddMinutes(minute), nowUtc, zone);
            }
            if (loose && at == null && hour < 7) hour += 12;          // nobody means five in the morning by "at 5"
            var when = on.AddDays(shift).AddHours(hour).AddMinutes(minute);
            if (at == null) at = Ahead(when, nowUtc, zone);
            if (at == null)
            {
                if (date == null || date == today && !weekday && !yearly) when = when.AddDays(1);
                else if (weekday) when = when.AddDays(7);
                else if (yearly) when = when.AddYears(1);
                // else a day that was spelled out and is over: take it as written
                at = Ahead(when, nowUtc, zone) ?? ToUtc(when, zone);
            }
            return Finish(found, input, line, at.Value, TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(at.Value, DateTimeKind.Utc), zone));
        }

        static Found Finish(Found f, string input, Line line, DateTime utc, DateTime local)
        {
            f.HasTime = f.HasDay = true;
            f.Result.Utc = DateTime.SpecifyKind(utc, DateTimeKind.Utc);
            f.Result.Local = local;
            f.Result.Text = Rest(input, line);
            return f;
        }

        /// <summary>That wall-clock time as UTC if it is still to come. The hour that runs twice in autumn counts both times.</summary>
        static DateTime? Ahead(DateTime local, DateTime nowUtc, TimeZoneInfo zone)
        {
            if (zone.IsAmbiguousTime(local))
                foreach (var offset in zone.GetAmbiguousTimeOffsets(local).OrderByDescending(o => o))
                {
                    var u = DateTime.SpecifyKind(local - offset, DateTimeKind.Utc);
                    if (u > nowUtc) return u;
                }
            var utc = ToUtc(local, zone);
            return utc > nowUtc ? utc : (DateTime?)null;
        }

        static DateTime ToUtc(DateTime local, TimeZoneInfo zone)
        {
            local = DateTime.SpecifyKind(local, DateTimeKind.Unspecified);
            // the hour that spring skips: as much later as the clocks were put forward
            if (zone.IsInvalidTime(local)) local += zone.GetUtcOffset(local.AddHours(3)) - zone.GetUtcOffset(local.AddHours(-3));
            if (zone.IsAmbiguousTime(local)) return DateTime.SpecifyKind(local - zone.GetAmbiguousTimeOffsets(local).Max(), DateTimeKind.Utc);
            return TimeZoneInfo.ConvertTimeToUtc(local, zone);
        }

        static bool FromNow(Line line, out double seconds, out int days)
        {
            seconds = 0; days = 0;
            var text = line.Text;
            foreach (var r in Relative)
            {
                var m = r.Match(text);
                if (!m.Success) continue;
                var n = m.Groups["n"].Captures;
                var u = m.Groups["u"].Captures;
                for (int i = 0; i < n.Count && i < u.Count; i++)
                {
                    double v;
                    var word = n[i].Value;
                    if (!Words.TryGetValue(word, out v))
                    {
                        bool half = word.EndsWith(" bucuk");
                        if (half) word = word.Substring(0, word.Length - 6);
                        v = double.Parse(word.Replace(',', '.'), CultureInfo.InvariantCulture) + (half ? .5 : 0);
                    }
                    var unit = u[i].Value;
                    if (unit == "d" || unit.StartsWith("day") || unit == "gun") days += (int)v;
                    else if (unit.StartsWith("w") || unit == "hafta") days += (int)(v * 7);
                    else seconds += v * (unit == "sn" || unit.StartsWith("sec") || unit == "saniye" ? 1 : unit == "m" || unit.StartsWith("min") || unit.StartsWith("dak") || unit == "dk" ? 60 : 3600);
                }
                if (seconds <= 0 && days <= 0 || days > 3660 || seconds > 3660 * 86400.0) { seconds = 0; days = 0; return false; }
                line.Take(m.Index, m.Length);
                return true;
            }
            return false;
        }

        static bool TongueSpan(Line line, Tongue t, out double seconds)
        {
            seconds = 0;
            string lead = t.Spaced ? L : "", tail = t.Spaced ? R : "";
            // the minutes of "14時30分" are a clock, not a length
            string one = @"(?<![\d.,:])(?<![時点點시] ?)(?:(?<n>\d{1,5}) ?(?:(?<hr>" + t.Hours + @")|(?<mi>" + t.Minutes + @")))" + tail;
            if (t.ShortHour != null)
            {
                var h = Regex.Match(line.Text, L + "(?:" + t.Before + @") (?<h>\d{1,3}) ?" + t.ShortHour + @"(?: ?(?<m>\d\d))?" + R);
                if (h.Success && (seconds = Num(h.Groups["h"]) * 3600.0 + Num(h.Groups["m"]) * 60) > 0) { line.Take(h.Index, h.Length); return true; }
            }
            string before = t.Before == null ? "" : "(?:" + lead + "(?:" + t.Before + ") )?";
            string after = t.After == null ? "" : "(?: (?:" + t.After + ")" + tail + ")?";
            var m = Regex.Match(line.Text, before + one + "(?: ?" + one + ")*" + after);
            if (!m.Success) return false;
            foreach (Capture c in m.Groups["n"].Captures)
            {
                var hours = m.Groups["hr"].Captures.Cast<Capture>().Any(h => h.Index >= c.Index && h.Index <= c.Index + c.Length + 1);
                seconds += int.Parse(c.Value, CultureInfo.InvariantCulture) * (hours ? 3600.0 : 60);
            }
            if (seconds <= 0 || seconds > 3660 * 86400.0) { seconds = 0; return false; }
            line.Take(m.Index, m.Length);
            return true;
        }

        static DateTime? Date(Line line, DateTime today, out bool yearly)
        {
            yearly = false;
            var text = line.Text;
            foreach (Match m in Numeric.Matches(text))
            {
                bool year = m.Groups["y"].Success;
                // "3.5" and "1/2" are amounts, "at 9.10" is a clock
                if (!year && m.Groups["mo"].Length < 2 && m.Groups["d"].Value.Length + m.Groups["mo"].Length < 4) continue;
                if (Regex.IsMatch(text.Substring(0, m.Index), L + @"(?:saat|at) $")) continue;
                int d = Num(m.Groups["d"]), mo = Num(m.Groups["mo"]);
                if (mo > 12 && m.Groups["s"].Value == "/") { int swap = d; d = mo; mo = swap; }      // 12/25
                var date = Day(line, m, today, d, mo, ref yearly);
                if (date != null) return date;
            }
            foreach (var r in Named)
                foreach (Match m in r.Matches(text))
                {
                    // "may 2 people come", "march 5 km": verbs too, so only with "on" or with nothing but a time after
                    var name = m.Groups["mo"].Value;
                    if ((name == "may" || name == "march") && m.Index == m.Groups["mo"].Index && !Regex.IsMatch(text.Substring(m.Index + m.Length), @"^\s*(?:$|\d|at )")) continue;
                    int mo = 1 + Array.FindIndex(Months, x => x.Split('|').Contains(m.Groups["mo"].Value));
                    var date = Day(line, m, today, Num(m.Groups["d"]), mo, ref yearly);
                    if (date != null) return date;
                }
            return null;
        }

        static DateTime? Day(Line line, Match m, DateTime today, int d, int mo, ref bool yearly)
        {
            int y = m.Groups["y"].Success ? Num(m.Groups["y"]) : 0;
            if (y > 0 && y < 100) y += 2000;
            if (mo < 1 || mo > 12 || d < 1 || y != 0 && (y < today.Year || y > 2200)) return null;
            DateTime date;
            if (y != 0)
            {
                if (d > DateTime.DaysInMonth(y, mo)) return null;
                date = new DateTime(y, mo, d);
                if (date < today) return null;
            }
            else
            {
                // the next year that has this day, for 29 February
                for (y = today.Year; ; y++)
                {
                    if (d <= DateTime.DaysInMonth(y, mo) && new DateTime(y, mo, d) >= today) break;
                    if (d > DateTime.DaysInMonth(2000, mo) || y > today.Year + 8) return null;
                }
                date = new DateTime(y, mo, d);
                yearly = true;
            }
            line.Take(m.Index, m.Length);
            return date;
        }

        static void Clock(Line line, Tongue tongue, bool hasDay, ref int hour, ref int minute, ref bool loose, ref string pod, ref int shift)
        {
            var text = line.Text;
            var patterns = new List<Regex> { Colon, Meridiem };
            if (tongue != null) patterns.Add(new Regex(@"(?<![\p{L}\d:.,])(?:" + tongue.Clock + ")" + (tongue.Spaced ? R : "")));
            patterns.AddRange(new[] { Marked, AfterPart, Ended, BeforePart });
            if (hasDay) patterns.Add(Dotted);
            foreach (var r in patterns)
                foreach (Match m in r.Matches(text))
                    if (Take(line, tongue, m, r, ref hour, ref minute, ref loose, ref pod, ref shift)) return;
            // "14.30 toplantı": without any other hint only a time people really say, so that prices stay
            foreach (Match m in Dotted.Matches(text))
                if (Num(m.Groups["m"]) > 12 && Num(m.Groups["m"]) % 5 == 0 && Take(line, tongue, m, Dotted, ref hour, ref minute, ref loose, ref pod, ref shift)) return;
            var n = Noon.Match(text);
            if (n.Success) { hour = n.Groups["w"].Value == "noon" ? 12 : 0; minute = 0; line.Take(n.Index, n.Length); }
        }

        static bool Take(Line line, Tongue tongue, Match m, Regex r, ref int hour, ref int minute, ref bool loose, ref string pod, ref int shift)
        {
            int h = Num(m.Groups["h"]), min = m.Groups["half"].Success ? 30 : Num(m.Groups["m"]);
            var ap = m.Groups["ap"].Value.Replace(".", "");
            if (h > 23 || min > 59 || ap.Length > 0 && (h < 1 || h > 12)) return false;

            var text = line.Text;
            int from = m.Index, to = m.Index + m.Length;
            var part = m.Groups["pod"].Value;
            if (part.Length == 0)
            {
                var before = PartBefore.Match(text.Substring(0, from));
                var after = PartAfter.Match(text.Substring(to));
                if (before.Success) { part = before.Groups["pod"].Value; from = before.Index; }
                else if (after.Success) { part = after.Groups["pod"].Value; to += after.Length; }
                else if (r == BeforePart) return false;
            }
            if (tongue != null)
            {
                // "um 14:30", "14:30 Uhr"
                if (tongue.ClockLead != null)
                {
                    var lead = Regex.Match(text.Substring(0, from), L + "(?:" + tongue.ClockLead + ") $");
                    if (lead.Success) from = lead.Index;
                }
                if (tongue.ClockTail != null)
                {
                    var tail = Regex.Match(text.Substring(to), "^ ?(?:" + tongue.ClockTail + ")" + (tongue.Spaced ? R : ""));
                    if (tail.Success) to += tail.Length;
                }
            }

            if (ap.Length > 0) h = h % 12 + (ap == "pm" ? 12 : 0);
            else if (part.Length > 0 && h <= 12)
            {
                if (part.Contains("sonra") || part.Contains("afternoon")) { if (h < 12) h += 12; }
                else if (part.Contains("ogle")) { if (h < 5) h += 12; }
                else if (part.Contains("aksam") || part.Contains("evening")) { if (h < 12) h += 12; else { h = 0; shift = 1; } }
                else if (part.Contains("gece") || part.Contains("night")) { if (h == 12) { h = 0; shift = 1; } else if (h >= 6) h += 12; }
            }
            // a bare hour can be either half of the day; one written as 09:00 or in another language cannot
            loose = ap.Length == 0 && part.Length == 0 && h >= 1 && h < 12 && (r == Marked || r == Ended) && !m.Groups["h"].Value.StartsWith("0");
            hour = h; minute = min; pod = part;
            line.Take(from, to - from);
            return true;
        }

        /// <summary>Whether only spaces and what was already understood part this word from a clock: "fri 10am".</summary>
        static bool Beside(Line line, Match m)
        {
            var t = line.Text;
            int a = m.Index - 1, b = m.Index + m.Length;
            while (a >= 0 && t[a] == ' ') a--;
            while (b < t.Length && t[b] == ' ') b++;
            return a >= 0 && t[a] == '\u0001' || b < t.Length && t[b] == '\u0001' || m.Groups["pre"].Success;
        }

        /// <summary>The original line without the parts that were understood.</summary>
        static string Rest(string input, Line line)
        {
            var b = new StringBuilder();
            bool gap = false;
            for (int i = 0; i < input.Length; i++)
            {
                if (line.Left[i] == '\u0001') { gap = true; continue; }
                if (gap)
                {
                    // one space where something was cut, none at the start of a line
                    while (b.Length > 0 && b[b.Length - 1] == ' ') b.Length--;
                    while (i < input.Length && input[i] == ' ') i++;
                    // "call mum, 6pm!": the comma went with the time
                    if (i < input.Length && ".!?".IndexOf(input[i]) >= 0) while (b.Length > 0 && ",;".IndexOf(b[b.Length - 1]) >= 0) b.Length--;
                    if (i >= input.Length || line.Left[i] == '\u0001') { i--; continue; }
                    if (b.Length > 0 && b[b.Length - 1] != '\n' && input[i] != '\n' && input[i] != '\r' && ",.;:!?".IndexOf(input[i]) < 0) b.Append(' ');
                    gap = false;
                }
                b.Append(input[i]);
            }
            return b.ToString().Trim().Trim(',', ';', ':', '-', '–', '—', '、', '，').Trim();
        }
    }
}
