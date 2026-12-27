using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;

namespace BetterNotifications
{
    static partial class Tests
    {
        static void Status()
        {
            StatusSound();
            StatusMerging();
            StatusKeysAndBrightness();
            StatusPower();
            StatusNotification();
            StatusHeld();
            StatusLocks();
            StatusCallbacks();
            StatusOwnChanges();
            StatusStartStop();
        }

        static string Said(StatusDecider d, long now)
        {
            return string.Join(", ", d.Take(now).Select(c => c.Kind + " " + (int)Math.Round(c.Level * 100) + (c.On ? " on" : " off") + (c.Name.Length > 0 ? " " + c.Name : "") + (c.Ours ? " ours" : "")));
        }

        static void StatusSound()
        {
            var d = new StatusDecider();
            d.Output("a", "Speakers", 0.5f, false, false, 0);
            Eq("", Said(d, 0), "the first volume reading is silent");
            d.Output("a", "", 0.501f, false, false, 1000);
            Eq("", Said(d, 1000), "the same volume again is silent");
            d.Output("a", "", 0.6f, false, false, 2000);
            Eq("Volume 60 on", Said(d, 2000), "volume changed");
            d.Output("a", "", 0.6f, true, true, 3000);
            Eq("Volume 60 off ours", Said(d, 3000), "our own mute is marked");
            d.Output("b", "Headset", 0.2f, false, false, 4000);
            Eq("Output 20 on Headset", Said(d, 4000), "another device: its name, and no volume change");
            d.Output("b", "", 0.2f, false, false, 5000);
            Eq("", Said(d, 5000), "the new device's values are the ones known");
            d.Output("", "", 0, false, false, 6000);
            Eq("", Said(d, 6000), "no device left: silent");
            d.Output("a", "Speakers", 0.6f, false, false, 7000);
            Eq("Output 60 on Speakers", Said(d, 7000), "a device comes back");

            var none = new StatusDecider();
            none.Output("", "", 0, false, false, 0);
            none.Output("a", "Speakers", 0.5f, false, false, 1000);
            Eq("Output 50 on Speakers", Said(none, 1000), "started without a device, then one is plugged in");

            d = new StatusDecider();
            d.Microphone("m", false, false, 0);
            Eq("", Said(d, 0), "the first microphone reading is silent");
            d.Microphone("m", false, false, 1000);
            Eq("", Said(d, 1000), "microphone level changes are not said");
            d.Microphone("m", true, false, 2000);
            Eq("Microphone 0 off", Said(d, 2000), "microphone muted");
            d.Microphone("n", false, false, 3000);
            Eq("", Said(d, 3000), "another microphone is not an unmute");
        }

        static void StatusMerging()
        {
            var d = new StatusDecider();
            d.Output("a", "", 0.5f, false, false, 0);
            d.Output("a", "", 0.52f, false, false, 1000);
            Eq("Volume 52 on", Said(d, 1000), "the first of a run goes out at once");
            d.Output("a", "", 0.54f, false, false, 1010);
            d.Output("a", "", 0.56f, false, false, 1020);
            Eq("", Said(d, 1020), "the next ones wait");
            Eq(StatusDecider.Merge - 20, d.Wait(1020), "until the moment is over");
            Eq("Volume 56 on", Said(d, 1000 + StatusDecider.Merge), "then only the latest");
            Eq(-1, d.Wait(1100), "nothing waits");
            d.Output("a", "", 0.56f, true, false, 2000);
            Said(d, 2000);
            d.Output("a", "", 0.56f, false, false, 2010);
            d.Output("a", "", 0.56f, true, false, 2020);
            Eq("", Said(d, 3000), "toggled and back within the moment: nothing more");
            d.Output("a", "", 0.7f, true, false, 4000);
            Said(d, 4000);
            d.Output("a", "", 0.8f, true, false, 4010);
            d.Output("b", "Headset", 0.1f, false, false, 4020);
            Eq("Output 10 on Headset", Said(d, 5000), "what waited for the old device is dropped");
        }

