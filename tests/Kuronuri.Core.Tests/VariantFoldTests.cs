using System.Collections.Generic;
using System.Linq;
using System.Text;
using Kuronuri.Core.Model;
using Kuronuri.Core.Text;
using Xunit;

namespace Kuronuri.Core.Tests
{
    /// <summary>Kanji variant folding in search (ARCHITECTURE §11.5).</summary>
    public class VariantFoldTests
    {
        /// <summary>One PageText char per code point (or per given string), each with its own 9 x 12 box on one line.</summary>
        private static PageText Page(params string[] chars)
        {
            var boxes = Enumerable.Range(0, chars.Length).Select(i => new BoxD(10 + i * 10, 100, 19 + i * 10, 112)).ToArray();
            return PageText.Create(0, 595, 842, chars, boxes);
        }

        private static PageText Page(string text) =>
            Page(VariantFold.CodePoints(text).Select(char.ConvertFromUtf32).ToArray());

        private static int Count(PageText t, string pattern, TextSearchOptions? o = null) => TextSearch.Find(t, pattern, o ?? new TextSearchOptions()).Count;

        [Fact]
        public void TableIsConsistent()
        {
            var reps = new HashSet<int>();
            foreach (var g in VariantFold.GroupList)
            {
                var cps = VariantFold.CodePoints(g);
                Assert.True(cps.Count >= 2, g);
                reps.Add(cps[0]);
                foreach (var cp in cps)
                {
                    string c = char.ConvertFromUtf32(cp);
                    // Folding runs after NFKC: a character NFKC already changes would never reach the table.
                    Assert.True(c == c.Normalize(NormalizationForm.FormKC), "NFKC changes " + c);
                }
            }
            // One step only: a representative is never itself replaced.
            Assert.DoesNotContain(VariantFold.Table.Keys, k => reps.Contains(k));
            Assert.Equal(VariantFold.GroupList.Sum(g => VariantFold.CodePoints(g).Count - 1), VariantFold.Table.Count);
        }

        [Fact]
        public void RadicalsAreFoundAsTheKanjiTheyLookLike()
        {
            foreach (var p in VariantFold.RadicalList)
            {
                Assert.Equal(2, p.Length);
                Assert.InRange((int)p[0], 0x2E80, 0x2EFF);
                Assert.InRange((int)p[1], 0x4E00, 0x9FFF);
                Assert.Equal(p.Substring(0, 1), p.Substring(0, 1).Normalize(NormalizationForm.FormKC));   // NFKC does not do it
                Assert.Equal(p.Substring(1), VariantFold.Fold(p.Substring(0, 1), false));
                Assert.Equal(VariantFold.Fold(p.Substring(1), true), VariantFold.Fold(p.Substring(0, 1), true));
            }
            var t = Page("\u2ED1野、\u2EC4村、\u2ED8木、\u2FBC橋、長野");   // the fourth is a Kangxi radical: NFKC replaces it
            foreach (bool fold in new[] { true, false })
            {
                var o = new TextSearchOptions { FoldVariants = fold };
                Assert.Equal(2, Count(t, "長野", o));
                Assert.Equal(2, Count(t, "\u2ED1野", o));
                Assert.Equal(1, Count(t, "西村", o));
                Assert.Equal(1, Count(t, "青木", o));
                Assert.Equal(1, Count(t, "高橋", o));
            }
            Assert.Equal(2, Count(t, "長.", new TextSearchOptions { Regex = true }));
        }

        [Fact]
        public void DifferentCharactersAreNotMerged()
        {
            Assert.NotEqual(VariantFold.Fold("斎", true), VariantFold.Fold("斉", true));
            Assert.NotEqual(VariantFold.Fold("齋", true), VariantFold.Fold("齊", true));
            Assert.NotEqual(VariantFold.Fold("崎", true), VariantFold.Fold("埼", true));
            Assert.Equal("辺", VariantFold.Fold("邊", true));
            Assert.Equal("边", VariantFold.Fold("边", true));   // simplified Chinese 边 is left alone

            var t = Page("齋藤と斉藤と齊藤と斎藤");
            Assert.Equal(2, Count(t, "斎藤"));   // 齋藤・斎藤
            Assert.Equal(2, Count(t, "齊藤"));   // 齊藤・斉藤
        }

        [Fact]
        public void VariantsMatchInBothDirections()
        {
            var t = Page("髙橋様、高橋様、山﨑様、山嵜様、渡邊・渡邉・渡辺、濵田・濱田・浜田、𠮷田、吉田");
            Assert.Equal(2, Count(t, "高橋"));
            Assert.Equal(2, Count(t, "髙橋"));
            Assert.Equal(2, Count(t, "山崎"));
            Assert.Equal(3, Count(t, "渡辺"));
            Assert.Equal(3, Count(t, "渡邉"));
            Assert.Equal(3, Count(t, "浜田"));
            Assert.Equal(2, Count(t, "吉田"));
            Assert.Equal(2, Count(t, "𠮷田"));

            var off = new TextSearchOptions { FoldVariants = false };
            Assert.Equal(1, Count(t, "高橋", off));
            Assert.Equal(1, Count(t, "渡辺", off));
            Assert.Equal(1, Count(t, "吉田", off));

            // The preview keeps the original glyph.
            var hit = TextSearch.Find(t, "高橋", new TextSearchOptions())[0];
            Assert.Contains("髙橋", hit.Preview);
        }

        [Fact]
        public void SurrogatePairVariantMapsToItsSourceCharacter()
        {
            var t = Page("様𠮷田様");
            Assert.Equal(4, t.Count);
            var hit = Assert.Single(TextSearch.Find(t, "吉田", new TextSearchOptions()));
            Assert.Equal(1, hit.First);
            Assert.Equal(2, hit.Last);
            var r = Assert.Single(hit.Rects);
            Assert.True(r.X <= 20 && r.X + r.W >= 39, "the rectangle covers 𠮷 and 田");
        }

        [Fact]
        public void VariationSelectorsAreAlwaysIgnored()
        {
            var off = new TextSearchOptions { FoldVariants = false };
            // Selector as its own character (as PDFium may report it) and attached to the base character.
            var sep = Page("東京都", "葛", "\U000E0100", "飾", "区");
            Assert.Equal(1, Count(sep, "葛飾区", off));
            Assert.Equal(1, Count(sep, "葛\U000E0100飾", off));
            var hit = TextSearch.Find(sep, "葛飾", off)[0];
            Assert.Equal(1, hit.First);
            Assert.Equal(3, hit.Last);

            var joined = Page("葛\U000E0101", "飾", "辻︀");
            Assert.Equal(1, Count(joined, "葛飾辻", off));
        }

        [Fact]
        public void RegexPatternIsFoldedToo()
        {
            var t = Page("渡邊、渡辺、渡部");
            var rx = new TextSearchOptions { Regex = true };
            Assert.Equal(2, Count(t, "渡[邊]", rx));
            Assert.Equal(2, Count(t, "渡辺|渡邉", rx));
            Assert.Equal(1, Count(t, "渡[邊]", new TextSearchOptions { Regex = true, FoldVariants = false }));
        }

        [Fact]
        public void FoldKeepsOtherTextAndLoneSurrogates()
        {
            Assert.Equal("", VariantFold.Fold(null, true));
            Assert.Same("abc 山田", VariantFold.Fold("abc 山田", true));
            Assert.Equal("\uD842高", VariantFold.Fold("\uD842髙", true));
            Assert.Equal("髙", VariantFold.Fold("髙︁", false));
        }
    }
}
