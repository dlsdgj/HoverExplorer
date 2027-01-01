using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace HoverExplorer
{
    public enum RowFlag { None, Changed, Bad }

    /// <summary>
    /// 自绘列选择编辑器：测量与绘制都走 TextRenderer，鼠标拖拽框选名称，
    /// Ctrl+点击追加光标；支持自动滚动、代理对与 IME 组合窗口定位。
    /// </summary>
    public sealed class ColumnEditor : ScrollableControl, ITextMeasure
    {
        private const TextFormatFlags TF = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix |
            TextFormatFlags.SingleLine | TextFormatFlags.Left | TextFormatFlags.Top | TextFormatFlags.NoClipping;
        private const TextFormatFlags TFClip = TF | TextFormatFlags.PreserveGraphicsClipping;
        private const int WM_SYSKEYDOWN = 0x104, WM_SYSKEYUP = 0x105, WM_IME_STARTCOMPOSITION = 0x10D, VK_MENU = 0x12;

        public ColumnBuffer Buffer { get; private set; }
        public ColumnBuffer ExtBuffer { get; private set; }
        // 当前操作目标（名称区 / Ext 列）：两者共用同一套 ColumnBuffer 光标与选区内核
        private ColumnBuffer ActiveBuf { get { return _extActive ? ExtBuffer : Buffer; } }
        public Func<int, RowFlag> RowFlags { get; set; }
        public bool ReadOnly { get; set; }
        public event Action Changed;
        public Action Apply;
        public Action Cancel;

        private IList<string> _originals;
        public IList<string> Originals
        {
            get { return _originals; }
            set { _originals = value; RecalcLayout(); Invalidate(); }
        }
        public IList<string> Exts
        {
            get { return ExtBuffer.Lines; }
            set { ExtBuffer.Load(value != null ? value : new string[0]); Invalidate(); }
        }
        public string[] ExtValues
        {
            get
            {
                var a = new string[ExtBuffer.Lines.Count];
                for (int i = 0; i < a.Length; i++) a[i] = ExtBuffer.Lines[i];
                return a;
            }
        }
        public bool ShowOriginal
        {
            get { return _showOriginal; }
            set { if (_showOriginal == value) return; _showOriginal = value; RecalcLayout(); Invalidate(); }
        }
        public int OriginalWidthDip { get; set; }
        public int ExtWidthDip { get; set; }

        private bool _showOriginal = true;
        private int _lineH, _pad, _gutterW, _origW, _extW, _textX;
        private float _bar;
        private readonly Dictionary<string, float[]> _offs = new Dictionary<string, float[]>();
        private readonly Timer _blink = new Timer { Interval = 530 };
        private readonly Timer _autoScroll = new Timer { Interval = 40 };
        private readonly Timer _hideNativeSb = new Timer { Interval = 10 };
        private bool _caretOn = true;
        private SlimScrollBar _vSb;
        private bool _suppressSync;

        [DllImport("user32.dll")]
        private static extern bool ShowScrollBar(IntPtr hWnd, int wBar, bool bShow);
        [DllImport("user32.dll")]
        private static extern int GetWindowLong(IntPtr hWnd, int nIndex);
        [DllImport("user32.dll")]
        private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);
        private const int GWL_STYLE = -16;
        private const int WS_VSCROLL = 0x00200000;
        private const int WS_HSCROLL = 0x00100000;
        private const int SB_VERT = 1;
        private const int SB_HORZ = 0;

        private enum Drag { None, Box, Line }
        private Drag _drag;
        private int _aLine;
        private float _aX;
        private Point _downPt;
        private bool _ctrlDown, _ctrlMoved;
        private bool _extActive;
        private char _hi;

        public ColumnEditor()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.UserPaint | ControlStyles.ResizeRedraw |
                     ControlStyles.Selectable | ControlStyles.StandardClick, true);
            TabStop = true;
            BackColor = Config.ListBg;
            ForeColor = Config.ListFg;
            Buffer = new ColumnBuffer();
            Buffer.Changed += OnBufferChanged;
            ExtBuffer = new ColumnBuffer();
            ExtBuffer.Changed += OnBufferChanged;
            Font = new Font("Consolas", Math.Max(9f, Config.ListItemFontSize));
            AutoScroll = true;
            Cursor = Cursors.IBeam;
            ImeMode = ImeMode.On;
            OriginalWidthDip = 280;
            ExtWidthDip = 52;
            _blink.Tick += delegate { _caretOn = !_caretOn; Invalidate(); };
            _autoScroll.Tick += delegate { AutoScrollTick(); };
            _blink.Start();
            RecalcLayout();

            // SlimScrollBar 替代原生滚动条（原生在深色模式下颜色不协调）
            _vSb = new SlimScrollBar
            {
                Dock = DockStyle.Right,
                BackColor = Config.ListBg,
                ThumbColor = Config.ListBd,
                ThumbHotColor = Config.ListAc,
                Style = SlimScrollBar.BarStyle.Thin,
                Width = Dpi.S(10),
            };
            _vSb.Scroll += delegate
            {
                if (_suppressSync || _vSb.IsDragging) return;
                AutoScrollPosition = new Point(-AutoScrollPosition.X, -_vSb.Value);
            };
            // Resize 过程中基类 ScrollableControl 会重新 EnableScrollBar，
            // 这个定时器连续几次强制关掉原生滚动条（10ms 一次，5 次即停）
            int _hides = 0;
            _hideNativeSb.Tick += delegate
            {
                if (!IsHandleCreated) { _hideNativeSb.Stop(); return; }
                ShowScrollBar(Handle, SB_VERT, false);
                ShowScrollBar(Handle, SB_HORZ, false);
                _hides++;
                if (_hides >= 5) { _hideNativeSb.Stop(); _hides = 0; }
            };
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            // 去掉原生滚动条窗口样式（ScrollableControl 内部可能会重新设置，我们拦截它）
            int style = GetWindowLong(Handle, GWL_STYLE);
            SetWindowLong(Handle, GWL_STYLE, style & ~(WS_VSCROLL | WS_HSCROLL));
            Controls.Add(_vSb);
            SyncScrollBar();
            ShowScrollBar(Handle, SB_VERT, false);
            ShowScrollBar(Handle, SB_HORZ, false);
        }

        protected override CreateParams CreateParams
        {
            get
            {
                var p = base.CreateParams;
                p.Style &= ~(WS_VSCROLL | WS_HSCROLL);
                return p;
            }
        }

        protected override void WndProc(ref Message m)
        {
            if ((m.Msg == WM_SYSKEYDOWN || m.Msg == WM_SYSKEYUP) && m.WParam.ToInt64() == VK_MENU) return;
            base.WndProc(ref m);
            if (m.Msg == WM_IME_STARTCOMPOSITION) PositionIme();
            // 任何可能让 ScrollableControl 重新打开原生滚动条的消息处理完后再次确保隐藏
            if (m.Msg == 0x0114 /* WM_HSCROLL */ || m.Msg == 0x0115 /* WM_VSCROLL */ ||
                m.Msg == 0x0111 /* WM_SIZE */ || m.Msg == 0x0117 /* WM_MOUSEWHEEL */ ||
                m.Msg == 0x0005 /* WM_SIZE */)
            {
                ShowScrollBar(Handle, SB_VERT, false);
                ShowScrollBar(Handle, SB_HORZ, false);
                SyncScrollBar();
            }
        }

        protected override void OnScroll(ScrollEventArgs e)
        {
            base.OnScroll(e);
            SyncScrollBar();
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            if (!IsHandleCreated) return;
            // Resize 过程中基类会重新 EnableScrollBar，启动连续 5 次强制关闭
            _hideNativeSb.Start();
            SyncScrollBar();
        }

        private void SyncScrollBar()
        {
            if (_vSb == null || !IsHandleCreated || !_vSb.IsHandleCreated) return;
            Point pos = AutoScrollPosition;
            int contentH = AutoScrollMinSize.Height;
            int clientH = ClientSize.Height;
            int max = Math.Max(1, contentH - clientH);
            _suppressSync = true;
            _vSb.Maximum = Math.Max(max + clientH, contentH);
            _vSb.LargeChange = Math.Max(1, clientH);
            _vSb.Value = Math.Max(0, -pos.Y);
            _suppressSync = false;
            // 原生滚动条在调整大小后可能重新出现，再次隐藏
            ShowScrollBar(Handle, SB_VERT, false);
            ShowScrollBar(Handle, SB_HORZ, false);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { _blink.Dispose(); _autoScroll.Dispose(); }
            base.Dispose(disposing);
        }

        public string[] Lines
        {
            get
            {
                var a = new string[Buffer.Lines.Count];
                for (int i = 0; i < a.Length; i++) a[i] = Buffer.Lines[i];
                return a;
            }
        }

        public void FocusEditor() { try { Focus(); } catch { } }
        public void RefreshOverlay() { Invalidate(); }
        public string BoxInfo
        {
            get
            {
                ColumnSel sel = ActiveBuf.Sel;
                if (sel == null || sel.RealCount == 0) return "";
                int k0 = -1;
                for (int i = 0; i < sel.Count; i++) if (sel.Start[i] >= 0) { k0 = i; break; }
                return string.Format("列选择 {0} 行 × {1} 字", sel.RealCount,
                    Math.Max(0, sel.End[k0] - sel.Start[k0]));
            }
        }

        public void SetLines(IEnumerable<string> lines)
        {
            Buffer.Load(lines);
            Buffer.SetSel(ColumnBuffer.Caret(0, Buffer.Lines.Count > 0 ? Buffer.Lines[0].Length : 0));
        }

        private static int Clamp(int v, int lo, int hi) { return v < lo ? lo : (v > hi ? hi : v); }

        public float Prefix(string line, int count)
        {
            if (count <= 0) return 0;
            float[] a;
            if (!_offs.TryGetValue(line, out a))
            {
                if (_offs.Count > 4000) _offs.Clear();
                a = new float[line.Length + 1];
                for (int i = 0; i < a.Length; i++) a[i] = -1f;
                a[0] = 0;
                _offs[line] = a;
            }
            if (count >= a.Length) count = a.Length - 1;
            if (a[count] < 0)
                a[count] = TextRenderer.MeasureText(line.Substring(0, count) + "|", Font,
                    Size.Empty, TF).Width - _bar;
            return a[count];
        }

        private float LineWidth(string s) { return Prefix(s, s.Length); }

        private void RecalcLayout()
        {
            _offs.Clear();
            _bar = TextRenderer.MeasureText("|", Font, Size.Empty, TF).Width;
            _lineH = TextRenderer.MeasureText("国Ag", Font, Size.Empty, TF).Height + Dpi.S(8);
            _pad = Dpi.S(4);
            _gutterW = Dpi.S(22);
            _origW = _showOriginal && _originals != null ? Dpi.S(OriginalWidthDip) : 0;
            _extW = Dpi.S(ExtWidthDip);
            _textX = _origW + _gutterW + Dpi.S(4);
            UpdateScrollSize();
        }

        protected override void OnFontChanged(EventArgs e) { base.OnFontChanged(e); RecalcLayout(); Invalidate(); }
        protected override void OnDpiChangedAfterParent(EventArgs e) { base.OnDpiChangedAfterParent(e); RecalcLayout(); Invalidate(); }

        private void UpdateScrollSize()
        {
            if (Buffer == null) return;
            float maxW = 0;
            for (int i = 0; i < Buffer.Lines.Count; i++) maxW = Math.Max(maxW, LineWidth(Buffer.Lines[i]));
            var sz = new Size(_textX + (int)maxW + _extW + Dpi.S(16), _pad * 2 + _lineH * Buffer.Lines.Count);
            if (AutoScrollMinSize != sz) AutoScrollMinSize = sz;
            SyncScrollBar();
        }

        private void OnBufferChanged()
        {
            UpdateScrollSize();
            if (_drag == Drag.None) EnsureCaretVisible();
            _caretOn = true;
            _blink.Stop();
            _blink.Start();
            PositionIme();
            Invalidate();
            if (Changed != null) Changed();
        }

        private void EnsureCaretVisible()
        {
            ColumnBuffer buf = ActiveBuf;
            ColumnSel s = buf.Sel;
            if (s == null || s.Count == 0) return;
            int k0 = -1;
            for (int i = 0; i < s.Count; i++) if (s.Start[i] >= 0) { k0 = i; break; }
            if (k0 < 0) return;
            int line = s.Top + k0, col = s.End[k0];
            if (line < 0 || line >= buf.Lines.Count) return;
            int textLeft = _extActive ? Math.Max(0, ClientSize.Width - _extW) + Dpi.S(6) : _textX;
            int y = _pad + line * _lineH;
            int x = textLeft + (int)Prefix(buf.Lines[line], col);
            Point pos = AutoScrollPosition;
            int px = -pos.X, py = -pos.Y;
            int viewH = ClientSize.Height, viewW = ClientSize.Width;
            if (y < py) py = y;
            else if (y + _lineH > py + viewH) py = y + _lineH - viewH;
            int margin = Dpi.S(24);
            if (x - px < textLeft) px = Math.Max(0, x - textLeft - margin);
            else if (x - px > viewW - margin) px = x - viewW + margin;
            if (px != -pos.X || py != -pos.Y) AutoScrollPosition = new Point(px, py);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(BackColor);
            Point pos = AutoScrollPosition;
            int dx = pos.X, dy = pos.Y;
            IList<string> lines = Buffer.Lines;
            int n = lines.Count;
            int first = Math.Max(0, (-dy - _pad) / _lineH);
            int last = Math.Min(n - 1, (-dy + ClientSize.Height - _pad) / _lineH);
            int editLeft = _origW + _gutterW;
            ColumnSel sel = Buffer.Sel;
            bool focused = Focused;

            if (_origW > 0)
                using (var b = new SolidBrush(BackColor))
                    g.FillRectangle(b, 0, 0, _origW, ClientSize.Height);

            for (int i = first; i <= last; i++)
            {
                int y = _pad + i * _lineH + dy;
                RowFlag flag = RowFlags == null ? RowFlag.None : RowFlags(i);
                // 状态只用行首小图标提示，不再给名称行铺黄/粉色底
                if (flag != RowFlag.None)
                    TextRenderer.DrawText(g, flag == RowFlag.Bad ? "⚠" : "●", Font,
                        new Rectangle(_origW, y + Dpi.S(4), _gutterW, _lineH),
                        flag == RowFlag.Bad ? Color.FromArgb(0xDC, 0x26, 0x26) : Color.FromArgb(0xD9, 0x77, 0x06),
                        TFClip | TextFormatFlags.HorizontalCenter);
            }

            if (_origW > 0 && _originals != null)
            {
                g.SetClip(new Rectangle(0, 0, Math.Max(0, _origW - 1), ClientSize.Height));
                for (int i = first; i <= last && i < _originals.Count; i++)
                    TextRenderer.DrawText(g, _originals[i], Font,
                        new Point(Dpi.S(6), _pad + i * _lineH + dy + Dpi.S(4)),
                        Config.ListMu, TFClip);
                g.ResetClip();
            }

            g.SetClip(new Rectangle(editLeft, 0, Math.Max(0, ClientSize.Width - _extW - editLeft), ClientSize.Height));
            for (int i = first; i <= last; i++)
            {
                int y = _pad + i * _lineH + dy;
                int tx = _textX + dx;
                if (sel != null && i >= sel.Top && i < sel.Top + sel.Count)
                {
                    int k = i - sel.Top;
                    int s = sel.Start[k], en = sel.End[k];
                    if (s < 0) { TextRenderer.DrawText(g, lines[i], Font, new Point(tx, y + Dpi.S(4)), Config.ListFg, TFClip); continue; }
                    int x1 = tx + (int)Prefix(lines[i], s), x2 = tx + (int)Prefix(lines[i], en);
                    if (en > s)
                        using (var b = new SolidBrush(Color.FromArgb(0x90, 0x2F, 0x7F, 0xD9)))
                            g.FillRectangle(b, x1, y + 1, Math.Max(2, x2 - x1), _lineH - 2);
                    else if (focused && _caretOn)
                        using (var b = new SolidBrush(Config.ListAc))
                            g.FillRectangle(b, x1, y + 2, Math.Max(2, Dpi.S(2)), _lineH - 4);
                }
                TextRenderer.DrawText(g, lines[i], Font, new Point(tx, y + Dpi.S(4)), Config.ListFg, TFClip);
            }
            g.ResetClip();

            int extX = Math.Max(0, ClientSize.Width - _extW);
            using (var b = new SolidBrush(BackColor)) g.FillRectangle(b, extX, 0, _extW, ClientSize.Height);
            IList<string> exts = ExtBuffer.Lines;
            ColumnSel extSel = ExtBuffer.Sel;
            int extTextX = extX + Dpi.S(6);
            g.SetClip(new Rectangle(extX, 0, _extW, ClientSize.Height));
            for (int i = first; i <= last && i < exts.Count; i++)
            {
                int ey = _pad + i * _lineH + dy;
                string line = exts[i];
                bool hasSel = extSel != null && i >= extSel.Top && i < extSel.Top + extSel.Count;
                int s = hasSel ? extSel.Start[i - extSel.Top] : -1;
                int en = hasSel ? extSel.End[i - extSel.Top] : -1;
                if (s >= 0)
                {
                    float x1 = extTextX + Prefix(line, Math.Min(s, line.Length));
                    float x2 = extTextX + Prefix(line, Math.Min(en, line.Length));
                    if (en > s)
                    {
                        using (var b = new SolidBrush(Color.FromArgb(0x90, 0x2F, 0x7F, 0xD9)))
                            g.FillRectangle(b, x1, ey + 1, Math.Max(2, x2 - x1), _lineH - 2);
                    }
                    else if (focused && _caretOn)
                    {
                        using (var b = new SolidBrush(Config.ListAc))
                            g.FillRectangle(b, x1, ey + 2, Math.Max(2, Dpi.S(2)), _lineH - 4);
                    }
                }
                TextRenderer.DrawText(g, line, Font, new Point(extTextX, ey + Dpi.S(4)),
                    s >= 0 ? Config.ListFg : Config.ListMu, TFClip);
            }
            g.ResetClip();
            using (var p = new Pen(Config.ListBd))
            {
                g.DrawLine(p, extX, 0, extX, ClientSize.Height);
                if (_origW > 0) g.DrawLine(p, _origW, 0, _origW, ClientSize.Height);
            }
        }

        private int LineAt(int clientY)
        {
            int y = clientY - AutoScrollPosition.Y - _pad;
            int line = y / _lineH - (y < 0 ? 1 : 0);
            return Clamp(line, 0, Buffer.Lines.Count - 1);
        }

        private float ContentX(int clientX) { return clientX - _textX - AutoScrollPosition.X; }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            Focus();
            bool inExt = e.X >= ClientSize.Width - _extW;
            if (e.Button != MouseButtons.Left) return;
            if (inExt)
            {
                _extActive = true;
                // Ext 列文字起点 = extX + 6px，与 OnPaint 保持一致
                _aX = e.X - (ClientSize.Width - _extW) - Dpi.S(6);
            }
            else
            {
                if (e.X < _origW + _gutterW) return;
                _extActive = false;
                _aX = ContentX(e.X);
            }
            ColumnBuffer buf = ActiveBuf;
            _aLine = LineAt(e.Y);
            _downPt = e.Location;
            _ctrlDown = (ModifierKeys & Keys.Control) != 0;
            _ctrlMoved = false;
            _drag = Drag.Box;
            Capture = true;
            _autoScroll.Start();
            // Ctrl+点击是“追加光标”，不能在按下时先把选区清成单点；
            // 只有普通点击/拖拽或 Ctrl+拖拽才立即更新选区。
            if (!_ctrlDown) UpdateDrag(e.Location);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (_drag != Drag.None)
            {
                if (_ctrlDown && !_ctrlMoved &&
                    (Math.Abs(e.X - _downPt.X) > Dpi.S(3) || Math.Abs(e.Y - _downPt.Y) > Dpi.S(3)))
                    _ctrlMoved = true;
                if (!_ctrlDown || _ctrlMoved) UpdateDrag(e.Location);
            }
            else Cursor = Cursors.IBeam;
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (_drag == Drag.None) return;
            if (_ctrlDown && !_ctrlMoved)
            {
                ColumnBuffer buf = ActiveBuf;
                int line = Math.Min(_aLine, buf.Lines.Count - 1);
                if (line >= 0)
                    buf.AddCaret(line, ColumnBuffer.HitIndex(buf.Lines[line], _aX, this));
            }
            _drag = Drag.None;
            _ctrlDown = false;
            _ctrlMoved = false;
            Capture = false;
            _autoScroll.Stop();
            EnsureCaretVisible();
        }

        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
        protected override void OnGotFocus(EventArgs e)
        {
            base.OnGotFocus(e);
            if (Buffer.Sel == null && Buffer.Lines.Count > 0)
                Buffer.SetSel(ColumnBuffer.Caret(0, Buffer.Lines[0].Length));
            if (ExtBuffer.Sel == null && ExtBuffer.Lines.Count > 0)
                ExtBuffer.SetSel(ColumnBuffer.Caret(0, ExtBuffer.Lines[0].Length));
            PositionIme();
            Invalidate();
        }

        private void UpdateDrag(Point p)
        {
            ColumnBuffer buf = ActiveBuf;
            int line = LineAt(p.Y);
            float x = _extActive ? p.X - (ClientSize.Width - _extW) - Dpi.S(6) : ContentX(p.X);
            buf.SetSel(_drag == Drag.Box
                ? buf.BoxFromPixels(_aLine, line, _aX, x, this)
                : buf.BoxFromPixels(_aLine, _aLine, _aX, x, this));
        }

        private void AutoScrollTick()
        {
            if (_drag == Drag.None) return;
            Point p = PointToClient(Cursor.Position);
            int ddx = 0, ddy = 0, step = Dpi.S(18);
            if (p.Y < 0) ddy = -_lineH;
            else if (p.Y > ClientSize.Height) ddy = _lineH;
            if (!_extActive)
            {
                if (p.X < _origW + _gutterW) ddx = -step;
                else if (p.X > ClientSize.Width) ddx = step;
            }
            if (ddx == 0 && ddy == 0) return;
            if (_ctrlDown) _ctrlMoved = true;
            Point cur = AutoScrollPosition;
            AutoScrollPosition = new Point(-cur.X + ddx, -cur.Y + ddy);
            UpdateDrag(p);
        }

        protected override bool IsInputKey(Keys keyData)
        {
            Keys code = keyData & Keys.KeyCode;
            if (code == Keys.Left || code == Keys.Right || code == Keys.Up || code == Keys.Down ||
                code == Keys.Home || code == Keys.End)
                return true;
            if (code == Keys.Escape && ActiveBuf.Sel != null && (!ActiveBuf.Sel.IsCaret || ActiveBuf.Sel.RealCount > 1))
                return true;
            return base.IsInputKey(keyData);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            bool ctrl = e.Control, shift = e.Shift;
            ColumnBuffer buf = ActiveBuf;
            switch (e.KeyCode)
            {
                case Keys.Menu: return;
                case Keys.Return:
                    if (Apply != null) Apply();
                    break;
                case Keys.Escape:
                    if (buf.Sel != null && (!buf.Sel.IsCaret || buf.Sel.RealCount > 1))
                    {
                        int k0 = 0;
                        for (int i = 0; i < buf.Sel.Count; i++) if (buf.Sel.Start[i] >= 0) { k0 = i; break; }
                        buf.SetSel(ColumnBuffer.Caret(buf.Sel.Top + k0, buf.Sel.End[k0]));
                        break;
                    }
                    if (Cancel != null) { Cancel(); break; }
                    return;
                case Keys.Left: buf.MoveHorizontal(-1); break;
                case Keys.Right: buf.MoveHorizontal(1); break;
                case Keys.Up: if (shift) buf.ExtendVertical(-1); else buf.MoveVertical(-1); break;
                case Keys.Down: if (shift) buf.ExtendVertical(1); else buf.MoveVertical(1); break;
                case Keys.Home: buf.MoveToEdge(false); break;
                case Keys.End: buf.MoveToEdge(true); break;
                case Keys.Back: if (!ReadOnly) buf.Delete(true); break;
                case Keys.Delete: if (!ReadOnly) buf.Delete(false); break;
                case Keys.Z:
                    if (!ctrl) return;
                    if (!ReadOnly) { if (shift) buf.Redo(); else buf.Undo(); }
                    break;
                case Keys.Y:
                    if (!ctrl) return;
                    if (!ReadOnly) buf.Redo();
                    break;
                case Keys.A:
                    if (!ctrl) return;
                    buf.SelectAll();
                    break;
                case Keys.C:
                    if (!ctrl) return;
                    CopySel();
                    break;
                case Keys.X:
                    if (!ctrl) return;
                    if (!ReadOnly) { CopySel(); buf.Delete(false); }
                    break;
                case Keys.V:
                    if (!ctrl) return;
                    if (!ReadOnly && Clipboard.ContainsText()) buf.Insert(Clipboard.GetText());
                    break;
                default: return;
            }
            e.Handled = e.SuppressKeyPress = true;
        }

        private void CopySel()
        {
            string t = ActiveBuf.SelectedText();
            if (t.Length > 0)
                try { Clipboard.SetText(t); }
                catch (ExternalException) { }
        }

        protected override void OnKeyPress(KeyPressEventArgs e)
        {
            base.OnKeyPress(e);
            if (ReadOnly || char.IsControl(e.KeyChar)) return;
            char c = e.KeyChar;
            e.Handled = true;
            if (char.IsHighSurrogate(c)) { _hi = c; return; }
            string s = char.IsLowSurrogate(c) ? (_hi != 0 ? new string(new[] { _hi, c }) : "") : c.ToString();
            _hi = default(char);
            if (s.Length > 0) ActiveBuf.Insert(s);
        }

        [StructLayout(LayoutKind.Sequential)] private struct POINT { public int X, Y; }
        [StructLayout(LayoutKind.Sequential)] private struct RECT { public int L, T, R, B; }
        [StructLayout(LayoutKind.Sequential)] private struct COMPOSITIONFORM { public int Style; public POINT Pos; public RECT Area; }
        [DllImport("imm32.dll")] private static extern IntPtr ImmGetContext(IntPtr hWnd);
        [DllImport("imm32.dll")] private static extern bool ImmReleaseContext(IntPtr hWnd, IntPtr hIMC);
        [DllImport("imm32.dll")] private static extern bool ImmSetCompositionWindow(IntPtr hIMC, ref COMPOSITIONFORM cf);

        private void PositionIme()
        {
            ColumnBuffer buf = ActiveBuf;
            if (!IsHandleCreated || buf.Sel == null || buf.Sel.Count == 0) return;
            int k0 = -1;
            for (int i = 0; i < buf.Sel.Count; i++) if (buf.Sel.Start[i] >= 0) { k0 = i; break; }
            if (k0 < 0) return;
            int line = buf.Sel.Top + k0;
            if (line < 0 || line >= buf.Lines.Count) return;
            try
            {
                int textLeft = _extActive ? Math.Max(0, ClientSize.Width - _extW) + Dpi.S(6) : _textX;
                int x = textLeft + AutoScrollPosition.X + (int)Prefix(buf.Lines[line], buf.Sel.End[k0]);
                int y = _pad + line * _lineH + AutoScrollPosition.Y;
                IntPtr himc = ImmGetContext(Handle);
                if (himc == IntPtr.Zero) return;
                var cf = new COMPOSITIONFORM { Style = 0x2, Pos = new POINT { X = x, Y = y } };
                ImmSetCompositionWindow(himc, ref cf);
                ImmReleaseContext(Handle, himc);
            }
            catch (DllNotFoundException) { }
            catch (EntryPointNotFoundException) { }
        }
    }
}
