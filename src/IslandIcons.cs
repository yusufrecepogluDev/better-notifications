using System;
using System.Drawing;
using System.Drawing.Drawing2D;

namespace BetterNotifications
{
    enum Glyph { Chevron, Enter, Open, Note, Headset, Hub, Speaker, Monitor, Mic, Headphones, Exit, Share, Pencil, Check, Star, Prev, Next, Play, Pause, Outputs, Caps, Bell, SpeakerLow, SpeakerZero, NumLock, Battery, BatteryLow, Sun }

    /// <summary>The small pictures on the island, drawn as lines so they stay sharp at any scale and need no font.</summary>
    static class IslandIcons
    {
        public static readonly Color Alert = Color.FromArgb(255, 0xFF, 0x5A, 0x5F);

        /// <param name="off">crossed out (muted)</param>
        /// <param name="on">filled in, or lit (a favourite, a stream that is running)</param>
        public static void Draw(Graphics g, Glyph glyph, RectangleF r, Color c, bool off, bool on)
        {
            float w = Math.Max(1.4f, r.Width * .09f);
            using (var pen = new Pen(c, w) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
            using (var br = new SolidBrush(c))
            {
                Func<float, float, PointF> p = (x, y) => new PointF(r.X + r.Width * x, r.Y + r.Height * y);
                Func<float, float, float, float, RectangleF> box = (x, y, bw, bh) => new RectangleF(r.X + r.Width * x, r.Y + r.Height * y, r.Width * bw, r.Height * bh);
                switch (glyph)
                {
                    case Glyph.Chevron: g.DrawLines(pen, Lang.RightToLeft ? new[] { p(.64f, .14f), p(.3f, .5f), p(.64f, .86f) } : new[] { p(.36f, .14f), p(.7f, .5f), p(.36f, .86f) }); break;
                    case Glyph.Enter:
                        // an arrow going into a doorway: join a channel
                        g.DrawLines(pen, new[] { p(.45f, .16f), p(.82f, .16f), p(.82f, .84f), p(.45f, .84f) });
                        g.DrawLine(pen, p(.14f, .5f), p(.62f, .5f));
                        g.DrawLines(pen, new[] { p(.44f, .3f), p(.64f, .5f), p(.44f, .7f) });
                        break;
                    case Glyph.Open:
                        // a window with an arrow leaving it: go to the app
                        g.DrawLines(pen, new[] { p(.44f, .18f), p(.16f, .18f), p(.16f, .84f), p(.82f, .84f), p(.82f, .56f) });
                        g.DrawLine(pen, p(.4f, .6f), p(.84f, .16f));
                        g.DrawLines(pen, new[] { p(.58f, .16f), p(.84f, .16f), p(.84f, .42f) });
                        break;
                    case Glyph.Prev:
                        g.FillPolygon(br, new[] { p(.82f, .2f), p(.82f, .8f), p(.34f, .5f) });
                        g.FillRectangle(br, box(.2f, .2f, .12f, .6f));
                        break;
                    case Glyph.Next:
                        g.FillPolygon(br, new[] { p(.18f, .2f), p(.18f, .8f), p(.66f, .5f) });
                        g.FillRectangle(br, box(.68f, .2f, .12f, .6f));
                        break;
                    case Glyph.Play: g.FillPolygon(br, new[] { p(.3f, .12f), p(.3f, .88f), p(.88f, .5f) }); break;
                    case Glyph.Pause:
                        g.FillRectangle(br, box(.24f, .16f, .2f, .68f));
                        g.FillRectangle(br, box(.56f, .16f, .2f, .68f));
                        break;
                    case Glyph.Speaker:
                    case Glyph.SpeakerLow:
                    case Glyph.SpeakerZero:
                        g.FillPolygon(br, new[] { p(.08f, .38f), p(.26f, .38f), p(.5f, .16f), p(.5f, .84f), p(.26f, .62f), p(.08f, .62f) });
                        if (!off && glyph != Glyph.SpeakerZero)
                        {
                            g.DrawArc(pen, box(.3f, .3f, .4f, .4f), -50, 100);
                            if (glyph == Glyph.Speaker) g.DrawArc(pen, box(.2f, .16f, .66f, .68f), -50, 100);
                        }
                        break;
                    case Glyph.Monitor:
                        // the whole computer: a screen with a small speaker on it
                        using (var path = LayeredForm.Round(box(.08f, .14f, .84f, .56f), r.Width * .08f)) g.DrawPath(pen, path);
                        g.DrawLine(pen, p(.5f, .7f), p(.5f, .84f));
                        g.DrawLine(pen, p(.3f, .86f), p(.7f, .86f));
                        g.FillPolygon(br, new[] { p(.3f, .34f), p(.4f, .34f), p(.52f, .24f), p(.52f, .6f), p(.4f, .5f), p(.3f, .5f) });
                        if (!off) g.DrawArc(pen, box(.42f, .28f, .26f, .26f), -50, 100);
                        break;
                    case Glyph.Mic:
                        using (var path = LayeredForm.Round(box(.36f, .06f, .28f, .5f), r.Width * .14f)) g.FillPath(br, path);
                        g.DrawArc(pen, box(.22f, .22f, .56f, .52f), 0, 180);
                        g.DrawLine(pen, p(.5f, .74f), p(.5f, .9f));
                        g.DrawLine(pen, p(.36f, .9f), p(.64f, .9f));
                        break;
                    case Glyph.Headphones:
                        g.DrawArc(pen, box(.14f, .12f, .72f, .72f), 180, 180);
                        using (var l = LayeredForm.Round(box(.1f, .5f, .22f, .36f), r.Width * .08f)) g.FillPath(br, l);
                        using (var q = LayeredForm.Round(box(.68f, .5f, .22f, .36f), r.Width * .08f)) g.FillPath(br, q);
                        break;
                    case Glyph.Headset:
                        g.DrawArc(pen, box(.14f, .1f, .72f, .72f), 180, 180);
                        g.FillEllipse(br, box(.1f, .48f, .2f, .3f));
                        g.FillEllipse(br, box(.7f, .48f, .2f, .3f));
                        break;
                    case Glyph.Hub:
                        // stacked windows: open apps and browser tabs
                        using (var path = LayeredForm.Round(box(.12f, .32f, .58f, .54f), r.Width * .08f)) g.DrawPath(pen, path);
                        g.DrawLines(pen, new[] { p(.30f, .32f), p(.30f, .14f), p(.88f, .14f), p(.88f, .68f), p(.70f, .68f) });
                        break;
                    case Glyph.Exit:
                        // an arrow going out of a doorway: leave the channel
                        g.DrawLines(pen, new[] { p(.48f, .16f), p(.14f, .16f), p(.14f, .84f), p(.48f, .84f) });
                        g.DrawLine(pen, p(.38f, .5f), p(.88f, .5f));
                        g.DrawLines(pen, new[] { p(.68f, .3f), p(.88f, .5f), p(.68f, .7f) });
                        break;
                    case Glyph.Share:
                        using (var path = LayeredForm.Round(box(.08f, .14f, .84f, .6f), r.Width * .08f)) g.DrawPath(pen, path);
                        g.DrawLine(pen, p(.3f, .88f), p(.7f, .88f));
                        if (on) g.FillEllipse(br, box(.38f, .3f, .24f, .24f));
                        else
                        {
                            g.DrawLine(pen, p(.5f, .56f), p(.5f, .28f));
                            g.DrawLine(pen, p(.38f, .4f), p(.5f, .28f));
                            g.DrawLine(pen, p(.62f, .4f), p(.5f, .28f));
                        }
                        break;
                    case Glyph.Pencil:
                        using (var body = new Pen(c, w * 1.7f) { StartCap = LineCap.Flat, EndCap = LineCap.Flat })
                            g.DrawLine(body, p(.3f, .7f), p(.72f, .28f));
                        g.FillPolygon(br, new[] { p(.14f, .86f), p(.22f, .62f), p(.38f, .78f) });
                        break;
                    case Glyph.Check: g.DrawLines(pen, new[] { p(.2f, .54f), p(.42f, .74f), p(.82f, .28f) }); break;
                    case Glyph.Star:
                        var pts = new PointF[10];
                        for (int i = 0; i < 10; i++)
                        {
                            double a = -Math.PI / 2 + i * Math.PI / 5, rad = i % 2 == 0 ? .46 : .2;
                            pts[i] = p((float)(.5 + rad * Math.Cos(a)), (float)(.54 + rad * Math.Sin(a)));
                        }
                        if (on) g.FillPolygon(br, pts); else g.DrawPolygon(pen, pts);
                        break;
                    case Glyph.Note:
                        g.FillEllipse(br, box(.16f, .56f, .3f, .24f));
                        g.DrawLine(pen, p(.44f, .66f), p(.44f, .16f));
                        g.DrawLine(pen, p(.44f, .16f), p(.8f, .32f));
                        break;
                    case Glyph.Caps:
                        // an arrow up on a line, as on the key
                        var up = new[] { p(.5f, .1f), p(.86f, .46f), p(.66f, .46f), p(.66f, .68f), p(.34f, .68f), p(.34f, .46f), p(.14f, .46f) };
                        if (on) g.FillPolygon(br, up);
                        g.DrawPolygon(pen, up);
                        g.DrawLine(pen, p(.34f, .88f), p(.66f, .88f));
                        break;
                    case Glyph.Bell:
                        using (var path = new GraphicsPath())
                        {
                            path.AddBezier(p(.14f, .72f), p(.3f, .58f), p(.18f, .14f), p(.5f, .14f));
                            path.AddBezier(p(.5f, .14f), p(.82f, .14f), p(.7f, .58f), p(.86f, .72f));
                            path.CloseFigure();
                            if (on) g.FillPath(br, path);
                            g.DrawPath(pen, path);
                        }
                        g.DrawArc(pen, box(.38f, .7f, .24f, .22f), 10, 160);
                        break;
                    case Glyph.NumLock:
                        // a key with a 1 on it, filled while on
                        using (var path = LayeredForm.Round(box(.12f, .12f, .76f, .76f), r.Width * .16f))
                        {
                            if (on) g.FillPath(br, path);
                            g.DrawPath(pen, path);
                        }
                        using (var digit = new Pen(on ? Color.FromArgb(255, 0x0C, 0x0C, 0x0E) : c, w * 1.2f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
                            g.DrawLines(digit, new[] { p(.4f, .39f), p(.54f, .29f), p(.54f, .71f) });
                        break;
                    case Glyph.Battery:
                    case Glyph.BatteryLow:
                        bool low = glyph == Glyph.BatteryLow;
                        using (var edge = new Pen(low ? Alert : c, w) { LineJoin = LineJoin.Round })
                        using (var fill = new SolidBrush(low ? Alert : c))
                        using (var path = LayeredForm.Round(box(.04f, .26f, .82f, .48f), r.Width * .1f))
                        {
                            g.DrawPath(edge, path);
                            g.FillRectangle(fill, box(.89f, .4f, .09f, .2f));
                            if (low) g.FillRectangle(fill, box(.15f, .37f, .12f, .26f));
                            else if (on) g.FillPolygon(fill, new[] { p(.52f, .3f), p(.28f, .53f), p(.44f, .53f), p(.38f, .7f), p(.62f, .47f), p(.46f, .47f) });    // a bolt
                            else g.FillRectangle(fill, box(.15f, .37f, .46f, .26f));
                        }
                        break;
                    case Glyph.Sun:
                        g.DrawEllipse(pen, box(.33f, .33f, .34f, .34f));
                        for (int i = 0; i < 8; i++)
                        {
                            float dx = (float)Math.Cos(i * Math.PI / 4), dy = (float)Math.Sin(i * Math.PI / 4);
                            g.DrawLine(pen, p(.5f + .3f * dx, .5f + .3f * dy), p(.5f + .43f * dx, .5f + .43f * dy));
                        }
                        break;
                    case Glyph.Outputs:
                        // a speaker beside three short lines: pick a sound output
                        g.FillPolygon(br, new[] { p(.06f, .38f), p(.22f, .38f), p(.44f, .18f), p(.44f, .82f), p(.22f, .62f), p(.06f, .62f) });
                        g.DrawLine(pen, p(.58f, .28f), p(.92f, .28f));
                        g.DrawLine(pen, p(.58f, .5f), p(.92f, .5f));
                        g.DrawLine(pen, p(.58f, .72f), p(.92f, .72f));
                        break;
                }
                if (off)
                    using (var cut = new Pen(Color.FromArgb(255, 0x0C, 0x0C, 0x0E), w * 2.6f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                    using (var red = new Pen(Alert, w * 1.2f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                    {
                        g.DrawLine(cut, p(.14f, .86f), p(.86f, .14f));
                        g.DrawLine(red, p(.14f, .86f), p(.86f, .14f));
                    }
            }
        }
    }
}
