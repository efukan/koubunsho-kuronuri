using System;
using System.Collections.Generic;
using System.Linq;
using Kuronuri.Core.Model;

namespace Kuronuri.Core.Text
{
    /// <summary>A word read from under a redaction item. Document content: memory only (ARCHITECTURE §13).</summary>
    public sealed class CoveredWord
    {
        public CoveredWord(string text, bool spansLines) { Text = text; SpansLines = spansLines; }

        /// <summary>As written in the document, without line breaks and control characters.</summary>
        public string Text { get; }
        /// <summary>Joined over a line end: it may be several words painted by one shape (a list of names).</summary>
        public bool SpansLines { get; }
    }

    /// <summary>What <see cref="CoveredText.Read"/> found under one item.</summary>
    public sealed class CoveredWords
    {
        public CoveredWords(IReadOnlyList<CoveredWord> words, int tooShort, bool hasText) { Words = words; TooShort = tooShort; HasText = hasText; }

        /// <summary>In text order.</summary>
        public IReadOnlyList<CoveredWord> Words { get; }
        /// <summary>Number of words left out because they have fewer than <see cref="CoveredText.MinLetters"/> letters.</summary>
        public int TooShort { get; }
        /// <summary>False when no character lies under the item (an image, handwriting).</summary>
        public bool HasText { get; }
    }

    /// <summary>
    /// Reads the words under a redaction item, to look for them elsewhere (ARCHITECTURE §11.5).
    /// Pure: no PDFium calls, nothing is written anywhere.
    /// </summary>
    public static class CoveredText
    {
        /// <summary>Shorter words would match all over the document.</summary>
        public const int MinLetters = 2;
        /// <summary>Characters this many times their own size apart belong to different words, as in <see cref="TextRects.SameLine"/>.</summary>
        private const double ApartFactor = 2;

        public static CoveredWords Read(PageText t, RedactionItem item)
        {
            var words = new List<CoveredWord>();
            int tooShort = 0;
            bool hasText = false;

            var run = new List<string>();       // the word being collected, one entry per character with its marks
            var pending = new List<string>();   // spaces and characters without a box, kept only when the word goes on
            BoxD previous = default;
            Direction direction = Direction.Unknown;
            bool spansLines = false;

            void Close()
            {
                if (run.Count > 0)
                {
                    int first = run.FindIndex(c => !IsEdge(c)), last = run.FindLastIndex(c => !IsEdge(c));
                    var core = first < 0 ? new List<string>() : run.GetRange(first, last - first + 1);
                    if (core.Count(IsLetter) >= MinLetters) words.Add(new CoveredWord(string.Concat(core), spansLines));
                    else tooShort++;
                }
                run.Clear(); pending.Clear();
                direction = Direction.Unknown;
                spansLines = false;
            }

            for (int i = 0; i < t.Count; i++)
            {
                string c = t.Chars[i];
                if (c.Length == 0 || IsBreakOrControl(c)) continue;
                var box = t.Boxes[i];
                while (i + 1 < t.Count && TextSearch.JoinsPrevious(t.Chars[i + 1])) c += t.Chars[++i];
                if (TextSearch.IsSpace(c) || !PageText.HasBox(box))
                {
                    if (run.Count > 0) pending.Add(c);
                    continue;
                }
                var centre = Centre(box);
                if (!item.Shapes.Any(s => ShapeOps.Hit(s, centre, 0))) { Close(); continue; }
                hasText = true;
                if (run.Count > 0)
                {
                    // Characters without a box in between take up the gap: it does not separate words.
                    bool bridged = pending.Any(x => !TextSearch.IsSpace(x));
                    if (TextRects.SameLine(previous, box))
                    {
                        if (direction == Direction.Unknown) direction = SameRow(previous, box) ? Direction.Horizontal : Direction.Vertical;
                    }
                    else if (!bridged && Apart(previous, box, direction)) Close();
                    else if (!bridged || !SameRow(previous, box)) spansLines = true;
                }
                run.AddRange(pending);
                pending.Clear();
                run.Add(c);
                previous = box;
            }
            Close();
            return new CoveredWords(words, tooShort, hasText);
        }

        /// <summary>
        /// True when every character of the hit lies (by its centre) under the given items: it is the place the words were
        /// read from. Unlike <see cref="TextSearch.IsCovered"/> this does not tell that the characters are fully painted.
        /// </summary>
        public static bool IsUnder(TextHit hit, IEnumerable<RedactionItem> items)
        {
            if (hit.CharBoxes.Count == 0) return false;
            var shapes = items.Where(i => i.PageIndex == hit.Page).SelectMany(i => i.Shapes).ToList();
            return shapes.Count > 0 && hit.CharBoxes.All(b => { var p = Centre(b); return shapes.Any(s => ShapeOps.Hit(s, p, 0)); });
        }

