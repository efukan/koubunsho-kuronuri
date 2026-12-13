using System;
using System.Collections.Generic;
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

        /// <summary>
        /// Treat the usual variant forms of name kanji as the same character (髙 = 高, 﨑 = 崎, 邊 = 辺 …) and ignore
        /// ideographic variation selectors (ARCHITECTURE §11.5). Applied to the page text and to the pattern alike.
        /// </summary>
        public bool FoldVariants = true;

        public TimeSpan RegexTimeout = TimeSpan.FromSeconds(2);
    }

    /// <summary>One search hit: a run of characters on one page and the rectangles that cover it.</summary>
    public sealed class TextHit
    {
        public TextHit(int page, int first, int last, string preview, IReadOnlyList<RectShape> rects, IReadOnlyList<string>? terms = null)
        {
            Page = page; First = first; Last = last; Preview = preview; Rects = rects; Terms = terms;
        }

        /// <summary>The search terms that found this hit (multi-term search); null for a single search.</summary>
        public IReadOnlyList<string>? Terms { get; }

        /// <summary><see cref="Terms"/> joined by "、" for display; null for a single search.</summary>
        public string? Term => Terms == null ? null : string.Join("、", Terms);

        public int Page { get; }
        public int First { get; }
        public int Last { get; }
        public string Preview { get; }
        public IReadOnlyList<RectShape> Rects { get; }
    }

    /// <summary>Text search over <see cref="PageText"/> (ARCHITECTURE §11.5). Pure; no PDFium calls.</summary>
    public static class TextSearch
    {
        private const string DashClass = @"[-‐‑‒–—―−ー]";

        // Numbers as they appear in Japanese documents after NFKC: Arabic digits or kanji numerals.
        private const string KanjiNum = "[〇一二三四五六七八九十百千]";
        private const string DateNum = @"(?:\d{1,2}|[一二三四五六七八九十]{1,3})";
        private const string AddrNum = @"(?:\d{1,4}|" + KanjiNum + "{1,5})";
        private const string Era = "(?:明治|大正|昭和|平成|令和)";
        private static readonly string Dash = DashClass.Substring(1, DashClass.Length - 2);

        /// <summary>
        /// Japanese era dates: 「昭和45年3月12日」「平成元年」「令和6年10月」 and the short forms 「S45.3.12」「H7/1/17」「R6-4-1」.
        /// A year alone needs the era name and 年; the short forms need at least year and month (ARCHITECTURE §11.5).
        /// </summary>
        private static readonly string WarekiPattern =
            Era + "(?:元|" + DateNum + ")年(?:" + DateNum + "月(?:" + DateNum + "日)?)?" +
            "|(?:" + Era + @"|(?<![a-z])[mtshr])\d{1,2}[" + Dash + @"./]\d{1,2}(?:[" + Dash + @"./]\d{1,2})?(?!\d)";

        /// <summary>
        /// Lot numbers of an address: 「3丁目4番5号」「三丁目12番地」「3丁目4-5」「123番地」「4番5号」. A bare 「1-2-3」 is not
        /// matched (it cannot be told from other numbers); the town name before the number is not part of the hit.
        /// </summary>
        private static readonly string AddressPattern =
            "(?<![0-9〇一二三四五六七八九十百千])(?:" +
            AddrNum + "丁目(?:" + AddrNum + "番地?(?:" + AddrNum + "号?)?|" + AddrNum + "[" + Dash + "]" + AddrNum + "(?:[" + Dash + "]" + AddrNum + ")?(?!\\d))?" +
            "|" + AddrNum + "番地(?:" + AddrNum + "号?)?" +
            "|" + AddrNum + "番" + AddrNum + "号" +
            ")";

        /// <summary>Fixed patterns, written for the normalized text (NFKC, lower case; whitespace removed by default).</summary>
        public static readonly IReadOnlyList<(string Name, string Pattern)> Presets = new[]
        {
            ("電話番号", @"(?<!\d)0\d{1,4}[" + DashClass.Substring(1, DashClass.Length - 2) + @"(]?\d{1,4}[" + DashClass.Substring(1, DashClass.Length - 2) + @")]?\d{3,4}(?!\d)"),
            ("メールアドレス", @"[a-z0-9._%+\-]+@[a-z0-9\-]+(\.[a-z0-9\-]+)*\.[a-z]{2,}"),
            ("郵便番号", @"(?<!\d)\d{3}" + DashClass + @"\d{4}(?!\d)"),
            ("12 桁の番号", @"(?<!\d)\d{4}" + DashClass + @"?\d{4}" + DashClass + @"?\d{4}(?!\d)"),
            ("和暦の日付", WarekiPattern),
            ("住所の番地", AddressPattern),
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

        /// <summary>
        /// Variant forms of kanji used in names and addresses, folded to the common form. Only pairs that are the same
        /// character in practice (old / variant forms); distinct characters such as 斎 and 斉 stay distinct.
        /// </summary>
        private static readonly Dictionary<string, string> Variants = BuildVariants(
            "髙高 﨑崎 嵜崎 碕崎 邊辺 邉辺 齋斎 齊斉 濵浜 濱浜 德徳 槗橋 𠮷吉 舘館 冨富 澤沢 廣広 國国 嶋島 嶌島 峯峰 淵渕 惠恵 榮栄 " +
            "曾曽 檜桧 眞真 實実 條条 藏蔵 豐豊 禮礼 壽寿 彌弥 傳伝 櫻桜 圓円 瀨瀬 黑黒 槇槙 增増 龜亀 淺浅 嶽岳 埜野 鷗鴎");

        private static Dictionary<string, string> BuildVariants(string pairs)
        {
            var d = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (string pair in pairs.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries))
            {
                // Each entry is "variant" + "common form"; the variant may be a surrogate pair (𠮷).
                var units = new List<string>();
                for (int i = 0; i < pair.Length; i++)
                    units.Add(char.IsHighSurrogate(pair[i]) && i + 1 < pair.Length ? pair.Substring(i++, 2) : pair[i].ToString());
                if (units.Count != 2 || units[0] == units[1]) continue;
                d[units[0]] = units[1];
            }
            return d;
        }

        private static bool IsVariationSelector(int cp) => (cp >= 0xFE00 && cp <= 0xFE0F) || (cp >= 0xE0100 && cp <= 0xE01EF);

        /// <summary>
        /// Folds variant kanji to their common form and removes variation selectors (葛󠄀 → 葛). Use after <see cref="Normalize"/>
        /// (NFKC already folds most compatibility ideographs). Safe on lone surrogates.
        /// </summary>
        public static string FoldVariants(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            StringBuilder? sb = null;
            for (int i = 0; i < s.Length; i++)
            {
                int len = char.IsHighSurrogate(s[i]) && i + 1 < s.Length && char.IsLowSurrogate(s[i + 1]) ? 2 : 1;
                int cp = len == 2 ? char.ConvertToUtf32(s[i], s[i + 1]) : s[i];
                string unit = s.Substring(i, len);
                string? repl = IsVariationSelector(cp) ? "" : Variants.TryGetValue(unit, out var v) ? v : null;
                if (repl != null && sb == null) sb = new StringBuilder(s, 0, i, s.Length);
                if (sb != null) sb.Append(repl ?? unit);
                i += len - 1;
            }
            return sb?.ToString() ?? s;
        }

        private static bool IsSpace(string c) => c.Length == 0 || c.All(char.IsWhiteSpace);

        /// <summary>The normalized page text and, for every UTF-16 unit of it, the index of the source character.</summary>
        public static (string Text, int[] Map) BuildIndex(PageText t, bool ignoreWhitespace, bool foldVariants = false)
        {
            var sb = new StringBuilder();
            var map = new List<int>();
            for (int i = 0; i < t.Count; i++)
            {
                string c = t.Chars[i];
                if (c.Length == 0 || (ignoreWhitespace && IsSpace(c))) continue;
                string n = Normalize(c);
                if (foldVariants) n = FoldVariants(n);
                if (n.Length == 0 || (ignoreWhitespace && IsSpace(n))) continue;
                sb.Append(n);
                for (int k = 0; k < n.Length; k++) map.Add(i);
            }
            return (sb.ToString(), map.ToArray());
        }

        public static string PreparePattern(string? pattern, TextSearchOptions o)
        {
            if (string.IsNullOrEmpty(pattern)) return "";
            // A regular expression is matched as written (except variant kanji in it, which are folded like the text).
            if (o.Regex) return o.FoldVariants ? FoldVariants(pattern!) : pattern!;
            string p = Normalize(pattern!);
            if (o.FoldVariants) p = FoldVariants(p);
            return o.IgnoreWhitespace ? new string(p.Where(ch => !char.IsWhiteSpace(ch)).ToArray()) : p;
        }

        /// <summary>
        /// Search terms from a list typed or pasted one per line (names from a list of people, etc.): trimmed, blank lines
        /// dropped, duplicates (after normalization) removed, original order kept.
        /// </summary>
        public static List<string> SplitTerms(string? text)
        {
            var terms = new List<string>();
            if (string.IsNullOrEmpty(text)) return terms;
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (string line in text!.Split(new[] { "\r\n", "\n", "\r" }, StringSplitOptions.None))
            {
                string term = line.Trim();
                if (term.Length == 0) continue;
                if (seen.Add(FoldVariants(Normalize(term)))) terms.Add(term);
            }
            return terms;
        }

        /// <exception cref="ArgumentException">Invalid regular expression.</exception>
        public static List<TextHit> Find(PageText t, string pattern, TextSearchOptions o)
        {
            var hits = new List<TextHit>();
            string p = PreparePattern(pattern, o);
            if (p.Length == 0 || t.Count == 0) return hits;
            var (text, map) = BuildIndex(t, o.IgnoreWhitespace, o.FoldVariants);
            if (text.Length == 0) return hits;
            foreach (var (s, e) in FindSpans(text, p, o)) AddHit(hits, t, map, s, e, null);
            return hits;
        }

        /// <summary>
        /// Several terms at once (ARCHITECTURE §11.5). Hits of different terms that overlap or touch become one hit, so the
        /// same characters are never covered twice; <see cref="TextHit.Term"/> names the terms found there.
        /// </summary>
        /// <exception cref="ArgumentException">Invalid regular expression in one of the terms.</exception>
        public static List<TextHit> FindAll(PageText t, IEnumerable<string> terms, TextSearchOptions o)
        {
            var hits = new List<TextHit>();
            if (t.Count == 0) return hits;
            var (text, map) = BuildIndex(t, o.IgnoreWhitespace, o.FoldVariants);
            if (text.Length == 0) return hits;
            var spans = new List<(int Start, int End, string Term)>();
            foreach (string term in terms)
            {
                string p = PreparePattern(term, o);
                if (p.Length == 0) continue;
                foreach (var (s, e) in FindSpans(text, p, o)) spans.Add((s, e, term));
            }
            spans.Sort((a, b) => a.Start != b.Start ? a.Start.CompareTo(b.Start) : b.End.CompareTo(a.End));
            int i = 0;
            while (i < spans.Count)
            {
                int start = spans[i].Start, end = spans[i].End;
                var names = new List<string> { spans[i].Term };
                for (i++; i < spans.Count && spans[i].Start <= end; i++)
                {
                    end = Math.Max(end, spans[i].End);
                    if (!names.Contains(spans[i].Term)) names.Add(spans[i].Term);
                }
                AddHit(hits, t, map, start, end, names);
            }
            return hits;
        }

        private static List<(int Start, int End)> FindSpans(string text, string p, TextSearchOptions o)
        {
            var spans = new List<(int Start, int End)>();
            if (o.Regex)
            {
                var rx = new Regex(p, RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, o.RegexTimeout);
                try
                {
                    for (var m = rx.Match(text); m.Success; m = m.NextMatch())
                        if (m.Length > 0) spans.Add((m.Index, m.Index + m.Length));
                }
                catch (RegexMatchTimeoutException) { /* keep what was found before the time limit */ }
            }
            else
            {
                for (int at = text.IndexOf(p, StringComparison.Ordinal); at >= 0; at = text.IndexOf(p, at + p.Length, StringComparison.Ordinal))
                    spans.Add((at, at + p.Length));
            }
            return spans;
        }

        private static void AddHit(List<TextHit> hits, PageText t, int[] map, int s, int e, IReadOnlyList<string>? terms)
        {
            int first = map[s], last = map[e - 1];
            var rects = TextRects.ForRange(t, first, last);
            if (rects.Count == 0) return;   // characters without boxes (e.g. hidden text with no geometry)
            string preview = (first > PreviewContext ? "…" : "") + t.Slice(first - PreviewContext, last + PreviewContext) + (last + PreviewContext < t.Count - 1 ? "…" : "");
            hits.Add(new TextHit(t.PageIndex, first, last, preview, rects, terms));
        }

        /// <summary>
        /// True when every rectangle of the hit is already covered by the given items (sampled on a 5 x 3 grid inside each
        /// rectangle). Used to mark hits as "済" in the search list.
        /// </summary>
        public static bool IsCovered(TextHit hit, IEnumerable<RedactionItem> items)
        {
            if (hit.Rects.Count == 0) return false;
            var shapes = items.Where(i => i.PageIndex == hit.Page).SelectMany(i => i.Shapes).ToList();
            if (shapes.Count == 0) return false;
            foreach (var r in hit.Rects)
                for (int iy = 0; iy < 3; iy++)
                    for (int ix = 0; ix < 5; ix++)
                    {
                        var p = new Point2(r.X + r.W * (ix + 0.5) / 5, r.Y + r.H * (iy + 0.5) / 3);
                        if (!shapes.Any(s => ShapeOps.Hit(s, p, 0))) return false;
                    }
            return true;
        }

        /// <summary>One item per hit (all rectangles of the hit in one item).</summary>
        public static RedactionItem ToItem(TextHit hit, Reason? reason) =>
            new RedactionItem(Guid.NewGuid(), hit.Page, hit.Rects.Cast<Shape>().ToList(), reason);
    }
}
