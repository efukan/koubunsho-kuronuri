using System;
using System.Collections.Generic;
using System.Linq;
using N = Kuronuri.Core.Pdfium.PdfiumNative;

namespace Kuronuri.Core.Text
{
    /// <summary>
    /// Text that is in the page but not painted (render mode 3), mostly the OCR text a scanner lays over its image
    /// (ARCHITECTURE §11.5). Search and the text tool place their rectangles by it, which may be a few points away from
    /// the characters in the image, so the user is told. No text is kept.
    /// </summary>
    public static class InvisibleText
    {
        /// <summary>Worker thread. Whether the character at <paramref name="index"/> of a text page is not painted.</summary>
        internal static bool IsInvisible(IntPtr textPage, int index)
        {
            IntPtr obj = N.FPDFText_GetTextObject(textPage, index);
            return obj != IntPtr.Zero && N.FPDFTextObj_GetTextRenderMode(obj) == N.FPDF_TEXTRENDERMODE_INVISIBLE;
        }

        /// <summary>Forms inside forms deeper than this are not looked into.</summary>
        private const int MaxFormDepth = 16;

        /// <summary>Worker thread. True when a loaded page has any unpainted text object. One is enough: a scanned page
        /// often carries a painted stamp or page number besides its OCR text. The page objects are walked instead of
        /// reading the text, which costs far less when every page is looked at while opening a document.</summary>
        public static bool PageHas(IntPtr page)
        {
            int n = N.FPDFPage_CountObjects(page);
            for (int i = 0; i < n; i++)
                if (Has(N.FPDFPage_GetObject(page, i), 0)) return true;
            return false;
        }

        private static bool Has(IntPtr obj, int depth)
        {
            if (obj == IntPtr.Zero) return false;
            int type = N.FPDFPageObj_GetType(obj);
            if (type == N.FPDF_PAGEOBJ_TEXT) return N.FPDFTextObj_GetTextRenderMode(obj) == N.FPDF_TEXTRENDERMODE_INVISIBLE;
            if (type != N.FPDF_PAGEOBJ_FORM || depth >= MaxFormDepth) return false;
            int n = N.FPDFFormObj_CountObjects(obj);
            for (int i = 0; i < n; i++)
                if (Has(N.FPDFFormObj_GetObject(obj, (uint)i), depth + 1)) return true;
            return false;
        }

        /// <summary>Displayed page numbers (1-based, sorted) of output pages with unpainted text. <paramref name="has"/> is
        /// indexed by original page.</summary>
        public static List<int> Pages(IReadOnlyList<bool> has, Func<int, int> viewOf, Func<int, bool> excluded) =>
            Enumerable.Range(0, has.Count).Where(b => has[b] && !excluded(b)).Select(b => viewOf(b) + 1).OrderBy(p => p).ToList();

        /// <summary>The sentence for the open-time notice and the search result, or null when there are no such pages.</summary>
        public static string? Describe(IReadOnlyList<int> viewPages) =>
            viewPages.Count == 0 ? null
            : "見えない文字（スキャン画像に重ねた OCR の透明テキストなど）が " + Export.ExportPreflight.FormatPages(viewPages) + " ページにあります。" +
              "検索と「文字」の黒塗りはこの文字の位置に合わせるため、画像の字からずれることがあります。拡大して確かめてください。";
    }
}
