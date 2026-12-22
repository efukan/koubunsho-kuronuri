using System;
using System.Collections.Generic;
using System.Linq;
using Kuronuri.Core.Model;
using Kuronuri.Core.Pdfium;
using Kuronuri.Core.Practice;
using Kuronuri.Core.Text;
using Xunit;

namespace Kuronuri.Core.Tests
{
    /// <summary>The words under an item and the reason their other places get (ARCHITECTURE §11.5, TASKS.md M27).</summary>
    public class CoveredTextTests
    {
        private const double Size = 10;

        /// <summary>
        /// A page of 10pt characters: row r, column c is at x = 100 + 10c, y = 100 + pitch * r. Rows are joined by a line
        /// break without a box, as PDFium does; a full-width space has a box, a half-width one takes a column without a box.
        /// </summary>
        private static PageText Page(double pitch, params string[] rows)
        {
            var chars = new List<string>();
            var boxes = new List<BoxD>();
            for (int r = 0; r < rows.Length; r++)
            {
                if (r > 0) { chars.Add("\r"); boxes.Add(default); chars.Add("\n"); boxes.Add(default); }
                int col = 0;
                for (int i = 0; i < rows[r].Length; i++, col++)
                {
                    string c = char.IsHighSurrogate(rows[r][i]) ? rows[r].Substring(i++, 2) : rows[r][i].ToString();
                    chars.Add(c);
                    boxes.Add(c == " " ? default : Cell(r, col, pitch));
                }
            }
            return PageText.Create(0, 1000, 842, chars.ToArray(), boxes.ToArray());
        }

        private static PageText Page(params string[] rows) => Page(16, rows);

        private static BoxD Cell(int row, int col, double pitch = 16) =>
            new BoxD(100 + Size * col, 100 + pitch * row, 100 + Size * (col + 1), 100 + pitch * row + Size);

        /// <summary>A rectangle over columns [from, to] of rows [row, lastRow].</summary>
        private static RectShape Over(int row, int from, int to, int? lastRow = null, double pitch = 16)
        {
            var a = Cell(row, from, pitch); var b = Cell(lastRow ?? row, to, pitch);
            return new RectShape(a.L, a.T, b.R - a.L, b.B - a.T);
        }

        private static RedactionItem Item(Reason? reason, params Shape[] shapes) => new RedactionItem(Guid.NewGuid(), 0, shapes, reason);
        private static RedactionItem Item(params Shape[] shapes) => Item(null, shapes);

        private static string[] Words(PageText t, params Shape[] shapes) => CoveredText.Read(t, Item(shapes)).Words.Select(w => w.Text).ToArray();

        // ------------------------------------------------------------------ words

        [Fact]
        public void TakesTheCharactersWhoseCentreIsUnderTheShape()
        {
            var t = Page("氏名山田太郎様");
            Assert.Equal(new[] { "山田太郎" }, Words(t, Over(0, 2, 5)));
            // 4pt of the neighbours on both sides is a graze; 6pt takes them in.
            Assert.Equal(new[] { "山田太郎" }, Words(t, new RectShape(116, 100, 48, 10)));
            Assert.Equal(new[] { "名山田太郎様" }, Words(t, new RectShape(114, 100, 52, 10)));
        }

        [Fact]
        public void AFreehandStrokeAndSeveralShapesOfOneItemWork()
        {
            var t = Page("氏名山田太郎様");
            Assert.Equal(new[] { "山田太郎" }, Words(t, new StrokeShape(new[] { new Point2(122, 105), new Point2(158, 105) }, 6)));
            Assert.Equal(new[] { "山田太郎" }, Words(t, Over(0, 2, 3), Over(0, 4, 5)));
        }

        [Fact]
        public void AWordOverALineEndIsOneWord()
        {
            var t = Page("住所はひかり町一", "丁目2番です");
            var r = CoveredText.Read(t, Item(Over(0, 3, 7), Over(1, 0, 3)));
            var w = Assert.Single(r.Words);
            Assert.Equal("ひかり町一丁目2番", w.Text);
            Assert.True(w.SpansLines);
            Assert.Single(TextSearch.Find(t, w.Text, new TextSearchOptions()));
            Assert.False(Assert.Single(CoveredText.Read(t, Item(Over(0, 3, 6))).Words).SpansLines);
        }

