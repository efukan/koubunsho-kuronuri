using System;
using System.Collections.Generic;
using System.Linq;
using Kuronuri.Core.Editing;
using Kuronuri.Core.Export;
using Kuronuri.Core.Geometry;
using Kuronuri.Core.Hybrid;
using Kuronuri.Core.Model;
using Kuronuri.Core.Text;
using Xunit;

namespace Kuronuri.Core.Tests
{
    /// <summary>Adversarial coordinate, hybrid PDF, editing, and text-search integrity tests (Domain 3).</summary>
    public class AdversarialDomain3Tests
    {
        [Fact]
        public void AllSixteenOriginalAndUserRotationCombinationsCommuteWithCropBoxOffset()
        {
            // MediaBox / CropBox with non-zero origin [15, 25, 415, 625] -> base unrotated size 400 x 600.
            double x0 = 15, y0 = 25, x1 = 415, y1 = 625;
            double ux = 123.5, uy = 456.25;   // a point in PDF user space

            for (int origRot = 0; origRot < 4; origRot++)
            {
                double baseW = (origRot & 1) == 0 ? (x1 - x0) : (y1 - y0);
                double baseH = (origRot & 1) == 0 ? (y1 - y0) : (x1 - x0);
                var gBase = new PageGeometry(x0, y0, x1, y1, origRot, baseW, baseH);

                CoordMap.UserToDisplay(gBase, ux, uy, out double bx, out double by);
                double[] mBase = CoordMap.DisplayToUserMatrix(gBase);
                CoordMap.DisplayToUser(mBase, bx, by, out double rx, out double ry);
                Assert.Equal(ux, rx, 9);
                Assert.Equal(uy, ry, 9);

                for (int userRot = 0; userRot < 4; userRot++)
                {
                    var vp = CoordMap.ToView(userRot, baseW, baseH, new Point2(bx, by));
                    var back = CoordMap.FromView(userRot, baseW, baseH, vp);
                    Assert.Equal(bx, back.X, 9);
                    Assert.Equal(by, back.Y, 9);

                    // Combined /Rotate in HybridWriter must map view coordinates right back to the exact original (ux, uy).
                    var (vw, vh) = CoordMap.ViewSize(userRot, baseW, baseH);
                    var gCombined = new PageGeometry(x0, y0, x1, y1, (origRot + userRot) & 3, vw, vh);
                    double[] mCombined = CoordMap.DisplayToUserMatrix(gCombined);
                    CoordMap.DisplayToUser(mCombined, vp.X, vp.Y, out double cx, out double cy);
                    Assert.Equal(ux, cx, 9);
                    Assert.Equal(uy, cy, 9);
                }
            }
        }

        [Fact]
        public void MergeRespectsUserRotationForKeptIdAndInheritedReason()
        {
            var pages = new[] { new PageInfo(595, 842, 0) };
            var layout180 = PageLayout.Identity(1).Rotate(0, 2);   // upside down

            var topInBase = new RedactionItem(Guid.NewGuid(), 0, new Shape[] { new RectShape(10, 10, 50, 20) }, new Reason("2号", "法人等情報", ""));
            var bottomInBase = new RedactionItem(Guid.NewGuid(), 0, new Shape[] { new RectShape(10, 700, 50, 20) }, new Reason("1号", "個人情報", ""));

            var list = new ItemList();
            var undo = new UndoStack(list);
            undo.Execute(new AddItemCommand(topInBase));
            undo.Execute(new AddItemCommand(bottomInBase));

            // When rotated 180°, bottomInBase appears at the top of the screen -> it must keep its Id and Reason.
            var cmd = EditOps.Merge(new[] { topInBase, bottomInBase }, layout180, pages);
            undo.Execute(cmd);
            Assert.Single(list.Items);
            Assert.Equal(bottomInBase.Id, list.Items[0].Id);
            Assert.Equal("1号", list.Items[0].Reason!.Code);
        }

        [Fact]
        public void MergeRejectsDuplicateItemsAndBulkOpsDeduplicate()
        {
            var a = new RedactionItem(Guid.NewGuid(), 0, new Shape[] { new RectShape(10, 10, 20, 20) }, null);
            Assert.False(EditOps.CanMerge(new[] { a, a }));
            Assert.Throws<InvalidOperationException>(() => EditOps.Merge(new[] { a, a }));

            var list = new ItemList();
            var undo = new UndoStack(list);
            undo.Execute(new AddItemCommand(a));
            // Duplicate items in Delete / MoveMany / SetReason must not throw.
            undo.Execute(EditOps.MoveMany(new[] { a, a }, 5, 5)!);
            Assert.Equal(15, ((RectShape)list.Items[0].Shapes[0]).X);
            undo.Execute(EditOps.SetReason(new[] { list.Items[0], list.Items[0] }, new Reason("1号", "個人情報", ""))!);
            undo.Execute(EditOps.Delete(new[] { list.Items[0], list.Items[0] })!);
            Assert.Empty(list.Items);
        }

