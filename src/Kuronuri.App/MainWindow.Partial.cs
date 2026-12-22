using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Input;
using Kuronuri.Core.Model;
using Kuronuri.Core.Text;

namespace Kuronuri.App
{
    /// <summary>Characters painted only in part: the check and the way from one to the next (ARCHITECTURE §11.8).</summary>
    public partial class MainWindow
    {
        private (int Page, BoxD Box)? _partialMark;          // red frame around the characters being looked at
        private (int ViewPage, int First)? _partialFrom;     // the spot last shown, for next / previous

        public BoxD? PartialMarkFor(int basePage) => _partialMark is { } m && m.Page == basePage ? m.Box : null;

        private void NextPartial_Executed(object sender, ExecutedRoutedEventArgs e) => JumpPartial(+1);
        private void PrevPartial_Executed(object sender, ExecutedRoutedEventArgs e) => JumpPartial(-1);

        private void ClearPartialMark()
        {
            if (_partialMark == null) return;
            _partialMark = null;
            rightCanvas.InvalidateVisual();
        }

        /// <summary>
        /// Reads the text of the pages that have items (kept in memory only) and finds the characters painted in part.
        /// Report is null when the check could not be made.
        /// </summary>
        private (bool Cancelled, PartialPaintReport? Report) CheckPartialPaint(DocumentSession s)
        {
            var items = s.Items.Items.ToList();
            var layout = s.Layout;
            try
            {
                ReadTexts(s, PartialPaint.PagesToRead(items, layout), "塗り半端を調べています…");
                return (false, PartialPaint.Check(items, layout, p => s.CachedText(p)!));
            }
            catch (OperationCanceledException) { return (true, null); }
            catch (Exception ex) when (Recoverable(ex)) { return (false, null); }
        }

        /// <summary>Reads the text of the given original pages that is not in memory yet, so that CachedText has it.</summary>
        /// <exception cref="OperationCanceledException">The user stopped it.</exception>
        private void ReadTexts(DocumentSession s, IEnumerable<int> pages, string title)
        {
            var unread = pages.Distinct().Where(p => s.CachedText(p) == null).ToList();
            if (unread.Count == 0) return;
            RunWithProgress(title, unread.Count, (token, progress) => _worker.Run(() =>
            {
                for (int i = 0; i < unread.Count; i++)
                {
                    token.ThrowIfCancellationRequested();
                    s.ReadText(unread[i]);
                    progress.Report(i + 1);
                }
                return true;
            }, token));
        }

        /// <summary>Goes to the next / previous spot, checked anew so that what has been fixed is not visited again.</summary>
        private void JumpPartial(int dir)
        {
            var s = _session;
            if (s == null || _busy) return;
            rightCanvas.CancelDrag();
            CommitFreeText();
            var (cancelled, report) = CheckPartialPaint(s);
            if (cancelled) return;
            if (report == null) { ShowHint("塗り半端を調べられませんでした"); return; }
            int index = report.NextIndex(_partialFrom, dir);
            if (index < 0)
            {
                ClearPartialMark();
                bool skipped = report.NoTextPages.Count > 0 || report.UncheckedItems > 0;
                ShowHint("塗り半端は見つかりません" + (skipped ? "（文字の位置が分からず、調べていない所があります）" : ""));
                return;
            }
            var spot = report.Spots[index];
            s.Select(spot.ItemIds);
            _partialFrom = (spot.ViewPage, spot.First);
            _partialMark = (spot.Page, spot.Box);
            CenterOnBase(spot.Page, spot.Box);
            rightCanvas.InvalidateVisual();
            ShowHint("塗り半端 " + (index + 1) + " / " + report.Spots.Count + " か所（F9 で次へ、Shift+F9 で前へ）");
        }
    }
}
