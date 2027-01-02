using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;
using MediaElement = System.Windows.Controls.MediaElement;
using MediaState = System.Windows.Controls.MediaState;
using WpfStretch = System.Windows.Media.Stretch;
using ExceptionRoutedEventArgs = System.Windows.ExceptionRoutedEventArgs;

using WinPanel = System.Windows.Forms.Panel;
using WinControl = System.Windows.Forms.Control;
using WinImage = System.Drawing.Image;
using DrawingSize = System.Drawing.Size;
using Application = System.Windows.Application;
using ElementHost = System.Windows.Forms.Integration.ElementHost;

namespace HoverExplorer
{
internal static class MediaPreview
{
    // 底部控制栏走配色方案（与 PreviewForm 标题栏 Pv* 同源），不再用全局主题 Config.BG/FG。
    // PvBd 为 Bg 与 Fg 按 88:12 混合，与 PreviewForm.cs 的定义保持一致。
    internal static Color MBg { get { return Config.ListBg; } }
    internal static Color MFg { get { return Config.ListFg; } }
    internal static Color MMu { get { return Config.ListMu; } }
    internal static Color MHv { get { return Config.ListHv; } }
    // 边框色直接取配色方案的 ListBd（用户可在配色里用 bd= 指定）；
    // 老配置/空值时退回 Bg+Fg 的 88:12 混合，保证仍有可见描边。
    internal static Color MBd
    {
        get
        {
            Color bd = Config.ListBd;
            if (!bd.IsEmpty && bd.A > 0) return bd;
            Color a = Config.ListBg, b = Config.ListFg;
            return Color.FromArgb((int)(a.R * 0.88f + b.R * 0.12f), (int)(a.G * 0.88f + b.G * 0.12f), (int)(a.B * 0.88f + b.B * 0.12f));
        }
    }
    internal static Color MAc { get { return Config.ListAc; } }
    // AB 循环高亮色（按钮激活态 + 进度条 AB 区间标记，深/浅主题下都可见）
    internal static readonly Color MAb = Color.FromArgb(255, 152, 0);
    // 未激活刻度点的淡色：背景与次要文字按 28% 混合，避免黑点过于显眼
    internal static Color MFaint
    {
        get
        {
            Color a = MBg, b = MMu;
            return Color.FromArgb((int)(a.R * 0.72f + b.R * 0.28f), (int)(a.G * 0.72f + b.G * 0.28f), (int)(a.B * 0.72f + b.B * 0.28f));
        }
    }

    // ===== 倍速 =====
    internal static readonly double[] SpeedSteps = { 0.25, 0.5, 0.75, 1.0, 1.25, 1.5, 1.75, 2.0, 2.5, 3.0, 5.0 };
    // 音频卡片原型 V4：8 档（无 1.75）
    internal static readonly double[] AudioSpeedSteps = { 0.5, 0.75, 1.0, 1.25, 1.5, 2.0, 2.5, 3.0 };

    internal static string SpeedText(double s)
    {
        string t = (s == Math.Floor(s)) ? ((int)s).ToString() : s.ToString("0.##");
        return t + "×";
    }

    // 倍速鱼眼刻度尺（原型 F1）：9 档方点，鼠标邻近按高斯衰减连续放大（鱼眼），
    // 当前档上方弹出 x× 气泡，点击锁定、离开恢复。嵌在控制条的时间与音量之间。
    internal sealed class SpeedRuler : Control
    {
        private double _committed = 1.0;
        private int _hover = -1;
        private const int NoMouse = int.MinValue;
        private int _mouseX = NoMouse;
        private readonly Font _bubbleFont;
        private readonly Font _tickFont;
        private readonly Font _labelFont;   // 音频行左侧「倍速」标签
        private readonly Font _valueFont;   // 音频行右侧当前倍率（原型 13px）

        internal event Action<double> PreviewSpeed;
        internal event Action<double> CommitSpeed;
        internal event Action RestoreSpeed;

        // V5 封面取色换肤：非空时覆盖配色方案色（波形/刻度/气泡跟随封面主色）。
        internal Color? AccentColor;   // 强调：已提交/hover 方点与气泡
        internal Color? MutedColor;    // 次要：1x 方点
        internal Color? FaintColor;    // 淡色：横线与未激活方点

        // 音频卡片 V4：独立一行 = 左「倍速」标签 + 8 档圆点鱼眼 + 档下数值 + 右侧当前值。
        // 默认 false 保持视频的 9 档方点行为不变。
        internal bool AudioRowMode = false;
        private double[] Steps { get { return AudioRowMode ? AudioSpeedSteps : SpeedSteps; } }
        private int LabelW { get { return AudioRowMode ? Dpi.S(32) : 0; } }
        private int ValueW { get { return 0; } }

        internal double Committed { get { return _committed; } }

        // 音频行缩放/标签透明度动画（原型 transition: transform .09s）
        private double[] _magCur, _magTgt, _lblCur, _lblTgt;
        private System.Windows.Forms.Timer _ease;

        internal SpeedRuler()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.UserPaint | ControlStyles.ResizeRedraw |
                     ControlStyles.SupportsTransparentBackColor, true);
            BackColor = MBg;
            Height = 38;
            Cursor = Cursors.Hand;
            _bubbleFont = new Font("Segoe UI", 8f, FontStyle.Bold);
            _tickFont = new Font("Segoe UI", 7.75f);
            _labelFont = new Font(Config.FontName, 8.25f);        // 原型 11px
            _valueFont = new Font("Segoe UI", 9.75f, FontStyle.Bold);  // 原型 13px
        }

        private int IndexAt(int x)
        {
            int n = Steps.Length;
            double x0 = AudioRowMode ? LabelW : 0;
            double x1 = AudioRowMode ? Width - ValueW : Width;
            double cw = (x1 - x0) / n;
            if (cw <= 0) return -1;
            int i = (int)Math.Round((x - x0 - cw / 2) / cw);
            if (i < 0 || i >= n) return -1;
            return i;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            _mouseX = e.X;
            int i = IndexAt(e.X);
            UpdateAudioTargets();
            Invalidate();   // 鱼眼是连续形变，鼠标每动都要重绘（不是只在跨档时）
            if (i != _hover)
            {
                _hover = i;
                if (i >= 0) { try { PreviewSpeed(Steps[i]); } catch { } }
                else { try { RestoreSpeed(); } catch { } }
            }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            _mouseX = NoMouse;
            UpdateAudioTargets();
            if (_hover >= 0)
            {
                _hover = -1;
                Invalidate();
                try { RestoreSpeed(); } catch { }
            }
        }

        // 音频米粒：目标放大/标签透明度按原型高斯 g（σ=0.9 格），再用 16ms 定时器缓动
        private void UpdateAudioTargets()
        {
            int n = Steps.Length;
            EnsureAnim(n);
            double x0 = LabelW, x1 = Width - ValueW, cw = (x1 - x0) / n;
            for (int i = 0; i < n; i++)
            {
                bool cur = Math.Abs(Steps[i] - _committed) < 0.001;
                double g = 0;
                if (_mouseX != NoMouse && cw > 0)
                {
                    double q = (_mouseX - (x0 + (i + 0.5) * cw)) / cw;
                    g = Math.Exp(-(q * q) / 0.81);   // 原型 exp(-((x-cx)/(cw*0.9))²)
                }
                // 克制的悬停放大：最大 1.6×，不再有强调色跳变
                _magTgt[i] = cur ? 1.0 : 1.0 + 0.6 * g;
                _lblTgt[i] = cur ? 1.0 : (g > 0.35 ? Math.Min(1.0, g * 1.2) : 0);
            }
            StartEase();
        }

        private void EnsureAnim(int n)
        {
            if (_magCur != null && _magCur.Length == n) return;
            _magCur = new double[n]; _magTgt = new double[n];
            _lblCur = new double[n]; _lblTgt = new double[n];
            for (int i = 0; i < n; i++) { _magCur[i] = 1; _magTgt[i] = 1; }
        }

        private void StartEase()
        {
            if (_ease == null)
            {
                _ease = new System.Windows.Forms.Timer { Interval = 16 };
                _ease.Tick += delegate { StepEase(); };
            }
            _ease.Start();
        }

        private void StepEase()
        {
            bool moving = false;
            for (int i = 0; i < _magCur.Length; i++)
            {
                _magCur[i] += (_magTgt[i] - _magCur[i]) * 0.35;
                _lblCur[i] += (_lblTgt[i] - _lblCur[i]) * 0.35;
                if (Math.Abs(_magTgt[i] - _magCur[i]) > 0.004 ||
                    Math.Abs(_lblTgt[i] - _lblCur[i]) > 0.01) moving = true;
            }
            Invalidate();
            if (!moving) _ease.Stop();
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            int i = IndexAt(e.X);
            if (e.Button == MouseButtons.Left && i >= 0)
            {
                _committed = Steps[i];
                UpdateAudioTargets();
                Invalidate();
                try { CommitSpeed(_committed); } catch { }
            }
        }

        internal void SetCommitted(double s)
        {
            _committed = s;
            UpdateAudioTargets();
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            TextPaint.Begin(g);
            int n = Steps.Length;
            Color ac = AccentColor ?? MMu;   // 倍速当前档/气泡用次要文字色（深色模式下清晰可见）
            Color mu = MutedColor ?? MMu;
            Color faint = FaintColor ?? MFaint;
            if (AudioRowMode) { PaintAudioRow(g, n, ac, mu, faint); return; }

            // 视频档位与音频同一套观感：米粒胶囊、克制的鱼眼(最大 1.6×)、16ms 缓动。
            // 控制条空间小，悬停值仍用上方气泡显示（音频是档下文字）。
            double cw = (double)Width / n;
            int cy = Height - Dpi.S(10);
            int baseW = Math.Max(5, Dpi.S(7)), baseH = Math.Max(3, Dpi.S(4));
            EnsureAnim(n);
            for (int i = 0; i < n; i++)
            {
                int cx = (int)((i + 0.5) * cw);
                double s = Steps[i];
                bool isCommitted = Math.Abs(s - _committed) < 0.001;
                bool isHover = (i == _hover);
                double mag = isCommitted ? 1.0 : _magCur[i];
                int gw = Math.Max(4, (int)Math.Round(baseW * mag));
                int gh = Math.Max(3, (int)Math.Round(baseH * mag));
                float gx = cx - gw / 2f, gy = cy - gh / 2f;
                if (isCommitted)
                {
                    using (var br = new SolidBrush(Color.FromArgb(56, ac)))
                    using (var path = RoundRect(gx - Dpi.S(3), gy - Dpi.S(3),
                        gw + Dpi.S(6), gh + Dpi.S(6), (gh + Dpi.S(6)) / 2f))
                        g.FillPath(br, path);
                    using (var br = new SolidBrush(ac))
                    using (var path = RoundRect(gx, gy, gw, gh, gh / 2f))
                        g.FillPath(br, path);
                }
                else
                {
                    // 悬停不换色（与音频一致），只做轻微放大
                    Color dotColor = s == 1.0 ? mu : faint;
                    using (var br = new SolidBrush(dotColor))
                    using (var path = RoundRect(gx, gy, gw, gh, gh / 2f))
                        g.FillPath(br, path);
                }
                if (isHover && _mouseX != NoMouse)
                {
                    string bubble = SpeedText(s);
                    var bs = g.MeasureString(bubble, _bubbleFont);
                    int bw = (int)bs.Width + 8, bh = (int)bs.Height + 2;
                    int bx = Math.Max(0, Math.Min(Width - bw, cx - bw / 2));
                    int by = Math.Max(0, cy - gh / 2 - bh - 6);
                    // 与进度条悬停气泡同一套配色（MBg 底 / MBd 边 / MFg 字）；
                    // 深色方案下旧写法 ac(浅色) 底 + 白字会变成"白底白字"看不清
                    using (var br = new SolidBrush(MBg)) g.FillRectangle(br, bx, by, bw, bh);
                    using (var pen = new Pen(MBd)) g.DrawRectangle(pen, bx, by, bw - 1, bh - 1);
                    using (var fg = new SolidBrush(MFg))
                    {
                        var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
                        g.DrawString(bubble, _bubbleFont, fg, new RectangleF(bx, by, bw, bh), sf);
                    }
                }
            }
        }

        // 音频 V4 倍速行：顶部细分隔线 + 左「倍速」标签 + 8 档圆点鱼眼(1.4) + 档下数值 + 右当前倍率。
        // 尺寸按 DPI 缩放；字号对齐原型（标签 11px / 档值 10.5px / 右侧 13px）。
        private void PaintAudioRow(Graphics g, int n, Color ac, Color mu, Color faint)
        {
            int lw = LabelW, vw = ValueW;
            double x0 = lw, x1 = Width - vw, cw = (x1 - x0) / n;
            // 原型档位是长形小米粒（横向胶囊），基础 7×4，悬停最大 1.6×
            int baseW = Math.Max(5, Dpi.S(7)), baseH = Math.Max(3, Dpi.S(4));
            int cy = Dpi.S(10);
            int textTop = cy + baseH / 2 + Dpi.S(3);
            EnsureAnim(n);

            // 顶部细分隔线（原型 .speedrow border-top）
            using (var pen = new Pen(Color.FromArgb(80, faint), 1f))
                g.DrawLine(pen, 0, 0.5f, Width, 0.5f);

            // 左侧「倍速」
            if (lw > 0)
            {
                using (var br = new SolidBrush(mu))
                {
                    var sf = new StringFormat { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Center };
                    g.DrawString(I18n.T("speed_label"), _labelFont, br,
                        new RectangleF(0, cy - Dpi.S(8), lw - Dpi.S(4), Dpi.S(16)), sf);
                }
            }

            // 原型：档位之间没有串联直线，只有离散的小米粒。
            for (int i = 0; i < n; i++)
            {
                int cx = (int)(x0 + (i + 0.5) * cw);
                double s = Steps[i];
                bool isCommitted = Math.Abs(s - _committed) < 0.001;
                // 放大倍数来自缓动值；当前档固定不放大
                double mag = isCommitted ? 1.0 : _magCur[i];
                // 米粒：横向胶囊，未选中为 fg2 45% 透明；当前档 accent + 3px 紧贴光晕
                int grainW = Math.Max(4, (int)Math.Round(baseW * mag));
                int grainH = Math.Max(3, (int)Math.Round(baseH * mag));
                float gx = cx - grainW / 2f, gy = cy - grainH / 2f;
                if (isCommitted)
                {
                    using (var br = new SolidBrush(Color.FromArgb(56, ac)))
                    using (var path = RoundRect(gx - Dpi.S(3), gy - Dpi.S(3),
                        grainW + Dpi.S(6), grainH + Dpi.S(6), (grainH + Dpi.S(6)) / 2f))
                        g.FillPath(br, path);
                    using (var br = new SolidBrush(ac))
                    using (var path = RoundRect(gx, gy, grainW, grainH, grainH / 2f))
                        g.FillPath(br, path);
                }
                else
                {
                    // 悬停不换色（原型只做 scale），保持 45% 次要色
                    using (var br = new SolidBrush(Color.FromArgb(115, mu)))
                    using (var path = RoundRect(gx, gy, grainW, grainH, grainH / 2f))
                        g.FillPath(br, path);
                }

                // 档下数值：按高斯连续淡入（原型 opacity = g>0.35 ? min(1,g*1.2) : 0）
                double la = isCommitted ? 1.0 : _lblCur[i];
                if (la > 0.02)
                {
                    using (var br = new SolidBrush(isCommitted
                        ? ac : Color.FromArgb((int)Math.Round(255 * la), mu)))
                    {
                        var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Near };
                        g.DrawString(SpeedText(s), _tickFont, br,
                            new RectangleF(cx - (float)cw / 2 - 4, textTop, (float)cw + 8, Dpi.S(13)), sf);
                    }
                }
            }

