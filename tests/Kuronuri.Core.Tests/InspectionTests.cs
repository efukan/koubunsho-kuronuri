using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Kuronuri.Core.Editing;
using Kuronuri.Core.Export;
using Kuronuri.Core.Hybrid;
using Kuronuri.Core.Inspection;
using Kuronuri.Core.Model;
using Kuronuri.Core.Pdfium;
using Xunit;

namespace Kuronuri.Core.Tests
{
    /// <summary>"1件ずつ見直す": marks, their fingerprint and storage, the order, the frame (ARCHITECTURE §4.5, §11.11).</summary>
    public class InspectionTests
    {
        private static StandardData D => StandardData.Instance;
        private static readonly Reason R1 = new Reason("1号", "個人情報", "");
        private static readonly PageInfo[] Pages = { new PageInfo(595, 842, 0), new PageInfo(595, 842, 0), new PageInfo(595, 842, 0) };

        private static RedactionItem Rect(int page, double x, double y, Reason? reason = null) =>
            new RedactionItem(Guid.NewGuid(), page, new Shape[] { new RectShape(x, y, 60, 15) }, reason);

        // ------------------------------------------------------------------ fingerprint and marks

        [Fact]
        public void FingerprintFollowsTheShapeAndTheReasonOnly()
        {
            var stroke = new StrokeShape(new[] { new Point2(1, 2), new Point2(3, 4) }, 5);
            var item = new RedactionItem(Guid.NewGuid(), 0, new Shape[] { new RectShape(10, 20, 30, 40), stroke }, R1);
            string fp = InspectionMarks.Fingerprint(item);
            Assert.Matches("^[0-9a-f]{64}$", fp);
            // The same content in other instances.
            Assert.Equal(fp, InspectionMarks.Fingerprint(new RedactionItem(Guid.NewGuid(), 0, new Shape[] { new RectShape(10, 20, 30, 40), stroke with { Points = stroke.Points.ToList() } }, R1 with { })));
            Assert.Equal(InspectionMarks.Fingerprint(item with { Shapes = new Shape[] { new RectShape(0.0, 1, 2, 3) } }),
                InspectionMarks.Fingerprint(item with { Shapes = new Shape[] { new RectShape(-0.0, 1, 2, 3) } }));

            var changed = new[]
            {
                item with { PageIndex = 1 },
                item with { Shapes = new Shape[] { new RectShape(10, 20, 30, 40) } },
                item with { Shapes = new Shape[] { stroke, new RectShape(10, 20, 30, 40) } },
                item with { Shapes = new Shape[] { new RectShape(10, 20, 30, 40.0000001), stroke } },
                item with { Shapes = new Shape[] { new RectShape(10, 20, 30, 40), stroke with { WidthPt = 5.1 } } },
                item with { Shapes = new Shape[] { new RectShape(10, 20, 30, 40), stroke with { Points = new[] { new Point2(1, 2), new Point2(3, 5) } } } },
                item with { Reason = null },
                item with { Reason = new Reason("", "", "") },
                item with { Reason = R1 with { FreeText = "氏名" } },
                item with { Reason = new Reason("1号個", "人情報", "") },   // the parts are not run together
            };
            Assert.Equal(changed.Length + 1, changed.Select(InspectionMarks.Fingerprint).Concat(new[] { fp }).Distinct().Count());
        }

        [Fact]
        public void ChangedItemIsUncheckedAndUndoBringsTheMarkBack()
        {
            var list = new ItemList(); var undo = new UndoStack(list); var marks = new InspectionMarks();
            var a = Rect(0, 10, 10, R1); var b = Rect(0, 10, 50, R1);
            list.Reset(new[] { a, b }); undo.Clear();
            marks.Set(a, InspectionState.Ok);
            marks.Set(b, InspectionState.Fix);
            Assert.Equal(new InspectionCounts(1, 1, 0), marks.Count(list.Items));

            undo.Execute(EditOps.MoveMany(new[] { a }, 5, 0)!);
            Assert.Equal(new InspectionCounts(0, 1, 1), marks.Count(list.Items));
            Assert.Equal(b.Id, Assert.Single(marks.Current(list.Items)).ItemId);   // a stale mark is not saved
            undo.Undo();
            Assert.Equal(InspectionState.Ok, marks.StateOf(list.Find(a.Id)!));

            undo.Execute(new ReplaceItemCommand(b, b with { Reason = null }));
            Assert.Equal(InspectionState.Unchecked, marks.StateOf(list.Find(b.Id)!));
            undo.Undo();
            undo.Execute(EditOps.Delete(new[] { a })!);
            Assert.Equal(new InspectionCounts(0, 1, 0), marks.Count(list.Items));
            undo.Undo();
            Assert.Equal(new InspectionCounts(1, 1, 0), marks.Count(list.Items));
        }

