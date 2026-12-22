using System.Collections.Generic;
using System.Linq;
using Kuronuri.Core.Export;

namespace Kuronuri.Core.Text
{
    /// <summary>What the search result line says about things the list cannot show (ARCHITECTURE §11.5).</summary>
    public static class SearchNotes
    {
        /// <summary>Indexes of the terms found nowhere. A term found without a position was found.</summary>
        public static List<int> MissingTerms(int termCount, IEnumerable<TextHit> hits, IEnumerable<TextHit> unlocated)
        {
            var found = new HashSet<int>(hits.Concat(unlocated).SelectMany(h => h.Terms));
            return Enumerable.Range(0, termCount).Where(k => !found.Contains(k)).ToList();
        }

        /// <param name="viewPages">Displayed page number of each hit that has no position.</param>
        public static string Unlocated(IReadOnlyList<int> viewPages) =>
            viewPages.Count + " 件は、文字はありますが位置が分からないため、一覧に出せません（" + ExportPreflight.FormatPages(viewPages) +
            " ページ）。目視で確かめて、矩形で黒塗りしてください。";

        public static string Incomplete(int count) =>
            "「要確認」の " + count + " 件は、位置の分からない字があるため、黒塗りが足りないことがあります。拡大して確かめてください。";
    }
}
