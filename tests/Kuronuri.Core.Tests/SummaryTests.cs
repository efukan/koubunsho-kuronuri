using System;
using System.Linq;
using Kuronuri.Core.Model;
using Xunit;

namespace Kuronuri.Core.Tests
{
    /// <summary>M20: 不開示箇所のまとめ (ARCHITECTURE §11.11).</summary>
    public class SummaryTests
    {
        private static RedactionItem It(int page, double y, Reason? r) =>
            new RedactionItem(Guid.NewGuid(), page, new Shape[] { new RectShape(10, y, 50, 10) }, r);

        private static RedactionSummary Sample(out string text)
        {
            var pages = Enumerable.Range(0, 4).Select(_ => new PageInfo(595, 842, 0)).ToList();
            var layout = PageLayout.Identity(4).SetExcluded(2, true);
            var items = new[]
            {
                It(0, 100, new Reason("1号", "個人情報", "氏名")),
                It(0, 200, new Reason("2号", "法人等情報", "")),
                It(1, 50, new Reason("1号", "個人情報", "住所")),
                It(1, 80, new Reason("1号", "個人情報", "氏名")),
                It(2, 80, new Reason("1号", "個人情報", "")),   // excluded page
                It(3, 10, null),
                It(3, 20, new Reason("10号", "その他", "")),
                It(3, 30, new Reason("", "", "補足だけ")),
            };
            var s = RedactionSummary.Build(items, layout, pages);
            text = s.ToText("練習.pdf", "0.9.6", new DateTime(2026, 12, 13, 21, 0, 0));
            return s;
        }

        [Fact]
        public void GroupsByReasonInCodeOrderWithUnsetLast()
        {
            var s = Sample(out _);
            Assert.Equal(new[] { "1号 個人情報", "2号 法人等情報", "10号 その他", "号番号なし（補足のみ）", "理由未設定" }, s.Groups.Select(g => g.Title));
            Assert.Equal(new[] { 1, 3, 4 }, s.Groups[0].Numbers);   // same numbers as the 箇所リスト (display order)
            Assert.Equal(new[] { 1, 2 }, s.Groups[0].Pages);
            Assert.Equal(new[] { "氏名", "住所" }, s.Groups[0].FreeTexts);
            Assert.Equal(7, s.Total);
            Assert.Equal(1, s.UnsetCount);
        }

        [Fact]
        public void ItemsOnExcludedPagesAreCountedApart()
        {
            var s = Sample(out string text);
            Assert.Equal(new[] { 3 }, s.ExcludedPages);
            Assert.Equal(1, s.ExcludedItemCount);
            Assert.Contains("開示用PDFに含めないページ: 3（このページの 1 箇所は上の数に含めていません）", text);
            Assert.Contains("■ 1号 個人情報　3 箇所", text);
            Assert.Contains("箇所の番号: No.1, No.3, No.4", text);
            Assert.Contains("箇所の数: 7（うち理由未設定 1）", text);
        }

        [Fact]
        public void PagesInViewOrderAfterReordering()
        {
            var pages = Enumerable.Range(0, 3).Select(_ => new PageInfo(595, 842, 0)).ToList();
            var layout = new PageLayout(new[] { 2, 0, 1 }, new[] { 0, 0, 0 }, new[] { false, false, false });
            var s = RedactionSummary.Build(new[] { It(2, 10, new Reason("1号", "個人情報", "")), It(0, 10, new Reason("1号", "個人情報", "")) }, layout, pages);
            Assert.Equal(new[] { 1, 2 }, s.Groups[0].Pages);   // original page 3 is shown first
        }

        [Fact]
        public void EmptyDocumentAndRanges()
        {
            var s = RedactionSummary.Build(new RedactionItem[0], PageLayout.Identity(2), new[] { new PageInfo(595, 842, 0), new PageInfo(595, 842, 0) });
            Assert.Empty(s.Groups);
            Assert.Contains("開示用PDFに入る黒塗り箇所はありません。", s.ToText("a.pdf", "0", DateTime.Now));
            Assert.Equal("1〜3, 5, 7, 8", RedactionSummary.Ranges(new[] { 8, 1, 2, 3, 5, 7, 2 }));
            Assert.Equal("", RedactionSummary.Ranges(new int[0]));
        }
    }
}
