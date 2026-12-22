using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Kuronuri.Core.Export;
using Kuronuri.Core.Model;
using Kuronuri.Core.Pdfium;
using Kuronuri.Core.Rendering;
using Kuronuri.Core.Text;
using Xunit;

namespace Kuronuri.Core.Tests
{
    /// <summary>Characters painted only in part (ARCHITECTURE §11.8).</summary>
    public class PartialPaintTests
    {
        // ------------------------------------------------------------------ real PDFs

        /// <summary>One A4 page with "HHHH" in 40pt Helvetica, shown with the given /Rotate.</summary>
        private static byte[] Build(int rotate, bool withText = true)
        {
            var ms = new MemoryStream();
            var w = new MiniPdfWriter(ms);
            int catalog = w.Reserve(), pages = w.Reserve(), cont = w.Reserve(), pg = w.Reserve(), font = w.Reserve();
            string content = withText ? "BT /F1 40 Tf 72 700 Td (HHHH) Tj ET" : "72 700 120 30 re f";
            w.WriteStream(cont, "", MiniPdfWriter.Latin1.GetBytes(content));
            w.WriteObject(font, "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>");
            w.WriteObject(pg, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Rotate " + rotate +
                              " /Resources << /Font << /F1 " + font + " 0 R >> >> /Contents " + cont + " 0 R >>");
            w.WriteObject(pages, "<< /Type /Pages /Count 1 /Kids [" + pg + " 0 R] >>");
            w.WriteObject(catalog, "<< /Type /Catalog /Pages 2 0 R >>");
            w.Finish(catalog);
            return ms.ToArray();
        }

        private static PageText Read(byte[] pdf) => Pdf.Run(() =>
        {
            using var doc = PdfDoc.FromBytes(pdf);
            return PageText.Read(doc, 0);
        });

        private static RedactionItem Item(int page, params Shape[] shapes) => new RedactionItem(Guid.NewGuid(), page, shapes, null);

        private static Shape Rect(BoxD b) => new RectShape(b.L, b.T, b.W, b.H);

        private static PartialPaintReport Check(PageText t, params RedactionItem[] items) =>
            PartialPaint.Check(items, PageLayout.Identity(1), _ => t);

        /// <summary>The part of the box between two fractions of its width, as the page is read (before /Rotate).</summary>
        private static BoxD Left(BoxD b, double fraction) => new BoxD(b.L, b.T, b.L + b.W * fraction, b.B);

        [Fact]
        public void GlyphBoxesAreTighterThanTheLooseOnes()
        {
            var t = Read(Build(0));
            Assert.Equal(4, t.Count);
            for (int i = 0; i < t.Count; i++)
            {
                var g = t.GlyphBoxes[i];
                var l = t.Boxes[i];
                Assert.True(PageText.HasBox(g));
                Assert.True(g.L >= l.L - 0.01 && g.R <= l.R + 0.01 && g.T >= l.T - 0.01 && g.B <= l.B + 0.01);
                Assert.True(g.H < l.H - 5);   // no ascender / descender room
            }
        }

        [Fact]
        public void FullyPaintedCharactersAreNotReported()
        {
            var t = Read(Build(0));
            var item = Item(0, t.GlyphBoxes.Select(g => Rect(g.Inflate(0.2))).ToArray());
            var r = Check(t, item);
            Assert.Empty(r.Spots);
            Assert.Equal(1, r.CheckedItems);
            Assert.Equal(0, r.UncheckedItems);
            Assert.Equal("見つかりません", r.Describe());
        }

        [Fact]
        public void HalfPaintedCharacterIsReported()
        {
            var t = Read(Build(0));
            var item = Item(0, Rect(Left(t.GlyphBoxes[1], 0.5)));
            var spot = Assert.Single(Check(t, item).Spots);
            Assert.Equal((1, 1), (spot.First, spot.Last));
            Assert.Equal(t.GlyphBoxes[1], spot.Box);
            Assert.Equal(new[] { item.Id }, spot.ItemIds);
        }

