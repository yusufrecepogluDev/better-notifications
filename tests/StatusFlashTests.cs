using System;
using System.Collections.Generic;
using System.Linq;

namespace BetterNotifications
{
    /// <summary>Tests of the island's messages about sound, keys, power and brightness. The sound system is made up; nothing is changed or pressed.</summary>
    static partial class Tests
    {
        static void Popups()
        {
            PopupSettings();
            PopupMessages();
            PopupFilter();
            PopupWatching();
            PopupOnIsland();
            PopupLowHeld();
            PopupLowAndBrightness();
            PopupRamp();
            PopupOutputThenVolume();
            PopupSources();
            PopupOverGame();
            PopupAfterUnlock();
            PopupTexts();
        }

        static void PopupSettings()
        {
            Func<Settings, string> bits = s => string.Concat(new[] { s.IslandSound, s.IslandMic, s.IslandLocks, s.IslandBattery, s.IslandBrightness }.Select(b => b ? "1" : "0"));
            Eq("11011", bits(new Settings()), "lock keys are off unless asked for");
            var c = new Settings { IslandSound = false, IslandMic = false, IslandLocks = true, IslandBattery = false, IslandBrightness = false };
            Eq("00100", bits(Settings.Parse(c.Serialize())), "the switches survive save and load");
            Eq("00100", bits(c.Clone()), "and a copy");
            Eq("11011", bits(Settings.Parse("IslandLocks=maybe")), "nonsense keeps the default");
        }

        static string Shown(FlashInfo f) { return f.Kind + " " + f.Glyph + (f.Off ? " off" : "") + (f.On ? " on" : "") + " [" + f.Text + "]" + (f.Level.HasValue ? " " + (int)Math.Round(f.Level.Value * 100) : ""); }

        static StatusChange Ch(StatusKind kind, float level = 0, bool on = true, string name = "") { return new StatusChange { Kind = kind, Level = level, On = on, Name = name }; }

        static void PopupMessages()
        {
            Lang.Use("en");
            Func<StatusChange, string> of = c => Shown(StatusFlash.Of(c));
            Eq("volume Speaker [60%] 60", of(Ch(StatusKind.Volume, .6f)), "volume");
            Eq("volume Speaker [50%] 50", of(Ch(StatusKind.Volume, .5f)), "loud from half up");
            Eq("volume SpeakerLow [49%] 49", of(Ch(StatusKind.Volume, .49f)), "quiet below");
            Eq("volume SpeakerZero [0%] 0", of(Ch(StatusKind.Volume, 0)), "nothing");
            Eq("volume Speaker off [40%] 40", of(Ch(StatusKind.Volume, .4f, false)), "muted");
            Eq("output Outputs [Headset] ", of(Ch(StatusKind.Output, .4f, true, "Headset")) + " ", "a new device: its name, no bar");
            Eq("output Outputs [Unnamed device]", of(Ch(StatusKind.Output)), "a device without a name");
            Eq("mic Mic [Microphone on]", of(Ch(StatusKind.Microphone)), "microphone on");
            Eq("mic Mic off [Microphone muted]", of(Ch(StatusKind.Microphone, 0, false)), "microphone muted");
            Eq("caps Caps on [Caps Lock on]", of(Ch(StatusKind.CapsLock)), "Caps Lock on");
            Eq("caps Caps [Caps Lock off]", of(Ch(StatusKind.CapsLock, 0, false)), "Caps Lock off");
            Eq("num NumLock on [Num Lock on]", of(Ch(StatusKind.NumLock)), "Num Lock on");
            Eq("num NumLock [Num Lock off]", of(Ch(StatusKind.NumLock, 0, false)), "Num Lock off");
            var unsure = Ch(StatusKind.CapsLock, 0, false); unsure.Known = false;
            Eq("caps Caps [Caps Lock]", of(unsure), "an unsure state is not claimed");
            unsure = Ch(StatusKind.NumLock); unsure.Known = false;
            Eq("num NumLock [Num Lock]", of(unsure), "also if On says something");
            Eq("charger Battery on [Plugged in \u00b7 40%]", of(Ch(StatusKind.Charger, .4f)), "plugged in");
            Eq("charger Battery [On battery \u00b7 40%]", of(Ch(StatusKind.Charger, .4f, false)), "unplugged");
            Eq("charger Battery [On battery]", of(Ch(StatusKind.Charger, 0, false)), "charge not known: no number");
            Eq("low BatteryLow [Battery low \u00b7 10%]", of(Ch(StatusKind.BatteryLow, .1f, false)), "low battery");
            Eq("brightness Sun [70%] 70", of(Ch(StatusKind.Brightness, .7f)), "brightness");
            Eq(true, StatusFlash.Of(Ch(StatusKind.BatteryLow, .1f)).Ms > StatusFlash.Of(Ch(StatusKind.Volume, .1f)).Ms, "a warning stays longer");
            Lang.Use("tr");
            Eq("%40", StatusFlash.Of(Ch(StatusKind.Volume, .4f)).Text, "percent as Turkish writes it");
            Lang.Use("de");
            Eq("40 %", StatusFlash.Of(Ch(StatusKind.Volume, .4f)).Text, "and German");
            Lang.Use("en");
        }

