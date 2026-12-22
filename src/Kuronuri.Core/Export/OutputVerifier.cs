using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Kuronuri.Core.Model;
using Kuronuri.Core.Pdfium;
using Kuronuri.Core.Rendering;

namespace Kuronuri.Core.Export
{
    /// <summary>
    /// Verifies a final output file. An empty list means it passed. The structure check seeks through the file and only
    /// reads the xref, the object heads and streams image data in chunks, so a large output never has to be held in memory.
    /// </summary>
    public static class OutputVerifier
    {
        private static readonly Regex RxTail = new Regex(@"\nstartxref\n(\d+)\n%%EOF\n\z");
        private static readonly Regex RxXref = new Regex(@"\Axref\n0 (\d+)\n((?:\d{10} \d{5} [nf] \n)+)trailer\n<< /Size (\d+) /Root 1 0 R >>\nstartxref\n(\d+)\n%%EOF\n\z");
        private static readonly Regex RxCatalog = new Regex(@"\A<< /Type /Catalog /Pages 2 0 R >>\z");
        private static readonly Regex RxPages = new Regex(@"\A<< /Type /Pages /Count (\d+) /Kids \[(\d+ 0 R(?: \d+ 0 R)*)\] >>\z");
        private static readonly Regex RxKidRef = new Regex(@"(\d+) 0 R");
        private static readonly Regex RxPage = new Regex(@"\A<< /Type /Page /Parent 2 0 R /MediaBox \[0 0 (\d+(?:\.\d+)?) (\d+(?:\.\d+)?)\] /Resources << /XObject << /Im0 (\d+) 0 R >> >> /Contents (\d+) 0 R >>\z");
        private static readonly Regex RxContents = new Regex(@"\A<< /Length (\d+) >>\z");
        private static readonly Regex RxContentBody = new Regex(@"\Aq (\d+(?:\.\d+)?) 0 0 (\d+(?:\.\d+)?) 0 0 cm /Im0 Do Q\z");
        private static readonly Regex RxImage = new Regex(@"\A<< /Type /XObject /Subtype /Image /Width (\d+) /Height (\d+) /ColorSpace /Device(RGB|Gray) /BitsPerComponent 8 /Filter /(DCTDecode|FlateDecode) /Length (\d+) >>\z");

        private const string StreamEnd = "\nendstream\nendobj\n";   // 18 bytes
        private const int MaxHeadBytes = 64 * 1024;                  // an object head (3 lines) is never longer than this

        /// <summary>True when the file at <paramref name="path"/> is a disclosure PDF written by this application, as it was
        /// written (it passes <see cref="VerifyStructure(Stream, int)"/>). False for a file that cannot be read.</summary>
        public static bool IsFinalOutput(string path)
        {
            try
            {
                if (!File.Exists(path)) return false;
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    int header = MiniPdfWriter.Header.Length;
                    if (fs.Length < header || MiniPdfWriter.Latin1.GetString(ReadAt(fs, 0, header)) != MiniPdfWriter.Header) return false;
                    int tailLen = (int)Math.Min(64, fs.Length);
                    var tail = RxTail.Match(MiniPdfWriter.Latin1.GetString(ReadAt(fs, fs.Length - tailLen, tailLen)));
                    if (!tail.Success || !long.TryParse(tail.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out long xref) ||
                        xref <= 0 || xref >= fs.Length || fs.Length - xref > int.MaxValue) return false;
                    var table = RxXref.Match(MiniPdfWriter.Latin1.GetString(ReadAt(fs, xref, (int)(fs.Length - xref))));
                    if (!table.Success || !int.TryParse(table.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int size) ||
                        size < 6 || (size - 3) % 3 != 0) return false;   // catalog, page tree and three objects per page
                    return VerifyStructure(fs, (size - 3) / 3).Count == 0;
                }
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is ArgumentException || e is NotSupportedException)
            {
                return false;
            }
        }

        public static List<string> VerifyStructure(byte[] pdf, int pageCount)
        {
            using (var ms = new MemoryStream(pdf, false)) return VerifyStructure(ms, pageCount);
        }