            // 右侧当前倍率：原型 toFixed(2).replace(/0$/,'') → 1.0× / 1.25× / 2.0×
            using (var b = new SolidBrush(ac))
            {
                var sf = new StringFormat { Alignment = StringAlignment.Far, LineAlignment = StringAlignment.Center };
                g.DrawString(SpeedDecimalText(_committed), _valueFont, b,
                    new RectangleF(Width - vw, cy - Dpi.S(9), vw - Dpi.S(2), Dpi.S(18)), sf);
            }
        }

        private static string SpeedDecimalText(double s)
        {
            string t = s.ToString("0.00");
            if (t.EndsWith("0", StringComparison.Ordinal)) t = t.Substring(0, t.Length - 1);
            return t + "×";
        }

        private static System.Drawing.Drawing2D.GraphicsPath RoundRect(float x, float y, float w, float h, float r)
        {
            var p = new System.Drawing.Drawing2D.GraphicsPath();
            float d = 2 * r;
            p.AddArc(x, y, d, d, 180, 90);
            p.AddArc(x + w - d, y, d, d, 270, 90);
            p.AddArc(x + w - d, y + h - d, d, d, 0, 90);
            p.AddArc(x, y + h - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }
    }

    // 悬停弹出横排速度浮层：悬停预览某档、点击固定、离开恢复
    internal static void AttachSpeedHover(Control btn, Action<double> apply, Action<double> onSpeedChange)
    {
        double committed = 1.0;   // 固定速度（点击后）
        Form flyout = null;
        System.Windows.Forms.Timer closeTimer = null;
        Action<double> notify = delegate(double s) { btn.Text = SpeedText(s); if (onSpeedChange != null) { try { onSpeedChange(s); } catch { } } };
        Action<double> doApply = delegate(double s) { if (apply != null) { try { apply(s); } catch { } } notify(s); };
        Action scheduleClose = delegate
        {
            if (closeTimer != null) return;
            closeTimer = new System.Windows.Forms.Timer { Interval = 200 };
            closeTimer.Tick += delegate
            {
                closeTimer.Stop(); closeTimer.Dispose(); closeTimer = null;
                if (flyout != null) { try { flyout.Close(); flyout.Dispose(); } catch { } flyout = null; }
                doApply(committed);   // 离开浮层恢复固定速度
            };
            closeTimer.Start();
        };
        Action cancelClose = delegate { if (closeTimer != null) { closeTimer.Stop(); closeTimer.Dispose(); closeTimer = null; } };
        btn.MouseEnter += delegate
        {
            if (flyout != null && !flyout.IsDisposed) return;
            cancelClose();
            flyout = new Form { FormBorderStyle = FormBorderStyle.None, ShowInTaskbar = false, StartPosition = FormStartPosition.Manual, BackColor = Config.BG };
            int bw = 38, x = 0;
            var labels = new Label[SpeedSteps.Length];
            for (int i = 0; i < SpeedSteps.Length; i++)
            {
                double s = SpeedSteps[i];
                var lbl = new Label { Text = SpeedText(s), AutoSize = false, Size = new Size(bw, 24), Location = new Point(x, 0), TextAlign = ContentAlignment.MiddleCenter, Font = btn.Font, ForeColor = Config.FG, BackColor = (Math.Abs(s - committed) < 0.001) ? Config.BgHover : Config.BG, Cursor = Cursors.Hand };
                int idx = i;
                lbl.MouseEnter += delegate
                {
                    cancelClose();
                    doApply(s);   // 悬停预览：临时应用
                    for (int j = 0; j < labels.Length; j++) if (labels[j] != null && !labels[j].IsDisposed) labels[j].BackColor = (j == idx) ? Config.BgHover : Config.BG;
                };
                lbl.MouseLeave += delegate { scheduleClose(); };
                lbl.Click += delegate { committed = s; };   // 点击固定该速度
                flyout.Controls.Add(lbl); labels[i] = lbl; x += bw;
            }
            var p = btn.PointToScreen(Point.Empty);
            flyout.Location = new Point(p.X, p.Y - 28);   // 上移，不覆盖按钮
            flyout.Size = new Size(x, 24);
            var owner = btn.FindForm();
            if (owner != null) flyout.Show(owner); else flyout.Show();
            flyout.MouseEnter += delegate { cancelClose(); };
            flyout.MouseLeave += delegate { scheduleClose(); };
            flyout.Deactivate += delegate { if (flyout != null) { try { flyout.Close(); flyout.Dispose(); } catch { } flyout = null; doApply(committed); } };
        };
        btn.MouseLeave += delegate { scheduleClose(); };
    }

    // 倍速按钮：显示当前倍速，悬停弹出横排速度选项
    internal static Button SpeedButton(Action<double> apply, Action<double> onSpeedChange)
    {
        var b = new Button
        {
            Text = SpeedText(1.0),
            Width = 46,
            Dock = DockStyle.Left,
            FlatStyle = FlatStyle.Flat,
            ForeColor = Config.FG,
            BackColor = Config.BG,
            Font = new Font("Microsoft YaHei", 8),
        };
        b.FlatAppearance.BorderSize = 0;
        b.FlatAppearance.MouseOverBackColor = Config.BgHover;
        b.FlatAppearance.MouseDownBackColor = Config.BgHover;
        AttachSpeedHover(b, apply, onSpeedChange);
        return b;
    }

    // 窗口右上角速度提示浮层：speed != 1.0 时显示
    internal static Label CreateSpeedHint(Control host, int yOff)
    {
        var hint = new Label
        {
            AutoSize = false,
            Size = new Size(50, 20),
            Text = "",
            Font = new Font("Microsoft YaHei", 9f, FontStyle.Bold),
            ForeColor = Color.White,
            BackColor = Color.FromArgb(160, 0, 0, 0),
            TextAlign = ContentAlignment.MiddleCenter,
            Visible = false,
        };
        host.Controls.Add(hint);
        hint.BringToFront();
        PositionSpeedHint(hint, host, yOff);
        host.SizeChanged += delegate { PositionSpeedHint(hint, host, yOff); };
        return hint;
    }

    private static void PositionSpeedHint(Label hint, Control host, int yOff)
    {
        if (hint == null || hint.IsDisposed) return;
        hint.Location = new Point(host.Width - hint.Width - 6, yOff);
    }

    internal static void UpdateSpeedHint(Label hint, double speed)
    {
        if (hint == null || hint.IsDisposed) return;
        hint.Text = SpeedText(speed);
        hint.Visible = Math.Abs(speed - 1.0) > 0.001;
        var host = hint.Parent;
        if (host != null) hint.Location = new Point(host.Width - hint.Width - 6, hint.Location.Y);
    }

    // 关闭按钮：关掉承载的预览窗（播放会话随窗体 Dispose 一并停止）
    internal static Button CloseButton(Control owner)
    {
        var b = new Button
        {
            Text = "✕",
            Width = 30,
            Dock = DockStyle.Right,
            FlatStyle = FlatStyle.Flat,
            ForeColor = MFg,
            BackColor = MBg,
            Font = new Font("Microsoft YaHei", 8),
        };
        b.FlatAppearance.BorderSize = 0;
        b.FlatAppearance.MouseOverBackColor = MHv;
        b.FlatAppearance.MouseDownBackColor = MHv;
        b.Click += delegate
        {
            try
            {
                var f = owner.FindForm();
                if (f != null) f.Close();
            }
            catch { }
        };
        return b;
    }

    internal static string TruncPath(string p)
    {
        if (string.IsNullOrEmpty(p)) return "";
        return p.Length > 48 ? "..." + p.Substring(p.Length - 48) : p;
    }

    // 真实 MP3 检测（魔数）：ID3 头或 MPEG 帧同步。大量“假 MP3”实际是油管 DASH 流
    // （ftyp 容器）改了扩展名——MCI 解不了它们，Media Foundation 打开也极慢。
    // 只有真 MP3 才走 MCI 毫秒级路径
    internal static bool IsRealMp3(string path)
    {
        try
        {
            using (var fs = new System.IO.FileStream(path, System.IO.FileMode.Open, System.IO.FileAccess.Read, System.IO.FileShare.ReadWrite))
            {
                var b = new byte[3];
                if (fs.Read(b, 0, 3) < 3) return false;
                if (b[0] == 0x49 && b[1] == 0x44 && b[2] == 0x33) return true;          // "ID3"
                if (b[0] == 0xFF && (b[1] & 0xE0) == 0xE0) return true;                  // MPEG 帧同步
                return false;
            }
        }
        catch { return false; }
    }

        // ===== Shell 缩略图（SVG 渲染图，零依赖）=====
        [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
        private static extern void SHCreateItemFromParsingName(string path, IntPtr pbc, ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out object ppv);

        private static readonly Guid IID_ShellItemImageFactory = new Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b");

        [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b")]
        private interface IShellItemImageFactory
        {
            [PreserveSig]
            int GetImage(SIZE size, SIIGBF flags, out IntPtr phbm);
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct SIZE { public int cx; public int cy; }

        [Flags]
        private enum SIIGBF { ResizeToFit = 0, BiggerSizeOk = 1, MemoryOnly = 2, IconOnly = 4, ThumbnailOnly = 8, InCacheOnly = 0x10 }

        [DllImport("gdi32.dll")]
        private static extern bool DeleteObject(IntPtr hObject);

        // thumbnailOnly=true：仅接受真缩略图（无扩展时返回 null，避免拿到通用图标误导）
        internal static WinImage ShellThumb(string path, int maxPx, bool thumbnailOnly)
        {
            try
            {
                object obj;
                var iid = IID_ShellItemImageFactory;
                SHCreateItemFromParsingName(path, IntPtr.Zero, ref iid, out obj);
                var factory = (IShellItemImageFactory)obj;
                IntPtr hbm;
                int hr = factory.GetImage(new SIZE { cx = maxPx, cy = maxPx },
                    thumbnailOnly ? SIIGBF.ThumbnailOnly : SIIGBF.ResizeToFit, out hbm);
                if (hr != 0 || hbm == IntPtr.Zero) return null;
                WinImage img;
                using (var src = Image.FromHbitmap(hbm)) img = new Bitmap(src);
                DeleteObject(hbm);
                return img;
            }
            catch { return null; }
        }

        // 解码失败时的缩略图兜底：按面板实际宽度取图，避免放大后是拉糊的小图。
        // 返回创建的 PictureBox（取不到缩略图时为 null），调用方负责在别的东西顶上时把它移除。
        internal static PictureBox ShowThumbFallback(string path, WinPanel panel, WinControl host)
        {
            var thumb = ShellThumb(path, Math.Max(Config.PreviewMax * 2, panel.Width), false);
            if (thumb == null) return null;
            try { host.Hide(); } catch { }
            var pb = new PictureBox { Dock = DockStyle.Fill, SizeMode = PictureBoxSizeMode.Zoom, Image = thumb, BackColor = Color.Black };
            panel.Controls.Add(pb);
            return pb;
        }

        // 刻度尺"悬停试速"统一接线：提示浮层即时显示（便宜），实际 SpeedRatio 变更
        // 驻留 180ms 才应用——MF 改速率要重建播放拓扑、ffmpeg 路径要重建 atempo 滤镜链，
        // 划过刻度尺去拉进度条时逐格应用会把播放卡出一串顿挫（用户实测卡顿源）
        internal static void AttachSpeedRuler(SpeedRuler ruler, IMediaSession session, Label hint)
        {
            System.Windows.Forms.Timer debounce = null;
            double pending = double.NaN;
            Action apply = delegate
            {
                if (debounce != null) debounce.Stop();
                if (double.IsNaN(pending) || session == null) return;
                double r = pending; pending = double.NaN;
                try { if (Math.Abs(session.SpeedRatio - r) > 0.001) session.SpeedRatio = r; } catch { }
            };
            ruler.PreviewSpeed += delegate(double r)
            {
                UpdateSpeedHint(hint, r);
                pending = r;
                if (debounce == null)
                {
                    debounce = new System.Windows.Forms.Timer { Interval = 180 };
                    debounce.Tick += delegate { apply(); };
                }
                debounce.Stop(); debounce.Start();   // 重启计时 = 驻留判定
            };
            ruler.CommitSpeed += delegate(double r)
            {
                if (debounce != null) debounce.Stop();
                pending = double.NaN;
                if (session != null) { try { session.SpeedRatio = r; } catch { } }
                UpdateSpeedHint(hint, r);
            };
            ruler.RestoreSpeed += delegate
            {
                if (debounce != null) debounce.Stop();
                pending = double.NaN;
                if (session != null) { try { if (Math.Abs(session.SpeedRatio - ruler.Committed) > 0.001) session.SpeedRatio = ruler.Committed; } catch { } }
                UpdateSpeedHint(hint, ruler.Committed);
            };
        }

        // ===== WPF MediaElement 播放器（音频+视频统一，Media Foundation 解码，零部署）=====
        private static bool _wpfInited;
        internal static void EnsureWpf()
        {
            if (_wpfInited) return;
            if (Application.Current == null) new Application { ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown };
            _wpfInited = true;
        }

        internal static string Fmt(TimeSpan t)
        {
            if (t.TotalHours >= 1) return ((int)t.TotalHours).ToString("00") + t.ToString(@"\:mm\:ss");
            return t.ToString(@"mm\:ss");
        }


        // 媒体面板：视频带底部控制条；音频只返回一个 1×1 的 WPF 宿主，
        // 操作栏（播放键/进度覆盖层/频谱）由 PreviewForm 自绘，播放状态通过 MediaSession 读写
        internal static WinControl MediaPlayer(string path, bool isVideo, int w, int h)
        {
            // 音频优先走 ffmpeg + atempo（保调倍速）：检测到 ffmpeg 就用，
            // 没检测到回退 MCI/WPF（倍速会变音调）
            if (!isVideo)
            {
                var fast = TryBuildFastAudioPlayer(path, w, h);
                if (fast != null) return fast;
            }
            var panel = new WinPanel { Size = new DrawingSize(w, h), BackColor = Config.BG };
            var session = new MediaSession(path, isVideo);
            panel.Tag = session;
            var host = session.HostView;
            host.Dock = DockStyle.Fill;
            panel.Controls.Add(host);
            // z 序里索引 0 是最前（BringToFront 就是移到 0），Dock 按 z 序从后往前排：
            // 宿主在最前 → Fill 拿到除底栏外的全部区域。
            panel.Controls.SetChildIndex(host, 0);
            panel.Disposed += delegate { session.Close(); };

            if (!isVideo) return panel;   // 音频：画面交给 PreviewForm 的操作栏

            // 画面空白（黑边）用深色垫底，避免浅色主题下大片白底
            // （MediaElement 不支持 Background，深色由 ElementHost 的背景透出）
            panel.BackColor = Color.FromArgb(0x15, 0x13, 0x10);
            try { host.BackColor = panel.BackColor; } catch { }

            var bar = new WinPanel { Dock = DockStyle.Bottom, Height = 38, BackColor = MBg, Tag = "mbar" };   // mbar=全屏时隐藏的媒体控制条
            var btn = new Button { Text = "❚❚", Width = 28, FlatStyle = FlatStyle.Flat, ForeColor = MFg, BackColor = MBg, Font = new Font("Microsoft YaHei", 9) };
            // 去掉 Flat 按钮的反色边框与悬停反色，保持与主题一致
            btn.FlatAppearance.BorderSize = 0;
            btn.FlatAppearance.MouseOverBackColor = MHv;
            btn.FlatAppearance.MouseDownBackColor = MHv;
            var lblTime = new Label { Width = 96, Text = I18n.T("media_loading"), TextAlign = ContentAlignment.MiddleLeft, ForeColor = MMu, BackColor = MBg, AutoEllipsis = true, Font = new Font("Microsoft YaHei", 8) };
            // 进度条单独一行（原型：控制条上方一条通栏进度）
            var progRow = new WinPanel { Dock = DockStyle.Bottom, Height = 14, BackColor = MBg, Padding = new Padding(10, 2, 10, 2), Tag = "mbar" };
            var prog = new SeekBar { Dock = DockStyle.Fill };
            progRow.Controls.Add(prog);
            // 左上角媒体规格角标：分辨率 · 时长。MediaElement 拿不到帧率、也判不了有无声轨，
            // 这两条只留给 ffmpeg 兜底路径（MediaDecoder.FfmpegVideoPanel）显示完整角标
            var specBadge = new Label
            {
                AutoSize = true,
                Location = new Point(4, 4),
                Font = new Font("Microsoft YaHei", 8f),
                ForeColor = Color.White,
                BackColor = Color.FromArgb(160, 30, 30, 36),
                Padding = new Padding(4, 2, 4, 2),
                Visible = false,
            };
            panel.Controls.Add(specBadge);
            specBadge.BringToFront();   // 压在画面上层；Label 挡不挡鼠标无所谓（悬停交互在 WPF 宿主里）
            // 倍速鱼眼刻度尺：嵌在控制条「时间」与「音量」之间（原型 row 内）。
            // 显隐严格跟随 VideoSpeedToggle：关闭时连刻度尺都不显示。
            var ruler = new SpeedRuler { Width = 190, Height = 30, Visible = Config.VideoSpeedToggle };
            AttachSpeedRuler(ruler, session, null);
            var cls = CloseButton(panel);
            cls.Dock = DockStyle.None;
            // 倍速按钮：显示当前倍率；VideoSpeedToggle 关闭时连同刻度尺一起隐藏
            var speedBtn = new Button { Text = SpeedText(1.0), Width = 40, FlatStyle = FlatStyle.Flat, ForeColor = MFg, BackColor = MBg, Font = new Font("Microsoft YaHei", 8), Visible = Config.VideoSpeedToggle };
            speedBtn.FlatAppearance.BorderSize = 0;
            speedBtn.FlatAppearance.MouseOverBackColor = MHv;
            speedBtn.FlatAppearance.MouseDownBackColor = MHv;
            // 静音键：默认静音开关（Config.PreviewMuted 时视频起始即为静音态）
            bool startMuted = false;
            try { startMuted = session.WpfMedia.IsMuted; } catch { }
            var muteBtn = new Button { Text = startMuted ? "🔇" : "🔊", Width = 26, FlatStyle = FlatStyle.Flat, ForeColor = MFg, BackColor = MBg, Font = new Font("Microsoft YaHei", 9) };
            muteBtn.FlatAppearance.BorderSize = 0;
            muteBtn.FlatAppearance.MouseOverBackColor = MHv;
            muteBtn.FlatAppearance.MouseDownBackColor = MHv;
            muteBtn.Click += delegate
            {
                bool m = false;
                try { m = !session.WpfMedia.IsMuted; session.WpfMedia.IsMuted = m; } catch { }
                muteBtn.Text = m ? "🔇" : "🔊";
            };
            // 音量条：点击设值（与进度条同交互）；调过就记住（Config.PreviewVolume），下次预览直接用
            var volBar = new SeekBar { Width = 56 };
            session.VolumeBar = volBar;   // 滚轮悬停音量条调音量（WheelFilter 经 PreviewForm.VideoWheel 取用）
            double vol0 = Math.Max(0.0, Math.Min(1.0, Config.PreviewVolume / 100.0));
            volBar.Ratio = vol0;
            session.Volume = vol0;
            volBar.Seek += delegate(double r)
            {
                r = Math.Max(0.0, Math.Min(1.0, r));
                session.Volume = r;
                volBar.Ratio = r;
                Config.PreviewVolume = Math.Round(r * 100);
                Config.Save();
            };
            // 控制条：[播放][时间] … [静音][音量][标记][倍速][关闭]
            var markBtn = new Button
            {
                Text = "＋",
                Width = 30,
                // 不用 Dock：layoutBar 统一按绝对坐标定位所有按钮，Dock 会在 Resize 时
                // 抢先重排并让 SetBounds 失效，导致右侧控件错位、倍速按钮被音量条盖住
                FlatStyle = FlatStyle.Flat,
                ForeColor = MFg,
                BackColor = MBg,
                Font = new Font("Microsoft YaHei", 9)
            };
            markBtn.FlatAppearance.BorderSize = 0;
            markBtn.FlatAppearance.MouseOverBackColor = MHv;
            markBtn.FlatAppearance.MouseDownBackColor = MHv;
            Tips.Set(markBtn, "加入/移出筛选架（右上角浮窗）");
            Action updateMark = delegate { markBtn.Text = CullTray.Contains(path) ? "✓" : "＋"; };
            markBtn.Click += delegate { CullTray.Toggle(path); updateMark(); };
            updateMark();
            // AB 循环按钮：三态循环 — 关闭 → 标记 A 点 → 标记 B 点并循环 A↔B → 取消（右键也可取消）
            var abBtn = new Button { Text = "AB", Width = 30, FlatStyle = FlatStyle.Flat, ForeColor = MFg, BackColor = MBg, Font = new Font("Microsoft YaHei", 8) };
            abBtn.FlatAppearance.BorderSize = 0;
            abBtn.FlatAppearance.MouseOverBackColor = MHv;
            abBtn.FlatAppearance.MouseDownBackColor = MHv;
            double? abA = null, abB = null;   // 循环区间（秒）；abB 有值 = 循环进行中
            Timer abTick = null;
            DateTime abLastJump = DateTime.MinValue;
            Action syncAbUi = null;
            Action ensureAbTick = delegate
            {
                if (abTick == null)
                {
                    abTick = new Timer { Interval = 30 };
                    abTick.Tick += delegate
                    {
                        if (!abA.HasValue || !abB.HasValue) return;
                        if (!session.IsLoaded || !session.IsPlaying) return;
                        double dur = session.Duration.TotalSeconds;
                        if (dur <= 0) return;
                        // 刚跳回 A 点、Position 尚未更新的短暂窗口：避免同一轮连续重复 Seek
                        if ((DateTime.Now - abLastJump).TotalMilliseconds < 150) return;
                        if (session.Position.TotalSeconds >= abB.Value)
                        {
                            abLastJump = DateTime.Now;
                            session.SeekRatio(Math.Max(0.0, Math.Min(0.999, abA.Value / dur)));
                        }
                    };
                }
                if (!abTick.Enabled) abTick.Start();
            };
            syncAbUi = delegate
            {
                bool hasA = abA.HasValue, looping = hasA && abB.HasValue;
                abBtn.Text = (hasA && !looping) ? "A" : "AB";
                abBtn.ForeColor = hasA ? MAb : MFg;
                Tips.Set(abBtn, I18n.T(looping ? "ab_loop_on" : (hasA ? "ab_loop_a" : "ab_loop_off")));
                double dur = session.Duration.TotalSeconds;
                if (hasA && dur > 0)
                    prog.SetAbRange(abA.Value / dur, abB.HasValue ? (double?)(abB.Value / dur) : null);
                else
                    prog.SetAbRange(null, null);
                if (looping) ensureAbTick();
                else if (abTick != null) abTick.Stop();
            };
            abBtn.Click += delegate
            {
                double dur = session.Duration.TotalSeconds;
                if (dur <= 0) return;
                double cur = Math.Max(0.0, Math.Min(dur, session.Position.TotalSeconds));
                if (!abA.HasValue)
                {
                    abA = cur; abB = null;   // 标记 A 点
                }
                else if (!abB.HasValue)
                {
                    if (cur <= abA.Value + 0.2) abA = cur;   // 与 A 点相同或在其之前：视为重新标记 A 点
                    else abB = cur;                          // 标记 B 点并开始循环
                }
                else
                {
                    abA = null; abB = null;   // 取消循环
                }
                syncAbUi();
            };
            abBtn.MouseUp += delegate(object s, MouseEventArgs e)
            {
                if (e.Button != MouseButtons.Right || !abA.HasValue) return;
                abA = null; abB = null;
                syncAbUi();
            };
            syncAbUi();
            bar.Controls.Add(btn);
            bar.Controls.Add(lblTime);
            bar.Controls.Add(ruler);          // 鱼眼尺嵌在时间之后
            bar.Controls.Add(muteBtn);
            bar.Controls.Add(volBar);
            bar.Controls.Add(markBtn);
            bar.Controls.Add(abBtn);
            bar.Controls.Add(speedBtn);
            bar.Controls.Add(cls);
            Action layoutBar = delegate
            {
                int right = bar.ClientSize.Width;
                // 方点横线在 ruler 内 cy=26；按钮中线对齐它 → top=14
                int lineTop = 14;
                // 用开关判断，而非控件 Visible：构造期父级还没显示，Visible 恒为 false，
                // 会导致倍速值不占位、尺子越过它，出现"当前倍速压住 2.5x/3x"的错位。
                bool speedOn = Config.VideoSpeedToggle;
                cls.SetBounds(right - 28, lineTop, 24, 24); right -= 32;
                volBar.SetBounds(right - 56, lineTop + 4, 56, 16); right -= 60;
                muteBtn.SetBounds(right - 26, lineTop, 26, 24); right -= 30;
                markBtn.SetBounds(right - 30, lineTop, 30, 24); right -= 34;
                abBtn.SetBounds(right - 30, lineTop, 30, 24); right -= 34;
                // 当前倍速提示固定紧跟在刻度尺右侧（尺子先扣掉它的占位，两者永不重叠）
                int readoutW = speedOn ? Dpi.S(46) : 0;
                right -= readoutW;
                if (speedOn) speedBtn.SetBounds(right + Dpi.S(2), lineTop, readoutW - Dpi.S(4), 24);
                btn.SetBounds(4, lineTop, 26, 24);
                // 时间固定宽，紧跟鱼眼尺（原型：时间 → ruler → 倍速值提示）
                lblTime.SetBounds(32, lineTop, 78, 24);
                int rulerX = 32 + 78 + 8;
                // 窗口拉宽时倍速尺不跟着无限拉伸，保持紧凑的 9 档排布
                int rulerW = Math.Max(0, Math.Min(Dpi.S(240), right - rulerX - 8));
                ruler.SetBounds(rulerX, 0, rulerW, bar.ClientSize.Height);
                ruler.SendToBack();   // 任何情况下都让倍速值/音量等按钮压在尺子之上
                // 宽度不足时隐藏 9 档刻度（否则挤成一团），倍速值仍显示
                ruler.Visible = speedOn && rulerW >= Dpi.S(72);
                speedBtn.Visible = speedOn;
                if (speedOn) speedBtn.BringToFront();
            };
            bar.Resize += delegate { layoutBar(); };
            // progRow/bar 后加（最底层 Dock 先处理）→ 视觉顺序：进度 / 控制条
            panel.Controls.Add(progRow);
            panel.Controls.Add(bar);
            layoutBar();

            // 刻度尺常显：点击档位即固定倍速；VideoSpeedToggle 关闭时不显示（构造时已处理）。
            speedBtn.Click += delegate { /* 常显后无需切换显隐，保留按钮命中以免误触画面 */ };
            ruler.CommitSpeed += delegate(double sp) { speedBtn.Text = SpeedText(sp); };
            ruler.PreviewSpeed += delegate(double sp) { speedBtn.Text = SpeedText(sp); };
            ruler.RestoreSpeed += delegate { speedBtn.Text = SpeedText(ruler.Committed); };

            // 画面交互：点击=播放/暂停（画面缩放后的拖动平移不算点击）。
            // 已移除"长按最高倍速"功能——倍速统一由底部刻度尺控制。
            session.WpfMedia.MouseLeftButtonUp += delegate(object s, System.Windows.Input.MouseButtonEventArgs e)
            {
                e.Handled = true;
                if (session.VidDragged) { session.VidEndDrag(); return; }
                session.Toggle();
                btn.Text = session.IsPlaying ? "❚❚" : "▶";
            };

            session.Opened += delegate
            {
                Program.DebugLog("[mp] media-opened video " + path);
                // WPF 宿主初始化完成后保一次顶：加载期间窗口易被刚激活的资源管理器压到下面
                try
                {
                    var owner = panel.FindForm();
                    if (owner != null && owner.IsHandleCreated)
                        PopupForm.EnsureWinTopmost(owner.Handle, "media-opened video");
                }
                catch { }
                // 左上角规格角标：MediaOpened（Opened 之前）已填好宽高与时长，Opened 就在 UI 线程，直接写
                try
                {
                    if (session.NaturalWidth > 0 && session.NaturalHeight > 0 && session.Duration > TimeSpan.Zero)
                    {
                        specBadge.Text = session.NaturalWidth + "×" + session.NaturalHeight + " · " + Fmt(session.Duration);
                        specBadge.Visible = !Config.PreviewInfoBar;   // 信息栏开启时由信息栏承载规格
                        // 同步给预览窗信息栏（宽度够时才显示，见 PreviewForm.LayoutInfoBar）
                        var pf = specBadge.FindForm() as PreviewForm;
                        if (pf != null) pf.SetMediaSpec(specBadge.Text);
                    }
                }
                catch { }
                // 视频拿到真实分辨率后按该宽高比调整预览窗（音频没有画面，不动）
                if (session.NaturalWidth > 0 && session.NaturalHeight > 0)
                {
                    try
                    {
                        var form = panel.FindForm() as PreviewForm;
                        if (form != null) form.FitVideoAspect(session.NaturalWidth, session.NaturalHeight);
                    }
                    catch { }
                }
            };
            // ===== 视频解码兜底 =====
            // 两条路：① 系统解码器（Media Foundation）默认，快且带声音；
            //          ② ffmpeg 帧流 —— 系统解不了时顶上（ProRes / 10bit / 4:2:2 / HEVC 等）。
            // 并行探一次编码信息：探到系统一定解不了，就不等 MediaFailed 白等一次，直接切 ffmpeg。
            bool ffmpegStarted = false;
            FfmpegVideoPanel ffmpegPanel = null;
            Action handleVideoEnded = null;
            bool thumbShown = false;
            PictureBox thumbBox = null;
            VideoInfo probed = null;

            // force=true：ffmpeg 也失败了，这是最后一张救命图，必须试。
            Action<bool> showThumb = delegate(bool force)
            {
                if (thumbShown) return;
                // 探测已判定"系统解码器一定解不了"时不必再取 Shell 缩略图：
                // Shell 缩略图处理器走的正是同一条 Media Foundation 解码路，对这类文件必然取不到图，
                // 白白在 UI 线程上做一次 COM 调用（高码流文件首次取图还可能很慢）。
                if (!force && probed != null) return;
                thumbShown = true;
                Program.DebugLog("[mp] show-thumb " + MediaPreview.TruncPath(path));
                thumbBox = ShowThumbFallback(path, panel, host);
            };

            Action switchToFfmpeg = delegate
            {
                if (ffmpegStarted) return;
                if (FfmpegTools.FindFfmpeg() == null) return;   // 没装 ffmpeg → 保持缩略图
                ffmpegStarted = true;
                try
                {
                    Program.DebugLog("[ffmpeg-video] swap start " + MediaPreview.TruncPath(path));
                    // 宿主隐藏 + 退出 Dock 计算：ffmpeg 面板是 Dock=Fill 且排在最前，
                    // 若宿主仍占着 Fill，剩余空间会被它吃光 → ffmpeg 面板拿到 0 面积（画面看不见）。
                    try { host.Hide(); host.Dock = DockStyle.None; } catch { }
                    // 同步停掉 MediaElement：只隐藏画面不停播时，它会继续用自带音轨出声，
                    // 和下面 ffmpeg 的音频声道叠成"前后两次播放"
                    try { session.Pause(); } catch { }
                    var fv = new FfmpegVideoPanel(path, panel.Width, panel.Height, probed);
                    ffmpegPanel = fv;
                    fv.Ended += delegate { if (handleVideoEnded != null && ReferenceEquals(ffmpegPanel, fv)) handleVideoEnded(); };
                    fv.Dock = DockStyle.Fill;
                    fv.Visible = false;                        // 首帧到达再显示，避免闪黑
                    panel.Controls.Add(fv);
                    panel.Controls.SetChildIndex(fv, 0);
                    fv.VideoSizeKnown += delegate (int vw, int vh)
                    {
                        try
                        {
                            var form = panel.FindForm() as PreviewForm;
                            if (form != null) form.FitVideoAspect(vw, vh);
                        }
                        catch { }
                    };
                    fv.FirstFrameReady += delegate
                    {
                        // 缩略图让位给真实画面；原 WPF 控制条让位给 ffmpeg 自带控制条
                        if (thumbBox != null)
                        {
                            try { panel.Controls.Remove(thumbBox); thumbBox.Dispose(); } catch { }
                            thumbBox = null;
                        }
                        try
                        {
                            bar.Hide();
                            progRow.Hide();
                            ruler.Hide();
                            fv.Visible = true;
                            fv.BringToFront();
                        }
                        catch { }
                    };
                    fv.Failed += delegate
                    {
                        // ffmpeg 也解不出来：回到缩略图（最后一张救命图，force 取）
                        showThumb(true);
                        if (thumbBox != null && !thumbBox.IsDisposed)
                        {
                            try { fv.Visible = false; thumbBox.Visible = true; thumbBox.BringToFront(); } catch { }
                        }
                    };
                }
                catch (Exception ex) { Program.DebugLog("[ffmpeg-video] swap fail " + ex.Message); }
            };

            session.Failed += delegate
            {
                // Media Foundation 解不了的规格，WPF MediaElement 会直接抛 MediaFailed。
                // 先用 Shell 缩略图秒出兜底，再切到 ffmpeg 帧流解码。
                btn.Enabled = false;
                lblTime.Text = I18n.T("media_decode_fail");
                Program.DebugLog("[mp] media-failed " + MediaPreview.TruncPath(path));
                if (!ffmpegStarted) showThumb(false);
                switchToFfmpeg();
            };

            // 并行探测：探到"系统一定解不了"就提前切 ffmpeg，省掉一次必然失败的 MediaElement 尝试
            System.Threading.ThreadPool.QueueUserWorkItem(delegate
            {
                var info = VideoProbe.ProbeCached(path);
                if (info == null || SystemDecoder.CanDecode(info)) return;   // 系统能解 → 等它自己开
                probed = info;
                try
                {
                    if (panel.IsDisposed) return;
                    panel.BeginInvoke((MethodInvoker)delegate
                    {
                        if (panel.IsDisposed) return;
                        switchToFfmpeg();
                    });
                }
                catch { }
            });
            // 视频播放结束后的动作（Config.VideoEndAction）：0=暂停 1=循环 2=下一文件 3=上一文件
            handleVideoEnded = delegate
            {
                int act = Config.VideoEndAction;
                if (act == 2 || act == 3)
                {
                    var pf = panel.IsDisposed ? null : panel.FindForm() as PreviewForm;
                    Action<int> nav = (pf != null && !pf.IsDisposed) ? pf.OnNavFile : null;
                    if (nav != null)
                    {
                        int dir = act == 2 ? 1 : -1;
                        Action go = delegate { try { if (pf != null && !pf.IsDisposed) nav(dir); } catch { } };
                        if (pf.IsHandleCreated)
                        {
                            try { pf.BeginInvoke((MethodInvoker)delegate { go(); }); return; } catch { }
                        }
                        go();
                        return;
                    }
                    act = 1;   // 没有可切换的预览窗（如独立窗口已脱钩）→ 回退为循环
                }
                if (act == 1)
                {
                    if (ffmpegPanel != null && !ffmpegPanel.IsDisposed) { ffmpegPanel.RestartFromStart(); return; }
                    try { session.SeekRatio(0); } catch { }   // 复位到开头（Position 只读，用 SeekRatio）
                    session.Play();
                    btn.Text = "❚❚";
                }
                else if (ffmpegPanel == null)
                {
                    btn.Text = "▶";   // 暂停：视频停在结尾，按钮回到播放态
                }
            };
            session.Ended += delegate
            {
                if (session.IsVideo)
                {
                    // AB 循环中播到结尾：回到 A 点继续循环，不执行结束动作
                    if (abA.HasValue && abB.HasValue)
                    {
                        double dur = session.Duration.TotalSeconds;
                        if (dur > 0)
                        {
                            session.SeekRatio(Math.Max(0.0, Math.Min(0.999, abA.Value / dur)));
                            session.Play();
                            btn.Text = "❚❚";
                            return;
                        }
                    }
                    handleVideoEnded();
                }
                else btn.Text = "▶";
            };

            btn.Click += delegate
            {
                session.Toggle();
                btn.Text = session.IsPlaying ? "❚❚" : "▶";
            };
            var tick = new Timer { Interval = 500 };
            tick.Tick += delegate
            {
                // 设置里切换信息栏开关时即时同步左上角规格角标（文字仍由 Opened 事件写入）
                if (specBadge.Text.Length > 0) specBadge.Visible = !Config.PreviewInfoBar;
                if (!session.IsLoaded || session.Duration <= TimeSpan.Zero) return;
                lblTime.Text = Fmt(session.Position) + " / " + Fmt(session.Duration);
                prog.DurationSec = session.Duration.TotalSeconds;
                prog.Ratio = session.Position.TotalMilliseconds / session.Duration.TotalMilliseconds;
                btn.Text = session.IsPlaying ? "❚❚" : "▶";
            };
            tick.Start();
            prog.Seek += delegate(double ratio)
            {
                session.SeekRatio(ratio);
                prog.Ratio = ratio;
            };
            panel.Disposed += delegate
            {
                try { tick.Stop(); tick.Dispose(); } catch { }
                if (abTick != null) { try { abTick.Stop(); abTick.Dispose(); } catch { } abTick = null; }
            };
            return panel;
        }

        // ffmpeg/MCI 快速音频播放器：不触碰任何 UI 句柄（waveOutOpen / Process.Start /
        // 纯数据 WinControl），可在后台线程构建。waveOutOpen + ffmpeg 进程启动实测
        // ~500ms，放在 UI 线程（预览 BeginInvoke 里）会把全系统鼠标输入冻结半秒。
        // 返回 null = 需要回退 WPF MediaSession 路径（那条必须 UI 线程建）。
        internal static WinControl TryBuildFastAudioPlayer(string path, int w, int h)
        {
            if (FfmpegTools.FindFfmpeg() != null)
            {
                try
                {
                    var ff = new FfmpegAudioSession(path);
                    if (!ff.HasFailed)
                    {
                        var mp = new WinControl { Size = new Size(w, h) };
                        mp.Tag = ff;
                        mp.Disposed += delegate { ff.Close(); };
                        return mp;
                    }
                    ff.Close();
                }
                catch { }
            }
            // 真 MP3 走 MCI：无索引 MP3 的 Media Foundation 打开要全文件扫描求时长（大文件数秒），
            // MCI 只读头部毫秒级打开。魔数检测过滤"假 MP3"（油管 DASH 流改扩展名，MCI 必败）；
            // MCI 打开失败时仍回退 MediaElement
            if (string.Equals(System.IO.Path.GetExtension(path), ".mp3", StringComparison.OrdinalIgnoreCase)
                && IsRealMp3(path))
            {
                try
                {
                    var mci = new MciAudioSession(path);
                    if (!mci.HasFailed)
                    {
                        var mp = new WinControl { Size = new Size(w, h) };
                        mp.Tag = mci;
                        mp.Disposed += delegate { mci.Close(); };
                        return mp;
                    }
                    mci.Close();
                }
                catch { }
            }
            return null;
        }

        // 后台线程预构建失败/过期时兜底：关掉已在播放的会话，避免"扫过即响"
        internal static void DisposeFastAudioPlayer(WinControl ctl)
        {
            if (ctl == null) return;
            try
            {
                var s = ctl.Tag as IMediaSession;
                if (s != null) s.Close();
            }
            catch { }
            try { ctl.Dispose(); } catch { }
        }

        // 快速估算音频时长（不读全文件）：
        // MP4/M4A 读 mvhd（分片 fMP4 时长为 0 时读 mehd），WAV 读 fmt 块字节率，
        // MP3 解析首个帧头（CBR 按比特率 / VBR 按 Xing 帧数）；其它容器交给 ffmpeg 探测。
        // 注意：绝不能把 MP3 帧头扫描套到 m4a/ogg/flac 等容器上——AAC/moov 里的随机字节
        // 会出现 0xFF 假帧同步，按假码率×文件大小算出的时长可能偏差数倍（如 59:47 报成 3h23m）。
        internal static double? EstimateDurationMs(string path)
        {
            try
            {
                using (var fs = File.OpenRead(path))
                {
                    long len = fs.Length;
                    var head = new byte[12];
                    if (fs.Read(head, 0, 12) < 12) return null;
                    // WAV：RIFF....WAVE，fmt 块第 28-31 字节是 byteRate
                    if (head[0] == 'R' && head[1] == 'I' && head[2] == 'F' && head[3] == 'F' && head[8] == 'W' && head[9] == 'A')
                    {
                        var fmt = new byte[32];
                        fs.Position = 0;
                        if (fs.Read(fmt, 0, 32) < 32) return null;
                        int byteRate = fmt[28] | (fmt[29] << 8) | (fmt[30] << 16) | (fmt[31] << 24);
                        if (byteRate > 0) return (len - 44) * 1000.0 / byteRate;
                        return null;
                    }
                    // ISO-BMFF（m4a/mp4/m4b，含 Bilibili XCoder 产出的分片 fMP4）：
                    // 头部 4-7 字节是 ftyp/styp/moov 等 box 类型
                    if ((head[4] == 'f' && head[5] == 't' && head[6] == 'y' && head[7] == 'p')
                        || (head[4] == 'm' && head[5] == 'o' && head[6] == 'o' && head[7] == 'v')
                        || (head[4] == 's' && head[5] == 't' && head[6] == 'y' && head[7] == 'p'))
                    {
                        double? mp4 = ProbeMp4DurationMs(fs, len);
                        if (mp4.HasValue && mp4.Value > 0) return mp4.Value;
                        return EstimateFromFfmpeg(path);
                    }
                    bool hasId3 = head[0] == 'I' && head[1] == 'D' && head[2] == '3';
                    bool mp3Ext = string.Equals(Path.GetExtension(path), ".mp3", StringComparison.OrdinalIgnoreCase);
                    if (!hasId3 && !mp3Ext) return EstimateFromFfmpeg(path);
                    // MP3：跳过 ID3v2 标签
                    long dataStart = 0;
                    if (hasId3)
                        dataStart = 10 + (((head[6] & 0x7f) << 21) | ((head[7] & 0x7f) << 14) | ((head[8] & 0x7f) << 7) | (head[9] & 0x7f));
                    fs.Position = dataStart;
                    var buf = new byte[65536];
                    int n = fs.Read(buf, 0, buf.Length);
                    for (int i = 0; i + 4 <= n; i++)
                    {
                        if (buf[i] != 0xFF || (buf[i + 1] & 0xE0) != 0xE0) continue;
                        int ver = (buf[i + 1] >> 3) & 3;   // 3=MPEG1, 2=MPEG2
                        int layer = (buf[i + 1] >> 1) & 3; // 1=Layer III
                        if (ver == 0 || layer != 1) continue;
                        int brIdx = (buf[i + 2] >> 4) & 0xF;
                        int srIdx = (buf[i + 2] >> 2) & 3;
                        if (brIdx == 0 || brIdx == 15 || srIdx == 3) continue;
                        bool mpeg1 = ver == 3;
                        int[] brT1 = { 0, 32, 40, 48, 56, 64, 80, 96, 112, 128, 160, 192, 224, 256, 320, 0 };
                        int[] brT2 = { 0, 8, 16, 24, 32, 40, 48, 56, 64, 80, 96, 112, 128, 144, 160, 0 };
                        int bitrate = (mpeg1 ? brT1[brIdx] : brT2[brIdx]) * 1000;
                        int[] srT1 = { 44100, 48000, 32000 };
                        int[] srT2 = { 22050, 24000, 16000 };
                        int srate = (mpeg1 ? srT1[srIdx] : srT2[srIdx]);
                        int samplesPerFrame = mpeg1 ? 1152 : 576;
                        // 校验下一帧同步，排除数据区里偶然出现的 0xFF 假帧头
                        int frameLen = (int)((long)(mpeg1 ? 144 : 72) * bitrate / srate) + ((buf[i + 2] >> 1) & 1);
                        if (frameLen <= 4) continue;
                        if (i + frameLen + 2 <= n)
                        {
                            if (buf[i + frameLen] != 0xFF || (buf[i + frameLen + 1] & 0xE0) != 0xE0) continue;
                        }
                        else if (dataStart + i + frameLen > len)
                        {
                            continue;
                        }
                        // VBR：Xing/Info 标签带总帧数 → 精确
                        // 侧信息长度随版本/声道数变化（MPEG1 立体声 32、单声道 17；MPEG2 17/9）
                        int[] sideInfo = mpeg1 ? new[] { 32, 17 } : new[] { 17, 9 };
                        foreach (int side in sideInfo)
                        {
                            int xoff = i + 4 + side;
                            if (xoff + 16 > n) continue;
                            if (!((buf[xoff] == 'X' && buf[xoff + 1] == 'i' && buf[xoff + 2] == 'n' && buf[xoff + 3] == 'g')
                                || (buf[xoff] == 'I' && buf[xoff + 1] == 'n' && buf[xoff + 2] == 'f' && buf[xoff + 3] == 'o'))) continue;
                            int flags = (buf[xoff + 4] << 24) | (buf[xoff + 5] << 16) | (buf[xoff + 6] << 8) | buf[xoff + 7];
                            if ((flags & 1) != 0)
                            {
                                long frames = ((long)buf[xoff + 8] << 24) | ((long)buf[xoff + 9] << 16) | ((long)buf[xoff + 10] << 8) | (long)buf[xoff + 11];
                                if (frames > 0) return frames * samplesPerFrame * 1000.0 / srate;
                            }
                        }
                        // CBR：按比特率估算（去掉 ID3v1 尾标签 128 字节）
                        long tail = len >= 128 ? 128 : 0;
                        return (len - dataStart - tail) * 8.0 * 1000.0 / bitrate;
                    }
                    return EstimateFromFfmpeg(path);
                }
            }
            catch { }
            return null;
        }

        // 非 MP3/WAV/MP4 容器，或容器头部时长缺失时，用 ffmpeg -i 的 stderr 读取真实时长
        private static double? EstimateFromFfmpeg(string path)
        {
            try
            {
                var vi = VideoProbe.ProbeCached(path);
                if (vi != null && vi.DurationSec > 0) return vi.DurationSec * 1000.0;
            }
            catch { }
            return null;
        }

        private static uint Be32(byte[] b, int i)
        {
            return ((uint)b[i] << 24) | ((uint)b[i + 1] << 16) | ((uint)b[i + 2] << 8) | b[i + 3];
        }

        private static ulong Be64(byte[] b, int i)
        {
            return ((ulong)Be32(b, i) << 32) | Be32(b, i + 4);
        }

        // 读取下一个 ISO-BMFF box 头；[4字节 size][4字节 type]，size=1 后跟 8 字节 largesize，size=0 到 end
        private static bool NextMp4Box(FileStream fs, long end, ref long pos, out long payload, out long size, out string type)
        {
            payload = 0; size = 0; type = "";
            if (pos + 8 > end) return false;
            fs.Position = pos;
            var h = new byte[8];
            if (fs.Read(h, 0, 8) < 8) return false;
            uint s32 = Be32(h, 0);
            long hdr = 8, sz = s32;
            if (s32 == 1)
            {
                var ext = new byte[8];
                if (fs.Read(ext, 0, 8) < 8) return false;
                sz = 0;
                for (int i = 0; i < 8; i++) sz = (sz << 8) | ext[i];
                hdr = 16;
            }
            else if (s32 == 0) sz = end - pos;
            if (sz < hdr || pos + sz > end) return false;
            type = Encoding.ASCII.GetString(h, 4, 4);
            payload = pos + hdr;
            size = sz - hdr;
            pos += sz;
            return true;
        }

        // 遍历顶层 box 找到 moov，读 mvhd 的 timescale/duration；分片 MP4（mvhd duration=0）回退 mvex/mehd
        private static double? ProbeMp4DurationMs(FileStream fs, long len)
        {
            long pos = 0, p, sz;
            string type;
            for (int top = 0; top < 8192 && NextMp4Box(fs, len, ref pos, out p, out sz, out type); top++)
            {
                if (type != "moov") continue;
                long cpos = p, cend = p + sz;
                long mvexP = 0, mvexSz = 0;
                uint ts = 0;
                double? dur = null;
                for (int child = 0; child < 256 && NextMp4Box(fs, cend, ref cpos, out p, out sz, out type); child++)
                {
                    if (type == "mvhd") dur = ParseMvhd(fs, p, sz, out ts);
                    else if (type == "mvex") { mvexP = p; mvexSz = sz; }
                }
                if ((!dur.HasValue || dur.Value <= 0) && mvexSz > 0)
                    dur = ParseMehd(fs, mvexP, mvexSz, ts);
                return dur;
            }
            return null;
        }

        // mvhd：version 0 → timescale@12, duration@16(4字节)；version 1 → timescale@20, duration@24(8字节)
        private static double? ParseMvhd(FileStream fs, long payload, long size, out uint timescale)
        {
            timescale = 0;
            if (size < 20) return null;
            var b = new byte[32];
            int need = (int)Math.Min(size, b.Length);
            fs.Position = payload;
            if (fs.Read(b, 0, need) < need) return null;
            if (b[0] == 1)
            {
                if (need < 32) return null;
                timescale = Be32(b, 20);
                ulong d = Be64(b, 24);
                return timescale > 0 && d > 0 ? d * 1000.0 / timescale : (double?)null;
            }
            timescale = Be32(b, 12);
            uint d0 = Be32(b, 16);
            return timescale > 0 && d0 > 0 ? d0 * 1000.0 / timescale : (double?)null;
        }

        // mehd（分片 MP4 的总时长，单位同 mvhd timescale）：version 0 → @4(4字节)，version 1 → @4(8字节)
        private static double? ParseMehd(FileStream fs, long payload, long size, uint timescale)
        {
            if (timescale == 0) return null;
            long pos = payload, end = payload + size, p, sz;
            string type;
            for (int i = 0; i < 32 && NextMp4Box(fs, end, ref pos, out p, out sz, out type); i++)
            {
                if (type != "mehd" || sz < 8) continue;
                var b = new byte[12];
                fs.Position = p;
                if (fs.Read(b, 0, 4) < 4) return null;
                int need = b[0] == 1 ? 12 : 8;
                if (sz < need) continue;
                if (fs.Read(b, 4, need - 4) < need - 4) return null;
                double units = b[0] == 1 ? Be64(b, 4) : Be32(b, 4);
                return units > 0 ? units * 1000.0 / timescale : (double?)null;
            }
            return null;
        }

        // 播放中的 MediaElement 占着文件句柄，改名/移动前必须 Close，否则 File.Move 失败
        internal static void StopMedia(WinControl root)
        {
            var session = root.Tag as IMediaSession;
            if (session != null) { session.Close(); return; }
            var me = root.Tag as MediaElement;
            if (me != null) { try { me.Close(); } catch { } }
        }

        // 改名后按新路径重新播放；标题栏的文件名/格式/图标由 PreviewForm.RestoreContentTo 刷新
        internal static void PlayMedia(WinControl root, string path)
        {
            var session = root.Tag as IMediaSession;
            if (session != null) session.Reload(path);
        }

        // 视频预览固定键动作值（与 Config.VideoKey*Action / 设置面板下拉顺序一致）
        internal const int VkActNone = 0;
        internal const int VkActToggle = 1;
        internal const int VkActRewind = 2;
        internal const int VkActForward = 3;
        internal const int VkActMute = 4;
        internal const int VkActSpeedDown = 5;
        internal const int VkActSpeedUp = 6;
        internal const int VkActClose = 7;

        // 键盘钩子只传动作值，具体媒体操作在这里按当前预览的播放路径分发。
        // 主路径走 IMediaSession；ffmpeg 兜底路径的面板是 root 的子控件，方法已加 internal 转发。
        internal static bool RunVideoKeyAction(WinControl root, int action)
        {
            if (root == null || root.IsDisposed || action == VkActNone) return false;
            if (action == VkActClose)
            {
                var form = root.FindForm();
                if (form == null || form.IsDisposed) return false;
                form.Close();
                return true;
            }

            var ffmpeg = FindFfmpegVideoPanel(root);
            if (ffmpeg != null && ffmpeg.Visible)
            {
                switch (action)
                {
                    case VkActToggle: ffmpeg.KeyTogglePlay(); return true;
                    case VkActRewind: ffmpeg.KeySeekSeconds(-5); return true;
                    case VkActForward: ffmpeg.KeySeekSeconds(5); return true;
                    case VkActMute: ffmpeg.KeyToggleAudio(); return true;
                    case VkActSpeedDown: ffmpeg.KeySetSpeed(StepSpeed(ffmpegSpeed(ffmpeg), -1)); return true;
                    case VkActSpeedUp: ffmpeg.KeySetSpeed(StepSpeed(ffmpegSpeed(ffmpeg), 1)); return true;
                }
                return false;
            }

            var session = root.Tag as IMediaSession;
            if (session == null) return false;
            switch (action)
            {
                case VkActToggle: session.Toggle(); UpdateVideoUi(root, null, null); return true;
                case VkActRewind: SeekSeconds(session, -5); return true;
                case VkActForward: SeekSeconds(session, 5); return true;
                case VkActMute: ToggleMute(session, root); return true;
                case VkActSpeedDown: SetSpeedStep(session, root, -1); return true;
                case VkActSpeedUp: SetSpeedStep(session, root, 1); return true;
            }
            return false;
        }

        private static double ffmpegSpeed(FfmpegVideoPanel p) { try { return p.Speed; } catch { return 1.0; } }

        private static FfmpegVideoPanel FindFfmpegVideoPanel(WinControl root)
        {
            if (root == null) return null;
            foreach (Control c in root.Controls)
            {
                var f = c as FfmpegVideoPanel;
                if (f != null) return f;
                f = FindFfmpegVideoPanel(c);
                if (f != null) return f;
            }
            return null;
        }

        private static void SeekSeconds(IMediaSession session, double delta)
        {
            try
            {
                var dur = session.Duration;
                if (dur <= TimeSpan.Zero) return;
                double t = Math.Max(0.0, Math.Min(dur.TotalSeconds, session.Position.TotalSeconds + delta));
                session.SeekRatio(t / dur.TotalSeconds);
            }
            catch { }
        }

        private static void ToggleMute(IMediaSession session, WinControl root)
        {
            var ms = session as MediaSession;
            if (ms == null) return;
            bool muted = false;
            try { muted = !ms.WpfMedia.IsMuted; ms.WpfMedia.IsMuted = muted; }
            catch { return; }
            UpdateVideoUi(root, null, muted);
        }

        private static double StepSpeed(double current, int dir)
        {
            int idx = 0;
            double best = double.MaxValue;
            for (int i = 0; i < SpeedSteps.Length; i++)
            {
                double d = Math.Abs(SpeedSteps[i] - current);
                if (d < best) { best = d; idx = i; }
            }
            idx = Math.Max(0, Math.Min(SpeedSteps.Length - 1, idx + dir));
            return SpeedSteps[idx];
        }

        private static void SetSpeedStep(IMediaSession session, WinControl root, int dir)
        {
            try
            {
                double next = StepSpeed(session.SpeedRatio, dir);
                session.SpeedRatio = next;
                UpdateVideoUi(root, next, null);
            }
            catch { }
        }

        private static void UpdateVideoUi(WinControl root, double? speed, bool? muted)
        {
            if (root == null || root.IsDisposed) return;
            foreach (Control c in root.Controls)
            {
                var ruler = c as SpeedRuler;
                if (ruler != null && speed.HasValue) { try { ruler.SetCommitted(speed.Value); } catch { } }
                var btn = c as Button;
                if (btn != null)
                {
                    if (muted.HasValue && (btn.Text == "🔇" || btn.Text == "🔊"))
                        btn.Text = muted.Value ? "🔇" : "🔊";
                    if (speed.HasValue && btn.Text.EndsWith("×", StringComparison.Ordinal))
                        btn.Text = SpeedText(speed.Value);
                }
                UpdateVideoUi(c, speed, muted);
            }
        }

        // ===== SVG：IE 引擎回退渲染（UI 线程，Shell 无 SVG 缩略图扩展时）=====
        private static bool _emulationSet;
        private static void EnsureBrowserEmulation()
        {
            if (_emulationSet) return;
            _emulationSet = true;
            try
            {
                using (var k = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Internet Explorer\Main\FeatureControl\FEATURE_BROWSER_EMULATION"))
                {
                    string exe = AppDomain.CurrentDomain.FriendlyName;
                    if (k.GetValue(exe) == null) k.SetValue(exe, 11001, Microsoft.Win32.RegistryValueKind.DWord);
                }
            }
            catch { }
        }

        // 深色模式下图形垫浅色底，避免透明底深色图形看不清
        internal static WinControl SvgBrowserPanel(string path)
        {
            EnsureBrowserEmulation();
            bool dark = Config.IsDark;
            var imgBg = dark ? Color.White : Config.BG;
            var panel = new WinPanel { Size = new DrawingSize(320, 380), BackColor = Config.BG };

            var wb = new WebBrowser { Dock = DockStyle.Fill, ScrollBarsEnabled = false, AllowWebBrowserDrop = false };
            string url = Path.GetFullPath(path).Replace('\\', '/');
            wb.DocumentText = "<html><body style='margin:0;padding:0;background:" + ColorTranslator.ToHtml(imgBg) + ";text-align:center;overflow:hidden'>"
                + "<img src='file:///" + url + "' style='max-width:100%;max-height:100%;vertical-align:middle'/></body></html>";

            string code;
            try
            {
                code = File.ReadAllText(path);
                const int maxLen = 65536;
                if (code.Length > maxLen) code = code.Substring(0, maxLen) + "\r\n... (truncated)";
            }
            catch (Exception ex) { code = ex.Message; }
            var tb = new RichTextBox
            {
                Dock = DockStyle.Bottom,
                Height = 140,
                ReadOnly = true,
                BackColor = Config.BG,
                ForeColor = Config.FG,
                BorderStyle = BorderStyle.None,
                Font = new Font("Consolas", 8),
                Text = code,
                WordWrap = false,
                ScrollBars = RichTextBoxScrollBars.Both,
            };

            panel.Controls.Add(wb);
            panel.Controls.Add(tb);
            Win11.ApplyScrollTheme(tb, dark);
            return panel;
        }

        // 自绘进度条：系统 ProgressBar 深色模式下无法着色；轨道用主题描边色，已播放部分用强调色
        // （internal：ffmpeg 帧流面板复用同款进度条）
        internal class SeekBar : WinControl
        {
            private double _ratio;
            public double DurationSec;          // 悬停提示用：媒体总时长（秒）
            private float _hoverRatio = -1f;    // 悬停位置比例（-1=鼠标不在控件上）
            private Panel _tip;                 // 悬浮时间气泡：挂在所属窗体上（进度条太矮，画在自身内会被裁剪/压住轨道）
            private string _tipText;

            // 气泡画板（Panel 的 SetStyle 是保护成员，需子类开启双缓冲）
            private sealed class TipPanel : Panel
            {
                public Action<Graphics> Draw;
                public TipPanel()
                {
                    SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint
                        | ControlStyles.OptimizedDoubleBuffer, true);
                }
                protected override void OnPaint(PaintEventArgs e)
                {
                    if (Draw != null) Draw(e.Graphics); else base.OnPaint(e);
                }
            }
            public double Ratio
            {
                get { return _ratio; }
                set { _ratio = value < 0 ? 0 : (value > 1 ? 1 : value); Invalidate(); }
            }
            public event Action<double> Seek;
            // AB 循环区间标记（比例 0-1；只进度条设置，音量条不设置）
            private double? _abA, _abB;
            public void SetAbRange(double? a, double? b) { _abA = a; _abB = b; Invalidate(); }

            public SeekBar()
            {
                SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint
                    | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
                BackColor = MBg;
                Cursor = Cursors.Hand;
                // 悬停进度条：跟随鼠标在条上方显示对应进度时间
                MouseMove += (s, e) =>
                {
                    float r = (float)Math.Max(0, Math.Min(1, (e.X - 4.0) / Math.Max(1, Width - 8)));
                    if (Math.Abs(r - _hoverRatio) > 0.001f) { _hoverRatio = r; ShowTip(); }
                };
                MouseLeave += (s, e) => { _hoverRatio = -1f; HideTip(); };
                VisibleChanged += (s, e) => { if (!Visible) { _hoverRatio = -1f; HideTip(); } };
                HandleDestroyed += (s, e) =>
                {
                    if (_tip != null) { try { _tip.Dispose(); } catch { } _tip = null; }
                };
            }

            private static string FmtT(double sec)
            {
                int t = (int)Math.Round(sec);
                int hh = t / 3600, mm = (t % 3600) / 60, ss = t % 60;
                return hh > 0 ? string.Format("{0}:{1:00}:{2:00}", hh, mm, ss)
                              : string.Format("{0}:{1:00}", mm, ss);
            }

            // 悬浮气泡：显示在进度条上方 6px，水平跟随悬停点，夹在窗体范围内
            private void ShowTip()
            {
                var form = FindForm();
                if (form == null || DurationSec <= 0 || _hoverRatio < 0) { HideTip(); return; }
                string txt = FmtT(DurationSec * _hoverRatio);
                if (_tip == null || _tip.IsDisposed)
                {
                    var tp = new TipPanel();
                    tp.Draw = DrawTip;
                    _tip = tp;
                    _tip.Visible = false;
                    form.Controls.Add(_tip);
                }
                _tip.BringToFront();
                if (_tipText != txt)
                {
                    _tipText = txt;
                    using (var f = new Font(Config.FontName, 8f))
                    {
                        var ts = TextRenderer.MeasureText(txt, f);
                        _tip.Size = new Size(ts.Width + 12, ts.Height + 5);
                    }
                }
                var sp = PointToScreen(new Point((int)Math.Round(4 + (Width - 8) * _hoverRatio), 0));
                var fp = form.PointToClient(sp);
                int tx = fp.X - _tip.Width / 2;
                if (tx < 2) tx = 2;
                if (tx + _tip.Width > form.ClientSize.Width - 2) tx = form.ClientSize.Width - _tip.Width - 2;
                _tip.Location = new Point(tx, Math.Max(2, fp.Y - _tip.Height - 6));
                _tip.Visible = true;
                _tip.Invalidate();
            }

            private void HideTip()
            {
                if (_tip != null && !_tip.IsDisposed && _tip.Visible) _tip.Visible = false;
            }

            private void DrawTip(Graphics g)
            {
                if (_tipText == null) return;
                int w = _tip.Width, h = _tip.Height;
                using (var b = new SolidBrush(MBg)) g.FillRectangle(b, 0, 0, w, h);
                using (var p = new Pen(MBd)) g.DrawRectangle(p, 0, 0, w - 1, h - 1);
                using (var f = new Font(Config.FontName, 8f))
                    using (var br = new SolidBrush(MFg))
                        TextPaint.DrawCentered(g, _tipText, f, br, new RectangleF(0, 1, w, h));
            }

            private double XToSec(int x)
            {
                if (Width <= 8 || DurationSec <= 0) return 0;
                double r = Math.Max(0.0, Math.Min(1.0, (x - 4.0) / (Width - 8)));
                return r * DurationSec;
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                var g = e.Graphics;
                g.Clear(BackColor);
                const int trackH = 6;
                int y = (Height - trackH) / 2;
                // 轨道用淡色，已播放/音量段用配色方案的边框色（进度与音量共用本控件）
                using (var b = new SolidBrush(MFaint))
                    g.FillRectangle(b, 4, y, Width - 8, trackH);
                int fw = (int)((Width - 8) * _ratio);
                if (fw > 0)
                    using (var b = new SolidBrush(MMu))
                        g.FillRectangle(b, 4, y, fw, trackH);
                // AB 循环区间：A..B 淡色带 + 两端竖线标记
                if (_abA.HasValue || _abB.HasValue)
                {
                    int trackW = Math.Max(1, Width - 8);
                    int ax = 4 + (int)Math.Round(trackW * Math.Max(0.0, Math.Min(1.0, _abA ?? 0.0)));
                    int bx = 4 + (int)Math.Round(trackW * Math.Max(0.0, Math.Min(1.0, _abB ?? 1.0)));
                    if (_abB.HasValue && bx > ax)
                        using (var b = new SolidBrush(Color.FromArgb(80, MAb)))
                            g.FillRectangle(b, ax, y - 1, bx - ax, trackH + 2);
                    using (var p = new Pen(MAb, 2f))
                    {
                        if (_abA.HasValue) g.DrawLine(p, ax, 1, ax, Height - 2);
                        if (_abB.HasValue) g.DrawLine(p, bx, 1, bx, Height - 2);
                    }
                }
            }

            protected override void OnMouseDown(MouseEventArgs e)
            {
                base.OnMouseDown(e);
                if (e.Button != MouseButtons.Left || Width <= 8) return;
                if (Seek == null) return;
                // 进度条按秒换算比例；音量条 DurationSec=0 时退回像素比例
                double ratio = DurationSec > 0
                    ? XToSec(e.X) / DurationSec
                    : (double)(e.X - 4) / (Width - 8);
                Seek(Math.Max(0.0, Math.Min(1.0, ratio)));
            }
        }
    }

    // 播放会话：把 WPF MediaElement 的加载/播放/进度抽出来，视频控制条与音频操作栏共用。
    // 音频窗口不显示画面，但 ElementHost 仍需挂在可见控件树里（取 1×1），否则 WPF 可能停掉播放。
    internal sealed class MediaSession : IMediaSession
    {
        private readonly ElementHost _host;
        private readonly MediaElement _me;
        private readonly System.Threading.SynchronizationContext _ctx;
        private bool _loaded;
        private bool _playing;
        private bool _failed;
        private bool _closed;
        private System.Windows.Forms.Timer _loadTimer;
        private TimeSpan _total;
        private double? _estimateMs;

        public string Path { get; private set; }
        public bool IsVideo { get; private set; }

        public event Action Opened;
        public event Action Failed;
        public event Action Ended;
        public event Action<double?> EstimateReady;

        public MediaSession(string path, bool isVideo, bool autoPlay = true)
        {
            Path = path;
            IsVideo = isVideo;
            MediaPreview.EnsureWpf();
            _ctx = System.Threading.SynchronizationContext.Current;
            // BackColorTransparent 必须关：它逼 WPF 空域走透明合成，视频帧合成路径变重（播放掉帧）。
            // 视频区被画面+黑边铺满、音频宿主只有 1×1，都不需要透出 WinForms 底色
            _host = new ElementHost { BackColorTransparent = false };
            _me = new MediaElement
            {
                LoadedBehavior = MediaState.Manual,
                UnloadedBehavior = MediaState.Close,
                // 音频关 scrub：MP3 无索引，MF 打开时全文件扫描求时长，scrub 会再拖慢；音频 seek 无需帧精确
                ScrubbingEnabled = isVideo,
                Stretch = WpfStretch.Uniform
            };
            _host.Child = _me;
            if (isVideo) BindVidDrag();   // 画面拖动平移（放大后）
            // 视频默认静音（Config.PreviewMuted，办公室友好）：控制条喇叭键恢复出声
            if (isVideo && Config.PreviewMuted) { try { _me.IsMuted = true; } catch { } }
            _me.MediaOpened += delegate
            {
                // 幽灵播放防护：DASH 容器等慢打开文件，用户可能已移开（Close 已调）——
                // MF 完成异步打开后会兑现构造时排队的 Play()，旧歌在离开数秒后突然响起。
                // 打开完成时若已关闭：立即停播并掐灭，不再通知任何事件
                if (_closed)
                {
                    Program.DebugLog("[audio] media-opened after close (ghost killed) " + MediaPreview.TruncPath(Path));
                    try { _me.Stop(); } catch { }
                    try { _me.Close(); } catch { }
                    return;
                }
                _loaded = true;
                if (_me.NaturalDuration.HasTimeSpan) _total = _me.NaturalDuration.TimeSpan;
                Program.DebugLog("[audio] media-opened (sound starts) " + MediaPreview.TruncPath(Path));
                var a = Opened; if (a != null) { try { a(); } catch { } }
            };
            _me.MediaFailed += delegate(object s, ExceptionRoutedEventArgs e)
            {
                _failed = true;
                _playing = false;
                var a = Failed; if (a != null) { try { a(); } catch { } }
            };
            _me.MediaEnded += delegate
            {
                _playing = false;
                // 视频停在结尾（由 VideoEndAction 决定暂停/循环/切文件）；音频复位到开头
                if (!IsVideo) { try { _me.Position = TimeSpan.Zero; } catch { } }
                var a = Ended; if (a != null) { try { a(); } catch { } }
            };
            // 打开超时：DASH 容器等“假 MP3”会让 Media Foundation 长时间打不开（甚至不回调），
            // 6 秒无 Opened/Failed 判定失败，UI 显示失败而不是永远“加载中”
            _loadTimer = new System.Windows.Forms.Timer { Interval = 6000 };
            _loadTimer.Tick += delegate
            {
                _loadTimer.Stop(); _loadTimer.Dispose(); _loadTimer = null;
                if (_loaded || _failed || _closed) return;
                _failed = true;
                _playing = false;
                Program.DebugLog("[audio] open-timeout " + MediaPreview.TruncPath(path));
                var fa = Failed; if (fa != null) { try { fa(); } catch { } }
            };
            _loadTimer.Start();
            _me.Source = new Uri(path, UriKind.Absolute);
            // autoPlay=false = 预取模式：仅让 Media Foundation 提前打开文件（无索引 MP3 的
            // 全文件扫描在悬停到达前完成），不起播；悬停到该文件时 Play() 立即出声
            if (autoPlay)
            {
                _me.Play();
                _playing = true;
                Program.DebugLog("[audio] play " + MediaPreview.TruncPath(path));
            }
            // 后台快速估算时长：大 MP3 无索引时 MF 求时长较慢，先给个可读的近似值
            System.Threading.Tasks.Task.Run(delegate
            {
                double? est = MediaPreview.EstimateDurationMs(path);
                _estimateMs = est;
                if (_ctx != null) _ctx.Post(delegate
                {
                    var a = EstimateReady; if (a != null) { try { a(est); } catch { } }
                }, null);
            });
        }

        public WinControl HostView { get { return _host; } }
        public System.Windows.Controls.MediaElement WpfMedia { get { return _me; } }
        public bool IsLoaded { get { return _loaded; } }
        public bool IsPlaying { get { return _playing && !_failed; } }
        public bool HasFailed { get { return _failed; } }
        public TimeSpan Duration { get { return _total; } }
        public double? EstimatedMs { get { return _estimateMs; } }
        public int NaturalWidth { get { try { return _me.NaturalVideoWidth; } catch { return 0; } } }
        public int NaturalHeight { get { try { return _me.NaturalVideoHeight; } catch { return 0; } } }

        public TimeSpan Position
        {
            get { try { return _me.Position; } catch { return TimeSpan.Zero; } }
        }

        // 倍速：WPF MediaElement 直接支持（1.0 = 正常）
        public double SpeedRatio
        {
            get { try { return _me.SpeedRatio; } catch { return 1.0; } }
            set { try { _me.SpeedRatio = value; } catch { } }
        }

        // 音量（0-1）：音量条记忆用（Config.PreviewVolume 0-100）
        public double Volume
        {
            get { try { return _me.Volume; } catch { return 1.0; } }
            set { try { _me.Volume = Math.Max(0.0, Math.Min(1.0, value)); } catch { } }
        }

        // ===== 视频画面缩放/平移（滚轮在画面上=以光标为锚点缩放；放大后左键拖动平移）=====
        // 全部用 dip 坐标（WPF 元素空间）；滚轮进来的屏幕像素坐标在入口换算。
        // 拖动平移的增量统一从屏幕光标位置经宿主换算——不能用 e.GetPosition(_me)：
        // 它会被 RenderTransform 反变换，放大越多每步位移越小，表现成"不跟手"
        private double _vz = 1.0;
        private double _vpx, _vpy;               // 平移量：显示矩形中心相对 letterbox 中心的偏移（dip）
        private System.Drawing.PointF? _vidDragStart;
        private bool _vidDragged;
        internal MediaPreview.SeekBar VolumeBar { get; set; } // 控制条上的音量 SeekBar（滚轮调音量用，MediaPlayer 注入）

        internal bool VidZoomed { get { return _vz > 1.001; } }
        internal bool VidDragged { get { return _vidDragged; } }
        internal void VidEndDrag() { _vidDragged = false; }

        // 画面在宿主内的适配矩形（zoom=1 时 Stretch=Uniform 的 letterbox 位置，dip）
        private System.Drawing.RectangleF VidFitRect()
        {
            try
            {
                double w = _me.ActualWidth, h = _me.ActualHeight;
                int nw = NaturalWidth, nh = NaturalHeight;
                if (w < 1 || h < 1 || nw <= 0 || nh <= 0) return System.Drawing.RectangleF.Empty;
                double sc = Math.Min(w / nw, h / nh);
                float fw = (float)(nw * sc), fh = (float)(nh * sc);
                return new System.Drawing.RectangleF((float)((w - fw) / 2), (float)((h - fh) / 2), fw, fh);
            }
            catch { return System.Drawing.RectangleF.Empty; }
        }

        private System.Drawing.RectangleF VidDispRect()
        {
            var fit = VidFitRect();
            if (fit.Width <= 0) return fit;
            double w = fit.Width * _vz, h = fit.Height * _vz;
            double cx = fit.Left + fit.Width / 2 + _vpx, cy = fit.Top + fit.Height / 2 + _vpy;
            return new System.Drawing.RectangleF((float)(cx - w / 2), (float)(cy - h / 2), (float)w, (float)h);
        }

        // 屏幕像素坐标 → 宿主内 dip 坐标（ElementHost 可能带 DPI 缩放，按尺寸比例换算）
        internal System.Drawing.PointF VidHostPoint(int sx, int sy)
        {
            try
            {
                var p = _host.PointToClient(new System.Drawing.Point(sx, sy));
                double w = _host.ClientSize.Width, h = _host.ClientSize.Height;
                double mw = _me.ActualWidth, mh = _me.ActualHeight;
                if (w < 1 || h < 1 || mw < 1 || mh < 1) return new System.Drawing.PointF(p.X, p.Y);
                return new System.Drawing.PointF((float)(p.X * mw / w), (float)(p.Y * mh / h));
            }
            catch { return new System.Drawing.PointF(-1, -1); }
        }

        // 光标（屏幕坐标）是否落在当前显示的画面上
        internal bool VidContains(int sx, int sy)
        {
            var disp = VidDispRect();
            if (disp.Width <= 0) return false;
            var mp = VidHostPoint(sx, sy);
            return disp.Contains(mp.X, mp.Y);
        }

        internal void VidZoomAt(int sx, int sy, int delta)
        {
            var fit = VidFitRect();
            if (fit.Width <= 0) return;
            var mp = VidHostPoint(sx, sy);
            var disp = VidDispRect();
            double ix = (mp.X - disp.Left) / _vz, iy = (mp.Y - disp.Top) / _vz;
            double z = Math.Max(1.0, Math.Min(8.0, _vz * (delta > 0 ? 1.25 : 0.8)));
            double w2 = fit.Width * z, h2 = fit.Height * z;
            double left2 = mp.X - ix * z, top2 = mp.Y - iy * z;
            _vpx = left2 + w2 / 2 - (fit.Left + fit.Width / 2);
            _vpy = top2 + h2 / 2 - (fit.Top + fit.Height / 2);
            _vz = z;
            VidClampPan(fit);
            if (_vz <= 1.001) { VidReset(); return; }
            VidApply();
        }

        // 显示矩形（≥ fit）允许平移的边界：画面边缘最多缩到 letterbox 边缘
        private void VidClampPan(System.Drawing.RectangleF fit)
        {
            var disp = VidDispRect();
            double loX = fit.Left - (disp.Width - fit.Width), hiX = fit.Left;
            double loY = fit.Top - (disp.Height - fit.Height), hiY = fit.Top;
            double nl = Math.Max(loX, Math.Min(hiX, disp.Left));
            double nt = Math.Max(loY, Math.Min(hiY, disp.Top));
            _vpx += nl - disp.Left;
            _vpy += nt - disp.Top;
        }

        internal void VidPan(double ddx, double ddy)
        {
            var fit = VidFitRect();
            if (fit.Width <= 0 || !VidZoomed) return;
            _vpx += ddx; _vpy += ddy;
            VidClampPan(fit);
            VidApply();
        }

        internal void VidReset()
        {
            _vz = 1; _vpx = 0; _vpy = 0;
            try { _me.RenderTransform = null; _me.Cursor = null; } catch { }
        }

        // 缩放/平移落到 MediaElement：p → z*p + t（相对元素左上角），t 由"letterbox 矩形映射到显示矩形"推出
        private void VidApply()
        {
            try
            {
                var fit = VidFitRect();
                if (fit.Width <= 0) return;
                var tg = new System.Windows.Media.TransformGroup();
                tg.Children.Add(new System.Windows.Media.ScaleTransform(_vz, _vz));
                tg.Children.Add(new System.Windows.Media.TranslateTransform(
                    _vpx + (fit.Left + fit.Width / 2) * (1 - _vz),
                    _vpy + (fit.Top + fit.Height / 2) * (1 - _vz)));
                _me.RenderTransform = tg;
                _me.Cursor = System.Windows.Input.Cursors.SizeAll;
            }
            catch { }
        }

        // 画面拖动平移（仅放大后）；拖过的点击不触发播放/暂停（MediaPlayer 的 Up 处理器会问 VidDragged）。
        // 增量从屏幕光标经 VidHostPoint 换算成 dip，与 RenderTransform 无关，保证 1:1 跟手
        private void BindVidDrag()
        {
            _me.MouseLeftButtonDown += delegate(object s, System.Windows.Input.MouseButtonEventArgs e)
            {
                _vidDragged = false;
                if (_vz <= 1.001) return;
                _vidDragStart = VidHostPoint(System.Windows.Forms.Cursor.Position.X, System.Windows.Forms.Cursor.Position.Y);
                try { _me.CaptureMouse(); } catch { }
                e.Handled = true;
            };
            _me.MouseMove += delegate(object s, System.Windows.Input.MouseEventArgs e)
            {
                if (_vidDragStart == null) return;
                var hp = VidHostPoint(System.Windows.Forms.Cursor.Position.X, System.Windows.Forms.Cursor.Position.Y);
                double dx = hp.X - _vidDragStart.Value.X, dy = hp.Y - _vidDragStart.Value.Y;
                if (!_vidDragged && Math.Abs(dx) + Math.Abs(dy) < 3) return;
                _vidDragged = true;
                _vidDragStart = hp;
                VidPan(dx, dy);
                e.Handled = true;
            };
            _me.MouseLeftButtonUp += delegate(object s, System.Windows.Input.MouseButtonEventArgs e)
            {
                if (_vidDragStart == null) return;
                _vidDragStart = null;
                try { _me.ReleaseMouseCapture(); } catch { }
                e.Handled = true;
            };
        }

        public void Play()
        {
            if (_failed) return;
            try
            {
                // 播完后再次播放：从头开始（停在末尾直接 Play 可能立刻再次触发 MediaEnded）
                if (_total > TimeSpan.Zero && _me.Position >= _total - TimeSpan.FromMilliseconds(150))
                    _me.Position = TimeSpan.Zero;
                _me.Play(); _playing = true;
            }
            catch { }
        }

        public void Pause()
        {
            try { _me.Pause(); } catch { }
            _playing = false;
        }

        public void Toggle()
        {
            if (_playing) Pause(); else Play();
        }

        public void SeekRatio(double ratio)
        {
            if (_total <= TimeSpan.Zero) return;
            if (ratio < 0) ratio = 0;
            if (ratio > 1) ratio = 1;
            try { _me.Position = TimeSpan.FromTicks((long)(_total.Ticks * ratio)); } catch { }
        }

        public void Reload(string path)
        {
            Path = path;
            _loaded = false;
            _failed = false;
            _total = TimeSpan.Zero;
            try
            {
                _me.Source = new Uri(path, UriKind.Absolute);
                _me.Play();
                _playing = true;
            }
            catch { _playing = false; }
        }

        public void Close()
        {
            Program.DebugLog("[audio] stop+close " + MediaPreview.TruncPath(Path));
            _playing = false;
            _closed = true;
            if (_loadTimer != null) { try { _loadTimer.Stop(); _loadTimer.Dispose(); } catch { } _loadTimer = null; }
            // 三连停：Volume=0 是即时属性（不走 MF 命令队列，绝对瞬间静音）→ Stop 即时停止
            // 播放 → Close 异步拆除会话。只调 Close 时 Media Foundation 的会话关闭是异步的，
            // 音频会继续渲染数秒才真正停止（切换/关闭拖好几秒的根因）
            try { _me.Volume = 0; } catch { }
            try { _me.Stop(); } catch { }
            try { _me.Close(); } catch { }
        }
    }

    // WASAPI 环回采集 + 手写 FFT：零外部依赖的系统混音频谱。采集不可用时 UI 走包络降级
    internal sealed class AudioMeter : IDisposable
    {
        private const int FftSize = 1024;
        internal const int BandCount = 44;   // V4 原型：44 根频谱竖条

        private readonly object _lock = new object();
        private readonly float[] _bands = new float[BandCount];
        private readonly float[] _ring = new float[FftSize];
        private readonly float[] _re = new float[FftSize];
        private readonly float[] _im = new float[FftSize];
        private float[] _bufF;
        private short[] _bufS;
        private int[] _bufI;
        private int _ringPos;
        private volatile bool _running;
        private volatile bool _failed;
        private System.Threading.Thread _thread;
        private double _sqSum;   // 一个发布周期内的单声道能量累计（Rms 用）
        private int _sqN;
        private float _rms;

        internal bool Failed { get { return _failed; } }

        // 最近一个发布窗口（~33ms）的实测响度，波形图按进度写入包络桶
        internal float Rms { get { return _rms; } }

        internal float[] Levels
        {
            get
            {
                lock (_lock)
                {
                    var copy = new float[BandCount];
                    Array.Copy(_bands, copy, BandCount);
                    return copy;
                }
            }
        }

        // 失败过就不再重启：环回失败通常是持久原因（无默认设备/独占模式），反复重启只会刷日志
        internal void Start()
        {
            if (_failed || _running || _thread != null) return;
            _running = true;
            _thread = new System.Threading.Thread(Loop) { IsBackground = true, Name = "AudioMeter" };
            _thread.SetApartmentState(System.Threading.ApartmentState.MTA);
            _thread.Start();
        }

        // 暂停时停采：线程退出并释放 COM，恢复播放后 Start 重新采集
        internal void Stop()
        {
            _running = false;
            try { if (_thread != null) _thread.Join(300); } catch { }
            _thread = null;
        }

        public void Dispose()
        {
            Stop();
        }

        // ===== COM 互操作 =====
        [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
        private class MMDeviceEnumeratorComObject { }

        [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMMDeviceEnumerator
        {
            void EnumAudioEndpoints(int dataFlow, int stateMask, out IntPtr devices);
            void GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice device);
            void GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IMMDevice device);
            void RegisterEndpointNotificationCallback(IntPtr client);
            void UnregisterEndpointNotificationCallback(IntPtr client);
        }

        [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMMDevice
        {
            void Activate(ref Guid iid, int clsCtx, IntPtr activationParams,
                [MarshalAs(UnmanagedType.IUnknown)] out object iface);
            void OpenPropertyStore(int stgmAccess, out IntPtr store);
            void GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
            void GetState(out int state);
        }

        [ComImport, Guid("1CB9AD4C-DBFA-4C32-B178-C2F568A703B2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioClient
        {
            void Initialize(int shareMode, int streamFlags, long bufferDuration, long periodicity, IntPtr format, IntPtr sessionGuid);
            void GetBufferSize(out int frames);
            void GetStreamLatency(out long latency);
            void GetCurrentPadding(out int padding);
            void IsFormatSupported(int shareMode, IntPtr format, out IntPtr closest);
            void GetMixFormat(out IntPtr format);
            void GetDevicePeriod(out long defaultPeriod, out long minPeriod);
            void Start();
            void Stop();
            void Reset();
            void SetEventHandle(IntPtr handle);
            [PreserveSig] int GetService(ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object service);
        }

        [ComImport, Guid("C8ADBD64-E71E-48A0-A4DE-185C395CD317"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioCaptureClient
        {
            [PreserveSig] int GetBuffer(out IntPtr data, out int frames, out int flags, out long devicePosition, out long qpcPosition);
            [PreserveSig] int ReleaseBuffer(int frames);
            [PreserveSig] int GetNextPacketSize(out int frames);
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct WAVEFORMATEX
        {
            public ushort wFormatTag;
            public ushort nChannels;
            public uint nSamplesPerSec;
            public uint nAvgBytesPerSec;
            public ushort nBlockAlign;
            public ushort wBitsPerSample;
            public ushort cbSize;
        }

        private static readonly Guid IID_IAudioClient = new Guid("1CB9AD4C-DBFA-4C32-B178-C2F568A703B2");
        private static readonly Guid IID_IAudioCaptureClient = new Guid("C8ADBD64-E71E-48A0-A4DE-185C395CD317");
        private static readonly Guid KsFloat = new Guid("00000003-0000-0010-8000-00AA00389B71");

        private const int ShareShared = 0;
        private const int FlagLoopback = 0x00020000;
        private const int BufferSilent = 0x2;

        private void Loop()
        {
            IMMDeviceEnumerator en = null;
            IMMDevice dev = null;
            IAudioClient client = null;
            IAudioCaptureClient cap = null;
            IntPtr fmt = IntPtr.Zero;
            try
            {
                en = (IMMDeviceEnumerator)(object)new MMDeviceEnumeratorComObject();
                en.GetDefaultAudioEndpoint(0, 0, out dev);
                object obj;
                var iid = IID_IAudioClient;
                dev.Activate(ref iid, 23, IntPtr.Zero, out obj);
                client = (IAudioClient)obj;
                client.GetMixFormat(out fmt);
                var wf = (WAVEFORMATEX)Marshal.PtrToStructure(fmt, typeof(WAVEFORMATEX));
                bool isFloat = wf.wFormatTag == 3;
                if (wf.wFormatTag == 0xFFFE)
                {
                    var sub = (Guid)Marshal.PtrToStructure(new IntPtr(fmt.ToInt64() + 24), typeof(Guid));
                    isFloat = sub == KsFloat;
                }
                int channels = wf.nChannels < 1 ? 1 : wf.nChannels;
                int bits = wf.wBitsPerSample;
                uint rate = wf.nSamplesPerSec;
                // 共享模式 + 环回：bufferDuration/periodicity 传 0 由音频引擎决定
                client.Initialize(ShareShared, FlagLoopback, 0, 0, fmt, IntPtr.Zero);
                object capObj;
                var ciid = IID_IAudioCaptureClient;
                client.GetService(ref ciid, out capObj);
                cap = (IAudioCaptureClient)capObj;
                client.Start();
                Program.DebugLog("[meter] loopback " + rate + "Hz " + channels + "ch " + bits + "bit float=" + isFloat);

                int lastPublish = Environment.TickCount;
                while (_running)
                {
                    int packet;
                    if (cap.GetNextPacketSize(out packet) != 0 || packet <= 0)
                    {
                        System.Threading.Thread.Sleep(10);
                        continue;
                    }
                    while (packet > 0 && _running)
                    {
                        IntPtr data;
                        int frames, flags;
                        long devPos, qpc;
                        if (cap.GetBuffer(out data, out frames, out flags, out devPos, out qpc) != 0) break;
                        if (frames > 0) Feed(data, frames, channels, bits, isFloat, (flags & BufferSilent) != 0);
                        cap.ReleaseBuffer(frames);
                        if (cap.GetNextPacketSize(out packet) != 0) break;
                    }
                    int now = Environment.TickCount;
                    if (now - lastPublish >= 33)
                    {
                        lastPublish = now;
                        PublishBands(rate);
                    }
                }
            }
            catch (Exception ex)
            {
                _failed = true;
                Program.DebugLog("[meter] unavailable: " + ex.Message);
            }
            finally
            {
                try { if (client != null) client.Stop(); } catch { }
                try { if (fmt != IntPtr.Zero) Marshal.FreeCoTaskMem(fmt); } catch { }
                try { if (cap != null) Marshal.ReleaseComObject(cap); } catch { }
                try { if (client != null) Marshal.ReleaseComObject(client); } catch { }
                try { if (dev != null) Marshal.ReleaseComObject(dev); } catch { }
                try { if (en != null) Marshal.ReleaseComObject(en); } catch { }
            }
        }

        private void Feed(IntPtr data, int frames, int ch, int bits, bool isFloat, bool silent)
        {
            int n = frames * ch;
            if (silent || data == IntPtr.Zero)
            {
                for (int i = 0; i < frames; i++) Push(0f);
                return;
            }
            if (isFloat && bits == 32)
            {
                if (_bufF == null || _bufF.Length < n) _bufF = new float[n];
                Marshal.Copy(data, _bufF, 0, n);
                for (int i = 0; i < frames; i++)
                {
                    float s = 0f;
                    for (int c = 0; c < ch; c++) s += _bufF[i * ch + c];
                    Push(s / ch);
                }
            }
            else if (bits == 16)
            {
                if (_bufS == null || _bufS.Length < n) _bufS = new short[n];
                Marshal.Copy(data, _bufS, 0, n);
                for (int i = 0; i < frames; i++)
                {
                    float s = 0f;
                    for (int c = 0; c < ch; c++) s += _bufS[i * ch + c] / 32768f;
                    Push(s / ch);
                }
            }
            else if (bits == 32)
            {
                if (_bufI == null || _bufI.Length < n) _bufI = new int[n];
                Marshal.Copy(data, _bufI, 0, n);
                for (int i = 0; i < frames; i++)
                {
                    float s = 0f;
                    for (int c = 0; c < ch; c++) s += _bufI[i * ch + c] / 2147483648f;
                    Push(s / ch);
                }
            }
        }

        private void Push(float v)
        {
            _ring[_ringPos] = v;
            _ringPos = (_ringPos + 1) % FftSize;
            _sqSum += (double)v * v;
            _sqN++;
        }

        private void PublishBands(uint rate)
        {
            // RMS 滚动发布：无数据（静音/暂停）时按 0.6 衰减归零
            if (_sqN > 0) _rms = (float)Math.Sqrt(_sqSum / _sqN);
            else _rms *= 0.6f;
            _sqSum = 0;
            _sqN = 0;
            if (rate < 8000) return;
            // Hann 窗 + 循环缓冲顺序化
            int p = _ringPos;
            for (int i = 0; i < FftSize; i++)
            {
                float w = 0.5f - 0.5f * (float)Math.Cos(2 * Math.PI * i / (FftSize - 1));
                _re[i] = _ring[p] * w;
                _im[i] = 0f;
                p = (p + 1) % FftSize;
            }
            Fft(_re, _im, FftSize);
            double fLo = 55.0, fHi = Math.Min(16000.0, rate / 2.0);
            float half = FftSize / 2f;
            for (int b = 0; b < BandCount; b++)
            {
                double f0 = fLo * Math.Pow(fHi / fLo, (double)b / BandCount);
                double f1 = fLo * Math.Pow(fHi / fLo, (double)(b + 1) / BandCount);
                int k0 = (int)(f0 * FftSize / rate);
                int k1 = (int)(f1 * FftSize / rate);
                if (k0 < 1) k0 = 1;
                if (k1 <= k0) k1 = k0 + 1;
                if (k1 > FftSize / 2) k1 = FftSize / 2;
                float mag = 0f;
                for (int k = k0; k < k1; k++)
                {
                    float rr = _re[k], ii = _im[k];
                    float m = (float)Math.Sqrt(rr * rr + ii * ii) / half;
                    if (m > mag) mag = m;
                }
                float db = 20f * (float)Math.Log10(mag + 1e-6f);
                float v = (db + 62f) / 56f;   // -62dB..-6dB → 0..1
                if (v < 0f) v = 0f;
                if (v > 1f) v = 1f;
                v = (float)Math.Sqrt(v);
                lock (_lock) _bands[b] = Math.Max(v, _bands[b] * 0.78f);
            }
        }

        // 迭代基-2 FFT（原地）
        private static void Fft(float[] re, float[] im, int n)
        {
            int j = 0;
            for (int i = 1; i < n; i++)
            {
                int bit = n >> 1;
                for (; (j & bit) != 0; bit >>= 1) j ^= bit;
                j ^= bit;
                if (i < j)
                {
                    float tr = re[i]; re[i] = re[j]; re[j] = tr;
                    float ti = im[i]; im[i] = im[j]; im[j] = ti;
                }
            }
            for (int len = 2; len <= n; len <<= 1)
            {
                double ang = -2 * Math.PI / len;
                float wr = (float)Math.Cos(ang), wi = (float)Math.Sin(ang);
                int halfLen = len >> 1;
                for (int i = 0; i < n; i += len)
                {
                    float cr = 1f, ci = 0f;
                    for (int k = 0; k < halfLen; k++)
                    {
                        float ur = re[i + k], ui = im[i + k];
                        float vr = re[i + k + halfLen] * cr - im[i + k + halfLen] * ci;
                        float vi = re[i + k + halfLen] * ci + im[i + k + halfLen] * cr;
                        re[i + k] = ur + vr; im[i + k] = ui + vi;
                        re[i + k + halfLen] = ur - vr; im[i + k + halfLen] = ui - vi;
                        float ncr = cr * wr - ci * wi;
                        ci = cr * wi + ci * wr;
                        cr = ncr;
                    }
                }
            }
        }
    }

    // 频谱条已由波形图（WaveView）取代，此控件移除

    // 波形图/频谱共用的悬停时间提示：鼠标在可视化区域上移动时，上方弹出时间气泡
    internal sealed class VizHoverTip
    {
        private Panel _tip;
        private string _tipText;
        public double DurationSec;

        private sealed class TipPanel : Panel
        {
            public Action<Graphics> Draw;
            public TipPanel()
            {
                SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint
                    | ControlStyles.OptimizedDoubleBuffer, true);
            }
            protected override void OnPaint(PaintEventArgs e)
            {
                if (Draw != null) Draw(e.Graphics); else base.OnPaint(e);
            }
        }

        private static string FmtT(double sec)
        {
            int t = (int)Math.Round(sec);
            int hh = t / 3600, mm = (t % 3600) / 60, ss = t % 60;
            return hh > 0 ? string.Format("{0}:{1:00}:{2:00}", hh, mm, ss)
                          : string.Format("{0}:{1:00}", mm, ss);
        }

        public void Show(Control host, double ratio)
        {
            var form = host.FindForm();
            if (form == null || DurationSec <= 0 || ratio < 0) { Hide(); return; }
            string txt = FmtT(DurationSec * ratio);
            if (_tip == null || _tip.IsDisposed)
            {
                var tp = new TipPanel();
                tp.Draw = DrawTip;
                _tip = tp;
                _tip.Visible = false;
                form.Controls.Add(_tip);
            }
            _tip.BringToFront();
            if (_tipText != txt)
            {
                _tipText = txt;
                using (var f = new Font(Config.FontName, 8f))
                {
                    var ts = TextRenderer.MeasureText(txt, f);
                    _tip.Size = new Size(ts.Width + 12, ts.Height + 5);
                }
            }
            var sp = host.PointToScreen(new Point((int)Math.Round(host.Width * ratio), 0));
            var fp = form.PointToClient(sp);
            int tx = fp.X - _tip.Width / 2;
            if (tx < 2) tx = 2;
            if (tx + _tip.Width > form.ClientSize.Width - 2) tx = form.ClientSize.Width - _tip.Width - 2;
            _tip.Location = new Point(tx, Math.Max(2, fp.Y - _tip.Height - 4));
            _tip.Visible = true;
            _tip.Invalidate();
        }

        public void Hide()
        {
            if (_tip != null && !_tip.IsDisposed && _tip.Visible) _tip.Visible = false;
        }

        public void Dispose()
        {
            if (_tip != null) { try { _tip.Dispose(); } catch { } _tip = null; }
        }

        private void DrawTip(Graphics g)
        {
            if (_tipText == null) return;
            int w = _tip.Width, h = _tip.Height;
            using (var b = new SolidBrush(MediaPreview.MBg)) g.FillRectangle(b, 0, 0, w, h);
            using (var p = new Pen(MediaPreview.MBd)) g.DrawRectangle(p, 0, 0, w - 1, h - 1);
            using (var f = new Font(Config.FontName, 8f))
                using (var br = new SolidBrush(MediaPreview.MFg))
                    TextPaint.DrawCentered(g, _tipText, f, br, new RectangleF(0, 1, w, h));
        }
    }

    // 波形图：外层峰值带（浅）+ 内层 RMS 带（深）中线镜像；已播=强调色、未播=弱化色、位置竖线。
    // 数据来自 WaveDecoder 全量摘要（失败时回退环回渐进包络，峰值=RMS）。
    // 交互：点击/横向拖动 = seek；竖向拖动 >4px = 移动窗口（MoveWindow 交给宿主）
    internal sealed class WaveView : WinControl
    {
        private static readonly float[] Empty = new float[0];
        private float[] _rms = Empty, _peak = Empty;
        private double _pos;
        private bool _down, _scrubbed, _winMoved;
        private Point _downPt;
        private readonly VizHoverTip _hoverTip = new VizHoverTip();
        public event Action<double> Seek;
        public event Action MoveWindow;

        // V5 取色换肤：非空时覆盖 Config 的强调色/弱化色
        internal Color? AccentColor;
        internal Color? DimColor;
        public double DurationSec { set { _hoverTip.DurationSec = value; } }

        internal WaveView()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint
                | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = Config.BG;
            Cursor = Cursors.Hand;
        }

        internal void SetData(float[] rms, float[] peak, double posRatio)
        {
            _rms = rms ?? Empty;
            _peak = peak ?? Empty;
            _pos = posRatio < 0 ? 0 : (posRatio > 1 ? 1 : posRatio);
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(BackColor);
            int mid = Height / 2;
            int half = Math.Max(2, Height / 2 - 1);
            int n = Math.Min(_rms.Length, _peak.Length);
            int pw = (int)Math.Round(Width * _pos);
            Color ac = AccentColor ?? Config.Accent;
            Color dim = DimColor ?? Config.PlaceholderFg;
            using (var pkPlayed = new SolidBrush(Color.FromArgb(110, ac)))
            using (var rmPlayed = new SolidBrush(Color.FromArgb(225, ac)))
            using (var pkRest = new SolidBrush(Color.FromArgb(50, dim)))
            using (var rmRest = new SolidBrush(Color.FromArgb(120, dim)))
            {
                for (int x = 0; x < Width; x++)
                {
                    float pk = 0f, rm = 0f;
                    if (n > 0)
                    {
                        int idx = x * n / Width;
                        if (idx >= n) idx = n - 1;
                        pk = _peak[idx];
                        rm = _rms[idx];
                        if (pk < 0f) pk = 0f; else if (pk > 1f) pk = 1f;
                        if (rm < 0f) rm = 0f; else if (rm > 1f) rm = 1f;
                    }
                    bool played = x < pw;
                    int ph = Math.Max(1, (int)Math.Round(pk * half));
                    int rh = Math.Max(1, (int)Math.Round(rm * half));
                    g.FillRectangle(played ? pkPlayed : pkRest, x, mid - ph, 1, ph * 2);
                    g.FillRectangle(played ? rmPlayed : rmRest, x, mid - rh, 1, rh * 2);
                }
            }
            if (pw > 0 && pw < Width)
                using (var p = new Pen(ac))
                    g.DrawLine(p, pw, 1, pw, Height - 2);
        }

        private void SeekAt(int x)
        {
            if (Width <= 0) return;
            double r = (double)x / Width;
            if (r < 0) r = 0;
            if (r > 1) r = 1;
            var s = Seek;
            if (s != null) s(r);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            _down = true;
            _scrubbed = false;
            _winMoved = false;
            _downPt = e.Location;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (Width > 0)
                _hoverTip.Show(this, (double)e.X / Width);
            if (!_down || _winMoved) return;
            int dx = e.X - _downPt.X;
            int dy = e.Y - _downPt.Y;
            // 任意方向超阈值 → 拖动移动窗口（不 scrub）
            if (Math.Abs(dx) > 3 || Math.Abs(dy) > 3)
            {
                _winMoved = true;
                var m = MoveWindow;
                if (m != null) m();
            }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            _hoverTip.Hide();
        }

        protected override void OnHandleDestroyed(EventArgs e)
        {
            base.OnHandleDestroyed(e);
            _hoverTip.Dispose();
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (_down && !_scrubbed && !_winMoved) SeekAt(e.X);   // 原地点击 = 定点 seek
            _down = false;
        }
    }

    // 频谱条：WaveDecoder 流式 FFT 得到 32 对数频带能量，显示为垂直能量条 + 底部进度条。
    // 交互同 WaveView（点击=seek，任意方向拖动>3px=移动窗口）。
    internal sealed class SpectrumView : WinControl
    {
        private const int Bands = AudioMeter.BandCount;   // 44 根，与采集频段一致
        private static readonly float[] Empty = new float[0];
        private float[] _spec = Empty;
        private readonly float[] _smooth = new float[Bands];   // 动画过渡缓冲
        private bool _hasSmooth;
        private double _pos;
        private bool _down, _winMoved;
        private Point _downPt;
        private readonly VizHoverTip _hoverTip = new VizHoverTip();
        public event Action<double> Seek;
        public event Action MoveWindow;

        // V5 取色换肤
        internal Color? AccentColor;
        internal Color? DimColor;
        public double DurationSec { set { _hoverTip.DurationSec = value; } }

        internal SpectrumView()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint
                | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = Config.BG;
            Cursor = Cursors.Hand;
        }

        internal void SetData(float[] spectrum, double posRatio)
        {
            _spec = spectrum ?? Empty;
            _pos = posRatio < 0 ? 0 : (posRatio > 1 ? 1 : posRatio);
            // V4 动画过渡：H += (tg - H) * 0.25（原型每帧更新，这里由 40ms UI 定时器驱动）
            for (int b = 0; b < Bands; b++)
            {
                float v = b < _spec.Length ? _spec[b] : 0f;
                if (v < 0f) v = 0f; else if (v > 1f) v = 1f;
                if (!_hasSmooth) _smooth[b] = v;
                else _smooth[b] += (v - _smooth[b]) * 0.25f;
            }
            _hasSmooth = true;
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            g.Clear(BackColor);
            int pw = (int)Math.Round(Width * _pos);
            float slot = (float)Width / Bands;
            float barW = Math.Max(1f, slot - Dpi.F(2));   // 原型 gap=2
            Color ac = AccentColor ?? Config.Accent;
            Color dim = DimColor ?? Config.PlaceholderFg;
            for (int b = 0; b < Bands; b++)
            {
                float v = _hasSmooth ? _smooth[b] : 0f;
                // 静态基础高度：静音/未播段也看得到整条频谱带（原型 sin 造形）
                float baseV = 0.18f + 0.14f * (float)Math.Abs(Math.Sin(b * 1.7));
                float shown = Math.Max(v, baseV);
                float bh = Math.Max(Dpi.F(2), (float)Math.Round(shown * (Height - Dpi.F(2))));
                float bx = b * slot + (slot - barW) / 2f;
                float by = (Height - bh) / 2f;   // 原型：y=(h-bh)/2，竖条垂直居中而非贴底
                bool played = bx < pw;
                Color c = played ? Color.FromArgb(235, ac) : Color.FromArgb(150, dim);
                using (var br = new SolidBrush(c))
                    FillRoundBar(g, br, bx, by, barW, bh);
            }
        }

        // 圆角竖条（圆角半径 = 半宽，原型 border-radius）
        private static void FillRoundBar(Graphics g, Brush br, float x, float y, float w, float h)
        {
            float r = Math.Min(w / 2f, h / 2f);
            if (r <= 0.5f) { g.FillRectangle(br, x, y, w, h); return; }
            using (var path = new System.Drawing.Drawing2D.GraphicsPath())
            {
                path.AddArc(x, y, 2 * r, 2 * r, 180, 90);
                path.AddArc(x + w - 2 * r, y, 2 * r, 2 * r, 270, 90);
                path.AddArc(x + w - 2 * r, y + h - 2 * r, 2 * r, 2 * r, 0, 90);
                path.AddArc(x, y + h - 2 * r, 2 * r, 2 * r, 90, 90);
                path.CloseFigure();
                g.FillPath(br, path);
            }
        }

        private void SeekAt(int x)
        {
            if (Width <= 0) return;
            double r = (double)x / Width;
            if (r < 0) r = 0; else if (r > 1) r = 1;
            if (Seek != null) Seek(r);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            _down = true; _winMoved = false;
            _downPt = e.Location;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (Width > 0)
                _hoverTip.Show(this, (double)e.X / Width);
            if (!_down || _winMoved) return;
            int dx = e.X - _downPt.X, dy = e.Y - _downPt.Y;
            if (Math.Abs(dx) > 3 || Math.Abs(dy) > 3)
            {
                _winMoved = true;
                if (MoveWindow != null) MoveWindow();
            }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            _hoverTip.Hide();
        }

        protected override void OnHandleDestroyed(EventArgs e)
        {
            base.OnHandleDestroyed(e);
            _hoverTip.Dispose();
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (_down && !_winMoved) SeekAt(e.X);
            _down = false;
        }
    }

    // 独立进度条：波形图和频谱都关闭时显示，点击 seek
    internal sealed class AudioProgress : WinControl
    {
        private double _pos;
        public event Action<double> Seek;

        // V5 取色换肤
        internal Color? AccentColor;
        internal Color? DimColor;

        internal AudioProgress()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint
                | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = Config.BG;
            Cursor = Cursors.Hand;
        }

        internal void SetPos(double posRatio)
        {
            _pos = posRatio < 0 ? 0 : (posRatio > 1 ? 1 : posRatio);
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(BackColor);
            int pw = (int)Math.Round(Width * _pos);
            int y = (Height - 3) / 2;
            Color ac = AccentColor ?? Config.Accent;
            Color dim = DimColor ?? Config.PlaceholderFg;
            using (var bg = new SolidBrush(Color.FromArgb(60, dim)))
            using (var fg = new SolidBrush(ac))
            {
                g.FillRectangle(bg, 0, y, Width, 3);
                if (pw > 0) g.FillRectangle(fg, 0, y, pw, 3);
            }
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button != MouseButtons.Left || Width <= 0) return;
            double r = (double)e.X / Width;
            if (r < 0) r = 0; else if (r > 1) r = 1;
            if (Seek != null) Seek(r);
        }
    }
}