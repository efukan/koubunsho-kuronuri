using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Kuronuri.Core.Export;
using Kuronuri.Core.Model;
using Kuronuri.Core.Pdfium;
using Kuronuri.Core.Rendering;
using Kuronuri.Core.Text;
using Xunit;

namespace Kuronuri.Core.Tests
{
    /// <summary>Annotations and form fields are drawn but not searchable; the app has to say where they are (ARCHITECTURE §11.5).</summary>
    public class AnnotationScanTests
    {
        public const string AnnotWord = "ANNOT-NAME", FormWord = "FORM-VALUE", BodyWord = "BODY-TEXT";

        /// <summary>
        /// Page 0: body text only. 1: FreeText with a red appearance and text. 2: text field (Widget) with a value and a red appearance.
        /// 3: link only. 4: hidden FreeText. 5: pop-up only. 6: stamp and a text field.
        /// Every annotation sits in [100 600 300 640] (display y 202..242).
        /// </summary>
        public static byte[] Build()
        {
            var ms = new MemoryStream();
            var w = new MiniPdfWriter(ms);
            int catalog = w.Reserve(), pagesObj = w.Reserve(), font = w.Reserve();
            w.WriteObject(font, "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>");
            var kids = new StringBuilder();
            var fields = new List<int>();
            const string Rect = "/Rect [100 600 300 640]";

            int Appearance(string word)
            {
                int ap = w.Reserve();
                w.WriteStream(ap, "/Type /XObject /Subtype /Form /BBox [0 0 200 40] /Resources << /Font << /F1 " + font + " 0 R >> >>",
                    MiniPdfWriter.Latin1.GetBytes("1 0 0 rg 0 0 200 40 re f 0 g BT /F1 12 Tf 4 6 Td (" + word + ") Tj ET"));
                return ap;
            }
            int Annot(string body)
            {
                int a = w.Reserve();
                w.WriteObject(a, "<< /Type /Annot " + Rect + " " + body + " >>");
                return a;
            }
            int Field(string word)
            {
                int a = Annot("/Subtype /Widget /FT /Tx /T (name) /V (" + word + ") /F 4 /AP << /N " + Appearance(word) + " 0 R >>");
                fields.Add(a);
                return a;
            }

            var pageAnnots = new List<int[]>
            {
                new int[0],
                new[] { Annot("/Subtype /FreeText /DA (/F1 12 Tf 0 g) /F 4 /Contents (" + AnnotWord + ") /AP << /N " + Appearance(AnnotWord) + " 0 R >>") },
                new[] { Field(FormWord) },
                new[] { Annot("/Subtype /Link /Border [0 0 0] /A << /S /URI /URI (http://example.invalid/) >>") },
                new[] { Annot("/Subtype /FreeText /DA (/F1 12 Tf 0 g) /F 2 /Contents (" + AnnotWord + ") /AP << /N " + Appearance(AnnotWord) + " 0 R >>") },
                new[] { Annot("/Subtype /Popup") },
                new[] { Annot("/Subtype /Stamp /Name /Approved /F 4 /AP << /N " + Appearance(AnnotWord) + " 0 R >>"), Field(FormWord) },
            };
            foreach (var annots in pageAnnots)
            {
                int cont = w.Reserve(), pg = w.Reserve();
                w.WriteStream(cont, "", MiniPdfWriter.Latin1.GetBytes("BT /F1 12 Tf 72 770 Td (" + BodyWord + ") Tj ET"));
                string list = annots.Length == 0 ? "" : " /Annots [" + string.Join(" ", annots.Select(a => a + " 0 R")) + "]";
                w.WriteObject(pg, "<< /Type /Page /Parent " + pagesObj + " 0 R /MediaBox [0 0 595 842] /Resources << /Font << /F1 " + font + " 0 R >> >> /Contents " + cont + " 0 R" + list + " >>");
                kids.Append(kids.Length == 0 ? "" : " ").Append(pg).Append(" 0 R");
            }
            w.WriteObject(pagesObj, "<< /Type /Pages /Count " + pageAnnots.Count + " /Kids [" + kids + "] >>");
            w.WriteObject(catalog, "<< /Type /Catalog /Pages " + pagesObj + " 0 R /AcroForm << /Fields [" + string.Join(" ", fields.Select(f => f + " 0 R")) + "] >> >>");
            w.Finish(catalog);
            return ms.ToArray();
        }

