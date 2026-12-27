using System;
using System.Collections.Generic;

namespace BetterNotifications
{
    /// <summary>
    /// The visible rows of a list on an island page that changes by itself. While the mouse is over the page the rows keep the
    /// places they had when they were laid out, so that a click never lands on another one (see IslandPanel.MouseOver).
    /// </summary>
    sealed class SteadyList<T> where T : class
    {
        readonly Func<List<T>> all;      // what a new layout shows, top down
        T[] slots;                       // what is on screen; while held it stays
        int first, laid;                 // laid: rows there is room for, fewer on a low screen
        bool atTop = true;               // where the user left the list

        public bool Held { get; private set; }

        public SteadyList(Func<List<T>> all, int room) { this.all = all; laid = room; }

        /// <summary>The next layout starts at the top. Also for the user's own doing that changes what is listed, such as a search.</summary>
        public void ToTop() { first = 0; atTop = true; slots = null; }

        public void Closed() { ToTop(); Held = false; }

        public void MouseOver(bool over)
        {
            Held = over;
            if (over) return;
            // Laid out afresh: at the top, or where the user had scrolled to
            if (atTop) first = 0; else Follow();
            slots = null;
        }

        /// <summary>The list changed by itself. Away from the mouse a list that was scrolled keeps showing the same rows.</summary>
        public void Changed() { if (!Held && !atTop) Follow(); }

        /// <summary>Makes <c>first</c> the place in the list of the topmost row on screen that is still there.</summary>
        void Follow()
        {
            if (slots == null) return;
            var list = all();
            foreach (var e in slots)
            {
                int i = list.IndexOf(e);
                if (i >= 0) { first = i; return; }
            }
        }

        /// <returns>the rows for a layout; some may be gone from the list, their places then stay empty</returns>
        public T[] Take(int room)
        {
            laid = room;
            if (Held && slots != null) return slots;      // the places of the last layout stay, and with them the height
            var list = all();
            if (!Held && atTop) first = 0;
            first = Math.Max(0, Math.Min(first, list.Count - Math.Min(list.Count, laid)));
            slots = new T[Math.Min(laid, list.Count - first)];
            for (int i = 0; i < slots.Length; i++) slots[i] = list[first + i];
            return slots;
        }

        /// <summary>The user's own wheel also lays out a held list afresh.</summary>
        /// <returns>true if the page has to be laid out again</returns>
        public bool Wheel(int steps)
        {
            if (Held) Follow();
            int count = all().Count, next = Math.Max(0, Math.Min(Math.Max(0, count - laid), first + steps));
            if (next == first && !(Held && count > 0)) return false;
            first = next;
            atTop = first == 0;
            slots = null;
            return true;
        }
    }
}
