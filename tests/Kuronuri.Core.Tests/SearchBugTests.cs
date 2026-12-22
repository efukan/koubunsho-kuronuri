using System;
using System.Collections.Generic;
using System.Linq;
using Kuronuri.Core.Model;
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