        [Fact]
        public void AnUnpaintedCharacterEndsTheWord()
        {
            var t = Page("山田太郎と佐藤花子");
            Assert.Equal(new[] { "山田太郎", "佐藤花子" }, Words(t, Over(0, 0, 3), Over(0, 5, 8)));
            // The left halves of two lines: the right halves lie between them in the text.
            var two = Page("山田太郎です", "佐藤花子です");
            Assert.Equal(new[] { "山田太郎", "佐藤花子" }, Words(two, Over(0, 0, 3, lastRow: 1)));
        }

        [Fact]
        public void WordsOfOneCharacterAreCountedButNotTaken()
        {
            var t = Page("田と山田と𠮷とﾀﾞと、。");
            var r = CoveredText.Read(t, Item(Over(0, 0, 0), Over(0, 2, 3), Over(0, 5, 5), Over(0, 7, 8), Over(0, 10, 11)));
            Assert.Equal(new[] { "山田" }, r.Words.Select(w => w.Text));
            Assert.Equal(4, r.TooShort);   // 田, 𠮷 (two UTF-16 units), ﾀﾞ (one character with its mark), 、。
            Assert.True(r.HasText);
        }

        [Fact]
        public void AnItemWithoutTextSaysSo()
        {
            var r = CoveredText.Read(Page("山田太郎"), Item(new RectShape(100, 400, 200, 50)));
            Assert.False(r.HasText);
            Assert.Empty(r.Words);
            Assert.Equal(0, r.TooShort);
            Assert.False(CoveredText.Read(PageText.Create(0, 595, 842, new string[0], new BoxD[0]), Item(Over(0, 0, 5))).HasText);
        }

        [Theory]
        [InlineData("氏名　山　田", "氏名　山　田")]            // spaces of one character stay inside a word
        [InlineData("氏名　　山田太郎", "氏名|山田太郎")]       // two characters apart
        [InlineData("氏名  山田太郎", "氏名|山田太郎")]         // the same with spaces that have no box
        public void CharactersFarApartOnOneLineAreSeparateWords(string line, string expected) =>
            Assert.Equal(expected.Split('|'), Words(Page(line), Over(0, 0, 9)));

        [Fact]
        public void RowsFarApartAreSeparateWords()
        {
            // The gap between the rows is pitch - 10pt; two character heights (20pt) or more separate them.
            Assert.Equal(new[] { "山田太郎佐藤花子" }, Words(Page(29, "山田太郎", "佐藤花子"), Over(0, 0, 3, 1, 29)));
            Assert.Equal(new[] { "山田太郎", "佐藤花子" }, Words(Page(30, "山田太郎", "佐藤花子"), Over(0, 0, 3, 1, 30)));
        }

        [Fact]
        public void VerticalWritingIsReadByColumns()
        {
            // Two columns, 16pt apart, right to left; five characters each.
            string text = "あ山田太郎花子さん";
            var boxes = text.Select((_, i) => i < 5
                ? new BoxD(300, 100 + 10 * i, 310, 110 + 10 * i)
                : new BoxD(284, 100 + 10 * (i - 5), 294, 110 + 10 * (i - 5))).ToArray();
            var t = PageText.Create(0, 595, 842, text.Select(c => c.ToString()).ToArray(), boxes);
            var r = CoveredText.Read(t, Item(new RectShape(300, 110, 10, 40), new RectShape(284, 100, 10, 20)));
            Assert.Equal("山田太郎花子", Assert.Single(r.Words).Text);
            Assert.True(r.Words[0].SpansLines);
        }

        [Theory]
        [InlineData("（山田太郎）")]
        [InlineData("、山田太郎。")]
        [InlineData("「山田太郎　")]
        public void BracketsAndPunctuationAtTheEndsAreDropped(string line) =>
            Assert.Equal(new[] { "山田太郎" }, Words(Page(line), Over(0, 0, 5)));

        [Fact]
        public void PunctuationInsideAWordStays() =>
            Assert.Equal(new[] { "03-0000-1234" }, Words(Page("電話03-0000-1234（自宅）"), Over(0, 2, 14)));

