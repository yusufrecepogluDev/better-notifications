using System;

namespace BetterNotifications
{
    /// <summary>
    /// Says on the island what StatusWatch hears: volume, sound device, microphone, lock keys, power and brightness.
    /// UI thread only, like the watcher's event.
    /// </summary>
    sealed class StatusFlash : IDisposable
    {
        public const int AfterWake = 4000;          // ms: devices and power settle after sleep or unlock
        public const int AfterOutput = 1000;
        public const int AfterCharger = 2000;       // ms: Windows often dims the screen when the charger is pulled

        static readonly System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew();

        readonly StatusWatch watch;
        readonly Func<FlashInfo, bool> show;
        bool sound, mic, locks, battery, brightness, listening;
        bool away, locked, overGame;        // away: asleep or locked; locked: stays set when a locked PC wakes
        bool heldLow;                       // a low battery warning the island could not show
        bool lastOn = true;                 // sound not muted, as last heard
        long wakeUntil, outputUntil, brightnessUntil;
        bool? before;                       // the charger when the user left
        IDisposable compare;                // one wait, at the end of the quiet time after coming back

        internal Func<long> Now = delegate { return clock.ElapsedMilliseconds; };
        /// <summary>Brightness too is only watched on a PC with a battery, see StatusWatch.</summary>
        internal Func<bool> Battery = StatusWatch.HasBattery;

        public StatusFlash(Action<Action> post, Func<FlashInfo, bool> show) : this(show, new StatusWatch(post)) { }

        internal StatusFlash(Func<FlashInfo, bool> show, StatusWatch watch)
        {
            this.show = show;
            this.watch = watch;
            watch.Changed += Changed;
            watch.PowerRead += Retry;
        }

        /// <summary>Which messages are wanted.</summary>
        internal void Want(Settings s)
        {
            bool on = s.Island != IslandMode.Off, has = Battery();
            sound = on && s.IslandSound;
            mic = on && s.IslandMic;
            locks = on && s.IslandLocks;
            battery = on && s.IslandBattery && has;
            brightness = on && s.IslandBrightness && has;
            if (!battery) { heldLow = false; before = null; CancelCompare(); }
        }

        /// <summary>Takes the settings over: the watcher runs only while something is wanted.</summary>
        public void Update(Settings s)
        {
            Want(s);
            bool any = sound || mic || locks || battery || brightness;
            watch.Want(sound, mic, battery, brightness);       // what is not wanted is not opened
            watch.Keys = locks && !overGame;        // Raw Input: only when asked for, and not under a game
            if (any) watch.Start(); else watch.Stop();
            Listen(any);
        }

        void Listen(bool on)
        {
            if (on == listening) return;
            listening = on;
            if (on)
            {
                Microsoft.Win32.SystemEvents.SessionSwitch += OnSession;
                Microsoft.Win32.SystemEvents.PowerModeChanged += OnPower;
            }
            else
            {
                Microsoft.Win32.SystemEvents.SessionSwitch -= OnSession;
                Microsoft.Win32.SystemEvents.PowerModeChanged -= OnPower;
                away = locked = false;
                before = null;
                CancelCompare();
            }
        }

        void OnSession(object sender, Microsoft.Win32.SessionSwitchEventArgs e)
        {
            var r = e.Reason;
            if (r == Microsoft.Win32.SessionSwitchReason.SessionLock || r == Microsoft.Win32.SessionSwitchReason.ConsoleDisconnect || r == Microsoft.Win32.SessionSwitchReason.RemoteDisconnect) Session(true);
            else if (r == Microsoft.Win32.SessionSwitchReason.SessionUnlock || r == Microsoft.Win32.SessionSwitchReason.ConsoleConnect || r == Microsoft.Win32.SessionSwitchReason.RemoteConnect) Session(false);
        }

        void OnPower(object sender, Microsoft.Win32.PowerModeChangedEventArgs e)
        {
            if (e.Mode == Microsoft.Win32.PowerModes.Suspend) Away(true);
            else if (e.Mode == Microsoft.Win32.PowerModes.Resume) Away(false);
        }

        internal void Session(bool gone)
        {
            if (gone) { Away(true); locked = true; }
            else { locked = false; Away(false); }
        }

        internal void Away(bool gone)
        {
            CancelCompare();
            if (gone)
            {
                if (!away && !locked && battery) { var p = watch.State(); before = p.Battery ? p.Online : (bool?)null; }
                away = true;
                return;
            }
            away = false;
            wakeUntil = Now() + AfterWake;
            var now = battery && before.HasValue ? watch.State() : new PowerNow();
            if (now.Battery) compare = watch.After(AfterWake, delegate { Compare(now.Online); });
            Retry();
        }

        void CancelCompare() { if (compare != null) compare.Dispose(); compare = null; }

        /// <summary>
        /// The charger was kept quiet after the user came back. Said now if it was plugged or pulled since then, and is not
        /// as it was before they left.
        /// </summary>
        void Compare(bool atReturn)
        {
            compare = null;
            var p = watch.State();
            if (away || locked || !battery || !p.Battery || p.Online == atReturn || p.Online == before) return;
            brightnessUntil = Math.Max(brightnessUntil, Now() + AfterCharger);
            show(Of(new StatusChange { Kind = StatusKind.Charger, On = p.Online, Level = p.Percent >= 0 && p.Percent <= 100 ? p.Percent / 100f : 0 }));
        }

