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
            int said = 0;
            w.Changed += c => said++;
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
            Action[] pending;
            lock (waiting) { pending = waiting.ToArray(); waiting.Clear(); }
            foreach (var a in pending) a();
            Eq(0, said, "starting says nothing");
            w.Stop(); w.Stop(); w.Dispose();
        }
    }
}
