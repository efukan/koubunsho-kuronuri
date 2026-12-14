using System;
using System.IO;
using System.Runtime.InteropServices;

namespace Kuronuri.Core.Pdfium
{
    /// <summary>
    /// Owns a PDFium document handle together with the memory / stream / delegate it depends on.
    /// Must only be used on the PDFium worker thread (see <see cref="PdfiumWorker"/>).
    /// </summary>
    public sealed class PdfDoc : IDisposable
    {
        public IntPtr Handle { get; private set; }
        private GCHandle _pin;
        private byte[]? _clearOnDispose;
        private byte[]? _readChunk;
        private IntPtr _fileAccess;
        private PdfiumNative.GetBlockCallback? _callback;   // must stay referenced while the document is open
        private Stream? _stream;
        private IntPtr _form, _formInfo;
        private bool _formTried;

        private PdfDoc() { }

        /// <summary>
        /// Form-fill handle for drawing form fields (<c>FPDF_FFLDraw</c>, ARCHITECTURE §3), or zero when the document has
        /// no form. Created on first use. Every callback of FPDF_FORMFILLINFO is null, so no JavaScript, action, timer
        /// or URI is ever run; the handle is only used to draw. Worker thread only.
        /// </summary>
        public IntPtr Form
        {
            get
            {
                EnsureOpen();
                if (_formTried) return _form;
                _formTried = true;
                if (PdfiumNative.FPDF_GetFormType(Handle) == PdfiumNative.FORMTYPE_NONE) return IntPtr.Zero;
                const int InfoBytes = 512;   // FPDF_FORMFILLINFO v1 is 136 bytes on x64; the rest stays zero
                _formInfo = Marshal.AllocHGlobal(InfoBytes);
                for (int i = 0; i < InfoBytes; i += 8) Marshal.WriteInt64(_formInfo, i, 0);
                Marshal.WriteInt32(_formInfo, 0, 1);   // version = 1
                _form = PdfiumNative.FPDFDOC_InitFormFillEnvironment(Handle, _formInfo);
                return _form;
            }
        }

        public int PageCount
        {
            get { EnsureOpen(); return PdfiumNative.FPDF_GetPageCount(Handle); }
        }

        private void EnsureOpen()
        {
            if (Handle == IntPtr.Zero) throw new ObjectDisposedException(nameof(PdfDoc));
        }

        public static PdfDoc CreateNew()
        {
            var d = new PdfDoc { Handle = PdfiumNative.FPDF_CreateNewDocument() };
            if (d.Handle == IntPtr.Zero) throw new InvalidOperationException("FPDF_CreateNewDocument failed");
            return d;
        }

        /// <summary>The byte array is pinned until Dispose. With <paramref name="clearOnDispose"/> it is also zero-cleared then.</summary>
        public static PdfDoc FromBytes(byte[] data, bool clearOnDispose = false)
        {
            if (data == null) throw new ArgumentNullException(nameof(data));
            var d = new PdfDoc();
            if (clearOnDispose) d._clearOnDispose = data;
            try
            {
                if (data.Length == 0) throw new PdfLoadException(PdfErrorKind.Format);
                d._pin = GCHandle.Alloc(data, GCHandleType.Pinned);
                d.Handle = PdfiumNative.FPDF_LoadMemDocument64(d._pin.AddrOfPinnedObject(), (UIntPtr)(ulong)data.LongLength, null);
                if (d.Handle == IntPtr.Zero) { uint e = PdfiumNative.FPDF_GetLastError(); throw new PdfLoadException(PdfLoadException.FromPdfiumError(e)); }
                return d;
            }
            catch { d.Dispose(); throw; }
        }