        static void StatusKeysAndBrightness()
        {
            var d = new StatusDecider();
            d.Lock(StatusKind.CapsLock, false, 0);
            d.Lock(StatusKind.NumLock, true, 0);
            d.Brightness(70, 0);
            Eq("", Said(d, 0), "first key and brightness readings are silent");
            d.Lock(StatusKind.CapsLock, true, 1000);
            d.Lock(StatusKind.NumLock, true, 1000);
            d.Brightness(70, 1000);
            Eq("CapsLock 0 on", Said(d, 1000), "only what changed");
            d.Lock(StatusKind.NumLock, false, 2000);
            d.Brightness(40, 2000);
            Eq("NumLock 0 off, Brightness 40 on", Said(d, 2000), "num lock and brightness");
            d.ForgetLocks();
            d.Lock(StatusKind.CapsLock, false, 3000);
            Eq("", Said(d, 3000), "switched off and on again: the key's state is not news");
        }

        static void StatusPower()
        {
            var d = new StatusDecider();
            d.Power(false, false, 5, 0); d.Power(false, true, 5, 1000);
            Eq("", Said(d, 2000), "no battery, nothing");

            d = new StatusDecider();
            long t = 0;
            Func<bool, int, string> at = (online, percent) => { t += 1000; d.Power(true, online, percent, t); return Said(d, t); };
            Eq("", at(true, 50), "the first power reading is silent");
            Eq("Charger 50 off", at(false, 50), "unplugged");
            Eq("", at(false, 21), "not low yet");
            Eq("BatteryLow 20 off", at(false, 20), "low at 20");
            Eq("", at(false, 19), "once");
            Eq("Charger 19 on", at(true, 19), "plugged in");
            Eq("Charger 19 off", at(false, 19), "plugging in and out does not warn again");
            Eq("BatteryLow 10 off", at(false, 10), "low at 10");
            Eq("", at(false, 8), "once");
            Eq("", at(false, 255), "unknown charge says nothing");
            Eq("Charger 90 on", at(true, 90), "charged up");
            at(false, 90);
            Eq("BatteryLow 9 off", at(false, 9), "after charging it warns again, one warning for a jump past both");

            d = new StatusDecider(); t = 0;
            Eq("", at(false, 15), "already low at the start: silent");
            Eq("", at(false, 14), "and not warned for 20");
            Eq("BatteryLow 10 off", at(false, 10), "but warned at 10");
        }

        static void StatusHeld()
        {
            var d = new StatusDecider();
            d.Output("a", "A", 0.5f, false, false, 0);
            d.Output("b", "B", 0.5f, false, false, 1000);
            Said(d, 1000);
            d.Output("c", "C", 0.5f, false, false, 1010);
            d.Output("", "", 0, false, false, 1020);
            Eq("", Said(d, 2000), "a device that left before it was named is not named");
            d.Output("b", "B", 0.5f, false, false, 3000);
            Said(d, 3000);
            d.Output("c", "C", 0.5f, false, false, 3010);
            d.Output("b", "B", 0.5f, false, false, 3020);
            Eq("", Said(d, 4000), "there and back within the moment");
            d.Output("c", "C", 0.5f, false, false, 5000);
            d.Output("d", "D", 0.5f, false, false, 5010);
            d.Output("d", "", 0.3f, false, false, 5020);
            Eq("Output 50 on C, Volume 30 on", Said(d, 5020), "volume of a device not yet named");
            Eq("Output 30 on D", Said(d, 6000), "it is named with its latest volume");

            d = new StatusDecider();
            d.Microphone("m", false, false, 0);
            d.Microphone("m", true, false, 1000);
            Said(d, 1000);
            d.Microphone("m", false, false, 1010);
            d.Microphone("n", true, false, 1020);
            Eq("", Said(d, 2000), "the old microphone's news is dropped with it");
        }

