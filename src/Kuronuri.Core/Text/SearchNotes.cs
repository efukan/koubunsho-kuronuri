using System;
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

        /// <param name="viewPages">Displayed page numbers on which a pattern ran into the time limit.</param>
        public static string TimedOut(IReadOnlyList<int> viewPages) =>
            "正規表現の照合に時間がかかりすぎたため、" + ExportPreflight.FormatPages(viewPages) +
            " ページは最後まで探せていません。パターンを簡単にして探し直すか、目視で確かめてください。";

        /// <summary>The words read from items that were found nowhere but at those items; null when there are none.
        /// Every word is found at its own item, so <see cref="MissingTerms"/> never tells this.</summary>
        /// <param name="isSource">Whether a hit is the place its words were read from.</param>
        public static string? OnlyAtSource(IReadOnlyList<string> terms, SearchOrigins origins, IReadOnlyCollection<TextHit> hits,
            IEnumerable<TextHit> unlocated, Func<TextHit, bool> isSource)
        {
            var atSource = new HashSet<int>(hits.Where(isSource).SelectMany(h => h.Terms));
            atSource.ExceptWith(hits.Where(h => !isSource(h)).Concat(unlocated).SelectMany(h => h.Terms));
            var only = Enumerable.Range(0, terms.Count).Where(k => atSource.Contains(k) && origins.Has(terms[k])).Select(k => terms[k]).ToList();
            if (only.Count == 0) return null;
            string text = "ほかの場所には見つからなかった語（" + only.Count + " 語）: " + string.Join("、", only.Take(10).Select(Shorten)) +
                          (only.Count > 10 ? " ほか " + (only.Count - 10) + " 語" : "");
            if (origins.Words.Any(w => w.SpansLines && only.Contains(w.Text)))
                text += "\n行をまたぐ文字は1語として探しています。別々の語なら、検索欄で行を分けて探し直してください。";
            return text;
        }

        private const int ShownWordLength = 20;

        private static string Shorten(string word)
        {
            if (word.Length <= ShownWordLength) return word;
            int n = char.IsHighSurrogate(word[ShownWordLength - 1]) ? ShownWordLength - 1 : ShownWordLength;
            return word.Substring(0, n) + "…";
        }

        /// <summary>What was not searched for although it is under the chosen items; null when nothing was left out.</summary>
        public static string? LeftOut(int itemsWithoutText, int shortWords)
        {
            var notes = new List<string>();
            if (itemsWithoutText > 0)
                notes.Add("下に文字情報が無い箇所 " + itemsWithoutText + " 件の文字は探していません（スキャン画像・手書きなど）。目視で確かめてください。");
            if (shortWords > 0)
                notes.Add(CoveredText.MinLetters + " 文字に満たない語 " + shortWords + " つは探していません。");
            return notes.Count == 0 ? null : string.Join("\n", notes);
        }

        public static string Incomplete(int count) =>
            "「要確認」の " + count + " 件は、位置の分からない字があるため、黒塗りが足りないことがあります。拡大して確かめてください。";
    }
}
