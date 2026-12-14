using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Kuronuri.Core.Pdfium;

namespace Kuronuri.Core.Rendering
{
    /// <summary>
    /// Renders page bitmaps for the screen on the PDFium worker and caches them. Every bitmap is frozen so it can be
    /// used on the UI thread. Requests for pages that scrolled away are dropped through the cancellation token.
    /// </summary>
    public sealed class PageRenderService : IDisposable
    {
        /// <summary>Above this, only the visible region (plus margin) is rendered (ARCHITECTURE §6).</summary>
        public const long FullRenderLimitPixels = 16_000_000;

        /// <summary>WIC bitmaps are only freed by the GC; collect once this many bytes have left the cache.</summary>
        public const long CollectAfterEvictedBytes = 32L << 20;

        private readonly PdfiumWorker _worker;
        private readonly PdfDoc _doc;
        private readonly NativeBuffer _buf = new NativeBuffer();   // used on the worker thread only
        private int _disposed;

        public PageRenderService(PdfiumWorker worker, PdfDoc doc, PageBitmapCache pageCache, PageBitmapCache thumbCache)
        {
            _worker = worker; _doc = doc; Pages = pageCache; Thumbs = thumbCache;
        }

        public PageBitmapCache Pages { get; }
        public PageBitmapCache Thumbs { get; }

        public Task<BitmapSource> RenderAsync(RenderKey key, CancellationToken token, bool thumbnail = false)
        {
            if (Volatile.Read(ref _disposed) != 0)
                return Task.FromException<BitmapSource>(new ObjectDisposedException(nameof(PageRenderService)));
            if (key.W <= 0 || key.H <= 0 || key.FullW <= 0 || key.FullH <= 0 || key.Bytes <= 0 || key.Bytes > int.MaxValue)
                return Task.FromException<BitmapSource>(new ArgumentOutOfRangeException(nameof(key)));
            var cache = thumbnail ? Thumbs : Pages;
            long gen = cache.Generation;
            var hit = cache.Get(key);
            if (hit != null) return Task.FromResult(hit);
            return _worker.Run(() =>
            {
                if (Volatile.Read(ref _disposed) != 0) throw new ObjectDisposedException(nameof(PageRenderService));
                token.ThrowIfCancellationRequested();
                var again = cache.Get(key);
                if (again != null) return again;
                var bmp = RenderNow(key);
                if (Volatile.Read(ref _disposed) == 0)
                    cache.PutIfGeneration(key, bmp, gen);
                if (cache.TakeEvicted(CollectAfterEvictedBytes)) { GC.Collect(); GC.WaitForPendingFinalizers(); }
                return bmp;
            }, token);
        }

        /// <summary>Worker thread only.</summary>
        private BitmapSource RenderNow(RenderKey key)
        {
            int bytes = checked((int)key.Bytes);
            int stride = checked(key.W * 4);
            using (var page = _doc.LoadPage(key.Page))
            {
                _buf.Ensure(bytes);
                PageRenderer.RenderRegion(page.Handle, _buf.Ptr, key.FullW, key.FullH, key.X, key.Y, key.W, key.H, key.Rotation, _doc.Form);
                var bmp = BitmapSource.Create(key.W, key.H, 96, 96, PixelFormats.Bgr32, null, _buf.Ptr, bytes, stride);
                bmp.Freeze();
                return bmp;
            }
        }

        /// <summary>
        /// Marks the service disposed immediately (so queued renders of a closed document cannot populate a new
        /// document's shared cache) and releases the native pixel buffer on the worker thread.
        /// </summary>
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            _worker.Run(() => _buf.Dispose());
        }
    }
}
