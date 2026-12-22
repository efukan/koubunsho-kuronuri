using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Kuronuri.Core.Export;
using Kuronuri.Core.Model;

namespace Kuronuri.Core.Text
{
    /// <summary>A run of characters on one line that are painted only in part.</summary>
    public sealed class PartialSpot
    {
        public PartialSpot(int page, int viewPage, int first, int last, BoxD box, IReadOnlyList<Guid> itemIds)
        {
            Page = page; ViewPage = viewPage; First = first; Last = last; Box = box; ItemIds = itemIds;
        }

        /// <summary>Original page index.</summary>
        public int Page { get; }
        /// <summary>Position of the page as shown (0-based).</summary>
        public int ViewPage { get; }
        /// <summary>First and last character (indexes into the <see cref="PageText"/>).</summary>
        public int First { get; }
        public int Last { get; }
        /// <summary>The glyph boxes of the characters, in display page coordinates of the original page.</summary>
        public BoxD Box { get; }
        /// <summary>The items that paint some of these characters.</summary>
        public IReadOnlyList<Guid> ItemIds { get; }
    }

    /// <summary>The result of <see cref="PartialPaint.Check"/>. Holds positions and counts only, no text.</summary>
    public sealed class PartialPaintReport
    {
        public PartialPaintReport(IReadOnlyList<PartialSpot> spots, IReadOnlyList<int> noTextPages, int uncheckedItems, int checkedItems)
        {
            Spots = spots; NoTextPages = noTextPages; UncheckedItems = uncheckedItems; CheckedItems = checkedItems;
        }

        /// <summary>In page order as shown, and in text order within a page.</summary>
        public IReadOnlyList<PartialSpot> Spots { get; }
        /// <summary>Pages (as shown, 1-based) that have items but no characters: they cannot be checked.</summary>
        public IReadOnlyList<int> NoTextPages { get; }
        /// <summary>Items on pages with text that have no character under them: nothing tells what they cover.</summary>
        public int UncheckedItems { get; }
        /// <summary>Items with at least one character under them.</summary>
        public int CheckedItems { get; }

        /// <summary>False when no page of the disclosure PDF has an item: there is nothing to say.</summary>
        public bool HasTargets => CheckedItems + UncheckedItems + NoTextPages.Count > 0;

        /// <summary>Pages (as shown, 1-based) that have a spot.</summary>
        public List<int> SpotPages => Spots.Select(s => s.ViewPage + 1).Distinct().ToList();

        /// <summary>The spots and what could not be checked, for the screen shown before a disclosure PDF is created.</summary>
        public string Describe()
        {
            var lines = new List<string>
            {
                Spots.Count > 0 ? Spots.Count + " か所（" + ExportPreflight.FormatPages(SpotPages) + " ページ）"
                    : CheckedItems > 0 ? "見つかりません" : "調べられる箇所がありません",
            };
            if (NoTextPages.Count > 0)
                lines.Add("文字情報の無い " + NoTextPages.Count + " ページ（" + ExportPreflight.FormatPages(NoTextPages) + "）は調べていません");
            if (UncheckedItems > 0)
                lines.Add("下に文字が見つからない箇所 " + UncheckedItems + " 件は調べていません");
            return string.Join("\n", lines);
        }

        /// <summary>
        /// The index of the spot after (dir &gt; 0) or before the one last shown, going round at the ends; -1 when there is none.
        /// The position is kept as page and character, so that it still works after that spot has been fixed.
        /// </summary>
        public int NextIndex((int ViewPage, int First)? from, int dir)
        {
            if (Spots.Count == 0) return -1;
            if (from is not (int page, int first)) return dir > 0 ? 0 : Spots.Count - 1;
            if (dir > 0)
            {
                for (int i = 0; i < Spots.Count; i++)
                    if (Spots[i].ViewPage > page || (Spots[i].ViewPage == page && Spots[i].First > first)) return i;
                return 0;
            }
            for (int i = Spots.Count - 1; i >= 0; i--)
                if (Spots[i].ViewPage < page || (Spots[i].ViewPage == page && Spots[i].First < first)) return i;
            return Spots.Count - 1;
        }
    }

    /// <summary>
    /// Finds characters that the items paint only in part, so that a piece of them can still be read (ARCHITECTURE §11.8).
    /// Pure: no PDFium calls, nothing is written anywhere.
    /// </summary>
    public static class PartialPaint
    {
        /// <summary>The glyph box is divided into Grid x Grid cells and the centre of each is looked at.</summary>
        public const int Grid = 5;
        public const int Points = Grid * Grid;
        /// <summary>Fewer painted points than this is a character only grazed (or not painted); all of them is fully painted.</summary>
        public const int MinPartial = 6;