        [Theory]
        [InlineData(0.15, false)]   // one column of points: only grazed
        [InlineData(0.35, true)]    // two columns
        [InlineData(0.85, true)]    // one column left open
        [InlineData(0.95, false)]   // all points painted: the sliver left is narrower than a tenth
        public void GrazedAndAlmostFullCharactersFollowThePointCount(double fraction, bool reported)
        {
            var t = Read(Build(0));
            var r = Check(t, Item(0, Rect(Left(t.GlyphBoxes[0], fraction))));
            Assert.Equal(reported ? 1 : 0, r.Spots.Count);
        }

        [Theory]
        [InlineData(0.45, true)]   // a band through the middle: three of five rows
        [InlineData(0.1, false)]   // a thin pen line: one row, treated as grazed
        [InlineData(1.6, false)]   // wide enough to cover the characters
        public void FreehandStrokes(double widthPerGlyphHeight, bool reported)
        {
            var t = Read(Build(0));
            var first = t.GlyphBoxes[0];
            var last = t.GlyphBoxes[3];
            double y = (first.T + first.B) / 2;
            var stroke = new StrokeShape(new[] { new Point2(first.L - 20, y), new Point2(last.R + 20, y) }, first.H * widthPerGlyphHeight);
            var r = Check(t, Item(0, stroke));
            Assert.Equal(reported ? 1 : 0, r.Spots.Count);
            if (reported) Assert.Equal((0, 3), (r.Spots[0].First, r.Spots[0].Last));   // the run is one spot
        }

        [Theory]
        [InlineData(0)]
        [InlineData(90)]
        [InlineData(180)]
        [InlineData(270)]
        public void RotatedPages(int rotate)
        {
            byte[] pdf = Build(rotate);
            var t = Read(pdf);
            Assert.Equal(4, t.Count);

            // The glyph boxes are where the ink is drawn (they are in display coordinates).
            Pdf.Run(() =>
            {
                using var doc = PdfDoc.FromBytes(pdf);
                using var page = doc.LoadPage(0);
                using var raster = Raster.Render(page.Handle, 72);
                int dark = 0, outside = 0;
                for (int y = 0; y < raster.H; y++)
                    for (int x = 0; x < raster.W; x++)
                    {
                        if ((raster.Pixel(x, y) & 0xFF) > 100) continue;
                        dark++;
                        var p = new Point2((x + 0.5) / raster.Sx, (y + 0.5) / raster.Sy);
                        if (!t.GlyphBoxes.Any(g => g.Inflate(1.5).Contains(p))) outside++;
                    }
                Assert.True(dark > 100);
                Assert.Equal(0, outside);
            });

            var union = new BoxD(t.GlyphBoxes.Min(b => b.L), t.GlyphBoxes.Min(b => b.T), t.GlyphBoxes.Max(b => b.R), t.GlyphBoxes.Max(b => b.B));
            Assert.Empty(Check(t, Item(0, Rect(union.Inflate(0.2)))).Spots);

            // Half of the line, cut along the text: the top of the letters as they are read stays visible.
            BoxD half = rotate switch
            {
                90 => new BoxD(union.L, union.T, union.L + union.W / 2, union.B),
                180 => new BoxD(union.L, union.T, union.R, union.T + union.H / 2),
                270 => new BoxD(union.L + union.W / 2, union.T, union.R, union.B),
                _ => new BoxD(union.L, union.T + union.H / 2, union.R, union.B),
            };
            var spot = Assert.Single(Check(t, Item(0, Rect(half))).Spots);
            Assert.Equal((0, 3), (spot.First, spot.Last));
        }

        [Fact]
        public void PageWithoutTextIsCountedAsNotChecked()
        {
            var t = Read(Build(0, withText: false));
            var r = Check(t, Item(0, new RectShape(70, 100, 60, 20)));
            Assert.Empty(r.Spots);
            Assert.Equal(new[] { 1 }, r.NoTextPages);
            Assert.Equal(0, r.UncheckedItems);
            Assert.True(r.HasTargets);
            Assert.Equal("調べられる箇所がありません\n文字情報の無い 1 ページ（1）は調べていません", r.Describe());
        }

