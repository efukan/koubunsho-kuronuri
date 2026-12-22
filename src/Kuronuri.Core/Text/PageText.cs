using System;
using System.Collections.Generic;
using System.Text;
using Kuronuri.Core.Geometry;
using Kuronuri.Core.Model;
using Kuronuri.Core.Pdfium;
using N = Kuronuri.Core.Pdfium.PdfiumNative;

namespace Kuronuri.Core.Text
{
    /// <summary>
    /// The characters of one page with their loose boxes in display page coordinates (ARCHITECTURE §11.5).
    /// Kept in memory only; never logged or written anywhere.
    /// </summary>
    public sealed class PageText
    {
        private PageText(int pageIndex, double width, double height, string[] chars, BoxD[] boxes, bool[]? invisible = null, BoxD[]? glyphBoxes = null)
        {
            PageIndex = pageIndex; Width = width; Height = height; Chars = chars; Boxes = boxes;
            GlyphBoxes = glyphBoxes ?? boxes;
            Invisible = invisible ?? new bool[chars.Length];
        }

        public int PageIndex { get; }
        public double Width { get; }
        public double Height { get; }

        /// <summary>Text of each character (one or two UTF-16 units).</summary>
        public IReadOnlyList<string> Chars { get; }

        /// <summary>Loose box of each character; an empty box (W or H &lt;= 0) for generated spaces / line breaks.</summary>
        public IReadOnlyList<BoxD> Boxes { get; }

        /// <summary>Box of the glyph itself (tight), empty as <see cref="Boxes"/> is. Only the check for half-painted
        /// characters uses it (§11.8); rectangles are made from the loose boxes.</summary>
        public IReadOnlyList<BoxD> GlyphBoxes { get; }

        /// <summary>Whether each character is not painted (OCR text over a scanned image): its box may be off.</summary>
        public IReadOnlyList<bool> Invisible { get; }

        public int Count => Chars.Count;

        public static bool HasBox(BoxD b) => b.W > 0 && b.H > 0;

        /// <summary>Worker thread only.</summary>
        public static PageText Read(PdfDoc doc, int pageIndex)
        {
            using (var page = doc.LoadPage(pageIndex))
            {
                var g = PageGeometry.FromPage(page.Handle);
                IntPtr tp = N.FPDFText_LoadPage(page.Handle);
                if (tp == IntPtr.Zero) return new PageText(pageIndex, g.Wd, g.Hd, new string[0], new BoxD[0]);
                try
                {
                    int n = Math.Max(0, N.FPDFText_CountChars(tp));
                    var chars = new List<string>(n);
                    var boxes = new List<BoxD>(n);
                    var invisible = new List<bool>(n);
                    var glyphs = new List<BoxD>(n);
                    for (int i = 0; i < n; i++)
                    {
                        uint code = N.FPDFText_GetUnicode(tp, i);
                        BoxD box = ReadCharBox(tp, i, g);
                        invisible.Add(InvisibleText.IsInvisible(tp, i));   // one entry per character added below
                        // Combine UTF-16 surrogate pairs (e.g. supplementary Kanji like 𠮷) into one valid character entry
                        // so Unicode normalization never sees a lone surrogate.
                        if (code >= 0xD800 && code <= 0xDBFF && i + 1 < n)
                        {
                            uint next = N.FPDFText_GetUnicode(tp, i + 1);
                            if (next >= 0xDC00 && next <= 0xDFFF)
                            {
                                BoxD nextBox = ReadCharBox(tp, i + 1, g);
                                chars.Add(new string(new[] { (char)code, (char)next }));
                                boxes.Add(UnionBoxes(box, nextBox));
                                glyphs.Add(UnionBoxes(ReadGlyphBox(tp, i, g), ReadGlyphBox(tp, i + 1, g)));
                                i++;
                                continue;
                            }
                        }
                        string ch = code == 0 ? ""
                            : (code >= 0xD800 && code <= 0xDFFF) ? ""   // drop unpaired surrogate
                            : code <= 0xFFFF ? ((char)code).ToString()
                            : code <= 0x10FFFF ? char.ConvertFromUtf32((int)code)
                            : "";
                        chars.Add(ch);
                        boxes.Add(box);
                        glyphs.Add(ReadGlyphBox(tp, i, g));
                    }
                    return new PageText(pageIndex, g.Wd, g.Hd, chars.ToArray(), boxes.ToArray(), invisible.ToArray(), glyphs.ToArray());
                }
                finally { N.FPDFText_ClosePage(tp); }
            }
        }

        private static BoxD ReadCharBox(IntPtr tp, int index, PageGeometry g)
        {
            if (N.FPDFText_IsGenerated(tp, index) == 1) return default;
            if (!N.FPDFText_GetLooseCharBox(tp, index, out var r)) return default;
            return ToDisplay(g, r.Left, r.Top, r.Right, r.Bottom);
        }

        private static BoxD ReadGlyphBox(IntPtr tp, int index, PageGeometry g)
        {
            if (N.FPDFText_IsGenerated(tp, index) == 1) return default;
            if (!N.FPDFText_GetCharBox(tp, index, out double left, out double right, out double bottom, out double top)) return default;
            return ToDisplay(g, left, top, right, bottom);
        }