        /// <summary>
        /// Whitelist check: walks every object through the xref table. Each object must be exactly one of the five
        /// known shapes, objects must be contiguous (no hidden bytes), references must form a 1-to-1 bijection,
        /// image streams must match their declared dimensions and carry no metadata, and nothing may follow %%EOF.
        /// </summary>
        public static List<string> VerifyStructure(Stream pdf, int pageCount)
        {
            var fails = new List<string>();
            if (pageCount <= 0) { fails.Add("invalid page count"); return fails; }
            var L = MiniPdfWriter.Latin1;
            long fileLen = pdf.Length;
            if (fileLen < MiniPdfWriter.Header.Length) { fails.Add("file too short"); return fails; }
            int tailLen = (int)Math.Min(64, fileLen);
            var mt = RxTail.Match(L.GetString(ReadAt(pdf, fileLen - tailLen, tailLen)));
            if (!mt.Success) { fails.Add("tail: startxref/EOF not found at the end"); return fails; }
            if (!long.TryParse(mt.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out long xref) || xref <= 0 || xref >= fileLen)
            { fails.Add("xref offset out of range"); return fails; }
            long xrefLen = fileLen - xref;
            long maxXref = 20L * (3 + 3L * pageCount) + 256;
            if (xrefLen > maxXref) { fails.Add("xref/trailer is too long"); return fails; }
            var mx = RxXref.Match(L.GetString(ReadAt(pdf, xref, (int)xrefLen)));
            if (!mx.Success) { fails.Add("xref/trailer is not in the expected form"); return fails; }
            if (!int.TryParse(mx.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int size))
            { fails.Add("xref size out of range"); return fails; }
            if (mx.Groups[3].Value != mx.Groups[1].Value) fails.Add("trailer /Size mismatch");
            if (!long.TryParse(mx.Groups[4].Value, NumberStyles.None, CultureInfo.InvariantCulture, out long xrefInTail) || xrefInTail != xref)
                fails.Add("startxref mismatch");
            if (size != 3 + 3 * pageCount) fails.Add("object count is " + (size - 1) + ", expected " + (2 + 3 * pageCount));
            string entries = mx.Groups[2].Value;
            if (entries.Length != size * 20) { fails.Add("xref entry count mismatch"); return fails; }
            if (entries.Substring(0, 20) != "0000000000 65535 f \n") fails.Add("xref free head mismatch");

            var byOffset = new SortedDictionary<long, int>();
            for (int i = 1; i < size; i++)
            {
                string e = entries.Substring(i * 20, 20);
                if (e.Substring(10, 10) != " 00000 n \n") { fails.Add("invalid xref entry " + i); continue; }
                if (!long.TryParse(e.Substring(0, 10), NumberStyles.None, CultureInfo.InvariantCulture, out long off))
                { fails.Add("invalid xref offset " + i); continue; }
                byOffset[off] = i;
            }
            if (byOffset.Count != size - 1) { fails.Add("duplicate or free object offsets"); return fails; }
            if (byOffset.Keys.First() != MiniPdfWriter.Header.Length) fails.Add("unexpected bytes between header and first object");
            if (L.GetString(ReadAt(pdf, 0, Math.Min(MiniPdfWriter.Header.Length, (int)fileLen))) != MiniPdfWriter.Header) fails.Add("header mismatch");

            int nCatalog = 0, nPages = 0, nPage = 0, nContents = 0, nImage = 0;
            List<int>? kidsList = null;
            var imageObjs = new HashSet<int>();
            var contentDims = new Dictionary<int, (string W, string H)>();
            var pageRefs = new Dictionary<int, (string W, string H, int Img, int Cont)>();

            var offsets = byOffset.Keys.ToList();
            for (int k = 0; k < offsets.Count; k++)
            {
                long start = offsets[k];
                long end = k + 1 < offsets.Count ? offsets[k + 1] : xref;
                if (end <= start || end > fileLen) { fails.Add("object offsets out of order"); break; }
                int num = byOffset[start];
                byte[] head = ReadAt(pdf, start, (int)Math.Min(MaxHeadBytes, end - start));
                int pos = 0;
                string h = ReadLine(head, ref pos);
                if (h != num.ToString(CultureInfo.InvariantCulture) + " 0 obj") { fails.Add("object header mismatch at " + start); continue; }
                string dict = ReadLine(head, ref pos);
                string next = ReadLine(head, ref pos);
                long p = start + pos;   // absolute position after the three lines
                Match m;
                if (next == "endobj")
                {
                    if (RxCatalog.IsMatch(dict))
                    {
                        nCatalog++;
                        if (num != 1) fails.Add("catalog object number mismatch");
                    }
                    else if ((m = RxPages.Match(dict)).Success)
                    {
                        nPages++;
                        if (num != 2) fails.Add("pages object number mismatch");
                        if (m.Groups[1].Value != pageCount.ToString(CultureInfo.InvariantCulture)) fails.Add("/Count mismatch");
                        kidsList = new List<int>();
                        foreach (Match km in RxKidRef.Matches(m.Groups[2].Value))
                        {
                            if (int.TryParse(km.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int kid)) kidsList.Add(kid);
                            else fails.Add("invalid kid reference");
                        }
                    }
                    else if ((m = RxPage.Match(dict)).Success)
                    {
                        nPage++;
                        if (int.TryParse(m.Groups[3].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int imgRef) &&
                            int.TryParse(m.Groups[4].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int contRef))
                            pageRefs[num] = (m.Groups[1].Value, m.Groups[2].Value, imgRef, contRef);
                        else fails.Add("invalid page references in " + num);
                    }
                    else fails.Add("unknown object " + num);
                }
                else if (next == "stream")
                {
                    bool isImage = (m = RxImage.Match(dict)).Success;
                    if (!isImage) m = RxContents.Match(dict);
                    if (!m.Success) { fails.Add("unknown stream object " + num); continue; }
                    if (!long.TryParse(m.Groups[isImage ? 5 : 1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out long len) ||
                        len < 0 || len > fileLen - p - StreamEnd.Length)
                    { fails.Add("stream length out of range in " + num); continue; }
                    if (isImage)
                    {
                        nImage++;
                        imageObjs.Add(num);
                        if (!int.TryParse(m.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int iw) || iw <= 0 ||
                            !int.TryParse(m.Groups[2].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int ih) || ih <= 0)
                        { fails.Add("invalid image dimensions in " + num); continue; }
                        int comps = m.Groups[3].Value == "RGB" ? 3 : 1;
                        if (m.Groups[4].Value == "DCTDecode")
                        {
                            if (!JpegOk(pdf, p, len, iw, ih, comps)) fails.Add("image " + num + " is not a clean JPEG matching its dictionary");
                        }
                        else
                        {
                            long expected;
                            try { expected = checked((long)iw * ih * comps); }
                            catch (OverflowException) { fails.Add("image size overflow in " + num); continue; }
                            if (!ZlibOk(pdf, p, len, expected)) fails.Add("image " + num + " is not a valid zlib stream of the declared size");
                        }
                    }
                    else
                    {
                        nContents++;
                        Match cm;
                        if (len > 256 || !(cm = RxContentBody.Match(L.GetString(ReadAt(pdf, p, (int)len)))).Success)
                            fails.Add("unexpected content stream in " + num);
                        else
                            contentDims[num] = (cm.Groups[1].Value, cm.Groups[2].Value);
                    }
                    p += len;
                    if (L.GetString(ReadAt(pdf, p, StreamEnd.Length)) != StreamEnd) { fails.Add("stream terminator missing in " + num); continue; }
                    p += StreamEnd.Length;
                }
                else { fails.Add("unexpected token after dictionary in " + num); continue; }
                if (p != end) fails.Add("gap or overlap after object " + num);
            }
            if (nCatalog != 1 || nPages != 1 || nPage != pageCount || nContents != pageCount || nImage != pageCount)
                fails.Add("object kinds: catalog=" + nCatalog + " pages=" + nPages + " page=" + nPage + " contents=" + nContents + " image=" + nImage);

            // Bijection check: every /Page is referenced once in /Kids and references a unique /Image and /Contents with matching size.
            if (kidsList == null || kidsList.Count != pageCount)
            {
                fails.Add("/Kids count mismatch");
            }
            else
            {
                var seenPages = new HashSet<int>();
                var seenImgs = new HashSet<int>();
                var seenConts = new HashSet<int>();
                foreach (int pgNum in kidsList)
                {
                    if (!seenPages.Add(pgNum) || !pageRefs.TryGetValue(pgNum, out var pr))
                    { fails.Add("invalid or duplicate page ref " + pgNum); continue; }
                    if (!seenImgs.Add(pr.Img) || !imageObjs.Contains(pr.Img))
                        fails.Add("invalid or duplicate image ref in page " + pgNum);
                    if (!seenConts.Add(pr.Cont) || !contentDims.TryGetValue(pr.Cont, out var cd))
                        fails.Add("invalid or duplicate content ref in page " + pgNum);
                    else if (cd.W != pr.W || cd.H != pr.H)
                        fails.Add("content transform does not match MediaBox in page " + pgNum);
                }
                if (seenPages.Count != pageRefs.Count || seenImgs.Count != imageObjs.Count || seenConts.Count != contentDims.Count)
                    fails.Add("unreferenced objects present");
            }
            return fails;
        }

        private static byte[] ReadAt(Stream s, long pos, int count)
        {
            var b = new byte[Math.Max(0, count)];
            s.Position = pos;
            int done = 0;
            while (done < b.Length)
            {
                int n = s.Read(b, done, b.Length - done);
                if (n <= 0) break;
                done += n;
            }
            if (done < b.Length) Array.Resize(ref b, done);
            return b;
        }

        private static string ReadLine(byte[] b, ref int pos)
        {
            int s = pos;
            while (pos < b.Length && b[pos] != (byte)'\n') pos++;
            string line = MiniPdfWriter.Latin1.GetString(b, s, pos - s);
            if (pos < b.Length) pos++;
            return line;
        }

        /// <summary>
        /// Walks JPEG markers and entropy scan to confirm: SOI at start, EOI at exact end (no trailing hidden bytes),
        /// no COM or APP1..APP15 metadata segments, and SOF dimensions / component count match the PDF image dictionary.
        /// </summary>
        private static bool JpegOk(Stream pdf, long pos, long len, int expectedW, int expectedH, int expectedComps)
        {
            if (len < 4) return false;
            byte[] a = ReadAt(pdf, pos, 2);
            byte[] z = ReadAt(pdf, pos + len - 2, 2);
            if (a.Length != 2 || z.Length != 2 || a[0] != 0xFF || a[1] != 0xD8 || z[0] != 0xFF || z[1] != 0xD9) return false;

            long end = pos + len;
            long cur = pos + 2;
            bool sawSof = false, sawSos = false;
            byte[] scanBuf = new byte[64 * 1024];
            try
            {
                while (cur < end)
                {
                    // Read marker prefix 0xFF (allowing fill 0xFF bytes per ITU-T T.81).
                    byte[] b = ReadAt(pdf, cur, 2);
                    if (b.Length < 2 || b[0] != 0xFF) return false;
                    cur++;
                    while (b[1] == 0xFF)
                    {
                        cur++;
                        if (cur >= end) return false;
                        b = ReadAt(pdf, cur, 1);
                        if (b.Length < 1) return false;
                        b = new byte[] { 0xFF, b[0] };
                    }
                    int marker = b[1];
                    cur++;
                    if (marker == 0xD9) return sawSof && sawSos && cur == end;   // EOI must be exact stream end
                    if (marker >= 0xD0 && marker <= 0xD7) continue;               // standalone RST markers
                    bool isSof = marker >= 0xC0 && marker <= 0xC3;
                    bool allowed = isSof || marker == 0xE0 || marker == 0xDB || marker == 0xC4 || marker == 0xDD || marker == 0xDA;
                    if (!allowed) return false;   // whitelist: reject COM, APP1..APP15, and unknown markers

                    if (cur + 2 > end) return false;
                    byte[] lb = ReadAt(pdf, cur, 2);
                    if (lb.Length < 2) return false;
                    int segLen = (lb[0] << 8) | lb[1];
                    if (segLen < 2 || cur + segLen > end) return false;

                    if (marker == 0xE0)
                    {
                        // Only accept a standard 16-byte JFIF APP0 header (no thumbnails or extra payload).
                        if (segLen != 16) return false;
                        byte[] jfif = ReadAt(pdf, cur + 2, 5);
                        if (jfif.Length < 5 || jfif[0] != (byte)'J' || jfif[1] != (byte)'F' || jfif[2] != (byte)'I' || jfif[3] != (byte)'F' || jfif[4] != 0)
                            return false;
                    }
                    else if (isSof)
                    {
                        if (segLen < 8) return false;
                        byte[] sof = ReadAt(pdf, cur + 2, 6);
                        if (sof.Length < 6) return false;
                        int precision = sof[0];
                        int h = (sof[1] << 8) | sof[2];
                        int w = (sof[3] << 8) | sof[4];
                        int comps = sof[5];
                        if (precision != 8 || w != expectedW || h != expectedH || comps != expectedComps) return false;
                        sawSof = true;
                    }
                    cur += segLen;

                    if (marker == 0xDA)   // SOS: scan entropy-coded data until the next non-RST marker
                    {
                        if (!sawSof) return false;
                        sawSos = true;
                        bool prevFF = false;
                        bool foundMarker = false;
                        while (cur < end && !foundMarker)
                        {
                            int toRead = (int)Math.Min(scanBuf.Length, end - cur);
                            pdf.Position = cur;
                            int n = pdf.Read(scanBuf, 0, toRead);
                            if (n <= 0) return false;
                            for (int i = 0; i < n; i++)
                            {
                                byte v = scanBuf[i];
                                if (prevFF)
                                {
                                    if (v == 0x00) { prevFF = false; continue; }                       // byte-stuffed 0xFF
                                    if (v == 0xFF) { continue; }                                        // fill 0xFF
                                    if (v >= 0xD0 && v <= 0xD7) { prevFF = false; continue; }          // restart marker
                                    // Rewind to the 0xFF marker byte so the outer loop parses it.
                                    cur = cur + i - 1;
                                    foundMarker = true;
                                    break;
                                }
                                if (v == 0xFF) prevFF = true;
                            }
                            if (!foundMarker) cur += n;
                        }
                        if (!foundMarker) return false;
                    }
                }
                return false;
            }
            finally
            {
                Array.Clear(scanBuf, 0, scanBuf.Length);
            }
        }

        /// <summary>Inflates a zlib stream in place (streaming) and checks decoded length, Adler-32 trailer, and no trailing hidden bytes.</summary>
        private static bool ZlibOk(Stream pdf, long pos, long len, long expected)
        {
            if (len < 6 || expected < 0) return false;
            byte[] hdr = ReadAt(pdf, pos, 2);
            if (hdr.Length < 2 || hdr[0] != 0x78 || ((hdr[0] << 8) | hdr[1]) % 31 != 0) return false;
            byte[] tr = ReadAt(pdf, pos + len - 4, 4);
            if (tr.Length < 4) return false;
            uint stored = ((uint)tr[0] << 24) | ((uint)tr[1] << 16) | ((uint)tr[2] << 8) | tr[3];
            uint a = 1, b = 0; long total = 0;
            var chunk = new byte[64 * 1024];
            try
            {
                using (var window = new WindowStream(pdf, pos + 2, len - 6))
                using (var ds = new System.IO.Compression.DeflateStream(window, System.IO.Compression.CompressionMode.Decompress, true))
                {
                    int n;
                    while ((n = ds.Read(chunk, 0, chunk.Length)) > 0)
                    {
                        total += n;
                        if (total > expected) return false;
                        for (int i = 0; i < n; i++) { a = (a + chunk[i]) % 65521; b = (b + a) % 65521; }
                    }
                    if (window.Position != window.Length) return false;
                }
            }
            catch (InvalidDataException) { return false; }
            finally { Array.Clear(chunk, 0, chunk.Length); }
            return total == expected && ((b << 16) | a) == stored;
        }

        /// <summary>
        /// Read-only view of [start, start+length) of another seekable stream.
        /// Feeds the final 8KB one byte at a time from a pre-read tail buffer so DeflateStream stops at the exact
        /// DEFLATE end-of-block byte, exposing even a single smuggled trailing byte before the Adler-32 trailer.
        /// </summary>
        private sealed class WindowStream : Stream
        {
            private const int TailBytes = 8192;
            private readonly Stream _s; private readonly long _start, _len; private long _pos;
            private byte[]? _tail; private long _tailStart;
            public WindowStream(Stream s, long start, long len) { _s = s; _start = start; _len = len; }
            public override bool CanRead => true;
            public override bool CanSeek => false;
            public override bool CanWrite => false;
            public override long Length => _len;
            public override long Position { get => _pos; set => throw new NotSupportedException(); }
            public override void Flush() { }
            public override int Read(byte[] buffer, int offset, int count)
            {
                long left = _len - _pos;
                if (left <= 0 || count <= 0) return 0;
                if (left > TailBytes)
                {
                    int toRead = (int)Math.Min(count, left - TailBytes);
                    _s.Position = _start + _pos;
                    int n = _s.Read(buffer, offset, toRead);
                    _pos += n;
                    return n;
                }
                if (_tail == null)
                {
                    _tailStart = _pos;
                    _tail = ReadAt(_s, _start + _pos, (int)left);
                }
                int idx = (int)(_pos - _tailStart);
                if (idx >= _tail.Length) return 0;
                buffer[offset] = _tail[idx];
                _pos++;
                return 1;
            }
            protected override void Dispose(bool disposing)
            {
                if (_tail != null) { Array.Clear(_tail, 0, _tail.Length); _tail = null; }
                base.Dispose(disposing);
            }
            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();
            public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        }

        public static List<string> VerifyWithPdfium(byte[] pdf, IReadOnlyList<PageInfo> pages, IReadOnlyList<RedactionItem> items, RedactionStyle style)
        {
            using (var doc = PdfDoc.FromBytes(pdf)) return VerifyWithPdfium(doc, pages, items, style);
        }

        /// <summary>Re-opens the output with PDFium: no text, one image per page, no annotations / attachments / bookmarks / metadata, and burned pixels.</summary>
        public static List<string> VerifyWithPdfium(PdfDoc doc, IReadOnlyList<PageInfo> pages, IReadOnlyList<RedactionItem> items, RedactionStyle style)
        {
            var fails = new List<string>();
            if (doc.PageCount != pages.Count) { fails.Add("page count"); return fails; }
            if (PdfiumNative.FPDFDoc_GetAttachmentCount(doc.Handle) != 0) fails.Add("attachments present");
            if (PdfiumNative.FPDFBookmark_GetFirstChild(doc.Handle, IntPtr.Zero) != IntPtr.Zero) fails.Add("bookmarks present");
            foreach (string tag in new[] { "Title", "Author", "Subject", "Keywords", "Creator", "Producer", "CreationDate", "ModDate" })
                if (PdfiumNative.FPDF_GetMetaText(doc.Handle, tag, null, 0) > 2) fails.Add("metadata present: " + tag);

            for (int i = 0; i < pages.Count; i++)
            {
                IntPtr page = PdfiumNative.FPDF_LoadPage(doc.Handle, i);
                if (page == IntPtr.Zero) { fails.Add("page " + (i + 1) + " load"); continue; }
                try
                {
                    string P = "page " + (i + 1) + ": ";
                    double pw = pages[i].Width, ph = pages[i].Height;
                    if (Math.Abs(PdfiumNative.FPDF_GetPageWidthF(page) - pw) > 0.01 || Math.Abs(PdfiumNative.FPDF_GetPageHeightF(page) - ph) > 0.01) fails.Add(P + "size");
                    if (PdfiumNative.FPDFPage_GetRotation(page) != 0) fails.Add(P + "rotation");
                    if (PdfiumNative.FPDFPage_GetAnnotCount(page) != 0) fails.Add(P + "annotations");
                    if (PdfiumNative.FPDFPage_CountObjects(page) != 1 ||
                        PdfiumNative.FPDFPageObj_GetType(PdfiumNative.FPDFPage_GetObject(page, 0)) != PdfiumNative.FPDF_PAGEOBJ_IMAGE) fails.Add(P + "objects");
                    IntPtr tp = PdfiumNative.FPDFText_LoadPage(page);
                    if (tp != IntPtr.Zero) { if (PdfiumNative.FPDFText_CountChars(tp) != 0) fails.Add(P + "text"); PdfiumNative.FPDFText_ClosePage(tp); }

                    var onPage = items.Where(x => x.PageIndex == i).ToList();
                    if (onPage.Count == 0) continue;
                    using (var r = Raster.Render(page, 100))
                    {
                        double border = style == RedactionStyle.WhiteWithBorder ? Math.Max(2 / r.Sx, 0.75) + 2.5 : 1.5;
                        foreach (var item in onPage)
                            foreach (var s in item.Shapes)
                            {
                                bool narrowWhite = style == RedactionStyle.WhiteWithBorder && IsNarrowForWhiteInterior(s, border, pw, ph);
                                foreach (var pt in InteriorSamples(s, border, pw, ph))
                                {
                                    r.Rgb(pt.X, pt.Y, out int cr, out int cg, out int cb);
                                    bool isBlack = cr <= 48 && cg <= 48 && cb <= 48;
                                    bool isWhite = cr >= 207 && cg >= 207 && cb >= 207;
                                    bool ok = style == RedactionStyle.Black ? isBlack : (narrowWhite ? (isBlack || isWhite) : isWhite);
                                    if (!ok) { fails.Add(P + "pixel not burned at " + pt.X.ToString("0.#", CultureInfo.InvariantCulture) + "," + pt.Y.ToString("0.#", CultureInfo.InvariantCulture)); break; }
                                }
                            }
                    }
                }
                finally { PdfiumNative.FPDF_ClosePage(page); }
            }
            return fails;
        }

        private static bool IsNarrowForWhiteInterior(Shape s, double inset, double pageW, double pageH)
        {
            if (s is RectShape r)
            {
                double l = Math.Max(0, r.X), t = Math.Max(0, r.Y);
                double rr = Math.Min(pageW, r.X + r.W), b = Math.Min(pageH, r.Y + r.H);
                return rr - l <= 2 * inset || b - t <= 2 * inset;
            }
            return ((StrokeShape)s).WidthPt <= 2 * inset;
        }

        private static IEnumerable<Point2> InteriorSamples(Shape s, double inset, double pageW, double pageH)
        {
            if (s is RectShape r)
            {
                double l = Math.Max(0, r.X), t = Math.Max(0, r.Y);
                double rr = Math.Min(pageW, r.X + r.W), b = Math.Min(pageH, r.Y + r.H);
                double w = rr - l, h = b - t;
                if (w <= 0 || h <= 0) yield break;
                if (w <= 2 * inset || h <= 2 * inset) { yield return new Point2(l + w / 2, t + h / 2); yield break; }
                for (int iy = 0; iy <= 4; iy++)
                    for (int ix = 0; ix <= 6; ix++)
                        yield return new Point2(l + inset + (w - 2 * inset) * ix / 6.0, t + inset + (h - 2 * inset) * iy / 4.0);
                yield break;
            }
            var st = (StrokeShape)s;
            if (st.Points.Count == 0) yield break;
            if (st.Points.Count == 1)
            {
                var p0 = st.Points[0];
                if (InPage(p0, pageW, pageH)) yield return p0;
                yield break;
            }
            // Sample both vertices and intermediate points along every segment (RDP simplifies long straight strokes to 2 points).
            for (int i = 0; i < st.Points.Count - 1; i++)
            {
                var a = st.Points[i];
                var b = st.Points[i + 1];
                double dist = Math.Sqrt((b.X - a.X) * (b.X - a.X) + (b.Y - a.Y) * (b.Y - a.Y));
                int steps = Math.Max(2, (int)Math.Ceiling(dist / 8.0));
                int end = i == st.Points.Count - 2 ? steps : steps - 1;
                for (int k = 0; k <= end; k++)
                {
                    double u = (double)k / steps;
                    var pt = new Point2(a.X + (b.X - a.X) * u, a.Y + (b.Y - a.Y) * u);
                    if (InPage(pt, pageW, pageH)) yield return pt;
                }
            }
        }

        private static bool InPage(Point2 p, double pageW, double pageH) =>
            p.X >= 0 && p.X < pageW && p.Y >= 0 && p.Y < pageH;
    }
}