        [Fact]
        public void ControlCharactersAndCharactersWithoutABoxAreHandled()
        {
            var chars = new[] { "山", "田", "\u0002", "太", "郎", "さ" };
            var boxes = Enumerable.Range(0, 6).Select(i => Cell(0, i)).ToArray();
            boxes[2] = default;
            boxes[3] = default;   // no position, but between two painted characters
            boxes[5] = default;   // no position at the end: nothing tells that it is painted
            var t = PageText.Create(0, 1000, 842, chars, boxes);
            Assert.Equal(new[] { "山田太郎" }, Words(t, Over(0, 0, 5)));
        }

        [Theory]
        [InlineData(0)]
        [InlineData(90)]
        [InlineData(180)]
        [InlineData(270)]
        public void RotatedPagesGiveTheSameWords(int rotate)
        {
            byte[] pdf = TextPdf.Build((new[] { "Name Taro-Yamada, resident" }, rotate));
            var t = Pdf.Run(() => { using var doc = PdfDoc.FromBytes(pdf); return PageText.Read(doc, 0); });
            var hit = Assert.Single(TextSearch.Find(t, "Taro-Yamada", new TextSearchOptions()));
            var item = TextSearch.ToItem(hit, null);
            Assert.Equal(new[] { "Taro-Yamada" }, CoveredText.Read(t, item).Words.Select(w => w.Text));
            Assert.True(CoveredText.IsUnder(hit, new[] { item }));
        }

        [Fact]
        public void PracticeDocumentFindsTheOtherPlaces()
        {
            var texts = Pdf.Run(() =>
            {
                using var doc = PdfDoc.FromBytes(PracticePdf.Build());
                return Enumerable.Range(0, doc.PageCount).Select(i => PageText.Read(doc, i)).ToList();
            });
            var o = new TextSearchOptions();
            var name = Assert.Single(TextSearch.Find(texts[0], "髙橋一郎", o)).Rects[0];
            // The row of the form painted from its heading on.
            var row = Item(new RectShape(62, name.Y, name.X + name.W - 62, name.H));
            Assert.Equal(new[] { "請求者の氏名", "髙橋　一郎" }, CoveredText.Read(texts[0], row).Words.Select(w => w.Text));
            Assert.Equal(1, texts.Skip(1).Sum(t => TextSearch.Find(t, "髙橋　一郎", o).Count));
            // The image-only page has nothing under an item in the middle of it.
            Assert.False(CoveredText.Read(texts[PracticePdf.ScannedPage], Item(new RectShape(60, 480, 400, 60))).HasText);
        }

        // ------------------------------------------------------------------ the place the words came from

        [Fact]
        public void TheSourceIsToldApartEvenWhenItIsNotCovered()
        {
            var t = Page("山田太郎", "山田太郎");
            // Drawn tight: every centre is inside, the full boxes are not.
            var item = Item(new RectShape(102, 102, 36, 6));
            var hits = TextSearch.Find(t, Assert.Single(Words(t, item.Shapes.ToArray())), new TextSearchOptions());
            Assert.Equal(2, hits.Count);
            Assert.False(TextSearch.IsCovered(hits[0], new[] { item }));
            Assert.True(CoveredText.IsUnder(hits[0], new[] { item }));
            Assert.False(CoveredText.IsUnder(hits[1], new[] { item }));
            Assert.False(CoveredText.IsUnder(hits[0], new[] { item with { PageIndex = 1 } }));
            Assert.False(CoveredText.IsUnder(hits[0], new RedactionItem[0]));
            // One character outside is enough to be another place.
            Assert.False(CoveredText.IsUnder(hits[0], new[] { Item(Over(0, 0, 2)) }));
        }

        // ------------------------------------------------------------------ reasons

        private static readonly Reason R1 = new Reason("1号", "個人情報", "氏名"), R2 = new Reason("2号", "法人等情報", ""), Now = new Reason("5号", "事務事業情報", "");

        private static CoveredWord W(string text, bool lines = false) => new CoveredWord(text, lines);

