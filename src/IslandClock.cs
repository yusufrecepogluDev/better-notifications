using System;
using System.Globalization;

namespace BetterNotifications
{
    /// <summary>The time (and date) on the closed island. Pure, so it can be tested.</summary>
    static class IslandTime
    {
        /// <summary>As Windows is set: 24 hours or AM/PM.</summary>
        public static string Time(DateTime now, CultureInfo windows) { return now.ToString("t", windows); }

        /// <summary>In the language of the app, in the order of that language ("island.clock.pattern").</summary>
        public static string Date(DateTime now) { return Date(now, "island.clock.pattern"); }

        public static string Date(DateTime now, string pattern)
        {
            CultureInfo c;
            try { c = (CultureInfo)CultureInfo.GetCultureInfo(Lang.Code).Clone(); } catch (CultureNotFoundException) { c = (CultureInfo)CultureInfo.InvariantCulture.Clone(); }
            if (!(c.DateTimeFormat.Calendar is GregorianCalendar))
                foreach (var cal in c.OptionalCalendars)       // Arabic would count in another calendar than Windows shows
                {
                    var g = cal as GregorianCalendar;
                    if (g != null && g.CalendarType == GregorianCalendarTypes.Localized) { c.DateTimeFormat.Calendar = cal; break; }       // the others have English names
                }
            return now.ToString(Lang.T(pattern), c);
        }

        /// <summary>Until just after the next full minute.</summary>
        public static int UntilNext(DateTime now) { return 60000 - (now.Second * 1000 + now.Millisecond) + 30; }
    }
}
