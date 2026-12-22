using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Kuronuri.Core.Model;

namespace Kuronuri.Core.Text
{
    public sealed class TextSearchOptions
    {
        /// <summary>Spaces and line breaks are removed before matching (names split by a line break or "山田　太郎").</summary>
        public bool IgnoreWhitespace = true;

        /// <summary>The pattern is a .NET regular expression applied to the normalized text.</summary>
        public bool Regex;

        /// <summary>Kanji variants are folded to one representative before matching (髙→高, 﨑→崎; §11.5, <see cref="VariantFold"/>).</summary>
        public bool FoldVariants = true;

        public TimeSpan RegexTimeout = TimeSpan.FromSeconds(2);
    }

    /// <summary>One search hit: a run of characters on one page and the rectangles that cover it.</summary>
    public sealed class TextHit
    {
        public TextHit(int page, int first, int last, string preview, IReadOnlyList<RectShape> rects, IReadOnlyList<int>? terms = null,
            bool incomplete = false, IReadOnlyList<BoxD>? charBoxes = null)
        {
            Page = page; First = first; Last = last; Preview = preview; Rects = rects; Terms = terms ?? new[] { 0 };
            Incomplete = incomplete;
            CharBoxes = charBoxes ?? rects.Select(r => new BoxD(r.X, r.Y, r.X + r.W, r.Y + r.H)).ToArray();
        }

        public int Page { get; }
        public int First { get; }
        public int Last { get; }
        public string Preview { get; }
        public IReadOnlyList<RectShape> Rects { get; }
        /// <summary>Indexes (into the pattern list given to <see cref="TextSearch.FindAll"/>) of the terms that matched here; ascending.</summary>
        public IReadOnlyList<int> Terms { get; }
        /// <summary>Some character of the hit has no box, so the rectangles may not cover all of it.</summary>
        public bool Incomplete { get; }
        /// <summary>The boxes of the visible characters of the hit, within the page: what has to be painted.</summary>
        public IReadOnlyList<BoxD> CharBoxes { get; }
    }

    /// <summary>Text search over <see cref="PageText"/> (ARCHITECTURE §11.5). Pure; no PDFium calls.</summary>
    public static class TextSearch
    {
        private const string DashChars = @"-‐‑‒–—―−ー";   // '-' stays first so that it is literal inside a class
        private const string DashClass = "[" + DashChars + "]";

        /// <summary>Fixed patterns, written for the normalized text (NFKC, lower case; whitespace removed by default).</summary>
        public static readonly IReadOnlyList<(string Name, string Pattern)> Presets = new[]
        {
            // The area code may be in brackets: (0742)12-3456, 03(1234)5678.
            ("電話番号", @"(?<!\d)\(?0\d{1,4}[" + DashChars + @"()]?\d{1,4}[" + DashChars + @")]?\d{3,4}(?!\d)"),
            ("メールアドレス", @"[a-z0-9._%+\-]+@[a-z0-9\-]+(\.[a-z0-9\-]+)*\.[a-z]{2,}"),
            // Seven digits without a hyphen are a postal code only after 〒.
            ("郵便番号", @"(?<!\d)\d{3}" + DashClass + @"\d{4}(?!\d)|(?<=〒\s*)\d{7}(?!\d)"),
            ("12 桁の番号", @"(?<!\d)\d{4}" + DashClass + @"?\d{4}" + DashClass + @"?\d{4}(?!\d)"),
        };

        public const int PreviewContext = 12;

