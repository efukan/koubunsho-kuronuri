using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Kuronuri.Core.Model;
using Kuronuri.Core.Text;

namespace Kuronuri.Core.Export
{
    /// <summary>
    /// What a disclosure PDF will contain, shown once on one screen before it is created (ARCHITECTURE §11.8).
    /// Page numbers are as shown (view order, 1-based).
    /// </summary>
    public sealed class ExportPreflight
    {
        private ExportPreflight(int total, int included, IReadOnlyList<int> excluded, int items, int unset, IReadOnlyList<int> unsetPages,
            PartialPaintReport? partial)
        {
            Partial = partial;
            TotalPages = total; IncludedPages = included; ExcludedPages = excluded;
            ItemCount = items; UnsetCount = unset; UnsetPages = unsetPages;
        }

        public int TotalPages { get; }
        /// <summary>Pages that go into the disclosure PDF.</summary>
        public int IncludedPages { get; }
        /// <summary>Excluded pages, ascending.</summary>
        public IReadOnlyList<int> ExcludedPages { get; }
        /// <summary>All items, also those on excluded pages (the same count as the status bar).</summary>
        public int ItemCount { get; }
        /// <summary>Items without a reason, also those on excluded pages (the same count as the status bar).</summary>
        public int UnsetCount { get; }
        /// <summary>Pages that have an item without a reason, ascending.</summary>
        public IReadOnlyList<int> UnsetPages { get; }

        /// <summary>Characters painted only in part; null when the check could not be made.</summary>
        public PartialPaintReport? Partial { get; }
        public int PartialCount => Partial?.Spots.Count ?? 0;

        public bool CanExport => IncludedPages > 0;
        public bool HasWarnings => ItemCount == 0 || UnsetCount > 0 || ExcludedPages.Count > 0 || PartialCount > 0;

        public static ExportPreflight Build(IReadOnlyList<RedactionItem> items, PageLayout layout, PartialPaintReport? partial = null)
        {
            if (items == null) throw new ArgumentNullException(nameof(items));
            if (layout == null) throw new ArgumentNullException(nameof(layout));
            var excluded = new List<int>();
            for (int v = 0; v < layout.Count; v++)
                if (layout.IsExcluded(layout.BaseOf(v))) excluded.Add(v + 1);
            var unset = items.Where(i => i.Reason == null).ToList();
            var unsetPages = unset.Select(i => layout.ViewOf(i.PageIndex) + 1).Distinct().OrderBy(p => p).ToList();
            return new ExportPreflight(layout.Count, layout.IncludedCount, excluded, items.Count, unset.Count, unsetPages, partial);
        }

        /// <summary>
        /// Page numbers for a sentence: runs of three or more become ranges ("1〜3, 5, 8"), and after
        /// <paramref name="max"/> entries the rest is cut to "ほか".
        /// </summary>
        public static string FormatPages(IReadOnlyList<int> pages, int max = 8)
        {
            if (pages == null || pages.Count == 0) return "";
            var sorted = pages.Distinct().OrderBy(p => p).ToList();
            var parts = new List<string>();
            int k = 0;
            while (k < sorted.Count)
            {
                int j = k;
                while (j + 1 < sorted.Count && sorted[j + 1] == sorted[j] + 1) j++;
                if (j - k >= 2) parts.Add(sorted[k] + "〜" + sorted[j]);
                else for (int m = k; m <= j; m++) parts.Add(sorted[m].ToString());
                k = j + 1;
            }
            var sb = new StringBuilder(string.Join(", ", parts.Take(max)));
            if (parts.Count > max) sb.Append(" ほか");
            return sb.ToString();
        }
    }
}
