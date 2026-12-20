using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace BetterNotifications
{
    /// <summary>
    /// Reads a notification's original XML from Windows' own notification database (read-only).
    /// The public API only returns the texts; the XML also has the picture, the web site and the chat id.
    /// Uses the SQLite that ships with Windows, so there is nothing to install.
    /// </summary>
    static class ToastDb
    {
        const string Dll = "winsqlite3.dll";
        const int Row = 100, ReadOnly = 1;

        [DllImport(Dll)] static extern int sqlite3_open_v2(byte[] file, out IntPtr db, int flags, IntPtr vfs);
        [DllImport(Dll)] static extern int sqlite3_busy_timeout(IntPtr db, int ms);
        [DllImport(Dll)] static extern int sqlite3_prepare_v2(IntPtr db, byte[] sql, int n, out IntPtr st, IntPtr tail);
        [DllImport(Dll)] static extern int sqlite3_bind_int64(IntPtr st, int i, long v);
        [DllImport(Dll)] static extern int sqlite3_step(IntPtr st);
        [DllImport(Dll)] static extern IntPtr sqlite3_column_blob(IntPtr st, int i);
        [DllImport(Dll)] static extern int sqlite3_column_bytes(IntPtr st, int i);
        [DllImport(Dll)] static extern int sqlite3_finalize(IntPtr st);
        [DllImport(Dll)] static extern int sqlite3_close(IntPtr db);

        static bool warned;

        public static bool Read(uint id, out string xml, out string tag, out string group)
        {
            xml = null; tag = null; group = null;
            string path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Microsoft\Windows\Notifications\wpndatabase.db");
            IntPtr db = IntPtr.Zero, st = IntPtr.Zero;
            try
            {
                int rc = sqlite3_open_v2(Utf8(path), out db, ReadOnly, IntPtr.Zero);
                if (rc == 0)
                {
                    sqlite3_busy_timeout(db, 200);
                    rc = sqlite3_prepare_v2(db, Utf8("SELECT Payload, Tag, \"Group\" FROM Notification WHERE Id = ?1 AND Type = 'toast'"), -1, out st, IntPtr.Zero);
                }
                if (rc != 0) { Warn("SQLite error " + rc); return false; }
                sqlite3_bind_int64(st, 1, id);
                if (sqlite3_step(st) != Row) return false;
                xml = Text(st, 0);
                tag = Text(st, 1);
                group = Text(st, 2);
                return xml != null;
            }
            catch (Exception ex) { Warn(ex.GetType().Name); return false; }
            finally
            {
                if (st != IntPtr.Zero) sqlite3_finalize(st);
                if (db != IntPtr.Zero) sqlite3_close(db);
            }
        }

        static void Warn(string what)
        {
            if (warned) return;
            warned = true;
            Log.Write("Notification database not readable (" + what + "); pictures and group info will be missing.");
        }

        static string Text(IntPtr st, int col)
        {
            IntPtr p = sqlite3_column_blob(st, col);
            int n = sqlite3_column_bytes(st, col);
            if (p == IntPtr.Zero || n <= 0) return null;
            var b = new byte[n];
            Marshal.Copy(p, b, 0, n);
            return Encoding.UTF8.GetString(b);
        }

        static byte[] Utf8(string s) { return Encoding.UTF8.GetBytes(s + "\0"); }
    }
}