        [Fact]
        public void ItemWithoutTextUnderItIsCountedAsNotChecked()
        {
            var t = Read(Build(0));
            var r = Check(t, Item(0, t.GlyphBoxes.Select(g => Rect(g.Inflate(1))).ToArray()), Item(0, new RectShape(300, 500, 100, 40)));
            Assert.Equal(1, r.CheckedItems);
            Assert.Equal(1, r.UncheckedItems);
            Assert.Equal("見つかりません\n下に文字が見つからない箇所 1 件は調べていません", r.Describe());
        }

        /// <summary>Rectangles made by the search (loose box + margin) paint their characters fully and only graze the neighbours.</summary>
        [Fact]
        public void SearchRectanglesOfThePracticeDocumentLeaveNothingHalfPainted()
        {
            var (texts, items) = Pdf.Run(() =>
            {
                using var doc = PdfDoc.FromBytes(Practice.PracticePdf.Build());
                var read = new[] { PageText.Read(doc, 0), PageText.Read(doc, 1) };
                var made = new List<RedactionItem>();
                foreach (var t in read)
                    foreach (var term in new[] { "高橋", "齋藤", "03-0000-1234", "06-0000-5678", "あおぞら市", "昭和55年4月1日" })
                        made.AddRange(TextSearch.Find(t, term, new TextSearchOptions()).Select(h => TextSearch.ToItem(h, null)));
                return (read, made);
            });
            Assert.True(items.Count >= 8);
            var r = PartialPaint.Check(items, PageLayout.Identity(3), p => texts[p]);
            Assert.Empty(r.Spots);
            Assert.Equal(items.Count, r.CheckedItems);
        }

        // ------------------------------------------------------------------ grouping, order, counting (no PDFium)

        private const double Size = 10;

        /// <summary>A text whose characters are 10pt squares side by side, one line per string, lines 30pt apart.</summary>
        private static PageText Lines(int page, params string[] lines)
        {
            var chars = new List<string>();
            var boxes = new List<BoxD>();
            for (int l = 0; l < lines.Length; l++)
                for (int i = 0; i < lines[l].Length; i++)
                {
                    chars.Add(lines[l][i].ToString());
                    boxes.Add(char.IsWhiteSpace(lines[l][i]) ? default : new BoxD(100 + i * Size, 100 + l * 30, 100 + (i + 1) * Size, 110 + l * 30));
                }
            return PageText.Create(page, 595, 842, chars.ToArray(), boxes.ToArray());
        }

        /// <summary>A rectangle over the lower half of characters from..to of a line.</summary>
        private static Shape LowerHalf(int line, int from, int to) => new RectShape(100 + from * Size, 105 + line * 30, (to - from + 1) * Size, 5);

        [Fact]
        public void RunsAreBrokenByLinesAndWholeCharactersButNotBySpacesOrPunctuation()
        {
            var t = Lines(0, "山田、太郎 花子", "次の行");
            // The whole of "郎" is painted, and the lower half of everything else on both lines.
            var full = new RectShape(100 + 4 * Size, 99, Size, 12);
            var r = PartialPaint.Check(new[] { Item(0, LowerHalf(0, 0, 7), full, LowerHalf(1, 0, 2)) }, PageLayout.Identity(1), _ => t);
            Assert.Equal(new[] { (0, 3), (6, 7), (8, 10) }, r.Spots.Select(s => (s.First, s.Last)));
        }

        [Fact]
        public void PunctuationAloneIsNotReportedButCountsAsTextUnderTheItem()
        {
            var t = Lines(0, "（。-）");
            var r = PartialPaint.Check(new[] { Item(0, LowerHalf(0, 0, 3)) }, PageLayout.Identity(1), _ => t);
            Assert.Empty(r.Spots);
            Assert.Equal((1, 0), (r.CheckedItems, r.UncheckedItems));
        }

