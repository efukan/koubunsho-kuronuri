using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Kuronuri.Core.Pdfium;

namespace Kuronuri.Core.Rendering
{
    /// <summary>Unmanaged, reusable pixel buffer. Zero-cleared before it is freed.</summary>
    public sealed unsafe class NativeBuffer : IDisposable
    {
        public IntPtr Ptr { get; private set; }
        public long Capacity { get; private set; }

        public void Ensure(long bytes)
        {
            if (bytes <= 0) throw new ArgumentOutOfRangeException(nameof(bytes), "buffer size must be positive");
            if (bytes <= Capacity) return;
            Release();
            Ptr = Marshal.AllocHGlobal(new IntPtr(bytes));
            Capacity = bytes;
        }

        [MethodImpl(MethodImplOptions.NoInlining | MethodImplOptions.NoOptimization)]
        public void Clear()
        {
            if (Ptr == IntPtr.Zero) return;
            ulong* q = (ulong*)Ptr; long n = Capacity / 8;
            for (long i = 0; i < n; i++) q[i] = 0;
            byte* b = (byte*)Ptr; for (long i = n * 8; i < Capacity; i++) b[i] = 0;
        }

        private void Release()
        {
            if (Ptr == IntPtr.Zero) return;
            Clear(); Marshal.FreeHGlobal(Ptr); Ptr = IntPtr.Zero; Capacity = 0;
        }

        public void Dispose()
        {
            Release();
            GC.SuppressFinalize(this);
        }

        ~NativeBuffer() => Release();
    }

    public static class PageRenderer
    {
        /// <summary>
        /// The same flags are used for screen, final output and printing. FPDF_ANNOT draws annotations but skips form
        /// fields; those are drawn on top with FPDF_FFLDraw when the document's form handle is passed (ARCHITECTURE §3).
        /// </summary>
        public const int RenderFlags = PdfiumNative.FPDF_ANNOT;

        /// <summary>
        /// Largest side the in-box JPEG encoder accepts (the format limit is 65,535). Pages with an extreme aspect ratio can
        /// stay under the pixel budget and still exceed it, so every encoded rendering also limits the longer side.
        /// </summary>
        public const int MaxEncodableSide = 65_000;

        /// <param name="maxSide">Upper bound for either side (use <see cref="MaxEncodableSide"/> for anything that is encoded).</param>
        public static void PixelSize(double wd, double hd, double dpi, long maxPixels, out int wpx, out int hpx, out double effectiveDpi,
            int maxSide = int.MaxValue)
        {
            if (double.IsNaN(wd) || double.IsInfinity(wd) || wd <= 0) throw new ArgumentOutOfRangeException(nameof(wd));
            if (double.IsNaN(hd) || double.IsInfinity(hd) || hd <= 0) throw new ArgumentOutOfRangeException(nameof(hd));
            if (double.IsNaN(dpi) || double.IsInfinity(dpi) || dpi <= 0) throw new ArgumentOutOfRangeException(nameof(dpi));
            if (maxPixels <= 0) throw new ArgumentOutOfRangeException(nameof(maxPixels));
            if (maxSide <= 0) throw new ArgumentOutOfRangeException(nameof(maxSide));

            double scale = dpi / 72.0;
            // Compute in double first so extreme MediaBox / DPI values cannot overflow int before clamping.
            double dw = Math.Max(1.0, Math.Ceiling(wd * scale - 1e-6));
            double dh = Math.Max(1.0, Math.Ceiling(hd * scale - 1e-6));
            if (dw * dh > maxPixels)
            {
                scale *= Math.Sqrt((double)maxPixels / (dw * dh));
                dw = Math.Max(1.0, Math.Floor(wd * scale));
                dh = Math.Max(1.0, Math.Floor(hd * scale));
            }
            double sideCap = Math.Min((double)maxSide, int.MaxValue / 4.0);
            if (dw > sideCap || dh > sideCap)
            {
                scale *= sideCap / Math.Max(dw, dh);
                dw = Math.Max(1.0, Math.Min(sideCap, Math.Floor(wd * scale)));
                dh = Math.Max(1.0, Math.Min(sideCap, Math.Floor(hd * scale)));
            }
            wpx = (int)dw;
            hpx = (int)dh;
            effectiveDpi = scale * 72.0;
        }

        /// <summary>Renders the whole page into a BGRx buffer of wpx*hpx*4 bytes (white background).</summary>
        /// <param name="rotate">User rotation 0..3 (quarter turns clockwise, ARCHITECTURE §2.4); wpx x hpx is the rotated size.</param>
        /// <param name="form">The document's <see cref="PdfDoc.Form"/> (zero: form fields are not drawn).</param>
        public static void RenderFull(IntPtr page, IntPtr buffer, int wpx, int hpx, int rotate = 0, IntPtr form = default) =>
            RenderRegion(page, buffer, wpx, hpx, 0, 0, wpx, hpx, rotate, form);