        /// <summary>Opens a file read-only (FileShare.Read) and reads it on demand. The original is never written.</summary>
        public static PdfDoc FromFile(string path)
        {
            FileStream fs;
            try { fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 64 * 1024, FileOptions.RandomAccess); }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is NotSupportedException || e is ArgumentException)
            { throw new PdfLoadException(PdfErrorKind.File); }
            return FromStream(fs);
        }

        /// <summary>Reads on demand through a callback. The stream is owned and closed by this object.</summary>
        public static PdfDoc FromStream(Stream stream)
        {
            if (stream == null) throw new ArgumentNullException(nameof(stream));
            var d = new PdfDoc { _stream = stream };
            try
            {
                if (!stream.CanSeek || !stream.CanRead) throw new PdfLoadException(PdfErrorKind.File);
                long length = stream.Length;
                if (length <= 0) throw new PdfLoadException(PdfErrorKind.Format);
                if (length > uint.MaxValue) throw new PdfLoadException(PdfErrorKind.TooLarge);
                byte[] chunk = new byte[64 * 1024];
                d._readChunk = chunk;
                d._callback = (param, position, buffer, size) =>
                {
                    try
                    {
                        if ((ulong)position + size > (ulong)length) return 0;
                        stream.Position = position;
                        ulong done = 0;
                        while (done < size)
                        {
                            int n = stream.Read(chunk, 0, (int)Math.Min((ulong)chunk.Length, size - done));
                            if (n <= 0) return 0;
                            Marshal.Copy(chunk, 0, new IntPtr(buffer.ToInt64() + (long)done), n);
                            done += (uint)n;
                        }
                        return 1;
                    }
                    catch { return 0; }
                };
                var fa = new PdfiumNative.FPDF_FILEACCESS
                {
                    FileLen = checked((uint)length),
                    GetBlock = Marshal.GetFunctionPointerForDelegate(d._callback),
                    Param = IntPtr.Zero,
                };
                d._fileAccess = Marshal.AllocHGlobal(Marshal.SizeOf(typeof(PdfiumNative.FPDF_FILEACCESS)));
                Marshal.StructureToPtr(fa, d._fileAccess, false);
                d.Handle = PdfiumNative.FPDF_LoadCustomDocument(d._fileAccess, null);
                if (d.Handle == IntPtr.Zero) { uint e = PdfiumNative.FPDF_GetLastError(); throw new PdfLoadException(PdfLoadException.FromPdfiumError(e)); }
                return d;
            }
            catch { d.Dispose(); throw; }
        }

        public PdfPage LoadPage(int index) { EnsureOpen(); return new PdfPage(this, index); }

        public void SaveTo(Stream output, uint flags)
        {
            EnsureOpen();
            if (output == null) throw new ArgumentNullException(nameof(output));
            byte[] chunk = new byte[64 * 1024];
            Exception? error = null;
            PdfiumNative.WriteBlockCallback cb = (self, data, size) =>
            {
                try
                {
                    ulong done = 0;
                    while (done < size)
                    {
                        int n = (int)Math.Min((ulong)chunk.Length, size - done);
                        Marshal.Copy(new IntPtr(data.ToInt64() + (long)done), chunk, 0, n);
                        output.Write(chunk, 0, n);
                        done += (uint)n;
                    }
                    return 1;
                }
                catch (Exception e) { error = e; return 0; }
            };
            bool ok;
            try
            {
                var fw = new PdfiumNative.FPDF_FILEWRITE { Version = 1, WriteBlock = Marshal.GetFunctionPointerForDelegate(cb) };
                ok = PdfiumNative.FPDF_SaveAsCopy(Handle, ref fw, flags);
            }
            finally
            {
                GC.KeepAlive(cb);
                Array.Clear(chunk, 0, chunk.Length);
            }
            if (error != null) throw new IOException("write failed", error);
            if (!ok) throw new InvalidOperationException("FPDF_SaveAsCopy failed");
        }

        public void Dispose()
        {
            if (_form != IntPtr.Zero) { PdfiumNative.FPDFDOC_ExitFormFillEnvironment(_form); _form = IntPtr.Zero; }
            if (_formInfo != IntPtr.Zero) { Marshal.FreeHGlobal(_formInfo); _formInfo = IntPtr.Zero; }
            if (Handle != IntPtr.Zero) { PdfiumNative.FPDF_CloseDocument(Handle); Handle = IntPtr.Zero; }
            if (_pin.IsAllocated) _pin.Free();
            if (_clearOnDispose != null) { Array.Clear(_clearOnDispose, 0, _clearOnDispose.Length); _clearOnDispose = null; }
            if (_readChunk != null) { Array.Clear(_readChunk, 0, _readChunk.Length); _readChunk = null; }
            if (_fileAccess != IntPtr.Zero) { Marshal.FreeHGlobal(_fileAccess); _fileAccess = IntPtr.Zero; }
            _stream?.Dispose(); _stream = null;
            _callback = null;
        }
    }

    /// <summary>A loaded page; closes itself on Dispose.</summary>
    public sealed class PdfPage : IDisposable
    {
        public IntPtr Handle { get; private set; }
        public int Index { get; }

        internal PdfPage(PdfDoc doc, int index)
        {
            Index = index;
            Handle = PdfiumNative.FPDF_LoadPage(doc.Handle, index);
            if (Handle == IntPtr.Zero) throw new PdfLoadException(PdfErrorKind.Page);
        }

        public double Width => PdfiumNative.FPDF_GetPageWidthF(Handle);
        public double Height => PdfiumNative.FPDF_GetPageHeightF(Handle);

        public void Dispose()
        {
            if (Handle != IntPtr.Zero) { PdfiumNative.FPDF_ClosePage(Handle); Handle = IntPtr.Zero; }
        }
    }
}