        [Fact]
        public void MarksKnowWhetherTheyAreSaved()
        {
            var marks = new InspectionMarks(); var a = Rect(0, 10, 10);
            int raised = 0;
            marks.Changed += (s, e) => raised++;
            Assert.False(marks.IsModified);
            marks.Set(a, InspectionState.Ok);
            marks.Set(a, InspectionState.Ok);
            Assert.Equal(1, raised);
            Assert.True(marks.IsModified);
            marks.MarkSaved();
            Assert.False(marks.IsModified);
            marks.Set(a, InspectionState.Fix);
            Assert.True(marks.IsModified);
            marks.Set(a, InspectionState.Ok);
            Assert.False(marks.IsModified);   // back to what was saved
            marks.Set(a, InspectionState.Unchecked);
            Assert.True(marks.IsModified);
            marks.Reset(new[] { new InspectionMark(a.Id, InspectionState.Fix, InspectionMarks.Fingerprint(a)) });
            Assert.False(marks.IsModified);
            Assert.Equal(InspectionState.Fix, marks.StateOf(a));
        }

        // ------------------------------------------------------------------ JSON

        private static RedactionProject Project(IReadOnlyList<RedactionItem> items, IReadOnlyList<InspectionMark>? marks) =>
            new RedactionProject(new OriginalInfo("ab", 10, "x.pdf"), Pages, items, RedactionStyle.Black, null, marks);

        private static string Json(RedactionProject p) => Encoding.UTF8.GetString(ProjectJson.Serialize(p, "1"));
        private static RedactionProject Read(string json) => ProjectJson.Deserialize(Encoding.UTF8.GetBytes(json));

        [Fact]
        public void MarksRoundTripInSchemaThree()
        {
            // Values that only survive an exact round trip of the doubles.
            var a = new RedactionItem(Guid.NewGuid(), 0, new Shape[] { new RectShape(0.1 + 0.2, 1e-7, 1.0 / 3, Math.PI) }, new Reason("1号", "個人情報", "自由\n記述\"/\\"));
            var b = new RedactionItem(Guid.NewGuid(), 1, new Shape[] { new StrokeShape(new[] { new Point2(1.0 / 7, 2), new Point2(3, Math.E) }, 14.173228346456693) }, null);
            var c = Rect(2, 5, 5);
            var marks = new InspectionMarks();
            marks.Set(a, InspectionState.Ok); marks.Set(b, InspectionState.Fix);
            var items = new[] { a, b, c };
            string json = Json(Project(items, marks.Current(items)));
            Assert.StartsWith("{\"app\":\"kuronuri\",\"schema\":3,", json);
            Assert.Contains("\"review\":[{\"id\":\"" + a.Id + "\",\"state\":\"ok\",\"fp\":\"" + InspectionMarks.Fingerprint(a) + "\"},{\"id\":\"" + b.Id + "\",\"state\":\"fix\"", json);

            var back = Read(json);
            var read = new InspectionMarks(); read.Reset(back.Marks);
            Assert.Equal(new[] { InspectionState.Ok, InspectionState.Fix, InspectionState.Unchecked }, back.Items.Select(read.StateOf));
            Assert.Equal(json, Json(back));
        }

        [Fact]
        public void NoMarksAreWrittenWhenThereAreNone()
        {
            Assert.DoesNotContain("review", Json(Project(new[] { Rect(0, 1, 1) }, null)));
            Assert.DoesNotContain("review", Json(Project(new[] { Rect(0, 1, 1) }, new InspectionMark[0])));
        }

