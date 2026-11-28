using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Kuronuri.Core.Export;
using Kuronuri.Core.Geometry;
using Kuronuri.Core.Hybrid;
using Kuronuri.Core.Model;
using Kuronuri.Core.Pdfium;
using Kuronuri.Core.Rendering;
using Xunit;

namespace Kuronuri.Core.Tests
{
    /// <summary>Adversarial security &amp; confidentiality regression tests (Domain 1).</summary>
    public class AdversarialSecurityTests
    {
        private static StandardData D => StandardData.Instance;

        private static byte[] ExportBytes(IReadOnlyList<RedactionItem> items, RedactionStyle style, FinalExportOptions opt, byte[]? src = null) =>
            Pdf.Run(() =>
            {
                using var ms = new MemoryStream();
                using var doc = PdfDoc.FromBytes(src ?? D.Td.Bytes);
                FinalExporter.Export(doc, items, style, ms, opt);
                return ms.ToArray();
            });

        [Fact]
        public void VerifierRejectsExtraTrailingNewlineAfterEof()
        {
            byte[] fin = ExportBytes(D.Items, RedactionStyle.Black, new FinalExportOptions());
            byte[] tampered = fin.Concat(new byte[] { (byte)'\n' }).ToArray();
            Assert.NotEmpty(OutputVerifier.VerifyStructure(tampered, 5));
        }

        [Theory]
        [InlineData(1)]
        [InlineData(6)]
        [InlineData(16384)]
        public void VerifierRejectsHiddenBytesAppendedInsideFlateStream(int hiddenBytes)
        {
            // Craft a minimal valid 1-page lossless PDF, then append hidden bytes (even a single byte or "SECRET")
            // after the DEFLATE final block (before the 4-byte Adler-32 trailer) while keeping /Length and xref valid.
            byte[] raw = new byte[10 * 10];   // 10x10 Gray8
            byte[] z = MiniPdfWriter.ZlibCompress(raw);
            byte[] hidden = Encoding.ASCII.GetBytes(new string('S', hiddenBytes));
            byte[] smuggled = new byte[z.Length + hidden.Length];
            Buffer.BlockCopy(z, 0, smuggled, 0, z.Length - 4);
            Buffer.BlockCopy(hidden, 0, smuggled, z.Length - 4, hidden.Length);
            Buffer.BlockCopy(z, z.Length - 4, smuggled, z.Length - 4 + hidden.Length, 4);

            byte[] pdf = BuildOnePageRawPdf("/DeviceGray", "/FlateDecode", 10, 10, smuggled);
            Assert.NotEmpty(OutputVerifier.VerifyStructure(pdf, 1));
        }

        [Fact]
        public void VerifierRejectsJpegWithInjectedCommentOrExifOrOversizedApp0Metadata()
        {
            var onePage = TestPdfFactory.Build(new[] { new TestPdfFactory.PageSpec { TextLines = 2 } }, false);
            byte[] clean = ExportBytes(new List<RedactionItem>(), RedactionStyle.Black, new FinalExportOptions { TryLossless = false }, onePage.Bytes);
            Assert.Empty(OutputVerifier.VerifyStructure(clean, 1));
            byte[] jpeg = ExtractFirstStream(clean);
            var (w, h, colorSpace) = ExtractFirstImageMeta(clean);

            // Inject a JPEG COM (0xFFFE) segment containing "SECRET" right after SOI.
            byte[] payload = Encoding.ASCII.GetBytes("SECRET");
            byte[] seg = new byte[4 + payload.Length];
            seg[0] = 0xFF; seg[1] = 0xFE;
            seg[2] = (byte)((payload.Length + 2) >> 8); seg[3] = (byte)((payload.Length + 2) & 0xFF);
            Buffer.BlockCopy(payload, 0, seg, 4, payload.Length);

            Assert.NotEmpty(OutputVerifier.VerifyStructure(BuildOnePageRawPdf(colorSpace, "/DCTDecode", w, h, InjectAfterSoi(jpeg, seg)), 1));

            // Inject an APP1 (EXIF, 0xFFE1) segment.
            seg[1] = 0xE1;
            Assert.NotEmpty(OutputVerifier.VerifyStructure(BuildOnePageRawPdf(colorSpace, "/DCTDecode", w, h, InjectAfterSoi(jpeg, seg)), 1));

            // Inject a non-JFIF / oversized APP0 (0xFFE0) segment carrying "SECRET".
            seg[1] = 0xE0;
            Assert.NotEmpty(OutputVerifier.VerifyStructure(BuildOnePageRawPdf(colorSpace, "/DCTDecode", w, h, InjectAfterSoi(jpeg, seg)), 1));
        }

