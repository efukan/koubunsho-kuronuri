using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Kuronuri.Core.Export;

namespace Kuronuri.Core.Practice
{
    /// <summary>
    /// The practice document (ARCHITECTURE §11.8): a fictional 3-page A4 PDF built in memory, so that new users can try
    /// the whole flow without a real document. Nothing is read from or written to disk.
    /// Japanese text uses a non-embedded Type0 font (UniJIS-UCS2-H, Adobe-Japan1): PDFium draws it with the Windows fonts
    /// and extracts the character codes as Unicode, so it is searchable. Page 3 is an image only (a "scanned" sheet).
    /// Must run on an STA thread (page 3 is drawn with WPF); the PDFium worker is one.
    /// </summary>
    public static class PracticePdf
    {
        public const string FileName = "練習用_架空の文書.pdf";
        public const string Banner = "練習用・架空の文書（実在の人物・団体とは関係ありません）";
        public const int PageCount = 3;

        /// <summary>Index of the image-only page (no text layer apart from the banner and the page number).</summary>
        public const int ScannedPage = 2;

        private const double W = 595, H = 842;
        private const double ScanDpi = 150;
        private const double Left = 60, Right = 535;

        public static byte[] Build()
        {
            if (Thread.CurrentThread.GetApartmentState() != ApartmentState.STA)
                throw new InvalidOperationException("the practice document must be built on an STA thread");
            var ms = new MemoryStream();
            var w = new MiniPdfWriter(ms);
            int catalog = w.Reserve(), pages = w.Reserve();
            int mincho = WriteFont(w, "MS-Mincho"), gothic = WriteFont(w, "MS-Gothic");
            string fonts = "/Font << /M " + mincho + " 0 R /G " + gothic + " 0 R >>";
            var kids = new StringBuilder();
            for (int i = 0; i < PageCount; i++)
            {
                var c = new Content();
                string xobjects = "";
                if (i == 0) Application(c);
                else if (i == 1) Record(c);
                else
                {
                    int img = w.Reserve();
                    WriteScan(w, img);
                    c.Raw("q " + F(W) + " 0 0 " + F(H) + " 0 0 cm /Im1 Do Q\n");
                    xobjects = " /XObject << /Im1 " + img + " 0 R >>";
                }
                Frame(c, i);
                int cont = w.Reserve(), pg = w.Reserve();
                w.WriteStream(cont, "/Filter /FlateDecode", MiniPdfWriter.ZlibCompress(MiniPdfWriter.Latin1.GetBytes(c.ToString())));
                w.WriteObject(pg, "<< /Type /Page /Parent " + pages + " 0 R /MediaBox [0 0 " + F(W) + " " + F(H) + "] /Resources << " +
                                  fonts + xobjects + " >> /Contents " + cont + " 0 R >>");
                kids.Append(kids.Length == 0 ? "" : " ").Append(pg).Append(" 0 R");
            }
            w.WriteObject(pages, "<< /Type /Pages /Count " + PageCount + " /Kids [" + kids + "] >>");
            w.WriteObject(catalog, "<< /Type /Catalog /Pages " + pages + " 0 R >>");
            w.Finish(catalog);
            return ms.ToArray();
        }

        // ------------------------------------------------------------------ pages

        /// <summary>The banner on top of every page and the page number at the bottom (part of the page content).</summary>
        private static void Frame(Content c, int page)
        {
            c.Raw("q 0.88 g 0 806 " + F(W) + " 36 re f Q\n");
            c.Text("G", 10, Left, 820, Banner, 0.2);
            c.TextCenter("G", 9, W / 2, 30, (page + 1) + " / " + PageCount, 0.4);
        }

