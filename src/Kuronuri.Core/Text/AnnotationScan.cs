using System;
using System.Collections.Generic;
using System.Linq;
using N = Kuronuri.Core.Pdfium.PdfiumNative;

namespace Kuronuri.Core.Text
{
    /// <summary>What a page carries outside its content stream (ARCHITECTURE §11.5).</summary>
    [Flags]
    public enum PageAnnotKinds
    {
        None = 0,
        /// <summary>Comments, stamps, ink, shapes and other annotations (not links or pop-ups).</summary>
        Markup = 1,
        /// <summary>Form fields (widget annotations), drawn with FPDF_FFLDraw.</summary>
        FormField = 2,
    }

    /// <summary>
    /// Finds annotations and form fields (ARCHITECTURE §11.5). Both are drawn on screen, in the final output and in
    /// print (<c>FPDF_ANNOT</c> plus <c>FPDF_FFLDraw</c>), but the text API reads only the page content, so text
    /// written in them is never found by search. The app tells the user where they are.
    /// Only kinds and page numbers are kept; the contents are never read.
    /// </summary>
    public static class AnnotationScan
    {
        /// <summary>Worker thread. Kinds of annotation on a loaded page.</summary>
        public static PageAnnotKinds Scan(IntPtr page)
        {
            var kinds = PageAnnotKinds.None;
            int n = N.FPDFPage_GetAnnotCount(page);
            for (int i = 0; i < n; i++)
            {
                IntPtr a = N.FPDFPage_GetAnnot(page, i);
                if (a == IntPtr.Zero) continue;
                try
                {
                    int subtype = N.FPDFAnnot_GetSubtype(a);
                    if (subtype == N.FPDF_ANNOT_LINK || subtype == N.FPDF_ANNOT_POPUP) continue;
                    if ((N.FPDFAnnot_GetFlags(a) & N.FPDF_ANNOT_FLAG_HIDDEN) != 0) continue;
                    kinds |= subtype == N.FPDF_ANNOT_WIDGET || subtype == N.FPDF_ANNOT_XFAWIDGET ? PageAnnotKinds.FormField : PageAnnotKinds.Markup;
                }
                finally { N.FPDFPage_CloseAnnot(a); }
            }
            return kinds;
        }

        /// <summary>
        /// The sentence for the open-time notice, or null when no output page has annotations. <paramref name="kinds"/> is
        /// indexed by original page; <paramref name="viewOf"/> maps it to the displayed position and
        /// <paramref name="excluded"/> drops pages that are not output.
        /// </summary>
        public static string? Describe(IReadOnlyList<PageAnnotKinds> kinds, Func<int, int> viewOf, Func<int, bool> excluded)
        {
            var pages = Pages(kinds, viewOf, excluded);
            if (pages.Count == 0) return null;
            var all = PageAnnotKinds.None;
            for (int b = 0; b < kinds.Count; b++) if (!excluded(b)) all |= kinds[b];
            return Name(all) + "が " + Export.ExportPreflight.FormatPages(pages) + " ページにあります。" +
                   "画面と開示用PDFには写りますが、そこに書かれた文字は検索では見つかりません。目視で確認してください。";
        }

        /// <summary>What to call the kinds present ("注釈（コメント・スタンプなど）" / "フォームの入力欄" / both).</summary>
        public static string Name(PageAnnotKinds all) =>
            all == (PageAnnotKinds.Markup | PageAnnotKinds.FormField) ? "注釈（コメント・スタンプなど）とフォームの入力欄"
            : all == PageAnnotKinds.FormField ? "フォームの入力欄"
            : "注釈（コメント・スタンプなど）";

        /// <summary>Displayed page numbers (1-based, sorted) of output pages that have annotations or form fields.</summary>
        public static List<int> Pages(IReadOnlyList<PageAnnotKinds> kinds, Func<int, int> viewOf, Func<int, bool> excluded) =>
            Enumerable.Range(0, kinds.Count).Where(b => kinds[b] != PageAnnotKinds.None && !excluded(b)).Select(b => viewOf(b) + 1).OrderBy(p => p).ToList();
    }
}
