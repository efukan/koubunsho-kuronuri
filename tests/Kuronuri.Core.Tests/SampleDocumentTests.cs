using System.Collections.Generic;
using System.IO;
using System.Linq;
using Kuronuri.Core.Pdfium;
using Kuronuri.Core.Text;
using Xunit;

namespace Kuronuri.Core.Tests
{
    /// <summary>M20 B6: the practice PDF embedded in the app shows what its notice promises (ARCHITECTURE §11.12).</summary>
    public class SampleDocumentTests
    {
        private static byte[] ReadSample()
        {
            string? dir = Path.GetDirectoryName(typeof(SampleDocumentTests).Assembly.Location);
            for (int i = 0; i < 8 && dir != null; i++)
            {
                string p = Path.Combine(dir, "src", "Kuronuri.App", "Resources", "sample.pdf");
                if (File.Exists(p)) return File.ReadAllBytes(p);
                dir = Path.GetDirectoryName(dir);
            }
            throw new FileNotFoundException("sample.pdf");
        }

        private static string Preset(string name) => TextSearch.Presets.Single(p => p.Name == name).Pattern;

        [Fact]
        public void PageOneHasTextAndACommentPageTwoHasNoText()
        {
            var facts = Pdf.Run(() =>
            {
                using var doc = PdfDoc.FromBytes(ReadSample());
                return PageScan.ReadAll(doc).ToList();
            });
            Assert.Equal(2, facts.Count);
            Assert.True(facts[0].HasText);
            Assert.True(facts[0].HasAnnotations);
            Assert.False(facts[0].HasFormFields);
            Assert.False(facts[1].HasText);
            Assert.False(facts[1].HasAnnotations);
        }

        [Fact]
        public void PresetsAndVariantSearchFindTheFictionalDetails()
        {
            var t = Pdf.Run(() =>
            {
                using var doc = PdfDoc.FromBytes(ReadSample());
                return PageText.Read(doc, 0);
            });
            var rx = new TextSearchOptions { Regex = true };
            List<string> Found(string pattern, TextSearchOptions o) => TextSearch.Find(t, pattern, o).Select(h => t.Slice(h.First, h.Last)).ToList();

            Assert.Equal(new[] { "090-1234-5678" }, Found(Preset("電話番号"), rx));
            Assert.Equal(new[] { "hanako.takahashi@example.jp" }, Found(Preset("メールアドレス"), rx));
            Assert.Contains("123-4567", Found(Preset("郵便番号"), rx));
            Assert.Equal(new[] { "令和6年10月15日", "昭和45年3月12日", "平成30年", "令和6年10月16日" }, Found(Preset("和暦の日付"), rx));
            Assert.Equal(new[] { "3丁目4番5号", "3丁目4番7号" }, Found(Preset("住所の番地"), rx));
            // 髙橋 (the person who asked) and 高橋 (the neighbour) are one search when variants are folded, two when not.
            Assert.Equal(2, Found("高橋", new TextSearchOptions()).Count);
            Assert.Single(Found("高橋", new TextSearchOptions { FoldVariants = false }));
            Assert.Equal(2, Found("髙橋", new TextSearchOptions()).Count);
        }
    }
}
