using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using Kuronuri.Core.Export;
using Kuronuri.Core.Hybrid;
using Kuronuri.Core.Model;
using Kuronuri.Core.Pdfium;
using Kuronuri.Core.Printing;
using Kuronuri.Core.Rendering;
using Xunit;

namespace Kuronuri.Core.Tests
{
    /// <summary>Adversarial native-boundary, unsafe arithmetic, memory, and concurrency tests (Domain 2).</summary>
    public class AdversarialNativeMemoryTests
    {
        private static StandardData D => StandardData.Instance;

        [Fact]
        public void PixelSizeHandlesGiganticMediaBoxWithoutIntOverflow()
        {
            PageRenderer.PixelSize(1e9, 1e9, 300, 60_000_000, out int wpx, out int hpx, out double eff, PageRenderer.MaxEncodableSide);
            Assert.True(wpx > 100 && hpx > 100);
            Assert.True((long)wpx * hpx <= 60_000_000);
            Assert.True(wpx <= PageRenderer.MaxEncodableSide && hpx <= PageRenderer.MaxEncodableSide);
            Assert.True(eff > 0 && eff < 300);

            Assert.Throws<ArgumentOutOfRangeException>(() => PageRenderer.PixelSize(double.NaN, 100, 72, 1000, out _, out _, out _));
            Assert.Throws<ArgumentOutOfRangeException>(() => PageRenderer.PixelSize(0, 100, 72, 1000, out _, out _, out _));
            Assert.Throws<ArgumentOutOfRangeException>(() => PageRenderer.PixelSize(100, 100, -1, 1000, out _, out _, out _));
            Assert.Throws<ArgumentOutOfRangeException>(() => PageRenderer.PixelSize(100, 100, 72, 0, out _, out _, out _));
        }

        [Fact]
        public void NativeBufferRejectsNonPositiveSizeAndZeroClearsOnClearAndDispose()
        {
            using var buf = new NativeBuffer();
            Assert.Throws<ArgumentOutOfRangeException>(() => buf.Ensure(0));
            Assert.Throws<ArgumentOutOfRangeException>(() => buf.Ensure(-100));

            buf.Ensure(65);
            unsafe
            {
                byte* p = (byte*)buf.Ptr;
                for (int i = 0; i < 65; i++) p[i] = 0xAB;
                buf.Clear();
                for (int i = 0; i < 65; i++) Assert.Equal(0, p[i]);
            }
            buf.Dispose();
            Assert.Equal(IntPtr.Zero, buf.Ptr);
            Assert.Equal(0, buf.Capacity);
            buf.Dispose();   // idempotent
        }

        [Fact]
        public void RenderRegionAndRasterGuardInvalidArgumentsAndBounds()
        {
            Assert.Throws<ArgumentException>(() => PageRenderer.RenderRegion(IntPtr.Zero, new IntPtr(1), 10, 10, 0, 0, 10, 10));
            Assert.Throws<ArgumentException>(() => PageRenderer.RenderRegion(new IntPtr(1), IntPtr.Zero, 10, 10, 0, 0, 10, 10));
            Assert.Throws<ArgumentOutOfRangeException>(() => PageRenderer.RenderRegion(new IntPtr(1), new IntPtr(1), 10, 10, 0, 0, 0, 10));
            Assert.Throws<OverflowException>(() => PageRenderer.RenderRegion(new IntPtr(1), new IntPtr(1), int.MaxValue, 1, 0, 0, int.MaxValue, 1));

            Pdf.Run(() =>
            {
                using var doc = PdfDoc.FromBytes(D.Td.Bytes);
                using var page = doc.LoadPage(0);
                var r = Raster.Render(page.Handle, 72);
                Assert.Throws<ArgumentOutOfRangeException>(() => r.Pixel(-1, 0));
                Assert.Throws<ArgumentOutOfRangeException>(() => r.Pixel(r.W, 0));
                Assert.Throws<ArgumentOutOfRangeException>(() => r.Pixel(0, r.H));
                r.Rgb(double.NaN, double.NaN, out _, out _, out _);   // safe
                r.Dispose();
                Assert.Throws<ObjectDisposedException>(() => r.Pixel(0, 0));
                Assert.Throws<ObjectDisposedException>(() => r.Rgb(0, 0, out _, out _, out _));
            });
        }