        private static readonly Lazy<byte[]> Pdf1 = new Lazy<byte[]>(Build);

        [Fact]
        public void ClassifiesEachPage()
        {
            var kinds = Pdf.Run(() =>
            {
                using var doc = PdfDoc.FromBytes(Pdf1.Value);
                return Enumerable.Range(0, doc.PageCount).Select(i => Util.WithPage(doc, i, AnnotationScan.Scan)).ToArray();
            });
            Assert.Equal(new[]
            {
                PageAnnotKinds.None, PageAnnotKinds.Markup, PageAnnotKinds.FormField, PageAnnotKinds.None,
                PageAnnotKinds.None, PageAnnotKinds.None, PageAnnotKinds.Markup | PageAnnotKinds.FormField,
            }, kinds);
        }

        private static (bool Red, int Found, int Body) Probe(int page, string word, bool withForm = true) => Pdf.Run(() =>
        {
            using var doc = PdfDoc.FromBytes(Pdf1.Value);
            bool isRed;
            using (var p = doc.LoadPage(page))
            using (var r = Raster.Render(p.Handle, 72, 0, withForm ? doc.Form : IntPtr.Zero))
                isRed = Util.Near(r, 290, 210, 255, 0, 0, 40, out _);
            var text = PageText.Read(doc, page);
            return (isRed, TextSearch.Find(text, word, new TextSearchOptions()).Count, TextSearch.Find(text, BodyWord, new TextSearchOptions()).Count);
        });

        /// <summary>The gap itself: annotations and form fields are rendered (screen, output, print), but the text search never sees them.</summary>
        [Theory]
        [InlineData(1, AnnotWord)]
        [InlineData(2, FormWord)]
        public void AnnotationAndFormTextAreDrawnButNotSearchable(int page, string word)
        {
            var (red, found, body) = Probe(page, word);
            Assert.True(red, "the appearance should be drawn");
            Assert.Equal(0, found);
            Assert.Equal(1, body);
        }

        /// <summary>Why the form handle is needed: FPDF_ANNOT alone skips widgets.</summary>
        [Fact]
        public void FormFieldNeedsTheFormHandle()
        {
            Assert.False(Probe(2, FormWord, withForm: false).Red);
            Assert.NotEqual(IntPtr.Zero, Pdf.Run(() => { using var doc = PdfDoc.FromBytes(Pdf1.Value); return doc.Form; }));
            Assert.Equal(IntPtr.Zero, Pdf.Run(() => { using var doc = PdfDoc.FromBytes(StandardData.Instance.Td.Bytes); return doc.Form; }));
        }

        [Fact]
        public void HiddenAnnotationIsNotDrawn() => Assert.False(Probe(4, AnnotWord).Red);

        /// <summary>The screen draws tiles; a form field must land on the same pixels as in a full rendering, at every user rotation.</summary>
        [Fact]
        public unsafe void FormFieldRegionRenderEqualsCropOfFullRender()
        {
            Pdf.Run(() =>
            {
                using var doc = PdfDoc.FromBytes(Pdf1.Value);
                using var page = doc.LoadPage(6);
                for (int rot = 0; rot < 4; rot++)
                {
                    using var full = Raster.Render(page.Handle, 100, rot, doc.Form);
                    // A region that starts in the middle of the field, so a misplaced field shows as differing pixels.
                    int minX = int.MaxValue, minY = int.MaxValue, maxX = -1, maxY = -1;
                    for (int y = 0; y < full.H; y++)
                        for (int x = 0; x < full.W; x++)
                            if ((full.Pixel(x, y) & 0xFFFFFF) == 0xFF0000) { minX = Math.Min(minX, x); maxX = Math.Max(maxX, x); minY = Math.Min(minY, y); maxY = Math.Max(maxY, y); }
                    Assert.True(maxX >= 0, "rotation " + rot + ": the field should be drawn");
                    int rx = (minX + maxX) / 2, ry = (minY + maxY) / 2, rw = Math.Min(full.W - rx, full.W / 2), rh = Math.Min(full.H - ry, full.H / 2);
                    using var buf = new NativeBuffer();
                    buf.Ensure((long)rw * rh * 4);
                    PageRenderer.RenderRegion(page.Handle, buf.Ptr, full.W, full.H, rx, ry, rw, rh, rot, doc.Form);
                    uint* q = (uint*)buf.Ptr;
                    long diff = 0, red = 0;
                    for (int y = 0; y < rh; y++)
                        for (int x = 0; x < rw; x++)
                        {
                            uint a = full.Pixel(rx + x, ry + y), b = q[(long)y * rw + x];
                            if ((b & 0xFFFFFF) == 0xFF0000) red++;
                            for (int c = 0; c < 24; c += 8) if (Math.Abs((int)((a >> c) & 0xFF) - (int)((b >> c) & 0xFF)) > 8) { diff++; break; }
                        }
                    Assert.True(red > 200, "rotation " + rot + ": the field should be inside the region");
                    Assert.True(diff < rw * rh / 1000, "rotation " + rot + ": differing pixels " + diff);
                }
            });
        }