        static void StatusLocks()
        {
            var k = new LockTracker(false, false, true);
            Func<string> now = () => (k.Caps ? "C" : "-") + (k.Num ? "N" : "-");
            Eq("-N", now(), "starts from what it is told");
            k.Key(0x14, false, false); k.Key(0x14, false, false); k.Key(0x14, false, false);
            Eq("CN", now(), "a held key repeats but counts once");
            k.Key(0x14, true, false); k.Key(0x10, false, false);
            Eq("CN", now(), "Shift leaves Caps Lock alone");
            k.Key(0x14, false, false); k.Key(0x14, true, false); k.Key(0x90, false, false); k.Key(0x90, true, false);
            Eq("--", now(), "both switch off");
            k.Set(true, true);
            Eq("CN", now(), "a trusted reading wins");

            k = new LockTracker(true, false, false);
            k.Key(0x14, false, false); k.Key(0x14, true, false); k.Key(0x14, false, false); k.Key(0x14, true, false);
            Eq(true, k.Caps, "with Shift to turn off, Caps Lock only turns on");
            k.Key(0x10, false, true);
            Eq(true, k.Caps, "the arrow keys' made-up Shift does nothing");
            k.Key(0x10, false, false);
            Eq(false, k.Caps, "Shift turns it off");

            var b = new Backoff();
            Eq("500 1000 2000 4000 8000 -1 -1", string.Join(" ", Enumerable.Range(0, 7).Select(i => b.Next())), "longer every time, then gives up");
            b.Reset();
            Eq(500, b.Next(), "a new notification starts over");
        }

        sealed class FakeDevice : SoundDevice
        {
            public Action<float, bool, bool> Heard;
            public bool Closed;
            public override void Dispose() { Closed = true; }
        }

        sealed class FakeSound : ISound
        {
            public Action<int> Changed;
            public readonly List<FakeDevice> Outputs = new List<FakeDevice>();
            public bool Broken;
            public float Level = 0.5f;
            public int Tries;
            public void Watch(Action<int> changed) { Changed = changed; }
            public SoundDevice Open(int flow, Action<float, bool, bool> heard)
            {
                if (flow != 0) return null;
                Tries++;
                if (Broken) throw new InvalidOperationException();
                var d = new FakeDevice { Id = "a", Name = "Speakers", Level = Level, Heard = heard };
                Outputs.Add(d);
                return d;
            }
            public void Dispose() { }
        }

        /// <summary>The watcher with a made-up sound system, and a queue for what goes to the UI thread.</summary>
        static void StatusCallbacks()
        {
            var fake = new FakeSound();
            var queue = new Queue<Action>();
            var said = new List<string>();
            var waits = new List<KeyValuePair<int, Action>>();
            var w = new StatusWatch(queue.Enqueue, () => fake);
            w.After = (ms, what) => { waits.Add(new KeyValuePair<int, Action>(ms, what)); return new System.IO.MemoryStream(); };
            w.Changed += c => said.Add(c.Kind + " " + (int)Math.Round(c.Level * 100) + (c.Ours ? " ours" : ""));
            Action run = () => { while (queue.Count > 0) queue.Dequeue()(); };
            Action rest = () => System.Threading.Thread.Sleep(StatusDecider.Merge + 20);

            w.Start(); run();
            var first = fake.Outputs[0];
            first.Heard(0.5f, false, false); run();
            Eq("", string.Join(", ", said), "starting says nothing, and neither does the same value");
            first.Heard(0.7f, false, true); fake.Level = 0.7f; run();
            Eq("Volume 70 ours", string.Join(", ", said), "a callback gets through");

            fake.Changed(0); run();
            Eq("True 2", first.Closed + " " + fake.Outputs.Count, "the same device is opened again after a change");
            said.Clear(); rest();
            first.Heard(0.1f, false, false); run();
            Eq("", string.Join(", ", said), "the old endpoint is not believed");
            fake.Changed(-1); run();
            Eq(3, fake.Outputs.Count, "a device state change opens again too");

            fake.Broken = true; fake.Tries = 0;
            fake.Changed(0); run();
            for (int i = 0; i < waits.Count && i < 20; i++) waits[i].Value();
            Eq("500 1000 2000 4000 8000", string.Join(" ", waits.Select(x => x.Key)), "tried again with growing delays");
            Eq(6, fake.Tries, "and then no more");
            waits.Clear(); fake.Broken = false;
            fake.Changed(0); run();
            Eq(true, w.HearsOutput, "the next notification tries again");

            said.Clear(); rest();
            var last = fake.Outputs[fake.Outputs.Count - 1];
            last.Heard(0.9f, false, false);
            fake.Changed(0);
            w.Stop(); int count = fake.Outputs.Count;
            run();
            Eq("0 " + count, said.Count + " " + fake.Outputs.Count, "what arrives after Stop does nothing");
            last.Heard(0.2f, false, false);
            w.Start(); run();
            Eq("", string.Join(", ", said), "nor after a new Start");
            w.Stop();
        }