        [Fact]
        public void VerifierRejectsJpegWithTrailingHiddenBytesAfterEoi()
        {
            // Build a valid 1-page JPEG PDF first so dimensions match.
            var onePage = TestPdfFactory.Build(new[] { new TestPdfFactory.PageSpec { TextLines = 2 } }, false);
            byte[] clean = ExportBytes(new List<RedactionItem>(), RedactionStyle.Black, new FinalExportOptions { TryLossless = false }, onePage.Bytes);
            Assert.Empty(OutputVerifier.VerifyStructure(clean, 1));

            byte[] jpeg = ExtractFirstStream(clean);
            var (w, h, colorSpace) = ExtractFirstImageMeta(clean);
            byte[] smuggled = jpeg.Concat(Encoding.ASCII.GetBytes("SECRET")).Concat(new byte[] { 0xFF, 0xD9 }).ToArray();
            byte[] bad = BuildOnePageRawPdf(colorSpace, "/DCTDecode", w, h, smuggled);
            Assert.NotEmpty(OutputVerifier.VerifyStructure(bad, 1));
        }

        [Fact]
        public void VerifierRejectsOrphanImageObjectAndDuplicateImageReference()
        {
            var twoPages = TestPdfFactory.Build(new[] { new TestPdfFactory.PageSpec(), new TestPdfFactory.PageSpec() }, false);
            byte[] clean = ExportBytes(new List<RedactionItem>(), RedactionStyle.Black, new FinalExportOptions { TryLossless = true }, twoPages.Bytes);
            Assert.Empty(OutputVerifier.VerifyStructure(clean, 2));

            // Page 1 uses image 3 0 R, Page 2 uses image 6 0 R. Point Page 2 to 3 0 R (same byte length!) leaving 6 0 R orphaned.
            string s = MiniPdfWriter.Latin1.GetString(clean);
            Assert.Contains("/Im0 6 0 R", s);
            string bad = s.Replace("/Im0 6 0 R", "/Im0 3 0 R");
            Assert.NotEmpty(OutputVerifier.VerifyStructure(MiniPdfWriter.Latin1.GetBytes(bad), 2));
        }

        [Fact]
        public void VerifierRejectsMediaBoxAndContentTransformMismatch()
        {
            var onePage = TestPdfFactory.Build(new[] { new TestPdfFactory.PageSpec { MediaBox = new double[] { 0, 0, 595, 842 } } }, false);
            byte[] clean = ExportBytes(new List<RedactionItem>(), RedactionStyle.Black, new FinalExportOptions { TryLossless = true }, onePage.Bytes);
            Assert.Empty(OutputVerifier.VerifyStructure(clean, 1));

            string s = MiniPdfWriter.Latin1.GetString(clean);
            string bad = s.Replace("q 595 0 0 842 0 0 cm /Im0 Do Q", "q 594 0 0 842 0 0 cm /Im0 Do Q");
            Assert.NotEmpty(OutputVerifier.VerifyStructure(MiniPdfWriter.Latin1.GetBytes(bad), 1));
        }

        [Fact]
        public void VerifierRejectsInvalidXrefHeadAndNonZeroGenerationAndHandlesHugeNumbers()
        {
            var onePage = TestPdfFactory.Build(new[] { new TestPdfFactory.PageSpec() }, false);
            byte[] clean = ExportBytes(new List<RedactionItem>(), RedactionStyle.Black, new FinalExportOptions { TryLossless = true }, onePage.Bytes);

            string s = MiniPdfWriter.Latin1.GetString(clean);
            string badFree = s.Replace("0000000000 65535 f \n", "0000000001 65535 f \n");
            Assert.NotEmpty(OutputVerifier.VerifyStructure(MiniPdfWriter.Latin1.GetBytes(badFree), 1));

            string badGen = Regex.Replace(s, @"(\d{10}) 00000 n \n", "$1 00001 n \n", RegexOptions.None);
            Assert.NotEmpty(OutputVerifier.VerifyStructure(MiniPdfWriter.Latin1.GetBytes(badGen), 1));

            // Huge startxref number must return a failure, never throw OverflowException.
            byte[] huge = Encoding.ASCII.GetBytes("%PDF-1.7\nstartxref\n99999999999999999999999999999999\n%%EOF\n");
            Assert.NotEmpty(OutputVerifier.VerifyStructure(huge, 1));
        }

