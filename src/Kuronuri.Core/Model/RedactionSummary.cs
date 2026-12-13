using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using Kuronuri.Core.Geometry;

namespace Kuronuri.Core.Model
{
    /// <summary>
    /// The redactions grouped by reason, for the 不開示箇所のまとめ (ARCHITECTURE §11.11): which reasons were used, on which pages
    /// and how many times. Page numbers and item numbers are the ones the screen and the 箇所リスト show (view order).
    /// Pure; no PDFium calls. Holds no document text, only the reasons the user typed.
    /// </summary>
    public sealed class RedactionSummary
    {
        public sealed class Group
        {
            internal Group(Reason? reason) { Reason = reason; }

            /// <summary>The reason without its free text; null for items whose reason is not set.</summary>
            public Reason? Reason { get; }

            /// <summary>"1号 個人情報", "号番号なし" or "理由未設定".</summary>
            public string Title => Reason == null ? "理由未設定"
                : (Reason.Code + " " + Reason.Label).Trim() is { Length: > 0 } t ? t : "号番号なし（補足のみ）";

            public List<int> Pages { get; } = new List<int>();
            public List<int> Numbers { get; } = new List<int>();
            public List<string> FreeTexts { get; } = new List<string>();
            public int Count => Numbers.Count;
        }

        private RedactionSummary() { }

        /// <summary>Groups in reason order (by the number in the code, then the code); the unset group, if any, last.</summary>
        public List<Group> Groups { get; } = new List<Group>();

        /// <summary>Items on pages that go into the disclosure PDF.</summary>
        public int Total { get; private set; }

        public int UnsetCount => Groups.Where(g => g.Reason == null).Sum(g => g.Count);

        /// <summary>Pages left out of the disclosure PDF (view numbers, 1-based) and how many items are on them.</summary>
        public List<int> ExcludedPages { get; } = new List<int>();
        public int ExcludedItemCount { get; private set; }

        public static RedactionSummary Build(IEnumerable<RedactionItem> items, PageLayout layout, IReadOnlyList<PageInfo> pages)
        {
            var sum = new RedactionSummary();
            var ordered = CoordMap.InDisplayOrder(items, layout, pages);
            var byKey = new Dictionary<(string, string, bool), Group>();
            for (int k = 0; k < ordered.Count; k++)
            {
                var item = ordered[k];
                if (layout.IsExcluded(item.PageIndex)) { sum.ExcludedItemCount++; continue; }
                var r = item.Reason;
                var key = r == null ? ("", "", true) : (r.Code, r.Label, false);
                if (!byKey.TryGetValue(key, out var g))
                {
                    g = new Group(r == null ? null : new Reason(r.Code, r.Label, ""));
                    byKey[key] = g;
                    sum.Groups.Add(g);
                }
                int page = layout.ViewOf(item.PageIndex) + 1;
                if (!g.Pages.Contains(page)) g.Pages.Add(page);
                g.Numbers.Add(k + 1);
                string free = r?.FreeText?.Trim() ?? "";
                if (free.Length > 0 && !g.FreeTexts.Contains(free)) g.FreeTexts.Add(free);
                sum.Total++;
            }
            for (int v = 0; v < layout.Count; v++) if (layout.IsExcluded(layout.BaseOf(v))) sum.ExcludedPages.Add(v + 1);
            var sorted = sum.Groups.OrderBy(g => g.Reason == null ? 1 : 0).ThenBy(g => LeadingNumber(g.Reason?.Code)).ThenBy(g => g.Reason?.Code ?? "", StringComparer.Ordinal).ToList();
            sum.Groups.Clear();
            sum.Groups.AddRange(sorted);
            foreach (var g in sum.Groups) g.Pages.Sort();
            return sum;
        }

        /// <summary>The number at the start of a code ("3号" → 3, "第10号" → 10); codes without one sort after.</summary>
        private static int LeadingNumber(string? code)
        {
            if (string.IsNullOrEmpty(code)) return int.MaxValue;
            string c = code!.Normalize(NormalizationForm.FormKC);
            int i = 0;
            while (i < c.Length && !char.IsDigit(c[i])) i++;
            int n = 0, start = i;
            while (i < c.Length && c[i] >= '0' && c[i] <= '9' && n < 100000) n = n * 10 + (c[i++] - '0');
            return i > start ? n : int.MaxValue;
        }

        /// <summary>"1〜3, 5, 7〜8": consecutive numbers as ranges.</summary>
        public static string Ranges(IEnumerable<int> numbers)
        {
            var list = numbers.Distinct().OrderBy(x => x).ToList();
            var sb = new StringBuilder();
            for (int i = 0; i < list.Count; i++)
            {
                int start = list[i];
                while (i + 1 < list.Count && list[i + 1] == list[i] + 1) i++;
                if (sb.Length > 0) sb.Append(", ");
                sb.Append(start.ToString(CultureInfo.InvariantCulture));
                if (list[i] != start) sb.Append(list[i] == start + 1 ? ", " : "〜").Append(list[i].ToString(CultureInfo.InvariantCulture));
            }
            return sb.ToString();
        }

        /// <summary>The summary as plain text (shown on screen and saved as a .txt file by the user).</summary>
        public string ToText(string documentName, string appVersion, DateTime createdAt)
        {
            var sb = new StringBuilder();
            sb.Append("不開示箇所のまとめ\r\n");
            sb.Append("文書: ").Append(documentName).Append("\r\n");
            sb.Append("作成: ").Append(createdAt.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)).Append("（公文書くろぬり ").Append(appVersion).Append("）\r\n");
            sb.Append("箇所の数: ").Append(Total.ToString(CultureInfo.InvariantCulture));
            if (UnsetCount > 0) sb.Append("（うち理由未設定 ").Append(UnsetCount.ToString(CultureInfo.InvariantCulture)).Append("）");
            sb.Append("\r\n");
            if (Total == 0) sb.Append("\r\n開示用PDFに入る黒塗り箇所はありません。\r\n");
            foreach (var g in Groups)
            {
                sb.Append("\r\n■ ").Append(g.Title).Append("　").Append(g.Count.ToString(CultureInfo.InvariantCulture)).Append(" 箇所\r\n");
                sb.Append("　ページ: ").Append(Ranges(g.Pages)).Append("\r\n");
                sb.Append("　箇所の番号: ").Append(string.Join(", ", g.Numbers.Select(n => "No." + n.ToString(CultureInfo.InvariantCulture)))).Append("\r\n");
                if (g.FreeTexts.Count > 0) sb.Append("　補足: ").Append(string.Join(" ／ ", g.FreeTexts)).Append("\r\n");
            }
            if (ExcludedPages.Count > 0)
            {
                sb.Append("\r\n開示用PDFに含めないページ: ").Append(Ranges(ExcludedPages));
                if (ExcludedItemCount > 0) sb.Append("（このページの ").Append(ExcludedItemCount.ToString(CultureInfo.InvariantCulture)).Append(" 箇所は上の数に含めていません）");
                sb.Append("\r\n");
            }
            sb.Append("\r\n※ ページと箇所の番号は、公文書くろぬりの画面と確認用PDFの番号です。");
            if (ExcludedPages.Count > 0) sb.Append("開示用PDFでは含めないページを除くため、ページ番号がずれます。");
            sb.Append("\r\n");
            return sb.ToString();
        }
    }
}