        /// <summary>NFKC + lower case, so that full-width / half-width and case do not matter. Safe on lone surrogates.</summary>
        public static string Normalize(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            try { return s.Normalize(NormalizationForm.FormKC).ToLowerInvariant(); }
            catch (ArgumentException)
            {
                // Strip unpaired UTF-16 surrogates so normalization never crashes search on malformed PDF text.
                var sb = new StringBuilder(s.Length);
                for (int i = 0; i < s.Length; i++)
                {
                    char c = s[i];
                    if (char.IsHighSurrogate(c))
                    {
                        if (i + 1 < s.Length && char.IsLowSurrogate(s[i + 1])) { sb.Append(c); sb.Append(s[++i]); }
                    }
                    else if (!char.IsLowSurrogate(c)) sb.Append(c);
                }
                return sb.Length == 0 ? "" : sb.ToString().Normalize(NormalizationForm.FormKC).ToLowerInvariant();
            }
        }

        internal static bool IsSpace(string c) => c.Length == 0 || c.All(char.IsWhiteSpace);

        /// <summary>Combining marks and the half-width (semi-)voiced sound marks: they belong to the character before them.</summary>
        internal static bool JoinsPrevious(string c)
        {
            if (c.Length == 0) return false;
            if (c[0] == '\uFF9E' || c[0] == '\uFF9F') return true;
            var cat = CharUnicodeInfo.GetUnicodeCategory(c, 0);
            return cat == UnicodeCategory.NonSpacingMark || cat == UnicodeCategory.SpacingCombiningMark || cat == UnicodeCategory.EnclosingMark;
        }

        /// <summary>A character that shows something but has no box: nothing tells where to paint it. Spaces, marks (which
        /// sit on the character before them) and control / format characters do not count.</summary>
        private static bool IsUnplaced(PageText t, int i)
        {
            string c = t.Chars[i];
            if (c.Length == 0 || IsSpace(c) || PageText.HasBox(t.Boxes[i]) || JoinsPrevious(c)) return false;
            var cat = CharUnicodeInfo.GetUnicodeCategory(c, 0);
            return cat != UnicodeCategory.Control && cat != UnicodeCategory.Format && cat != UnicodeCategory.OtherNotAssigned;
        }

        /// <summary>The normalized page text and, for every UTF-16 unit of it, the index of the source character it starts at.
        /// Variation selectors are always dropped; kanji variants are folded when <paramref name="foldVariants"/> is true.</summary>
        public static (string Text, int[] Map) BuildIndex(PageText t, bool ignoreWhitespace, bool foldVariants = true)
        {
            var (text, first, _) = BuildRanges(t, ignoreWhitespace, foldVariants);
            return (text, first);
        }

        /// <summary><see cref="BuildIndex"/> with the last source character as well: a character and the marks that follow
        /// it are normalized together (ﾀ + ﾞ → ダ), so one unit of the text can stand for several source characters.</summary>
        private static (string Text, int[] First, int[] Last) BuildRanges(PageText t, bool ignoreWhitespace, bool foldVariants)
        {
            var sb = new StringBuilder();
            var first = new List<int>();
            var last = new List<int>();
            for (int i = 0; i < t.Count; i++)
            {
                string c = t.Chars[i];
                if (c.Length == 0 || (ignoreWhitespace && IsSpace(c))) continue;
                int end = i;
                while (end + 1 < t.Count && JoinsPrevious(t.Chars[end + 1])) c += t.Chars[++end];
                string n = VariantFold.Fold(Normalize(c), foldVariants);
                if (n.Length > 0 && !(ignoreWhitespace && IsSpace(n)))
                {
                    sb.Append(n);
                    for (int k = 0; k < n.Length; k++) { first.Add(i); last.Add(end); }
                }
                i = end;
            }
            return (sb.ToString(), first.ToArray(), last.ToArray());
        }

        public static string PreparePattern(string? pattern, TextSearchOptions o)
        {
            if (string.IsNullOrEmpty(pattern)) return "";
            if (o.Regex) return VariantFold.Fold(pattern, o.FoldVariants);   // kanji never overlap regex syntax
            string p = VariantFold.Fold(Normalize(pattern!), o.FoldVariants);
            return o.IgnoreWhitespace ? new string(p.Where(ch => !char.IsWhiteSpace(ch)).ToArray()) : p;
        }

