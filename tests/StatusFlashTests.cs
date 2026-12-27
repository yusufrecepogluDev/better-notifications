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