        /// <summary>Page 1: a request form with the requester's name (a kanji variant), address and phone number.</summary>
        private static void Application(Content c)
        {
            c.TextCenter("G", 20, W / 2, 750, "個人情報開示請求書");
            c.TextRight("M", 11, Right, 715, "令和8年12月1日");
            c.Text("M", 12, Left, 690, "あおぞら市長　様");
            c.Text("M", 11, Left, 655, "次のとおり保有個人情報の開示を請求します。");

            var rows = new[]
            {
                ("請求者の氏名", "髙橋　一郎"),
                ("ふりがな", "たかはし　いちろう"),
                ("住所", "〒000-0000　架空県あおぞら市ひかり町一丁目2番3号"),
                ("電話番号", "03-0000-1234"),
                ("生年月日", "昭和55年4月1日"),
                ("請求する個人情報", "令和8年10月15日に福祉課で受けた相談の記録"),
                ("開示の方法", "写しの交付"),
            };
            const double top = 630, rowH = 36, labelW = 130;
            double bottom = top - rows.Length * rowH;
            c.Raw("q 0.94 g " + F(Left) + " " + F(bottom) + " " + F(labelW) + " " + F(top - bottom) + " re f Q\n");
            for (int r = 0; r < rows.Length; r++)
            {
                double y = top - r * rowH;
                c.Text("G", 10.5, Left + 10, y - 22, rows[r].Item1);
                c.Text("M", 11, Left + labelW + 12, y - 22, rows[r].Item2);
                if (r > 0) c.Line(Left, y, Right, y, 0.5);
            }
            c.Rect(Left, bottom, Right - Left, top - bottom, 1);
            c.Line(Left + labelW, bottom, Left + labelW, top, 0.5);
            c.Text("M", 9, Left, bottom - 18, "※ 本人であることを確認できる書類を添えてください。");

            const double bx = 355, by = 190, bw = Right - bx, bh = 110;
            c.Rect(bx, by, bw, bh, 0.8);
            c.Raw("q 0.94 g " + F(bx) + " " + F(by + bh - 22) + " " + F(bw) + " 22 re f Q\n");
            c.Line(bx, by + bh - 22, bx + bw, by + bh - 22, 0.5);
            c.Text("G", 9, bx + 8, by + bh - 15, "受付欄（記入しないでください）");
            c.Text("M", 10, bx + 10, by + 58, "受付番号　R8-0123");
            c.Text("M", 10, bx + 10, by + 38, "受付日　　令和8年12月1日");
            c.Text("M", 10, bx + 10, by + 18, "担当　　　福祉課");
        }

        /// <summary>Page 2: a consultation record in prose, mixing 高橋/髙橋 and 斎藤/齋藤, phone numbers and the address.</summary>
        private static void Record(Content c)
        {
            c.Text("G", 18, Left, 750, "相談記録");
            c.Line(Left, 740, Right, 740, 1);
            double y = 712;
            foreach (var line in new[]
            {
                "記録日　令和8年10月15日　　記録者　福祉課　山田",
                "相談者　高橋一郎さん（本人）",
                "同席者　齋藤 花子さん（相談者の姉）",
                "連絡先　03-0000-1234（自宅）、06-0000-5678（齋藤さんの勤務先）",
            })
            {
                c.Text("M", 11, Left, y, line);
                y -= 20;
            }
            y -= 14;
            foreach (var (head, body) in new[]
            {
                ("【相談の内容】", "高橋さんから、介護サービスの利用について相談があった。現在は姉の斎藤さんが週に3回訪問して身の回りの世話をしているが、仕事の都合で続けることが難しくなったとのこと。高橋さんは持病があり、あおぞら市立病院に月に1回通院している。"),
                ("【対応】", "介護保険の申請の流れを説明し、申請書を渡した。後日、高橋さんの自宅（架空県あおぞら市ひかり町一丁目2番3号）を訪問して聞き取りを行う。訪問の日程は、斎藤さんの勤務先（06-0000-5678）に連絡して調整する。"),
                ("【備考】", "高橋さんの同意を得て、この記録を地域包括支援センターと共有する。"),
            })
            {
                c.Text("G", 11, Left, y, head);
                y = c.Paragraph("M", 11, Left + 11, y - 22, Right - Left - 11, 20, body) - 30;
            }
        }

        // ------------------------------------------------------------------ page 3: the "scanned" sheet

