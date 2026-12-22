using System.Linq;
using Kuronuri.Core.Model;
using Kuronuri.Core.Text;
using Xunit;

namespace Kuronuri.Core.Tests
{
    /// <summary>Searching several terms at once (ARCHITECTURE §11.5).</summary>
    public class MultiTermSearchTests
    {
        /// <summary>One PageText char per code point, each with its own 9 x 12 box on one line.</summary>
        private static PageText Page(string text)
        {
            var chars = VariantFold.CodePoints(text).Select(char.ConvertFromUtf32).ToArray();
            var boxes = Enumerable.Range(0, chars.Length).Select(i => new BoxD(10 + i * 10, 100, 19 + i * 10, 112)).ToArray();
            return PageText.Create(0, 595, 842, chars, boxes);
        }

        [Fact]
        public void SplitTermsDropsEmptyLinesTrimsAndRemovesDuplicates()
        {
            Assert.Equal(new[] { "山田太郎", "鈴木", "佐藤 花子" },
                         TextSearch.SplitTerms("山田太郎\r\n\r\n  鈴木\t\n佐藤 花子\r山田太郎\n   \n", regex: false));
            Assert.Empty(TextSearch.SplitTerms(null, false));
            Assert.Empty(TextSearch.SplitTerms(" \r\n\t", false));
            // Regular expressions are kept as typed (a leading space may be part of the pattern).
            Assert.Equal(new[] { " a+", "b " }, TextSearch.SplitTerms(" a+\nb \n", regex: true));
        }

        [Fact]
        public void TellsWhenARegularExpressionRanOutOfTime()
        {
            var t = Page("x1" + new string('a', 40) + "b");
            var o = new TextSearchOptions { Regex = true, RegexTimeout = System.TimeSpan.FromMilliseconds(50) };
            var pages = new System.Collections.Generic.List<int>();
            var hits = TextSearch.FindAll(t, new[] { "(a+)+$", "x1", "(a|aa)+$" }, o, null, pages);
            Assert.Single(hits);                    // the other pattern is still searched for
            Assert.Equal(new[] { 0 }, pages);       // once per page
            Assert.Contains("、3 ページは", SearchNotes.TimedOut(new[] { 3 }));

            pages.Clear();
            TextSearch.FindAll(t, new[] { "x1" }, o, null, pages);
            Assert.Empty(pages);
        }

        [Fact]
        public void FindsEveryTermInReadingOrder()
        {
            var t = Page("宛先は鈴木一郎、差出人は山田太郎、写しは鈴木一郎へ");
            var hits = TextSearch.FindAll(t, new[] { "山田太郎", "鈴木一郎", "存在しない名前" }, new TextSearchOptions());
            Assert.Equal(3, hits.Count);
            Assert.Equal(new[] { 3, 12, 20 }, hits.Select(h => h.First).ToArray());
            Assert.Equal(new[] { 1 }, hits[0].Terms);
            Assert.Equal(new[] { 0 }, hits[1].Terms);
            Assert.Equal(new[] { 1 }, hits[2].Terms);
            Assert.DoesNotContain(hits, h => h.Terms.Contains(2));
        }

        [Fact]
        public void OverlappingHitsOfDifferentTermsAreMerged()
        {
            var t = Page("担当山田太郎です");
            var hits = TextSearch.FindAll(t, new[] { "山田", "山田太郎", "太郎で" }, new TextSearchOptions());
            var h = Assert.Single(hits);
            Assert.Equal(2, h.First);
            Assert.Equal(6, h.Last);   // 山田太郎で
            Assert.Equal(new[] { 0, 1, 2 }, h.Terms);
            Assert.Single(h.Rects);    // one line, one rectangle
        }

        [Fact]
        public void AdjacentHitsStaySeparate()
        {
            var t = Page("山田太郎");
            var hits = TextSearch.FindAll(t, new[] { "山田", "太郎" }, new TextSearchOptions());
            Assert.Equal(2, hits.Count);
            Assert.Equal((0, 1), (hits[0].First, hits[0].Last));
            Assert.Equal((2, 3), (hits[1].First, hits[1].Last));
        }

        [Fact]
        public void VariantSpellingsOfOneNameGiveOneHit()
        {
            // 髙橋 and 高橋 fold to the same pattern: the page's one name must not become two items.
            var t = Page("髙橋様");
            var h = Assert.Single(TextSearch.FindAll(t, new[] { "高橋", "髙橋" }, new TextSearchOptions()));
            Assert.Equal(new[] { 0, 1 }, h.Terms);
        }

        [Fact]
        public void RegexTermsAndEmptyTerms()
        {
            var t = Page("電話03-1234-5678、〒100-0001");
            var rx = new TextSearchOptions { Regex = true };
            var hits = TextSearch.FindAll(t, new[] { "", TextSearch.Presets.First(p => p.Name == "電話番号").Pattern, TextSearch.Presets.First(p => p.Name == "郵便番号").Pattern }, rx);
            Assert.Equal(2, hits.Count);
            Assert.Equal(new[] { 1 }, hits[0].Terms);
            Assert.Equal(new[] { 2 }, hits[1].Terms);
            Assert.Empty(TextSearch.FindAll(t, new[] { "", "  " }, new TextSearchOptions()));
            Assert.Throws<System.ArgumentException>(() => TextSearch.FindAll(t, new[] { "ok", "(unclosed" }, rx));
        }

        [Fact]
        public void SingleTermFindIsUnchanged()
        {
            var t = Page("secret secret");
            var hits = TextSearch.Find(t, "secret", new TextSearchOptions());
            Assert.Equal(2, hits.Count);
            Assert.All(hits, h => Assert.Equal(new[] { 0 }, h.Terms));
        }
    }
}