        static void PopupFilter()
        {
            var said = new List<FlashInfo>();
            long now = 100000;
            var flash = new StatusFlash(f => { said.Add(f); return true; }, new StatusWatch(a => a(), () => new FakeSound()));
            flash.Now = () => now;
            flash.Battery = () => true;
            var all = new Settings { IslandLocks = true };
            var kinds = (StatusKind[])Enum.GetValues(typeof(StatusKind));
            Func<string> say = () =>
            {
                var got = new List<string>();
                foreach (var k in kinds)
                {
                    said.Clear(); now += 10000;
                    flash.Changed(Ch(k, .5f));
                    if (said.Count > 0) got.Add(k.ToString());
                }
                return string.Join(" ", got);
            };
            flash.Want(all);
            Eq(string.Join(" ", kinds), say(), "everything on");
            flash.Want(new Settings { IslandSound = false }); Eq("Microphone Charger BatteryLow Brightness", say(), "sound off; lock keys off by default");
            flash.Want(new Settings { IslandMic = false, IslandBattery = false }); Eq("Volume Output Brightness", say(), "microphone and battery off");
            flash.Want(new Settings { IslandBrightness = false, IslandSound = false, IslandMic = false, IslandBattery = false, IslandLocks = true }); Eq("CapsLock NumLock", say(), "lock keys only");
            flash.Want(new Settings { Island = IslandMode.Off, IslandLocks = true }); Eq("", say(), "no island, no messages");
            flash.Battery = () => false;
            flash.Want(all); Eq("Volume Output Microphone CapsLock NumLock", say(), "a PC without a battery has neither battery nor brightness");
            flash.Battery = () => true;
            flash.Want(all);

            said.Clear(); var own = Ch(StatusKind.Volume, .5f); own.Ours = true;
            var quiet = Ch(StatusKind.Microphone, 0, false); quiet.Ours = true;
            flash.Changed(own); flash.Changed(quiet);
            Eq(0, said.Count, "what our own sliders do is not said");

            // Unplugging often changes the brightness too: the charger message stays
            said.Clear(); now += 10000;
            flash.Changed(Ch(StatusKind.Charger, .5f, false)); now += 500; flash.Changed(Ch(StatusKind.Brightness, .3f));
            Eq("charger", string.Join(" ", said.Select(f => f.Kind)), "brightness that follows the charger is not said");
            now += StatusFlash.AfterCharger; flash.Changed(Ch(StatusKind.Brightness, .4f));
            Eq("charger brightness", string.Join(" ", said.Select(f => f.Kind)), "later it is");

            // After sleep or unlock the devices and the power settle
            foreach (bool sleep in new[] { false, true })
            {
                now += 10000; said.Clear();
                flash.Away(true);
                flash.Changed(Ch(StatusKind.Output, 0, true, "Speakers")); flash.Changed(Ch(StatusKind.Charger, .5f));
                Eq(0, said.Count, "nothing about the surroundings while away");
                now += sleep ? 3600000 : 100;
                flash.Away(false);
                now += StatusFlash.AfterWake - 1;
                flash.Changed(Ch(StatusKind.Output, 0, true, "Speakers")); flash.Changed(Ch(StatusKind.Charger, .5f)); flash.Changed(Ch(StatusKind.Brightness, .5f));
                Eq(0, said.Count, "nor just after coming back");
                flash.Changed(Ch(StatusKind.Volume, .5f));
                Eq("volume", string.Join(" ", said.Select(f => f.Kind)), "but the volume keys answer at once");
                now += 1; said.Clear();
                flash.Changed(Ch(StatusKind.Output, 0, true, "Speakers"));
                Eq(1, said.Count, "then all is as before");
            }
            flash.Dispose();
        }

