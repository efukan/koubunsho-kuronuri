using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using Kuronuri.Core.Export;
using Kuronuri.Core.Pdfium;
using Kuronuri.Core.Text;
using Xunit;

namespace Kuronuri.Core.Tests
{
    /// <summary>
    /// The rectangles are built from PDFium's loose box, which comes from the font's metrics. These fonts understate them;
    /// PDFium 159.0.8152 still returns a box that holds the glyph. A newer PDFium that does not makes this test fail
    /// (then the rectangles have to take FPDFText_GetCharBox into account, ARCHITECTURE §11.5).
    /// </summary>
    public class CharBoxTests
    {
        [DllImport("pdfium")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool FPDFText_GetCharBox(IntPtr textPage, int index, out double left, out double right, out double bottom, out double top);

        private const double PageHeight = 842;

        [Theory]
        [InlineData(0, 0)]
        [InlineData(0, -200)]
        [InlineData(300, -100)]
        public void RectanglesHoldTheGlyphsWhenTheFontUnderstatesItsHeight(int ascent, int descent)
        {
            byte[] pdf = Build(ascent, descent);
            Pdf.Run(() =>
            {
                using var doc = PdfDoc.FromBytes(pdf);
                var text = PageText.Read(doc, 0);
                var rects = TextRects.ForRange(text, 0, text.Count - 1, padding: 0);
                using var page = doc.LoadPage(0);
                IntPtr tp = PdfiumNative.FPDFText_LoadPage(page.Handle);
                try
                {
                    for (int i = 0; i < text.Count; i++)
                    {
                        Assert.True(FPDFText_GetCharBox(tp, i, out double l, out double r, out double b, out double t));
                        const double e = 0.01;
                        Assert.True(rects.Any(x => x.X <= l + e && x.X + x.W >= r - e && x.Y <= PageHeight - t + e && x.Y + x.H >= PageHeight - b - e),
                            "glyph " + i + " sticks out");
                    }
                }
                finally { PdfiumNative.FPDFText_ClosePage(tp); }
            });
        }

        private static byte[] Build(int ascent, int descent)
        {
            var ms = new MemoryStream();
            var w = new MiniPdfWriter(ms);
            int catalog = w.Reserve(), pages = w.Reserve(), cont = w.Reserve(), pg = w.Reserve(), font = w.Reserve(), fd = w.Reserve();
            w.WriteStream(cont, "", MiniPdfWriter.Latin1.GetBytes("BT /F1 40 Tf 72 700 Td (Agjy1|W) Tj ET"));
            w.WriteObject(fd, "<< /Type /FontDescriptor /FontName /Helvetica /Flags 32 /FontBBox [0 -200 1000 900] /ItalicAngle 0 /Ascent " + ascent +
                " /Descent " + descent + " /CapHeight 700 /StemV 80 >>");
            w.WriteObject(font, "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /FontDescriptor " + fd + " 0 R >>");
            w.WriteObject(pg, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Resources << /Font << /F1 " + font + " 0 R >> >> /Contents " + cont + " 0 R >>");
            w.WriteObject(pages, "<< /Type /Pages /Count 1 /Kids [" + pg + " 0 R] >>");
            w.WriteObject(catalog, "<< /Type /Catalog /Pages 2 0 R >>");
            w.Finish(catalog);
            return ms.ToArray();
        }
    }
}