        [Fact]
        public void ClampDeltaDoesNotTeleportOverhangingOrOversizedStroke()
        {
            // Wide stroke centered at x=5 with width 30 -> Bounds.L = -10, Bounds.R = 20 (overhangs left edge).
            var leftOverhang = new RedactionItem(Guid.NewGuid(), 0, new Shape[] { new StrokeShape(new[] { new Point2(5, 100) }, 30) }, null);
            // Nudging down (dx=0, dy=10) must NOT teleport the stroke right!
            Assert.Equal((0.0, 10.0), ShapeOps.ClampDelta(leftOverhang, 0, 10, 595, 842));
            // Nudging further left is blocked (dx=0), nudging right is allowed (+5).
            Assert.Equal((0.0, 0.0), ShapeOps.ClampDelta(leftOverhang, -5, 0, 595, 842));
            Assert.Equal((5.0, 0.0), ShapeOps.ClampDelta(leftOverhang, 5, 0, 595, 842));

            // Stroke wider than the entire page: Bounds.L = -10, Bounds.R = 605.
            var oversized = new RedactionItem(Guid.NewGuid(), 0, new Shape[] { new RectShape(-10, 100, 615, 20) }, null);
            Assert.Equal((0.0, 5.0), ShapeOps.ClampDelta(oversized, 10, 5, 595, 842));
            Assert.Equal((0.0, -5.0), ShapeOps.ClampDelta(oversized, -10, -5, 595, 842));

            // Clamp must never propagate NaN.
            Assert.Equal(0.0, ShapeOps.Clamp(double.NaN, 0, 100));
        }

        [Fact]
        public void TextSearchHandlesLoneSurrogatesAndSurrogatePairsAndJapaneseDashes()
        {
            // Lone high surrogate + valid surrogate pair "𠮷田" + Japanese dash variants in phone/postal/12-digit.
            string sample = "\uD842\uD842\uDFB7田 TEL 03−1234−5678 〒100‐0001 番号 1234ー5678ー9012";
            var charsList = new List<string>();
            for (int i = 0; i < sample.Length; i++)
            {
                if (i == 0) { charsList.Add(sample[0].ToString()); continue; }   // intentional lone high surrogate
                if (char.IsHighSurrogate(sample[i]) && i + 1 < sample.Length && char.IsLowSurrogate(sample[i + 1]))
                {
                    charsList.Add(sample.Substring(i, 2));
                    i++;
                }
                else charsList.Add(sample[i].ToString());
            }
            var chars = charsList.ToArray();
            var boxes = Enumerable.Range(0, chars.Length).Select(i => new BoxD(10 + i * 10, 100, 19 + i * 10, 112)).ToArray();
            var pt = PageText.Create(0, 595, 842, chars, boxes);

            var nameHits = TextSearch.Find(pt, "𠮷田", new TextSearchOptions());
            Assert.Single(nameHits);

            var rx = new TextSearchOptions { Regex = true };
            string Pat(string name) => TextSearch.Presets.First(p => p.Name == name).Pattern;
            Assert.Single(TextSearch.Find(pt, Pat("電話番号"), rx));
            Assert.Single(TextSearch.Find(pt, Pat("郵便番号"), rx));
            Assert.Single(TextSearch.Find(pt, Pat("12 桁の番号"), rx));

            // Null pattern is handled safely without throwing.
            Assert.Empty(TextSearch.Find(pt, null!, new TextSearchOptions()));
            Assert.Empty(TextSearch.Find(pt, null!, rx));

            // Empty rects must never report as covered.
            var emptyHit = new TextHit(0, 0, 0, "", Array.Empty<RectShape>());
            Assert.False(TextSearch.IsCovered(emptyHit, new[] { new RedactionItem(Guid.NewGuid(), 0, new Shape[] { new RectShape(0, 0, 595, 842) }, null) }));
        }

        [Fact]
        public void UndoStackRedoRemainsIntactWhenCommandFails()
        {
            var list = new ItemList();
            var undo = new UndoStack(list);
            var item = new RedactionItem(Guid.NewGuid(), 0, new Shape[] { new RectShape(10, 10, 20, 20) }, null);
            undo.Execute(new AddItemCommand(item));
            undo.Undo();
            Assert.True(undo.CanRedo);

            // Corrupt external state by inserting the same id directly so Redo's Apply throws duplicate-id.
            list.Reset(new[] { item });
            Assert.Throws<InvalidOperationException>(() => undo.Redo());
            // Redo entry must still be on the stack (Peek before Apply).
            Assert.True(undo.CanRedo);
            Assert.Equal(1, undo.RedoCount);
        }

        [Fact]
        public void PageLayoutIsValidForHandlesInvalidCountsAndNulls()
        {
            Assert.False(PageLayout.Identity(1).IsValidFor(-1));
            Assert.False(new PageLayout(null!, new int[0], new bool[0]).IsValidFor(0));
            Assert.True(PageLayout.Identity(0).IsValidFor(0));
        }

        [Fact]
        public void HybridImportRangeCompressesContiguousRuns()
        {
            var identity = OutputPlan.Build(
                Enumerable.Range(0, 5).Select(_ => new PageInfo(595, 842, 0)).ToList(),
                Array.Empty<RedactionItem>(),
                PageLayout.Identity(5),
                includeExcluded: true);
            Assert.Null(HybridWriter.BuildImportRange(identity.Pages));

            var reordered = OutputPlan.Build(
                Enumerable.Range(0, 6).Select(_ => new PageInfo(595, 842, 0)).ToList(),
                Array.Empty<RedactionItem>(),
                new PageLayout(new[] { 0, 1, 2, 4, 3, 5 }, new int[6], new bool[6]),
                includeExcluded: true);
            Assert.Equal("1-3,5,4,6", HybridWriter.BuildImportRange(reordered.Pages));
        }
    }
}