        [Fact]
        public void JpegCodecComponentsHandlesMalformedAndFillBytesSafely()
        {
            Assert.Equal(0, JpegCodec.Components(Array.Empty<byte>(), 0));
            Assert.Equal(0, JpegCodec.Components(new byte[] { 0xFF, 0xD8, 0xFF, 0xD9 }, 4));
            // Oversized length argument must not throw IndexOutOfRangeException.
            Assert.Equal(0, JpegCodec.Components(new byte[] { 0xFF, 0xD8, 0xFF, 0xC0 }, 100));
            // Zero-length segment must not loop or overread.
            Assert.Equal(0, JpegCodec.Components(new byte[] { 0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x00, 0xFF, 0xD9 }, 8));
            // Valid SOF0 preceded by fill 0xFF bytes must parse component count = 3.
            byte[] withFill = { 0xFF, 0xD8, 0xFF, 0xFF, 0xC0, 0x00, 0x0B, 0x08, 0x00, 0x10, 0x00, 0x10, 0x03, 0x01, 0x11, 0x00 };
            Assert.Equal(3, JpegCodec.Components(withFill, withFill.Length));
        }

        [Fact]
        public void PdfDocGuardsDisposedHandleAndRejectsEmptyInput()
        {
            Assert.Throws<ArgumentNullException>(() => Pdf.Run(() => PdfDoc.FromBytes(null!)));
            var e1 = Assert.Throws<PdfLoadException>(() => Pdf.Run(() => PdfDoc.FromBytes(Array.Empty<byte>())));
            Assert.Equal(PdfErrorKind.Format, e1.Kind);
            var e2 = Assert.Throws<PdfLoadException>(() => Pdf.Run(() => PdfDoc.FromStream(new MemoryStream())));
            Assert.Equal(PdfErrorKind.Format, e2.Kind);

            Pdf.Run(() =>
            {
                var doc = PdfDoc.FromBytes(D.Td.Bytes);
                doc.Dispose();
                Assert.Throws<ObjectDisposedException>(() => _ = doc.PageCount);
                Assert.Throws<ObjectDisposedException>(() => doc.LoadPage(0));
                Assert.Throws<ObjectDisposedException>(() => doc.SaveTo(new MemoryStream(), PdfiumNative.FPDF_NO_INCREMENTAL));
            });
        }

        [Fact]
        public void PdfiumWorkerDisposeIsIdempotentAndHandlesReentrantCancel()
        {
            var w = new PdfiumWorker();
            // Re-entrant OperationCanceledException must yield a Canceled task (not Faulted).
            var canceled = w.Run(() =>
            {
                return w.Run<int>(() => throw new OperationCanceledException());
            }).GetAwaiter().GetResult();
            Assert.True(canceled.IsCanceled);

            // Concurrent Dispose calls must be safe and idempotent.
            Parallel.Invoke(() => w.Dispose(), () => w.Dispose(), () => w.Dispose());
            var after = w.Run(() => 42);
            Assert.True(after.IsFaulted);
            Assert.IsType<ObjectDisposedException>(after.Exception!.InnerException);
        }

        [Fact]
        public void StaleRenderFromDisposedServiceNeverPoisonsClearedSharedCache()
        {
            var pageCache = new PageBitmapCache(64L << 20);
            var thumbCache = new PageBitmapCache(16L << 20);
            using var gate = new ManualResetEventSlim(false);
            using var entered = new ManualResetEventSlim(false);

            PdfDoc docA = Pdf.Run(() => PdfDoc.FromBytes(D.Td.Bytes));
            try
            {
                var svcA = new PageRenderService(Pdf.Worker, docA, pageCache, thumbCache);
                // Block the worker so svcA's render job sits behind the gate.
                var blocker = Pdf.Worker.Run(() => { entered.Set(); gate.Wait(5000); });
                Assert.True(entered.Wait(5000));

                var key = RenderKey.Full(0, 100, 140);
                var staleTask = svcA.RenderAsync(key, CancellationToken.None);

                // Simulate switching to Document B before staleTask runs: dispose svcA & clear shared cache.
                long genBefore = pageCache.Generation;
                svcA.Dispose();
                pageCache.Clear();
                Assert.Equal(genBefore + 1, pageCache.Generation);

                gate.Set();
                blocker.GetAwaiter().GetResult();
                try { staleTask.GetAwaiter().GetResult(); } catch (ObjectDisposedException) { }

                // Stale render from Document A must NEVER appear in the cleared cache.
                Assert.Equal(0, pageCache.Count);
                Assert.Null(pageCache.Get(key));
            }
            finally
            {
                Pdf.Run(() => docA.Dispose());
            }
        }