        private enum Direction { Unknown, Horizontal, Vertical }

        private static Point2 Centre(BoxD b) => new Point2((b.L + b.R) / 2, (b.T + b.B) / 2);

        private static bool SameRow(BoxD a, BoxD b) => Math.Min(a.B, b.B) - Math.Max(a.T, b.T) >= 0.5 * Math.Min(a.H, b.H);

        private static bool SameColumn(BoxD a, BoxD b) => Math.Min(a.R, b.R) - Math.Max(a.L, b.L) >= 0.5 * Math.Min(a.W, b.W);

        /// <summary>For two characters that are not <see cref="TextRects.SameLine"/>: far apart, or just a line end between them?</summary>
        private static bool Apart(BoxD a, BoxD b, Direction direction)
        {
            // On one row (column) and yet not the same line: the gap within the row is too wide.
            if (direction != Direction.Vertical && SameRow(a, b)) return true;
            if (direction != Direction.Horizontal && SameColumn(a, b)) return true;
            bool rowsApart = Math.Max(a.T, b.T) - Math.Min(a.B, b.B) >= ApartFactor * Math.Max(a.H, b.H);
            bool columnsApart = Math.Max(a.L, b.L) - Math.Min(a.R, b.R) >= ApartFactor * Math.Max(a.W, b.W);
            return direction switch
            {
                Direction.Horizontal => rowsApart,
                Direction.Vertical => columnsApart,
                _ => rowsApart && columnsApart,   // a line of one character does not tell its direction
            };
        }

        private static bool IsBreakOrControl(string c)
        {
            var cat = char.GetUnicodeCategory(c[0]);
            return cat == System.Globalization.UnicodeCategory.Control && c != "\t" || cat == System.Globalization.UnicodeCategory.LineSeparator ||
                   cat == System.Globalization.UnicodeCategory.ParagraphSeparator;
        }

        /// <summary>Dropped from both ends of a word: "（山田" would not match where there is no bracket.</summary>
        private static bool IsEdge(string c) => TextSearch.IsSpace(c) || char.IsPunctuation(c, 0);

        private static bool IsLetter(string c) => !IsEdge(c) && !char.IsSymbol(c, 0);
    }

    /// <summary>
    /// The words of one "find elsewhere" search and the items they were read from (ARCHITECTURE §11.5). Memory only.
    /// </summary>
    public sealed class SearchOrigins
    {
        private readonly List<CoveredWord> _words = new List<CoveredWord>();
        private readonly Dictionary<string, List<RedactionItem>> _items = new Dictionary<string, List<RedactionItem>>(StringComparer.Ordinal);

        public void Add(CoveredWord word, RedactionItem item)
        {
            if (!_items.TryGetValue(word.Text, out var from))
            {
                _items.Add(word.Text, from = new List<RedactionItem>());
                _words.Add(word);
            }
            if (from.All(i => i.Id != item.Id)) from.Add(item);
        }

        /// <summary>Without duplicates, in the order added.</summary>
        public IReadOnlyList<CoveredWord> Words => _words;

        /// <summary>Whether a term of the search box is one of the words, unchanged.</summary>
        public bool Has(string term) => _items.ContainsKey(term);

        /// <summary>The items the words were read from, as they are now; deleted ones are left out.</summary>
        public List<RedactionItem> Current(Func<Guid, RedactionItem?> find) =>
            _items.Values.SelectMany(l => l).Select(i => i.Id).Distinct().Select(find).Where(i => i != null).Select(i => i!).ToList();

        /// <summary>
        /// The reason for a hit of the given terms: that of the items the longest term was read from, as it is now (as it was
        /// at the search when the item is gone). A term that is not one of the words counts as <paramref name="current"/>.
        /// Null (not set) when they do not agree: a reason must not be guessed.
        /// </summary>
        public Reason? ReasonFor(IEnumerable<string> terms, Func<Guid, RedactionItem?> find, Reason? current)
        {
            var o = new TextSearchOptions();   // length without spaces, so that "山田　太郎" is as long as "山田太郎"
            var longest = terms.GroupBy(x => TextSearch.PreparePattern(x, o).Length).OrderByDescending(g => g.Key).FirstOrDefault();
            if (longest == null) return current;
            var reasons = longest.SelectMany(term => _items.TryGetValue(term, out var from)
                ? from.Select(i => (find(i.Id) ?? i).Reason) : new[] { current }).Distinct().ToList();
            return reasons.Count == 1 ? reasons[0] : null;
        }
    }
}
