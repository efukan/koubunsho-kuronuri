using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Kuronuri.Core.Export;
using Kuronuri.Core.Hybrid;
using Kuronuri.Core.Model;
using Kuronuri.Core.Pdfium;
using Kuronuri.Core.Practice;
using Kuronuri.Core.Rendering;
using Kuronuri.Core.Text;
using Xunit;

namespace Kuronuri.Core.Tests
{
    /// <summary>The practice document (ARCHITECTURE §11.8): built in memory, searchable Japanese, an image-only page.</summary>
    public class PracticePdfTests
    {
        private static readonly Lazy<byte[]> Shared = new Lazy<byte[]>(() => Pdf.Run(PracticePdf.Build));

        private static List<PageText> Texts() => Pdf.Run(() =>
        {
            using var doc = PdfDoc.FromBytes(Shared.Value);
            return Enumerable.Range(0, doc.PageCount).Select(i => PageText.Read(doc, i)).ToList();
        });

        private static int[] Count(List<PageText> texts, string pattern, bool regex = false) =>
            texts.Select(t => TextSearch.Find(t, pattern, new TextSearchOptions { Regex = regex }).Count).ToArray();

        [Fact]
        public void BuildsThreeA4PagesAndTheSameBytesEveryTime()
        {
            byte[] again = Pdf.Run(PracticePdf.Build);
            Assert.Equal(Shared.Value, again);
            Pdf.Run(() =>
            {
                using var doc = PdfDoc.FromBytes(Shared.Value);
                Assert.Equal(PracticePdf.PageCount, doc.PageCount);
                for (int i = 0; i < doc.PageCount; i++)
                    using (var p = doc.LoadPage(i)) { Assert.Equal(595, p.Width, 3); Assert.Equal(842, p.Height, 3); }
            });
        }

        [Fact]
        public void RefusesToBuildOffAnStaThread()
        {
            Exception? caught = null;
            var t = new System.Threading.Thread(() => { try { PracticePdf.Build(); } catch (Exception ex) { caught = ex; } });
            t.SetApartmentState(System.Threading.ApartmentState.MTA);
            t.Start();
            t.Join();
            Assert.IsType<InvalidOperationException>(caught);
        }

        [Fact]
        public void EveryPageCarriesTheFictionBanner()
        {
            foreach (var t in Texts()) Assert.Single(TextSearch.Find(t, PracticePdf.Banner, new TextSearchOptions()));
        }

        [Fact]
        public void JapaneseTextIsSearchableIncludingKanjiVariants()
        {
            var texts = Texts();
            Assert.Equal(new[] { 1, 5, 0 }, Count(texts, "高橋"));    // 髙橋 on page 1; page 3 is an image
            Assert.Equal(new[] { 1, 1, 0 }, Count(texts, "髙橋 一郎"));   // folds to 高橋一郎 on page 2
            Assert.Equal(new[] { 0, 4, 0 }, Count(texts, "斎藤"));    // 齋藤 twice, 斎藤 twice
            Assert.Equal(new[] { 1, 1, 0 }, Count(texts, "あおぞら市ひかり町一丁目2番3号"));   // split by a line break on page 2
            Assert.Equal(new[] { 1, 3, 0 }, Count(texts, @"\d{2,4}-\d{4}-\d{4}", regex: true));
            Assert.Contains("髙橋", string.Concat(texts[0].Chars));   // the variant itself is extracted, not folded
        }

        [Fact]
        public void TheScannedPageHasInkButNoTextBesidesTheFrame()
        {
            var texts = Texts();
            string scanned = string.Concat(texts[PracticePdf.ScannedPage].Chars).Replace(" ", "").Replace("\r", "").Replace("\n", "");
            Assert.Equal(PracticePdf.Banner + "3/3", scanned);
            int dark = Pdf.Run(() =>
            {
                using var doc = PdfDoc.FromBytes(Shared.Value);
                using var p = doc.LoadPage(PracticePdf.ScannedPage);
                using var r = Raster.Render(p.Handle, 100);
                int n = 0;
                for (int y = r.H / 8; y < r.H * 3 / 4; y++)
                    for (int x = 0; x < r.W; x++)
                        if ((r.Pixel(x, y) & 0xFF) < 128) n++;
                return n;
            });
            Assert.True(dark > 1000, "dark pixels: " + dark);   // a blank sheet gives 0
        }

        [Fact]
        public void SearchHitsCanBeRedactedExportedAndVerified()
        {
            var texts = Texts();
            var items = new List<RedactionItem>();
            foreach (var t in texts)
                foreach (var h in TextSearch.FindAll(t, new[] { "高橋", "斎藤" }, new TextSearchOptions()))
                    items.Add(new RedactionItem(Guid.NewGuid(), t.PageIndex, h.Rects.Cast<Shape>().ToList(), new Reason("1号", "個人情報", "")));
            items.Add(new RedactionItem(Guid.NewGuid(), PracticePdf.ScannedPage, new Shape[] { new RectShape(150, 340, 120, 30) }, null));
            var pages = Enumerable.Range(0, PracticePdf.PageCount).Select(_ => new PageInfo(595, 842, 0)).ToList();
            var ms = new MemoryStream();
            Pdf.Run(() => { using var doc = PdfDoc.FromBytes(Shared.Value); FinalExporter.Export(doc, items, RedactionStyle.Black, ms, new FinalExportOptions()); });
            Assert.Empty(OutputVerifier.VerifyStructure(ms.ToArray(), PracticePdf.PageCount));
            Assert.Empty(Pdf.Run(() => OutputVerifier.VerifyWithPdfium(ms.ToArray(), pages, items, RedactionStyle.Black)));
        }

        [Fact]
        public void SavesAsAReviewPdfAndOpensAgain()
        {
            byte[] pdf = (byte[])Shared.Value.Clone();   // Save zero-clears the bytes it was given
            var pages = Enumerable.Range(0, PracticePdf.PageCount).Select(_ => new PageInfo(595, 842, 0)).ToList();
            var items = new List<RedactionItem> { new RedactionItem(Guid.NewGuid(), 0, new Shape[] { new RectShape(190, 212, 150, 24) }, null) };
            var project = new RedactionProject(new OriginalInfo(Util.Sha(pdf), pdf.Length, PracticePdf.FileName), pages, items, RedactionStyle.Black);
            string dest = Path.Combine(TestDir.Make("practice-review"), ReviewFile.DefaultReviewName(PracticePdf.FileName));
            Assert.EndsWith("練習用_架空の文書_庁内確認用.pdf", dest);
            Pdf.Run(() =>
            {
                var saved = ReviewFile.Save(pdf, project, "1.0.0", dest, new string[0]);
                Assert.Equal(ReviewSaveMethod.Vector, saved.Method);   // page import works with the non-embedded fonts and the image
                using var back = PdfDoc.FromFile(dest);
                var content = ReviewFile.TryLoad(back);
                Assert.NotNull(content);
                Assert.Equal(Shared.Value, content!.Original);
                Assert.Equal(PracticePdf.FileName, content.Project.Original.FileName);
            });
        }

        [Theory]
        [InlineData("電話は06-0000-5678です", 6, new[] { "電話は", "06-0000-5678", "です" })]   // a phone number is never split
        [InlineData("あいう（えお）", 4, new[] { "あいう", "（えお）" })]                        // an opening bracket moves down
        [InlineData("あいう。えお", 3, new[] { "あいう。", "えお" })]                            // closing punctuation stays up
        public void WrapKeepsNumbersAndBracketsTogether(string text, double ems, string[] expected)
        {
            Assert.Equal(expected, PracticePdf.Wrap(text, ems));
        }
    }
}