        [Fact]
        public void PageBitmapCacheGenerationAndEvictionAccountingWorkCorrectly()
        {
            var cache = new PageBitmapCache(64L << 20);
            var bmp = System.Windows.Media.Imaging.BitmapSource.Create(10, 10, 96, 96, System.Windows.Media.PixelFormats.Bgr32, null, new byte[400], 40);
            bmp.Freeze();

            long g0 = cache.Generation;
            var k = RenderKey.Full(0, 10, 10);
            Assert.True(cache.PutIfGeneration(k, bmp, g0));
            Assert.Equal(PageBitmapCache.Cost(k), cache.UsedBytes);

            // Replacing the same key must record the replaced bitmap as evicted.
            cache.Put(k, bmp);
            Assert.True(cache.TakeEvicted(PageBitmapCache.Cost(k)));

            // Clear increments generation and accounts for evicted bytes.
            cache.Clear();
            Assert.Equal(0, cache.UsedBytes);
            Assert.True(cache.TakeEvicted(PageBitmapCache.Cost(k)));
            Assert.False(cache.PutIfGeneration(k, bmp, g0));
            Assert.Equal(0, cache.Count);
        }

        [Theory]
        [InlineData("")]
        [InlineData("   ")]
        public void WhitespaceWatermarkDoesNotCrashHybridOrRasterWriters(string watermark)
        {
            var onePage = TestPdfFactory.Build(new[] { new TestPdfFactory.PageSpec { TextLines = 4 } }, false);
            var pages = new[] { new PageInfo(595, 842, 0) };
            var items = new List<RedactionItem> { new RedactionItem(Guid.NewGuid(), 0, new Shape[] { new RectShape(50, 50, 100, 20) }, null) };
            var project = new RedactionProject(new OriginalInfo(ReviewFile.Sha256Hex(onePage.Bytes), onePage.Bytes.LongLength, "a.pdf"), pages, items, RedactionStyle.Black);
            var opt = new HybridOptions { DrawText = true, Watermark = watermark, SharedWatermark = true };

            string dir = TestDir.Make("wm-empty-" + watermark.Length);
            Pdf.Run(() =>
            {
                var vec = ReviewFile.Save(onePage.Bytes, project, "1.0.0", Path.Combine(dir, "vec.pdf"), Array.Empty<string>(), opt, forceRaster: false);
                Assert.Equal(ReviewSaveMethod.Vector, vec.Method);
                var ras = ReviewFile.Save(onePage.Bytes, project, "1.0.0", Path.Combine(dir, "ras.pdf"), Array.Empty<string>(), opt, forceRaster: true);
                Assert.Equal(ReviewSaveMethod.Raster, ras.Method);
            });
        }

        [Fact]
        public void PageRenderServiceRejectsInvalidOrOversizedRenderKeys()
        {
            var pageCache = new PageBitmapCache(64L << 20);
            var thumbCache = new PageBitmapCache(16L << 20);
            PdfDoc doc = Pdf.Run(() => PdfDoc.FromBytes(D.Td.Bytes));
            try
            {
                using var svc = new PageRenderService(Pdf.Worker, doc, pageCache, thumbCache);
                var zeroW = svc.RenderAsync(new RenderKey(0, 100, 100, 0, 0, 0, 10), CancellationToken.None);
                Assert.True(zeroW.IsFaulted);
                Assert.IsType<ArgumentOutOfRangeException>(zeroW.Exception!.InnerException);

                // > 2GB pixel buffer must be rejected BEFORE NativeBuffer.Ensure allocates.
                var huge = svc.RenderAsync(new RenderKey(0, 30000, 30000, 0, 0, 30000, 30000), CancellationToken.None);
                Assert.True(huge.IsFaulted);
                Assert.IsType<ArgumentOutOfRangeException>(huge.Exception!.InnerException);
            }
            finally
            {
                Pdf.Run(() => doc.Dispose());
            }
        }

        [Fact]
        public void PrintPreviewRendererDisposeIsIdempotentAndRejectsLaterRenders()
        {
            PdfDoc doc = Pdf.Run(() => PdfDoc.FromBytes(D.Td.Bytes));
            try
            {
                var plan = OutputPlan.Identity(D.Pages, D.Items);
                var r = new PrintPreviewRenderer(Pdf.Worker, doc, plan, review: false, RedactionStyle.Black);
                r.Dispose();
                r.Dispose();   // idempotent
                var t = r.RenderPageAsync(0, 150, CancellationToken.None);
                Assert.True(t.IsFaulted);
                Assert.IsType<ObjectDisposedException>(t.Exception!.InnerException);
            }
            finally
            {
                Pdf.Run(() => doc.Dispose());
            }
        }
    }
}