        [Theory]
        [InlineData(1)]
        [InlineData(2)]
        public void OlderSchemasAreReadAsUnchecked(int schema)
        {
            var a = Rect(0, 1, 1, R1);
            string json = Json(Project(new[] { a }, null)).Replace("\"schema\":3", "\"schema\":" + schema);
            var p = Read(json);
            Assert.Null(p.Marks);
            Assert.Equal(a.Id, Assert.Single(p.Items).Id);
        }

        [Fact]
        public void MarksThatDoNotHoldAreDroppedNotAnError()
        {
            var a = Rect(0, 1, 1); var b = Rect(0, 1, 50); var c = Rect(0, 1, 90);
            string fpA = InspectionMarks.Fingerprint(a), fpC = InspectionMarks.Fingerprint(c);
            string json = Json(Project(new[] { a, b, c }, null));
            string M(string id, string state, string fp) => "{\"id\":\"" + id + "\",\"state\":\"" + state + "\",\"fp\":\"" + fp + "\"}";
            string review = ",\"review\":[" + string.Join(",", new[]
            {
                "null", "{}",
                M("not a guid", "ok", fpA),
                M(Guid.NewGuid().ToString(), "ok", fpA),   // no such item
                M(a.Id.ToString(), "great", fpA),          // unknown state; the next one for the same item does not count either
                M(a.Id.ToString(), "ok", fpA),
                M(b.Id.ToString(), "ok", fpA),             // the item was changed by something else
                M(c.Id.ToString(), "fix", fpC),
            }) + "]}";
            var p = Read(json.Substring(0, json.Length - 1) + review);
            Assert.Equal(new InspectionMark(c.Id, InspectionState.Fix, fpC), Assert.Single(p.Marks!));
        }

        [Fact]
        public void ReviewPdfKeepsTheMarksAndTheDisclosurePdfDoesNotCarryThem()
        {
            string dir = Path.Combine(Path.GetTempPath(), "kuronuri-test-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                var marks = new InspectionMarks();
                marks.Set(D.Items[0], InspectionState.Ok);
                marks.Set(D.Items[1], InspectionState.Fix);
                var project = new RedactionProject(new OriginalInfo(Util.Sha(D.Td.Bytes), D.Td.Bytes.Length, "o.pdf"), D.Pages, D.Items, RedactionStyle.Black, null, marks.Current(D.Items));
                foreach (bool raster in new[] { false, true })
                {
                    string path = Path.Combine(dir, "r" + raster + ".pdf");
                    var back = Pdf.Run(() =>
                    {
                        ReviewFile.Save(D.Td.Bytes, project, "1", path, new string[0], forceRaster: raster);
                        using var doc = PdfDoc.FromFile(path);
                        return ReviewFile.TryLoad(doc);
                    })!;
                    var read = new InspectionMarks(); read.Reset(back.Project.Marks);
                    Assert.Equal(marks.Count(D.Items), read.Count(back.Project.Items));
                    Assert.Equal(InspectionState.Fix, read.StateOf(back.Project.Items.Single(i => i.Id == D.Items[1].Id)));
                }

                string final = Path.Combine(dir, "final.pdf");
                Pdf.Run(() =>
                {
                    using var doc = PdfDoc.FromBytes(D.Td.Bytes);
                    var plan = OutputPlan.Build(D.Pages, project.Items, project.EffectiveLayout, includeExcluded: false);
                    FinalOutput.Write(doc, plan, RedactionStyle.Black, final, new string[0], new FinalExportOptions { Dpi = 100 });
                });
                byte[] bytes = File.ReadAllBytes(final);
                foreach (var m in project.Marks!)
                {
                    Assert.Equal(0, Util.Count(bytes, Encoding.ASCII.GetBytes(m.Fingerprint)));
                    Assert.Equal(0, Util.Count(bytes, Encoding.ASCII.GetBytes(m.ItemId.ToString("D"))));
                }
                Assert.Equal(0, Util.Count(bytes, Encoding.ASCII.GetBytes("review")));
            }
            finally { Directory.Delete(dir, true); }
        }