        /// <summary>What Windows is asked to tell us, by the settings. Sound is made up; keys, power and brightness are Windows' own.</summary>
        static void PopupWatching()
        {
            var fake = new FakeSound();
            var queue = new Queue<Action>();
            var watch = new StatusWatch(queue.Enqueue, () => fake);
            var said = new List<FlashInfo>();
            var flash = new StatusFlash(f => { said.Add(f); return true; }, watch);
            flash.Battery = () => false;
            Func<string> hears = () => watch.HearsDevices + " " + watch.HearsKeys;

            flash.Update(new Settings());
            Eq("True False", hears(), "by default the sound is watched, the keys are not");
            flash.Update(new Settings());
            Eq(1, fake.Outputs.Count, "another settings change starts nothing again");
            flash.Update(new Settings { IslandLocks = true }); Eq("True True", hears(), "keys on while running");
            flash.Update(new Settings()); Eq("True False", hears(), "and off");
            var none = new Settings { IslandSound = false, IslandMic = false };
            flash.Update(none);
            Eq("False False True", hears() + " " + fake.Outputs[0].Closed, "all off: nothing is watched");
            flash.Update(new Settings { Island = IslandMode.Off, IslandLocks = true });
            Eq("False False", hears(), "nor without the island");
            flash.Update(new Settings());
            Eq(2, fake.Outputs.Count, "on again");
            while (queue.Count > 0) queue.Dequeue()();
            Eq(0, said.Count, "the first reading is not said");
            System.Threading.Thread.Sleep(StatusDecider.Merge + 20);
            fake.Outputs[1].Heard(0.7f, false, false);
            while (queue.Count > 0) queue.Dequeue()();
            Eq("70%", string.Join(" ", said.Select(f => f.Text)), "a change goes all the way to the island");
            flash.Dispose(); flash.Dispose();
            Eq("False False", hears(), "nothing is left");
        }

        /// <summary>A StatusFlash with made-up sound, power and clock, and an island that can be busy.</summary>
        sealed class Pop : IDisposable
        {
            public readonly CountingSound Sound = new CountingSound();
            public readonly System.Collections.Concurrent.ConcurrentQueue<Action> Queue = new System.Collections.Concurrent.ConcurrentQueue<Action>();
            public readonly List<FakeWait> Waits = new List<FakeWait>();
            public readonly List<string> Said = new List<string>();
            public readonly StatusWatch Watch;
            public readonly StatusFlash Flash;
            public PowerNow Power = new PowerNow { Battery = true, Percent = 50 };
            public long Time = 100000;
            public bool Can = true, HasBattery = true;
            public int Opened, Closed;

            public Pop()
            {
                Watch = new StatusWatch(Queue.Enqueue, () => Sound);
                Watch.After = FakeWait.Into(Waits);
                Watch.Battery = () => HasBattery;
                Watch.State = () => Power;
                Watch.OpenBrightness = heard => { System.Threading.Interlocked.Increment(ref Opened); return new Gone { Do = () => Closed++ }; };
                Flash = new StatusFlash(f => { if (Can) Said.Add(f.Text); return Can; }, Watch);
                Flash.Now = () => Time;
                Flash.Battery = () => HasBattery;
            }
            public void Run() { Action a; while (Queue.TryDequeue(out a)) a(); }
            /// <summary>Brightness is opened on a worker thread.</summary>
            public int Settle(int opened) { System.Threading.SpinWait.SpinUntil(() => Opened >= opened && !Queue.IsEmpty, 1000); Run(); return Opened; }
            public string Take() { var s = string.Join(", ", Said); Said.Clear(); return s; }
            public void Dispose() { Flash.Dispose(); }
        }

        sealed class Gone : IDisposable { public Action Do; public void Dispose() { Do(); } }

