using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Kuronuri.Core.Geometry;
using Kuronuri.Core.Inspection;
using Kuronuri.Core.Model;

namespace Kuronuri.App
{
    /// <summary>
    /// "1件ずつ見直す" (ARCHITECTURE §11.11): the items one at a time, enlarged beside the original, with a mark for each.
    /// The marks, the order and the size of the frame are in Core (<see cref="InspectionMarks"/>, <see cref="InspectionWalk"/>).
    /// </summary>
    public partial class MainWindow
    {
        private InspectionWalk? _walk;   // null: not inspecting
        private (bool Thumbs, bool TwoPane, Tool Tool, FitMode Fit, double Zoom) _beforeWalk;

        public bool Inspecting => _walk != null;
        public Guid? InspectedId => _walk?.Current?.Id;

        private List<RedactionItem> InspectionTargets(DocumentSession s) => InspectionWalk.Targets(s.Items.Items, s.Layout, s.Pages);

        private void Inspect_Executed(object sender, ExecutedRoutedEventArgs e)
        {
            if (_walk == null || _walk.Finished) StartInspection(null);
        }

        private void InspectOk_Click(object sender, RoutedEventArgs e) => MarkInspected(InspectionState.Ok);
        private void InspectFix_Click(object sender, RoutedEventArgs e) => MarkInspected(InspectionState.Fix);
        private void InspectPrev_Click(object sender, RoutedEventArgs e) => StepInspection(-1);
        private void InspectNext_Click(object sender, RoutedEventArgs e) => StepInspection(+1);
        private void InspectEnd_Click(object sender, RoutedEventArgs e) => EndInspection();
        private void InspectOnlyFix_Click(object sender, RoutedEventArgs e) => StartInspection(m => m == InspectionState.Fix);
        private void InspectOnlyUnchecked_Click(object sender, RoutedEventArgs e) => StartInspection(m => m == InspectionState.Unchecked);

        /// <param name="only">Walk only the items whose mark is one of these; null for all, from the first one without a mark.</param>
        private void StartInspection(Func<InspectionState, bool>? only)
        {
            var s = _session;
            if (s == null || _busy) return;
            rightCanvas.CancelDrag();
            CommitFreeText();
            var targets = InspectionTargets(s);
            var chosen = only == null ? targets : targets.Where(i => only(s.Marks.StateOf(i))).ToList();
            if (chosen.Count == 0)
            {
                ShowHint(s.Items.Count == 0 ? "見直す箇所がありません" : targets.Count == 0 ? "見直す箇所がありません（開示用PDFから除いたページの箇所は見直しません）" : "当てはまる箇所がありません");
                return;
            }
            var start = only == null ? targets.FirstOrDefault(i => s.Marks.StateOf(i) == InspectionState.Unchecked)?.Id : null;
            bool first = _walk == null;
            _walk = new InspectionWalk(targets, only == null ? null : chosen.Select(i => i.Id), start);
            if (first) EnterInspectionLayout();
            ShowInspected();
        }

        /// <summary>The hand, and the original beside the preview; the page list gives way when there is no room for both panes.</summary>
        private void EnterInspectionLayout()
        {
            _beforeWalk = (showThumbs.IsChecked, twoPane.IsChecked, _tool, _view.Fit, _view.Zoom);
            infoBar.Hide();   // it lies over the top of the page
            ClearPartialMark();
            SetTool(Tool.Hand);
            inspectBar.Visibility = Visibility.Visible;
            twoPane.IsChecked = true;
            if (PaneSpace() < 2 * MinPaneWidth + 4 + PaneHysteresis) showThumbs.IsChecked = false;
            UpdateLayout();
            UpdatePanes();
            UpdateLayout();   // the view knows the size of the pane before the item is fitted to it
        }

        /// <param name="restoreView">false when the document or the window is being closed.</param>
        private void EndInspection(bool restoreView = true)
        {
            if (_walk == null) return;
            if (restoreView) CommitFreeText();
            var last = _walk.Current;
            _walk = null;
            inspectBar.Visibility = Visibility.Collapsed;
            twoPane.IsChecked = _beforeWalk.TwoPane;
            showThumbs.IsChecked = _beforeWalk.Thumbs;
            SetTool(_beforeWalk.Tool);
            if (!restoreView || _session == null) return;
            UpdateLayout();
            if (_beforeWalk.Fit == FitMode.None) _view.SetZoom(_beforeWalk.Zoom); else _view.SetFit(_beforeWalk.Fit);
            if (last != null && _beforeWalk.Fit != FitMode.Page) CenterOnBase(last.PageIndex, ShapeOps.Box(last));
            leftCanvas.InvalidateVisual();
            rightCanvas.InvalidateVisual();
        }

        // ------------------------------------------------------------------ showing the item

        private void ShowInspected()
        {
            var s = _session;
            if (s == null || _walk == null) return;
            var item = _walk.Current;
            s.Select(item == null ? new Guid[0] : new[] { item.Id });   // number keys, the reason box and the menu work on it
            FrameInspected();
            UpdateInspectBar();
            ShowHint(item == null ? "" : "Enter: よい・F: 直す・← →: 前後の箇所・Q: 黒塗りを透過・Esc: 終える");   // also replaces what was said about the item before
            rightCanvas.Focus();
            leftCanvas.InvalidateVisual();
            rightCanvas.InvalidateVisual();
        }

        private void FrameInspected()
        {
            var s = _session;
            if (s == null || !(_walk?.Current is RedactionItem item)) return;
            int view = s.ViewOf(item.PageIndex);
            var (pw, ph) = s.ViewSize(view);
            var area = InspectionFrame.Around(InspectedBox(s, item), pw, ph);
            _view.CenterOn(view, (area.L + area.R) / 2, (area.T + area.B) / 2, InspectionFrame.Zoom(area, _view.ViewportW, _view.ViewportH));
        }