        /// <summary>
        /// The terms of a multi-line search box: one term per line, empty lines dropped, duplicates removed (first one kept).
        /// Plain terms are trimmed (trailing tabs pasted from a spreadsheet); regular expressions are kept as typed.
        /// </summary>
        public static List<string> SplitTerms(string? text, bool regex)
        {
            var terms = new List<string>();
            if (string.IsNullOrEmpty(text)) return terms;
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var line in text!.Split(new[] { "\r\n", "\n", "\r" }, StringSplitOptions.None))
            {
                if (line.Trim().Length == 0) continue;
                string term = regex ? line : line.Trim();
                if (seen.Add(term)) terms.Add(term);
            }
            return terms;
        }

        /// <exception cref="ArgumentException">Invalid regular expression.</exception>
        public static List<TextHit> Find(PageText t, string pattern, TextSearchOptions o) => FindAll(t, new[] { pattern }, o);

        /// <summary>
        /// Searches one page for several terms at once (§11.5). Hits of different terms (or of one term) that share a source
        /// character are merged into one hit, so that no character gets two items; <see cref="TextHit.Terms"/> tells which terms
        /// matched. Hits are in reading order (<see cref="TextHit.First"/>).
        /// </summary>
        /// <param name="unlocated">Receives the hits none of whose characters has a box (no rectangle can be made for them);
        /// they are not in the returned list, and the user has to be told about them.</param>
        /// <param name="timedOutPages">Receives the page (once) when a regular expression ran into the time limit on it: the
        /// rest of the page was not searched for that pattern, and the user has to be told.</param>
        /// <exception cref="ArgumentException">Invalid regular expression.</exception>
        public static List<TextHit> FindAll(PageText t, IReadOnlyList<string> patterns, TextSearchOptions o, ICollection<TextHit>? unlocated = null,
            ICollection<int>? timedOutPages = null)
        {
            var hits = new List<TextHit>();
            if (patterns == null || t.Count == 0) return hits;
            var prepared = patterns.Select(p => PreparePattern(p, o)).ToArray();
            if (prepared.All(p => p.Length == 0)) return hits;
            var (text, map, mapEnd) = BuildRanges(t, o.IgnoreWhitespace, o.FoldVariants);
            if (text.Length == 0) return hits;

            // Matches as ranges of source characters (inclusive), tagged with the term.
            var found = new List<(int First, int Last, int Term)>();
            for (int k = 0; k < prepared.Length; k++)
            {
                string p = prepared[k];
                if (p.Length == 0) continue;
                if (o.Regex)
                {
                    var rx = new Regex(p, RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, o.RegexTimeout);
                    try
                    {
                        for (var m = rx.Match(text); m.Success; m = m.NextMatch())
                            if (m.Length > 0) found.Add((map[m.Index], mapEnd[m.Index + m.Length - 1], k));
                    }
                    catch (RegexMatchTimeoutException)
                    {
                        // Keep what was found before the time limit.
                        if (timedOutPages != null && !timedOutPages.Contains(t.PageIndex)) timedOutPages.Add(t.PageIndex);
                    }
                }
                else
                {
                    for (int at = text.IndexOf(p, StringComparison.Ordinal); at >= 0; at = text.IndexOf(p, at + p.Length, StringComparison.Ordinal))
                        found.Add((map[at], mapEnd[at + p.Length - 1], k));
                }
            }
            if (found.Count == 0) return hits;

            // Merge overlapping ranges (adjacent ones stay separate, as repeated hits of one term do).
            found.Sort((a, b) => a.First != b.First ? a.First.CompareTo(b.First) : b.Last.CompareTo(a.Last));
            var merged = new List<(int First, int Last, SortedSet<int> Terms)>();
            foreach (var f in found)
            {
                if (merged.Count > 0 && f.First <= merged[merged.Count - 1].Last)
                {
                    var cur = merged[merged.Count - 1];
                    cur.Terms.Add(f.Term);
                    if (f.Last > cur.Last) merged[merged.Count - 1] = (cur.First, f.Last, cur.Terms);
                }
                else merged.Add((f.First, f.Last, new SortedSet<int> { f.Term }));
            }

            foreach (var (first, last, terms) in merged)
            {
                var rects = TextRects.ForRange(t, first, last);
                string preview = (first > PreviewContext ? "…" : "") + t.Slice(first - PreviewContext, last + PreviewContext) + (last + PreviewContext < t.Count - 1 ? "…" : "");
                var range = Enumerable.Range(first, last - first + 1);
                var charBoxes = range.Where(i => !IsSpace(t.Chars[i]) && PageText.HasBox(t.Boxes[i]))
                    // Unpainted text has to be covered with the same extra margin that painting it adds.
                    .Select(i => t.Invisible[i] ? t.Boxes[i].Inflate(TextRects.InvisiblePaddingPt - TextRects.PaddingPt) : t.Boxes[i])
                    .Select(b => new BoxD(Math.Max(0, b.L), Math.Max(0, b.T), Math.Min(t.Width, b.R), Math.Min(t.Height, b.B)))
                    .Where(PageText.HasBox).ToArray();
                var hit = new TextHit(t.PageIndex, first, last, preview, rects, terms.ToArray(), range.Any(i => IsUnplaced(t, i)), charBoxes);
                if (rects.Count > 0) hits.Add(hit);
                // Boxes that exist but lie outside the page give no rectangle either; such text is not in any output.
                else if (!range.Any(i => PageText.HasBox(t.Boxes[i]))) unlocated?.Add(hit);
            }
            return hits;
        }

