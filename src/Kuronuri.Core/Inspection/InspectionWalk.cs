using System;
using System.Collections.Generic;
using System.Linq;
using Kuronuri.Core.Geometry;
using Kuronuri.Core.Model;

namespace Kuronuri.Core.Inspection
{
    /// <summary>
    /// The way through the items, one at a time in display order (ARCHITECTURE §11.11). The place is kept by item id, so
    /// items drawn, moved or deleted meanwhile do not lose it.
    /// </summary>
    public sealed class InspectionWalk
    {
        private readonly HashSet<Guid>? _only;
        private List<RedactionItem> _order = new List<RedactionItem>();
        private int _index;   // place of the current item; after it was deleted, the place it had

        /// <param name="targets">See <see cref="Targets"/>.</param>
        /// <param name="only">Walk only these items (chosen once: a mark changed on the way does not move the others); null for all.</param>
        /// <param name="start">First item to show; the first of all when null or not in the walk.</param>
        public InspectionWalk(IEnumerable<RedactionItem> targets, IEnumerable<Guid>? only = null, Guid? start = null)
        {
            _only = only == null ? null : new HashSet<Guid>(only);
            _order = Filter(targets);
            if (start is Guid s && GoTo(s)) return;
            CurrentId = _order.Count > 0 ? _order[0].Id : (Guid?)null;
            Finished = _order.Count == 0;
        }

        /// <summary>Items on the pages of the disclosure PDF, in display order.</summary>
        public static List<RedactionItem> Targets(IEnumerable<RedactionItem> items, PageLayout layout, IReadOnlyList<PageInfo> pages) =>
            CoordMap.InDisplayOrder(items.Where(i => !layout.IsExcluded(i.PageIndex)), layout, pages);

        public Guid? CurrentId { get; private set; }

        /// <summary>The item being looked at, as it is now; null after the end, or when it was deleted.</summary>
        public RedactionItem? Current => Finished ? null : _order.FirstOrDefault(i => i.Id == CurrentId);

        /// <summary>The last item was passed.</summary>
        public bool Finished { get; private set; }

        /// <summary>Only a part of the items is walked.</summary>
        public bool Partial => _only != null;

        public int Count => _order.Count;

        /// <summary>1-based place of the current item.</summary>
        public int Position => Math.Min(_index, Math.Max(0, _order.Count - 1)) + 1;

        /// <summary>The items or the page layout changed.</summary>
        public void Update(IEnumerable<RedactionItem> targets)
        {
            var before = new HashSet<Guid>(_order.Take(_index).Select(x => x.Id));
            _order = Filter(targets);
            int i = _order.FindIndex(x => x.Id == CurrentId);
            // The current item is gone: its place is behind those that were before it. Some of them may have gone with it
            // (its whole page excluded), so the old number would skip items nobody has looked at.
            _index = i >= 0 ? i : _order.FindLastIndex(x => before.Contains(x.Id)) + 1;
        }

        /// <returns>false when the item is not part of this walk (nothing changes).</returns>
        public bool GoTo(Guid id)
        {
            int i = _order.FindIndex(x => x.Id == id);
            if (i < 0) return false;
            _index = i; CurrentId = id; Finished = false;
            return true;
        }

        /// <summary>Next: past the last item the walk is finished. When the current item was deleted, the one now at its place.</summary>
        public void Next()
        {
            if (Finished) return;
            int to = Current == null ? _index : _index + 1;
            if (to >= _order.Count) { Finished = true; return; }
            GoTo(_order[to].Id);
        }

        /// <summary>Previous: from the end, back to the last item.</summary>
        /// <returns>false when there is none.</returns>
        public bool Previous()
        {
            int to = Finished ? _order.Count - 1 : Math.Min(_index, _order.Count) - 1;
            return to >= 0 && GoTo(_order[to].Id);
        }

        private List<RedactionItem> Filter(IEnumerable<RedactionItem> targets) =>
            targets.Where(i => _only == null || _only.Contains(i.Id)).ToList();
    }

    /// <summary>What to show of a page for one item: its box with room around it, as large as fits (ARCHITECTURE §11.11).</summary>
    public static class InspectionFrame
    {
        /// <summary>Room on each side: about 16 mm, enough for a personal seal beside a name.</summary>
        public const double MarginPt = 45;
        /// <summary>A 300 dpi scan shows its own pixels at about 310 %; much beyond that it only gets coarse.</summary>
        public const double MaxZoom = 4;
        private const double DipPerPt = 96.0 / 72.0;

        /// <param name="box">Bounding box of the item in view coordinates.</param>
        public static BoxD Around(BoxD box, double pageW, double pageH) => new BoxD(
            Math.Max(0, box.L - MarginPt), Math.Max(0, box.T - MarginPt), Math.Min(pageW, box.R + MarginPt), Math.Min(pageH, box.B + MarginPt));

        /// <summary>Zoom (1 = 100 %) at which the area fits the viewport (DIP).</summary>
        public static double Zoom(BoxD area, double viewportW, double viewportH) =>
            Math.Min(MaxZoom, Math.Min(viewportW / (Math.Max(1, area.W) * DipPerPt), viewportH / (Math.Max(1, area.H) * DipPerPt)));
    }
}
