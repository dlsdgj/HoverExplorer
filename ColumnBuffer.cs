using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace HoverExplorer
{
    /// <summary>量出一行前 count 个 UTF-16 单元的像素宽度（由 UI 层用与绘制相同的字体/标志实现）。</summary>
    public interface ITextMeasure
    {
        float Prefix(string line, int count);
    }

    /// <summary>每行一个 [Start,End) 区间；Start==End 表示插入点。</summary>
    public sealed class ColumnSel
    {
        public int Top;
        public int[] Start;
        public int[] End;
        public int Count { get { return Start.Length; } }
        public int RealCount
        {
            get
            {
                int n = 0;
                for (int i = 0; i < Count; i++) if (Start[i] >= 0) n++;
                return n;
            }
        }
        public ColumnSel(int top, int[] s, int[] e) { Top = top; Start = s; End = e; }
        public ColumnSel Clone() { return new ColumnSel(Top, (int[])Start.Clone(), (int[])End.Clone()); }
        public bool IsCaret
        {
            get
            {
                bool any = false;
                for (int i = 0; i < Count; i++)
                {
                    if (Start[i] < 0) continue;
                    any = true;
                    if (Start[i] != End[i]) return false;
                }
                return any;
            }
        }
    }

    public sealed class ColumnBuffer
    {
        private sealed class Snap
        {
            public string[] Lines;
            public ColumnSel Sel;
            public Snap(string[] lines, ColumnSel sel) { Lines = lines; Sel = sel; }
        }

        private readonly List<string> _lines = new List<string> { "" };
        private readonly Stack<Snap> _undo = new Stack<Snap>();
        private readonly Stack<Snap> _redo = new Stack<Snap>();

        public IList<string> Lines { get { return _lines; } }
        public ColumnSel Sel { get; private set; }
        public event Action Changed;

        private void RaiseChanged() { if (Changed != null) Changed(); }

        public void Load(IEnumerable<string> lines, bool clearHistory)
        {
            _lines.Clear();
            _lines.AddRange(lines);
            if (_lines.Count == 0) _lines.Add("");
            Sel = null;
            if (clearHistory) { _undo.Clear(); _redo.Clear(); }
            RaiseChanged();
        }

        public void Load(IEnumerable<string> lines) { Load(lines, true); }

        public void Replace(IList<string> newLines)
        {
            if (newLines.Count != _lines.Count) throw new ArgumentException("行数必须一致");
            Push();
            for (int i = 0; i < newLines.Count; i++) _lines[i] = newLines[i];
            Sel = null;
            RaiseChanged();
        }

        public void SetSel(ColumnSel s) { Sel = s; RaiseChanged(); }
        public static ColumnSel Caret(int line, int col) { return new ColumnSel(line, new[] { col }, new[] { col }); }

        // Ctrl+点击：把该行加入选区；同一行再次点击则把光标移到新位置，不产生重复光标。
        public void AddCaret(int line, int col)
        {
            line = Clamp(line, 0, _lines.Count - 1);
            col = Clamp(col, 0, _lines[line].Length);
            if (Sel == null) { Sel = Caret(line, col); RaiseChanged(); return; }
            int lo = Sel.Top, hi = Sel.Top + Sel.Count - 1;
            int nlo = Math.Min(lo, line), nhi = Math.Max(hi, line);
            int n = nhi - nlo + 1;
            var s = new int[n];
            var e = new int[n];
            for (int i = 0; i < n; i++) { s[i] = -1; e[i] = -1; }
            for (int i = 0; i < Sel.Count; i++)
            {
                int r = Sel.Top + i;
                s[r - nlo] = Sel.Start[i];
                e[r - nlo] = Sel.End[i];
            }
            s[line - nlo] = col;
            e[line - nlo] = col;
            Sel = new ColumnSel(nlo, s, e);
            RaiseChanged();
        }

        private static int Clamp(int v, int lo, int hi) { return v < lo ? lo : (v > hi ? hi : v); }

        public static int HitIndex(string line, float x, ITextMeasure m)
        {
            if (line.Length == 0 || x <= 0) return 0;
            int lo = 0, hi = line.Length;
            while (lo < hi)
            {
                int mid = (lo + hi) >> 1;
                if (m.Prefix(line, mid) < x) lo = mid + 1;
                else hi = mid;
            }
            int best = lo;
            if (lo > 0 && x - m.Prefix(line, lo - 1) <= m.Prefix(line, lo) - x) best = lo - 1;
            return FixSurrogate(line, best);
        }

        private static int FixSurrogate(string s, int i)
        {
            return i > 0 && i < s.Length && char.IsLowSurrogate(s[i]) && char.IsHighSurrogate(s[i - 1]) ? i - 1 : i;
        }

        public ColumnSel BoxFromPixels(int lineA, int lineB, float xA, float xB, ITextMeasure m)
        {
            int l1 = Clamp(Math.Min(lineA, lineB), 0, _lines.Count - 1);
            int l2 = Clamp(Math.Max(lineA, lineB), 0, _lines.Count - 1);
            float xl = Math.Min(xA, xB), xr = Math.Max(xA, xB);
            int n = l2 - l1 + 1;
            var s = new int[n];
            var e = new int[n];
            for (int i = 0; i < n; i++)
            {
                string ln = _lines[l1 + i];
                s[i] = HitIndex(ln, xl, m);
                e[i] = HitIndex(ln, xr, m);
            }
            return new ColumnSel(l1, s, e);
        }

        private void Push()
        {
            _undo.Push(new Snap(_lines.ToArray(), Sel == null ? null : Sel.Clone()));
            _redo.Clear();
            if (_undo.Count > 500)
            {
                var a = _undo.ToArray();
                _undo.Clear();
                int keep = Math.Min(400, a.Length);
                for (int i = keep - 1; i >= 0; i--) _undo.Push(a[i]);
            }
        }

        public void Insert(string text)
        {
            if (Sel == null || string.IsNullOrEmpty(text)) return;
            string[] parts = text.Replace("\r\n", "\n").Split('\n');
            if (parts.Length > 1 && parts[parts.Length - 1].Length == 0)
            {
                var tmp = new string[parts.Length - 1];
                Array.Copy(parts, tmp, tmp.Length);
                parts = tmp;
            }
            int real = Sel.RealCount;
            if (real == 0) return;
            bool perLine = parts.Length == real && parts.Length > 1;
            Push();
            int made = 0;
            for (int i = 0; i < Sel.Count; i++)
            {
                int r = Sel.Top + i;
                if (Sel.Start[i] < 0 || r < 0 || r >= _lines.Count) continue;
                string ln = _lines[r];
                string t = perLine ? parts[made] : string.Concat(parts);
                t = t.Replace("\t", " ");
                _lines[r] = ln.Substring(0, Sel.Start[i]) + t + ln.Substring(Sel.End[i]);
                Sel.Start[i] = Sel.End[i] = Sel.Start[i] + t.Length;
                made++;
            }
            RaiseChanged();
        }

        public void Delete(bool backspace)
        {
            if (Sel == null) return;
            if (Sel.IsCaret)
            {
                bool any = false;
                for (int i = 0; i < Sel.Count; i++)
                {
                    int r = Sel.Top + i;
                    if (Sel.Start[i] < 0 || r < 0 || r >= _lines.Count) continue;
                    string ln = _lines[r];
                    if (backspace ? Sel.Start[i] > 0 : Sel.Start[i] < ln.Length) { any = true; break; }
                }
                if (!any) return;
            }
            Push();
            for (int i = 0; i < Sel.Count; i++)
            {
                int r = Sel.Top + i;
                if (Sel.Start[i] < 0 || r < 0 || r >= _lines.Count) continue;
                string ln = _lines[r];
                int s = Sel.Start[i], e = Sel.End[i];
                if (s == e)
                {
                    if (backspace) { if (s == 0) continue; s = Prev(ln, s); }
                    else { if (e >= ln.Length) continue; e = Next(ln, e); }
                }
                if (s < 0) s = 0;
                if (e > ln.Length) e = ln.Length;
                _lines[r] = ln.Substring(0, s) + ln.Substring(e);
                Sel.Start[i] = Sel.End[i] = s;
            }
            RaiseChanged();
        }

        public string SelectedText()
        {
            if (Sel == null) return "";
            var sb = new StringBuilder();
            bool first = true;
            for (int i = 0; i < Sel.Count; i++)
            {
                int r = Sel.Top + i;
                if (Sel.Start[i] < 0 || r < 0 || r >= _lines.Count) continue;
                if (!first) sb.Append('\n');
                first = false;
                string ln = _lines[r];
                int a = Clamp(Sel.Start[i], 0, ln.Length);
                int b = Clamp(Sel.End[i], a, ln.Length);
                sb.Append(ln, a, b - a);
            }
            return sb.ToString();
        }

        public static int Prev(string s, int i)
        {
            if (i <= 0) return 0;
            return i >= 2 && char.IsLowSurrogate(s[i - 1]) && char.IsHighSurrogate(s[i - 2]) ? i - 2 : i - 1;
        }

        public static int Next(string s, int i)
        {
            if (i >= s.Length) return s.Length;
            return char.IsHighSurrogate(s[i]) && i + 1 < s.Length && char.IsLowSurrogate(s[i + 1]) ? i + 2 : i + 1;
        }

        public void MoveHorizontal(int dir)
        {
            if (Sel == null) return;
            for (int i = 0; i < Sel.Count; i++)
            {
                int r = Sel.Top + i;
                if (Sel.Start[i] < 0 || r < 0 || r >= _lines.Count) continue;
                string ln = _lines[r];
                int p = Sel.Start[i] != Sel.End[i]
                    ? (dir < 0 ? Sel.Start[i] : Sel.End[i])
                    : (dir < 0 ? Prev(ln, Sel.Start[i]) : Next(ln, Sel.End[i]));
                Sel.Start[i] = Sel.End[i] = p;
            }
            RaiseChanged();
        }

        public void MoveToEdge(bool end)
        {
            if (Sel == null) return;
            for (int i = 0; i < Sel.Count; i++)
            {
                int r = Sel.Top + i;
                if (Sel.Start[i] < 0 || r < 0 || r >= _lines.Count) continue;
                Sel.Start[i] = Sel.End[i] = end ? _lines[r].Length : 0;
            }
            RaiseChanged();
        }

        public void MoveVertical(int dir)
        {
            if (Sel == null) return;
            int nt = Sel.Top + dir;
            if (nt < 0 || nt + Sel.Count > _lines.Count) return;
            Sel.Top = nt;
            for (int i = 0; i < Sel.Count; i++)
            {
                int len = _lines[nt + i].Length;
                Sel.Start[i] = Math.Min(Sel.Start[i], len);
                Sel.End[i] = Math.Min(Sel.End[i], len);
            }
            RaiseChanged();
        }

        public void ExtendVertical(int dir)
        {
            if (Sel == null) return;
            int firstReal = -1, lastReal = -1;
            for (int i = 0; i < Sel.Count; i++)
                if (Sel.Start[i] >= 0) { firstReal = i; break; }
            for (int i = Sel.Count - 1; i >= 0; i--)
                if (Sel.Start[i] >= 0) { lastReal = i; break; }
            if (firstReal < 0) return;
            int top = Sel.Top + firstReal, bot = Sel.Top + lastReal;
            if (dir < 0) { if (top == 0) return; top--; }
            else { if (bot >= _lines.Count - 1) return; bot++; }
            int n = bot - top + 1, off = Sel.Top - top;
            var s = new int[n];
            var e = new int[n];
            for (int i = 0; i < n; i++) { s[i] = -1; e[i] = -1; }
            bool dense = Sel.RealCount == Sel.Count;
            int ai = dir < 0 ? firstReal : lastReal;
            for (int i = 0; i < n; i++)
            {
                int old = i - off;
                if (old >= 0 && old < Sel.Count && Sel.Start[old] >= 0)
                {
                    s[i] = Sel.Start[old];
                    e[i] = Sel.End[old];
                }
                else if (dense && Sel.Start[ai] >= 0)
                {
                    int len = _lines[top + i].Length;
                    s[i] = Math.Min(Sel.Start[ai], len);
                    e[i] = Math.Min(Sel.End[ai], len);
                }
            }
            Sel = new ColumnSel(top, s, e);
            RaiseChanged();
        }

        public void SelectAll()
        {
            int n = _lines.Count;
            var s = new int[n];
            var e = new int[n];
            for (int i = 0; i < n; i++) e[i] = _lines[i].Length;
            Sel = new ColumnSel(0, s, e);
            RaiseChanged();
        }

        public bool Undo()
        {
            if (_undo.Count == 0) return false;
            _redo.Push(new Snap(_lines.ToArray(), Sel == null ? null : Sel.Clone()));
            Restore(_undo.Pop());
            return true;
        }

        public bool Redo()
        {
            if (_redo.Count == 0) return false;
            _undo.Push(new Snap(_lines.ToArray(), Sel == null ? null : Sel.Clone()));
            Restore(_redo.Pop());
            return true;
        }

        private void Restore(Snap s)
        {
            _lines.Clear();
            _lines.AddRange(s.Lines);
            Sel = s.Sel == null ? null : s.Sel.Clone();
            RaiseChanged();
        }
    }
}