        // ------------------------------------------------------------------ the check before creating

        [Fact]
        public void PreflightCountsOnlyTheOutputPagesAndWarns()
        {
            var a = Rect(0, 1, 1, R1); var b = Rect(1, 1, 1, R1); var c = Rect(2, 1, 1, R1);
            var items = new[] { a, b, c };
            var marks = new InspectionMarks();
            var all = PageLayout.Identity(3);
            Assert.Equal(new InspectionCounts(0, 0, 3), ExportPreflight.Build(items, all, null, marks).Inspection);
            Assert.True(ExportPreflight.Build(items, all, null, marks).HasWarnings);

            marks.Set(a, InspectionState.Ok); marks.Set(b, InspectionState.Fix); marks.Set(c, InspectionState.Ok);
            var fix = ExportPreflight.Build(items, all, null, marks);
            Assert.Equal(new InspectionCounts(2, 1, 0), fix.Inspection);
            Assert.True(fix.HasWarnings);
            Assert.True(fix.CanExport);   // never stops the creation
            Assert.Equal("よい 2・直す 1・未確認 0", fix.Inspection.Describe());

            var without = ExportPreflight.Build(items, all.SetExcluded(1, true), null, marks);   // the page with b
            Assert.Equal(new InspectionCounts(2, 0, 0), without.Inspection);
            marks.Set(b, InspectionState.Ok);
            Assert.False(ExportPreflight.Build(items, all, null, marks).HasWarnings);
            Assert.Equal(0, ExportPreflight.Build(new RedactionItem[0], all, null, marks).Inspection.Total);
        }

        // ------------------------------------------------------------------ order

        [Fact]
        public void WalkFollowsTheDisplayOrderWithoutExcludedPages()
        {
            var a = Rect(0, 10, 100); var b = Rect(0, 10, 10); var c = Rect(1, 10, 10); var d = Rect(2, 10, 10);
            var layout = new PageLayout(new[] { 2, 1, 0 }, new int[3], new[] { false, true, false });
            var targets = InspectionWalk.Targets(new[] { a, b, c, d }, layout, Pages);
            Assert.Equal(new[] { d, b, a }, targets);

            var w = new InspectionWalk(targets);
            Assert.Equal((d, 1, 3, false), (w.Current!, w.Position, w.Count, w.Finished));
            Assert.False(w.Previous());
            Assert.Equal(d, w.Current);
            w.Next(); w.Next();
            Assert.Equal((a, 3), (w.Current!, w.Position));
            w.Next();
            Assert.True(w.Finished);
            Assert.Null(w.Current);
            w.Next();
            Assert.True(w.Previous());
            Assert.Equal((a, false), (w.Current!, w.Finished));
            Assert.Equal(b, new InspectionWalk(targets, start: b.Id).Current);
            Assert.Equal(d, new InspectionWalk(targets, start: c.Id).Current);
            Assert.True(new InspectionWalk(new RedactionItem[0]).Finished);
        }

        [Fact]
        public void WalkKeepsItsPlaceWhenItemsChange()
        {
            var a = Rect(0, 10, 10); var b = Rect(0, 10, 100); var c = Rect(0, 10, 200);
            var w = new InspectionWalk(new[] { a, b, c }, start: b.Id);
            var added = Rect(0, 10, 50);
            w.Update(new[] { a, added, b, c });            // drawn before the current one
            Assert.Equal((b, 3, 4), (w.Current!, w.Position, w.Count));
            var moved = b with { Shapes = new Shape[] { new RectShape(10, 300, 60, 15) } };
            w.Update(new[] { a, added, c, moved });        // the current one as it is now
            Assert.Equal((moved, 4), (w.Current!, w.Position));

            w = new InspectionWalk(new[] { a, b, c }, start: b.Id);
            w.Update(new[] { a, c });                      // the current one deleted
            Assert.Null(w.Current);
            Assert.False(w.Finished);
            w.Update(new[] { a, b, c });                   // and back by undo
            Assert.Equal(b, w.Current);
            w.Update(new[] { a, c });
            w.Next();
            Assert.Equal(c, w.Current);

            w = new InspectionWalk(new[] { a, b, c }, start: b.Id);
            w.Update(new[] { a, c });
            Assert.True(w.Previous());
            Assert.Equal(a, w.Current);

            w = new InspectionWalk(new[] { a, b, c }, start: c.Id);
            w.Update(new[] { a, b });
            w.Next();
            Assert.True(w.Finished);
            w.Update(new RedactionItem[0]);
            Assert.False(w.Previous());
        }

