using System;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace BetterNotifications
{
    enum Note
    {
        // from the settings window to the tray
        Hello, Change, Test, TestSound, Pause, DiscordConnect, DiscordDisconnect,
        // from the tray to the settings window
        Settings, Status, Show, SoundFailed, Close, DiscordState,
        // later ones
        Updates,        // to the window: what is shown of them; to the tray: what was pressed
    }

    /// <summary>
    /// The settings window runs in a process of its own: WPF takes about 80 MB and never gives it back, so closing the
    /// window has to end a process. This hidden window is how that process and the one in the tray talk to each other.
    /// </summary>
    class Link : NativeWindow, IDisposable
    {
        const int WM_COPYDATA = 0x4A;

        [StructLayout(LayoutKind.Sequential)]
        struct COPYDATA { public IntPtr Kind; public int Bytes; public IntPtr Text; }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern IntPtr SendMessageTimeout(IntPtr to, int msg, IntPtr w, ref COPYDATA data, int flags, int ms, out IntPtr result);

        readonly Action<Note, string> got;

        /// <param name="got">called on the thread that made this object, while the sender waits</param>
        public Link(Action<Note, string> got)
        {
            this.got = got;
            CreateHandle(new CreateParams { Caption = "Better Notifications link", Parent = new IntPtr(-3) });    // message-only window
        }

        /// <summary>Returns once the other side has dealt with it.</summary>
        /// <returns>false if the other side is gone or hangs</returns>
        public static bool Send(IntPtr to, Note kind, string text)
        {
            if (to == IntPtr.Zero) return false;
            IntPtr p = Marshal.StringToHGlobalUni(text), done;
            try
            {
                var d = new COPYDATA { Kind = (IntPtr)(int)kind, Bytes = text.Length * 2, Text = p };
                const int abortIfHung = 2;
                return SendMessageTimeout(to, WM_COPYDATA, IntPtr.Zero, ref d, abortIfHung, 5000, out done) != IntPtr.Zero && done == (IntPtr)1;
            }
            finally { Marshal.FreeHGlobal(p); }
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg != WM_COPYDATA) { base.WndProc(ref m); return; }
            var d = (COPYDATA)Marshal.PtrToStructure(m.LParam, typeof(COPYDATA));
            m.Result = (IntPtr)1;
            try { got((Note)(int)d.Kind, d.Bytes > 0 ? Marshal.PtrToStringUni(d.Text, d.Bytes / 2) : ""); }
            catch (Exception ex) { Log.Write("Message " + (int)d.Kind + " failed: " + ex.GetType().Name); }
        }

        public void Dispose() { DestroyHandle(); }
    }
}
