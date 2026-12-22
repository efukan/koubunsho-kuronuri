using System.IO;
using Kuronuri.Core.Export;
using Kuronuri.Core.Hybrid;
using Kuronuri.Core.Model;
using Kuronuri.Core.Pdfium;
using Xunit;

namespace Kuronuri.Core.Tests
{
    /// <summary>A review PDF (which holds the original) must not be saved where a disclosure PDF belongs.</summary>
    public class SaveTargetTests
    {
        private static StandardData D => StandardData.Instance;

        [Theory]
        [InlineData("通知_開示用.pdf", true)]
        [InlineData("通知_開示用 (2).pdf", true)]
        [InlineData("開示用資料.pdf", true)]
        [InlineData("通知_庁内確認用.pdf", false)]
        [InlineData("開示用資料_庁内確認用.pdf", false)]   // the default review name of an original called 開示用資料
        [InlineData("情報開示請求書.pdf", false)]
        public void DisclosureNamesAreRefusedForReviewFiles(string name, bool refused) =>
            Assert.Equal(refused, SaveTargets.IsDisclosureTarget(Path.Combine(TestDir.Make("targets-name"), name)));

        [Fact]
        public void AnExistingDisclosurePdfIsRefusedWhateverItsName()
        {
            string dir = TestDir.Make("targets-content");
            string final = Path.Combine(dir, "renamed.pdf"), plain = Path.Combine(dir, "plain.pdf");
            using (var fs = File.Create(final))
                Pdf.Run(() => { using var doc = PdfDoc.FromBytes(D.Td.Bytes); FinalExporter.Export(doc, D.Items, RedactionStyle.Black, fs, new FinalExportOptions()); });
            File.WriteAllBytes(plain, D.Td.Bytes);
            Assert.True(OutputVerifier.IsFinalOutput(final));
            Assert.True(SaveTargets.IsDisclosureTarget(final));
            Assert.False(SaveTargets.IsDisclosureTarget(plain));
            Assert.False(SaveTargets.IsDisclosureTarget(Path.Combine(dir, "not-there.pdf")));
        }

        [Fact]
        public void ReviewFilesAreRecognisedSoThatOverwritingThemIsConfirmed()
        {
            string dir = TestDir.Make("targets-review");
            string review = Path.Combine(dir, "renamed.pdf"), plain = Path.Combine(dir, "plain.pdf");
            File.WriteAllBytes(review, Pdf.Run(() => HybridWriter.Build(D.Td.Bytes, System.Text.Encoding.UTF8.GetBytes("{\"app\":\"kuronuri\"}"),
                D.Items, new HybridOptions { DrawText = false })));
            File.WriteAllBytes(plain, D.Td.Bytes);
            Assert.True(Pdf.Run(() => ReviewFile.IsReviewFile(review)));
            Assert.False(Pdf.Run(() => ReviewFile.IsReviewFile(plain)));
            Assert.False(Pdf.Run(() => OutputVerifier.IsFinalOutput(review)));
            Assert.True(SaveTargets.HasReviewName("通知_庁内確認用.pdf"));
            Assert.False(SaveTargets.HasReviewName("通知_庁内確認用_開示用.pdf"));
        }
    }
}