        private static BoxD InspectedBox(DocumentSession s, RedactionItem item)
        {
            var p = s.Pages[item.PageIndex];
            return ShapeOps.Box(CoordMap.ToView(s.Layout.RotationOf(item.PageIndex), p.Width, p.Height, item));
        }

        /// <summary>Whether any of the item is on the screen now.</summary>
        private bool InspectedInView(DocumentSession s, RedactionItem item)
        {
            int view = s.ViewOf(item.PageIndex);
            if (!_view.IsVisible(view)) return false;
            var (ox, oy) = _view.PageOrigin(view);
            double k = _view.DipPerPt;
            var b = InspectedBox(s, item);
            return ox + b.R * k > 0 && ox + b.L * k < _view.ViewportW && oy + b.B * k > 0 && oy + b.T * k < _view.ViewportH;
        }

        // ------------------------------------------------------------------ marks and steps

        /// <summary>Gives the mark and goes on; not for an item that is not, or not yet clearly, on the screen.</summary>
        private void MarkInspected(InspectionState state)
        {
            var s = _session;
            if (s == null || _walk == null || _busy || rightCanvas.IsDragging) return;
            CommitFreeText();   // may change the item: the mark is for what it is afterwards
            if (_walk.Finished) return;
            if (!(_walk.Current is RedactionItem item)) { StepInspection(+1); return; }   // deleted, or its page excluded
            if (!InspectedInView(s, item))
            {
                ShowInspected();
                ShowHint("見直している箇所へ戻りました。確かめてから、もう一度押してください");
                return;
            }
            UpdateLayout();   // draws what is pending: IsSharp tells about the last draw, which may still be the item before
            if (!rightCanvas.IsSharp || (leftHost.IsVisible && !leftCanvas.IsSharp)) { ShowHint("拡大した表示を準備しています。はっきり表示されてから押してください"); return; }
            s.Marks.Set(item, state);
            StepInspection(+1);
        }

        private void StepInspection(int dir)
        {
            if (_session == null || _walk == null || _busy || rightCanvas.IsDragging) return;
            CommitFreeText();
            if (dir > 0) _walk.Next();
            else if (!_walk.Previous()) { ShowHint("最初の箇所です"); return; }
            ShowInspected();
        }

        /// <summary>Items or the page layout changed: keep the place, show the new numbers. The view stays where it is.</summary>
        private void RefreshInspection()
        {
            if (_session == null || _walk == null) return;
            _walk.Update(InspectionTargets(_session));
            UpdateInspectBar();
        }

        private void Marks_Changed(object? sender, EventArgs e)
        {
            UpdateInspectBar();
            UpdateStatus();
        }

        private void UpdateInspectBar()
        {
            var s = _session;
            if (s == null || _walk == null) return;
            var counts = s.Marks.Count(InspectionTargets(s));
            bool end = _walk.Finished;
            inspectTitle.Text = end ? "見直しが終わりました" : "見直し " + _walk.Position + " / " + Math.Max(_walk.Position, _walk.Count) + (_walk.Partial ? "（絞り込み中）" : "");
            inspectCounts.Text = (_walk.Partial && !end ? "全体: " : "") + counts.Describe();
            var item = _walk.Current;
            inspectState.Text = end ? "" : item == null ? "この箇所は対象から外れました（削除、またはページの除外）" :
                s.Marks.StateOf(item) switch { InspectionState.Ok => "今の印: よい", InspectionState.Fix => "今の印: 直す", _ => "今の印: 未確認" };
            inspectState.SetResourceReference(TextBlock.ForegroundProperty,
                item != null && s.Marks.StateOf(item) == InspectionState.Fix ? "Text.Warn" : "Text.Secondary");
            inspectSteps.Visibility = end ? Visibility.Collapsed : Visibility.Visible;
            inspectAgain.Visibility = end ? Visibility.Visible : Visibility.Collapsed;
            inspectOnlyFix.Visibility = counts.Fix > 0 ? Visibility.Visible : Visibility.Collapsed;
            inspectOnlyUnchecked.Visibility = counts.Unchecked > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        // ------------------------------------------------------------------ keyboard

        /// <summary>Keys while inspecting. Arrows never move an item here, so that looking cannot shift a redaction.</summary>
        /// <returns>true when the key was used.</returns>
        private bool InspectKey(Key key, ModifierKeys mods, bool repeat)
        {
            var s = _session;
            if (s == null || _walk == null) return false;
            var focused = Keyboard.FocusedElement;
            if (focused is MenuItem || focused is ComboBoxItem || (focused is ComboBox c && c.IsDropDownOpen)) return false;
            if (mods == ModifierKeys.Shift && (key == Key.Left || key == Key.Right || key == Key.Up || key == Key.Down)) return true;
            if (mods != ModifierKeys.None) return false;
            switch (key)
            {
                case Key.Left: StepInspection(-1); return true;
                case Key.Right: StepInspection(+1); return true;
                case Key.Up: _view.ScrollBy(0, -40); return true;
                case Key.Down: _view.ScrollBy(0, 40); return true;
                case Key.Enter:
                    if (repeat) return true;   // a held key would mark items nobody has looked at
                    if (s.Grouper.EditingId != null)
                    {
                        s.Grouper.Close();
                        ShowHint("手書きを区切りました。もう一度 Enter を押すと「よい」を付けます");
                        return true;
                    }
                    MarkInspected(InspectionState.Ok);
                    return true;
                case Key.F: if (!repeat) MarkInspected(InspectionState.Fix); return true;
                case Key.Escape: EndInspection(); return true;
                default: return false;
            }
        }
    }
}
