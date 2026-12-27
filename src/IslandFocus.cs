using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace BetterNotifications
{
    /// <summary>What Windows knows about the keyboard and the windows. Tests give a made-up one.</summary>
    interface IFocusWorld
    {
        /// <summary>The window of the island.</summary>
        IntPtr Self { get; }
        /// <summary>The window that has the keyboard, or zero.</summary>
        IntPtr Front { get; }
        Point Mouse { get; }
        /// <returns>false if Windows refused</returns>
        bool Ask(IntPtr window);
        /// <summary>It still exists and can be seen, so it can have the keyboard.</summary>
        bool Usable(IntPtr window);
        /// <summary>Windows that could have it, front to back, and the desktop at the end.</summary>
        IEnumerable<IntPtr> Others();
    }

    /// <summary>
    /// Borrows the keyboard for a text box on the island and gives it back. The rule: while nobody writes here, the island
    /// never keeps it, whatever happened to the window it came from.
    /// </summary>
    sealed class IslandFocus
    {
        readonly IFocusWorld world;
        IntPtr from;                // had it before us
        Keys held;                  // is down now, and was pressed here

        public IslandFocus(IFocusWorld world) { this.world = world; }

        public bool Typing { get; private set; }
        /// <summary>Writing has ended, but the key that ended it is still down: its repeats must not reach the window before.</summary>
        public bool Waiting { get; private set; }

        /// <summary>
        /// Whether a click outside closes the island at once. Not while writing: the emoji panel, the list of an input method and
        /// the keyboard on the screen are outside too. A click that really goes elsewhere takes the keyboard away, see Lost.
        /// </summary>
        public bool OutsideCloses { get { return !Typing && !Waiting; } }

        /// <returns>false if Windows did not give us the keyboard: then nothing may look as if it had it</returns>
        public bool Begin()
        {
            IntPtr front = world.Front;
            if (front != world.Self)
            {
                world.Ask(world.Self);
                if (world.Front != world.Self) { Lost(); return false; }
                from = front;
                held = Keys.None;
            }
            Typing = true; Waiting = false;
            return true;
        }

        /// <summary>Writing is over; the window before gets the keyboard, once no key is down.</summary>
        public void End()
        {
            if (!Typing) return;
            Typing = false;
            if (held != Keys.None && world.Front == world.Self) { Waiting = true; return; }
            Give();
        }

        /// <summary>The same without waiting for a key: the island goes away.</summary>
        public void EndNow() { if (Typing || Waiting) { Typing = false; Give(); } }

        /// <summary>The user went to another window. Nothing is given back.</summary>
        public void Lost() { Typing = Waiting = false; from = IntPtr.Zero; held = Keys.None; }

        static bool Modifier(Keys k) { return k == Keys.ShiftKey || k == Keys.ControlKey || k == Keys.Menu || k == Keys.LWin || k == Keys.RWin; }

        /// <returns>true if the key is for the text box; Enter and Esc count once, however long they are held</returns>
        public bool Down(Keys k)
        {
            if (!Typing)
            {
                if (Waiting && (k == held || Modifier(k))) return false;
                Give();             // it is not ours: let go of it, and with it of every key after this one
                return false;
            }
            if (Modifier(k)) return true;
            bool again = held == k;
            held = k;
            return !(again && (k == Keys.Enter || k == Keys.Escape));
        }

        public void Up(Keys k)
        {
            if (Modifier(k)) return;
            held = Keys.None;
            if (Waiting) Give();
        }

        void Give()
        {
            IntPtr first = from;
            Lost();
            if (world.Front != world.Self) return;       // the user has already gone elsewhere
            if (first != IntPtr.Zero && first != world.Self && world.Usable(first) && Try(first)) return;
            foreach (IntPtr w in world.Others()) if (w != first && w != world.Self && Try(w)) return;
        }

        bool Try(IntPtr w) { return world.Ask(w) || world.Front != world.Self; }
    }

    /// <summary>The real Windows.</summary>
    sealed class FocusWorld : IFocusWorld
    {
        readonly Control island;
        public FocusWorld(Control island) { this.island = island; }

        public IntPtr Self { get { return island.IsHandleCreated ? island.Handle : new IntPtr(-1); } }
        public IntPtr Front { get { return Native.GetForegroundWindow(); } }
        public Point Mouse { get { return Cursor.Position; } }

        public bool Ask(IntPtr w)
        {
            bool ok = SetForegroundWindow(w);
            if (w == Self) SetFocus(w);
            return ok;
        }

        public bool Usable(IntPtr w) { return IsWindow(w) && IsWindowVisible(w) && !IsIconic(w); }

        public IEnumerable<IntPtr> Others()
        {
            const int GW_HWNDNEXT = 2, GWL_EXSTYLE = -20, DWMWA_CLOAKED = 14;
            int tries = 0;
            for (IntPtr w = GetTopWindow(IntPtr.Zero); w != IntPtr.Zero && tries < 2000; w = GetWindow(w, GW_HWNDNEXT), tries++)
            {
                if (!Usable(w) || GetWindowTextLength(w) == 0) continue;
                if (((long)Native.GetWindowLongPtr(w, GWL_EXSTYLE) & (Native.WS_EX_NOACTIVATE | Native.WS_EX_TOOLWINDOW)) != 0) continue;
                int cloaked;
                if (DwmGetWindowAttribute(w, DWMWA_CLOAKED, out cloaked, 4) == 0 && cloaked != 0) continue;       // on another desktop, or asleep
                yield return w;
            }
            IntPtr desktop = GetShellWindow();
            if (desktop != IntPtr.Zero) yield return desktop;
        }

        [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr w);
        [DllImport("user32.dll")] static extern IntPtr SetFocus(IntPtr w);
        [DllImport("user32.dll")] static extern bool IsWindow(IntPtr w);
        [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr w);
        [DllImport("user32.dll")] static extern bool IsIconic(IntPtr w);
        [DllImport("user32.dll")] static extern IntPtr GetTopWindow(IntPtr w);
        [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr w, int cmd);
        [DllImport("user32.dll", EntryPoint = "GetWindowTextLengthW")] static extern int GetWindowTextLength(IntPtr w);
        [DllImport("user32.dll")] static extern IntPtr GetShellWindow();
        [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr w, int attribute, out int value, int size);
    }
}