        /// <summary>Records what Volume passes to Windows.</summary>
        sealed class FakeEndpoint : Volume.IAudioEndpointVolume
        {
            public readonly List<Guid> Contexts = new List<Guid>();
            public void SetMasterVolumeLevelScalar(float level, ref Guid context) { Contexts.Add(context); }
            public void SetMute(bool mute, ref Guid context) { Contexts.Add(context); }
            public void RegisterControlChangeNotify(IntPtr notify) { }
            public void UnregisterControlChangeNotify(IntPtr notify) { }
            public void GetChannelCount(out int count) { count = 0; }
            public void SetMasterVolumeLevel(float db, ref Guid context) { }
            public void GetMasterVolumeLevel(out float db) { db = 0; }
            public void GetMasterVolumeLevelScalar(out float level) { level = 0; }
            public void SetChannelVolumeLevel(uint channel, float db, ref Guid context) { }
            public void SetChannelVolumeLevelScalar(uint channel, float level, ref Guid context) { }
            public void GetChannelVolumeLevel(uint channel, out float db) { db = 0; }
            public void GetChannelVolumeLevelScalar(uint channel, out float level) { level = 0; }
            public void GetMute(out bool mute) { mute = false; }
        }

        static void StatusOwnChanges()
        {
            var e = new FakeEndpoint();
            Volume.SetOwn(e, 0.5f);
            Volume.SetOwn(e, true);
            Eq("True True", string.Join(" ", e.Contexts.Select(c => c == StatusWatch.OwnContext)), "our volume and mute changes carry our context");
        }

        /// <summary>The bytes Windows hands to the volume callback.</summary>
        static void StatusNotification()
        {
            var data = System.Runtime.InteropServices.Marshal.AllocHGlobal(32);
            var got = "";
            var e = new StatusWatch.VolumeEvents { Heard = (level, mute, ours) => got = (int)Math.Round(level * 100) + " " + mute + " " + ours };
            foreach (var context in new[] { StatusWatch.OwnContext, Guid.Empty })
            {
                System.Runtime.InteropServices.Marshal.Copy(context.ToByteArray(), 0, data, 16);
                System.Runtime.InteropServices.Marshal.WriteInt32(data, 16, 1);
                System.Runtime.InteropServices.Marshal.Copy(new[] { 0.25f }, 0, IntPtr.Add(data, 20), 1);
                e.OnNotify(data);
                Eq("25 True " + (context == StatusWatch.OwnContext), got, "volume notification is read");
            }
            System.Runtime.InteropServices.Marshal.FreeHGlobal(data);
        }

        /// <summary>With the real sound service, only reading.</summary>
        static void StatusStartStop()
        {
            var waiting = new List<Action>();
            var w = new StatusWatch(a => { lock (waiting) waiting.Add(a); });
            w.Keys = true;
            if (new CoreAudioOutput().DefaultId().Length == 0) Console.WriteLine("No sound device: sound watching is not covered");
            Action<int> run = n => { for (int i = 0; i < n; i++) { w.Start(); w.Stop(); } };
            var me = Process.GetCurrentProcess();
            Func<int> handles = () => { GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect(); me.Refresh(); return me.HandleCount; };
            run(20);
            int before = handles(), windows = GetGuiResources(me.Handle, 1);
            run(200);
            int grown = handles() - before;
            Eq(true, grown < 50, "200 starts and stops leak no handles (grew by " + grown + ")");
            Eq(true, GetGuiResources(me.Handle, 1) - windows < 5, "and no windows");
            w.Start(); w.Start();
            w.Keys = false; w.Keys = true;
            Eq(true, w.HearsKeys, "Windows takes the raw input registration");
            if (new CoreAudioOutput().DefaultId().Length > 0) Eq("True True", w.HearsDevices + " " + w.HearsOutput, "Windows takes both sound callbacks");
            w.Stop(); w.Stop(); w.Dispose();
        }
    }
}