        /// <summary>Number of the points of the box that lie on any of the shapes.</summary>
        public static int CountPoints(BoxD box, IReadOnlyList<Shape> shapes)
        {
            int n = 0;
            for (int iy = 0; iy < Grid; iy++)
                for (int ix = 0; ix < Grid; ix++)
                {
                    var p = new Point2(box.L + box.W * (ix + 0.5) / Grid, box.T + box.H * (iy + 0.5) / Grid);
                    for (int k = 0; k < shapes.Count; k++)
                        if (ShapeOps.Hit(shapes[k], p, 0)) { n++; break; }
                }
            return n;
        }

        /// <summary>The original pages whose text <see cref="Check"/> asks for: output pages with items, as shown.</summary>
        public static List<int> PagesToRead(IReadOnlyList<RedactionItem> items, PageLayout layout) =>
            items.Select(i => i.PageIndex).Distinct().Where(p => !layout.IsExcluded(p)).OrderBy(layout.ViewOf).ToList();

        public static PartialPaintReport Check(IReadOnlyList<RedactionItem> items, PageLayout layout, Func<int, PageText> textOf)
        {
            var spots = new List<PartialSpot>();
            var noText = new List<int>();
            int uncheckedItems = 0, checkedItems = 0;
            foreach (int page in PagesToRead(items, layout))
            {
                var onPage = items.Where(i => i.PageIndex == page).ToList();
                if (!CheckPage(textOf(page), onPage, layout.ViewOf(page), spots, out int found)) noText.Add(layout.ViewOf(page) + 1);
                else { checkedItems += found; uncheckedItems += onPage.Count - found; }
            }
            return new PartialPaintReport(spots, noText, uncheckedItems, checkedItems);
        }

        /// <returns>false when the page has no characters at all.</returns>
        private static bool CheckPage(PageText t, List<RedactionItem> items, int viewPage, List<PartialSpot> spots, out int itemsOverText)
        {
            var shapes = items.SelectMany(i => i.Shapes.Select(s => (Item: i.Id, Shape: s, Bounds: ShapeOps.Box(s)))).ToList();
            var overText = new HashSet<Guid>();
            bool anyText = false;

            // The run being collected.
            int first = -1, last = -1;
            BoxD union = default, previous = default;
            var ids = new List<Guid>();
            void Close()
            {
                if (first >= 0) spots.Add(new PartialSpot(t.PageIndex, viewPage, first, last, union, ids.ToArray()));
                first = -1;
                ids.Clear();
            }

            for (int i = 0; i < t.Count; i++)
            {
                string c = t.Chars[i];
                if (!Shows(c)) continue;
                var g = t.GlyphBoxes[i];
                if (!PageText.HasBox(g)) continue;
                var box = new BoxD(Math.Max(0, g.L), Math.Max(0, g.T), Math.Min(t.Width, g.R), Math.Min(t.Height, g.B));
                if (!PageText.HasBox(box)) continue;   // outside the page: not in any output
                anyText = true;

                var near = shapes.Where(s => s.Bounds.Intersects(box)).ToList();
                int painted = near.Count == 0 ? 0 : CountPoints(box, near.Select(s => s.Shape).ToList());
                var painting = painted == 0 ? new List<Guid>()
                    : near.Where(s => CountPoints(box, new[] { s.Shape }) > 0).Select(s => s.Item).Distinct().ToList();
                overText.UnionWith(painting);

                // Punctuation and brackets tell nothing by a piece of them; they do not end a run either.
                if (char.IsPunctuation(c, 0)) continue;
                if (painted < MinPartial || painted >= Points) { Close(); continue; }

                var line = PageText.HasBox(t.Boxes[i]) ? t.Boxes[i] : box;
                if (first >= 0 && !TextRects.SameLine(previous, line)) Close();
                if (first < 0) { first = i; union = box; }
                else union = new BoxD(Math.Min(union.L, box.L), Math.Min(union.T, box.T), Math.Max(union.R, box.R), Math.Max(union.B, box.B));
                last = i;
                previous = line;
                foreach (var id in painting) if (!ids.Contains(id)) ids.Add(id);
            }
            Close();
            itemsOverText = overText.Count;
            return anyText;
        }

        /// <summary>A character that shows something: not a space, control or format character.</summary>
        private static bool Shows(string c)
        {
            if (c.Length == 0 || c.All(char.IsWhiteSpace)) return false;
            var cat = CharUnicodeInfo.GetUnicodeCategory(c, 0);
            return cat != UnicodeCategory.Control && cat != UnicodeCategory.Format && cat != UnicodeCategory.OtherNotAssigned;
        }
    }
}