        /// <summary>The final output burns what the screen shows: the field is in the output, and a redaction over it removes it.</summary>
        [Fact]
        public void FinalOutputContainsTheFormFieldAndBurnsIt()
        {
            var cover = new RedactionItem(Guid.NewGuid(), 2, new Shape[] { new RectShape(95, 197, 210, 50) }, null);
            byte[] Export(IReadOnlyList<RedactionItem> items) => Pdf.Run(() =>
            {
                var ms = new MemoryStream();
                using var doc = PdfDoc.FromBytes(Pdf1.Value);
                FinalExporter.Export(doc, items, RedactionStyle.Black, ms, new FinalExportOptions { TryLossless = true });
                return ms.ToArray();
            });
            (int R, int G, int B) Sample(byte[] pdf) => Pdf.Run(() =>
            {
                using var doc = PdfDoc.FromBytes(pdf);
                using var p = doc.LoadPage(2);
                using var r = Raster.Render(p.Handle, 72);
                r.Rgb(290, 210, out int cr, out int cg, out int cb);
                return (cr, cg, cb);
            });
            var plain = Sample(Export(new RedactionItem[0]));
            Assert.True(plain.R > 200 && plain.G < 60 && plain.B < 60, "field missing from the output: " + plain);
            var burned = Sample(Export(new[] { cover }));
            Assert.True(burned.R < 30 && burned.G < 30 && burned.B < 30, "field not burned: " + burned);
        }

        [Fact]
        public void DescribesKindsAndDisplayedPages()
        {
            var k = new[] { PageAnnotKinds.None, PageAnnotKinds.Markup, PageAnnotKinds.None, PageAnnotKinds.Markup, PageAnnotKinds.Markup };
            Func<int, int> identity = b => b;
            Func<int, bool> none = b => false;
            Assert.Null(AnnotationScan.Describe(new PageAnnotKinds[3], identity, none));
            Assert.StartsWith("注釈（コメント・スタンプなど）が 2, 4, 5 ページにあります。", AnnotationScan.Describe(k, identity, none));

            // Reordered (view = reversed) and base page 3 excluded.
            Func<int, int> reversed = b => k.Length - 1 - b;
            Assert.Equal(new List<int> { 1, 4 }, AnnotationScan.Pages(k, reversed, b => b == 3));

            var f = new[] { PageAnnotKinds.FormField, PageAnnotKinds.Markup };
            Assert.StartsWith("注釈（コメント・スタンプなど）とフォームの入力欄が 1, 2 ページに", AnnotationScan.Describe(f, identity, none));
            Assert.Null(AnnotationScan.Describe(f, identity, b => true));
            // A kind found only on an excluded page is not named.
            Assert.StartsWith("フォームの入力欄が 1 ページに", AnnotationScan.Describe(f, identity, b => b == 1));
        }

        [Fact]
        public void StandardTestPdfNoteAnnotationCounts()
        {
            var d = StandardData.Instance;
            var kinds = Pdf.Run(() =>
            {
                using var doc = PdfDoc.FromBytes(d.Td.Bytes);
                return Enumerable.Range(0, doc.PageCount).Select(i => Util.WithPage(doc, i, AnnotationScan.Scan)).ToArray();
            });
            Assert.Equal(PageAnnotKinds.Markup, kinds[0]);
            Assert.All(kinds.Skip(1), x => Assert.Equal(PageAnnotKinds.None, x));
        }
    }
}