        /// <summary>Excluding a page takes the current item and those before it on that page away at once: the next page must
        /// not be entered in the middle.</summary>
        [Fact]
        public void WalkSkipsNothingWhenThePageOfTheCurrentItemIsExcluded()
        {
            var a = Rect(0, 10, 10); var b = Rect(1, 10, 10); var c = Rect(1, 10, 100); var d = Rect(1, 10, 200);
            var e = Rect(2, 10, 10); var f = Rect(2, 10, 100);
            var all = new[] { a, b, c, d, e, f };
            var w = new InspectionWalk(all, start: d.Id);
            w.Update(new[] { a, e, f });
            Assert.Null(w.Current);
            w.Next();
            Assert.Equal(e, w.Current);

            w = new InspectionWalk(all, start: d.Id);
            w.Update(new[] { a, b, c, e, f });   // the current one first, then the others: the place still holds
            w.Update(new[] { a, e, f });
            Assert.True(w.Previous());
            Assert.Equal(a, w.Current);

            w = new InspectionWalk(all, start: d.Id);
            w.Update(new[] { e, f });
            w.Update(all);                       // undone
            Assert.Equal((d, 4), (w.Current!, w.Position));
        }

        /// <summary>.NET Framework (x64) writes some doubles as JSON so that they come back with another last bit: that must
        /// not cost the mark.</summary>
        [Fact]
        public void MarkSurvivesTheLastBitOfACoordinate()
        {
            double v = 123.45678901234567, next = BitConverter.Int64BitsToDouble(BitConverter.DoubleToInt64Bits(v) + 1);
            Assert.NotEqual(v, next);
            RedactionItem At(double x) => new RedactionItem(Guid.Empty, 0, new Shape[] { new RectShape(x, 20, 30, 40), new StrokeShape(new[] { new Point2(x, x), new Point2(5, 6) }, x) }, R1);
            Assert.Equal(InspectionMarks.Fingerprint(At(v)), InspectionMarks.Fingerprint(At(next)));
            Assert.NotEqual(InspectionMarks.Fingerprint(At(v)), InspectionMarks.Fingerprint(At(v + 0.001)));
        }

        [Fact]
        public void PartialWalkKeepsItsChosenItems()
        {
            var a = Rect(0, 10, 10); var b = Rect(0, 10, 100); var c = Rect(0, 10, 200);
            var w = new InspectionWalk(new[] { a, b, c }, only: new[] { a.Id, c.Id });
            Assert.Equal(2, w.Count);
            w.Update(new[] { a, Rect(0, 10, 50), b, c });
            w.Next();
            Assert.Equal((c, 2, 2, true), (w.Current!, w.Position, w.Count, w.Partial));
            Assert.False(w.GoTo(b.Id));
            Assert.Equal(c, w.Current);
        }

        // ------------------------------------------------------------------ frame

        [Fact]
        public void FrameLeavesRoomAroundAndStopsAtThePageAndTheLargestZoom()
        {
            var area = InspectionFrame.Around(new BoxD(100, 100, 160, 115), 595, 842);
            Assert.Equal(new BoxD(55, 55, 205, 160), area);
            Assert.Equal(400 / (150 * 96 / 72.0), InspectionFrame.Zoom(area, 400, 600), 9);   // the width decides
            Assert.Equal(InspectionFrame.MaxZoom, InspectionFrame.Zoom(area, 4000, 4000));
            Assert.Equal(new BoxD(0, 0, 65, 842), InspectionFrame.Around(new BoxD(2, 3, 20, 840), 595, 842));
        }
    }
}
