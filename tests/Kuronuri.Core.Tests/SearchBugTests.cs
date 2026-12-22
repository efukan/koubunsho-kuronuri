using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Kuronuri.Core.Export;
using Kuronuri.Core.Model;
using Kuronuri.Core.Pdfium;
using Kuronuri.Core.Text;
using Xunit;

namespace Kuronuri.Core.Tests
{
    /// <summary>Search defects found on 2026-12-20 (TASKS.md M25): each test fails on the code before the fix.</summary>
    public class SearchBugTests
    {
        /// <summary>A one-line page: character i has the box x = 100 + 10i .. 110 + 10i, y = 100 .. 112.</summary>
        private static PageText Line(params string[] chars) =>
            PageText.Create(0, 1000, 842, chars, Enumerable.Range(0, chars.Length).Select(i => new BoxD(100 + 10 * i, 100, 110 + 10 * i, 112)).ToArray());

        private static PageText Line(string text) => Line(text.Select(c => c.ToString()).ToArray());

        private static string Preset(string name) => TextSearch.Presets.First(p => p.Name == name).Pattern;

        private static List<string> Matches(string text, string preset, bool ignoreWhitespace = true)
        {
            var t = Line(text);
            var o = new TextSearchOptions { Regex = true, IgnoreWhitespace = ignoreWhitespace };
            return TextSearch.Find(t, Preset(preset), o).Select(h => t.Slice(h.First, h.Last)).ToList();
        }

        [Theory]
        [InlineData("電話(0742)12-3456まで", "(0742)12-3456")]
        [InlineData("電話（0744）33-1234まで", "（0744）33-1234")]
        [InlineData("電話(03)1234-5678まで", "(03)1234-5678")]
        [InlineData("電話（０７４２）１２－３４５６", "（０７４２）１２－３４５６")]
        [InlineData("電話 (0742) 12-3456", "(0742) 12-3456")]
        [InlineData("03-1234-5678", "03-1234-5678")]
        [InlineData("090-1234-5678", "090-1234-5678")]
        [InlineData("0120-123-456", "0120-123-456")]
        [InlineData("03(1234)5678", "03(1234)5678")]
        [InlineData("0742(12)3456", "0742(12)3456")]
        public void PhonePresetFindsBracketedAreaCodes(string text, string expected) =>
            Assert.Equal(new[] { expected }, Matches(text, "電話番号"));

        [Theory]
        [InlineData("1234-5678")]
        [InlineData("(100)12345")]
        public void PhonePresetStillSkipsOtherNumbers(string text) => Assert.Empty(Matches(text, "電話番号"));

        [Theory]
        [InlineData("ﾔﾏﾀﾞ", "ヤマダ")]          // half-width voiced mark is a character of its own
        [InlineData("ﾔﾏﾀﾞ", "ﾔﾏﾀﾞ")]
        [InlineData("ﾊﾟｰｸ", "パーク")]
        [InlineData("ｳﾞｨﾗ", "ヴィラ")]
        [InlineData("カ\u3099ス", "ガス")]        // decomposed text (PDFs made on a Mac)
        [InlineData("ハ\u309Aン", "パン")]
        public void VoicedMarksMatchTheComposedKana(string page, string query)
        {
            var t = Line(page);
            var hit = Assert.Single(TextSearch.Find(t, query, new TextSearchOptions()));
            Assert.Equal((0, page.Length - 1), (hit.First, hit.Last));
            var rect = Assert.Single(hit.Rects);
            Assert.True(rect.X <= 100 && rect.X + rect.W >= 100 + 10 * page.Length);   // the mark is covered too
        }

        [Fact]
        public void AHitThatEndsWithAVoicedMarkIncludesTheMark()
        {
            var t = Line("ﾔﾏﾀﾞ様");
            var hit = Assert.Single(TextSearch.Find(t, "ヤマダ", new TextSearchOptions()));
            Assert.Equal(3, hit.Last);   // not 2: the ﾞ would stay outside the rectangle
            Assert.Contains("ﾔﾏﾀﾞ", hit.Preview);
            var rx = Assert.Single(TextSearch.Find(t, "マダ", new TextSearchOptions { Regex = true }));
            Assert.Equal(3, rx.Last);
        }