        sealed class CountingSound : ISound
        {
            public readonly int[] Opens = new int[2];
            public bool Muted, Disposed;
            public Action<int> Changed;
            public void Watch(Action<int> changed) { Changed = changed; Disposed = false; }
            public SoundDevice Open(int flow, Action<float, bool, bool> heard) { Opens[flow]++; return new SoundDevice { Id = "d" + flow, Name = "Device", Level = .5f, Muted = Muted }; }
            public void Dispose() { Disposed = true; }
        }

        static void PopupLowHeld()
        {
            using (var p = new Pop())
            {
                Func<bool> low = () => { p.Power.Percent = 10; p.Can = false; p.Flash.Changed(Ch(StatusKind.BatteryLow, .1f)); p.Can = true; return true; };
                p.Flash.Update(new Settings()); p.Run();
                low(); p.Power.Percent = 8;
                p.Can = false; p.Flash.Retry(); p.Can = true;
                p.Flash.Retry();
                Eq("Battery low \u00b7 8%", p.Take(), "a warning that could not be shown is said later, with the charge there is then");
                p.Flash.Retry();
                Eq("", p.Take(), "once");
                low(); p.Flash.Away(true); p.Flash.Away(false);
                Eq("Battery low \u00b7 10%", p.Take(), "after unlock or sleep");
                low(); p.Flash.IslandChanged(false);
                Eq("Battery low \u00b7 10%", p.Take(), "when the island can show again");
                low(); p.Watch.ReadPower();
                Eq("Battery low \u00b7 10%", p.Take(), "at the next news of the battery");
                low(); p.Power.Online = true; p.Flash.Retry(); p.Power.Online = false; p.Flash.Retry();
                Eq("", p.Take(), "not once the charger is in");
                low(); p.Power.Percent = 30; p.Flash.Retry(); p.Power.Percent = 10; p.Flash.Retry();
                Eq("", p.Take(), "nor once it is not low any more");
                low(); p.Flash.Update(new Settings { IslandBattery = false }); p.Flash.Update(new Settings()); p.Flash.Retry();
                Eq("", p.Take(), "nor after battery messages were switched off");
                p.Flash.Changed(Ch(StatusKind.BatteryLow, .1f)); p.Take(); p.Flash.Retry();
                Eq("", p.Take(), "one that was seen is not repeated");
                p.Flash.Session(true); low(); p.Flash.Away(true); p.Flash.Away(false); p.Flash.IslandChanged(false);
                Eq("", p.Take(), "woken but still locked: it waits");
                p.Flash.Session(false);
                Eq("Battery low \u00b7 10%", p.Take(), "until the unlock");
                // Behind the lock screen the island counts as shown and takes what it is given
                p.Flash.Session(true); p.Flash.Away(true); p.Flash.Away(false);
                p.Power.Percent = 10; p.Flash.Changed(Ch(StatusKind.BatteryLow, .1f));
                Eq("", p.Take(), "a new warning is not spent behind the lock screen");
                p.Flash.Session(false); p.Flash.IslandChanged(false); p.Flash.Retry();
                Eq("Battery low \u00b7 10%", p.Take(), "it is said once, after the unlock");
            }
        }

        static void PopupLowAndBrightness()
        {
            using (var p = new Pop())
            {
                p.Flash.Want(new Settings());
                p.Flash.Changed(Ch(StatusKind.BatteryLow, .1f)); p.Time += 3900; p.Flash.Changed(Ch(StatusKind.Brightness, .3f));
                Eq("Battery low \u00b7 10%", p.Take(), "brightness does not cover the warning");
                p.Time += 200; p.Flash.Changed(Ch(StatusKind.Brightness, .4f));
                Eq("40%", p.Take(), "once the warning is over it is said");
                p.Power.Percent = 10; p.Can = false; p.Flash.Changed(Ch(StatusKind.BatteryLow, .1f)); p.Can = true;
                p.Time += 60000; p.Flash.Retry(); p.Time += 1000; p.Flash.Changed(Ch(StatusKind.Brightness, .3f));
                Eq("Battery low \u00b7 10%", p.Take(), "nor one said late");
            }
        }