        /// <summary>Largest distance between the points at which <see cref="IsCovered"/> looks.</summary>
        private const double CoverStepPt = 1.5;

        /// <summary>
        /// True when the box of every character of the hit is already covered by the given items. Used to mark hits as
        /// "済" in the search list, which also unselects them: each character is looked at on its own, close enough
        /// together that no character or part of one can be left out unnoticed.
        /// </summary>
        public static bool IsCovered(TextHit hit, IEnumerable<RedactionItem> items)
        {
            if (hit.Rects.Count == 0 || hit.Incomplete || hit.CharBoxes.Count == 0) return false;
            var shapes = items.Where(i => i.PageIndex == hit.Page).SelectMany(i => i.Shapes)
                .Select(s => (Shape: s, Bounds: ShapeOps.Box(s))).ToList();
            foreach (var box in hit.CharBoxes)
            {
                var near = shapes.Where(s => s.Bounds.Intersects(box)).Select(s => s.Shape).ToList();
                if (near.Count == 0) return false;
                // A little inside the box, so that a rectangle drawn exactly along the text counts.
                var inner = box.Inflate(-Math.Min(0.5, 0.1 * Math.Min(box.W, box.H)));
                if (near.Any(s => s is RectShape r && r.X <= inner.L && r.Y <= inner.T && r.X + r.W >= inner.R && r.Y + r.H >= inner.B))
                    continue;
                int nx = (int)Math.Ceiling(inner.W / CoverStepPt), ny = (int)Math.Ceiling(inner.H / CoverStepPt);
                for (int iy = 0; iy <= ny; iy++)
                    for (int ix = 0; ix <= nx; ix++)
                    {
                        var p = new Point2(inner.L + inner.W * ix / Math.Max(1, nx), inner.T + inner.H * iy / Math.Max(1, ny));
                        if (!near.Any(s => ShapeOps.Hit(s, p, 0))) return false;
                    }
            }
            return true;
        }

        /// <summary>One item per hit (all rectangles of the hit in one item).</summary>
        public static RedactionItem ToItem(TextHit hit, Reason? reason) =>
            new RedactionItem(Guid.NewGuid(), hit.Page, hit.Rects.Cast<Shape>().ToList(), reason);
    }
}