        [Fact]
        public void TheReasonOfTheSourceIsInherited()
        {
            var a = Item(R1, Over(0, 0, 3)); var b = Item(R2, Over(1, 0, 3)); var unset = Item(Over(2, 0, 3));
            var now = new Dictionary<Guid, RedactionItem> { [a.Id] = a, [b.Id] = b, [unset.Id] = unset };
            RedactionItem? Find(Guid id) => now.TryGetValue(id, out var i) ? i : null;
            var o = new SearchOrigins();
            o.Add(W("山田太郎"), a); o.Add(W("山田"), b); o.Add(W("佐藤花子"), unset);

            Assert.Equal(R1, o.ReasonFor(new[] { "山田太郎" }, Find, Now));   // with its free text
            Assert.Equal(R2, o.ReasonFor(new[] { "山田" }, Find, Now));
            Assert.Null(o.ReasonFor(new[] { "佐藤花子" }, Find, Now));        // not set there, not set here
            Assert.Equal(R1, o.ReasonFor(new[] { "山田", "山田太郎" }, Find, Now));   // the longer word wins
            Assert.Equal(Now, o.ReasonFor(new[] { "鈴木" }, Find, Now));      // a line the user changed

            now[a.Id] = a with { Reason = R2 };                               // changed after the search
            Assert.Equal(R2, o.ReasonFor(new[] { "山田太郎" }, Find, Now));
            now.Remove(a.Id);                                                 // deleted: as it was at the search
            Assert.Equal(R1, o.ReasonFor(new[] { "山田太郎" }, Find, Now));
            Assert.Equal(new[] { b.Id, unset.Id }, o.Current(Find).Select(i => i.Id));
        }

        [Fact]
        public void ReasonsThatDisagreeAreLeftUnset()
        {
            var a = Item(R1, Over(0, 0, 3)); var b = Item(R2, Over(1, 0, 3)); var c = Item(R1, Over(2, 0, 3));
            var o = new SearchOrigins();
            o.Add(W("山田太郎"), a); o.Add(W("山田太郎"), b);
            Assert.Null(o.ReasonFor(new[] { "山田太郎" }, _ => null, Now));
            Assert.Single(o.Words);

            // The same name in two spellings, one hit: equal length, so both count.
            var v = new SearchOrigins();
            v.Add(W("髙橋　一郎"), a); v.Add(W("高橋一郎"), c);
            Assert.Equal(R1, v.ReasonFor(new[] { "髙橋　一郎", "高橋一郎" }, _ => null, Now));
            v.Add(W("高橋一郎"), b);
            Assert.Null(v.ReasonFor(new[] { "髙橋　一郎", "高橋一郎" }, _ => null, Now));
        }

        // ------------------------------------------------------------------ notes

        [Fact]
        public void WordsFoundOnlyAtTheirSourceAreTold()
        {
            var t = Page("山田太郎と佐藤花子", "山田太郎");
            var item = Item(Over(0, 0, 3), Over(0, 5, 8));
            var o = new SearchOrigins();
            foreach (var w in CoveredText.Read(t, item).Words) o.Add(w, item);
            var terms = o.Words.Select(w => w.Text).ToList();
            var hits = TextSearch.FindAll(t, terms, new TextSearchOptions());
            string? note = SearchNotes.OnlyAtSource(terms, o, hits, new TextHit[0], h => CoveredText.IsUnder(h, new[] { item }));
            Assert.Equal("ほかの場所には見つからなかった語（1 語）: 佐藤花子", note);
            Assert.Null(SearchNotes.OnlyAtSource(new[] { "山田太郎" }, o, TextSearch.Find(t, "山田太郎", new TextSearchOptions()), new TextHit[0],
                h => CoveredText.IsUnder(h, new[] { item })));
        }

        [Fact]
        public void AJoinedListOfNamesIsExplained()
        {
            var t = Page("山田太郎", "佐藤花子", "佐藤花子");
            var item = Item(Over(0, 0, 3, lastRow: 1));
            var word = Assert.Single(CoveredText.Read(t, item).Words);
            var o = new SearchOrigins();
            o.Add(word, item);
            var terms = new[] { word.Text };
            string? note = SearchNotes.OnlyAtSource(terms, o, TextSearch.FindAll(t, terms, new TextSearchOptions()), new TextHit[0],
                h => CoveredText.IsUnder(h, new[] { item }));
            Assert.Contains("山田太郎佐藤花子", note);
            Assert.Contains("行を分けて", note);
        }

        [Fact]
        public void WhatWasLeftOutIsTold()
        {
            Assert.Null(SearchNotes.LeftOut(0, 0));
            Assert.Contains("2 件", SearchNotes.LeftOut(2, 0));
            Assert.Contains("3 つ", SearchNotes.LeftOut(0, 3));
            Assert.Equal(2, SearchNotes.LeftOut(1, 1)!.Split('\n').Length);
        }
    }
}