        static void PopupRamp()
        {
            var d = new StatusDecider(); long t = 0;
            Func<int, string> at = v => { t += 1000; d.Brightness(v, t); return Said(d, t); };
            at(70);
            Eq("|||", string.Join("|", new[] { 69, 68, 65, 62 }.Select(at)), "a slow ramp, each step under 4 points, stays silent");
            Eq("Brightness 66 on", at(66), "a step of 4 is said");
            t += 1000; Eq("", at(63), "3 is not, once the last one is a while ago");
            Eq("Brightness 73 on", at(73), "a key press is");

            d = new StatusDecider(); t = 0;
            Func<int, int, string> after = (ms, v) => { t += ms; d.Brightness(v, t); return Said(d, t); };
            after(0, 50);
            Eq("60 63 66 69 72 75", string.Join(" ", new[] { 60, 63, 66, 69, 72, 75 }.Select(v => after(100, v).Replace("Brightness ", "").Replace(" on", ""))), "small steps after a said one keep its number right");
            Eq("Brightness 76 on", after(1400, 76), "each update renews the time");
            Eq("Brightness 77 on", after(1400, 77), "again");
            Eq("", after(1600, 78), "after a pause a small step is silent");
            Eq("", after(100, 79), "and starts nothing");
        }

        static void PopupOutputThenVolume()
        {
            using (var p = new Pop())
            {
                p.Flash.Want(new Settings());
                Action<float, bool> volume = (v, on) => p.Flash.Changed(Ch(StatusKind.Volume, v, on));
                p.Flash.Changed(Ch(StatusKind.Output, .5f, true, "Headset"));
                p.Time += 200; volume(.6f, true);
                Eq("Headset", p.Take(), "the new device's name stays readable");
                p.Time += 100; volume(.6f, false); p.Time += 100; volume(.6f, true);
                Eq("60%, 60%", p.Take(), "muting is said, and so is unmuting");
                p.Time += 10000; p.Flash.Changed(Ch(StatusKind.Output, .5f, false, "Speakers"));
                p.Time += 200; volume(.3f, false);
                Eq("Speakers", p.Take(), "a device that is muted already");
                p.Time += StatusFlash.AfterOutput; volume(.4f, false);
                Eq("40%", p.Take(), "after a second the volume is said again");
            }
        }

        static void PopupSources()
        {
            using (var p = new Pop())
            {
                Func<string> hears = () => p.Watch.HearsOutput + " " + p.Watch.HearsMic + " " + p.Watch.HearsPower;
                p.Flash.Update(new Settings { IslandBrightness = false, IslandMic = false }); p.Run();
                System.Threading.Thread.Sleep(50);
                Eq("True False True 0 0", hears() + " " + p.Sound.Opens[1] + " " + p.Opened, "microphone and brightness off: neither is opened");
                p.Flash.Update(new Settings());
                Eq("True True True 1", hears() + " " + p.Settle(1), "switched on while running");
                p.Flash.Update(new Settings { IslandBrightness = false, IslandSound = false });
                Eq("False True True 1", hears() + " " + p.Closed, "switched off while running: closed");
                p.Flash.Update(new Settings { IslandBrightness = false, IslandSound = false, IslandMic = false });
                Eq("False False True True", hears() + " " + p.Sound.Disposed, "no sound at all");
                p.Sound.Muted = true; p.Said.Clear();
                p.Flash.Update(new Settings { IslandBattery = false, IslandBrightness = false }); p.Run();
                Eq("True True False", hears(), "battery and brightness off: power is not watched");
                Eq("", p.Take(), "what changed while it was off is not said");
                p.Flash.Update(new Settings { IslandBattery = false }); p.Settle(2);
                Eq("True True False 2", hears() + " " + p.Opened, "brightness without battery messages");
                p.Flash.Update(new Settings { IslandBattery = false, IslandBrightness = false });
                p.Flash.Update(new Settings { IslandBattery = false }); p.Flash.Update(new Settings { IslandBattery = false, IslandBrightness = false });
                System.Threading.SpinWait.SpinUntil(() => p.Opened >= 3, 1000); System.Threading.Thread.Sleep(50); p.Run();
                Eq(p.Opened, p.Closed, "switched off while still opening: closed too");
            }
        }