        private static BoxD ToDisplay(PageGeometry g, double left, double top, double right, double bottom)
        {
            // User space -> display space through CoordMap (the only place that knows /Rotate).
            CoordMap.UserToDisplay(g, left, top, out double ax, out double ay);
            CoordMap.UserToDisplay(g, right, bottom, out double bx, out double by);
            var b = new BoxD(Math.Min(ax, bx), Math.Min(ay, by), Math.Max(ax, bx), Math.Max(ay, by));
            return HasBox(b) ? b : default;
        }

        private static BoxD UnionBoxes(BoxD a, BoxD b)
        {
            if (!HasBox(a)) return b;
            if (!HasBox(b)) return a;
            return new BoxD(Math.Min(a.L, b.L), Math.Min(a.T, b.T), Math.Max(a.R, b.R), Math.Max(a.B, b.B));
        }

        /// <summary>For tests: a page text built from explicit characters and boxes.</summary>
        public static PageText Create(int pageIndex, double width, double height, string[] chars, BoxD[] boxes, bool[]? invisible = null,
            BoxD[]? glyphBoxes = null) =>
            new PageText(pageIndex, width, height, chars, boxes, invisible, glyphBoxes);

        /// <summary>Index of the character under p (box grown by tolerance); the nearest centre wins. -1 when none.</summary>
        public int HitChar(Point2 p, double tolerance)
        {
            int best = -1; double bestD = double.MaxValue;
            for (int i = 0; i < Boxes.Count; i++)
            {
                var b = Boxes[i];
                if (!HasBox(b) || !b.Inflate(tolerance).Contains(p)) continue;
                double cx = (b.L + b.R) / 2 - p.X, cy = (b.T + b.B) / 2 - p.Y, d = cx * cx + cy * cy;
                if (d < bestD) { bestD = d; best = i; }
            }
            return best;
        }

        /// <summary>Text of [first, last] with line breaks flattened (for search result previews).</summary>
        public string Slice(int first, int last)
        {
            var sb = new StringBuilder();
            for (int i = Math.Max(0, first); i <= Math.Min(Count - 1, last); i++)
            {
                string c = Chars[i];
                sb.Append(c == "\r" || c == "\n" ? " " : c);
            }
            return sb.ToString();
        }
    }

    /// <summary>Rectangles that cover a run of characters, one per line (or column for vertical writing).</summary>
    public static class TextRects
    {
        public const double PaddingPt = 1;
        /// <summary>Padding where the text is not painted: the characters seen in the image may be a little elsewhere.</summary>
        public const double InvisiblePaddingPt = 3;

        public static List<RectShape> ForRange(PageText t, int first, int last, double padding = PaddingPt)
        {
            var groups = new List<BoxD>();
            var hidden = new List<bool>();   // per group: any character of it is not painted
            bool curHidden = false;
            BoxD? cur = null;
            BoxD prev = default;
            for (int i = Math.Max(0, first); i <= Math.Min(t.Count - 1, last); i++)
            {
                var b = t.Boxes[i];
                if (!PageText.HasBox(b)) continue;
                if (cur != null && SameLine(prev, b))
                {
                    cur = new BoxD(Math.Min(cur.Value.L, b.L), Math.Min(cur.Value.T, b.T), Math.Max(cur.Value.R, b.R), Math.Max(cur.Value.B, b.B));
                    curHidden |= t.Invisible[i];
                }
                else
                {
                    if (cur != null) { groups.Add(cur.Value); hidden.Add(curHidden); }
                    cur = b;
                    curHidden = t.Invisible[i];
                }
                prev = b;
            }
            if (cur != null) { groups.Add(cur.Value); hidden.Add(curHidden); }
            var rects = new List<RectShape>();
            for (int k = 0; k < groups.Count; k++)
            {
                var p = groups[k].Inflate(hidden[k] ? Math.Max(padding, InvisiblePaddingPt) : padding);
                double l = Math.Max(0, p.L), tt = Math.Max(0, p.T), r = Math.Min(t.Width, p.R), b = Math.Min(t.Height, p.B);
                if (r > l && b > tt) rects.Add(new RectShape(l, tt, r - l, b - tt));
            }
            return rects;
        }

        /// <summary>Neighbouring characters on the same horizontal line, or in the same vertical column.</summary>
        public static bool SameLine(BoxD a, BoxD b)
        {
            double vOverlap = Math.Min(a.B, b.B) - Math.Max(a.T, b.T);
            double hOverlap = Math.Min(a.R, b.R) - Math.Max(a.L, b.L);
            double minH = Math.Min(a.H, b.H), minW = Math.Min(a.W, b.W);
            double maxH = Math.Max(a.H, b.H), maxW = Math.Max(a.W, b.W);
            double hGap = Math.Max(0, Math.Max(a.L, b.L) - Math.Min(a.R, b.R));
            double vGap = Math.Max(0, Math.Max(a.T, b.T) - Math.Min(a.B, b.B));
            bool horizontal = vOverlap >= 0.5 * minH && hGap < 2 * maxH;
            bool vertical = hOverlap >= 0.5 * minW && vGap < 2 * maxW;
            return horizontal || vertical;
        }
    }
}