        [Fact]
        public void VoicedMarksKeepKanaDistinct()
        {
            Assert.Empty(TextSearch.Find(Line("ﾔﾏﾀﾞ"), "やまだ", new TextSearchOptions()));   // hiragana is not folded
            Assert.Empty(TextSearch.Find(Line("ﾔﾏﾀﾞ"), "ヤマタ", new TextSearchOptions()));   // as with full width ダ
        }

        /// <summary>Through PDFium: what the text API returns for half-width kana in a real page.</summary>
        [Fact]
        public void HalfWidthKanaInAPdfIsFoundAndCovered()
        {
            var t = ReadPdf(JapanesePdf("ﾔﾏﾀﾞﾀﾛｳ"));
            var hit = Assert.Single(TextSearch.Find(t, "ヤマダ", new TextSearchOptions()));
            var mark = t.Boxes[hit.Last];
            Assert.Equal("ﾞ", t.Chars[hit.Last]);
            Assert.False(hit.Incomplete);   // ordinary text has a box for every character
            Assert.Contains(hit.Rects, r => r.X <= mark.L && r.X + r.W >= mark.R);
        }

        private static PageText ReadPdf(byte[] pdf) => Pdf.Run(() =>
        {
            using var doc = PdfDoc.FromBytes(pdf);
            return PageText.Read(doc, 0);
        });

