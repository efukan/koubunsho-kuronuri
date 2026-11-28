using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Documents;
using Kuronuri.Core.Export;
using Kuronuri.Core.Model;
using Kuronuri.Core.Pdfium;
using Kuronuri.Core.Printing;
using Kuronuri.Core.Settings;
using Xunit;

namespace Kuronuri.Core.Tests
{
    /// <summary>Domain 4 regression &amp; adversarial tests: print layout/range/paginator, settings &amp; brush input parsing.</summary>
    public sealed class AdversarialDomain4Tests
    {
        [Theory]
        [InlineData(0, 100, 793.7, 1122.5)]
        [InlineData(-50, 100, 793.7, 1122.5)]
        [InlineData(double.NaN, 100, 793.7, 1122.5)]
        [InlineData(double.PositiveInfinity, 100, 793.7, 1122.5)]
        [InlineData(595, 842, 0, 1122.5)]
        [InlineData(595, 842, double.NaN, 1122.5)]
        [InlineData(595, 842, double.PositiveInfinity, 1122.5)]
        public void PrintLayout_Compute_NonFiniteOrNonPositiveInputs_ProduceFiniteTransform(double pw, double ph, double paperW, double paperH)
        {
            Size paper = paperW < 0 || paperH < 0 ? Size.Empty : new Size(paperW, paperH);
            var p = PrintLayout.Compute(pw, ph, paper, PrintFitMode.FitToPaper, autoRotate: true);
            var m = p.Transform.Value;
            Assert.False(double.IsNaN(m.M11) || double.IsInfinity(m.M11));
            Assert.False(double.IsNaN(m.M22) || double.IsInfinity(m.M22));
            Assert.False(double.IsNaN(m.OffsetX) || double.IsInfinity(m.OffsetX));
            Assert.False(double.IsNaN(m.OffsetY) || double.IsInfinity(m.OffsetY));
            Assert.False(double.IsNaN(p.Scale) || double.IsInfinity(p.Scale));
            Assert.False(p.Rotated);
        }

        [Fact]
        public void PrintLayout_Compute_EmptySizePaper_ProducesFiniteTransform()
        {
            var p = PrintLayout.Compute(595, 842, Size.Empty, PrintFitMode.ActualOrShrink, autoRotate: true);
            var m = p.Transform.Value;
            Assert.False(double.IsNaN(m.OffsetX) || double.IsInfinity(m.OffsetX));
            Assert.False(double.IsNaN(m.OffsetY) || double.IsInfinity(m.OffsetY));
            Assert.Equal(1.0, p.Scale);
        }

        [Fact]
        public void PrintPageRange_TryParse_AcceptsUnicodeMinusAndDashesAndRejectsMalformed()
        {
            // U+2212 minus, U+2011 non-breaking hyphen, U+2012 figure dash, full-width digits & commas
            Assert.True(PrintPageRange.TryParse("１\u2212３、５；７\u2011８, 9\u201210", 10, out var pages, out var err));
            Assert.Null(err);
            Assert.Equal(new[] { 0, 1, 2, 4, 6, 7, 8, 9 }, pages);

            Assert.False(PrintPageRange.TryParse("", 5, out _, out _));
            Assert.False(PrintPageRange.TryParse("1-3,", 5, out _, out _));
            Assert.False(PrintPageRange.TryParse("3-1", 5, out _, out _));
            Assert.False(PrintPageRange.TryParse("1-6", 5, out _, out _));
            Assert.False(PrintPageRange.TryParse("1", 0, out _, out _));
        }

        [Fact]
        public void PagePaginator_OutOfRangePageNumber_ReturnsMissing()
        {
            byte[] pdf = TestPdfFactory.Build(new[] { new TestPdfFactory.PageSpec(), new TestPdfFactory.PageSpec() }, withJunk: false).Bytes;
            var doc = Pdf.Run(() => PdfDoc.FromBytes(pdf));
            try
            {
                var pages = Pdf.Run(() => FinalExporter.ReadPageInfos(doc));
                var plan = OutputPlan.Identity(pages, Array.Empty<RedactionItem>());
                using (var pag = new RedactedPaginator(Pdf.Worker, doc, plan, RedactionStyle.Black, 150, new Size(793.7, 1122.5), pageIndices: null))
                {
                    Assert.Same(DocumentPage.Missing, pag.GetPage(-1));
                    Assert.Same(DocumentPage.Missing, pag.GetPage(2));
                    Assert.Equal(0, pag.Calls);
                }
            }
            finally { Pdf.Run(() => doc.Dispose()); }
        }

        [Fact]
        public void ReviewPaginator_StrokeGeometry_EmptyPoints_DoesNotThrow()
        {
            var g = ReviewPaginator.StrokeGeometry(new StrokeShape(new List<Point2>(), 4));
            Assert.True(g.IsFrozen);
            Assert.True(g.Bounds.IsEmpty);
        }

        [Theory]
        [InlineData("２．５ｍｍ", true, 2.5)]
        [InlineData("０。５", true, 0.5)]
        [InlineData("50", true, 50.0)]
        [InlineData("0.4", false, 0)]
        [InlineData("50.1", false, 0)]
        [InlineData("NaN", false, 0)]
        [InlineData("Infinity", false, 0)]
        [InlineData("-4", false, 0)]
        [InlineData("", false, 0)]
        public void ShapeOps_TryParseBrushMm_ValidatesFullWidthAndRejectsInvalid(string input, bool ok, double expected)
        {
            Assert.Equal(ok, ShapeOps.TryParseBrushMm(input, out double mm));
            if (ok) Assert.Equal(expected, mm, 3);
        }

        [Fact]
        public void AppSettings_Normalize_SanitizesCorruptValues()
        {
            var s = new AppSettings
            {
                ExportDpi = 999,
                PrintDpi = 12,
                JpegQuality = 999,
                DefaultStyle = "invalid",
                Theme = "neon",
                BrushWidthsMm = new List<double> { double.NaN, double.PositiveInfinity, -1, 0.1, 100 },
                Window = new WindowLayout { Left = double.NaN, Top = 0, Width = 800, Height = 600 },
            }.Normalize();

            Assert.Contains(s.ExportDpi, AppSettings.ExportDpiChoices);
            Assert.Contains(s.PrintDpi, AppSettings.PrintDpiChoices);
            Assert.InRange(s.JpegQuality, 50, 100);
            Assert.Equal("black", s.DefaultStyle);
            Assert.Equal("light", s.Theme);
            Assert.NotEmpty(s.BrushWidthsMm);
            Assert.All(s.BrushWidthsMm, w => Assert.InRange(w, 0.5, 50.0));
            Assert.Null(s.Window);
        }
    }
}