        /// <summary>
        /// Renders only the region [rx, rx+rw) x [ry, ry+rh) of a page that is conceptually fullW x fullH pixels,
        /// into a BGRx buffer of rw*rh*4 bytes. Pixel (0,0) of the buffer is pixel (rx, ry) of the full rendering.
        /// </summary>
        public static void RenderRegion(IntPtr page, IntPtr buffer, int fullW, int fullH, int rx, int ry, int rw, int rh, int rotate = 0, IntPtr form = default)
        {
            if (page == IntPtr.Zero) throw new ArgumentException("page must not be null", nameof(page));
            if (buffer == IntPtr.Zero) throw new ArgumentException("buffer must not be null", nameof(buffer));
            if (fullW <= 0 || fullH <= 0 || rw <= 0 || rh <= 0) throw new ArgumentOutOfRangeException(nameof(rw), "render dimensions must be positive");
            int stride = checked(rw * 4);
            IntPtr bmp = PdfiumNative.FPDFBitmap_CreateEx(rw, rh, PdfiumNative.FPDFBitmap_BGRx, buffer, stride);
            if (bmp == IntPtr.Zero) throw new InvalidOperationException("FPDFBitmap_CreateEx failed");
            try
            {
                PdfiumNative.FPDFBitmap_FillRect(bmp, 0, 0, rw, rh, 0xFFFFFFFF);
                PdfiumNative.FPDF_RenderPageBitmap(bmp, page, -rx, -ry, fullW, fullH, rotate & 3, RenderFlags);
                // Form fields only (flags 0: other annotations were drawn above, so nothing is drawn twice).
                if (form != IntPtr.Zero) PdfiumNative.FPDF_FFLDraw(form, bmp, page, -rx, -ry, fullW, fullH, rotate & 3, 0);
            }
            finally { PdfiumNative.FPDFBitmap_Destroy(bmp); }
        }
    }

    /// <summary>A rendered page with pixel access in display page coordinates (pt).</summary>
    public sealed unsafe class Raster : IDisposable
    {
        private readonly NativeBuffer _buf = new NativeBuffer();
        public int W, H;
        public double Sx, Sy;
        public IntPtr Ptr => _buf.Ptr;

        /// <param name="rotate">User rotation (ARCHITECTURE §2.4); pixel access is then in view coordinates.</param>
        /// <param name="form">The document's <see cref="PdfDoc.Form"/> to draw form fields too.</param>
        public static Raster Render(IntPtr page, double dpi, int rotate = 0, IntPtr form = default)
        {
            var r = new Raster();
            try
            {
                double wd = PdfiumNative.FPDF_GetPageWidthF(page), hd = PdfiumNative.FPDF_GetPageHeightF(page);
                (wd, hd) = Geometry.CoordMap.ViewSize(rotate, wd, hd);
                PageRenderer.PixelSize(wd, hd, dpi, 60_000_000, out r.W, out r.H, out _, PageRenderer.MaxEncodableSide);
                r.Sx = r.W / wd; r.Sy = r.H / hd;
                r._buf.Ensure((long)r.W * r.H * 4);
                PageRenderer.RenderFull(page, r._buf.Ptr, r.W, r.H, rotate, form);
                return r;
            }
            catch { r.Dispose(); throw; }
        }

        public uint Pixel(int x, int y)
        {
            if (_buf.Ptr == IntPtr.Zero) throw new ObjectDisposedException(nameof(Raster));
            if (x < 0 || x >= W || y < 0 || y >= H) throw new ArgumentOutOfRangeException(nameof(x));
            return ((uint*)_buf.Ptr)[(long)y * W + x];
        }

        public void Rgb(double xd, double yd, out int r, out int g, out int b)
        {
            if (_buf.Ptr == IntPtr.Zero) throw new ObjectDisposedException(nameof(Raster));
            double px = double.IsNaN(xd) ? 0 : xd * Sx;
            double py = double.IsNaN(yd) ? 0 : yd * Sy;
            int x = px <= 0 ? 0 : px >= W - 1 ? W - 1 : (int)px;
            int y = py <= 0 ? 0 : py >= H - 1 ? H - 1 : (int)py;
            uint v = ((uint*)_buf.Ptr)[(long)y * W + x];
            b = (int)(v & 0xFF); g = (int)((v >> 8) & 0xFF); r = (int)((v >> 16) & 0xFF);
        }

        public void Dispose() => _buf.Dispose();
    }
}
