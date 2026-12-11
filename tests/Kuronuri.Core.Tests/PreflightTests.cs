using System;
using System.Collections.Generic;
using Kuronuri.Core.Export;
using Kuronuri.Core.Model;
using Kuronuri.Core.Settings;
using Xunit;

namespace Kuronuri.Core.Tests
{
    /// <summary>The check before a disclosure PDF is created and the number keys for reasons (ARCHITECTURE §11.4, §11.8).</summary>
    public class PreflightTests
    {
        private static RedactionItem Item(int page, Reason? reason) =>
            new RedactionItem(Guid.NewGuid(), page, new Shape[] { new RectShape(10, 10, 20, 20) }, reason);

        private static readonly Reason R1 = new Reason("1号", "個人情報", "");

        [Fact]
        public void CountsPagesItemsAndUnsetInViewOrder()
        {
            // View order: base 3, 2, 1, 0, 4; base 1 (view page 3) and base 4 (view page 5) excluded.
            var layout = new PageLayout(new[] { 3, 2, 1, 0, 4 }, new int[5], new[] { false, true, false, false, true });
            var items = new List<RedactionItem>
            {
                Item(0, R1), Item(0, null),   // view page 4
                Item(3, null),                // view page 1
                Item(1, null),                // view page 3 (excluded: still counted, like the status bar)
                Item(2, R1),
            };
            var p = ExportPreflight.Build(items, layout);
            Assert.Equal(5, p.TotalPages);
            Assert.Equal(3, p.IncludedPages);
            Assert.Equal(new[] { 3, 5 }, p.ExcludedPages);
            Assert.Equal(5, p.ItemCount);
            Assert.Equal(3, p.UnsetCount);
            Assert.Equal(new[] { 1, 3, 4 }, p.UnsetPages);
            Assert.True(p.CanExport);
            Assert.True(p.HasWarnings);
        }

        [Fact]
        public void NoWarningsWhenEverythingIsSet()
        {
            var p = ExportPreflight.Build(new[] { Item(0, R1), Item(1, R1) }, PageLayout.Identity(2));
            Assert.False(p.HasWarnings);
            Assert.Empty(p.ExcludedPages);
            Assert.Empty(p.UnsetPages);
        }

        [Fact]
        public void NoItemsIsAWarningAndAllExcludedCannotExport()
        {
            var none = ExportPreflight.Build(new RedactionItem[0], PageLayout.Identity(3));
            Assert.True(none.HasWarnings);
            Assert.True(none.CanExport);
            var all = ExportPreflight.Build(new[] { Item(0, R1) }, new PageLayout(new[] { 0, 1 }, new int[2], new[] { true, true }));
            Assert.False(all.CanExport);
        }

        [Fact]
        public void FormatPagesMakesRangesAndCuts()
        {
            Assert.Equal("", ExportPreflight.FormatPages(new int[0]));
            Assert.Equal("3", ExportPreflight.FormatPages(new[] { 3 }));
            Assert.Equal("1, 2", ExportPreflight.FormatPages(new[] { 2, 1 }));
            Assert.Equal("1〜3, 5, 8〜10", ExportPreflight.FormatPages(new[] { 1, 2, 3, 5, 8, 9, 10, 9 }));
            Assert.Equal("1, 3, 5 ほか", ExportPreflight.FormatPages(new[] { 1, 3, 5, 7, 9 }, max: 3));
        }

        [Fact]
        public void NumberKeysGiveThePresetsInOrder()
        {
            var s = new AppSettings();   // six default presets
            Assert.Equal("1号", s.ReasonForKey(1)!.Code);
            Assert.Equal("6号", s.ReasonForKey(6)!.Code);
            Assert.Null(s.ReasonForKey(7));
            Assert.Null(s.ReasonForKey(0));   // 0 clears the reason; it has no preset
            Assert.Null(s.ReasonForKey(10));
            s.Reasons = new List<ReasonPreset>();
            for (int i = 1; i <= 12; i++) s.Reasons.Add(new ReasonPreset("P" + i, ""));
            Assert.Equal("P9", s.ReasonForKey(9)!.Code);
            Assert.Null(s.ReasonForKey(10));   // only 1〜9 have keys
        }
    }
}
