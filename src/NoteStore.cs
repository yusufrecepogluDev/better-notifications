using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace BetterNotifications
{
    sealed class Todo
    {
        public string Id, Text;
        public bool Done;
        /// <summary>The day it is for, if any. No time of day.</summary>
        public DateTime? Day;
        public Todo Copy() { return (Todo)MemberwiseClone(); }
    }

    /// <summary>One plain note and a to-do list in the order the user gave it. Saved shortly after every change.</summary>
    sealed class NoteStore : IDisposable
    {
        readonly JsonFile file;
        readonly object gate = new object();
        readonly List<Todo> todos = new List<Todo>();
        List<KeyValuePair<int, Todo>> deleted;      // the last delete, each with its place
        string note = "";
        readonly string[] drafts = { "", "" };
        static readonly string[] DraftKeys = { "todoDraft", "noteDraft" };

        public event Action Changed;

        public NoteStore(string folder)
        {
            file = new JsonFile(folder, "notes.json", Snapshot);
            file.Loaded += () => Tell();
            file.Load(Read);
        }

        public string Note
        {
            get { lock (gate) return note; }
            set
            {
                lock (gate) { if (note == (value ?? "")) return; note = value ?? ""; }
                Touch();
            }
        }

        /// <summary>Reads, changes and writes the note as one step, also against the loading on another thread.</summary>
        /// <param name="change">gets the note and gives the new one, or null to leave it</param>
        public bool ChangeNote(Func<string, string> change)
        {
            lock (gate)
            {
                var next = change(note);
                if (next == null || next == note) return false;
                note = next;
            }
            Touch();
            return true;
        }

        /// <summary>What is typed and not yet submitted, 0 for a to-do and 1 for a note: kept over an exit. Nobody is told.</summary>
        public string Draft(int which) { lock (gate) return drafts[which]; }
        public void SetDraft(int which, string text)
        {
            lock (gate) { if (drafts[which] == (text ?? "")) return; drafts[which] = text ?? ""; }
            if (string.IsNullOrEmpty(text)) file.ForgetBackup();      // what was deleted must not live on there
            file.Changed();
        }

        /// <summary>The saved note and to-dos are not in yet, because something holds their file. What is typed meanwhile is kept.</summary>
        public bool Loading { get { return file.Blocked; } }
        /// <summary>Saves now what is waiting. False when it could not.</summary>
        public bool Flush() { return file.Flush(); }
        public IList<Todo> Todos { get { lock (gate) return todos.Select(t => t.Copy()).ToList(); } }
        public bool CanUndo { get { lock (gate) return deleted != null; } }

        /// <summary>A new to-do at the end. A day in the line ("yarın süt al") becomes its day.</summary>
        /// <returns>null for an empty line</returns>
        public Todo Add(string typed, DateTime nowUtc, string lang, TimeZoneInfo zone)
        {
            if ((typed ?? "").Trim().Length == 0) return null;
            var when = WhenText.ParseDay(typed, nowUtc, lang, zone);
            // a line that is only "tomorrow" is a to-do called that
            return when == null || when.Text.Length == 0 ? Add(typed.Trim(), null) : Add(when.Text, when.Local);
        }

        public Todo Add(string text, DateTime? day)
        {
            var t = new Todo { Id = Guid.NewGuid().ToString("N"), Text = text ?? "", Day = day.HasValue ? day.Value.Date : (DateTime?)null };
            lock (gate) todos.Add(t);
            Touch();
            return t.Copy();
        }

        public bool Edit(string id, string text) { return With(id, t => t.Text = text ?? ""); }
        public bool SetDone(string id, bool done) { return With(id, t => t.Done = done); }
        public bool SetDay(string id, DateTime? day) { return With(id, t => t.Day = day.HasValue ? day.Value.Date : (DateTime?)null); }

        /// <param name="index">its new place, 0 is the top</param>
        public bool Move(string id, int index)
        {
            lock (gate)
            {
                var t = todos.FirstOrDefault(x => x.Id == id);
                if (t == null) return false;
                todos.Remove(t);
                todos.Insert(Math.Max(0, Math.Min(index, todos.Count)), t);
            }
            Touch();
            return true;
        }

        public bool Remove(string id) { return Delete(t => t.Id == id); }
        public bool ClearDone() { return Delete(t => t.Done); }

        bool Delete(Func<Todo, bool> which)
        {
            lock (gate)
            {
                var gone = todos.Select((t, i) => new KeyValuePair<int, Todo>(i, t)).Where(p => which(p.Value)).ToList();
                if (gone.Count == 0) return false;
                foreach (var p in gone) todos.Remove(p.Value);
                deleted = gone;
            }
            Touch();
            return true;
        }

        /// <summary>Puts back what the last delete took. Only once, and only until the app closes.</summary>
        public bool Undo()
        {
            lock (gate)
            {
                if (deleted == null) return false;
                foreach (var p in deleted) todos.Insert(Math.Min(p.Key, todos.Count), p.Value);
                deleted = null;
            }
            Touch();
            return true;
        }

        bool With(string id, Action<Todo> change)
        {
            lock (gate)
            {
                var t = todos.FirstOrDefault(x => x.Id == id);
                if (t == null) return false;
                change(t);
            }
            Touch();
            return true;
        }

        void Touch()
        {
            file.Changed();
            Tell();
        }

        void Tell()
        {
            var c = Changed;
            if (c != null) foreach (Action one in c.GetInvocationList()) JsonFile.Guard("listener", one);
        }

        object Snapshot()
        {
            lock (gate)
                return new Dictionary<string, object>
                {
                    { "note", note },
                    { DraftKeys[0], drafts[0] },
                    { DraftKeys[1], drafts[1] },
                    { "todos", todos.Select(t => new Dictionary<string, object> { { "id", t.Id }, { "text", t.Text }, { "done", t.Done },
                        { "day", t.Day.HasValue ? t.Day.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : "" } }).ToList() }
                };
        }

        bool Read(Dictionary<string, object> data, bool merge)
        {
            lock (gate)
            {
                var n = Json.At(data, "note") as string;
                bool whole = n != null && data.ContainsKey("todos");
                // something typed while the file could not be read: keep both
                if (merge && !string.IsNullOrEmpty(n) && note != n && !note.StartsWith(n + "\n")) { if (note.Length > 0) file.Changed(); note = note.Length == 0 ? n : n + "\n" + note; }
                var read = new List<Todo>();
                foreach (var o in Json.List(data, "todos"))
                {
                    string id = Json.Str(o, "id"), text = Json.Str(o, "text");
                    if (id == null || text == null) { whole = false; continue; }
                    DateTime day;
                    bool has = DateTime.TryParseExact(Json.Str(o, "day") ?? "", "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out day);
                    if (!todos.Any(t => t.Id == id) && !read.Any(t => t.Id == id)) read.Add(new Todo { Id = id, Text = text, Done = Json.Flag(o, false, "done"), Day = has ? day : (DateTime?)null });
                }
                // What has been typed while the file could not be read stays in the box; the saved draft then becomes a line
                for (int i = 0; merge && i < 2; i++)
                {
                    var old = Json.At(data, DraftKeys[i]) as string;
                    if (string.IsNullOrEmpty(old)) continue;
                    if (drafts[i].Length == 0) { drafts[i] = old; continue; }
                    if (drafts[i].StartsWith(old, StringComparison.Ordinal)) continue;
                    if (i == 0) read.Add(new Todo { Id = Guid.NewGuid().ToString("N"), Text = old });
                    else note = note.Length == 0 ? old : note + "\n" + old;
                    file.Changed();
                }
                // the saved ones first, then what was added meanwhile
                if (merge) todos.InsertRange(0, read);
                return whole;
            }
        }

        public void Dispose() { file.Dispose(); }
    }
}
