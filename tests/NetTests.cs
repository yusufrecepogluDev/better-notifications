using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace BetterNotifications
{
    /// <summary>The one way out, with a made-up web: nothing here goes online.</summary>
    static partial class Tests
    {
        /// <summary>Stands in for the web. Keeps what was asked; answers when told to, or at once.</summary>
        sealed class FakeWeb : IDisposable
        {
            public readonly List<NetRequest> Asked = new List<NetRequest>();
            public readonly List<TaskCompletionSource<NetAnswer>> Open = new List<TaskCompletionSource<NetAnswer>>();
            public readonly List<CancellationToken> Tokens = new List<CancellationToken>();
            public Func<NetRequest, NetAnswer> Answer;       // null: the test answers by hand
            readonly Func<NetRequest, CancellationToken, Task<NetAnswer>> before = Net.Transport;

            public FakeWeb()
            {
                Net.Switch(true);
                Net.Transport = (r, ct) =>
                {
                    var t = new TaskCompletionSource<NetAnswer>();
                    lock (Asked) { Asked.Add(r); Open.Add(t); Tokens.Add(ct); }
                    if (Answer != null) try { t.SetResult(Answer(r)); } catch (Exception ex) { t.SetException(ex); }
                    return t.Task;
                };
            }
            public int Count { get { lock (Asked) return Asked.Count; } }
            public static NetAnswer Ok(string body, int status = 200) { return new NetAnswer { Status = status, Body = Encoding.UTF8.GetBytes(body) }; }
            public void Dispose() { Net.Transport = before; Net.Switch(true); }
        }

        static void NetTests(string langDir)
        {
            foreach (var test in new Action[] { NetOff, NetCancels, NetLimits, NetSignIn, NetPictures, NetSettings, NetKeepsNothingOpen, NetRenewal, NetOffDuringConnect }) test();
            NetOneWayOut(Path.GetDirectoryName(Path.GetFullPath(langDir)));
        }

        static string Outcome(Task t)
        {
            try { if (!t.Wait(5000)) return "hangs"; return "done"; }
            catch (AggregateException e) { var x = e.InnerException; return x is OperationCanceledException ? "cancelled" : x.GetType().Name; }
        }

        static NetRequest Get(string url = "https://example.test/") { return new NetRequest { Url = url }; }

        static void NetOff()
        {
            using (var web = new FakeWeb { Answer = r => FakeWeb.Ok("hi") })
            {
                Eq("done", Outcome(Net.Send(Get(), CancellationToken.None)), "on: goes through");
                Net.Switch(false);
                Eq("cancelled 1", Outcome(Net.Send(Get(), CancellationToken.None)) + " " + web.Count, "off: nothing is sent");
                Net.Switch(true);
                Eq("done 2", Outcome(Net.Send(Get(), CancellationToken.None)) + " " + web.Count, "on again");
                Eq("ArgumentException ArgumentException 2", Outcome(Net.Send(Get("http://example.test/"), CancellationToken.None)) + " " + Outcome(Net.Send(Get("file:///c:/x"), CancellationToken.None)) + " " + web.Count, "only https");
                var stopped = new CancellationTokenSource(); stopped.Cancel();
                Eq("cancelled 2", Outcome(Net.Send(Get(), stopped.Token)) + " " + web.Count, "not wanted any more: not sent");
            }
        }

        static void NetCancels()
        {
            using (var web = new FakeWeb())
            {
                var t = Net.Send(Get(), CancellationToken.None);
                Eq(false, t.IsCompleted, "on its way");
                Net.Switch(false);
                Eq("cancelled True", Outcome(t) + " " + web.Tokens[0].IsCancellationRequested, "switching off cancels it, and tells the transport");
                Net.Switch(true);
                var late = Net.Send(Get(), CancellationToken.None);
                web.Open[0].TrySetResult(FakeWeb.Ok("old"));
                Eq(false, late.IsCompleted, "a new request is not touched by the old one");
                web.Open[1].SetResult(FakeWeb.Ok("new"));
                Eq("done new", Outcome(late) + " " + Encoding.UTF8.GetString(late.Result.Body), "and gets its own answer");
            }
        }

        static void NetLimits()
        {
            using (var web = new FakeWeb())
            {
                var t = Net.Send(new NetRequest { Url = "https://example.test/", TotalMs = 100 }, CancellationToken.None);
                Eq("TimeoutException True", Outcome(t) + " " + web.Tokens[0].IsCancellationRequested, "a time limit");
                web.Answer = r => FakeWeb.Ok(new string('x', 11));
                Eq("InvalidDataException", Outcome(Net.Send(new NetRequest { Url = "https://example.test/", MaxBytes = 10 }, CancellationToken.None)), "a size limit");
            }
        }

        static void NetSignIn()
        {
            using (var web = new FakeWeb { Answer = r => FakeWeb.Ok("{\"access_token\":\"a\"}") })
            {
                Eq("{\"access_token\":\"a\"}", DiscordAuth.Post("grant_type=x", CancellationToken.None).Result, "the answer as text");
                var r = web.Asked.Single();
                Eq("https://discord.com/api/oauth2/token|grant_type=x|BetterNotifications|15000|False", r.Url + "|" + r.Body + "|" + r.Agent + "|" + r.TotalMs + "|" + r.Redirect, "no redirect: the secret goes to discord.com and nowhere else");
                Net.Switch(false);
                Eq(null, DiscordAuth.Post("grant_type=x", CancellationToken.None).Result, "off: no sign-in step");
                Eq(1, web.Count, "and nothing sent");
            }

            // A sign-in that has run out, with the internet off: what is stored stays, and nothing is asked
            const string id = "323456789012345678";
            string dir = Path.Combine(Path.GetTempPath(), "bn-test-" + Guid.NewGuid().ToString("N")), vault = Path.Combine(dir, "d.dat");
            var server = new FakeDiscord(null);
            FakeDiscord second = null;
            try
            {
                using (var web = new FakeWeb { Answer = r => FakeWeb.Ok("{\"access_token\":\"tok-new\",\"refresh_token\":\"r2\",\"expires_in\":600000}") })
                {
                    new DiscordVault { ClientId = id, Access = "tok-old", Refresh = "r1", Expires = DateTime.UtcNow.AddDays(-1) }.Save(vault);
                    server.Answer = (cmd, args) => cmd == "AUTHENTICATE" && Json.Str(args, "access_token") != "tok-new" ? (object)new Err { Code = 4004, Message = "expired" } : null;
                    Net.Switch(false);
                    using (var link = new DiscordLink(a => a(), vault, server.Prefix))
                    {
                        link.Configure(true, id);
                        Eq(true, Until(() => link.State.Status == DiscordStatus.SignIn, 8000), "off and run out: waits");
                        link.SignIn();
                        Thread.Sleep(200);
                        Eq("False 0", server.Saw("AUTHORIZE") + " " + web.Count, "Connect asks Discord nothing that could not be finished");
                        Eq("r1", DiscordVault.Load(vault).Refresh, "the stored sign-in is kept");
                        Net.Switch(true);
                        link.Reconnect();
                        server.Dispose();      // the pipe takes one connection, so Discord is stood up anew
                        second = new FakeDiscord(server.Prefix) { Answer = server.Answer };
                        Eq(true, Until(() => web.Count == 1, 8000), "back on: renewed with what was stored");
                        Eq(true, Until(() => DiscordVault.Load(vault).Access == "tok-new", 4000), "and kept");
                    }
                }
            }
            finally { server.Dispose(); if (second != null) second.Dispose(); try { Directory.Delete(dir, true); } catch (Exception) { } }
        }

        static void NetPictures()
        {
            var t = new Toast { AppId = WA, Title = "Deniz " + Guid.NewGuid().ToString("N"), ImageSrc = "https://pps.whatsapp.net/v/a.jpg?x=1" };
            byte[] png;
            using (var b = new System.Drawing.Bitmap(8, 8))
            using (var ms = new MemoryStream()) { b.Save(ms, System.Drawing.Imaging.ImageFormat.Png); png = ms.ToArray(); }
            using (var web = new FakeWeb { Answer = r => new NetAnswer { Status = 200, Body = png } })
            {
                Net.Switch(false);
                Eq(false, Avatars.NeedsDownload(t), "off: no picture is wanted");
                Avatars.Download(t, b => b.Dispose());
                Thread.Sleep(200);
                Eq(0, web.Count, "and a download asked for all the same sends nothing");
                Net.Switch(true);
                Eq(true, Avatars.NeedsDownload(t), "on");
                int got = 0;
                Avatars.Download(t, b => { Interlocked.Exchange(ref got, b.Width); b.Dispose(); });
                Eq(true, Until(() => Volatile.Read(ref got) == 8, 5000), "fetched and decoded");
                var r = web.Asked.Single();
                Eq("5000|False|null|4194304", r.StepMs + "|" + r.Redirect + "|" + (r.Agent ?? "null") + "|" + r.MaxBytes, "the same request as before");
            }
        }

        /// <summary>A server on this machine only: the connection must not stay open after the answer.</summary>
        static void NetKeepsNothingOpen()
        {
            var l = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
            l.Start();
            try
            {
                var serve = Task.Run(() =>
                {
                    using (var c = l.AcceptTcpClient())
                    {
                        var s = c.GetStream();
                        s.ReadTimeout = 3000;
                        var asked = new StringBuilder();
                        var buf = new byte[1024];
                        while (!asked.ToString().Contains("\r\n\r\n")) { int n = s.Read(buf, 0, buf.Length); if (n <= 0) return false; asked.Append(Encoding.ASCII.GetString(buf, 0, n)); }
                        var say = Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Length: 2\r\n\r\nhi");
                        s.Write(say, 0, say.Length);
                        try { return s.Read(buf, 0, 1) == 0; }
                        catch (IOException ex) { var x = ex.InnerException as System.Net.Sockets.SocketException; return x == null || x.SocketErrorCode != System.Net.Sockets.SocketError.TimedOut; }
                    }
                });
                var answer = Net.Wire(new NetRequest { Url = "http://127.0.0.1:" + ((System.Net.IPEndPoint)l.LocalEndpoint).Port + "/", StepMs = 3000 }, CancellationToken.None).Result;
                Eq("hi True", Encoding.ASCII.GetString(answer.Body) + " " + serve.Result, "no idle connection is left for the switch to miss");
            }
            finally { l.Stop(); }
        }

        const string NewTokens = "{\"access_token\":\"tok-new\",\"refresh_token\":\"r2\",\"expires_in\":600000}";

        /// <summary>Discord may have replaced the refresh token as soon as it was asked: that answer is waited for and stored.</summary>
        static void NetRenewal()
        {
            const string id = "323456789012345678";
            foreach (var what in new[] { "switch", "discord off", "sign out" })
            {
                string dir = Path.Combine(Path.GetTempPath(), "bn-test-" + Guid.NewGuid().ToString("N")), vault = Path.Combine(dir, "d.dat");
                var server = new FakeDiscord(null);
                try
                {
                    using (var web = new FakeWeb())
                    {
                        new DiscordVault { ClientId = id, Access = "tok-old", Refresh = "r1", Expires = DateTime.UtcNow.AddDays(-1) }.Save(vault);
                        server.Answer = (cmd, args) => cmd == "AUTHENTICATE" && Json.Str(args, "access_token") != "tok-new" ? (object)new Err { Code = 4004, Message = "expired" } : null;
                        using (var link = new DiscordLink(a => a(), vault, server.Prefix))
                        {
                            link.Configure(true, id);
                            Eq(true, Until(() => web.Count == 1, 8000), what + ": renewing");
                            if (what == "switch") { Net.Switch(false); Net.Switch(true); }
                            else if (what == "discord off") link.Configure(false, id);
                            else link.SignOut();
                            Thread.Sleep(200);
                            Eq(false, what != "sign out" && web.Tokens[0].IsCancellationRequested, what + ": the exchange is let finish");
                            web.Open[0].TrySetResult(FakeWeb.Ok(NewTokens));
                            if (what == "sign out") { Thread.Sleep(300); Eq("", DiscordVault.Load(vault).Refresh + DiscordVault.Load(vault).Access, "signed out: nothing is written back"); }
                            else Eq(true, Until(() => DiscordVault.Load(vault).Refresh == "r2", 4000), what + ": the new token is kept");
                        }
                    }
                }
                finally { server.Dispose(); try { Directory.Delete(dir, true); } catch (Exception) { } }
            }
        }

        static void NetOffDuringConnect()
        {
            const string id = "323456789012345678";
            string dir = Path.Combine(Path.GetTempPath(), "bn-test-" + Guid.NewGuid().ToString("N")), vault = Path.Combine(dir, "d.dat");
            var server = new FakeDiscord(null);
            try
            {
                using (var web = new FakeWeb())
                {
                    server.Answer = (cmd, args) => { if (cmd != "AUTHORIZE") return null; Net.Switch(false); return Dict("code", "abc"); };
                    using (var link = new DiscordLink(a => a(), vault, server.Prefix))
                    {
                        link.Configure(true, id);
                        Eq(true, Until(() => link.State.Status == DiscordStatus.SignIn, 8000), "not signed in yet");
                        link.SignIn();
                        Eq(true, Until(() => server.Saw("AUTHORIZE"), 8000), "asked");
                        Thread.Sleep(400);
                        Eq(DiscordStatus.SignIn, link.State.Status, "switched off while connecting: Discord did not refuse");
                        Eq(0, web.Count, "nothing sent");
                    }
                }
            }
            finally { server.Dispose(); try { Directory.Delete(dir, true); } catch (Exception) { } }
        }

        static void NetSettings()
        {
            Eq(true, new Settings().Internet && Settings.Parse("").Internet, "on unless switched off");
            Eq(false, Settings.Parse(Settings.Parse("Internet=0").Serialize()).Internet, "and kept");
        }

        /// <summary>No file but Net.cs can make a web request: that is what makes the switch hold.</summary>
        static void NetOneWayOut(string src)
        {
            var ways = new Regex(@"\b(WebRequest|HttpWebRequest|FtpWebRequest|WebClient|HttpClient|TcpClient|TcpListener|UdpClient|HttpListener|Socket|ClientWebSocket|SmtpClient|Dns|BackgroundDownloader|XmlUrlResolver)\b|System\.Net\.(Http|Sockets|Mail)|Windows\.(Web|Networking)\b|\b(winhttp|wininet|urlmon|ws2_32)\b");
            var files = Directory.GetFiles(src, "*.cs", SearchOption.AllDirectories);
            var found = files.Where(f => Path.GetFileName(f) != "Net.cs" && ways.IsMatch(File.ReadAllText(f))).Select(Path.GetFileName);
            Eq("", string.Join(" ", found), "only Net.cs may make a web request");
            Eq(true, files.Length > 30 && ways.IsMatch(File.ReadAllText(Path.Combine(src, "Net.cs"))), "and the check sees one where there is one");
            Eq(true, ways.IsMatch("new WebClient()") && ways.IsMatch("WebRequest.Create(url)") && ways.IsMatch("new System.Net.Http.HttpClient()"), "also these");
        }
    }
}
