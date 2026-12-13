using System.IO;
using System.Linq;
using System.Text;
using Kuronuri.Core.Export;
using Kuronuri.Core.Pdfium;
using Xunit;

namespace Kuronuri.Core.Tests
{
    /// <summary>M20 A1: pages the search cannot fully see are found when a document is opened (ARCHITECTURE §14).</summary>
    public class PageScanTests
    {
        /// <summary>Page 1: text + a link. Page 2: nothing (like a scan without text). Page 3: text + a comment + a popup. Page 4: a form field only.</summary>
        private static byte[] Build()
        {
            var ms = new MemoryStream();
            var w = new MiniPdfWriter(ms);
            int catalog = w.Reserve(), pagesObj = w.Reserve(), font = w.Reserve();
            w.WriteObject(font, "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>");
            var kids = new StringBuilder();
            string[] contents = { "BT /F1 12 Tf 72 770 Td (Hello) Tj ET", "", "BT /F1 12 Tf 72 770 Td (Commented) Tj ET", "" };
            for (int i = 0; i < 4; i++)
            {
                int cont = w.Reserve(), pg = w.Reserve();
                w.WriteStream(cont, "", MiniPdfWriter.Latin1.GetBytes(contents[i]));
                string annots = "";
                if (i == 0)
                {
                    int a = w.Reserve();
                    w.WriteObject(a, "<< /Type /Annot /Subtype /Link /Rect [72 760 120 780] /Border [0 0 0] >>");
                    annots = " /Annots [" + a + " 0 R]";
                }
                else if (i == 2)
                {
                    int a = w.Reserve(), pop = w.Reserve();
                    w.WriteObject(a, "<< /Type /Annot /Subtype /Text /Rect [300 700 320 720] /Contents (NOTE) /Popup " + pop + " 0 R >>");
                    w.WriteObject(pop, "<< /Type /Annot /Subtype /Popup /Rect [320 600 500 720] /Parent " + a + " 0 R >>");
                    annots = " /Annots [" + a + " 0 R " + pop + " 0 R]";
                }
                else if (i == 3)
                {
                    int a = w.Reserve();
                    w.WriteObject(a, "<< /Type /Annot /Subtype /Widget /FT /Tx /T (name) /V (FIELD) /Rect [72 700 300 720] >>");
                    annots = " /Annots [" + a + " 0 R]";
                }
                w.WriteObject(pg, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Resources << /Font << /F1 " + font + " 0 R >> >> /Contents " + cont + " 0 R" + annots + " >>");
                kids.Append(kids.Length == 0 ? "" : " ").Append(pg).Append(" 0 R");
            }
            w.WriteObject(pagesObj, "<< /Type /Pages /Count 4 /Kids [" + kids + "] >>");
            w.WriteObject(catalog, "<< /Type /Catalog /Pages 2 0 R >>");
            w.Finish(catalog);
            return ms.ToArray();
        }

        [Fact]
        public void FindsPagesWithoutTextWithAnnotationsAndWithFormFields()
        {
            var facts = Pdf.Run(() =>
            {
                using var doc = PdfDoc.FromBytes(Build());
                return PageScan.ReadAll(doc);
            });
            Assert.Equal(new[] { true, false, true, false }, facts.Select(f => f.HasText));
            Assert.Equal(new[] { false, false, true, false }, facts.Select(f => f.HasAnnotations));   // links and popups do not count
            Assert.Equal(new[] { false, false, false, true }, facts.Select(f => f.HasFormFields));
        }

        [Fact]
        public void StandardTestPdfHasTextEverywhereAndOneAnnotatedPage()
        {
            var facts = Pdf.Run(() =>
            {
                using var doc = PdfDoc.FromBytes(StandardData.Instance.Td.Bytes);
                return PageScan.ReadAll(doc);
            });
            Assert.All(facts, f => Assert.True(f.HasText));
            Assert.Equal(new[] { true, false, false, false, false }, facts.Select(f => f.HasAnnotations));
        }
    }
}
