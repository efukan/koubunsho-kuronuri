using System;
using System.Collections.Generic;
using System.Linq;
using Kuronuri.Core.Model;
using Kuronuri.Core.Text;
using Xunit;

namespace Kuronuri.Core.Tests
{
    /// <summary>M20: variant kanji, the wareki / address presets and multi-term search (ARCHITECTURE §11.5).</summary>
    public class SearchFeatureTests
    {
        /// <summary>One line of characters with simple boxes (spaces get an empty box, like PDFium's generated spaces).</summary>
        private static PageText Line(string s)
        {
            var chars = new List<string>();
            for (int i = 0; i < s.Length; i++)
            {
                if (char.IsHighSurrogate(s[i]) && i + 1 < s.Length) { chars.Add(s.Substring(i, 2)); i++; }
                else chars.Add(s[i].ToString());
            }
            var boxes = Enumerable.Range(0, chars.Count).Select(i => chars[i] == " " ? new BoxD(0, 0, 0, 0) : new BoxD(10 + i * 10, 100, 19 + i * 10, 112)).ToArray();
            return PageText.Create(0, 595, 842, chars.ToArray(), boxes);
        }

        private static string Pat(string name) => TextSearch.Presets.First(p => p.Name == name).Pattern;

        private static List<string> Found(string text, string pattern, TextSearchOptions? o = null)
        {
            var t = Line(text);
            return TextSearch.Find(t, pattern, o ?? new TextSearchOptions { Regex = true }).Select(h => t.Slice(h.First, h.Last)).ToList();
        }

        [Theory]
        [InlineData("担当 髙橋 一郎", "高橋")]
        [InlineData("担当 高橋 一郎", "髙橋")]
        [InlineData("山﨑 と 渡邉", "山崎")]
        [InlineData("山﨑 と 渡邉", "渡辺")]
        [InlineData("𠮷田 様", "吉田")]
        [InlineData("濵田 様", "浜田")]
        [InlineData("葛\U000E0100飾区", "葛飾")]   // ideographic variation selector is ignored
        public void VariantKanjiAreTheSameCharacter(string text, string term)
        {
            Assert.Single(TextSearch.Find(Line(text), term, new TextSearchOptions()));
        }

        [Fact]
        public void VariantFoldingCanBeTurnedOffAndKeepsDistinctCharactersApart()
        {
            Assert.Empty(TextSearch.Find(Line("髙橋"), "高橋", new TextSearchOptions { FoldVariants = false }));
            Assert.Single(TextSearch.Find(Line("齊藤 と 斎藤"), "斎藤", new TextSearchOptions()));   // 斉 and 斎 are different names
            Assert.Single(TextSearch.Find(Line("髙橋"), "高.", new TextSearchOptions { Regex = true }));   // regex patterns are folded too
            Assert.Equal("\uD842x", TextSearch.FoldVariants("\uD842x"));   // lone surrogate left alone
            Assert.Equal("", TextSearch.FoldVariants(null!));
        }

        [Fact]
        public void WarekiPresetFindsEraDatesInLongAndShortForms()
        {
            var hits = Found("生年月日 昭和45年3月12日 平成元年 令和6年10月 S45.3.12 H7/1/17 r6-4-1 ㍻7年 平成十年五月一日", Pat("和暦の日付"));
            Assert.Equal(new[] { "昭和45年3月12日", "平成元年", "令和6年10月", "S45.3.12", "H7/1/17", "r6-4-1", "㍻7年", "平成十年五月一日" }, hits);
        }

        [Theory]
        [InlineData("第3条 2025.3.1 合計45年")]
        [InlineData("平成 の 時代")]
        [InlineData("versions1.2.3")]
        public void WarekiPresetIgnoresOtherNumbers(string text)
        {
            Assert.Empty(Found(text, Pat("和暦の日付")));
        }

        [Fact]
        public void AddressPresetFindsLotNumbers()
        {
            var hits = Found("住所 東町3丁目4番5号 西町三丁目12番地 南町2丁目10-3 北町123番地 中町4番5号 本町1丁目", Pat("住所の番地"));
            Assert.Equal(new[] { "3丁目4番5号", "三丁目12番地", "2丁目10-3", "123番地", "4番5号", "1丁目" }, hits);
        }

        [Fact]
        public void AddressPresetIgnoresArticleNumbersPhonesAndBareHyphens()
        {
            Assert.Empty(Found("第4条第2号 03-1234-5678 1-2-3 令和6年度 5号", Pat("住所の番地")));
        }

        [Fact]
        public void SplitTermsTrimsDropsBlanksAndDuplicates()
        {
            var terms = TextSearch.SplitTerms("山田太郎\r\n\r\n 山田 \n髙橋\n高橋\n佐藤");
            Assert.Equal(new[] { "山田太郎", "山田", "髙橋", "佐藤" }, terms);
            Assert.Empty(TextSearch.SplitTerms(null));
            Assert.Empty(TextSearch.SplitTerms(" \n \r\n"));
        }

        [Fact]
        public void FindAllMergesOverlappingHitsAndNamesTheTerms()
        {
            var t = Line("山田太郎 と 高橋 と 山田花子");
            var hits = TextSearch.FindAll(t, new[] { "山田太郎", "山田", "髙橋", "佐藤" }, new TextSearchOptions());
            Assert.Equal(new[] { "山田太郎", "高橋", "山田" }, hits.Select(h => t.Slice(h.First, h.Last)));
            Assert.Equal(new[] { "山田太郎、山田", "髙橋", "山田" }, hits.Select(h => h.Term));
            Assert.Null(TextSearch.Find(t, "山田", new TextSearchOptions())[0].Term);
            Assert.Empty(TextSearch.FindAll(t, new string[0], new TextSearchOptions()));
            Assert.Throws<ArgumentException>(() => TextSearch.FindAll(t, new[] { "(x" }, new TextSearchOptions { Regex = true }));
        }
    }
}
