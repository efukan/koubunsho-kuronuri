using System;
using System.Collections.Generic;
using System.Linq;
using Kuronuri.Core.Geometry;
using Kuronuri.Core.Model;
using Kuronuri.Core.Text;

namespace Kuronuri.App
{
    /// <summary>
    /// "この文字をほかの場所でも探す": the words under the selected items are looked for in the whole document
    /// (ARCHITECTURE §11.5). The words are kept in memory only, never in a file, the settings or the clipboard (§13).
    /// </summary>
    public partial class MainWindow
    {
        private SearchOrigins? _boxOrigins;   // the words this put into the search box, and the items they came from
        private SearchOrigins? _rowOrigins;   // those of the search whose result is listed; null for an ordinary search
        private List<string> _rowTerms = new List<string>();   // the terms of that search (TextHit.Terms are indexes into it)

        private void FindElsewhere()
        {
            var s = _session;
            if (s == null || _busy) return;
            rightCanvas.CancelDrag();
            CommitFreeText();   // the reason is inherited with its free text
            var items = CoordMap.InDisplayOrder(s.SelectedItems, s.Layout, s.Pages);
            if (items.Count == 0) return;
            try { ReadTexts(s, items.Select(i => i.PageIndex), "文字を読み取っています…"); }
            catch (OperationCanceledException) { return; }
            catch (Exception ex) when (Recoverable(ex)) { UnexpectedError("文字を読み取れませんでした", ex); return; }

            var origins = new SearchOrigins();
            int noText = 0, tooShort = 0;
            foreach (var item in items)
            {
                var found = CoveredText.Read(s.CachedText(item.PageIndex)!, item);
                if (!found.HasText) noText++;
                tooShort += found.TooShort;
                foreach (var w in found.Words) origins.Add(w, item);
            }
            if (origins.Words.Count == 0)
            {
                if (tooShort == 0)
                    Notify(InfoSeverity.Warning, "この箇所の文字は探せません",
                        "箇所の下に文字情報がありません（スキャン画像・手書きなど）。同じ文字がほかの場所に無いか、目視で確認してください。");
                else
                    Notify(InfoSeverity.Warning, "この箇所の文字は探しませんでした",
                        "箇所の下の語が " + CoveredText.MinLetters + " 文字に満たないため、関係のない所にも当たります。必要なら、検索欄に語句を入れて探してください。" +
                        (noText > 0 ? "\n" + SearchNotes.LeftOut(noText, 0) : ""));
                return;
            }

            showList.IsChecked = true;
            sidePanel.SelectedItem = searchTab;
            _boxOrigins = origins;
            searchBox.Text = string.Join(Environment.NewLine, origins.Words.Select(w => w.Text));
            regexCheck.IsChecked = false;        // the words are not patterns
            ignoreSpaceCheck.IsChecked = true;   // a word over a line end matches only without the break
            RunSearch(SearchNotes.LeftOut(noText, tooShort));
        }

        /// <summary>The items the words of the listed search were read from, as they are now.</summary>
        private List<RedactionItem> SearchSources(DocumentSession s) => _rowOrigins?.Current(s.Items.Find) ?? new List<RedactionItem>();

        private Reason? ReasonForHit(DocumentSession s, TextHit hit) =>
            _rowOrigins == null ? _currentReason : _rowOrigins.ReasonFor(hit.Terms.Select(k => _rowTerms[k]), s.Items.Find, _currentReason);

        /// <summary>Another document was opened: words read from the last one do not stay in the search box, nor in its undo history.</summary>
        private void ForgetFoundWords()
        {
            if (_boxOrigins == null) return;
            _boxOrigins = null;
            searchBox.IsUndoEnabled = false;
            searchBox.Clear();
            searchBox.IsUndoEnabled = true;
        }
    }
}