        /// <summary>The island was shown, hidden or closed.</summary>
        public void IslandChanged(bool overGame)
        {
            this.overGame = overGame;
            if (listening) watch.Keys = locks && !overGame;
            Retry();
        }

        /// <summary>Says a low battery warning that could not be shown, if it still holds, with the charge there is now.</summary>
        internal void Retry()
        {
            if (!heldLow || away || locked) return;
            var p = watch.State();
            if (!p.Battery || p.Percent < 0 || p.Percent > 100) return;
            if (p.Online || p.Percent > 20) { heldLow = false; return; }
            Low(new StatusChange { Kind = StatusKind.BatteryLow, Level = p.Percent / 100f });
        }

        void Low(StatusChange c)
        {
            var f = Of(c);
            heldLow = away || locked || !show(f);       // behind a lock screen the island takes it, unseen
            if (!heldLow) brightnessUntil = Math.Max(brightnessUntil, Now() + f.Ms);
        }

        internal void Changed(StatusChange c)
        {
            long now = Now();
            // What changes by itself; volume, microphone and keys are the user's own doing and are said at once
            bool surroundings = c.Kind == StatusKind.Output || c.Kind == StatusKind.Charger || c.Kind == StatusKind.Brightness;
            if (surroundings && (away || now < wakeUntil)) return;
            if (c.Kind == StatusKind.Charger) brightnessUntil = Math.Max(brightnessUntil, now + AfterCharger);
            bool flipped = false;
            if (c.Kind == StatusKind.Volume || c.Kind == StatusKind.Output) { flipped = c.On != lastOn; lastOn = c.On; }
            if (c.Ours || !Wanted(c.Kind) || (c.Kind == StatusKind.Brightness && now < brightnessUntil)) return;
            if (c.Kind == StatusKind.BatteryLow) { Low(c); return; }
            // The new device's name stays readable for a moment; muting or unmuting is still said
            if (c.Kind == StatusKind.Volume && now < outputUntil && !flipped) return;
            if (c.Kind == StatusKind.Output) outputUntil = now + AfterOutput;
            else if (c.Kind == StatusKind.Volume) outputUntil = 0;
            show(Of(c));
        }

        bool Wanted(StatusKind kind)
        {
            switch (kind)
            {
                case StatusKind.Volume:
                case StatusKind.Output: return sound;
                case StatusKind.Microphone: return mic;
                case StatusKind.CapsLock:
                case StatusKind.NumLock: return locks;
                case StatusKind.Charger:
                case StatusKind.BatteryLow: return battery;
                case StatusKind.Brightness: return brightness;
                default: return false;
            }
        }

        static string Percent(float level) { return Lang.T("popup.percent", (int)Math.Round(level * 100)); }

        /// <summary>The message for a change.</summary>
        public static FlashInfo Of(StatusChange c)
        {
            var f = new FlashInfo();
            switch (c.Kind)
            {
                case StatusKind.Volume:
                    f.Kind = "volume"; f.Off = !c.On; f.Level = c.Level; f.Text = Percent(c.Level);
                    int v = (int)Math.Round(c.Level * 100);
                    f.Glyph = f.Off || v >= 50 ? Glyph.Speaker : v > 0 ? Glyph.SpeakerLow : Glyph.SpeakerZero;
                    break;
                case StatusKind.Output:
                    f.Kind = "output"; f.Glyph = Glyph.Outputs; f.Ms = 2200;
                    f.Text = c.Name.Length > 0 ? c.Name : Lang.T("island.output.unnamed");
                    break;
                case StatusKind.Microphone:
                    f.Kind = "mic"; f.Glyph = Glyph.Mic; f.Off = !c.On; f.Text = Lang.T(c.On ? "popup.mic.on" : "popup.mic.off");
                    break;
                case StatusKind.CapsLock:
                case StatusKind.NumLock:
                    bool caps = c.Kind == StatusKind.CapsLock;
                    f.Kind = caps ? "caps" : "num"; f.Glyph = caps ? Glyph.Caps : Glyph.NumLock; f.On = c.Known && c.On;
                    f.Text = Lang.T((caps ? "popup.caps" : "popup.num") + (!c.Known ? "" : c.On ? ".on" : ".off"));
                    break;
                case StatusKind.Charger:
                    f.Kind = "charger"; f.Glyph = Glyph.Battery; f.On = c.On; f.Ms = 2200;
                    // A level of 0 is how the watcher says that Windows does not know it
                    f.Text = Lang.T(c.On ? "popup.charger.in" : "popup.charger.out") + (c.Level > 0 ? " \u00b7 " + Percent(c.Level) : "");
                    break;
                case StatusKind.BatteryLow:
                    f.Kind = "low"; f.Glyph = Glyph.BatteryLow; f.Ms = 4000;
                    f.Text = Lang.T("popup.low") + " \u00b7 " + Percent(c.Level);
                    break;
                case StatusKind.Brightness:
                    f.Kind = "brightness"; f.Glyph = Glyph.Sun; f.Level = c.Level; f.Text = Percent(c.Level);
                    break;
            }
            return f;
        }

        public void Dispose()
        {
            Listen(false);
            watch.Changed -= Changed;
            watch.PowerRead -= Retry;
            watch.Dispose();
        }
    }
}