        [Fact]
        public void VerifierDetectsUnburnedMiddleOfLongTwoPointStroke()
        {
            // A white page with two black rects ONLY at the stroke's endpoints (50,200) and (500,200),
            // leaving the entire middle segment unburned. The verifier must catch the unburned middle!
            var onePage = TestPdfFactory.Build(new[] { new TestPdfFactory.PageSpec { NoMarkers = true } }, false);
            var endpointRects = new List<RedactionItem>
            {
                new RedactionItem(Guid.NewGuid(), 0, new Shape[] { new RectShape(40, 190, 20, 20), new RectShape(490, 190, 20, 20) }, null),
            };
            byte[] burnedOnlyEnds = ExportBytes(endpointRects, RedactionStyle.Black, new FinalExportOptions { TryLossless = true }, onePage.Bytes);
            var longStroke = new List<RedactionItem>
            {
                new RedactionItem(Guid.NewGuid(), 0, new Shape[] { new StrokeShape(new[] { new Point2(50, 200), new Point2(500, 200) }, 12) }, null),
            };
            var fails = Pdf.Run(() => OutputVerifier.VerifyWithPdfium(burnedOnlyEnds, new[] { new PageInfo(595, 842, 0) }, longStroke, RedactionStyle.Black));
            Assert.NotEmpty(fails);
        }

        [Theory]
        [InlineData(150)]
        [InlineData(200)]
        [InlineData(300)]
        public void WhiteWithBorderThinStrokesAndSmallRectsPassVerification(double dpi)
        {
            // Regression for M18 0.5mm..4mm freehand strokes + 3pt..10pt rects in WhiteWithBorder mode.
            var onePage = TestPdfFactory.Build(new[] { new TestPdfFactory.PageSpec { TextLines = 15 } }, false);
            var shapes = new List<Shape>
            {
                ShapeOps.FinishStroke(new[] { new Point2(60, 100), new Point2(200, 100) }, ShapeOps.MmToPt(0.5)),
                new StrokeShape(new[] { new Point2(60, 130), new Point2(200, 130) }, ShapeOps.MmToPt(0.5)),
                ShapeOps.FinishStroke(new[] { new Point2(60, 160), new Point2(200, 160) }, ShapeOps.MmToPt(0.7)),
                ShapeOps.FinishStroke(new[] { new Point2(60, 190), new Point2(200, 190) }, ShapeOps.MmToPt(1.0)),
                ShapeOps.FinishStroke(new[] { new Point2(60, 220), new Point2(200, 220) }, ShapeOps.MmToPt(2.0)),
                ShapeOps.FinishStroke(new[] { new Point2(60, 260), new Point2(200, 260) }, ShapeOps.MmToPt(4.0)),
                new RectShape(60, 300, 3.0, 3.0),
                new RectShape(80, 300, 50.0, 3.5),
                new RectShape(60, 330, 120.0, 18.0),
            };
            var items = new List<RedactionItem> { new RedactionItem(Guid.NewGuid(), 0, shapes, null) };
            var pages = new[] { new PageInfo(595, 842, 0) };

            byte[] fin = ExportBytes(items, RedactionStyle.WhiteWithBorder, new FinalExportOptions { Dpi = dpi, TryLossless = false }, onePage.Bytes);
            Assert.Empty(OutputVerifier.VerifyStructure(fin, 1));
            Assert.Empty(Pdf.Run(() => OutputVerifier.VerifyWithPdfium(fin, pages, items, RedactionStyle.WhiteWithBorder)));
        }