        /// <summary>One A4 page with one line in a non-embedded Japanese font (codes are UCS-2).</summary>
        private static byte[] JapanesePdf(string line, string beforeText = "")
        {
            var ms = new MemoryStream();
            var w = new MiniPdfWriter(ms);
            int catalog = w.Reserve(), pages = w.Reserve(), cont = w.Reserve(), pg = w.Reserve(), font = w.Reserve(), cid = w.Reserve(), fd = w.Reserve();
            string hex = string.Concat(line.Select(c => ((int)c).ToString("X4")));
            w.WriteStream(cont, "", MiniPdfWriter.Latin1.GetBytes("BT " + beforeText + " /F1 20 Tf 72 700 Td <" + hex + "> Tj ET"));
            w.WriteObject(fd, "<< /Type /FontDescriptor /FontName /MS-Mincho /Flags 4 /FontBBox [0 -137 1000 859] /ItalicAngle 0 /Ascent 859 /Descent -137 /CapHeight 700 /StemV 80 >>");
            w.WriteObject(cid, "<< /Type /Font /Subtype /CIDFontType0 /BaseFont /MS-Mincho /CIDSystemInfo << /Registry (Adobe) /Ordering (Japan1) /Supplement 2 >> /FontDescriptor " + fd + " 0 R /DW 1000 /W [327 389 500] >>");
            w.WriteObject(font, "<< /Type /Font /Subtype /Type0 /BaseFont /MS-Mincho /Encoding /UniJIS-UCS2-H /DescendantFonts [" + cid + " 0 R] >>");
            w.WriteObject(pg, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Resources << /Font << /F1 " + font + " 0 R >> >> /Contents " + cont + " 0 R >>");
            w.WriteObject(pages, "<< /Type /Pages /Count 1 /Kids [" + pg + " 0 R] >>");
            w.WriteObject(catalog, "<< /Type /Catalog /Pages 2 0 R >>");
            w.Finish(catalog);
            return ms.ToArray();
        }

        /// <summary>Like <see cref="Line(string)"/>, but the characters at <paramref name="boxless"/> have no box.</summary>
        private static PageText LineWithout(string text, params int[] boxless)
        {
            var full = Line(text);
            var boxes = full.Boxes.Select((b, i) => boxless.Contains(i) ? default : b).ToArray();
            return PageText.Create(0, 1000, 842, full.Chars.ToArray(), boxes);
        }

        [Fact]
        public void AHitWithNoBoxAtAllIsReportedInsteadOfDropped()
        {
            var t = LineWithout("山田太郎", 0, 1, 2, 3);
            var unlocated = new List<TextHit>();
            var terms = new[] { "山田", "佐藤" };
            var hits = TextSearch.FindAll(t, terms, new TextSearchOptions(), unlocated);
            Assert.Empty(hits);
            Assert.Equal(0, Assert.Single(unlocated).Page);
            Assert.Equal(new[] { 1 }, SearchNotes.MissingTerms(terms.Length, hits, unlocated));   // 山田 was found
            Assert.Contains("1 件", SearchNotes.Unlocated(new[] { 1 }));
        }

        [Theory]
        [InlineData(0)]
        [InlineData(3)]
        public void AHitWithACharacterThatHasNoBoxIsNeverReportedCovered(int boxless)
        {
            var t = LineWithout("山田太郎", boxless);
            var hit = Assert.Single(TextSearch.Find(t, "山田太郎", new TextSearchOptions()));
            Assert.True(hit.Incomplete);
            Assert.False(TextSearch.IsCovered(hit, new[] { TextSearch.ToItem(hit, null) }));
        }

        [Fact]
        public void SpacesAndMarksWithoutBoxesDoNotMakeAHitIncomplete()
        {
            // A generated space and a combining mark of zero width have no box of their own.
            var t = LineWithout("カ\u3099 ス", 1, 2);
            var hit = Assert.Single(TextSearch.Find(t, "ガス", new TextSearchOptions()));
            Assert.False(hit.Incomplete);
            Assert.True(TextSearch.IsCovered(hit, new[] { TextSearch.ToItem(hit, null) }));
        }

        private static RedactionItem Cover(double x, double w, double y = 99, double h = 14) =>
            new RedactionItem(Guid.NewGuid(), 0, new Shape[] { new RectShape(x, y, w, h) }, null);

        [Theory]
        [InlineData(130, 140)]   // the whole 4th of 10 characters
        [InlineData(134, 136)]   // a 2pt strip in the middle of it
        [InlineData(199, 200)]   // the right edge of the last character
        public void AHitWithAnUncoveredGapIsNotReportedCovered(double gapLeft, double gapRight)
        {
            var hit = Assert.Single(TextSearch.Find(Line("abcdefghij"), "abcdefghij", new TextSearchOptions()));
            var items = new[] { Cover(90, gapLeft - 90), Cover(gapRight, 210 - gapRight) };
            Assert.False(TextSearch.IsCovered(hit, items));
        }

        [Fact]
        public void RectanglesThatTogetherCoverTheTextAreReportedCovered()
        {
            var hit = Assert.Single(TextSearch.Find(Line("abcdefghij"), "abcdefghij", new TextSearchOptions()));
            Assert.True(TextSearch.IsCovered(hit, new[] { Cover(90, 45), Cover(135, 75) }));
            Assert.True(TextSearch.IsCovered(hit, new[] { Cover(100, 100, 100, 12) }));   // drawn exactly along the text
            Assert.False(TextSearch.IsCovered(hit, new[] { Cover(100, 100, 103, 9) }));    // the tops of the characters show
        }

        [Fact]
        public void AWideFreehandStrokeOverTheTextIsReportedCovered()
        {
            var hit = Assert.Single(TextSearch.Find(Line("abc"), "abc", new TextSearchOptions()));
            var stroke = new RedactionItem(Guid.NewGuid(), 0,
                new Shape[] { new StrokeShape(new[] { new Point2(95, 106), new Point2(135, 106) }, 16) }, null);
            Assert.True(TextSearch.IsCovered(hit, new[] { stroke }));
        }

        private static bool[] HasInvisible(byte[] pdf) => Pdf.Run(() =>
        {
            using var doc = PdfDoc.FromBytes(pdf);
            using var page = doc.LoadPage(0);
            return new[] { InvisibleText.PageHas(page.Handle) };
        });

        [Fact]
        public void PagesWithUnpaintedTextAreFoundAndPaintedWithAWiderMargin()
        {
            byte[] plain = JapanesePdf("山田太郎"), scanned = JapanesePdf("山田太郎", "3 Tr");
            Assert.False(HasInvisible(plain)[0]);
            Assert.True(HasInvisible(scanned)[0]);
            // A page number painted on a scanned page does not hide the OCR text.
            Assert.True(HasInvisible(JapanesePdf("山田太郎", "BT /F1 9 Tf 300 20 Td <0031> Tj ET BT 3 Tr"))[0]);

            // Some OCR tools put the text inside a form.
            Assert.True(HasInvisible(FormPdf("3 Tr"))[0]);
            Assert.False(HasInvisible(FormPdf("0 Tr"))[0]);

            var a = ReadPdf(plain);
            var b = ReadPdf(scanned);
            Assert.All(a.Invisible, Assert.False);
            Assert.All(b.Invisible, Assert.True);
            var ra = Assert.Single(Assert.Single(TextSearch.Find(a, "山田", new TextSearchOptions())).Rects);
            var hit = Assert.Single(TextSearch.Find(b, "山田", new TextSearchOptions()));
            var rb = Assert.Single(hit.Rects);
            double extra = TextRects.InvisiblePaddingPt - TextRects.PaddingPt;
            Assert.Equal(ra.W + 2 * extra, rb.W, 3);
            Assert.Equal(ra.H + 2 * extra, rb.H, 3);
            // A rectangle drawn just around the unpainted text leaves no room for the offset, so it is not "済".
            Assert.False(TextSearch.IsCovered(hit, new[] { new RedactionItem(Guid.NewGuid(), 0, new Shape[] { ra }, null) }));
            Assert.True(TextSearch.IsCovered(hit, new[] { TextSearch.ToItem(hit, null) }));
        }

        /// <summary>One page whose only content is a form XObject that shows text in the given render mode.</summary>
        private static byte[] FormPdf(string renderMode)
        {
            var ms = new MemoryStream();
            var w = new MiniPdfWriter(ms);
            int catalog = w.Reserve(), pages = w.Reserve(), cont = w.Reserve(), pg = w.Reserve(), font = w.Reserve(), form = w.Reserve();
            w.WriteObject(font, "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>");
            w.WriteStream(form, "/Type /XObject /Subtype /Form /BBox [0 0 595 842] /Resources << /Font << /F1 " + font + " 0 R >> >>",
                MiniPdfWriter.Latin1.GetBytes("BT " + renderMode + " /F1 20 Tf 72 700 Td (OCR text) Tj ET"));
            w.WriteStream(cont, "", MiniPdfWriter.Latin1.GetBytes("/Fm0 Do"));
            w.WriteObject(pg, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Resources << /XObject << /Fm0 " + form + " 0 R >> >> /Contents " + cont + " 0 R >>");
            w.WriteObject(pages, "<< /Type /Pages /Count 1 /Kids [" + pg + " 0 R] >>");
            w.WriteObject(catalog, "<< /Type /Catalog /Pages 2 0 R >>");
            w.Finish(catalog);
            return ms.ToArray();
        }

        [Fact]
        public void TheNoticeNamesTheDisplayedPagesWithUnpaintedText()
        {
            var pages = InvisibleText.Pages(new[] { true, false, true, true }, b => b, b => b == 3);
            Assert.Equal(new[] { 1, 3 }, pages);
            Assert.Contains("1, 3 ページ", InvisibleText.Describe(pages));
            Assert.Null(InvisibleText.Describe(new int[0]));
        }

        [Fact]
        public void PostalPresetTakesSevenDigitsOnlyAfterThePostalMark()
        {
            Assert.Equal(new[] { "6360300" }, Matches("〒6360300奈良県", "郵便番号"));
            Assert.Equal(new[] { "6360300" }, Matches("〒 6360300", "郵便番号", ignoreWhitespace: false));
            Assert.Equal(new[] { "636-0300" }, Matches("〒636-0300", "郵便番号"));
            Assert.Empty(Matches("番号6360300", "郵便番号"));
            Assert.Empty(Matches("〒63603001", "郵便番号"));
        }
    }
}