        static void PopupOverGame()
        {
            using (var p = new Pop())
            {
                p.HasBattery = false;
                var keys = new Settings { IslandLocks = true };
                p.Flash.Update(keys);
                Eq(true, p.Watch.HearsKeys, "keys watched");
                p.Flash.IslandChanged(true);
                Eq(false, p.Watch.HearsKeys, "not while the island is hidden over a game");
                p.Flash.Update(keys);
                Eq(false, p.Watch.HearsKeys, "also after a settings change");
                p.Flash.IslandChanged(false); p.Run();
                Eq("True ", p.Watch.HearsKeys + " " + p.Take(), "back afterwards, and nothing is said about the meantime");
            }
            using (var r = new Rig())
            {
                var seen = new List<bool>();
                r.Form.SightChanged += () => seen.Add(r.Form.HiddenByGame);
                Action<Action> does = a => { a(); r.Pump(); };
                does(() => r.Form.Game_(true));
                does(() => r.Form.Game_(false));
                Eq("True False", string.Join(" ", seen), "the island tells of hiding over a game and coming back");
            }
            using (var r = new Rig())
            {
                int told = 0;
                r.Form.SightChanged += () => told++;
                r.Form.Open_(); r.Pump(); r.Form.Collapse(); r.Pump();
                Eq(1, told, "and of closing");
            }
        }

        static void PopupAfterUnlock()
        {
            using (var p = new Pop())
            {
                p.Flash.Update(new Settings { IslandSound = false, IslandMic = false, IslandBrightness = false });
                // before the lock, at the unlock, at the end of the quiet time
                Func<bool, bool, bool, string> run = (before, unlock, end) =>
                {
                    p.Time += 100000; p.Power.Online = before; p.Flash.Away(true);
                    p.Power.Online = unlock; p.Flash.Away(false); p.Flash.Away(false);
                    p.Power.Online = end; p.Time += StatusFlash.AfterWake;
                    var waited = FakeWait.RunAll(p.Waits);
                    return waited + " " + p.Take();
                };
                Eq("4000 Plugged in \u00b7 50%", run(false, false, true), "plugged in during the quiet time: said at its end");
                Eq("4000 On battery \u00b7 50%", run(true, true, false), "pulled out too");
                Eq("4000 ", run(false, true, true), "changed while locked: not said");
                Eq("4000 ", run(true, false, true), "there and back as before the lock: not said");
                Eq("4000 ", run(false, false, false), "no change");
                p.Time += 100000; p.Power.Online = false; p.Flash.Session(true); p.Flash.Away(true); p.Flash.Away(false);
                p.Power.Online = true; p.Time += StatusFlash.AfterWake; FakeWait.RunAll(p.Waits);
                Eq("", p.Take(), "woken but still locked: the charger is not said");
                p.Flash.Session(false);
                p.Flash.Away(true); p.Flash.Away(false); p.Flash.Update(new Settings { IslandBattery = false });
                Eq(0, p.Waits.Count, "nothing waits once battery messages are off");
            }
        }

        static void PopupTexts()
        {
            var shift = new Dictionary<string, string> { { "de", "Umschalt" }, { "fr", "Maj)" }, { "es", "Mayús)" }, { "it", "Maiusc)" } };
            var silent = new List<string>();
            foreach (var l in Lang.Available)
            {
                Lang.Use(l.Key);
                string word;
                if (!shift.TryGetValue(l.Key, out word)) word = "Shift";
                if (!Lang.T("popup.locks.help").Contains(word)) silent.Add(l.Key);
            }
            Eq("", string.Join(" ", silent), "every language says that Shift is looked at too");
            Lang.Use("en"); Eq(true, Lang.T("popup.battery.help").Contains("plugged in or unplugged"), "battery help in English");
            Lang.Use("tr"); Eq(true, Lang.T("popup.battery.help").Contains("takılınca veya çıkarılınca"), "and in Turkish");
            Lang.Use("en");
        }

        /// <summary>A held volume key: one message that changes in place.</summary>
        static void PopupOnIsland()
        {
            using (var r = new Rig())
            {
                var flash = new StatusFlash(r.Form.Flash, new StatusWatch(a => a(), () => new FakeSound()));
                flash.Want(new Settings());
                flash.Changed(Ch(StatusKind.Volume, 1));
                var size = r.Form.Now;
                foreach (var v in new[] { .98f, .5f, .08f, 0f }) flash.Changed(Ch(StatusKind.Volume, v));
                Eq("0% " + size, r.Form.FlashText + " " + r.Form.Now, "updated in place, without shaking");
                r.Form.EndFlash_();
                Eq("", r.Form.FlashText, "and it ends like any other");
                flash.Dispose();
            }
        }
    }
}