        [Fact]
        public void BurnerRejectsInvalidGeometryAndHandlesHugeOutOfBoundsRectWithoutOverflow()
        {
            using var buf = new NativeBuffer();
            const int w = 64, h = 64;
            buf.Ensure(w * h * 4);

            Assert.Throws<ArgumentException>(() => Burner.Burn(buf.Ptr, w, h, 1, 1, new Shape[] { new RectShape(double.NaN, 0, 10, 10) }, RedactionStyle.Black));
            Assert.Throws<ArgumentException>(() => Burner.Burn(buf.Ptr, w, h, 1, 1, new Shape[] { new RectShape(0, 0, -5, 10) }, RedactionStyle.Black));
            Assert.Throws<ArgumentException>(() => Burner.Burn(buf.Ptr, w, h, 1, 1, new Shape[] { new StrokeShape(Array.Empty<Point2>(), 5) }, RedactionStyle.Black));
            Assert.Throws<ArgumentException>(() => Burner.Burn(buf.Ptr, w, h, 1, 1, new Shape[] { new StrokeShape(new[] { new Point2(10, 10) }, 0) }, RedactionStyle.Black));
            Assert.Throws<ArgumentException>(() => Burner.Burn(buf.Ptr, w, h, 1, 1, new Shape[] { new StrokeShape(new[] { new Point2(double.PositiveInfinity, 10) }, 5) }, RedactionStyle.Black));

            // Huge coordinates exceeding int.MaxValue must clamp safely and burn the whole buffer.
            unsafe
            {
                uint* p = (uint*)buf.Ptr;
                for (int i = 0; i < w * h; i++) p[i] = Burner.White;
                long unburned = Burner.Burn(buf.Ptr, w, h, 1, 1, new Shape[] { new RectShape(-1e15, -1e15, 2e15, 2e15) }, RedactionStyle.Black);
                Assert.Equal(0, unburned);
                for (int i = 0; i < w * h; i++) Assert.Equal(Burner.Black, p[i]);
            }
        }

        [Fact]
        public void ProjectJsonRejectsMalformedGeometry()
        {
            string baseJson = "{\"app\":\"kuronuri\",\"schema\":2,\"appVersion\":\"1.0.0\",\"original\":{\"sha256\":\"aa\",\"length\":1,\"fileName\":\"a.pdf\"},\"pages\":[{\"w\":595,\"h\":842,\"rot\":0}],\"style\":\"black\",\"items\":[{\"id\":\"73c1cf7a-ce1c-4888-bde7-35499e9fc79a\",\"page\":0,\"reason\":null,\"shapes\":[SHAPE]}]}";

            Assert.Throws<InvalidDataException>(() => ProjectJson.Deserialize(Encoding.UTF8.GetBytes(baseJson.Replace("SHAPE", "{\"t\":\"rect\",\"x\":0,\"y\":0,\"w\":-10,\"h\":10}"))));
            Assert.Throws<InvalidDataException>(() => ProjectJson.Deserialize(Encoding.UTF8.GetBytes(baseJson.Replace("SHAPE", "{\"t\":\"stroke\",\"sw\":0,\"pts\":[10,10]}"))));
            Assert.Throws<InvalidDataException>(() => ProjectJson.Deserialize(Encoding.UTF8.GetBytes(baseJson.Replace("SHAPE", "{\"t\":\"stroke\",\"sw\":-2,\"pts\":[10,10]}"))));
            Assert.Throws<InvalidDataException>(() => ProjectJson.Deserialize(Encoding.UTF8.GetBytes(baseJson.Replace("SHAPE", "{\"t\":\"stroke\",\"sw\":5,\"pts\":[]}"))));
            Assert.Throws<InvalidDataException>(() => ProjectJson.Deserialize(Encoding.UTF8.GetBytes(baseJson.Replace("SHAPE", "{\"t\":\"rect\",\"x\":0,\"y\":0,\"w\":10,\"h\":10}").Replace("\"w\":595", "\"w\":0"))));
        }