        [Fact]
        public void ShapesOfAllItemsAddUp()
        {
            var t = Lines(0, "山");
            var upper = Item(0, new RectShape(100, 99, 10, 6));
            var lower = Item(0, new RectShape(100, 105, 10, 6));
            Assert.Equal(new[] { upper.Id }, Assert.Single(PartialPaint.Check(new[] { upper }, PageLayout.Identity(1), _ => t).Spots).ItemIds);
            Assert.Empty(PartialPaint.Check(new[] { upper, lower }, PageLayout.Identity(1), _ => t).Spots);
        }

        [Fact]
        public void FollowsThePageOrderAndSkipsExcludedPages()
        {
            // View order: base 2, 0, 1; base 0 is excluded. User rotation does not move items or characters.
            var layout = new PageLayout(new[] { 2, 0, 1 }, new[] { 0, 0, 1 }, new[] { true, false, false });
            var items = new[] { Item(0, LowerHalf(0, 0, 0)), Item(1, LowerHalf(0, 0, 0)), Item(2, LowerHalf(0, 0, 0)) };
            Assert.Equal(new[] { 2, 1 }, PartialPaint.PagesToRead(items, layout));
            var asked = new List<int>();
            var r = PartialPaint.Check(items, layout, p => { asked.Add(p); return Lines(p, "山"); });
            Assert.Equal(new[] { 2, 1 }, asked);
            Assert.Equal(new[] { 2, 1 }, r.Spots.Select(s => s.Page));
            Assert.Equal(new[] { 1, 3 }, r.SpotPages);
            Assert.Equal("2 か所（1, 3 ページ）", r.Describe());
        }

        [Fact]
        public void NextGoesRoundAndSurvivesAFixedSpot()
        {
            var t = Lines(0, "山田太郎花子");
            var item = Item(0, LowerHalf(0, 0, 0), LowerHalf(0, 3, 3), LowerHalf(0, 5, 5),
                new RectShape(110, 99, 20, 12), new RectShape(140, 99, 10, 12));
            var r = Check(t, item);
            Assert.Equal(new[] { 0, 3, 5 }, r.Spots.Select(s => s.First));
            Assert.Equal(0, r.NextIndex(null, +1));
            Assert.Equal(2, r.NextIndex(null, -1));
            Assert.Equal(1, r.NextIndex((0, 0), +1));
            Assert.Equal(0, r.NextIndex((0, 5), +1));
            Assert.Equal(2, r.NextIndex((0, 0), -1));
            Assert.Equal(2, r.NextIndex((0, 4), +1));   // the spot last shown (at 4) is gone: the one after it
            Assert.Equal(1, r.NextIndex((0, 4), -1));
            Assert.Equal(-1, Check(t).NextIndex(null, +1));
        }

        [Fact]
        public void NothingToSayWithoutItems()
        {
            var r = PartialPaint.Check(new RedactionItem[0], PageLayout.Identity(1), _ => throw new InvalidOperationException());
            Assert.False(r.HasTargets);
        }

        [Fact]
        public void PreflightWarnsOnlyWhenSomethingIsHalfPainted()
        {
            var t = Lines(0, "山");
            var items = new[] { new RedactionItem(Guid.NewGuid(), 0, new[] { LowerHalf(0, 0, 0) }, new Reason("1号", "個人情報", "")) };
            var half = ExportPreflight.Build(items, PageLayout.Identity(1), PartialPaint.Check(items, PageLayout.Identity(1), _ => t));
            Assert.Equal(1, half.PartialCount);
            Assert.True(half.HasWarnings);
            var blank = ExportPreflight.Build(items, PageLayout.Identity(1), PartialPaint.Check(items, PageLayout.Identity(1), _ => Lines(0, "")));
            Assert.Equal(0, blank.PartialCount);
            Assert.False(blank.HasWarnings);   // "not checked" alone is no warning
            Assert.False(ExportPreflight.Build(items, PageLayout.Identity(1)).HasWarnings);
        }
    }
}