        private static void WriteScan(MiniPdfWriter w, int num)
        {
            int wpx = (int)Math.Round(W / 72 * ScanDpi), hpx = (int)Math.Round(H / 72 * ScanDpi);
            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen())
            {
                dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, wpx, hpx));
                double k = ScanDpi / 72;
                dc.PushTransform(new ScaleTransform(k, k));
                dc.PushTransform(new RotateTransform(0.5, W / 2, H / 2));   // fed slightly askew, like a real scan
                dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(246, 245, 241)), null, new Rect(-10, -10, W + 20, H + 20));
                var ink = new SolidColorBrush(Color.FromRgb(40, 40, 46));
                var face = new Typeface(new FontFamily("MS Mincho, Yu Mincho"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);

                FormattedText T(string s, double size, double maxWidth = 0)
                {
                    var ft = new FormattedText(s, CultureInfo.GetCultureInfo("ja-JP"), FlowDirection.LeftToRight, face, size, ink, 1.0);
                    if (maxWidth > 0) { ft.MaxTextWidth = maxWidth; ft.LineHeight = size * 1.8; }
                    return ft;
                }
                void At(string s, double size, double x, double top) => dc.DrawText(T(s, size), new Point(x, top));

                var title = T("委　任　状", 24);
                dc.DrawText(title, new Point((W - title.Width) / 2, 90));
                var date = T("令和8年11月20日", 12);
                dc.DrawText(date, new Point(Right - date.Width, 150));
                At("あおぞら市長　様", 13, Left, 180);
                dc.DrawText(T("私は、次の者を代理人と定め、保有個人情報の開示請求に関する一切の権限を委任します。", 13, Right - Left), new Point(Left, 230));

                At("代理人", 13, Left, 310);
                At("住所　架空県あおぞら市ひかり町四丁目5番6号", 13, Left + 30, 340);
                At("氏名　齋藤　花子", 13, Left + 30, 368);
                At("電話　06-0000-5678", 13, Left + 30, 396);

                At("委任者", 13, Left, 460);
                At("住所　架空県あおぞら市ひかり町一丁目2番3号", 13, Left + 30, 490);
                At("氏名　髙橋　一郎", 13, Left + 30, 518);
                At("電話　03-0000-1234", 13, Left + 30, 546);

                // The seal: a circle with the family name written top to bottom.
                var seal = new SolidColorBrush(Color.FromRgb(150, 60, 60));
                var sealFace = new Typeface(new FontFamily("MS Gothic, Yu Gothic"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);
                double cx = 225, cy = 526;
                dc.DrawEllipse(null, new Pen(seal, 1.6), new Point(cx, cy), 15, 15);
                foreach (var (ch, dy) in new[] { ("髙", -11.0), ("橋", 0.0) })
                {
                    var ft = new FormattedText(ch, CultureInfo.GetCultureInfo("ja-JP"), FlowDirection.LeftToRight, sealFace, 10, seal, 1.0);
                    dc.DrawText(ft, new Point(cx - ft.Width / 2, cy + dy));
                }
                dc.Pop();
                dc.Pop();
            }
            var rtb = new RenderTargetBitmap(wpx, hpx, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(dv);
            var gray = new FormatConvertedBitmap(rtb, PixelFormats.Gray8, null, 0);
            var pixels = new byte[wpx * hpx];
            gray.CopyPixels(pixels, wpx, 0);
            w.WriteStream(num, "/Type /XObject /Subtype /Image /Width " + wpx + " /Height " + hpx +
                               " /ColorSpace /DeviceGray /BitsPerComponent 8 /Filter /FlateDecode", MiniPdfWriter.ZlibCompress(pixels));
        }

        // ------------------------------------------------------------------ fonts and text

        /// <summary>A non-embedded Japanese font. Half-width ASCII (CIDs 1-95 and 231-325 in Adobe-Japan1) is 500 units wide.</summary>
        private static int WriteFont(MiniPdfWriter w, string baseFont)
        {
            int font = w.Reserve(), cid = w.Reserve(), desc = w.Reserve();
            w.WriteObject(desc, "<< /Type /FontDescriptor /FontName /" + baseFont + " /Flags 6 /FontBBox [0 -141 1000 859] /ItalicAngle 0 " +
                                "/Ascent 859 /Descent -141 /CapHeight 709 /StemV 80 >>");
            w.WriteObject(cid, "<< /Type /Font /Subtype /CIDFontType0 /BaseFont /" + baseFont +
                               " /CIDSystemInfo << /Registry (Adobe) /Ordering (Japan1) /Supplement 2 >> /FontDescriptor " + desc +
                               " 0 R /DW 1000 /W [1 95 500 231 632 500] >>");
            w.WriteObject(font, "<< /Type /Font /Subtype /Type0 /BaseFont /" + baseFont + " /Encoding /UniJIS-UCS2-H /DescendantFonts [" + cid + " 0 R] >>");
            return font;
        }

        private static string F(double v) => MiniPdfWriter.F(v);

        /// <summary>Width in em: half-width ASCII is 0.5, everything else 1 (matches the /W of <see cref="WriteFont"/>).</summary>
        internal static double Ems(string s)
        {
            double n = 0;
            foreach (char ch in s) n += ch >= 0x20 && ch <= 0x7E ? 0.5 : 1.0;
            return n;
        }

        private sealed class Content
        {
            private readonly StringBuilder _sb = new StringBuilder();
            public override string ToString() => _sb.ToString();
            public void Raw(string s) => _sb.Append(s);

            public void Text(string font, double size, double x, double y, string s, double gray = 0)
            {
                if (gray > 0) _sb.Append("q ").Append(F(gray)).Append(" g ");
                _sb.Append("BT /").Append(font).Append(' ').Append(F(size)).Append(" Tf ").Append(F(x)).Append(' ').Append(F(y)).Append(" Td <");
                foreach (char ch in s)
                {
                    if (char.IsSurrogate(ch)) throw new ArgumentException("UCS-2 only", nameof(s));
                    _sb.Append(((int)ch).ToString("X4", CultureInfo.InvariantCulture));
                }
                _sb.Append("> Tj ET");
                _sb.Append(gray > 0 ? " Q\n" : "\n");
            }

            public void TextRight(string font, double size, double right, double y, string s) => Text(font, size, right - Ems(s) * size, y, s);
            public void TextCenter(string font, double size, double center, double y, string s, double gray = 0) =>
                Text(font, size, center - Ems(s) * size / 2, y, s, gray);

            public void Line(double x1, double y1, double x2, double y2, double width) =>
                _sb.Append(F(width)).Append(" w ").Append(F(x1)).Append(' ').Append(F(y1)).Append(" m ").Append(F(x2)).Append(' ').Append(F(y2)).Append(" l S\n");

            public void Rect(double x, double y, double w, double h, double width) =>
                _sb.Append(F(width)).Append(" w ").Append(F(x)).Append(' ').Append(F(y)).Append(' ').Append(F(w)).Append(' ').Append(F(h)).Append(" re S\n");

            /// <summary>Writes the text wrapped to <paramref name="width"/>; returns the baseline below the last line.</summary>
            public double Paragraph(string font, double size, double x, double y, double width, double leading, string s)
            {
                foreach (var line in Wrap(s, width / size))
                {
                    Text(font, size, x, y, line);
                    y -= leading;
                }
                return y + leading;
            }
        }

        /// <summary>
        /// Breaks between Japanese characters; a run of half-width ASCII (a phone number) is never split, and closing
        /// punctuation stays on the line before and an opening bracket
        /// moves to the next line (simple kinsoku).
        /// </summary>
        internal static List<string> Wrap(string s, double maxEms)
        {
            const string NoLineStart = "、。，．）」』】", NoLineEnd = "（「『【";
            var tokens = new List<string>();
            for (int i = 0; i < s.Length;)
            {
                int j = i + 1;
                if (s[i] > 0x20 && s[i] <= 0x7E) while (j < s.Length && s[j] > 0x20 && s[j] <= 0x7E) j++;
                tokens.Add(s.Substring(i, j - i));
                i = j;
            }
            var lines = new List<string>();
            var cur = new StringBuilder();
            double ems = 0;
            foreach (var t in tokens)
            {
                double tw = Ems(t);
                if (ems + tw > maxEms && cur.Length > 0 && NoLineStart.IndexOf(t[0]) < 0)
                {
                    // An opening bracket at the end of the line moves down with the token that follows it.
                    string carry = cur.Length > 1 && NoLineEnd.IndexOf(cur[cur.Length - 1]) >= 0 ? cur[cur.Length - 1].ToString() : "";
                    if (carry.Length > 0) cur.Length--;
                    lines.Add(cur.ToString());
                    cur.Clear().Append(carry);
                    ems = Ems(carry);
                }
                cur.Append(t);
                ems += tw;
            }
            if (cur.Length > 0) lines.Add(cur.ToString());
            return lines;
        }
    }
}
