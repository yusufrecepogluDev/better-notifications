using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace BetterNotifications
{
    /// <summary>
    /// Draws text with colour emoji using Direct2D and DirectWrite, straight from Windows.
    /// GDI+ cannot draw colour emoji (it prints boxes). This draws the text onto a transparent bitmap that the
    /// caller places on the card. Returns null on failure, and the caller falls back to GDI+.
    /// UI thread only.
    /// </summary>
    static class EmojiText
    {
        // ------------------------------------------------------------------ COM definitions

        [StructLayout(LayoutKind.Sequential)] struct ColorF { public float R, G, B, A; public ColorF(float r, float g, float b, float a) { R = r; G = g; B = b; A = a; } }
        [StructLayout(LayoutKind.Sequential)] struct RectF { public float L, T, R, B; }
        [StructLayout(LayoutKind.Sequential)] struct RECT { public int L, T, R, B; }
        [StructLayout(LayoutKind.Sequential)] struct PixelFormat2 { public int Format, AlphaMode; }
        [StructLayout(LayoutKind.Sequential)]
        struct RenderTargetProps { public int Type; public PixelFormat2 Pixel; public float DpiX, DpiY; public int Usage, MinLevel; }

        [ComImport, Guid("06152247-6f50-465a-9245-118bfd3b6007"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface ID2D1Factory
        {
            void ReloadSystemMetrics(); void GetDesktopDpi(); void CreateRectangleGeometry(); void CreateRoundedRectangleGeometry();
            void CreateEllipseGeometry(); void CreateGeometryGroup(); void CreateTransformedGeometry(); void CreatePathGeometry();
            void CreateStrokeStyle(); void CreateDrawingStateBlock(); void CreateWicBitmapRenderTarget(); void CreateHwndRenderTarget();
            void CreateDxgiSurfaceRenderTarget();
            [PreserveSig] int CreateDCRenderTarget(ref RenderTargetProps props, out ID2D1DCRenderTarget target);
        }

        // ID2D1Resource + ID2D1RenderTarget + ID2D1DCRenderTarget in order (COM inheritance has to be written out flat)
        [ComImport, Guid("1c51bc64-de61-46fd-9899-63a5d8f03950"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface ID2D1DCRenderTarget
        {
            void GetFactory();
            void CreateBitmap(); void CreateBitmapFromWicBitmap(); void CreateSharedBitmap(); void CreateBitmapBrush();
            [PreserveSig] int CreateSolidColorBrush(ref ColorF color, IntPtr props, out IntPtr brush);
            void CreateGradientStopCollection(); void CreateLinearGradientBrush(); void CreateRadialGradientBrush();
            void CreateCompatibleRenderTarget(); void CreateLayer(); void CreateMesh();
            void DrawLine(); void DrawRectangle(); void FillRectangle(); void DrawRoundedRectangle(); void FillRoundedRectangle();
            void DrawEllipse(); void FillEllipse(); void DrawGeometry(); void FillGeometry(); void FillMesh(); void FillOpacityMask();
            void DrawBitmap();
            [PreserveSig] void DrawText([MarshalAs(UnmanagedType.LPWStr)] string text, int length, IntPtr format, ref RectF rect, IntPtr brush, int options, int measuring);
            void DrawTextLayout(); void DrawGlyphRun(); void SetTransform(); void GetTransform();
            void SetAntialiasMode(); void GetAntialiasMode();
            [PreserveSig] void SetTextAntialiasMode(int mode);
            void GetTextAntialiasMode(); void SetTextRenderingParams(); void GetTextRenderingParams(); void SetTags(); void GetTags();
            void PushLayer(); void PopLayer(); void Flush(); void SaveDrawingState(); void RestoreDrawingState();
            void PushAxisAlignedClip(); void PopAxisAlignedClip();
            [PreserveSig] void Clear(ref ColorF color);
            [PreserveSig] void BeginDraw();
            [PreserveSig] int EndDraw(out ulong tag1, out ulong tag2);
            void GetPixelFormat(); void SetDpi(); void GetDpi(); void GetSize(); void GetPixelSize(); void GetMaximumBitmapSize(); void IsSupported();
            [PreserveSig] int BindDC(IntPtr hdc, ref RECT rect);
        }

        [ComImport, Guid("b859ee5a-d838-4b5b-a2e8-1adc7d93db48"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IDWriteFactory
        {
            void GetSystemFontCollection(); void CreateCustomFontCollection(); void RegisterFontCollectionLoader();
            void UnregisterFontCollectionLoader(); void CreateFontFileReference(); void CreateCustomFontFileReference();
            void CreateFontFace(); void CreateRenderingParams(); void CreateMonitorRenderingParams(); void CreateCustomRenderingParams();
            void RegisterFontFileLoader(); void UnregisterFontFileLoader();
            [PreserveSig] int CreateTextFormat([MarshalAs(UnmanagedType.LPWStr)] string family, IntPtr collection, int weight, int style, int stretch,
                float size, [MarshalAs(UnmanagedType.LPWStr)] string locale, out IntPtr format);
        }

        [DllImport("d2d1.dll")] static extern int D2D1CreateFactory(int type, ref Guid riid, IntPtr options, out ID2D1Factory factory);
        [DllImport("dwrite.dll")] static extern int DWriteCreateFactory(int type, ref Guid riid, [MarshalAs(UnmanagedType.IUnknown)] out object factory);

        const int ENABLE_COLOR_FONT = 4, CLIP = 2;

        static ID2D1Factory d2d;
        static IDWriteFactory dw;
        static bool broken;

        static bool Init()
        {
            if (broken) return false;
            if (d2d != null) return true;
            try
            {
                var g1 = typeof(ID2D1Factory).GUID;
                if (D2D1CreateFactory(0, ref g1, IntPtr.Zero, out d2d) < 0) throw new Exception("D2D");
                var g2 = typeof(IDWriteFactory).GUID;
                object o;
                if (DWriteCreateFactory(0, ref g2, out o) < 0) throw new Exception("DWrite");
                dw = (IDWriteFactory)o;
                return true;
            }
            catch (Exception ex)
            {
                broken = true;
                Log.Write("Colour emoji not available (" + ex.GetType().Name + "), using plain text.");
                return false;
            }
        }

        /// <summary>Does the text contain something GDI+ cannot draw?</summary>
        public static bool NeedsColor(string s)
        {
            if (string.IsNullOrEmpty(s)) return false;
            foreach (char ch in s)
                if (char.IsSurrogate(ch) || ch == '‍' || (ch >= '︀' && ch <= '️') ||
                    char.GetUnicodeCategory(ch) == System.Globalization.UnicodeCategory.OtherSymbol) return true;
            return false;
        }

        /// <summary>
        /// Draws onto a transparent background (premultiplied ARGB) with a soft shadow. width = right edge of the ink, in pixels.
        /// sizePx: text size in pixels; weight: 400 regular, 600 semibold.
        /// </summary>
        public static Bitmap Render(string text, float sizePx, int weight, Color color, float shadowPx, out int width)
        {
            width = 0;
            if (string.IsNullOrEmpty(text) || !Init()) return null;
            int W = (int)Math.Ceiling(sizePx * (text.Length + 2) * 1.3f) + 8, H = (int)Math.Ceiling(sizePx * 1.6f) + 4;
            IntPtr format = IntPtr.Zero, brush = IntPtr.Zero, shadow = IntPtr.Zero;
            ID2D1DCRenderTarget rt = null;
            try
            {
                using (var dib = new Dib(W, H))
                {
                    var props = new RenderTargetProps { Type = 1 /* software: the default loads the whole graphics driver into this process */, Pixel = new PixelFormat2 { Format = 87, AlphaMode = 1 }, DpiX = 96, DpiY = 96 };
                    if (d2d.CreateDCRenderTarget(ref props, out rt) < 0) return null;
                    var r = new RECT { L = 0, T = 0, R = W, B = H };
                    if (rt.BindDC(dib.Dc, ref r) < 0) return null;
                    if (dw.CreateTextFormat("Segoe UI", IntPtr.Zero, weight, 0, 5, sizePx, "tr-tr", out format) < 0) return null;
                    var c = new ColorF(color.R / 255f, color.G / 255f, color.B / 255f, color.A / 255f);
                    var cs = new ColorF(0, 0, 0, 0.30f);
                    if (rt.CreateSolidColorBrush(ref c, IntPtr.Zero, out brush) < 0) return null;
                    if (rt.CreateSolidColorBrush(ref cs, IntPtr.Zero, out shadow) < 0) return null;

                    rt.BeginDraw();
                    var clear = new ColorF(0, 0, 0, 0);
                    rt.Clear(ref clear);
                    rt.SetTextAntialiasMode(2); // grayscale: correct alpha on a transparent background
                    var box = new RectF { L = 2, T = 1 + shadowPx, R = W - 2, B = H };
                    if (shadowPx > 0) rt.DrawText(text, text.Length, format, ref box, shadow, CLIP, 0); // shadow (emoji in one colour)
                    box.T = 1;
                    rt.DrawText(text, text.Length, format, ref box, brush, ENABLE_COLOR_FONT | CLIP, 0);
                    ulong t1, t2;
                    if (rt.EndDraw(out t1, out t2) < 0) return null;

                    // Find the right edge of the ink
                    int right = 0;
                    unsafe
                    {
                        uint* p = (uint*)dib.Bits;
                        for (int y = 0; y < H; y++)
                            for (int x = W - 1; x > right; x--)
                                if ((p[y * W + x] >> 24) > 8) { right = x; break; }
                    }
                    width = Math.Max(1, right + 1);
                    using (var view = new Bitmap(W, H, W * 4, PixelFormat.Format32bppPArgb, dib.Bits))
                    {
                        var outBmp = new Bitmap(width + 2, H, PixelFormat.Format32bppPArgb);
                        using (var g = Graphics.FromImage(outBmp))
                        {
                            g.Clear(Color.Transparent);
                            g.DrawImageUnscaled(view, 0, 0);
                        }
                        return outBmp;
                    }
                }
            }
            catch (Exception ex)
            {
                broken = true;
                Log.Write("Colour emoji failed (" + ex.GetType().Name + "), using plain text.");
                return null;
            }
            finally
            {
                if (brush != IntPtr.Zero) Marshal.Release(brush);
                if (shadow != IntPtr.Zero) Marshal.Release(shadow);
                if (format != IntPtr.Zero) Marshal.Release(format);
                if (rt != null) Marshal.ReleaseComObject(rt);
            }
        }
    }
}
