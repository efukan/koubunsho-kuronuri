using System;
using System.Collections.Generic;
using N = Kuronuri.Core.Pdfium.PdfiumNative;

namespace Kuronuri.Core.Pdfium
{
    /// <summary>What a page holds that the search cannot see (ARCHITECTURE §14, M20 A1).</summary>
    public readonly record struct PageFacts(bool HasText, bool HasAnnotations, bool HasFormFields);

    /// <summary>
    /// Looks at each page once when a document is opened, so the user can be told which pages need a careful look:
    /// pages with no text information (scans: search finds nothing there), pages with annotations (comments, stamps,
    /// drawings) and pages with form fields. Annotations and form fields are drawn into the disclosure PDF like the
    /// page itself, but their text is not in the page text, so search does not find it. Worker thread only.
    /// Reads nothing but counts; no text is kept.
    /// </summary>
    public static class PageScan
    {
        public static PageFacts Read(PdfPage page)
        {
            IntPtr h = page.Handle;
            bool hasText = false;
            IntPtr tp = N.FPDFText_LoadPage(h);
            if (tp != IntPtr.Zero)
            {
                try { hasText = N.FPDFText_CountChars(tp) > 0; }
                finally { N.FPDFText_ClosePage(tp); }
            }
            bool annots = false, fields = false;
            int n = Math.Max(0, N.FPDFPage_GetAnnotCount(h));
            for (int i = 0; i < n && !(annots && fields); i++)
            {
                IntPtr a = N.FPDFPage_GetAnnot(h, i);
                if (a == IntPtr.Zero) continue;
                try
                {
                    int sub = N.FPDFAnnot_GetSubtype(a);
                    if (sub == N.FPDF_ANNOT_WIDGET) fields = true;
                    else if (sub != N.FPDF_ANNOT_LINK && sub != N.FPDF_ANNOT_POPUP) annots = true;   // links draw nothing; popups belong to another annotation
                }
                finally { N.FPDFPage_CloseAnnot(a); }
            }
            return new PageFacts(hasText, annots, fields);
        }

        /// <summary>Every page of the document, in original page order.</summary>
        public static List<PageFacts> ReadAll(PdfDoc doc)
        {
            var list = new List<PageFacts>(Math.Max(0, doc.PageCount));
            for (int i = 0; i < doc.PageCount; i++)
                using (var p = doc.LoadPage(i)) list.Add(Read(p));
            return list;
        }
    }
}