        [Fact]
        public void SavePathGuardProtectsOriginalByContentHashAndExclusiveLockAndRejectsInvalidPaths()
        {
            string dir = TestDir.Make("guard-adv");
            string origCopy = Path.Combine(dir, "renamed_original.pdf");
            File.WriteAllBytes(origCopy, D.Td.Bytes);
            var sig = new FileSignature(D.Td.Bytes.LongLength, ReviewFile.Sha256Hex(D.Td.Bytes));

            // Even with NO forbidden paths (simulating a session opened from a review PDF), overwriting a copy of the original is refused.
            Assert.False(SavePathGuard.IsAllowed(origCopy, Array.Empty<string>(), sig));
            Assert.False(SavePathGuard.IsAllowed(Path.Combine(dir, "other.pdf"), new[] { Path.Combine(dir, "other.pdf.part") }));

            // Invalid / empty paths are cleanly rejected without throwing.
            Assert.False(SavePathGuard.IsAllowed("", Array.Empty<string>(), sig));
            Assert.False(SavePathGuard.IsAllowed("   ", Array.Empty<string>(), sig));
            Assert.False(SavePathGuard.IsAllowed("bad|path?.pdf", Array.Empty<string>(), sig));

            // Exclusive lock (FileShare.None) on a file must still be detected by SameFile.
            string locked = Path.Combine(dir, "locked.pdf");
            File.WriteAllBytes(locked, D.Td.Bytes);
            using (var exclusive = new FileStream(locked, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                Assert.True(SavePathGuard.SameFile(locked, Path.Combine(dir, "sub", "..", "locked.pdf")));
            }

            // End-to-end: ReviewFile.Save refuses overwriting origCopy even when forbiddenPaths is empty.
            var project = new RedactionProject(new OriginalInfo(sig.Sha256, sig.Length, "orig.pdf"), D.Pages, D.Items, RedactionStyle.Black);
            Assert.Throws<ForbiddenDestinationException>(() => Pdf.Run(() => ReviewFile.Save(D.Td.Bytes, project, "1.0.0", origCopy, Array.Empty<string>())));
            Assert.Equal(D.Td.Bytes, File.ReadAllBytes(origCopy));
        }

        // ---- helpers for crafting tampered PDFs

        private static byte[] InjectAfterSoi(byte[] jpeg, byte[] segment)
        {
            byte[] res = new byte[jpeg.Length + segment.Length];
            res[0] = jpeg[0]; res[1] = jpeg[1];
            Buffer.BlockCopy(segment, 0, res, 2, segment.Length);
            Buffer.BlockCopy(jpeg, 2, res, 2 + segment.Length, jpeg.Length - 2);
            return res;
        }

        private static byte[] ExtractFirstStream(byte[] pdf)
        {
            string s = MiniPdfWriter.Latin1.GetString(pdf);
            int lenIdx = s.IndexOf("/Length ", StringComparison.Ordinal);
            Assert.True(lenIdx > 0);
            int lenEnd = s.IndexOf(" >>", lenIdx, StringComparison.Ordinal);
            int len = int.Parse(s.Substring(lenIdx + 8, lenEnd - (lenIdx + 8)));
            int start = s.IndexOf("stream\n", lenEnd, StringComparison.Ordinal) + 7;
            byte[] data = new byte[len];
            Buffer.BlockCopy(pdf, start, data, 0, len);
            return data;
        }

        private static (int W, int H, string ColorSpace) ExtractFirstImageMeta(byte[] pdf)
        {
            string s = MiniPdfWriter.Latin1.GetString(pdf);
            var m = Regex.Match(s, @"/Width (\d+) /Height (\d+) /ColorSpace (/Device(?:RGB|Gray))");
            Assert.True(m.Success);
            return (int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value), m.Groups[3].Value);
        }

        private static byte[] BuildOnePageRawPdf(string colorSpace, string filter, int w, int h, byte[] imgData)
        {
            using var ms = new MemoryStream();
            var pw = new MiniPdfWriter(ms);
            int catalog = pw.Reserve(), pages = pw.Reserve();
            int img = pw.Reserve(), cont = pw.Reserve(), pg = pw.Reserve();
            pw.WriteStream(img, "/Type /XObject /Subtype /Image /Width " + w + " /Height " + h + " /ColorSpace " + colorSpace + " /BitsPerComponent 8 /Filter " + filter, imgData);
            pw.WriteStream(cont, "", MiniPdfWriter.Latin1.GetBytes("q 595 0 0 842 0 0 cm /Im0 Do Q"));
            pw.WriteObject(pg, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Resources << /XObject << /Im0 " + img + " 0 R >> >> /Contents " + cont + " 0 R >>");
            pw.WriteObject(pages, "<< /Type /Pages /Count 1 /Kids [" + pg + " 0 R] >>");
            pw.WriteObject(catalog, "<< /Type /Catalog /Pages 2 0 R >>");
            pw.Finish(catalog);
            return ms.ToArray();
        }
    }
}
