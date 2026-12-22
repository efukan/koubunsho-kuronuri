using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Kuronuri.Core.Model;

namespace Kuronuri.Core.Inspection
{
    /// <summary>What a person decided when looking at an item (ARCHITECTURE §4.5): よい / 直す, or not looked at (未確認).</summary>
    public enum InspectionState { Unchecked, Ok, Fix }

    /// <summary>The mark of one item, valid only while the item still has this fingerprint.</summary>
    public sealed record InspectionMark(Guid ItemId, InspectionState State, string Fingerprint);

    public readonly record struct InspectionCounts(int Ok, int Fix, int Unchecked)
    {
        public int Total => Ok + Fix + Unchecked;
        /// <summary>Items still to be looked at or corrected.</summary>
        public int Remaining => Fix + Unchecked;
        public string Describe() => "よい " + Ok + "・直す " + Fix + "・未確認 " + Unchecked;
    }

    /// <summary>
    /// The marks of "1件ずつ見直す" (ARCHITECTURE §4.5). Kept beside the items, never inside them, so nothing that builds
    /// a disclosure PDF or a print ever sees them. A mark whose fingerprint no longer matches counts as unchecked, but is
    /// kept in memory: undoing the change brings it back. Setting a mark is not an undoable step.
    /// </summary>
    public sealed class InspectionMarks
    {
        private Dictionary<Guid, InspectionMark> _marks = new Dictionary<Guid, InspectionMark>();
        private Dictionary<Guid, InspectionMark> _saved = new Dictionary<Guid, InspectionMark>();

        public event EventHandler? Changed;

        public bool IsModified => _marks.Count != _saved.Count || _marks.Any(m => !_saved.TryGetValue(m.Key, out var s) || s != m.Value);

        public void MarkSaved() => _saved = new Dictionary<Guid, InspectionMark>(_marks);

        /// <summary>Replaces everything with the marks read from a file; they count as saved.</summary>
        public void Reset(IEnumerable<InspectionMark>? marks)
        {
            _marks = new Dictionary<Guid, InspectionMark>();
            foreach (var m in marks ?? Enumerable.Empty<InspectionMark>()) if (m.State != InspectionState.Unchecked) _marks[m.ItemId] = m;
            MarkSaved();
            Changed?.Invoke(this, EventArgs.Empty);
        }

        public void Set(RedactionItem item, InspectionState state)
        {
            if (state == InspectionState.Unchecked) { if (!_marks.Remove(item.Id)) return; }
            else
            {
                var next = new InspectionMark(item.Id, state, Fingerprint(item));
                if (_marks.TryGetValue(item.Id, out var old) && old == next) return;
                _marks[item.Id] = next;
            }
            Changed?.Invoke(this, EventArgs.Empty);
        }

        public InspectionState StateOf(RedactionItem item) =>
            _marks.TryGetValue(item.Id, out var m) && m.Fingerprint == Fingerprint(item) ? m.State : InspectionState.Unchecked;

        public InspectionCounts Count(IEnumerable<RedactionItem> items)
        {
            int ok = 0, fix = 0, none = 0;
            foreach (var i in items)
                switch (StateOf(i))
                {
                    case InspectionState.Ok: ok++; break;
                    case InspectionState.Fix: fix++; break;
                    default: none++; break;
                }
            return new InspectionCounts(ok, fix, none);
        }

        /// <summary>The marks that hold for the items as they are now, in item order: what is written to the review PDF.</summary>
        public List<InspectionMark> Current(IEnumerable<RedactionItem> items) =>
            items.Where(i => StateOf(i) != InspectionState.Unchecked).Select(i => _marks[i.Id]).ToList();

        /// <summary>
        /// SHA-256 over the page, the shapes (kind, coordinates and width, rounded) and the reason. The style, the
        /// page order and the user rotation do not change what an item covers and are left out.
        /// </summary>
        public static string Fingerprint(RedactionItem item)
        {
            using (var ms = new MemoryStream())
            using (var w = new BinaryWriter(ms, Encoding.UTF8))
            using (var sha = SHA256.Create())
            {
                w.Write(item.PageIndex);
                w.Write(item.Shapes.Count);
                foreach (var s in item.Shapes)
                {
                    if (s is RectShape r) { w.Write((byte)1); Num(w, r.X); Num(w, r.Y); Num(w, r.W); Num(w, r.H); }
                    else
                    {
                        var st = (StrokeShape)s;
                        w.Write((byte)2); Num(w, st.WidthPt); w.Write(st.Points.Count);
                        foreach (var p in st.Points) { Num(w, p.X); Num(w, p.Y); }
                    }
                }
                w.Write(item.Reason != null);
                if (item.Reason != null) { w.Write(item.Reason.Code); w.Write(item.Reason.Label); w.Write(item.Reason.FreeText); }   // length-prefixed
                w.Flush();
                byte[] data = ms.ToArray();
                try { return BitConverter.ToString(sha.ComputeHash(data)).Replace("-", "").ToLowerInvariant(); }
                finally { Array.Clear(data, 0, data.Length); }
            }
        }

        /// <summary>Rounded to 1e-9 pt: writing a double as JSON and reading it back can change its last bit on .NET
        /// Framework (x64), and the mark would be lost on reopening. -0 and 0 are the same place.</summary>
        private static void Num(BinaryWriter w, double v) => w.Write(Math.Round(v, 9) + 0.0);
    }
}
