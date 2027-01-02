using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace HoverExplorer
{
    // 快捷操作绑定：中键点击=单击动作；左键长按=长按动作。
    // 左键按住达到 Config.MidHoldDelayMs 且未明显移动时立即执行长按动作，
    // 随后用消息过滤器吞掉这次手势的 WM_LBUTTONUP/WM_LBUTTONDBLCLK，避免再触发普通点击/双击。
    internal sealed class MiddleHoldBinding
    {
        private const int VK_LBUTTON = 0x01;
        private const int WM_LBUTTONUP = 0x0202;
        private const int WM_LBUTTONDBLCLK = 0x0203;

        private static bool _suppressLeftUp;
        private static int _suppressUntil;
        // 列表行长按进入多选模式时置位：抑制同一次左键按住上"配置的长按动作"重复触发，
        // 下一次左键按下时自动复位
        internal static bool HoldSuppressed;

        private sealed class LeftUpFilter : IMessageFilter
        {
            public bool PreFilterMessage(ref Message m)
            {
                if (!_suppressLeftUp) return false;
                if (Environment.TickCount > _suppressUntil) { _suppressLeftUp = false; return false; }
                if (m.Msg == WM_LBUTTONUP || m.Msg == WM_LBUTTONDBLCLK)
                {
                    _suppressLeftUp = false;
                    return true;
                }
                return false;
            }
        }

        static MiddleHoldBinding()
        {
            Application.AddMessageFilter(new LeftUpFilter());
        }

        // 触发区由轮询检测（没有 Control 事件可挂）：长按命中后同样吞掉随后的左键抬起
        internal static void SuppressNextLeftUp()
        {
            _suppressLeftUp = true;
            _suppressUntil = Environment.TickCount + 1000;
        }

        private readonly Control _target;
        private readonly Func<int> _clickCfg;
        private readonly Func<int> _holdCfg;
        private readonly Func<string> _path;
        private readonly Func<Action> _rename;
        private readonly System.Windows.Forms.Timer _timer = new System.Windows.Forms.Timer();
        private bool _clickArmed, _holdArmed, _holdFired;
        private Point _holdStart;

        internal MiddleHoldBinding(Control target, Func<int> clickCfg, Func<int> holdCfg,
            Func<string> path, Func<Action> rename)
        {
            _target = target;
            _clickCfg = clickCfg;
            _holdCfg = holdCfg;
            _path = path;
            _rename = rename;
            _timer.Tick += TimerTick;
            target.MouseDown += OnDown;
            target.MouseUp += OnUp;
            target.MouseMove += OnMove;
            target.MouseLeave += OnCancel;
        }

        internal static void Attach(Control target, Func<int> clickCfg, Func<int> holdCfg, string path, Action rename)
        {
            new MiddleHoldBinding(target, clickCfg, holdCfg, () => path, () => rename);
        }

        internal static void Attach(Control target, Func<int> clickCfg, Func<int> holdCfg, Func<string> path, Func<Action> rename)
        {
            new MiddleHoldBinding(target, clickCfg, holdCfg, path, rename);
        }

        private void OnDown(object sender, MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Middle)
            {
                _clickArmed = true;
                return;
            }
            if (e.Button != MouseButtons.Left) return;
            // 上次长按后若在别处松开、过滤器没见到 WM_LBUTTONUP，新一次按下时清掉残留抑制
            _suppressLeftUp = false;
            HoldSuppressed = false;
            int act = _holdCfg == null ? 0 : _holdCfg();
            if (act <= 0) return;   // 未配长按：左键行为完全不变
            _holdArmed = true;
            _holdFired = false;
            _holdStart = Cursor.Position;
            _timer.Interval = Math.Max(100, Config.MidHoldDelayMs);
            _timer.Start();
        }

        private void OnMove(object sender, MouseEventArgs e)
        {
            if (!_holdArmed || _holdFired) return;
            // 移动超过 4px 视为拖拽/普通点击，取消长按
            if (Math.Abs(Cursor.Position.X - _holdStart.X) > 4 ||
                Math.Abs(Cursor.Position.Y - _holdStart.Y) > 4)
                CancelHold();
        }

        private void TimerTick(object sender, EventArgs e)
        {
            if (!_holdArmed || _holdFired || HoldSuppressed) { CancelHold(); return; }
            if ((NativeMethods.GetAsyncKeyState(VK_LBUTTON) & 0x8000) == 0)
            {
                CancelHold();
                return;
            }
            int act = _holdCfg == null ? 0 : _holdCfg();
            if (act <= 0) { CancelHold(); return; }
            _timer.Stop();
            _holdArmed = false;
            _holdFired = true;
            SuppressNextLeftUp();
            Run(act);
        }

        private void OnUp(object sender, MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Middle)
            {
                if (!_clickArmed) return;
                _clickArmed = false;
                int act = _clickCfg == null ? 0 : _clickCfg();
                if (act > 0) Run(act);
                return;
            }
            if (e.Button == MouseButtons.Left) CancelHold();
        }

        private void CancelHold()
        {
            _timer.Stop();
            _holdArmed = false;
            _holdFired = false;
        }

        private void OnCancel(object sender, EventArgs e)
        {
            if (_holdArmed) CancelHold();
        }

        private void Run(int act)
        {
            try { Program.RunMiddleAction(act, _path == null ? null : _path(), _rename == null ? null : _rename()); }
            catch { }
        }
    }

    internal static class Program
    {
        public const string Version = "1.2.2";

        private static string _desktopPath;
        private static string _publicDesktopPath;
        private static IntPtr _listview = IntPtr.Zero;
        private static RemoteReader _reader;
        private static readonly List<PopupForm> _panels = new List<PopupForm>();
        private static Mutex _singleInstance;
        internal static List<PopupForm> Panels { get { return _panels; } }
        private static readonly List<PinCardForm> _pinCards = new List<PinCardForm>();
        internal static bool ShellMenuOpen;
        private static List<IHoverSource> _hoverSources;
        internal static string LastHoverPath;   // 场景诊断：最近一次命中的目标
        private static DateTime _lastDlgNullAt; // 对话框未命中日志节流

        // 场景源（一次构建，顺序即优先级）：
        // 桌面 → 文件对话框 → TC → 资源管理器 → Perch/Obsidian
        // 新增场景只需实现 IHoverSource 并在此追加
        private static void EnsureHoverSources()
        {
            if (_hoverSources != null) return;
            _hoverSources = new List<IHoverSource>();
            _hoverSources.Add(new HoverSource("desktop", null, delegate(int x, int y, out Rectangle r, out bool d)
            {
                r = Rectangle.Empty; d = false;
                if (!NativeMethods.PointOnDesktop(x, y)) return null;
                string p = DetectDesktopItem(x, y, out r, out d);
                return p == null ? null : ResolveHiddenExt(p);
            }));
            _hoverSources.Add(new HoverSource("dialog", delegate { return Config.DialogEnabled; },
                delegate(int x, int y, out Rectangle r, out bool d)
                {
                    return DialogSupport.DetectHoverItem(x, y, out r, out d);
                }));
            _hoverSources.Add(new HoverSource("tc", delegate { return Config.TcEnabled; },
                delegate(int x, int y, out Rectangle r, out bool d)
                {
                    string p = TcSupport.DetectHoverItem(x, y, out r, out d);
                    return p == null ? null : ResolveHiddenExt(p);
                }));
            _hoverSources.Add(new HoverSource("explorer", delegate { return Config.ExplorerEnabled; },
                delegate(int x, int y, out Rectangle r, out bool d)
                {
                    string p = ExplorerSupport.DetectHoverItem(x, y, out r, out d);
                    return p == null ? null : ResolveHiddenExt(p);
                }));
            _hoverSources.Add(new HoverSource("arke", delegate { return Config.ArkeEnabled; },
                delegate(int x, int y, out Rectangle r, out bool d)
                {
                    string p = ArkeSupport.DetectHoverItem(x, y, out r, out d);
                    return p == null ? null : ResolveHiddenExt(p);
                }));
            _hoverSources.Add(new HoverSource("rustyfiles", delegate { return Config.RustyFilesEnabled; },
                delegate(int x, int y, out Rectangle r, out bool d)
                {
                    string p = RustyFilesSupport.DetectHoverItem(x, y, out r, out d);
                    return p == null ? null : ResolveHiddenExt(p);
                }));
            _hoverSources.Add(new HoverSource("perch", delegate { return Config.PerchEnabled; },
                delegate(int x, int y, out Rectangle r, out bool d)
                {
                    return PerchSupport.DetectHoverItem(x, y, out r, out d);
                }));
        }

        private static string DetectHoverFromSources(int mx, int my, out Rectangle rect, out bool isDir)
        {
            EnsureHoverSources();
            foreach (var s in _hoverSources)
            {
                if (!s.Enabled) continue;
                string p = s.Detect(mx, my, out rect, out isDir);
                if (p != null)
                {
                    HoverSources.LastSource = s.Id;
                    LastHoverPath = p;
                    return p;
                }
            }
            rect = Rectangle.Empty; isDir = false;
            LastHoverPath = null;
            return null;
        }

        // 刷新正在显示指定目录的所有面板（跨面板移动/复制后同步源和目标列表）
        public static void RefreshPanelsShowing(string dir1, string dir2)
        {
            foreach (var p in _panels)
            {
                if (p.IsDisposed) continue;
                if (p.ShowingPath(dir1) || (dir2 != null && p.ShowingPath(dir2))) p.RefreshPanel();
            }
        }
        // 列表配色/布局等即时应用：刷新所有存活面板（含收藏面板局部换色，不重建行）
        public static void RefreshAllPanels()
        {
            foreach (var p in _panels) if (!p.IsDisposed) p.RefreshPanel();
            if (_entryListForm != null && !_entryListForm.IsDisposed)
                _entryListForm.ApplyPaletteLocal();
        }
        // 是否存在除 opener 之外仍可见的列表面板（打开子列表时上级列表仍开着）
        internal static bool HasOtherVisiblePanel(PopupForm opener)
        {
            for (int i = 0; i < _panels.Count; i++)
            {
                var p = _panels[i];
                if (p != null && p != opener && !p.IsDisposed && p.Visible) return true;
            }
            return false;
        }
        // 背景图片切换：只重绘存活面板的背景（不重建行/滚动位置），同步生效无闪烁
        public static void RefreshBgPanels()
        {
            foreach (var p in _panels)
            {
                if (p == null || p.IsDisposed || !p.IsHandleCreated || !p.Visible) continue;
                NativeMethods.RedrawWindow(p.Handle, IntPtr.Zero, IntPtr.Zero,
                    NativeMethods.RDW_INVALIDATE | NativeMethods.RDW_ERASE |
                    NativeMethods.RDW_ALLCHILDREN | NativeMethods.RDW_UPDATENOW);
            }
        }
        // 文件对话框打开/关闭瞬间主动刷新三类 UI 的对话框态（标题下划线等），无需等鼠标移动触发重绘
        internal static void RefreshDialogSceneUi()
        {
            try
            {
                for (int i = 0; i < _pinCards.Count; i++)
                {
                    var c = _pinCards[i];
                    if (c != null && !c.IsDisposed && c.IsHandleCreated) c.RefreshDialogScene();
                }
                for (int i = 0; i < _panels.Count; i++)
                {
                    var p = _panels[i];
                    if (p == null || p.IsDisposed || !p.IsHandleCreated || !p.Visible) continue;
                    p.ApplyDialogScene();
                    NativeMethods.RedrawWindow(p.Handle, IntPtr.Zero, IntPtr.Zero,
                        NativeMethods.RDW_INVALIDATE | NativeMethods.RDW_ERASE |
                        NativeMethods.RDW_ALLCHILDREN | NativeMethods.RDW_UPDATENOW);
                }
                if (_entryListForm != null && !_entryListForm.IsDisposed)
                    _entryListForm.RefreshDialogScene();
            }
            catch { }
        }

        // 目录改名后同步已打开面板/悬停预览里的路径，避免它们仍指向改名前的旧路径
        public static void RebasePaths(string oldPrefix, string newPrefix)
        {
            if (string.IsNullOrEmpty(oldPrefix) || string.IsNullOrEmpty(newPrefix)) return;
            PopupForm.RebaseFilePreviewPath(oldPrefix, newPrefix);
            foreach (var p in _panels)
            {
                if (p.IsDisposed) continue;
                p.RebasePath(oldPrefix, newPrefix);
            }
        }

        private static string _hoverFolder;
        internal static string _extHoverFile;   // 改名后同步（RenamePath 里按旧路径更新，避免悬停状态错位）
        private static string _lastHoverPath;
        // 中键快捷动作：缓存当前悬停目标与触发区矩形（与托盘中键轮询共用同一定时器）
        private static string _lastTrigPath;
        private static Rectangle _lastTrigRect;
        private static bool _lastTrigIcon;
        // .lnk → 目标目录缓存（null 表示目标不是可用目录）：轮询很密，避免每个 tick 都去
        // 触碰目标目录；指向网络路径时 Directory.Exists 可能阻塞 UI
        private static readonly Dictionary<string, string> _lnkDirCache = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        // 指针静止时的候选目标 + 稳定起点：目标被连续检测到满 HoverDelay 也算真实悬停
        // （缩略图视图下检测会抖，"mouseMoved + 目标稳定"的 tick 可能永不对齐，见上游 issue #4）
        private static string _extCandidate;
        private static DateTime _extCandidateStart = DateTime.MinValue;
        private static string _dirCandidate;
        private static DateTime _dirCandidateStart = DateTime.MinValue;
        // 上一 Tick 的指针位置：用于判断"指针是否真的移动过"
        // （悬停的正确语义是"指针移上来"，光看"坐标下的目标变了"会被切换标签页/列表刷新骗到）
        private static int _lastTickX = int.MinValue, _lastTickY = int.MinValue;
        // 前台窗口正处于输入态（资源管理器重命名/地址栏）时的抑制标记，仅用于日志节流
        private static DateTime _lastEditLog;
        private static DateTime _extNullSince = DateTime.MinValue;
        // 预览窗关闭后复位触发闩锁：同一路径再次悬停可重新预览（Obsidian 等宿主残留目标尤其需要）。
        // 复位后要求"指针真的移动过"才允许再次触发，防止残留目标让刚关闭的预览自动重弹。
        private static bool _extNeedMove;
        internal static void NotifyExtPreviewClosed()
        {
            if (_extHoverFile == null) return;
            _extHoverFile = null;
            _extCandidate = null;
            _extNullSince = DateTime.MinValue;
            _extNeedMove = true;
        }
        private static DateTime _hoverStart;
        private static DateTime _closeStart = DateTime.MinValue;
        private static System.Windows.Forms.Timer _subCloseTimer;
        private static int _subCloseLevel;
        private static System.Windows.Forms.Timer _timer;
        private static System.Windows.Forms.Timer _updateTimer;   // 更新检查：启动延迟首查 + 每 24 小时重查
        private static NotifyIcon _notifyIcon;
        private static IntPtr _trayHicon = IntPtr.Zero;
        private static IntPtr _trayOrigWndProc = IntPtr.Zero;
        private static NativeMethods.WndProc _trayWndProc;
        internal static ContextMenuStrip TrayMenu;
        private static HotkeyWindow _hotkey;
        private static bool _hoverEnabled = true;
        // 设置窗已改为 WPF（HoverExplorer.Wpf.WpfSettingsWindow）；打开状态直接问 WPF 窗口，
        // 旧 WinForms SettingsForm 只在 WPF 加载失败时作为回退新建，不再持有实例。
        private static bool _settingsOpen { get { return HoverExplorer.Wpf.WpfSettingsWindow.IsOpen; } }
        internal static bool _entryArmed = true;   // 收藏·历史触发区域/卡片悬停武装位：点击行打开 Explorer 后解除，鼠标离开后恢复

        // 开机自启：写 HKCU Run 键，无需安装
        private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string RunValueName = "HoverExplorer";
        internal static bool IsAutoStart()
        {
            try
            {
                using (var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(RunKeyPath, false))
                {
                    var v = k == null ? null : k.GetValue(RunValueName) as string;
                    return !string.IsNullOrEmpty(v);
                }
            }
            catch { return false; }
        }
        internal static void SetAutoStart(bool enable)
        {
            try
            {
                using (var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(RunKeyPath, true))
                {
                    if (k == null) return;
                    if (enable) k.SetValue(RunValueName, "\"" + Application.ExecutablePath + "\"");
                    else k.DeleteValue(RunValueName, false);
                }
            }
            catch { }
        }

        public static void Log(string msg) { Trace.WriteLine(msg); }

        private static readonly object _dbgLock = new object();
        private static string _logPath;
        private static readonly List<string> _dbgQueue = new List<string>();
        private static System.Threading.Timer _dbgFlushTimer;
        private static DateTime _lastTickSkipLog = DateTime.MinValue;
        public static void DebugLog(string msg)
        {
            if (!Config.DebugLog) return;
            lock (_dbgLock)
            {
                // 热路径（80ms tick、预览播放期间）每条都同步写文件 = UI 线程每秒十几次
                // 文件 I/O（还要过杀软钩子），视频播放直接被卡出掉帧——攒着每秒刷一次
                if (_dbgFlushTimer == null)
                    _dbgFlushTimer = new System.Threading.Timer(delegate { FlushDbg(); }, null, 1000, 1000);
                _dbgQueue.Add(DateTime.Now.ToString("HH:mm:ss.fff") + " " + msg);   // AppendAllLines 自带换行
                if (_dbgQueue.Count >= 500) FlushDbgLocked();
            }
        }
        private static void FlushDbg()
        {
            lock (_dbgLock) { FlushDbgLocked(); }
        }
        private static void FlushDbgLocked()
        {
            if (_dbgQueue.Count == 0) return;
            try
            {
                File.AppendAllLines(_logPath ?? (_logPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "hover_debug.log")), _dbgQueue);
            }
            catch { }
            _dbgQueue.Clear();
        }


        private static void TruncateLogIfNeeded()
        {
            try
            {
                var path = _logPath ?? (_logPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "hover_debug.log"));
                if (!File.Exists(path)) return;
                if (new FileInfo(path).Length < 2000000) return;
                var lines = File.ReadAllLines(path);
                File.WriteAllLines(path, lines.Skip(Math.Max(0, lines.Length - 500)).ToArray());
            }
            catch { }
        }

        private static void LogBootInfo()
        {
            DebugLog("[boot] === HoverExplorer start ===");
            DebugLog("[boot] os=" + Environment.OSVersion.VersionString);
            try { DebugLog("[boot] wpf-tier=" + (System.Windows.Media.RenderCapability.Tier >> 16) + " (2=硬件加速 0=软件渲染)"); } catch { }
            try { using (var g = Graphics.FromHwnd(IntPtr.Zero)) DebugLog("[boot] dpi=" + g.DpiX); } catch { }
            DebugLog("[boot] theme=" + Config.Theme + " lang=" + Config.Language + " explorer=" + Config.ExplorerEnabled + " preview=" + Config.PreviewFiles + " previewDelay=" + Config.PreviewDelay + " checkInterval=" + Config.CheckInterval + " debugLog=" + Config.DebugLog + " hotkey=" + Config.HotkeyEnabled + "/" + SettingsForm.HotkeyDisplay(Config.HotkeyEnabled, Config.HotkeyModifiers, Config.HotkeyKey));
        }

        private static DateTime _lastHideTooltip;
        private static void HideTooltips()
        {
            if ((DateTime.UtcNow - _lastHideTooltip).TotalMilliseconds < 80) return;
            _lastHideTooltip = DateTime.UtcNow;
            int n = 0;
            var shadowTargets = new System.Collections.Generic.List<IntPtr>();
            NativeMethods.EnumWindows((h, l) =>
            {
                string cls = NativeMethods.GetClassOf(h);
                if (cls == "tooltips_class32" && NativeMethods.IsWindowVisible(h))
                {
                    NativeMethods.SendMsg(h, 0x041E, IntPtr.Zero, IntPtr.Zero); // TTM_POP
                    // 移到屏幕外：移动窗口触发系统立即重绘原覆盖区域，避免 SW_HIDE 残影
                    NativeMethods.SetWindowPos(h, IntPtr.Zero, -32000, -32000, 0, 0, 0x0001 | 0x0004);
                    n++;
                }
                // TC/Delphi/LCL 的悬停提示是独立 HintWindow（TOPMOST），同样会盖住面板/预览。
                // 阴影是独立 SysShadow 窗口（z 序紧邻 HintWindow），只藏本体留阴影 = 残影，两都藏
                else if (cls == "HintWindow" && NativeMethods.IsWindowVisible(h))
                {
                    NativeMethods.ShowWindow(h, 0); // SW_HIDE：LCL 会自己再显示，每次都藏
                    var sn = NativeMethods.GetWindow(h, NativeMethods.GW_HWNDNEXT);
                    if (sn != IntPtr.Zero && NativeMethods.GetClassOf(sn) == "SysShadow" && NativeMethods.IsWindowVisible(sn))
                        shadowTargets.Add(sn);
                    var sp = NativeMethods.GetWindow(h, NativeMethods.GW_HWNDPREV);
                    if (sp != IntPtr.Zero && NativeMethods.GetClassOf(sp) == "SysShadow" && NativeMethods.IsWindowVisible(sp))
                        shadowTargets.Add(sp);
                    n++;
                }
                return true;
            }, IntPtr.Zero);
            foreach (var s in shadowTargets) NativeMethods.ShowWindow(s, 0);
            if (n > 0) DebugLog("[tooltip] hidden " + n + (shadowTargets.Count > 0 ? " +shadows " + shadowTargets.Count : ""));
        }

        [STAThread]
        static void Main(string[] args)
        {
            AppDomain.CurrentDomain.UnhandledException += (s, e) => DebugLog("[FATAL] UnhandledException: " + e.ExceptionObject);
            Application.ThreadException += (s, e) => DebugLog("[FATAL] ThreadException: " + e.Exception + "\n" + (e.Exception != null ? e.Exception.StackTrace : ""));
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);

            Config.Load();


            _singleInstance = new Mutex(false, @"Local\HoverExplorer.SingleInstance");
            bool ownsMutex;
            try { ownsMutex = _singleInstance.WaitOne(TimeSpan.FromSeconds(2)); }
            catch (AbandonedMutexException) { ownsMutex = true; }
            if (!ownsMutex)
            {
                DebugLog("[boot] duplicate instance blocked, exiting");
                MessageBox.Show(I18n.T("already_running"), "HoverExplorer", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            _desktopPath = GetDesktopPath();
            try { _publicDesktopPath = Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory); }
            catch { _publicDesktopPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "System32", "..", "..", "Users", "Public", "Desktop"); }
            TruncateLogIfNeeded();
            LogBootInfo();

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            _notifyIcon = new NotifyIcon
            {
                Icon = LoadTrayIcon(),
                Visible = !Config.HideTrayIcon,
                Text = "HoverExplorer",
            };
            BuildTrayMenu();
            SubclassTrayIcon();
            StartTrayMiddlePoll();
            StartUpdateMonitor();

            _hotkey = new HotkeyWindow();
            _hotkey.HotkeyPressed += () => ToggleHoverEnabled();
            _hotkey.CardHotkeyPressed += () => AddCardFromClipboard();
            _hotkey.EntryHotkeyPressed += () => ShowEntryList(Cursor.Position.X, Cursor.Position.Y, true, EntryListMode.FavoritesOnly);

            PopupForm.OnSortChange = () =>
            {
                foreach (var p in _panels) p.RefreshPanel();
            };

            _timer = new System.Windows.Forms.Timer { Interval = Config.CheckInterval };
            _timer.Tick += (s, e) => Tick();
            _timer.Start();

            foreach (var item in Config.PinnedItems)
            {
                // 文件夹卡片 Kind 也是 file：路径存在性要同时认文件与目录（只查 File.Exists 会丢文件夹卡片）
                if (item.Kind == "file" && !File.Exists(item.Path) && !Directory.Exists(item.Path)) continue;
                var card = new PinCardForm(item);
                card.Tag = item;
                _pinCards.Add(card);
                card.Show();
            }

            Application.ApplicationExit += (s, e) =>
            {
                _timer.Stop();
                if (_updateTimer != null) { _updateTimer.Stop(); _updateTimer.Dispose(); _updateTimer = null; }
                if (_notifyIcon != null) { _notifyIcon.Visible = false; _notifyIcon.Dispose(); }
                if (_trayHicon != IntPtr.Zero) { try { NativeMethods.DestroyIcon(_trayHicon); } catch { } _trayHicon = IntPtr.Zero; }
                if (_hotkey != null) _hotkey.Unregister();
                if (_reader != null) _reader.Dispose();
                if (_entryIndicator != null) { try { _entryIndicator.Dispose(); } catch { } _entryIndicator = null; }
                if (_singleInstance != null) { try { _singleInstance.ReleaseMutex(); _singleInstance.Close(); } catch { } }
            };

            // 卡片上的滚轮：卡片是未激活窗口，WM_MOUSEWHEEL 只会发给前台窗口，
            // 故用全局消息过滤按指针位置命中卡片（与 PreviewForm 的滚轮缩放同一套路）
            Application.AddMessageFilter(new CardWheelFilter());
            // 悬停面板顶部操作栏上的滚轮：在已保存的列表配色方案间切换（同样是非激活窗口，走全局过滤）
            Application.AddMessageFilter(new ListWheelFilter());
            // 收藏面板图标上 Ctrl+滚轮：调整该分组的独立图标大小
            Application.AddMessageFilter(new FavIconWheelFilter());

            // 已设置的触发区域：启动即显示桌面色块指示
            UpdateEntryIndicator();
            UpdatePauseIndicator();

            UiSyncContext = SynchronizationContext.Current;

            // WPF/媒体管线预热：首次悬停视频/音频时 ElementHost+MediaElement（D3D 渲染线程、
            // WPF MIL 管线）初始化实测冻结 UI 线程 ~1.4s，期间全系统鼠标输入与钩子/UIA 全部
            // 停摆，用户感知为"预览窗口出现后鼠标轨迹卡顿"。启动 2.5s 后在屏外建一次最小宿主
            // 渲染一帧即弃，把这笔一次性开销移出悬停路径。
            var wpfWarm = new System.Windows.Forms.Timer { Interval = 2500 };
            wpfWarm.Tick += delegate
            {
                wpfWarm.Stop(); wpfWarm.Dispose();
                try
                {
                    var f = new Form
                    {
                        FormBorderStyle = FormBorderStyle.None,
                        ShowInTaskbar = false,
                        StartPosition = FormStartPosition.Manual,
                        Location = new Point(-2000, -2000),
                        Size = new Size(8, 8),
                    };
                    var host = new System.Windows.Forms.Integration.ElementHost { Dock = DockStyle.Fill };
                    host.Child = new System.Windows.Controls.MediaElement();
                    f.Controls.Add(host);
                    f.Show();
                    f.BeginInvoke((MethodInvoker)delegate { try { f.Close(); } catch { } });
                }
                catch (Exception ex) { DebugLog("[boot] wpf-warmup fail " + ex.Message); }
            };
            wpfWarm.Start();

            Application.Run();
        }

        // 滚轮在某张卡片上 → 只切换这张卡片的配色，并弹出（实时更新的）配色列表
        private class CardWheelFilter : IMessageFilter
        {
            private const int WM_MOUSEWHEEL = 0x20A;
            public bool PreFilterMessage(ref Message m)
            {
                if (m.Msg != WM_MOUSEWHEEL) return false;
                long lp = m.LParam.ToInt64();
                int x = (short)(lp & 0xFFFF);
                int y = (short)((lp >> 16) & 0xFFFF);
                int delta = (short)((m.WParam.ToInt64() >> 16) & 0xFFFF);
                int dir = delta < 0 ? 1 : -1;   // 向下滚 = 下一套，向上 = 上一套

                for (int i = _pinCards.Count - 1; i >= 0; i--)
                {
                    var c = _pinCards[i];
                    if (c == null || c.IsDisposed) continue;
                    if (!c.Bounds.Contains(x, y)) continue;
                    AdjustCardPalette(c, dir, c.Bounds);
                    return true;                // 吃掉消息：卡片上滚动不穿透到下面的窗口
                }
                // 收藏·历史卡片上滚动：同一套配色体系
                if (_entryCardForm != null && !_entryCardForm.IsDisposed && _entryCardForm.Bounds.Contains(x, y))
                {
                    AdjustCardPalette(_entryCardForm, dir, _entryCardForm.Bounds);
                    return true;
                }
                // 列表本身上滚动：继续调刚才那张卡片（指针常会滑到列表上）
                var list = PaletteListForm.Instance;
                if (list != null && list.Visible && _wheelCard != null && !_wheelCard.IsDisposed
                    && list.Bounds.Contains(x, y))
                {
                    AdjustCardPalette(_wheelCard, dir, _wheelCard.Bounds);
                    return true;
                }
                return false;
            }
        }

        // 悬停面板顶部操作栏上的滚轮 → 切换已保存的列表配色方案
        // （面板是不抢前台的未激活窗口，收不到自己的 WM_MOUSEWHEEL，只能靠全局过滤）
        private class ListWheelFilter : IMessageFilter
        {
            private const int WM_MOUSEWHEEL = 0x20A;
            public bool PreFilterMessage(ref Message m)
            {
                if (m.Msg != WM_MOUSEWHEEL) return false;
                long lp = m.LParam.ToInt64();
                int x = (short)(lp & 0xFFFF);
                int y = (short)((lp >> 16) & 0xFFFF);
                int delta = (short)((m.WParam.ToInt64() >> 16) & 0xFFFF);
                int dir = delta < 0 ? 1 : -1;   // 向下滚 = 下一套，向上 = 上一套
                // 先排除行区（含子面板覆盖在父面板行区上的情况）：
                // 行区/行分界线上滚动只能滚动列表，不能误判成顶部操作栏换色
                for (int i = _panels.Count - 1; i >= 0; i--)
                {
                    var p = _panels[i];
                    if (p == null || p.IsDisposed) continue;
                    if (p.ListRectContains(x, y)) return false;
                }
                for (int i = _panels.Count - 1; i >= 0; i--)
                {
                    var p = _panels[i];
                    if (p == null || p.IsDisposed) continue;
                    if (!p.InHeader(x, y)) continue;
                    // Ctrl+滚轮在列表标题栏切换文件夹背景图片；普通滚轮仍切换配色方案
                    bool ctrl = (NativeMethods.GetAsyncKeyState(0x11) & 0x8000) != 0;   // VK_CONTROL
                    if (ctrl && ListBgPainter.Cycle(dir)) return true;
                    p.CycleListPalette(dir);
                    return true;   // 吃掉消息：操作栏上滚动不再穿透到下层窗口
                }
                return false;
            }
        }

        // 收藏面板图标上 Ctrl+滚轮：调整光标所在分组的独立小图标尺寸（非激活窗口，走全局过滤）
        private class FavIconWheelFilter : IMessageFilter
        {
            private const int WM_MOUSEWHEEL = 0x20A;
            public bool PreFilterMessage(ref Message m)
            {
                if (m.Msg != WM_MOUSEWHEEL) return false;
                if ((NativeMethods.GetAsyncKeyState(0x11) & 0x8000) == 0) return false;   // VK_CONTROL
                var f = _entryListForm;
                if (f == null || f.IsDisposed || !f.Visible) return false;
                long lp = m.LParam.ToInt64();
                int x = (short)(lp & 0xFFFF);
                int y = (short)((lp >> 16) & 0xFFFF);
                int delta = (short)((m.WParam.ToInt64() >> 16) & 0xFFFF);
                int dir = delta > 0 ? 1 : -1;
                return f.AdjustIconSizeAt(new System.Drawing.Point(x, y), dir);
            }
        }

        private static IPaletteTarget _wheelCard;   // 最近一次正在滚轮调色的卡片（桌面卡/收藏·历史卡）

        // ---- 拖拽滚轮 / 翻页键：低级钩子（按需装/卸，Tick 每轮同步）----
        // 面板是不抢前台的未激活窗口：OLE 拖拽中滚轮消息被拖拽循环截走，键盘焦点又始终在
        // 前台窗口——IMessageFilter 只能过滤本线程消息，两种输入都到不了面板，
        // 只能挂 WH_MOUSE_LL / WH_KEYBOARD_LL 按指针位置路由。钩子不常驻：
        // 拖拽会话（左键按住≥400ms+移动10px）才挂鼠标钩子、面板可见才挂键盘钩子
        private static IntPtr _mouseHook;
        private static NativeMethods.HookProc _mouseHookProc;
        private static IntPtr _kbHook;
        private static NativeMethods.HookProc _kbHookProc;
        // "离开不关闭"下点击面板外要可靠关闭：80ms Tick 轮询 Control.MouseButtons 会漏掉
        // 快速点击（按下→松开不足一个 Tick）及 UI 线程被 UIA/建行阻塞期间的全部点击，
        // 表现为"外部点击完全没反应，只能手动固定一次再取消固定才关"。
        // WH_MOUSE_LL 锁存 WM_LBUTTONDOWN，Tick 开头消费，快速点击/阻塞都不再漏。
        // 关键：钩子必须挂在独立消息线程上——LL 钩子回调在安装线程的消息循环里派发，
        // 若挂在 UI 线程，UI 线程每次卡顿（UIA 检测/预览重建）都会拖慢全系统的鼠标输入，
        // 表现为"预览开着时鼠标轨迹卡顿"。独立线程回调只做几条赋值，UI 卡顿不再影响输入。
        private static IntPtr _clickHook;
        private static NativeMethods.HookProc _clickHookProc;
        private static Thread _clickHookThread;
        private static readonly ManualResetEvent _clickHookReady = new ManualResetEvent(false);
        private static volatile bool _clickHookActive;
        private static volatile bool _outsideClickPending;
        private static volatile int _outsideClickX, _outsideClickY;

        // 在专用线程上安装点击锁存钩子（进程生命周期内常驻；不活跃时回调仅做一次
        // volatile 读即放行，代价可忽略）。线程常驻是为了避免反复装/卸钩子的消息泵时序问题。
        private static void EnsureClickHook()
        {
            if (_clickHook != IntPtr.Zero) return;
            if (_clickHookThread == null)
            {
                _clickHookReady.Reset();
                _clickHookThread = new Thread(delegate()
                {
                    _clickHookProc = ClickHookProc;
                    _clickHook = NativeMethods.SetWindowsHookEx(NativeMethods.WH_MOUSE_LL, _clickHookProc,
                        NativeMethods.GetModuleHandle(null), 0);
                    _clickHookReady.Set();
                    DebugLog("[hook] click hook " + (_clickHook != IntPtr.Zero ? "installed (hook thread)" : "install fail"));
                    System.Windows.Forms.Application.Run();   // LL 钩子需要本线程泵消息
                });
                _clickHookThread.IsBackground = true;
                _clickHookThread.Name = "he-click-hook";
                _clickHookThread.Start();
                _clickHookReady.WaitOne(2000);
            }
        }

        private static IntPtr ClickHookProc(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0 && _clickHookActive && wParam.ToInt32() == NativeMethods.WM_LBUTTONDOWN)
            {
                var hs = (NativeMethods.MSLLHOOKSTRUCT)Marshal.PtrToStructure(lParam, typeof(NativeMethods.MSLLHOOKSTRUCT));
                _outsideClickX = hs.pt.X;
                _outsideClickY = hs.pt.Y;
                _outsideClickPending = true;   // volatile 写最后发生，UI 线程读到 true 时坐标已就绪
            }
            return NativeMethods.CallNextHookEx(_clickHook, nCode, wParam, lParam);
        }

        private static void SyncMouseHook(bool want)
        {
            if (want && _mouseHook == IntPtr.Zero)
            {
                if (_mouseHookProc == null) _mouseHookProc = MouseHookProc;
                _mouseHook = NativeMethods.SetWindowsHookEx(NativeMethods.WH_MOUSE_LL, _mouseHookProc,
                    NativeMethods.GetModuleHandle(null), 0);
                DebugLog("[hook] mouse hook " + (_mouseHook != IntPtr.Zero ? "installed" : "install fail"));
            }
            else if (!want && _mouseHook != IntPtr.Zero)
            {
                NativeMethods.UnhookWindowsHookEx(_mouseHook);
                _mouseHook = IntPtr.Zero;
                DebugLog("[hook] mouse hook removed");
            }
        }

        // 拖拽会话滚轮路由（UI 线程钩子）：只处理滚轮，点击由专用线程钩子负责
        private static IntPtr MouseHookProc(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0 && wParam.ToInt32() == NativeMethods.WM_MOUSEWHEEL)
            {
                var hs = (NativeMethods.MSLLHOOKSTRUCT)Marshal.PtrToStructure(lParam, typeof(NativeMethods.MSLLHOOKSTRUCT));
                int delta = (short)((hs.mouseData >> 16) & 0xFFFF);
                if (RouteDragWheel(hs.pt.X, hs.pt.Y, delta)) return (IntPtr)1;   // 已滚列表：吃掉，不穿透到下层窗口
            }
            return NativeMethods.CallNextHookEx(_mouseHook, nCode, wParam, lParam);
        }

        // 消费点击钩子锁存的左键按下：KeepOnLeave 下点击面板/卡片/预览之外即收起未固定面板。
        // 放在 Tick 最前（任何 UIA 检测/提前 return 之前），确保外部点击不会因检测抖动或阻塞失效。
        private static void ConsumeOutsideClick()
        {
            if (!_outsideClickPending) return;
            _outsideClickPending = false;
            if (!Config.KeepOnLeave) return;
            int mx = _outsideClickX, my = _outsideClickY;
            if (ShellMenuOpen || IsSystemMenuOpen()) return;
            if (_panels.Any(p => !p.IsDisposed && (p.MenuOpen || p.ModalOpen || p.IsDragging))) return;
            bool inPanelBody = _panels.Any(p => !p.IsDisposed && p.ContainsPoint(mx, my));
            bool inPv = _panels.Any(p => !p.IsDisposed && p.PreviewContainsPoint(mx, my))
                     || PopupForm.FilePreviewContainsPoint(mx, my);
            bool inCard = _pinCards.Any(c => !c.IsDisposed && c.IsHandleCreated && c.RectangleToScreen(c.ClientRectangle).Contains(mx, my));
            bool inEntryList = _entryListForm != null && !_entryListForm.IsDisposed && _entryListForm.Visible
                && mx >= _entryListForm.Left && mx < _entryListForm.Right && my >= _entryListForm.Top && my < _entryListForm.Bottom;
            if (inPanelBody || inPv || inCard || inEntryList) return;
            if (!_panels.Any(p => !p.IsDisposed && !p.Pinned)) return;
            DebugLog("[keep] outside-click close @" + mx + "," + my + " panels=" + _panels.Count);
            _extHoverFile = null;
            _extCandidate = null;
            _hoverFolder = null;
            _dirCandidate = null;
            CloseAll();
        }

        // 滚轮路由到指针下的最顶层面板列表行区；收藏·历史列表（自适应高度无滚动）与预览窗不参与
        private static bool RouteDragWheel(int x, int y, int delta)
        {
            for (int i = _panels.Count - 1; i >= 0; i--)
            {
                var p = _panels[i];
                if (p == null || p.IsDisposed || !p.Visible) continue;
                if (!p.ListRectContains(x, y)) continue;
                p.ScrollByWheel(delta);
                return true;
            }
            return false;
        }

        private static void SyncKeyboardHook(bool want)
        {
            if (want && _kbHook == IntPtr.Zero)
            {
                if (_kbHookProc == null) _kbHookProc = KeyboardHookProc;
                _kbHook = NativeMethods.SetWindowsHookEx(NativeMethods.WH_KEYBOARD_LL, _kbHookProc,
                    NativeMethods.GetModuleHandle(null), 0);
                DebugLog("[hook] keyboard hook " + (_kbHook != IntPtr.Zero ? "installed" : "install fail"));
            }
            else if (!want && _kbHook != IntPtr.Zero)
            {
                NativeMethods.UnhookWindowsHookEx(_kbHook);
                _kbHook = IntPtr.Zero;
                DebugLog("[hook] keyboard hook removed");
            }
        }

        private static IntPtr KeyboardHookProc(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0 && (wParam.ToInt32() == NativeMethods.WM_KEYDOWN || wParam.ToInt32() == NativeMethods.WM_SYSKEYDOWN))
            {
                var hs = (NativeMethods.KBDLLHOOKSTRUCT)Marshal.PtrToStructure(lParam, typeof(NativeMethods.KBDLLHOOKSTRUCT));
                if (hs.vkCode == NativeMethods.VK_PRIOR || hs.vkCode == NativeMethods.VK_NEXT)
                {
                    // 仅裸翻页键：带 Ctrl/Alt/Shift 的组合留给前台应用
                    bool mod = (NativeMethods.GetAsyncKeyState(NativeMethods.VK_SHIFT) & 0x8000) != 0
                        || (NativeMethods.GetAsyncKeyState(NativeMethods.VK_CONTROL) & 0x8000) != 0
                        || (NativeMethods.GetAsyncKeyState(NativeMethods.VK_MENU) & 0x8000) != 0;
                    if (!mod && !IsKeyboardInputFocus() && RoutePageKey(hs.vkCode == NativeMethods.VK_NEXT ? 1 : -1)) return (IntPtr)1;
                }
                // 面板键盘导航 / 预览窗文件切换：仅裸键，且前台不在输入态（Explorer 重命名/搜索框、
                // 本进程设置窗与文本预览框都不能被抢键）。F2/Del 不路由，交给资源管理器自己
                int vk = (int)hs.vkCode;
                bool shift = (NativeMethods.GetAsyncKeyState(NativeMethods.VK_SHIFT) & 0x8000) != 0;
                bool otherMod = (NativeMethods.GetAsyncKeyState(NativeMethods.VK_CONTROL) & 0x8000) != 0
                        || (NativeMethods.GetAsyncKeyState(NativeMethods.VK_MENU) & 0x8000) != 0;
                bool hasMod = shift || otherMod;
                // Vimium 式 hint：f / Shift+F 进入，之后字母键逐字符过滤（hint 期间 Shift 不算组合键）
                if (!IsKeyboardInputFocus() && RouteHintKey(vk, shift, otherMod)) return (IntPtr)1;
                bool nav = vk == VK_UP || vk == VK_DOWN || vk == VK_LEFT || vk == VK_RIGHT
                    || vk == VK_RETURN || vk == VK_ESCAPE;
                if (nav && !hasMod && !IsKeyboardInputFocus() && RoutePanelKeys(vk)) return (IntPtr)1;
                // 空格预览（QuickLook 式）：预览/关闭光标下的文件。空格是文本字符——仅当前台是
                // 资源管理器/桌面且无修饰键、非输入态时才拦；钩子里只做轻量前台判定（微秒级），
                // 真正的文件检测在 UI 线程 tick 里做（_spacePending，检测可能上百毫秒不能进钩子）
                if (vk == VK_SPACE && !hasMod && !IsKeyboardInputFocus() && !IsEditingInForeground()
                    && _hoverEnabled && Config.PreviewFiles && Config.SpacePreviewEnabled && ForegroundIsShell())
                {
                    // 自动重复防护：按住空格的重复键在 300ms 死区里静默吞掉——
                    // tick 每 80ms 才消费一个 pending，按住会让预览开/关疯狂打乒乓
                    int now = Environment.TickCount;
                    if (!_spacePending && (uint)(now - _lastSpaceIntercept) > 300)
                    {
                        _lastSpaceIntercept = now;
                        _spacePending = true;
                        DebugLog("[space] intercepted");
                    }
                    return (IntPtr)1;
                }
                // M 标记：把外部预览正显示的文件收进/移出筛选架（须有预览开着）
                if (vk == 0x4D && !hasMod && !IsKeyboardInputFocus() && !IsEditingInForeground()
                    && ForegroundIsShell() && PopupForm.ExtPreviewActive())
                {
                    int now = Environment.TickCount;
                    if (!_markPending && (uint)(now - _lastMarkIntercept) > 300)
                    {
                        _lastMarkIntercept = now;
                        _markPending = true;
                        DebugLog("[space] mark-intercepted");
                    }
                    return (IntPtr)1;
                }
                // 视频预览固定键：P/J/L/N/[/]/X，仅在视频预览打开且前台非输入态时分发
                if (!hasMod && !IsKeyboardInputFocus() && !IsEditingInForeground() && ForegroundIsShell())
                {
                    int videoAct = 0;
                    if (vk == 0x50) videoAct = Config.VideoKeyPAction;        // P
                    else if (vk == 0x4A) videoAct = Config.VideoKeyJAction;   // J
                    else if (vk == 0x4C) videoAct = Config.VideoKeyLAction;   // L
                    else if (vk == 0x4E) videoAct = Config.VideoKeyNAction;   // N
                    else if (vk == 0xDB) videoAct = Config.VideoKeyLeftBracketAction;  // [
                    else if (vk == 0xDD) videoAct = Config.VideoKeyRightBracketAction; // ]
                    else if (vk == 0x58) videoAct = Config.VideoKeyXAction;  // X
                    if (videoAct != 0)
                    {
                        int now = Environment.TickCount;
                        if ((uint)(now - _lastVideoKeyIntercept) <= 120) return (IntPtr)1;
                        _lastVideoKeyIntercept = now;
                        if (RouteVideoKey(videoAct)) return (IntPtr)1;
                    }
                }
            }
            return NativeMethods.CallNextHookEx(_kbHook, nCode, wParam, lParam);
        }

        private static bool RouteVideoKey(int action)
        {
            var form = PopupForm.ActiveVideoPreviewForm();
            if (form == null) return false;
            if (action == MediaPreview.VkActClose) return PopupForm.CloseActiveVideoPreview();
            var content = form.PreviewContent;
            return content != null && MediaPreview.RunVideoKeyAction(content, action);
        }

        // 面板键盘导航/预览切换用（钩子内裸键判定）
        private const int VK_LEFT = 0x25, VK_UP = 0x26, VK_RIGHT = 0x27, VK_DOWN = 0x28;
        private const int VK_RETURN = 0x0D, VK_ESCAPE = 0x1B, VK_DELETE = 0x2E, VK_F2 = 0x71;
        private const int VK_SPACE = 0x20;

        // 空格预览待处理标志（钩子置位 → UI 线程 tick 消费）
        private static volatile bool _spacePending;
        // M 标记待处理标志
        private static volatile bool _markPending;
        // 自动重复死区（按住键的重复键不重复触发，避免开关状态打乒乓）
        private static int _lastSpaceIntercept, _lastMarkIntercept, _lastVideoKeyIntercept;

        // 前台是否资源管理器窗口或桌面（空格预览只在 shell 语境拦空格；聊天/浏览器里空格是文本）。
        // 桌面图标获得焦点时，前台窗口可能是 Progman/WorkerW，也可能直接是 SHELLDLL_DefView
        // 或 SysListView32（取决于 Win10/11 壁纸分离模式），这些都要认，否则桌面空格被放行。
        private static bool ForegroundIsShell()
        {
            try
            {
                IntPtr fg = NativeMethods.GetForegroundWindow();
                if (fg == IntPtr.Zero) return false;
                string cls = NativeMethods.GetClassOf(fg);
                if (cls == "CabinetWClass" || cls == "Progman" || cls == "WorkerW"
                    || cls == "SHELLDLL_DefView" || cls == "SysListView32") return true;
                return false;
            }
            catch { return false; }
        }

        // 空格预览（严格 QuickLook 语义）：永远取键盘当前选中/高亮的条目，鼠标位置完全不参与。
        // 同一条目再按 = 关闭；窗口贴在选中项旁边（用条目矩形定位）。
        private static void SpacePreview()
        {
            Rectangle rect = Rectangle.Empty;
            bool isDir = false;
            string path = null;

            IntPtr fg = NativeMethods.GetForegroundWindow();
            string cls = fg != IntPtr.Zero ? NativeMethods.GetClassOf(fg) : "";
            if (cls == "CabinetWClass")
            {
                // 资源管理器：UIA 键盘焦点/选中项；isDir 在 helper 内按 Directory.Exists 重算
                path = ExplorerSupport.GetExplorerFocusedItem(fg, out rect, out isDir);
                DebugLog("[space] explorer-focused: " + (path ?? "null") + " rect=" + rect);
            }
            else if (Config.ExplorerEnabled && (cls == "Progman" || cls == "WorkerW"
                || cls == "SHELLDLL_DefView" || cls == "SysListView32"))
            {
                // 桌面：ListView 焦点/选中项（LVM_GETNEXTITEM），与鼠标无关
                path = DetectDesktopSelectedItem(out rect, out isDir);
                DebugLog("[space] desktop-selected: " + (path ?? "null") + " rect=" + rect);
            }
            if (string.IsNullOrEmpty(path)) return;

            // 文件夹快捷方式（.lnk）：与悬停链路一致，目标是可访问目录时重定向到该目录，
            // 走文件夹列表而不是快捷方式属性预览。
            if (!isDir && Config.LnkExts.Contains(Path.GetExtension(path)))
            {
                try
                {
                    string lnkDir;
                    if (!_lnkDirCache.TryGetValue(path, out lnkDir))
                    {
                        lnkDir = null;
                        string target = PreviewProvider.GetLnkTarget(path);
                        if (!string.IsNullOrEmpty(target) && Directory.Exists(target)) lnkDir = target;
                        if (_lnkDirCache.Count > 200) _lnkDirCache.Clear();
                        _lnkDirCache[path] = lnkDir;
                    }
                    if (lnkDir != null) { path = lnkDir; DebugLog("[space] lnk->dir " + path); }
                }
                catch { }
            }
            isDir = Directory.Exists(path);   // 统一重算，杜绝文件夹误入文件分支

            if (isDir)
            {
                // 同一文件夹的空格面板已开：再按一次 = 关闭（QuickLook 开关语义）
                var spaceOpen = _panels.FirstOrDefault(p => IsSpacePanel(p) && p.CurrentPath == path);
                if (spaceOpen != null)
                {
                    DebugLog("[space] toggle-close panel " + path);
                    spaceOpen.ClosePanel();
                    _panels.Remove(spaceOpen);
                    HideHighlight();
                    return;
                }
                if (_panels.Any(p => !p.IsDisposed && p.CurrentPath == path))
                {
                    DebugLog("[space] panel already open " + path);
                    return;
                }
                DebugLog("[space] open panel " + path);
                // 开新文件夹：关掉所有非固定面板（含旧的空格面板），只留 pinned
                foreach (var p in _panels.Where(pp => !pp.Pinned)) p.ClosePanel();
                _panels.RemoveAll(p => !p.Pinned);
                var p2 = new PopupForm(0, OpenSub, DropResolver, ScheduleCloseAfter);
                // 用选中项矩形贴靠；矩形无效时退回屏幕中心，绝不用鼠标坐标
                int px, py;
                PositionFromRect(rect, p2.Width, p2.Height, out px, out py);
                if (p2.ShowPanel(path, px, py))
                {
                    p2.Tag = "space";   // QuickLook 空格面板：豁免鼠标离开的自动关闭
                    ShowHighlight(rect, IsIconTile(rect));
                    _panels.Add(p2);
                    p2.Show();
                    // 置顶开进 TopMost band；置顶关抬到普通窗口带最顶（不留 TOPMOST），
                    // 否则 ShowWithoutActivation 的新面板会被前台资源管理器直接盖住
                    if (Config.PanelTopMost)
                        NativeMethods.SetWindowPos(p2.Handle, NativeMethods.HWND_TOPMOST, 0, 0, 0, 0,
                            NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE);
                    else PopupForm.RaiseNormalBand(p2.Handle);
                }
                return;
            }
            if (!Config.PreviewFiles || !PreviewProvider.CanPreview(path)) { DebugLog("[space] not-previewable: " + path); return; }
            if (PopupForm.ExtPreviewActive() && string.Equals(PopupForm.ExtPreviewFilePath(), path, StringComparison.OrdinalIgnoreCase))
            {
                if (!PopupForm.ExtPreviewPinned())
                {
                    PopupForm.CancelFilePreview();
                    // 与悬停预览并存：空格关掉预览后同步复位悬停闩锁，否则 _extHoverFile
                    // 仍指向该文件，之后移开/移回鼠标时 hoverFile==_extHoverFile 无法重新触发
                    NotifyExtPreviewClosed();
                }
                return;
            }
            PopupForm.PreviewNow(path, rect);
            DebugLog("[preview] space " + path);
        }

        // 按条目矩形计算贴靠坐标：优先贴右侧，右侧空间不足翻到左侧，垂直居中于条目；
        // 矩形无效时退回主屏工作区中心。全程不读鼠标坐标。
        private static void PositionFromRect(Rectangle rect, int w, int h, out int x, out int y)
        {
            Point anchorPt = rect.IsEmpty ? Point.Empty : new Point(rect.Left + rect.Width / 2, rect.Top + rect.Height / 2);
            var scr = System.Windows.Forms.Screen.FromPoint(anchorPt).WorkingArea;
            bool valid = !rect.IsEmpty && rect.Width > 0 && rect.Height > 0
                && rect.Right > scr.Left && rect.Left < scr.Right && rect.Bottom > scr.Top && rect.Top < scr.Bottom;
            if (!valid)
            {
                x = scr.Left + (scr.Width - w) / 2;
                y = scr.Top + (scr.Height - h) / 2;
                return;
            }
            int gap = Config.PopupOffset;
            x = rect.Right + gap;
            if (x + w > scr.Right) x = rect.Left - w - gap;
            if (x < scr.Left || x + w > scr.Right) x = Math.Max(scr.Left + 4, scr.Right - w - 4);
            // 垂直按条目顶部对齐，避免高面板被居中计算顶到屏幕上方
            y = rect.Top;
            if (y + h > scr.Bottom) y = scr.Bottom - h - 4;
            if (y < scr.Top) y = scr.Top + 4;
        }

        // ===== 键盘导航会话（固定窗口不再长期占用方向键）=====
        // 固定（Pinned）面板/预览长期可见 → 钩子常驻，若无条件接管就会一直抢走前台方向键。
        // 接管条件：鼠标落在悬停窗口内，或存在 3 秒内的显式键盘会话；
        // 会话随超时 / 前台窗口变化 / Esc 自动解除，并清掉所有面板的键盘选中行。
        private const int KbArmedMs = 3000;
        private static IntPtr _kbArmedFg;
        private static int _kbArmedTick;

        private static bool KbArmed()
        {
            return _kbArmedTick != 0
                && NativeMethods.GetForegroundWindow() == _kbArmedFg
                && (uint)(Environment.TickCount - _kbArmedTick) < KbArmedMs;
        }

        private static void ArmKeyboard()
        {
            _kbArmedFg = NativeMethods.GetForegroundWindow();
            _kbArmedTick = Environment.TickCount;
        }

        private static void DisarmKeyboard()
        {
            _kbArmedTick = 0;
            _kbArmedFg = IntPtr.Zero;
            GlobalHintFinish();
            for (int i = 0; i < _panels.Count; i++)
            {
                var p = _panels[i];
                if (p != null && !p.IsDisposed && p.Visible) p.ClearKbRow();
            }
        }

        // 鼠标是否压在某个可见的悬停窗口（面板 / 面板内预览 / 外部预览）上
        private static bool KbMouseOnPanel()
        {
            NativeMethods.POINT pt;
            NativeMethods.GetCursorPos(out pt);
            for (int i = _panels.Count - 1; i >= 0; i--)
            {
                var p = _panels[i];
                if (p == null || p.IsDisposed || !p.Visible) continue;
                if (p.ContainsPoint(pt.X, pt.Y) || p.PreviewContainsPoint(pt.X, pt.Y)) return true;
            }
            return PopupForm.FilePreviewContainsPoint(pt.X, pt.Y);
        }

        // ===== 全局 Vimium 式 Hint 模式 =====
        // f / Shift+F 进入：收集所有可见 HE 窗口（各级列表 + 内嵌/外部预览窗）的行与按钮，
        // 统一编号；标记挂在各窗口顶层，避免 FlowLayoutPanel 被标签挤乱布局。
        private const int VK_F = 0x46;
        private const string HintChars = "sadfjklewcmpgh";   // home-row 优先，缩短连击距离
        private static readonly List<HintItem> _hintItems = new List<HintItem>();
        private static string _hintPrefix = "";
        private static bool _hintCopyMode;
        private static Form _hintHost;
        private static System.Windows.Forms.Timer _hintTimer;
        private static bool GlobalHintActive { get { return _hintItems.Count > 0; } }

        private static bool KbMayTakeover()
        {
            bool armed = KbArmed();
            if (!armed && _kbArmedTick != 0) DisarmKeyboard();   // 超时 / 切了前台：解除并清选中
            return armed || KbMouseOnPanel();
        }

        // 只要有可见 HE 窗口就允许 f 起全局 hint：标签要覆盖所有窗口，不该受鼠标落点限制。
        // 输入框/设置窗等输入态仍由 IsKeyboardInputFocus 先拦掉，不会抢键。
        private static bool AnyHeWindowVisible()
        {
            for (int i = 0; i < _panels.Count; i++)
            {
                var p = _panels[i];
                if (p != null && !p.IsDisposed && p.Visible) return true;
            }
            return PopupForm.ExtPreviewActive();
        }

        // 底部提示条的宿主：优先鼠标压着的面板，否则第一个可见面板
        private static Form HintHost()
        {
            NativeMethods.POINT pt;
            NativeMethods.GetCursorPos(out pt);
            for (int i = _panels.Count - 1; i >= 0; i--)
            {
                var p = _panels[i];
                if (p == null || p.IsDisposed || !p.Visible) continue;
                if (p.ContainsPoint(pt.X, pt.Y)) return p;
            }
            for (int i = _panels.Count - 1; i >= 0; i--)
            {
                var p = _panels[i];
                if (p != null && !p.IsDisposed && p.Visible) return p;
            }
            return PopupForm.ExtPreviewHost();
        }

        private static bool GlobalHintStart(bool copyMode)
        {
            GlobalHintFinish();
            var list = new List<HintItem>();
            for (int i = 0; i < _panels.Count; i++)
            {
                var p = _panels[i];
                if (p != null && !p.IsDisposed && p.Visible) p.HintCollect(list, copyMode);
            }
            PopupForm.HintCollectExt(list, copyMode);
            if (list.Count == 0) return false;
            int n = list.Count, c = HintChars.Length;
            int len = n <= c ? 1 : (n <= c * c ? 2 : 3);
            for (int i = 0; i < n; i++)
            {
                string code = len == 1
                    ? HintChars[i].ToString()
                    : len == 2
                        ? HintChars[(i / c) % c].ToString() + HintChars[i % c].ToString()
                        : HintChars[(i / (c * c)) % c].ToString() + HintChars[(i / c) % c].ToString() + HintChars[i % c].ToString();
                list[i].Code = code;
                try
                {
                    var host = list[i].Ctl.FindForm();
                    if (host == null || host.IsDisposed) continue;
                    var sp = list[i].Ctl.PointToScreen(Point.Empty);
                    var cp = host.PointToClient(sp);
                    var lb = new Label
                    {
                        AutoSize = false,
                        Text = code.ToUpperInvariant(),
                        Size = new Size(Math.Max(16, code.Length * 9 + 6), 16),
                        BackColor = Config.Accent,
                        ForeColor = Color.White,
                        Font = new Font("Consolas", 8f, FontStyle.Bold),
                        TextAlign = ContentAlignment.MiddleCenter,
                    };
                    lb.Location = new Point(Math.Max(0, cp.X + 2),
                        Math.Max(0, cp.Y + Math.Max(0, (list[i].Ctl.Height - 16) / 2)));
                    host.Controls.Add(lb);
                    lb.BringToFront();
                    list[i].Tag = lb;
                }
                catch { }
            }
            _hintItems.AddRange(list);
            _hintCopyMode = copyMode;
            _hintPrefix = "";
            _hintHost = HintHost();
            _hintTimer = new System.Windows.Forms.Timer { Interval = 3000 };
            _hintTimer.Tick += delegate { GlobalHintFinish(); };
            _hintTimer.Start();
            Tips.ShowBar(_hintHost, null, I18n.T(copyMode ? "hint_mode_copy" : "hint_mode_open"), "");
            return true;
        }

        private static void GlobalHintInput(char ch)
        {
            if (!GlobalHintActive) return;
            _hintPrefix += char.ToLowerInvariant(ch);
            if (_hintTimer != null) { _hintTimer.Stop(); _hintTimer.Start(); }
            var match = new List<int>();
            for (int i = 0; i < _hintItems.Count; i++)
                if (_hintItems[i].Code.StartsWith(_hintPrefix, StringComparison.Ordinal)) match.Add(i);
            if (match.Count == 0) { GlobalHintFinish(); return; }
            if (match.Count == 1)
            {
                var act = _hintItems[match[0]].Exec;
                GlobalHintFinish();
                try { if (act != null) act(); } catch { }
                return;
            }
            for (int i = 0; i < _hintItems.Count; i++)
            {
                bool ok = _hintItems[i].Code.StartsWith(_hintPrefix, StringComparison.Ordinal);
                var tag = _hintItems[i].Tag;
                if (tag == null || tag.IsDisposed) continue;
                tag.Visible = ok;
                if (ok) tag.Text = _hintItems[i].Code.Substring(_hintPrefix.Length).ToUpperInvariant();
            }
            if (_hintHost != null && !_hintHost.IsDisposed)
                Tips.ShowBar(_hintHost, null, I18n.T(_hintCopyMode ? "hint_mode_copy" : "hint_mode_open")
                    + "  " + _hintPrefix.ToUpperInvariant(), "");
        }

        private static void GlobalHintFinish()
        {
            if (_hintTimer != null)
            {
                try { _hintTimer.Stop(); _hintTimer.Dispose(); } catch { }
                _hintTimer = null;
            }
            foreach (var it in _hintItems)
            {
                try
                {
                    if (it.Tag == null || it.Tag.IsDisposed) continue;
                    if (it.Tag.Parent != null) it.Tag.Parent.Controls.Remove(it.Tag);
                    it.Tag.Dispose();
                }
                catch { }
            }
            _hintItems.Clear();
            _hintPrefix = "";
            if (_hintHost != null)
            {
                try { Tips.HideBar(_hintHost); } catch { }
                _hintHost = null;
            }
        }

        // 暂时禁用 hint：f 会与其它程序（自绘输入控件等）的文本框输入冲突，
        // IsKeyboardInputFocus 无法覆盖所有输入态。实现全部保留，日后改好归属判定只需把此开关置 true
        private static readonly bool HintEnabled = false;

        private static bool RouteHintKey(int vk, bool shift, bool otherMod)
        {
            if (!HintEnabled) return false;
            if (GlobalHintActive)
            {
                // hint 期间只吞 A-Z；Ctrl/Alt 组合留给系统，Esc 交给 RoutePanelKeys 退出
                if (otherMod || vk < 0x41 || vk > 0x5A) return false;
                GlobalHintInput((char)('a' + vk - 0x41));
                ArmKeyboard();
                return true;
            }
            if (vk != VK_F || otherMod) return false;
            if (!KbMayTakeover() && !AnyHeWindowVisible()) return false;
            if (!GlobalHintStart(shift)) return false;
            ArmKeyboard();
            return true;
        }

        // 面板/预览键盘路由——分工明确（用户实测定稿）：
        // ↑/↓ 只管面板行选中（Enter 打开，Esc 取消，选中行自动滚入视口）；
        // ←/→ 只管预览窗文件切换（↑↓ 不碰预览——按住会自动重复，逐个重建视频预览会风暴）。
        private static bool RoutePanelKeys(int vk)
        {
            bool armed = KbArmed();
            if (!KbMayTakeover()) return false;       // 鼠标不在悬停窗口上：完全透传
            // hint 期间只放行字母（由 RouteHintKey 处理）和 Esc，其余导航键先冻结
            if (GlobalHintActive && vk != VK_ESCAPE) return false;

            Keys k = (Keys)vk;
            if (vk == VK_UP || vk == VK_DOWN)
            {
                int dir = vk == VK_DOWN ? 1 : -1;
                // 会话延续：沿用已有选中行，不要求鼠标仍停在面板上
                if (armed)
                {
                    for (int i = _panels.Count - 1; i >= 0; i--)
                    {
                        var p = _panels[i];
                        if (p == null || p.IsDisposed || !p.Visible) continue;
                        if (p.KbNavActive()) { ArmKeyboard(); return p.KbNavigate(dir); }
                    }
                }
                // 新会话必须由鼠标命中的面板开启：不再退回"最近的可见面板"，
                // 否则常驻的固定面板会莫名其妙接管方向键
                NativeMethods.POINT pt;
                NativeMethods.GetCursorPos(out pt);
                for (int i = _panels.Count - 1; i >= 0; i--)
                {
                    var p = _panels[i];
                    if (p == null || p.IsDisposed || !p.Visible) continue;
                    if (!p.ContainsPoint(pt.X, pt.Y) && !p.PreviewContainsPoint(pt.X, pt.Y)) continue;
                    ArmKeyboard();
                    return p.KbNavigate(dir);
                }
                return false;
            }
            if (vk == VK_RETURN || vk == VK_ESCAPE)
            {
                if (k == Keys.Escape && GlobalHintActive)
                {
                    GlobalHintFinish();
                    DisarmKeyboard();
                    return true;
                }
                for (int i = _panels.Count - 1; i >= 0; i--)
                {
                    var p = _panels[i];
                    if (p == null || p.IsDisposed || !p.Visible) continue;
                    if (p.KbNavActive())
                    {
                        bool acted = p.KbAction(k);
                        if (k == Keys.Escape) DisarmKeyboard(); else ArmKeyboard();
                        return acted;
                    }
                }
                return false;
            }
            if (vk == VK_LEFT || vk == VK_RIGHT)
            {
                int dir = vk == VK_RIGHT ? 1 : -1;
                // 列表键盘会话：→ 才显示选中行预览，← 关闭预览/子面板回到列表。
                // 预览已显示时 ←/→ 仍复用预览窗的文件切换（如同鼠标滚轮上下翻）。
                if (vk == VK_RIGHT)
                {
                    for (int i = _panels.Count - 1; i >= 0; i--)
                    {
                        var p = _panels[i];
                        if (p == null || p.IsDisposed || !p.Visible) continue;
                        if (p.KbNavActive() && !p.KbHasPreview() && p.KbShowPreview()) { ArmKeyboard(); return true; }
                    }
                }
                else
                {
                    for (int i = _panels.Count - 1; i >= 0; i--)
                    {
                        var p = _panels[i];
                        if (p == null || p.IsDisposed || !p.Visible) continue;
                        if (p.KbNavActive() && p.KbHasPreview()) { p.KbClosePreview(); ArmKeyboard(); return true; }
                    }
                }
                for (int i = _panels.Count - 1; i >= 0; i--)
                {
                    var p = _panels[i];
                    if (p == null || p.IsDisposed || !p.Visible) continue;
                    if (p.NavigatePreview(dir)) { ArmKeyboard(); return true; }
                }
                if (PopupForm.ExtPreviewActive()) { PopupForm.NavigateExtPreview(dir); ArmKeyboard(); return true; }
            }
            return false;
        }

        // 翻页键路由：指针压在哪个面板上就翻哪个（最顶层优先）；不在面板上不拦截，
        // 前台应用（Explorer 等）的翻页不受影响
        private static bool RoutePageKey(int dir)
        {
            NativeMethods.POINT pt;
            NativeMethods.GetCursorPos(out pt);
            for (int i = _panels.Count - 1; i >= 0; i--)
            {
                var p = _panels[i];
                if (p == null || p.IsDisposed || !p.Visible) continue;
                if (!p.ContainsPoint(pt.X, pt.Y)) continue;
                p.PageKey(dir);
                return true;
            }
            return false;
        }

        private static void AdjustCardPalette(IPaletteTarget card, int dir, Rectangle anchor)
        {
            int idx;
            var pin = card as PinCardForm;
            var entry = card as EntryCardForm;
            if (pin != null) idx = pin.CyclePalette(dir);
            else if (entry != null) idx = entry.CyclePalette(dir);
            else return;
            _wheelCard = card;
            PaletteListForm.ShowFor(idx, anchor, card);
            var pal = CardPalettes.Get(idx);
            DebugLog("[card-palette] card=" + (pin != null ? Convert.ToString(pin.Tag) : "entry") + " -> " + idx + " " + (pal != null ? pal.Name : ""));
        }

        private static System.Windows.Forms.Timer _saveTimer;

        // 写盘合并：滚轮连滚 / 连续拖卡片不会每格写一次 config.json
        internal static void SaveConfigDebounced()
        {
            if (_saveTimer == null)
            {
                _saveTimer = new System.Windows.Forms.Timer { Interval = 400 };
                _saveTimer.Tick += (s, e) => { _saveTimer.Stop(); Config.Save(); };
            }
            _saveTimer.Stop();
            _saveTimer.Start();
        }

        internal static void FlushConfigSave()
        {
            if (_saveTimer == null) return;
            _saveTimer.Stop();
            Config.Save();
        }

        // 菜单全局主题化：递归所有子下拉（语言/主题等子菜单是独立 ToolStrip，不继承父级
        // ForeColor/渲染器——漏一层就是黑字白底）。DarkColorTable 属性实时读 Config，
        // 主题切换后重挂即全局换装
        private static void ThemeStripRecursive(ToolStrip strip)
        {
            if (strip == null) return;
            strip.ForeColor = Config.FG;
            strip.Renderer = new ToolStripProfessionalRenderer(new DarkColorTable());
            foreach (ToolStripItem it in strip.Items)
            {
                it.ForeColor = Config.FG;
                var dd = it as ToolStripDropDownItem;
                if (dd != null && dd.HasDropDownItems) ThemeStripRecursive(dd.DropDown);
            }
        }

        // 主题切换级联（托盘菜单三选一与"跟随系统"自动切换共用同一刷新链）
        internal static void ApplyThemeChange()
        {
            Config.ApplyTheme();
            Config.Save();
            _lastSysDark = Config.SystemDark;
            PopupForm.ClearUiIconCache();
            if (TrayMenu != null) ThemeStripRecursive(TrayMenu);   // 全菜单层级跟主题
            foreach (var p in _panels) p.RefreshPanel();
            foreach (var c in _pinCards) { if (!c.IsDisposed) c.ApplyPalette(); }
            EntryListForm.NotifyChanged();
            if (_entryCardForm != null && !_entryCardForm.IsDisposed) _entryCardForm.Relayout();
            HoverExplorer.Wpf.WpfSettingsWindow.SyncTheme();
        }

        private static bool _lastGatePass = true;

        // "跟随系统"轮询状态（Tick 内 2s 节流一次注册表读取）
        private static DateTime _lastSysThemeAt = DateTime.UtcNow;
        private static bool _lastSysDark = Config.SystemDark;

        private static DateTime _lastTickAt = DateTime.MinValue;
        private static void Tick()
        {
            // 卡顿取证：UI 线程被外物阻塞（gap）或 tick 本身太重（slow）时留痕，
            // 与媒体播放卡顿对照定位（视频合成与 tick 同在 UI 线程侧的只有输入/布局）
            var now = DateTime.UtcNow;
            if (_lastTickAt != DateTime.MinValue)
            {
                double gap = (now - _lastTickAt).TotalMilliseconds;
                if (gap > 300) DebugLog("[tick] gap " + gap.ToString("F0") + "ms (UI 线程被阻塞)");
            }
            var sw = System.Diagnostics.Stopwatch.StartNew();
            try { TickImpl(); }
            catch (Exception ex) { Log("[tick异常] " + ex.Message); }
            finally
            {
                sw.Stop();
                if (sw.ElapsedMilliseconds > 120) DebugLog("[tick] slow " + sw.ElapsedMilliseconds + "ms");
                _lastTickAt = DateTime.UtcNow;
            }
        }

        private static readonly uint _currentPid = (uint)Process.GetCurrentProcess().Id;
        public static uint CurrentPid { get { return _currentPid; } }

        private static DateTime _lastCoverLog;
        // h 是否被其他进程的 TopMost 窗口压住（从 TopMost band 顶到 h 之间存在外部相交窗口）。
        // 本进程窗口之间的相对 z 序保持创建时的稳定顺序，不做每 Tick 翻转。
        // 必须叠加几何检查：TopMost band 顶部常有不叠加的外部窗口（任务栏、远处 tooltip），
        // 不检查几何会误判为压住 → 每 Tick 提顶 → 叠加的本进程窗口互相翻转 z 序 → 闪烁。
        // 注意：上方是普通窗口（非 TopMost）时必须 return false——悬停资源管理器是常态，
        // 面板必然与前台 Explorer 相交，若判"被盖"会每 Tick 提顶 → 面板盖住预览/卡片 + 闪烁。
        // he 掉出 TopMost band（被普通窗口真盖）的场景由 EnsureWinTopmost 第一段的
        // EXSTYLE 缺失检查兜底（补 SetWindowPos 提回），不走这里
        public static bool CoveredByOther(IntPtr h)
        {
            if (h == IntPtr.Zero) return false;
            NativeMethods.RECT rcH;
            if (!NativeMethods.GetWindowRect(h, out rcH)) return false;
            try
            {
                IntPtr w = NativeMethods.GetWindow(h, NativeMethods.GW_HWNDPREV);
                for (int i = 0; i < 32 && w != IntPtr.Zero; i++)
                {
                    if ((NativeMethods.GetWindowLongW(w, NativeMethods.GWL_EXSTYLE) & (int)NativeMethods.WS_EX_TOPMOST) == 0)
                        return false;
                    uint pid;
                    NativeMethods.GetWindowThreadProcessId(w, out pid);
                    if (pid != _currentPid && NativeMethods.IsWindowVisible(w))
                    {
                        NativeMethods.RECT rcW;
                        if (NativeMethods.GetWindowRect(w, out rcW)
                            && rcW.Left < rcH.Right && rcW.Right > rcH.Left
                            && rcW.Top < rcH.Bottom && rcW.Bottom > rcH.Top)
                        {
                            if ((DateTime.UtcNow - _lastCoverLog).TotalMilliseconds > 500)
                            {
                                _lastCoverLog = DateTime.UtcNow;
                                DebugLog("[z] covered by pid=" + pid + " rect=" + rcW.Left + "," + rcW.Top + "-" + rcW.Right + "," + rcW.Bottom + " my=" + rcH.Left + "," + rcH.Top + "-" + rcH.Right + "," + rcH.Bottom);
                            }
                            return true;
                        }
                    }
                    w = NativeMethods.GetWindow(w, NativeMethods.GW_HWNDPREV);
                }
                return false;
            }
            catch (Exception ex) { DebugLog("[z] CoveredByOther ex: " + ex.Message); return false; }
        }

        // 标准文件对话框（#32770）打开时“文件名”输入框默认持有焦点，
        // 不能因此屏蔽整个对话框的悬停检测，否则首次打开必须点一下文件才会出预览。
        private static bool IsForegroundCommonDialog(IntPtr fg)
        {
            IntPtr cur = fg;
            for (int i = 0; i < 8 && cur != IntPtr.Zero; i++)
            {
                if (string.Equals(NativeMethods.GetClassOf(cur), "#32770", StringComparison.Ordinal))
                    return true;
                cur = NativeMethods.GetParent(cur);
            }
            return false;
        }

        // 前台窗口正在输入（资源管理器重命名编辑框 / 地址栏）：此时不该弹任何悬停面板或预览。
        // 用 GetGUIThreadInfo 取前台线程的焦点控件判类名，比 UIA 便宜得多（每 Tick 可调）。
        // 本进程窗口（自己的搜索框/预览文本框）不算，否则一输入就把自己关了。
        // 文件对话框例外：文件名框默认聚焦，但不应阻止对话框内的文件悬停预览。
        public static bool IsEditingInForeground()
        {
            try
            {
                IntPtr fg = NativeMethods.GetForegroundWindow();
                if (fg == IntPtr.Zero) return false;
                if (IsForegroundCommonDialog(fg)) return false;
                uint pid;
                uint tid = NativeMethods.GetWindowThreadProcessId(fg, out pid);
                if (tid == 0 || pid == _currentPid) return false;
                var gti = new NativeMethods.GUITHREADINFO { cbSize = Marshal.SizeOf(typeof(NativeMethods.GUITHREADINFO)) };
                if (!NativeMethods.GetGUIThreadInfo(tid, ref gti) || gti.hwndFocus == IntPtr.Zero) return false;
                var sb = new System.Text.StringBuilder(64);
                NativeMethods.GetClassName(gti.hwndFocus, sb, 64);
                string cls = sb.ToString();
                // Edit / RichEdit*：重命名框、地址栏、Explorer 搜索框都是这类
                bool editing = cls == "Edit" || cls.StartsWith("RichEdit", StringComparison.OrdinalIgnoreCase);
                if (editing && (DateTime.UtcNow - _lastEditLog).TotalMilliseconds > 1000)
                {
                    _lastEditLog = DateTime.UtcNow;
                    DebugLog("[tick] foreground editing (" + cls + "), suppress hover");
                }
                return editing;
            }
            catch { return false; }
        }

        // 键盘钩子专用输入态判定。与 IsEditingInForeground() 分开：
        // 后者还被悬停检测复用，且有意忽略本进程窗口（防止自己输入时把面板关掉）；
        // 钩子正相反——本进程窗口一旦成为前台，方向键必须完整交还。
        public static bool IsKeyboardInputFocus()
        {
            try
            {
                IntPtr fg = NativeMethods.GetForegroundWindow();
                if (fg == IntPtr.Zero) return false;
                uint pid;
                uint tid = NativeMethods.GetWindowThreadProcessId(fg, out pid);
                if (tid == 0) return false;
                if (pid == _currentPid)
                {
                    // 设置窗 / 输入框 / 桌面卡片等本进程窗口：一律不接管方向键
                    Form f = Control.FromHandle(fg) as Form;
                    // 预览窗被点击激活后仍要能用 ←/→ 切文件；只有设置窗/输入框等整体透传
                    if (f == null || !(f is PopupForm || f is PreviewForm)) return true;
                }
                var gti = new NativeMethods.GUITHREADINFO { cbSize = Marshal.SizeOf(typeof(NativeMethods.GUITHREADINFO)) };
                if (!NativeMethods.GetGUIThreadInfo(tid, ref gti) || gti.hwndFocus == IntPtr.Zero) return false;
                var sb = new System.Text.StringBuilder(64);
                NativeMethods.GetClassName(gti.hwndFocus, sb, 64);
                string cls = sb.ToString();
                if (cls == "Edit" || cls.StartsWith("RichEdit", StringComparison.OrdinalIgnoreCase)) return true;
                if (cls.IndexOf("ComboBox", StringComparison.OrdinalIgnoreCase) >= 0) return true;
                if (pid == _currentPid)
                {
                    Control c = Control.FromHandle(gti.hwndFocus);
                    if (c is TextBoxBase || c is ComboBox) return true;
                }
                return false;
            }
            catch { return false; }
        }

        // HE 窗口多为 NOACTIVATE，前台通常是 Explorer：以「前台恰是本窗口」或「鼠标压在窗口上」
        // 判定当前激活窗口，用于右上角固定按钮的绿色状态
        // 注：曾用于"预览窗口激活时固定按钮转绿"，该功能已移除，保留为通用工具方法。
        public static bool HeWindowActive(Form f)
        {
            if (f == null || f.IsDisposed || !f.Visible || !f.IsHandleCreated) return false;
            try
            {
                if (NativeMethods.GetForegroundWindow() == f.Handle) return true;
                NativeMethods.POINT pt;
                NativeMethods.GetCursorPos(out pt);
                return pt.X >= f.Left && pt.X < f.Right && pt.Y >= f.Top && pt.Y < f.Bottom;
            }
            catch { return false; }
        }

        public static bool IsPinned(string path) { return IsPinned("file", path); }
        public static bool IsPinned(string kind, string path) { return Config.PinnedItems.Exists(p => p.Kind == kind && p.Path == path); }

        public static void TogglePin(string path)
        {
            TogglePinItem(new PinnedItem { Kind = "file", Path = path, X = Cursor.Position.X + 20, Y = Cursor.Position.Y + 20 });
        }

        // 统一入口：任意来源（文件/链接/文本）→ 卡片
        public static void TogglePinItem(PinnedItem item)
        {
            if (IsPinned(item.Kind, item.Path)) { Unpin(item.Kind, item.Path); return; }
            var card = new PinCardForm(item);
            card.Tag = item;
            Config.PinnedItems.Add(item);
            Config.Save();
            _pinCards.Add(card);
            card.Show();
            DebugLog("[pin] add " + item.Kind + " " + item.Path);
        }

        public static void Unpin(string path) { Unpin("file", path); }
        public static void Unpin(string kind, string path)
        {
            Config.PinnedItems.RemoveAll(p => p.Kind == kind && p.Path == path);
            Config.Save();
            for (int i = _pinCards.Count - 1; i >= 0; i--)
            {
                var c = _pinCards[i];
                if (c.IsDisposed) { _pinCards.RemoveAt(i); continue; }
                var pi = c.Tag as PinnedItem;
                if (pi != null && pi.Kind == kind && pi.Path == path) { try { c.Close(); c.Dispose(); } catch { } _pinCards.RemoveAt(i); PaletteListForm.HideNow(); }
            }
            DebugLog("[pin] remove " + kind + " " + path);
        }

        public static void UpdatePinPos(string path, int x, int y) { UpdatePinPos("file", path, x, y); }
        public static void UpdatePinPos(string kind, string path, int x, int y)
        {
            var item = Config.PinnedItems.Find(p => p.Kind == kind && p.Path == path);
            // 配置里存逻辑像素：换缩放比后卡片仍落在相同物理位置
            if (item != null) { item.X = Dpi.UnS(x); item.Y = Dpi.UnS(y); Config.Save(); }
        }

        public static void ShowBalloon(string title, string msg)
        {
            try { if (_notifyIcon != null) _notifyIcon.ShowBalloonTip(1200, title, msg, ToolTipIcon.Info); } catch { }
        }

        // 已存在卡片时激活并闪烁，让用户立刻看到（不依赖系统通知气泡）
        public static void FocusPinCard(string kind, string path)
        {
            foreach (var c in _pinCards)
            {
                if (c.IsDisposed) continue;
                var pi = c.Tag as PinnedItem;
                if (pi != null && pi.Kind == kind && pi.Path == path)
                {
                    try
                    {
                        NativeMethods.SetWindowPos(c.Handle, NativeMethods.HWND_TOPMOST, 0, 0, 0, 0,
                            NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOACTIVATE);
                        var orig = c.BackColor;
                        var t = new System.Windows.Forms.Timer { Interval = 120 };
                        int n = 0;
                        t.Tick += (s, e) =>
                        {
                            n++;
                            c.BackColor = (n % 2 == 1) ? Config.DropHighlight : orig;
                            c.Invalidate();
                            if (n >= 6) { t.Stop(); t.Dispose(); c.BackColor = orig; c.Invalidate(); }
                        };
                        t.Start();
                    }
                    catch { }
                    return;
                }
            }
        }

        // 热键/托盘入口：剪贴板内容 → ingest 分类 → 卡片
        private static void AddCardFromClipboard()
        {
            try
            {
                string raw = null;
                try { raw = Clipboard.GetText(); } catch (Exception ex) { DebugLog("[pin] clip-gettext-fail " + ex.Message); }
                // 复制文件(Ctrl+C)时剪贴板是 FileDrop 格式，GetText 返回空，需回退读 FileDrop
                if (string.IsNullOrWhiteSpace(raw))
                {
                    try { var files = Clipboard.GetData(DataFormats.FileDrop) as string[]; if (files != null && files.Length > 0) raw = files[0]; } catch { }
                }
                DebugLog("[pin] from-clipboard start raw=[" + (raw == null ? "null" : raw) + "]");
                var r = Ingest.Classify(raw);
                if (r == null) { DebugLog("[pin] classify-null"); ShowBalloon("HoverExplorer", I18n.T("card_empty_clip")); return; }
                DebugLog("[pin] classify kind=" + r.Kind + " target=[" + r.Target + "] pinned=" + IsPinned(r.Kind, r.Target));
                if (IsPinned(r.Kind, r.Target)) { DebugLog("[pin] already-pinned"); FocusPinCard(r.Kind, r.Target); ShowBalloon("HoverExplorer", I18n.T("card_exists")); return; }
                var item = new PinnedItem { Kind = r.Kind, Path = r.Target, Title = r.Title, X = Cursor.Position.X + 20, Y = Cursor.Position.Y + 20 };
                TogglePinItem(item);
                ShowBalloon("HoverExplorer", I18n.T("card_added"));
                DebugLog("[pin] from-clipboard " + item.Kind + " " + item.Path);
            }
            catch (Exception ex) { DebugLog("[pin] from-clipboard-exception " + ex.Message + " | " + ex.StackTrace); }
        }

        private static DateTime _lastMenuLog;
        private static DateTime _lastMenuSeen;
        private static DateTime _lastMenuCheck;
        private static bool IsSystemMenuOpen()
        {
            var now = DateTime.UtcNow;
            // 菜单打开后的 500ms 宽限期内直接返回，不 EnumWindows
            if ((now - _lastMenuSeen).TotalMilliseconds < 500) return true;
            // 节流：距上次未发现菜单的检测不足 200ms 则跳过 EnumWindows
            if ((now - _lastMenuCheck).TotalMilliseconds < 200) return false;
            _lastMenuCheck = now;
            bool found = false;
            NativeMethods.EnumWindows((h, l) =>
            {
                if (NativeMethods.IsWindowVisible(h))
                {
                    var sb = new System.Text.StringBuilder(64);
                    NativeMethods.GetClassName(h, sb, 64);
                    var cn = sb.ToString();
                    if (cn == "#32768") { found = true; return false; }
                }
                return true;
            }, IntPtr.Zero);
            if (found)
            {
                _lastMenuSeen = now;
                if ((now - _lastMenuLog).TotalMilliseconds > 1000)
                {
                    _lastMenuLog = now;
                    DebugLog("[tick] system menu #32768 detected, skip");
                }
            }
            return found;
        }

        // 全系统"单击失效"的根因防护：卡片拖动时用 Capture=true 接管鼠标，
        // 若 MouseUp 被模态菜单/焦点切换/窗口重排吞掉，卡片会永久持有系统鼠标捕获，
        // 所有点击都被路由到它（窗口本身不动，看起来就是"单击没反应"），
        // 只有销毁该窗口（中键关闭 / Unpin）才随 DestroyWindow 自动释放。
        // 左键已物理抬起却仍有卡片持有捕获，说明 MouseUp 丢了 → 强制释放自愈。
        private static void ReleaseStuckCaptures()
        {
            if ((NativeMethods.GetAsyncKeyState(0x01) & 0x8000) != 0) return;
            for (int i = 0; i < _pinCards.Count; i++)
            {
                var c = _pinCards[i];
                if (c == null || c.IsDisposed || !c.IsHandleCreated) continue;
                if (c.Capture) c.ReleaseStuckDrag();
            }
        }

        // 切换悬停启用/暂停（全局热键与暂停触控区共用）：
        // 收起面板 + 托盘气泡 + 屏幕状态浮层 + 系统提示音
        internal static void ToggleHoverEnabled()
        {
            // 触发来源记录（诊断“神秘暂停”：热键 / 暂停触控区，还是别的路径）
            string src = "?";
            try
            {
                var st = new System.Diagnostics.StackTrace(true);
                for (int i = 1; i < Math.Min(6, st.FrameCount); i++)
                {
                    var m = st.GetFrame(i).GetMethod();
                    if (m != null && m.DeclaringType != null) { src = m.DeclaringType.Name + "." + m.Name; break; }
                }
            }
            catch { }
            DebugLog("[toggle] src=" + src + " -> " + (!_hoverEnabled ? "disabled" : "enabled"));
            _hoverEnabled = !_hoverEnabled;
            if (!_hoverEnabled)
            {
                CloseAll();
                _hoverFolder = null;
                _extHoverFile = null;
                _dirCandidate = null;
                _extCandidate = null;
                PopupForm.ScheduleExtPreviewClose(0, 0);
            }
            try { _notifyIcon.ShowBalloonTip(800, "HoverExplorer", _hoverEnabled ? I18n.T("hover_enabled") : I18n.T("hover_disabled"), ToolTipIcon.Info); } catch { }
            ShowStatusToast(_hoverEnabled ? I18n.T("hover_enabled") : I18n.T("hover_disabled"), _hoverEnabled);
            UpdatePauseIndicator();   // 触控区色块随开关状态换色（绿=启用 / 红=已暂停）
        }

        private static StatusToastForm _statusToast;

        // 启停状态浮层：屏幕上方居中的短暂提示条；enabled 决定系统提示音（恢复=Asterisk 暂停=Exclamation）
        private static void ShowStatusToast(string text, bool enabled)
        {
            try { if (enabled) System.Media.SystemSounds.Asterisk.Play(); else System.Media.SystemSounds.Exclamation.Play(); } catch { }
            try
            {
                if (_statusToast != null) { _statusToast.Close(); _statusToast.Dispose(); _statusToast = null; }
                _statusToast = new StatusToastForm(text);
                _statusToast.Show();
            }
            catch { }
        }

        // ===== 暂停触控区：鼠标驻留屏幕角落 0.3s 切换悬停启用/暂停 =====
        // 驻留门槛防扫过误触；切换后解除武装，鼠标离开角落再回来才会再次切换
        private static System.Windows.Forms.Timer _pzTimer;
        private static bool _pzArmed = true;
        private static bool _pzLastIn;

        private static bool _lbWasDown;
        private static DateTime _lbDownSince;
        private static System.Drawing.Point _lbDownPos;
        private static bool _dragSessionActive;

        // 拖拽会话判定：左键按住 ≥400ms 且已移出按下点 ≥10px（区分“点按”与“拖拽”）。
        // 拖拽会话中悬停检测继续运行：光标停在文件夹上弹该文件夹面板（弹簧式导航），
        // 未打开列表时同样生效；文件预览与自动关闭在该状态下抑制
        private static bool DragSession(int mx, int my)
        {
            bool down = (NativeMethods.GetAsyncKeyState(0x01) & 0x8000) != 0;
            if (!down) { _lbWasDown = false; return false; }
            if (!_lbWasDown)
            {
                _lbWasDown = true;
                _lbDownSince = DateTime.UtcNow;
                NativeMethods.POINT pt; NativeMethods.GetCursorPos(out pt);
                _lbDownPos = new System.Drawing.Point(pt.X, pt.Y);
            }
            if ((DateTime.UtcNow - _lbDownSince).TotalMilliseconds < 400) return false;
            int dx = mx - _lbDownPos.X, dy = my - _lbDownPos.Y;
            return dx * dx + dy * dy >= 100;
        }

        // 暂停触控区 = 独立框选矩形（设置里框选/清除）：
        // 鼠标驻留该区域 PauseRectDelayMs（默认300ms，设置里可调）切换悬停启用/暂停（浮层+声音，与全局热键 Ctrl+Alt+Q 同效）。
        // 放在 TickImpl 里 _hoverEnabled 提前返回之前：暂停状态下也要能靠区域恢复。
        // 触发区域不再承担“悬停弹 收藏·历史 列表”（列表走其快捷键 Ctrl+Alt+E）；
        // 拖拽进入触发区域时仍会立即弹列表接收拖放（见 TickImpl 左键按住分支）
        private static void PauseZoneTick()
        {
            // 拖拽进行中（左键按住）不切换：拖拽经过暂停区域不是暂停操作
            if ((NativeMethods.GetAsyncKeyState(0x01) & 0x8000) != 0) return;
            NativeMethods.POINT pt;
            NativeMethods.GetCursorPos(out pt);
            if (Config.PauseRectW < 5 || Config.PauseRectH < 5)
            {
                _pzArmed = true;
                if (_pzTimer != null) { _pzTimer.Stop(); _pzTimer.Dispose(); _pzTimer = null; }
                return;
            }
            bool inZone = pt.X >= Config.PauseRectX && pt.X < Config.PauseRectX + Config.PauseRectW
                && pt.Y >= Config.PauseRectY && pt.Y < Config.PauseRectY + Config.PauseRectH;
            if (inZone)
            {
                if (_pzArmed && _pzTimer == null)
                {
                    _pzTimer = new System.Windows.Forms.Timer { Interval = Math.Max(100, Config.PauseRectDelayMs) };
                    _pzTimer.Tick += (s, e) =>
                    {
                        var t = _pzTimer;
                        if (t != null) { t.Stop(); t.Dispose(); }
                        _pzTimer = null;
                        if (!_pzArmed) return;
                        NativeMethods.POINT p2;
                        NativeMethods.GetCursorPos(out p2);
                        if (p2.X >= Config.PauseRectX && p2.X < Config.PauseRectX + Config.PauseRectW
                            && p2.Y >= Config.PauseRectY && p2.Y < Config.PauseRectY + Config.PauseRectH)
                        {
                            _pzArmed = false;
                            ToggleHoverEnabled();
                        }
                    };
                    _pzTimer.Start();
                }
            }
            else
            {
                _pzArmed = true;
                if (_pzTimer != null) { _pzTimer.Stop(); _pzTimer.Dispose(); _pzTimer = null; }
            }
        }

        private static void RefreshPinIcons()
        {
            try
            {
                for (int i = 0; i < _panels.Count; i++)
                {
                    var p = _panels[i];
                    if (p == null || p.IsDisposed || !p.Visible) continue;
                    p.RefreshPinIcon();
                    p.RefreshChildPreviewPin();
                }
                PopupForm.RefreshExtPreviewPin();
            }
            catch { }
        }

        private static DateTime _lastBgAutoAt = DateTime.UtcNow;
        internal static void ResetBgAutoTimer() { _lastBgAutoAt = DateTime.UtcNow; }
        private static void ListBgAutoTick()
        {
            int sec = Config.ListBgInterval;
            if (sec <= 0 || string.IsNullOrEmpty(Config.ListBgImage) || !Directory.Exists(Config.ListBgImage)) return;
            if ((DateTime.UtcNow - _lastBgAutoAt).TotalSeconds < sec) return;
            _lastBgAutoAt = DateTime.UtcNow;
            if (!ListBgPainter.Cycle(1)) return;
            DebugLog("[bgimg] auto cycle");
        }

        private static void TickImpl()
        {
            // 捕获健康检查放在所有提前 return 之前：即使菜单打开/悬停已关闭也要自愈，
            // 否则一旦捕获残留，点击被路由到卡片，用户连操作入口都点不到
            ReleaseStuckCaptures();
            RefreshPinIcons();
            // 列表背景定时换图：按配置的秒数循环切换文件夹中的图片
            ListBgAutoTick();
            // 跟随系统主题：Theme=auto 时轮询系统深浅色（2s 节流，注册表读取代价可忽略），变化即级联刷新
            if (Config.Theme == "auto" && (DateTime.UtcNow - _lastSysThemeAt).TotalSeconds >= 2)
            {
                _lastSysThemeAt = DateTime.UtcNow;
                if (Config.SystemDark != _lastSysDark) ApplyThemeChange();
            }
            // 钩子同步放在所有提前 return 之前：暂停/菜单等分支也要能卸载，钩子不能常驻。
            // 鼠标钩子（UI 线程）= 拖拽会话中且左键仍按住（滚轮路由用）；
            // 点击锁存钩子（独立线程）= KeepOnLeave 下有未固定面板时置位（常驻钩子 + 开关门）；
            // 键盘钩子 = 任一面板可见
            bool anyUnpinned = _panels.Any(p => !p.IsDisposed && !p.Pinned);
            SyncMouseHook(_dragSessionActive && (NativeMethods.GetAsyncKeyState(0x01) & 0x8000) != 0);
            if (Config.KeepOnLeave && anyUnpinned) EnsureClickHook();
            _clickHookActive = Config.KeepOnLeave && anyUnpinned;
            // 先消费锁存的外部点击，再走任何可能阻塞的悬停检测/提前 return
            ConsumeOutsideClick();
            bool anyPanelVis = false;
            for (int i = _panels.Count - 1; i >= 0; i--)
            {
                var p = _panels[i];
                if (p != null && !p.IsDisposed && p.Visible) { anyPanelVis = true; break; }
            }
            SyncKeyboardHook(anyPanelVis || PopupForm.ExtPreviewActive() || (Config.PreviewFiles && _hoverEnabled));   // 空格预览要常驻钩子（严格条件下才拦键）
            bool menuOpen = ShellMenuOpen || IsSystemMenuOpen();
            // shell 原生菜单模态期间 WM_TIMER 照常派发（Tick 仍在跑）：
            // 此期间任何 SetWindowPos 提顶都可能把卡片/面板提到菜单上面 → 菜单被盖、点击失效。
            // 菜单是同步模态，开着时不需要悬停检测与窗口维护，全部跳过
            if (menuOpen) return;
            PauseZoneTick();   // 暂停触控区：必须在 _hoverEnabled 提前返回之前（暂停态可恢复）
            if (!_hoverEnabled)
            {
                PopupForm.EnsureExtPreviewTopmost();
                return;
            }
            // 另存为/打开对话框弹出或关闭：主动刷新桌面卡片、文件列表、收藏列表的标题下划线与填入态
            if (DialogSupport.SceneChanged()) RefreshDialogSceneUi();

            NativeMethods.POINT pt;
            NativeMethods.GetCursorPos(out pt);
            int mx = pt.X, my = pt.Y;
            bool mouseMoved = (mx != _lastTickX || my != _lastTickY);
            _lastTickX = mx; _lastTickY = my;

            // 空格预览：钩子置位 → 这里（UI 线程）做真正的文件检测与预览开关。
            // QuickLook 语义按键盘选中项取文件，鼠标坐标完全不参与，故不传 mx/my。
            if (_spacePending)
            {
                _spacePending = false;
                if (!menuOpen) SpacePreview();
            }
            // M 标记：预览正显示的文件收进/移出筛选架
            if (_markPending)
            {
                _markPending = false;
                if (!menuOpen)
                {
                    var mp = PopupForm.ExtPreviewFilePath();
                    if (mp != null) CullTray.Toggle(mp);
                }
            }

            _dragSessionActive = false;
            bool dragSession = false;
            if (Control.MouseButtons == MouseButtons.Left)
            {
                // 面板行拖出进行中：冻结 CloseAll（收面板会丢 GiveFeedback 光标反馈，用户误判拖拽已结束）
                bool dragFromPanel = _panels.Any(p => !p.IsDisposed && p.IsDragging);
                // 拖拽会话（左键按住，含 OLE 从面板行/Explorer 拖出）：光标进入触发区 → 立即弹
                // 收藏·历史列表接收拖放（无悬停延时；穿透色块窗收不到 OLE 消息，只能走光标判定）
                if (_entryListForm == null || _entryListForm.IsDisposed)
                {
                    if (HitEntryRect(Config.EntryRectX, Config.EntryRectY, Config.EntryRectW, Config.EntryRectH, mx, my))
                    {
                        ShowEntryList(Config.EntryRectX, Config.EntryRectY + Config.EntryRectH + 4, false, EntryListMode.FavoritesOnly);
                        DebugLog("[entry] drag-enter favorite rect " + mx + "," + my);
                    }
                }
                bool inExtPv = PopupForm.FilePreviewContainsPoint(mx, my);
                bool inPanelPv = _panels.Any(p => p.PreviewContainsPoint(mx, my));
                bool inPanelBody = _panels.Any(p => p.ContainsPoint(mx, my));
                dragSession = DragSession(mx, my);
                _dragSessionActive = dragSession;
                if (!dragSession)
                {
                    if (!inExtPv && !inPanelPv && !dragFromPanel)
                    {
                        PopupForm.CancelFilePreview();
                        foreach (var p in _panels) p.ClosePreviewIfAny();
                        // "离开不关闭"模式：点击面板/卡片之外 = 收起未固定面板与预览
                        // （设置窗已改非模态：不再以 _settingsOpen 短路，鼠标离开去设置窗 = 正常离开语义）
                        if (Config.KeepOnLeave && !inPanelBody
                            && !_panels.Any(p => p.MenuOpen || p.ModalOpen)
                            && !_pinCards.Any(c => !c.IsDisposed && c.IsHandleCreated && c.RectangleToScreen(c.ClientRectangle).Contains(mx, my)))
                        {
                            _extHoverFile = null;
                            _extCandidate = null;
                            _hoverFolder = null;
                            _dirCandidate = null;
                            CloseAll();
                        }
                    }
                    PopupForm.EnsureExtPreviewTopmost();
                    // 左键按住期间同样保面板置顶，否则按住拖拽时被盖住的窗口无法自愈
                    foreach (var p in _panels) p.EnsureTopmost();
                    foreach (var c in _pinCards) { if (!c.IsDisposed) PopupForm.EnsureWinTopmost(c.Handle, "pincard"); }
                    Tips.EnsureTopmost();
                    // 长按模式：按住左键不动时继续走悬停检测（让长按计时生效），其余模式维持原短路
                    if (!Config.LongPressFor(false) && !Config.LongPressFor(true)) return;
                }
                // 拖拽会话：关闭外部文件预览与面板内预览——拖拽源文件的预览窗会盖住拖拽目标
                // （inExtPreview 门禁会拦掉后续检测），且拖拽中不需要预览。
                // 但鼠标在预览窗内时不关：按住 ≥400ms+移动 10px 就满足拖拽会话判定，
                // 用户在预览上按住微动（点波形/长按读取）不是拖文件，关掉就是“点击关闭预览”
                // 长按模式：按住左键就是要触发预览，不取消在途的预览计时
                if (!PopupForm.FilePreviewContainsPoint(mx, my) && !Config.LongPressFor(true))
                {
                    PopupForm.CancelFilePreview();
                    _extHoverFile = null;
                    _extCandidate = null;
                }
                if (!_panels.Any(p2 => p2.PreviewContainsPoint(mx, my)))
                    foreach (var p in _panels) p.ClosePreviewIfAny();
                // 拖拽会话：继续走悬停检测（弹簧式文件夹——光标停在文件夹上弹其面板，
                // 未打开列表时同样生效）；文件预览在下方抑制，置顶维护照常执行
            }

            // 预览显示期间维持 TOPMOST（不激活），防止被前台窗口盖住
            PopupForm.EnsureExtPreviewTopmost();
            // 面板同理：偶发弹出后被资源管理器窗口压住，每 Tick 重新置顶
            foreach (var p in _panels) p.EnsureTopmost();
            // 提示窗口放在最后提顶：否则会被上面这些窗口的强制提顶压住
            Tips.EnsureTopmost();

            // 鼠标在任一桌面卡片上 = 用户仍在交互（卡片弹出的列表不该被 MaybeClose 收走）
            bool inCard = _pinCards.Any(c => !c.IsDisposed && c.IsHandleCreated && c.RectangleToScreen(c.ClientRectangle).Contains(mx, my));
            bool inEntryList = _entryListForm != null && !_entryListForm.IsDisposed && _entryListForm.Visible
                && mx >= _entryListForm.Left && mx < _entryListForm.Right && my >= _entryListForm.Top && my < _entryListForm.Bottom;
            bool inPanel = _panels.Any(p => p.ContainsPoint(mx, my)) || inCard || inEntryList;
            bool inPreview = _panels.Any(p => p.PreviewContainsPoint(mx, my));
            bool inExtPreview = PopupForm.FilePreviewContainsPoint(mx, my);
            // 面板/预览显示期间也清理 Explorer tooltip：tooltips_class32 是 TOPMOST 且弹出更晚，
            // 会压在 TopMost band 顶部盖住列表/预览；鼠标进面板后下方不再检测文件，只有这里能清
            if (Config.HideTooltip && (inPanel || inPreview || inExtPreview)) HideTooltips();
            if (menuOpen || inPanel || _panels.Any(p => p.MenuOpen) || _panels.Any(p => p.ModalOpen) || _panels.Any(p => p.IsDragging) || inPreview || inExtPreview)
            {
                // 每 tick 都会走到这里（预览播放期间鼠标就停在预览窗上），只按时间节流记日志
                if ((inPreview || inExtPreview) && (DateTime.UtcNow - _lastTickSkipLog).TotalMilliseconds > 2000)
                {
                    _lastTickSkipLog = DateTime.UtcNow;
                    Program.DebugLog("[tick] mouse in preview, skip mx=" + mx + ",my=" + my + " inPanel=" + inPanel + " inPreview=" + inPreview + " inExtPreview=" + inExtPreview + " panels=" + _panels.Count);
                }
                _closeStart = DateTime.MinValue;
                return;
            }

            // 前台正在输入（重命名编辑框 / 地址栏 / Explorer 搜索框）：
            // 此时任何悬停面板/预览都会打断输入并遮挡编辑框，直接短路并收起未固定的面板
            if (IsEditingInForeground())
            {
                PopupForm.CancelFilePreview();
                _extHoverFile = null;
                _extCandidate = null;
                _hoverFolder = null;
                _dirCandidate = null;
                foreach (var p in _panels) { if (!p.IsDisposed && !p.Pinned) p.ClosePanel(); }
                _panels.RemoveAll(p => p.IsDisposed);
                return;
            }

            // 悬停抑制：修饰键门控（按住才触发）。长按模式不抑制，由触发处用更长延时门控。
            // 文件夹面板与文件预览各自一套门控：只拦各自功能，未拦的一方继续检测
            bool folderSup = Config.HoverSuppressed(false);
            bool previewSup = Config.HoverSuppressed(true);
            // 长按维持：已有面板/预览存活时不跳过悬停检测（需检测 hoverPath 判定是否仍在原目标）
            bool lpKeepAlive = (Config.LongPressFor(false) && !_panels.All(p => p.Pinned))
                            || (Config.LongPressFor(true) && _extHoverFile != null);
            // 门控状态翻转日志：诊断"时灵时不灵"——不灵的那一下看这里（放行/抑制）与 [hover] 目标
            bool gatePass = !(folderSup && previewSup);
            if (gatePass != _lastGatePass)
            {
                DebugLog("[gate] " + (gatePass ? "放行" : "抑制") + " @" + mx + "," + my);
                _lastGatePass = gatePass;
            }
            MaybeGateHint(mx, my);
            // 两套都拦住：跳过昂贵的悬停检测（hoverPath 保持 null），但不能提前 return——
            // 下方的关闭维护（预览 300ms 宽限关闭 + MaybeClose 面板衰减）必须照常跑，
            // 否则按门控键打开的预览/面板在松键后永远不关。
            // 长按维持时需检测 hoverPath 判定是否仍在原目标，不跳过
            bool bothSup = folderSup && previewSup && !lpKeepAlive;

            string hoverPath = null;
            bool hoverIsDir = false;
            Rectangle hoverRect = Rectangle.Empty;
            bool hoverIsDesktop = false;

            // 打开的资源管理器窗口/标签 → 历史列表（2.5s 节流；RecordRecent 顶部相同跳过）
            if ((DateTime.UtcNow - _lastExplorerPathAt).TotalMilliseconds >= 2500)
            {
                _lastExplorerPathAt = DateTime.UtcNow;
                try
                {
                    foreach (var exPath in ExplorerSupport.GetOpenExplorerPaths())
                        EntryListForm.RecordRecent(exPath, false);
                }
                catch { }
            }

            // 触发区域（桌面上的入口矩形）：区域内悬停延时弹 收藏·历史 列表，并抑制桌面图标悬停
            // _entryArmed：点击行打开 Explorer 后解除武装——鼠标须先离开区域再回来才会重新弹列表，
            // 否则列表刚关（点击 Close）鼠标仍在区域内，HoverDelay 后立刻重弹，盖住刚打开的 Explorer
            bool inFavRect = HitEntryRect(Config.EntryRectX, Config.EntryRectY, Config.EntryRectW, Config.EntryRectH, mx, my);
            bool inEntryRect = inFavRect;

            if (!menuOpen)
            {
                if (inFavRect && _entryArmed && _entryTimer == null)
                {
                    _entryTimer = new System.Windows.Forms.Timer { Interval = Math.Max(100, Config.EntryRectDelayMs) };
                    _entryTimer.Tick += (s, e) =>
                    {
                        if (_entryTimer != null) { _entryTimer.Stop(); _entryTimer.Dispose(); }
                        _entryTimer = null;
                        if (_entryListForm == null || _entryListForm.IsDisposed)
                            ShowEntryList(Config.EntryRectX, Config.EntryRectY + Config.EntryRectH + 4, false, EntryListMode.FavoritesOnly);
                        else if (_entryListForm.Visible && !_entryListForm.ContainsFocus)
                        {
                            // 列表已显示但非激活（用户点过别的窗口）：触发时重新置前激活
                            try
                            {
                                if (_entryListForm.TopMost)
                                    NativeMethods.SetWindowPos(_entryListForm.Handle, NativeMethods.HWND_TOPMOST, 0, 0, 0, 0,
                                        NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOACTIVATE);
                                _entryListForm.Activate();
                            }
                            catch { }
                        }
                    };
                    _entryTimer.Start();
                }
                else if (!inFavRect && _entryTimer != null && (_entryListForm == null || _entryListForm.IsDisposed))
                {
                    _entryTimer.Stop(); _entryTimer.Dispose(); _entryTimer = null;
                }

                if (!inEntryRect)
                {
                    _entryArmed = true;   // 移出区域：重新武装
                }
            }

            if (!menuOpen && !inEntryRect && !bothSup)
            {
                hoverPath = DetectHoverFromSources(mx, my, out hoverRect, out hoverIsDir);
                hoverIsDesktop = hoverPath != null
                    && (HoverSources.LastSource == "desktop" || NativeMethods.PointOnDesktop(mx, my));
                // 对话框诊断：指针在 #32770 上却没有任何命中 → 每秒写一条窗口类链
                if (hoverPath == null && (DateTime.UtcNow - _lastDlgNullAt).TotalMilliseconds >= 1000)
                {
                    string dlgChain = DialogSupport.DialogChainAt(mx, my);
                    if (dlgChain != null)
                    {
                        _lastDlgNullAt = DateTime.UtcNow;
                        DebugLog("[dialog] over dialog but no hit chain=" + dlgChain);
                    }
                }
            }

            // 文件夹快捷方式（.lnk）：桌面/资源管理器里的快捷方式本身是文件，直接走文件预览
            // 只会得到一张元数据卡片。目标是已存在的目录时把悬停目标重定向到该目录，
            // 走与普通文件夹完全相同的列表预览（延时门控、级联、历史记录一并复用）；
            // 指向文件/失效的快捷方式保持原有文件预览行为。
            // lnkFolderTarget 只用于面板标题后缀，提醒用户这是快捷方式打开的目录
            bool lnkFolderTarget = false;
            if (hoverPath != null && !hoverIsDir)
            {
                try
                {
                    if (Config.LnkExts.Contains(Path.GetExtension(hoverPath)))
                    {
                        string lnkDir;
                        if (!_lnkDirCache.TryGetValue(hoverPath, out lnkDir))
                        {
                            lnkDir = null;
                            string lnkTarget = PreviewProvider.GetLnkTarget(hoverPath);
                            if (!string.IsNullOrEmpty(lnkTarget) && Directory.Exists(lnkTarget)) lnkDir = lnkTarget;
                            if (_lnkDirCache.Count > 200) _lnkDirCache.Clear();
                            _lnkDirCache[hoverPath] = lnkDir;
                        }
                        if (lnkDir != null)
                        {
                            hoverPath = lnkDir;
                            hoverIsDir = true;
                            lnkFolderTarget = true;
                        }
                    }
                }
                catch { }
            }

            string hoverFolder = (hoverPath != null && hoverIsDir) ? hoverPath : null;
            // 无面板时悬停文件（图片/文本）直接预览，受"文件预览"开关控制
            // 长按模式：按住左键就是要预览，不受拖拽会话抑制
            bool lpPreview = Config.LongPressFor(true);
            string hoverFile = (hoverPath != null && !hoverIsDir && (lpPreview || !_dragSessionActive) && _panels.All(p => p.Pinned)) ? hoverPath : null;
            // 长按维持：鼠标仍在原长按目标上 → 不抑制（面板/预览存活）；移到新目标 → 抑制（需新长按）
            if (folderSup && Config.LongPressFor(false))
            {
                var curPanel = _panels.FirstOrDefault(p => !p.Pinned);
                if (curPanel != null && hoverPath == curPanel.CurrentPath) folderSup = false;
            }
            if (previewSup && Config.LongPressFor(true) && _extHoverFile != null && hoverPath == _extHoverFile)
                previewSup = false;
            // 门控只拦各自功能：文件夹被拦不弹面板，预览被拦不弹预览（未拦的一方正常走）
            if (folderSup) hoverFolder = null;
            if (previewSup) hoverFile = null;
            // 空格预览与悬停预览并存：空格是键盘导航的主动开关，悬停是鼠标触发，
            // 两者服务不同输入方式，互不屏蔽（SpacePreviewEnabled 仅决定是否拦空格键）。
            // 桌面图标同样按触发区域判定：空格预览会画出中/大图标的触发带，
            // 鼠标悬停也必须从同一块区域触发，不能整块图标都算热区。
            bool iconTile = IsIconTile(hoverRect);
            // 中键快捷动作复用最新悬停目标/触发区（每个 tick 覆盖，非模态缓存）
            _lastTrigPath = hoverPath;
            _lastTrigRect = hoverRect;
            _lastTrigIcon = iconTile;
            // 触发区判定：列表看左右带、图标看四边带；两者共用文件夹/文件设置
            if (hoverFile != null)
            {
                bool lpActive = Config.LongPressFor(true) && Config.IsLeftDown();
                if (!lpActive && !InTriggerZone(hoverRect, mx, my, iconTile))
                    hoverFile = null;
            }
            if (hoverFolder != null)
            {
                bool lpActive = Config.LongPressFor(false) && Config.IsLeftDown();
                if (!lpActive && !InTriggerZone(hoverRect, mx, my, iconTile))
                    hoverFolder = null;
            }
            if (hoverPath != null && Config.HideTooltip) HideTooltips();
            if (hoverPath != _lastHoverPath)
            {
                _lastHoverPath = hoverPath;
                DebugLog("[hover] " + (hoverPath == null ? "null" : (hoverIsDir ? "DIR " : "FILE ") + hoverPath) + " @" + mx + "," + my);
            }
            if (hoverFile != null)
            {
                _extNullSince = DateTime.MinValue;
                if (hoverFile != _extHoverFile)
                {
                    // 指针没动却换了目标（切标签页、列表刷新）不是用户主动悬停，先不预览。
                    // 长按模式按住左键除外：按左键是用户主动操作。
                    // 目标持续稳定满 HoverDelay 也提交——缩略图视图下检测抖动时没有
                    // "mouseMoved + 目标稳定"对齐的 tick，纯按 mouseMoved 会永久 hold（issue #4）。
                    // 刷新/切标签式的目标乱跳会不断重置稳定起点，不会误触发
                    bool lpActive = Config.LongPressFor(true) && Config.IsLeftDown();
                    bool stable = _extCandidate == hoverFile
                        && (DateTime.UtcNow - _extCandidateStart).TotalMilliseconds >= Config.HoverDelayMs;
                    // 预览关闭复位后只认"指针移动"（或长按）为再次悬停；稳定计时不再放行，
                    // 否则残留目标会在关窗后靠 stable 自动重弹。
                    if (mouseMoved || lpActive || (stable && !_extNeedMove))
                    {
                        _extHoverFile = hoverFile;
                        _extCandidate = null;
                        _extNeedMove = false;
                        PopupForm.ScheduleFilePreview(hoverFile, new Point(mx, my), hoverRect);
                    }
                    else
                    {
                        if (_extCandidate != hoverFile) { _extCandidate = hoverFile; _extCandidateStart = DateTime.UtcNow; }
                        DebugLog("[preview] target changed w/o mouse move, hold: " + hoverFile);
                    }
                }
            }
            else if (_extHoverFile != null)
            {
                // 桌面/资源管理器直接悬停的文件预览不受"离开不关闭"影响：鼠标离开按 300ms 正常收起
                // UIA 偶发失效（如窗口激活瞬间检测不到行）不立即关预览：宽限 300ms
                if (_extNullSince == DateTime.MinValue) _extNullSince = DateTime.UtcNow;
                else if ((DateTime.UtcNow - _extNullSince).TotalMilliseconds > 300)
                {
                    _extHoverFile = null;
                    _extCandidate = null;
                    _extNullSince = DateTime.MinValue;
                    PopupForm.ScheduleExtPreviewClose(mx, my);
                }
            }

            if (hoverFolder == null)
            {
                MaybeClose();
                return;
            }

            _closeStart = DateTime.MinValue;
            if (hoverFolder != _hoverFolder)
            {
                // 长按模式按住左键属于用户主动操作，即使指针静止也允许触发
                bool lpActive = Config.LongPressFor(false) && Config.IsLeftDown();
                if (!mouseMoved && !lpActive)
                {
                    // 指针静止而坐标下的目标变了（切换 Explorer 标签页/目录、列表刷新），
                    // 这不是"用户把指针移上来"，不触发；但目标持续稳定满 HoverDelay 也提交
                    // （检测抖动时纯按 mouseMoved 会永久 hold，同文件预览分支，issue #4）
                    bool dirStable = _dirCandidate == hoverFolder
                        && (DateTime.UtcNow - _dirCandidateStart).TotalMilliseconds >= Config.HoverDelayMs;
                    if (dirStable)
                    {
                        _hoverFolder = hoverFolder;
                        _dirCandidate = null;
                        // 稳定计时已满 HoverDelay，回拨计时起点避免再等一轮
                        _hoverStart = DateTime.UtcNow - TimeSpan.FromMilliseconds(Config.HoverDelayMs);
                        DebugLog("[hover-dir] new target via stable hold " + hoverFolder);
                    }
                    else
                    {
                        if (_dirCandidate != hoverFolder) { _dirCandidate = hoverFolder; _dirCandidateStart = DateTime.UtcNow; }
                        DebugLog("[hover-dir] target changed w/o mouse move, hold: " + hoverFolder);
                        _hoverStart = DateTime.UtcNow;
                    }
                }
                else
                {
                    DebugLog("[hover-dir] new target " + hoverFolder);
                    _hoverFolder = hoverFolder;
                    _dirCandidate = null;
                    _hoverStart = DateTime.UtcNow;
                    return;
                }
            }

            if ((DateTime.UtcNow - _hoverStart).TotalMilliseconds >= (Config.LongPressFor(false) ? Config.LongPressDelayMs : Config.HoverDelayMs))
            {
                var nonPinned = _panels.Where(p => !p.Pinned).ToList();
                if (nonPinned.Count == 0 || nonPinned[0].CurrentPath != hoverFolder)
                {
                    DebugLog("[panel] opening " + hoverFolder);
                    foreach (var p in nonPinned) p.ClosePanel();
                    _panels.RemoveAll(p => !p.Pinned);
                    var p2 = new PopupForm(0, OpenSub, DropResolver, ScheduleCloseAfter);
                    p2.DialogHwnd = HoverSources.LastSource == "dialog" ? DialogSupport.ActiveDialog : IntPtr.Zero;
                    p2.TitleSuffix = lnkFolderTarget ? "lnk" : null;   // 快捷方式打开：标题名称后标出 lnk
                    if (p2.ShowPanel(hoverFolder, mx + Config.PopupOffset, my + Config.PopupOffset))
                    {
                        ShowHighlight(hoverRect, IsIconTile(hoverRect));
                        _panels.Add(p2);
                        p2.Show();
                        // 置顶开进 TopMost band；置顶关抬到普通窗口带最顶，避免被前台资源管理器盖住
                        if (Config.PanelTopMost)
                            NativeMethods.SetWindowPos(p2.Handle, NativeMethods.HWND_TOPMOST, 0, 0, 0, 0,
                                NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE);
                        else PopupForm.RaiseNormalBand(p2.Handle);
                        DebugLog("[panel] OPENED at " + p2.Left + "," + p2.Top + " size " + p2.Width + "x" + p2.Height
                            + " visible=" + p2.Visible + " topmost=" + p2.TopMost);
                        // 诊断：z 序在面板上方的窗口
                        var prev = NativeMethods.GetWindow(p2.Handle, NativeMethods.GW_HWNDPREV);
                        int cnt = 0;
                        while (prev != IntPtr.Zero && cnt < 4)
                        {
                            var sb = new System.Text.StringBuilder(256);
                            NativeMethods.GetWindowTextW(prev, sb, 256);
                            var cls = new System.Text.StringBuilder(256);
                            NativeMethods.GetClassNameW(prev, cls, 256);
                            DebugLog("[panel] above" + cnt + ": [" + sb + "] cls=" + cls);
                            prev = NativeMethods.GetWindow(prev, NativeMethods.GW_HWNDPREV);
                            cnt++;
                        }
                    }
                }
            }
        }

        // 检测桌面悬停的条目（目录或文件）；isDir 标识类型，主循环据此分流弹面板或文件预览
        // 资源管理器隐藏已知类型扩展名（.lnk/.url 等），UIA/ListView 拿到的是显示名，
        // 拼出的路径 File.Exists=false → 预览被拒。尝试补全：目录下唯一匹配 基名.* 才采用（避免歧义）
        internal static string ResolveHiddenExt(string full)
        {
            if (full == null) return null;
            if (File.Exists(full) || Directory.Exists(full)) return full;
            try
            {
                string dir = Path.GetDirectoryName(full), baseName = Path.GetFileName(full);
                if (string.IsNullOrEmpty(dir) || string.IsNullOrEmpty(baseName)) return full;
                var hits = Directory.GetFiles(dir, baseName + ".*");
                if (hits.Length == 1) return hits[0];
                // 公共桌面图标：用户桌面找不到时尝试 Public\Desktop
                if (!string.IsNullOrEmpty(_publicDesktopPath) && !string.Equals(dir, _publicDesktopPath, StringComparison.OrdinalIgnoreCase))
                {
                    var pubHits = Directory.GetFiles(_publicDesktopPath, baseName + ".*");
                    if (pubHits.Length == 1) return pubHits[0];
                }
            }
            catch { }
            return full;
        }

        private static string DetectDesktopItem(int mx, int my, out Rectangle rect, out bool isDir)
        {
            rect = Rectangle.Empty;
            isDir = false;
            var reader = EnsureReader();
            if (reader == null || _listview == IntPtr.Zero) return null;

            NativeMethods.RECT rc;
            NativeMethods.GetWindowRect(_listview, out rc);
            if (mx < rc.Left || mx > rc.Right || my < rc.Top || my > rc.Bottom) return null;

            int idx = reader.HitTest(mx, my);
            if (idx < 0) return null;

            string name = reader.GetItemText(idx);
            if (string.IsNullOrEmpty(name)) return null;

            string full = Path.Combine(_desktopPath, name);

            isDir = Directory.Exists(full);
            // 跨进程 LVM_GETITEMRECT 在桌面 SysListView32 上返回垃圾矩形（负坐标/负宽），
            // 触发区判定和高亮都依赖真实条目矩形，所以优先用 UIA 从光标取 ListItem 矩形。
            rect = ExplorerUia.GetListItemRectAt(mx, my);
            if (rect.IsEmpty || rect.Width < 8 || rect.Height < 8)
            {
                try
                {
                    Point p = reader.GetItemScreenPos(idx);
                    if (p.X >= 0 || p.Y >= 0) rect = new Rectangle(p.X, p.Y, Dpi.S(76), Dpi.S(76));
                }
                catch { }
            }
            return full;
        }

        // QuickLook 语义：取桌面当前键盘选中的图标（与鼠标位置无关）。
        // 名称用 LVM_GETNEXTITEM + LVM_GETITEMTEXT 读（可靠）；矩形改用 UIA 读——
        // 跨进程 LVM_GETITEMRECT 在桌面 SysListView32 上实测返回垃圾值（负坐标/0 尺寸）。
        private static string DetectDesktopSelectedItem(out Rectangle rect, out bool isDir)
        {
            rect = Rectangle.Empty;
            isDir = false;
            var reader = EnsureReader();
            if (reader == null || _listview == IntPtr.Zero) return null;
            int idx = reader.GetSelectedIndex();
            if (idx < 0) return null;
            string name = reader.GetItemText(idx);
            if (string.IsNullOrEmpty(name)) return null;

            // 矩形走 UIA：从桌面 ListView 拿当前焦点/选中项的 BoundingRectangle（屏幕坐标）
            try
            {
                Rectangle uiaRect;
                string uiaName = ExplorerUia.GetFocusedItem(_listview, out uiaRect);
                if (!uiaRect.IsEmpty) rect = uiaRect;
            }
            catch { }
            // UIA 拿不到时：LVM_GETITEMPOSITION 取图标左上角（跨进程 POINT 可靠），配桌面图标典型尺寸
            if (rect.IsEmpty)
            {
                try
                {
                    Point p = reader.GetItemScreenPos(idx);
                    if (p.X >= 0 || p.Y >= 0)
                        rect = new Rectangle(p.X, p.Y, Dpi.S(76), Dpi.S(76));
                }
                catch { }
            }
            // 最后兜底：项图标矩形（桌面环境下可能是垃圾值，仅在前面都失败时用）
            if (rect.IsEmpty || rect.Width <= 0 || rect.Height <= 0)
            {
                try
                {
                    Rectangle r = reader.GetItemRect(idx);
                    if (r.Width > 0 && r.Height > 0) rect = r;
                }
                catch { }
            }

            string full = Path.Combine(_desktopPath, name);
            if (!File.Exists(full) && !Directory.Exists(full))
                full = ResolveHiddenExt(full);
            if (!File.Exists(full) && !Directory.Exists(full)) return null;
            isDir = Directory.Exists(full);
            return full;
        }

        private static void MaybeClose()
        {
            // "离开不关闭"保护范围仅限：二级+子面板 或 面板内预览（用户在列表里展开的深层内容）；
            // 一级列表（含卡片弹出的文件列表）离开/切换照常关闭；桌面/资源管理器/卡片直接预览同样正常关闭
            if (Config.KeepOnLeave)
            {
                bool hasDeep = _panels.Any(p => !p.IsDisposed && !p.Pinned && p.Level >= 1);
                bool hasPv = _panels.Any(p => !p.IsDisposed && p.HasInnerPreview());
                if (hasDeep || hasPv) return;
            }
            // 拖拽进行中不启动关闭计时（保险：正常拖拽按着左键不会走到这，防消息时序竞态）
            if (_panels.Any(p => !p.IsDisposed && p.IsDragging)) return;
            // 拖拽会话（含从 Explorer/桌面拖出）同样不关闭：文件夹之间移动的间隙不能收走弹簧面板
            if (_dragSessionActive) return;
            // 空格 QuickLook 面板保持显示，不受鼠标离开的 close-delay 影响
            if (_panels.Any(p => IsSpacePanel(p))) { _closeStart = DateTime.MinValue; return; }
            if (_closeStart == DateTime.MinValue) _closeStart = DateTime.UtcNow;
            else if ((DateTime.UtcNow - _closeStart).TotalSeconds >= Config.CloseDelay)
            {
                DebugLog("[panel] close-delay fired (hover lost " + (DateTime.UtcNow - _closeStart).TotalMilliseconds.ToString("F0") + "ms ago)");
                CloseAll();
                _closeStart = DateTime.MinValue;
                _hoverFolder = null;
                _dirCandidate = null;
            }
        }

        private static RemoteReader EnsureReader()
        {
            var lv = GetDesktopListview();
            if (lv != _listview)
            {
                _listview = lv;
                if (_reader != null) _reader.Dispose();
                try { _reader = lv != IntPtr.Zero ? new RemoteReader(lv) : null; }
                catch (Exception ex) { _reader = null; Log("[错误] RemoteReader: " + ex.Message); }
            }
            return _reader;
        }

        // ===== 门控发现提示：门控开启而用户没按键直接悬停到条目约 1.5s，光标旁轻提示一次。
        // 提示后 5 分钟内不重复；鼠标移动即重计驻留。只在实际悬停到条目上才提示（桌面空白不打扰）=====
        private static DateTime _supDwellStart = DateTime.MinValue;
        private static Point _supDwellPos;
        private static bool _supDwellArmed;
        private static DateTime _gateHintAt = DateTime.MinValue;

        private static void MaybeGateHint(int mx, int my)
        {
            if (!Config.FolderGateEnabled && !Config.PreviewGateEnabled) { _supDwellStart = DateTime.MinValue; return; }
            if (!(Config.HoverSuppressed(false) || Config.HoverSuppressed(true))) { _supDwellStart = DateTime.MinValue; return; }
            var now = DateTime.UtcNow;
            if (_supDwellStart == DateTime.MinValue || mx != _supDwellPos.X || my != _supDwellPos.Y)
            {
                _supDwellStart = now; _supDwellPos = new Point(mx, my); _supDwellArmed = false;
                return;
            }
            if (_supDwellArmed || (now - _supDwellStart).TotalMilliseconds < 1500) return;
            if ((now - _gateHintAt).TotalMinutes < 5) return;
            _supDwellArmed = true;
            Rectangle hr; bool isDir;
            string p = null;
            if (NativeMethods.PointOnDesktop(mx, my))
                p = DetectDesktopItem(mx, my, out hr, out isDir);
            else if (Config.TcEnabled)
                p = TcSupport.DetectHoverItem(mx, my, out hr, out isDir);
            else if (Config.ExplorerEnabled)
                p = ExplorerSupport.DetectHoverItem(mx, my, out hr, out isDir);
            if (string.IsNullOrEmpty(p) && Config.ArkeEnabled)
                p = ArkeSupport.DetectHoverItem(mx, my, out hr, out isDir);
            if (string.IsNullOrEmpty(p) && Config.RustyFilesEnabled)
                p = RustyFilesSupport.DetectHoverItem(mx, my, out hr, out isDir);
            if (string.IsNullOrEmpty(p) && Config.PerchEnabled)
                p = PerchSupport.DetectHoverItem(mx, my, out hr, out isDir);
            if (string.IsNullOrEmpty(p)) return;
            _gateHintAt = now;
            int mods = Config.FolderGateEnabled ? Config.FolderGateMods : Config.PreviewGateMods;
            string modsText = Config.ModsLabel(mods);
            string hint = (mods & 8) != 0
                ? I18n.T("gate_hint_long")
                : string.Format(I18n.T("gate_hint"), modsText);
            Tips.Flash(hint, 1400);
            DebugLog("[gate] hint shown @ " + mx + "," + my + " target=" + p);
        }

        private static void OpenSub(PopupForm sender, int level, string path, int rowScreenY)
        {
            DebugLog("[cascade] OpenSub 子面板 level=" + (level + 1) + " path=" + path + " 当前面板数=" + _panels.Count);
            if (_subCloseTimer != null) { _subCloseTimer.Stop(); _subCloseTimer.Dispose(); _subCloseTimer = null; }
            CloseAfter(level);
            // 定位基准是触发悬停的面板（sender）。不能用 _panels[level]：level 是级联层级
            // 不是数组索引，pinned 面板占据索引 0 时 level 与索引错位
            if (sender == null || sender.IsDisposed || !sender.IsHandleCreated) { DebugLog("[cascade] OpenSub 中止：触发面板不存在 level=" + level); return; }
            // 下钻即父层休眠：关掉父层正开着的行预览（含音频），否则旧预览继续出声、
            // 且 TopMost 会盖在子面板上——跨层穿透的另一半
            sender.ClosePreviewIfAny();
            int x = sender.RightEdge() + Config.SubGap;
            int y = rowScreenY;
            // 右边缘放不下时改展开到父面板左侧，避免 ClampPos 钳回右侧与父面板重叠闪烁
            try { var _wa = Screen.GetWorkingArea(new Point(x, y)); if (x + sender.Width > _wa.Right) x = sender.Left - sender.Width - Config.SubGap; } catch { }
            var form = new PopupForm(level + 1, OpenSub, DropResolver, ScheduleCloseAfter);
            form.DialogHwnd = sender.DialogHwnd;   // 子面板沿用对话框上下文
            if (form.ShowPanel(path, x, y))
            {
                _panels.Add(form);
                form.Show();
                if (Config.PanelTopMost)
                    NativeMethods.SetWindowPos(form.Handle, NativeMethods.HWND_TOPMOST, 0, 0, 0, 0,
                        NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE);
                else PopupForm.RaiseNormalBand(form.Handle);
                sender.SetActiveDir(path);
                EntryListForm.RecordRecent(path);   // 历史 MRU 记录
                DebugLog("[cascade] 子面板已显示 level=" + (level + 1) + " at " + form.Left + "," + form.Top + " 面板总数=" + _panels.Count);
            }
            else
            {
                DebugLog("[cascade] ShowPanel 失败（目录读取失败？） path=" + path);
                form.Dispose();
            }
        }

        internal static void CloseAfter(int level)
        {
            // 按面板的 Level 属性关闭，不用数组索引：pinned 面板占据索引 0 时
            // 索引 > level 会把同层级的面板（如 pinned 面板后面新开的 level 0 列表）误当成深层级关掉
            int before = _panels.Count;
            for (int i = _panels.Count - 1; i >= 0; i--)
            {
                var p = _panels[i];
                if (p.Pinned || p.Level <= level) continue;
                _panels.RemoveAt(i);
                p.ClosePanel();
            }
            if (before != _panels.Count) DebugLog("[cascade] CloseAfter level=" + level + " 面板数 " + before + " -> " + _panels.Count);
            var parent = _panels.FirstOrDefault(p => p.Level == level && !p.IsDisposed);
            if (parent != null) parent.ClearActiveDir();
        }

        private static bool IsSpacePanel(PopupForm p)
        {
            return p != null && !p.IsDisposed && object.Equals(p.Tag, "space");
        }

        private static void CloseAll()
        {
            // 空格 QuickLook 面板（Tag=="space"）与 pinned 一样豁免自动关闭
            var toClose = _panels.Where(p => !p.Pinned && !IsSpacePanel(p)).ToList();
            var toKeep = _panels.Where(p => p.Pinned || IsSpacePanel(p)).Where(p => !p.IsDisposed).ToList();   // 已销毁的面板不留作僵尸
            DebugLog("[cascade] CloseAll 关闭面板 close=" + toClose.Count + " keep(pinned/space)=" + toKeep.Count
                     + (toKeep.Count > 0 ? " [" + string.Join(";", toKeep.Select(p => "L" + p.Level)) + "]" : ""));
            // 只在确实关掉文件夹面板时清高亮；纯文件预览（无面板）时 hoverFolder=null 也会走到
            // MaybeClose→CloseAll，此时不能清掉文件预览刚点亮的源条目热区指示。
            if (toClose.Count > 0) HideHighlight();
            if (_subCloseTimer != null) { _subCloseTimer.Stop(); _subCloseTimer.Dispose(); _subCloseTimer = null; }
            foreach (var p in toClose) p.ClosePanel();
            _panels.Clear();
            _panels.AddRange(toKeep);
            MaybeTrimMemory();
        }

        // ===== 历史/收藏文件夹入口 =====
        internal static SynchronizationContext UiSyncContext;
        private static EntryListForm _entryListForm;
        private static string _entryFontColSig;   // 收藏面板字体/列宽签名，变化时即时重建
        private static System.Windows.Forms.Timer _entryTimer;
        private static bool HitEntryRect(int x, int y, int w, int h, int mx, int my)
        {
            return w >= 5 && h >= 5 && mx >= x && mx < x + w && my >= y && my < y + h;
        }
        private static EntryIndicatorForm _entryIndicator;
        private static EntryCardForm _entryCardForm;   // 折叠后的常驻卡片
        private static DateTime _lastExplorerPathAt;   // 前台 Explorer 路径轮询节流

        // 窗口边角风格切换 → 重刷存活窗口的 DWM 圆角偏好并重画描边（新弹出的窗口自动用新风格）
        internal static void RefreshWindowCorners()
        {
            foreach (var p in _panels)
            {
                if (p.IsDisposed || !p.IsHandleCreated) continue;
                Win11.Apply(p.Handle, Config.IsDark, Config.Border);
                Win11.RemoveNcBorder(p.Handle);
                Win11.RefreshNc(p.Handle);   // 重跑 NCCALCSIZE（描边环增减）并整帧重画
                p.Invalidate(true);
            }
            foreach (var c in _pinCards)
            {
                if (c.IsDisposed || !c.IsHandleCreated) continue;
                Win11.Apply(c.Handle, Config.IsDark, Config.Border);
                Win11.ForceSquareCorners(c.Handle);   // 卡片始终直角，不跟随圆角模式
                c.Invalidate(true);
            }
            EntryListForm.NotifyChanged();
            if (_entryListForm != null && !_entryListForm.IsDisposed && _entryListForm.IsHandleCreated)
                Win11.RefreshNc(_entryListForm.Handle);
        }

        // 刷新所有桌面卡片配色（设置面板编辑卡片配色后即改即生效）
        internal static void RefreshAllCards()
        {
            foreach (var c in _pinCards)
            {
                if (c.IsDisposed || !c.IsHandleCreated) continue;
                c.ApplyPalette();
                c.Invalidate(true);
            }
            if (_entryCardForm != null && !_entryCardForm.IsDisposed && _entryCardForm.IsHandleCreated)
                _entryCardForm.ApplyPalette();
        }

        // 设置面板即改即生效：统一落盘 + 桌面色块/托盘文案刷新，按需重注册热键、刷新存活面板
        private static ToolStripMenuItem _trayExplorerItem;
        private static ToolStripMenuItem _trayPreviewItem;

        internal static void ApplySettingsLive(bool hotkeys, bool panels)
        {
            Config.Save();
            ListBgPainter.Invalidate();
            UpdateEntryIndicator();
            // 设置窗改了 Explorer 悬停 / 文件预览 → 托盘勾选态跟上（程序化赋值触发
            // CheckedChanged 把同值写回 Config，无副作用）
            if (_trayExplorerItem != null) _trayExplorerItem.Checked = Config.ExplorerEnabled;
            if (_trayPreviewItem != null) _trayPreviewItem.Checked = Config.PreviewFiles;
            if (hotkeys && _hotkey != null)
            {
                _hotkey.ReRegisterCard();
                _hotkey.ReRegisterEntry();
                bool ok = _hotkey.ReRegister();
                // 仅注册失败需要提示（成功无感）
                if (!ok && (Config.HotkeyEnabled || Config.CardHotkeyEnabled || Config.EntryHotkeyEnabled))
                    MessageBox.Show(I18n.T("hotkey_reg_fail"), I18n.T("settings"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            if (panels)
            {
                // 排序/行布局变化 → 立即应用到所有存活面板（含级联子面板）
                foreach (var p in _panels) { if (!p.IsDisposed) p.RefreshPanel(); }
            }
            PopupForm.RefreshPreviewInfoBars();   // 信息+操作栏开关/语言切换即时生效
            // 收藏面板字体或列宽设定变化 → 清字体缓存并按新配置重建（仅面板存活时）
            string sig = Config.UiFontName + "|" + Config.UiFontSize + "|" + Config.ListFontOverrides
                + "|" + Config.ListItemFontName + "|" + Config.ListItemFontSize
                + "|" + Config.ListMetaFontName + "|" + Config.ListMetaFontSize
                + "|" + Config.ListHintFontName + "|" + Config.ListHintFontSize
                + "|" + Config.ListTitleFontName + "|" + Config.ListTitleFontSize
                + "|" + Config.ListChipFontName + "|" + Config.ListChipFontSize
                + "|" + Config.EntryColW;
            if (sig != _entryFontColSig)
            {
                _entryFontColSig = sig;
                if (_entryListForm != null && !_entryListForm.IsDisposed)
                    _entryListForm.ApplyFontAndColumnChange();
            }
        }

        // 触发区域有效 → 桌面显示/更新穿透色块；无效（w<5）→ 移除
        internal static void UpdateEntryIndicator()
        {
            UpdateEntryIndicator(new Rectangle(Config.EntryRectX, Config.EntryRectY, Config.EntryRectW, Config.EntryRectH), Config.EntryRectColor);
        }

        // 带暂存值的重载：设置面板里区域/颜色未确定前，桌面色块先按暂存值实时预览（取消时按 Config 还原）
        internal static void UpdateEntryIndicator(Rectangle rect, int argb)
        {
            ApplyIndicator(ref _entryIndicator, rect, argb);
        }

        private static void ApplyIndicator(ref EntryIndicatorForm indicator, Rectangle rect, int argb)
        {
            bool valid = rect.Width >= 5 && rect.Height >= 5;
            if (!valid)
            {
                if (indicator != null)
                {
                    try { indicator.Close(); indicator.Dispose(); } catch { }
                    indicator = null;
                }
                return;
            }
            if (indicator == null || indicator.IsDisposed)
            {
                indicator = new EntryIndicatorForm();
                indicator.Show();
            }
            indicator.Apply(rect, argb);
        }

        private static EntryIndicatorForm _pauseIndicator;

        // 暂停触控区的桌面标识块：双色表达悬停开关状态——绿色=悬停启用、红色=已暂停，
        // 与触发区蓝色块区分；状态切换（托盘/热键/驻留触控区）时由 ToggleHoverEnabled 刷新
        internal static void UpdatePauseIndicator()
        {
            bool active = Config.PauseRectW >= 5 && Config.PauseRectH >= 5;
            if (!active)
            {
                if (_pauseIndicator != null)
                {
                    try { _pauseIndicator.Close(); _pauseIndicator.Dispose(); } catch { }
                    _pauseIndicator = null;
                }
                return;
            }
            if (_pauseIndicator == null || _pauseIndicator.IsDisposed)
            {
                _pauseIndicator = new EntryIndicatorForm();
                _pauseIndicator.Show();
            }
            int argb = _hoverEnabled ? 0x283BBE6B : 0x28D05555;
            _pauseIndicator.Apply(new Rectangle(Config.PauseRectX, Config.PauseRectY, Config.PauseRectW, Config.PauseRectH), argb);
        }

        // 弹出 收藏·历史 列表（触发区域悬停 / 全局热键 / 拖拽进入）
        internal static void ShowEntryList(int x, int y)
        {
            ShowEntryList(x, y, false, EntryListMode.FavoritesOnly);
        }

        // 强制把窗口带到前台并激活：HE 常驻后台，直接 SetForegroundWindow 会被前台锁拒绝，
        // 借 AttachThreadInput 挂到前台线程的输入队列再激活（绕过前台锁的经典做法）
        internal static void ForceForeground(IntPtr h)
        {
            try
            {
                IntPtr fg = NativeMethods.GetForegroundWindow();
                uint fgThread = 0;
                if (fg != IntPtr.Zero) NativeMethods.GetWindowThreadProcessId(fg, out fgThread);
                uint cur = NativeMethods.GetCurrentThreadId();
                bool attached = false;
                if (fgThread != 0 && fgThread != cur) attached = NativeMethods.AttachThreadInput(cur, fgThread, true);
                try
                {
                    NativeMethods.SetForegroundWindow(h);
                    NativeMethods.SetWindowPos(h, NativeMethods.HWND_TOP, 0, 0, 0, 0,
                        NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOMOVE);
                }
                finally
                {
                    if (attached) NativeMethods.AttachThreadInput(cur, fgThread, false);
                }
            }
            catch { }
        }

        // underCursor=true（快捷键弹出）：列表水平居中于光标、主体在鼠标下方，光标压进顶部
        internal static void ShowEntryList(int x, int y, bool underCursor)
        {
            ShowEntryList(x, y, underCursor, EntryListMode.FavoritesOnly);
        }

        // 历史·收藏分离后的统一入口：mode 决定列表内容（合并模式仅作兼容保留）
        // 标题带（表头 26px 拖动区）——光标在列表外会被离开判定在关闭延迟后收起
        internal static void ShowEntryList(int x, int y, bool underCursor, EntryListMode mode)
        {
            CloseEntryList();
            // 面板行拖出进行中：保留源面板（保 GiveFeedback 光标反馈），只弹列表；
            // 拖放结束后鼠标不在面板上，按正常悬停逻辑收起。无拖拽时照常清场避免叠窗
            if (!_panels.Any(p => !p.IsDisposed && p.IsDragging)) CloseAll();
            EntryListForm f;
            try
            {
                f = new EntryListForm(OpenFolderInExplorer, mode);
            }
            catch (Exception ex) { DebugLog("[entry] construct fail: " + ex + "\n" + ex.StackTrace); return; }
            // 文件对话框仍开着时，从历史·收藏选中的条目填入对话框，而不是打开文件/文件夹。
            // ResolveActiveDialog 会在首次打开、尚未点过任何文件时从前台窗口探测对话框
            IntPtr dlgHwnd = DialogSupport.ResolveActiveDialog();
            if (dlgHwnd != IntPtr.Zero)
            {
                f.DialogHwnd = dlgHwnd;
                f.RefreshDialogTitle();
            }
            _entryListForm = f;
            try
            {
                if (underCursor)
                {
                    x -= f.Width / 2;
                    y -= 20;   // 落在标题带内，避开首行的行悬停延时
                }
                var wa = Screen.GetWorkingArea(new Point(x, y));
                if (x + f.Width > wa.Right - 8) x = wa.Right - f.Width - 8;
                if (y + f.Height > wa.Bottom - 8) y = wa.Bottom - f.Height - 8;
                x = Math.Max(x, wa.Left + 4);
                y = Math.Max(y, wa.Top + 4);
            }
            catch { }
            f.Location = new Point(x, y);
            f.Show();
            // 仅在置顶开启时进 TopMost band：关闭置顶（记住状态）后固定面板不再被强推到所有窗口之上
            if (f.TopMost)
            {
                NativeMethods.SetWindowPos(f.Handle, NativeMethods.HWND_TOPMOST, 0, 0, 0, 0,
                    NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOACTIVATE);
            }
            else
            {
                // 非置顶：HE 是后台进程，仅 Show() 的新窗口常被压在其他软件下方。
                // 先提升到普通窗口带顶部；主动触发（热键/卡片点击）再强制激活拿焦点，
                // 悬停触发只提升不抢焦点，避免打断正在打字的前台程序。
                NativeMethods.SetWindowPos(f.Handle, NativeMethods.HWND_TOP, 0, 0, 0, 0,
                    NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOMOVE);
                if (underCursor) ForceForeground(f.Handle);
            }
            _entryArmed = true;   // 主动弹出（热键/卡片点击/区域悬停）= 新会话，恢复正常武装语义
            DebugLog("[entry] list shown at " + x + "," + y);
        }

        internal static void CloseEntryList()
        {
            if (_entryTimer != null) { _entryTimer.Stop(); _entryTimer.Dispose(); _entryTimer = null; }
            if (_entryListForm != null)
            {
                try { _entryListForm.Close(); _entryListForm.Dispose(); } catch { }
                _entryListForm = null;
            }
        }

        // 列表折叠为桌面卡片：列表关闭，卡片常驻（悬停/点击再弹列表）
        internal static void CollapseEntryToCard(int x, int y)
        {
            CloseEntryList();
            if (_entryCardForm == null || _entryCardForm.IsDisposed)
            {
                _entryCardForm = new EntryCardForm(x, y);
                _entryCardForm.Show();
                DebugLog("[entry] collapsed to card at " + x + "," + y);
            }
            else
            {
                _entryCardForm.Location = new Point(x, y);
            }
        }

        internal static bool EntryCardContainsCursor()
        {
            return _entryCardForm != null && !_entryCardForm.IsDisposed && _entryCardForm.Visible
                && _entryCardForm.RectangleToScreen(_entryCardForm.ClientRectangle).Contains(Cursor.Position);
        }

        internal static void CloseEntrySubList()
        {
            var subs = _panels.Where(p => !p.IsDisposed && !p.Pinned &&
                string.Equals(p.Tag as string, "EntrySubList", StringComparison.Ordinal)).ToList();
            foreach (var p in subs) p.ClosePanel();
            _panels.RemoveAll(p => subs.Contains(p));
        }

        // 入口列表行悬停：行右侧弹该文件夹的级联子列表（不记 MRU，避免悬停致列表重排跳动）
        internal static void ShowEntrySubList(Point rowRightTop, string path, Rectangle? anchor = null)
        {
            if (string.IsNullOrEmpty(path) || !Directory.Exists(path)) return;
            var exist = _panels.FirstOrDefault(p => !p.IsDisposed && !p.Pinned && p.Level == 0);
            if (exist != null && exist.CurrentPath == path) return;
            // 拖拽源面板（行拖出进行中）不能关：关掉会 Dispose 正在 DoDragDrop 的行，中断拖放
            //（与 ShowEntryList 的清场豁免同一语义）
            var nonPinned = _panels.Where(p => !p.Pinned && !p.IsDragging).ToList();
            foreach (var p in nonPinned) p.ClosePanel();
            _panels.RemoveAll(p => !p.Pinned && !p.IsDragging);
            var p2 = new PopupForm(0, OpenSub, DropResolver, ScheduleCloseAfter);
            p2.Tag = "EntrySubList";
            if (p2.ShowPanel(path, rowRightTop.X + 12, rowRightTop.Y - 4))
            {
                if (anchor.HasValue && !anchor.Value.IsEmpty)
                {
                    // 收藏行悬停：贴着该行右缘定位（空间不足翻到左侧），而不是跳到整个列表窗口外
                    var ar = anchor.Value;
                    var wa = Screen.FromRectangle(ar).WorkingArea;
                    // 图标模式已由 _fnAdjacentColumnPos 算好相邻列位置（rowRightTop），不再无条件贴行右缘盖住相邻列
                    int x = rowRightTop.X, y = rowRightTop.Y;
                    if (x + p2.Width > wa.Right) x = ar.Left - p2.Width - Dpi.S(8);
                    if (x < wa.Left)
                        x = Math.Max(wa.Left + 4, Math.Min(ar.Right + Dpi.S(8), wa.Right - p2.Width - 4));
                    if (y + p2.Height > wa.Bottom) y = wa.Bottom - p2.Height - 4;
                    if (y < wa.Top) y = wa.Top + 4;
                    p2.Location = new Point(x, y);
                }
                else if (_entryListForm != null && !_entryListForm.IsDisposed && _entryListForm.Visible)
                {
                // 旧行为：优先显示在收藏·历史列表右侧，并与列表保持一个明显的间隙；
                // 只有右侧空间确实不够时才翻到列表左侧，两侧都放不下再退到列表下方。
                    var er = _entryListForm.Bounds;
                    var wa = Screen.FromRectangle(er).WorkingArea;
                    int gap = Dpi.S(12);
                    int rightX = er.Right + gap;
                    if (rightX + p2.Width <= wa.Right)
                    {
                        // 右侧有空间：贴着列表右缘 + 间隙，避免与列表重叠
                        p2.Location = new Point(rightX, p2.Top);
                    }
                    else
                    {
                        int leftX = er.Left - p2.Width - gap;
                        if (leftX >= wa.Left) p2.Location = new Point(leftX, p2.Top);
                        else if (p2.Bottom + p2.Height <= wa.Bottom)
                            p2.Location = new Point(Math.Max(wa.Left + 4, Math.Min(p2.Left, wa.Right - p2.Width - 4)), er.Bottom + 8);
                    }
                }
                _panels.Add(p2);
                p2.Show();
                DebugLog("[entry] sub-list opened " + path);
            }
            else p2.Dispose();
        }

        // 收藏·历史列表行拖放：文件复制（默认）/移动（Shift）到目标文件夹
        // 每文件独立后台任务（与文件列表行拖放同模式：UniqueDest 重名避让 + Beep + 刷新受影响面板）
        internal static void DropFilesIntoEntryFolder(string folder, string[] files, bool move)
        {
            if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder) || files == null || files.Length == 0) return;
            DebugLog("[entry-drop] folder=" + folder + " move=" + move + " files=" + string.Join(";", files));
            foreach (var src0 in files)
            {
                var src = src0;
                if (string.IsNullOrEmpty(src) || (!File.Exists(src) && !Directory.Exists(src))) continue;
                Task.Run(() =>
                {
                    try
                    {
                        string dst = PopupForm.UniqueDest(src, folder);
                        if (dst == src) { DebugLog("[entry-drop-skip] same path " + src); return; }
                        if (Directory.Exists(src)) { if (move) Directory.Move(src, dst); else PopupForm.CopyDir(src, dst); }
                        else { if (move) File.Move(src, dst); else File.Copy(src, dst); }
                        DebugLog("[entry-drop-ok] " + src + " -> " + dst);
                        var cur = _entryListForm;
                        if (cur != null && !cur.IsDisposed)
                            cur.BeginInvoke((MethodInvoker)delegate
                            {
                                try { System.Media.SystemSounds.Beep.Play(); } catch { }
                                RefreshPanelsShowing(move ? Path.GetDirectoryName(src) : null, folder);
                            });
                    }
                    catch (Exception ex) { DebugLog("[entry-drop-fail] " + src + " -> " + folder + " : " + ex.Message); }
                });
            }
        }

        // 用设置中的外部文件管理器打开文件夹（高级与集成 → 文件管理器路径）。
        // 留空或启动失败回退系统默认（资源管理器）。args 传额外参数（如 explorer 的 /select）。
        internal static void OpenFolderExternal(string dir, string args = null)
        {
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return;
            string fm = (Config.FileManagerPath ?? "").Trim();
            if (fm.Length > 0 && File.Exists(fm))
            {
                try
                {
                    var psi = new System.Diagnostics.ProcessStartInfo(fm)
                    {
                        UseShellExecute = true,
                        Arguments = (args != null ? args + " " : "") + "\"" + dir + "\"",
                        WorkingDirectory = System.IO.Path.GetDirectoryName(fm) ?? ""
                    };
                    System.Diagnostics.Process.Start(psi);
                    DebugLog("[fm] " + fm + " " + args + " " + dir);
                    return;
                }
                catch (Exception ex) { DebugLog("[fm] launch fail " + fm + " " + ex.Message); }
            }
            try
            {
                if (args != null) System.Diagnostics.Process.Start("explorer.exe", args + ",\"" + dir + "\"");
                else System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(dir) { UseShellExecute = true });
            }
            catch (Exception ex) { DebugLog("[fm] explorer open fail " + dir + " " + ex.Message); }
        }

        // 收藏·历史列表点击：用资源管理器打开文件夹（不再展开 HoverExplorer 级联列表）
        internal static void OpenFolderInExplorer(string path, Point pt)
        {
            if (string.IsNullOrEmpty(path) || !Directory.Exists(path)) return;
            _entryArmed = false;   // 解除区域/卡片悬停武装：须鼠标离开后再进入才重弹列表
            // 关掉行悬停弹出的子列表（未固定面板），避免残留在屏幕上盖住刚打开的 Explorer
            var nonPinned = _panels.Where(p => !p.Pinned).ToList();
            foreach (var p in nonPinned) p.ClosePanel();
            _panels.RemoveAll(p => !p.Pinned);
            OpenFolderExternal(path);
            EntryListForm.RecordRecent(path);
            DebugLog("[entry] folder explorer-opened " + path);
        }

        // 从入口列表点击展开某文件夹的级联列表
        internal static void ShowFolderListAt(string path, Point pt)
        {
            if (string.IsNullOrEmpty(path) || !Directory.Exists(path)) return;
            var nonPinned = _panels.Where(p => !p.Pinned).ToList();
            foreach (var p in nonPinned) p.ClosePanel();
            _panels.RemoveAll(p => !p.Pinned);
            var p2 = new PopupForm(0, OpenSub, DropResolver, ScheduleCloseAfter);
            if (p2.ShowPanel(path, pt.X, pt.Y))
            {
                _panels.Add(p2);
                p2.Show();
                EntryListForm.RecordRecent(path);
                DebugLog("[entry] folder opened " + path);
            }
            else p2.Dispose();
        }

        // 是否已显示某文件夹的悬停列表（☰ 定位按钮防重复触发用）
        internal static bool FolderListShowing(string dir)
        {
            if (string.IsNullOrEmpty(dir)) return false;
            return _panels.Any(p => !p.IsDisposed && p.Visible
                && string.Equals(p.CurrentPath, dir, StringComparison.OrdinalIgnoreCase));
        }

        // 预览窗"定位"按钮：打开预览文件所在文件夹的列表，并选中+滚动到该文件行。
        // 视频预览不随 ClosePanel 关闭（转独立窗），新列表贴着预览窗左侧弹出
        internal static void ShowFolderListAndLocate(string file, PreviewForm pv)
        {
            if (string.IsNullOrEmpty(file) || !File.Exists(file)) return;
            if (pv == null || pv.IsDisposed) return;
            string dir;
            try { dir = Path.GetDirectoryName(file); } catch { return; }
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return;
            // 先把预览窗从所属面板/独立注册表上摘下：防止下面的 ClosePanel 把它一并关掉
            PopupForm.DetachPreview(pv);
            var nonPinned = _panels.Where(p => !p.Pinned).ToList();
            foreach (var p in nonPinned) p.ClosePanel();
            _panels.RemoveAll(p => !p.Pinned);
            var p2 = new PopupForm(0, OpenSub, DropResolver, ScheduleCloseAfter);
            if (p2.ShowPanel(dir, pv.Left, pv.Top))
            {
                var wa = Screen.FromControl(pv).WorkingArea;
                int x = pv.Left - p2.Width - Dpi.S(8);
                if (x < wa.Left) x = Math.Min(pv.Right + Dpi.S(8), wa.Right - p2.Width);
                if (x < wa.Left) x = wa.Left + Dpi.S(4);
                int y = Math.Max(wa.Top + Dpi.S(4), Math.Min(pv.Top, wa.Bottom - p2.Height - Dpi.S(4)));
                p2.Location = new Point(x, y);
                _panels.Add(p2);
                p2.Show();
                // 接管预览窗为该面板的内嵌预览：面板悬停面包含预览窗 → 鼠标留在预览窗上列表不会自动关闭
                p2.AdoptPreviewForm(pv);
                p2.LocateFile(file);
                DebugLog("[preview-locate] open " + dir + " locate " + file);
            }
            else p2.Dispose();
        }

        // 卡片触发的列表/预览窗定位：贴卡片右侧（放不下翻左侧），纵向与卡片顶对齐并钳进工作区，
        // 尽量不覆盖卡片本体——列表/预览非置顶时会被卡片压住干扰视觉
        internal static void PositionBesideCard(Form f, HoverExplorer.PinCardForm card)
        {
            if (f == null || f.IsDisposed || card == null || card.IsDisposed) return;
            var wa = Screen.FromControl(card).WorkingArea;
            int gap = Dpi.S(8);
            int x = card.Right + gap;
            if (x + f.Width > wa.Right) x = card.Left - f.Width - gap;   // 右侧放不下翻左侧
            if (x < wa.Left || x + f.Width > wa.Right)
                x = Math.Max(wa.Left + 4, Math.Min(card.Right + gap, wa.Right - f.Width - 4));   // 两侧都放不下：贴右缘
            int y = card.Top;
            if (y + f.Height > wa.Bottom) y = wa.Bottom - f.Height - 4;
            if (y < wa.Top) y = wa.Top + 4;
            f.Location = new Point(x, y);
        }

        // 文件夹卡片徽章悬停：弹出该文件夹的列表（贴卡片右侧/左侧，不覆盖卡片）
        internal static void ShowCardFolderList(HoverExplorer.PinCardForm card, string path)
        {
            if (card == null || card.IsDisposed || string.IsNullOrEmpty(path) || !Directory.Exists(path)) return;
            var exist = _panels.FirstOrDefault(p => !p.IsDisposed && !p.Pinned && p.Level == 0);
            if (exist != null && exist.CurrentPath == path) return;   // 已开着同目录列表
            var nonPinned = _panels.Where(p => !p.Pinned).ToList();
            foreach (var p in nonPinned) p.ClosePanel();
            _panels.RemoveAll(p => !p.Pinned);
            var p2 = new PopupForm(0, OpenSub, DropResolver, ScheduleCloseAfter);
            if (p2.ShowPanel(path, card.Right + Dpi.S(8), card.Top))
            {
                PositionBesideCard(p2, card);
                _panels.Add(p2);
                p2.Show();
                EntryListForm.RecordRecent(path);
                DebugLog("[card-panel] OPENED " + path + " at " + p2.Left + "," + p2.Top);
            }
            else
            {
                p2.Dispose();
            }
        }

        private static DateTime _lastTrim;
        private static void MaybeTrimMemory()
        {
            var now = DateTime.UtcNow;
            if ((now - _lastTrim).TotalSeconds < 10) return;
            _lastTrim = now;
            GC.Collect(0, GCCollectionMode.Optimized, false);
            try { NativeMethods.SetProcessWorkingSetSize(Process.GetCurrentProcess().Handle, -1, -1); } catch { }
        }

        private static HighlightOverlay _highlight;

        // 中/大图标 tile 的"图标区(顶部)"高度：原型 icons.html 的 t 模式（图标占 tile 主体，
        // 约 0.62；下方是文件名标签）。触发判定与高亮指示共用，保证热区一致。
        internal static int IconZoneHeight(Rectangle r)
        {
            return (int)Math.Min(r.Height, Math.Max(Dpi.S(14), Math.Min(r.Width, r.Height) * 0.62f));
        }

        // 图标视图左右缘热区宽度：配置优先（px/% 由 IconTriggerUnit 决定）；0=自动（图标区短边的 1/4）
        internal static int IconBandWidth(Rectangle r)
        {
            int auto = (int)Math.Max(Dpi.S(10), Math.Min(r.Width, r.Height) * 0.25f);
            int w = Config.IconTriggerWidth > 0
                ? Config.EdgeBandPx(r.Width, Config.IconTriggerWidth, Config.IconTriggerUnit, 2)
                : auto;
            return Math.Max(Dpi.S(8), Math.Min(w, Math.Max(Dpi.S(8), r.Width / 2)));
        }

        // 图标视图"上（图标区）"热区：默认是与图标区等高的正方形并水平居中，
        // 不再横跨整个格子（大图标下格子含文件名标签，横跨会显示到图标之外）
        internal static Rectangle IconZoneRect(Rectangle r)
        {
            int topH = IconZoneHeight(r);
            int zw = Config.IconTriggerWidth > 0
                ? Math.Min(r.Width, Config.EdgeBandPx(r.Width, Config.IconTriggerWidth, Config.IconTriggerUnit, 2))
                : Math.Min(r.Width, topH);
            zw = Math.Max(Dpi.S(8), zw);
            return new Rectangle(r.Left + (r.Width - zw) / 2, r.Top, zw, topH);
        }

        // 图标视图左/右缘热区：宽度按 IconBandWidth，纵向只占图标区（不含下方文件名标签）
        internal static Rectangle IconSideRect(Rectangle r, bool right)
        {
            int topH = IconZoneHeight(r);
            int ib = IconBandWidth(r);
            if (ib > r.Width) ib = r.Width;
            return new Rectangle(right ? r.Right - ib : r.Left, r.Top, ib, topH);
        }

        // 中/大图标 tile（含文件名标签、明显更高）判定；详细信息行只有 20-30px 高，
        // 即便名称很短也不能按图标 tile 处理，否则会误用图标视图的触发设置。
        internal static bool IsIconTile(Rectangle r)
        {
            return !r.IsEmpty && r.Height >= Dpi.S(40) && r.Width < r.Height * 3;
        }

        // 触发区=两条边界线之间的区域。数值语义是"边界位置"（从条目左/上侧量起），
        // 不是"非触发区宽度"：列表 右=60px 表示触发区终点在距左边 60px 处（宽 60px），
        // 名称再短也至少整条目可触发；图标同理，左/右量横轴、上/下量纵轴。
        // 0 = 该侧取条目边缘（左/上=来自边缘 0，右/下=贴条目右/下边）。
        // 命中与高亮共用本函数，保证“画到哪里就从哪里触发”。
        internal static Rectangle InnerRect(Rectangle r, bool iconTile)
        {
            int l, t, rr, b;
            if (iconTile)
            {
                l = Config.TrigIconLeft; t = Config.TrigIconTop;
                rr = Config.TrigIconRight; b = Config.TrigIconBottom;
            }
            else
            {
                l = Config.TrigListLeft; rr = Config.TrigListRight; t = 0; b = 0;
            }
            int unit = iconTile ? Config.TrigUnitIcon : Config.TrigUnitList;
            int leftB, rightB, topB, bottomB;

            if (iconTile && unit == 1)
            {
                // px 数值来自设置面板的参考条目尺寸。大图标、中图标、桌面图标的
                // 真实 tile 宽高不同，直接把 96px 当绝对坐标会被 clamp 成竖条；
                // 这里还原“触发区尺寸 + 靠哪条边”，让同一设置跨视图保持一致。
                int refW = Math.Max(1, Config.TrigIconRefW);
                int refH = Math.Max(1, Config.TrigIconRefH);
                int rightEdge = rr > 0 ? rr : refW;
                int bottomEdge = b > 0 ? b : refH;
                int zoneW = Math.Max(1, rightEdge - l);
                int zoneH = Math.Max(1, bottomEdge - t);
                int wpx = Math.Min(r.Width, Math.Max(1, Dpi.S(zoneW)));
                int hpx = Math.Min(r.Height, Math.Max(1, Dpi.S(zoneH)));

                // 右/下边界离参考条目边缘更近 → 贴右/下并保持原间距；否则贴左/上。
                if (refW - rightEdge < l)
                {
                    int gap = Dpi.S(Math.Max(0, refW - rightEdge));
                    rightB = r.Right - gap;
                    leftB = rightB - wpx;
                }
                else
                {
                    leftB = r.Left + Dpi.S(l);
                    rightB = leftB + wpx;
                }
                if (refH - bottomEdge < t)
                {
                    int gap = Dpi.S(Math.Max(0, refH - bottomEdge));
                    bottomB = r.Bottom - gap;
                    topB = bottomB - hpx;
                }
                else
                {
                    topB = r.Top + Dpi.S(t);
                    bottomB = topB + hpx;
                }

                if (leftB < r.Left) { leftB = r.Left; rightB = Math.Min(r.Right, leftB + wpx); }
                if (rightB > r.Right) { rightB = r.Right; leftB = Math.Max(r.Left, rightB - wpx); }
                if (topB < r.Top) { topB = r.Top; bottomB = Math.Min(r.Bottom, topB + hpx); }
                if (bottomB > r.Bottom) { bottomB = r.Bottom; topB = Math.Max(r.Top, bottomB - hpx); }
            }
            else
            {
                leftB = r.Left + Config.TriggerPx(r.Width, l, unit);
                rightB = rr > 0 ? r.Left + Config.TriggerPx(r.Width, rr, unit) : r.Right;
                topB = r.Top + Config.TriggerPx(r.Height, t, unit);
                bottomB = b > 0 ? r.Top + Config.TriggerPx(r.Height, b, unit) : r.Bottom;
                if (rightB > r.Right) rightB = r.Right;
                if (bottomB > r.Bottom) bottomB = r.Bottom;
            }
            // 手工改配置导致边界交叉时退回整条目，避免整块区域都无法触发
            if (rightB <= leftB || bottomB <= topB) return r;
            return new Rectangle(leftB, topB, rightB - leftB, bottomB - topB);
        }

        internal static bool TriggersOff(bool iconTile)
        {
            return iconTile
                ? Config.TrigIconLeft <= 0 && Config.TrigIconTop <= 0 && Config.TrigIconRight <= 0 && Config.TrigIconBottom <= 0
                : Config.TrigListLeft <= 0 && Config.TrigListRight <= 0;
        }

        // 指针是否落在内缩触发区内；全部为 0 时整条目触发
        internal static bool InTriggerZone(Rectangle r, int px, int py, bool iconTile)
        {
            if (r.IsEmpty) return true;
            if (TriggersOff(iconTile)) return true;
            Rectangle z = InnerRect(r, iconTile);
            return !z.IsEmpty && px >= z.Left && px < z.Right && py >= z.Top && py < z.Bottom;
        }

        // 高亮与命中同源：只画启用的触发带
        internal static void ShowHighlight(Rectangle r, bool iconTile)
        {
            if (r.IsEmpty) return;
            HideHighlight();
            try { _highlight = new HighlightOverlay(r, iconTile); _highlight.Show(); } catch { }
        }

        // 独立收藏面板的触发带固定在行右侧（与 WinUI 的 ListBandW 一致）：
        // 高亮必须画在右侧触发带，而不能沿用 HE 列表的 TrigListLeft/Right 配置画到左侧
        internal static void ShowFavoritesHighlight(Rectangle r, int bandW)
        {
            if (r.IsEmpty || bandW <= 0) return;
            HideHighlight();
            try
            {
                int w = Math.Min(r.Width, bandW);
                var inner = new Rectangle(r.Right - w, r.Top, w, r.Height);
                _highlight = new HighlightOverlay(r, false, inner);
                _highlight.Show();
            }
            catch { }
        }

        // 图标模式 tile 的触发区内缩在 tile 内，高亮必须画在实际触发矩形上，
        // 而不能沿用 HE 全局 TrigIcon* 配置
        internal static void ShowFavoritesTriggerHighlight(Rectangle row, Rectangle trigger)
        {
            if (row.IsEmpty || trigger.IsEmpty) return;
            HideHighlight();
            try
            {
                var inner = Rectangle.Intersect(trigger, row);
                if (inner.IsEmpty) inner = trigger;
                _highlight = new HighlightOverlay(row, false, inner);
                _highlight.Show();
            }
            catch { }
        }

        internal static void HideHighlight()
        {
            if (_highlight != null) { try { _highlight.Close(); _highlight.Dispose(); } catch { } _highlight = null; }
        }

        private static void ScheduleCloseAfter(int level)
        {
            if (_subCloseTimer != null) { _subCloseTimer.Stop(); _subCloseTimer.Dispose(); _subCloseTimer = null; }
            _subCloseLevel = level;
            _subCloseTimer = new System.Windows.Forms.Timer { Interval = 150 };
            _subCloseTimer.Tick += (s, e) =>
            {
                _subCloseTimer.Stop(); _subCloseTimer.Dispose(); _subCloseTimer = null;
                // 面板行拖出进行中：级联保持（收面板会掐断拖拽会话）
                if (_panels.Any(p => !p.IsDisposed && p.IsDragging)) { DebugLog("[cascade] dragging hold, level=" + _subCloseLevel); return; }
                NativeMethods.POINT pt;
                NativeMethods.GetCursorPos(out pt);
                // 按 Level 属性判断层级，不用数组索引（pinned 面板会导致索引错位）
                bool inSub = _panels.Any(p => p.Level > _subCloseLevel && p.ContainsPoint(pt.X, pt.Y));
                if (!inSub)
                {
                    // KeepOnLeave：鼠标已离开所有面板（含面板内预览）= 离开语义 → 级联保持，等点击其他位置；
                    // 仍悬在其他面板上（一级列表内换行/切换）→ 正常关闭旧级联。
                    // 保持的前提是真有子面板（Level > 当前级联层级）——纯主面板也扣住的话，
                    // 主面板在 KeepOnLeave 下永远不关，与 MaybeClose"只保护深层内容"的策略矛盾
                    if (Config.KeepOnLeave)
                    {
                        bool deep = _panels.Any(p => !p.IsDisposed && !p.Pinned && p.Level > _subCloseLevel);
                        bool inAny = PopupForm.InAnyHoverPanel(pt.X, pt.Y)
                                  || _panels.Any(p => !p.IsDisposed && p.PreviewContainsPoint(pt.X, pt.Y));
                        if (!inAny && deep) { DebugLog("[cascade] KeepOnLeave hold, level=" + _subCloseLevel); return; }
                    }
                    CloseAfter(_subCloseLevel);
                }
            };
            _subCloseTimer.Start();
        }

        private static string DropResolver(int x, int y)
        {
            var reader = EnsureReader();
            if (reader == null || _listview == IntPtr.Zero) return null;
            NativeMethods.RECT rect;
            NativeMethods.GetWindowRect(_listview, out rect);
            if (x < rect.Left || x > rect.Right || y < rect.Top || y > rect.Bottom) return null;
            int idx = reader.HitTest(x, y);
            if (idx < 0) return null;
            string name = reader.GetItemText(idx);
            if (string.IsNullOrEmpty(name)) return null;
            string full = Path.Combine(_desktopPath, name);
            if (Directory.Exists(full)) return full;

            return null;
        }

        internal static IntPtr GetDesktopListview()
        {
            var progman = NativeMethods.FindWindow("Progman", null);
            var view = NativeMethods.FindWindowEx(progman, IntPtr.Zero, "SHELLDLL_DefView", null);
            if (view == IntPtr.Zero)
            {
                IntPtr worker = IntPtr.Zero;
                while (true)
                {
                    worker = NativeMethods.FindWindowEx(IntPtr.Zero, worker, "WorkerW", null);
                    if (worker == IntPtr.Zero) break;
                    var v = NativeMethods.FindWindowEx(worker, IntPtr.Zero, "SHELLDLL_DefView", null);
                    if (v != IntPtr.Zero) { view = v; break; }
                }
            }
            if (view == IntPtr.Zero) return IntPtr.Zero;
            return NativeMethods.FindWindowEx(view, IntPtr.Zero, "SysListView32", null);
        }

        private static string GetDesktopPath()
        {
            try { return Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory); }
            catch { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Desktop"); }
        }

        private static Icon CreateTrayIcon()
        {
            try
            {
                var ic = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
                if (ic != null) return ic;
            }
            catch { }
            return SystemIcons.Application;
        }

        private static Icon LoadTrayIcon()
        {
            if (!string.IsNullOrEmpty(Config.TrayIconPath) && File.Exists(Config.TrayIconPath))
            {
                try { return new Icon(Config.TrayIconPath); } catch { }
            }
            return CreateTrayIcon();
        }

        internal static void ApplyTrayIcon()
        {
            if (_notifyIcon == null) return;
            try
            {
                var old = _notifyIcon.Icon;
                _notifyIcon.Icon = TrayIconWithBadge();
                if (old != null) old.Dispose();
                RefreshTrayTip();
            }
            catch { }
        }

        // ---- 托盘更新提示：有新版本时原图标右上角叠加小绿点，tooltip 提示到 Releases 更新 ----

        // 当前应显示的托盘图标：有新版本时叠加绿点角标，否则用原图标
        private static Icon TrayIconWithBadge()
        {
            var baseIcon = LoadTrayIcon();
            if (UpdateChecker.HasNewer)
            {
                var badge = OverlayUpdateIcon(baseIcon);
                if (badge != null) { try { baseIcon.Dispose(); } catch { } return badge; }
            }
            return baseIcon;
        }

        // 原图标右上角画一枚小绿点（约 2-3px 半径，深色描边防止浅色托盘上看不见）
        private static Icon OverlayUpdateIcon(Icon baseIcon)
        {
            try
            {
                using (var bmp = baseIcon.ToBitmap())
                using (var g = Graphics.FromImage(bmp))
                {
                    int d = bmp.Width >= 32 ? 8 : 6;   // 点直径：16px 图标约 3px 半径，32px 放大一点
                    var rect = new Rectangle(bmp.Width - d - 1, 1, d, d);
                    g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                    using (var fill = new SolidBrush(Color.FromArgb(0x2E, 0xC5, 0x3F)))
                        g.FillEllipse(fill, rect);
                    using (var pen = new Pen(Color.FromArgb(0x1B, 0x3A, 0x1B), Math.Max(1f, d / 5f)))
                        g.DrawEllipse(pen, new Rectangle(rect.X - 1, rect.Y - 1, rect.Width + 2, rect.Height + 2));
                    IntPtr h = bmp.GetHicon();
                    try
                    {
                        using (var tmp = Icon.FromHandle(h))
                            return (Icon)tmp.Clone();   // 克隆持有独立句柄，原 hicon 立即销毁
                    }
                    finally { NativeMethods.DestroyIcon(h); }
                }
            }
            catch { return null; }
        }

        // 托盘 tooltip：有新版本时提示到 Releases 更新；无更新恢复默认文案
        internal static void RefreshTrayTip()
        {
            if (_notifyIcon == null) return;
            try
            {
                string tip = "HoverExplorer";
                if (UpdateChecker.HasNewer)
                {
                    string s = string.Format(I18n.T("tray_update_tip"), UpdateChecker.Latest);
                    if (s.Length > 63) s = s.Substring(0, 63);   // NotifyIcon.Text 上限 63 字符
                    tip = s;
                }
                _notifyIcon.Text = tip;
            }
            catch { }
        }

        // 启动 3 秒后首查一次（等消息循环与 UI 同步上下文就绪），之后每 24 小时重查；失败静默
        private static void StartUpdateMonitor()
        {
            _updateTimer = new System.Windows.Forms.Timer { Interval = 3000 };
            _updateTimer.Tick += (s, e) =>
            {
                _updateTimer.Interval = 24 * 60 * 60 * 1000;   // 首查后改为 24 小时周期
                UpdateChecker.Check(_ => ApplyTrayIcon());
            };
            _updateTimer.Start();
        }

        internal static void OpenSettings()
        {
            if (_settingsOpen) { HoverExplorer.Wpf.WpfSettingsWindow.Activate(); return; }
            HoverExplorer.Wpf.WpfSettingsWindow.Show();
        }

        internal static void RebuildTrayMenu()
        {
            if (_notifyIcon == null) return;
            BuildTrayMenu();
        }

        internal static void ApplyHideTrayIcon()
        {
            if (_notifyIcon != null)
            {
                _notifyIcon.Visible = !Config.HideTrayIcon;
                if (_notifyIcon.Visible && _trayOrigWndProc == IntPtr.Zero) SubclassTrayIcon();
            }
        }

        private static void SubclassTrayIcon()
        {
            if (_notifyIcon == null || _trayOrigWndProc != IntPtr.Zero) return;
            try
            {
                NativeWindow nativeWin = null;
                var fields = typeof(NotifyIcon).GetFields(System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
                foreach (var fi in fields)
                {
                    if (fi.FieldType == typeof(NativeWindow) || fi.FieldType.IsSubclassOf(typeof(NativeWindow)))
                    {
                        nativeWin = fi.GetValue(_notifyIcon) as NativeWindow;
                        if (nativeWin != null) break;
                    }
                }
                if (nativeWin == null) { DebugLog("[tray] no NativeWindow field found in NotifyIcon"); return; }
                IntPtr hwnd = nativeWin.Handle;
                if (hwnd == IntPtr.Zero)
                {
                    bool wasVisible = _notifyIcon.Visible;
                    _notifyIcon.Visible = true;
                    hwnd = nativeWin.Handle;
                    _notifyIcon.Visible = wasVisible;
                    if (hwnd == IntPtr.Zero) { DebugLog("[tray] taskbarIcon handle is zero"); return; }
                }
                _trayWndProc = TrayWndProc;
                _trayOrigWndProc = NativeMethods.SetWindowLongPtr(hwnd, NativeMethods.GWL_WNDPROC, Marshal.GetFunctionPointerForDelegate(_trayWndProc));
                DebugLog("[tray] subclassed hwnd=" + hwnd + " origWndProc=" + _trayOrigWndProc);
            }
            catch (Exception ex) { DebugLog("[tray] subclass failed: " + ex.Message); }
        }

        private static uint _trayCbMsg;

        // .NET NotifyIcon 的托盘回调消息是内部常量 WM_TRAYMOUSEMESSAGE（WM_USER+1024=0x800），
        // 之前误写为 WM_USER(0x400)，中键消息永远匹配不上导致设置项无反应；反射读取常量，读不到按 0x800 兜底
        private static uint TrayCallbackMessage()
        {
            if (_trayCbMsg != 0) return _trayCbMsg;
            try
            {
                var fi = typeof(NotifyIcon).GetField("WM_TRAYMOUSEMESSAGE", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
                if (fi != null) _trayCbMsg = Convert.ToUInt32(fi.GetValue(null));
            }
            catch { }
            if (_trayCbMsg == 0) _trayCbMsg = 0x800;
            return _trayCbMsg;
        }

        private static IntPtr TrayWndProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
        {
            // 兜底：正常路径走 StartTrayMiddlePoll 轮询（Win11 Shell 不转发托盘中键，见轮询处注释）
            if (msg == TrayCallbackMessage() && ((int)((long)lParam & 0xFFFF)) == NativeMethods.WM_MBUTTONUP)
            {
                DoTrayMiddleAction();
            }
            return NativeMethods.CallWindowProc(_trayOrigWndProc, hWnd, msg, wParam, lParam);
        }

        private static void DoTrayMiddleAction()
        {
            switch (Config.TrayMiddleAction)
            {
                case 1: OpenSettings(); break;
                case 2: Application.Restart(); break;
                case 3: Application.Exit(); break;
            }
        }

        // 中键快捷动作统一派发：0=无 1=重命名 2=删除到回收站 3=设置 4=重启 5=关闭
        // rename 由各区域提供自己的就地改名入口；没有时走通用改名对话框
        internal static void RunMiddleAction(int action, string path, Action rename)
        {
            switch (action)
            {
                case 1:
                    if (rename != null) rename();
                    else if (!string.IsNullOrEmpty(path)) PopupForm.RenameInteractive(path);
                    break;
                case 2:
                    if (!string.IsNullOrEmpty(path))
                    {
                        try
                        {
                            if (File.Exists(path) || Directory.Exists(path)) PreviewForm.RecycleFile(path);
                        }
                        catch { }
                    }
                    break;
                case 3: OpenSettings(); break;
                case 4: Application.Restart(); break;
                case 5: Application.Exit(); break;
                case 6:
                    Config.Theme = Config.IsDark ? "light" : "dark";
                    ApplyThemeChange();
                    break;
                case 7:
                    if (!string.IsNullOrEmpty(path) && !IsPinned(path)) TogglePin(path);
                    break;
                case 8:   // 设为列表背景：文件夹=幻灯片目录，图片文件=单图
                    if (!string.IsNullOrEmpty(path))
                    {
                        bool ok = Directory.Exists(path);
                        if (!ok && File.Exists(path))
                        {
                            string ext = Path.GetExtension(path).ToLowerInvariant();
                            ok = Array.IndexOf(ListBgPainter.ImgExts, ext) >= 0;
                        }
                        if (ok)
                        {
                            Config.ListBgImage = path;
                            Config.Save();
                            ListBgPainter.Invalidate();
                            ResetBgAutoTimer();
                            RefreshBgPanels();
                        }
                    }
                    break;
                case 9:   // 进入多选：在包含该路径的面板里进入多选模式并勾选该行
                    PopupForm.EnterMultiSelAt(path);
                    break;
            }
        }

        // ---- 托盘中键轮询检测 ----
        // 实测（见 [tray] 日志）：Win11 Shell 把托盘图标的移动/左键事件经回调消息转发给应用，
        // 中键事件则被 Shell 直接吞掉、永远不转发，回调拦截方案对中键无效。
        // 改用 40ms 轮询 VK_MBUTTON：中键按下瞬间光标落在托盘角(TrayNotifyWnd)/溢出窗
        // (NotifyIconOverflowWindow)内，抬起时触发中键动作。托盘角上系统中键本无任何行为，无需吞键。
        private static System.Windows.Forms.Timer _trayMidTimer;
        private static bool _trayMidWasDown;
        private static bool _trayMidDownInTray;
        private static bool _trayMidDownInTrigger;
        // 触发区左键长按（与列表/标题的 MiddleHoldBinding 同一语义）
        private static bool _trigLeftWasDown;
        private static bool _trigLeftDownInTrigger;
        private static int _trigLeftDownTick;
        private static int _trigLeftDownX, _trigLeftDownY;
        private static bool _trigLeftHoldFired;

        private static void StartTrayMiddlePoll()
        {
            if (_trayMidTimer != null) return;
            _trayMidTimer = new System.Windows.Forms.Timer { Interval = 40 };
            _trayMidTimer.Tick += (s, e) =>
            {
                bool down = (NativeMethods.GetAsyncKeyState(NativeMethods.VK_MBUTTON) & 0x8000) != 0;
                if (down && !_trayMidWasDown)
                {
                    _trayMidDownInTray = CursorInTrayArea();
                    _trayMidDownInTrigger = !_trayMidDownInTray && !string.IsNullOrEmpty(_lastTrigPath);
                }
                else if (!down && _trayMidWasDown)
                {
                    if (_trayMidDownInTray)
                    {
                        _trayMidDownInTray = false;
                        DebugLog("[tray] middle click in tray area, action=" + Config.TrayMiddleAction);
                        DoTrayMiddleAction();
                    }
                    else if (_trayMidDownInTrigger)
                    {
                        int act = Config.MidClickTriggerAction;
                        if (act > 0)
                        {
                            NativeMethods.POINT p;
                            NativeMethods.GetCursorPos(out p);
                            if (InTriggerZone(_lastTrigRect, p.X, p.Y, _lastTrigIcon))
                            {
                                DebugLog("[mid] trigger zone click action=" + act + " path=" + _lastTrigPath);
                                RunMiddleAction(act, _lastTrigPath, null);
                            }
                        }
                        _trayMidDownInTrigger = false;
                    }
                }
                _trayMidWasDown = down;

                // 左键长按触发区：设置页列名已改为"左键长按"，这里与 MiddleHoldBinding 同语义
                bool ldown = (NativeMethods.GetAsyncKeyState(0x01 /*VK_LBUTTON*/) & 0x8000) != 0;
                NativeMethods.POINT cp;
                NativeMethods.GetCursorPos(out cp);
                if (ldown && !_trigLeftWasDown)
                {
                    _trigLeftDownX = cp.X; _trigLeftDownY = cp.Y;
                    _trigLeftDownInTrigger = !string.IsNullOrEmpty(_lastTrigPath) &&
                        InTriggerZone(_lastTrigRect, cp.X, cp.Y, _lastTrigIcon);
                    _trigLeftDownTick = Environment.TickCount;
                    _trigLeftHoldFired = false;
                }
                else if (ldown && _trigLeftDownInTrigger && !_trigLeftHoldFired
                    && Environment.TickCount - _trigLeftDownTick >= Math.Max(100, Config.MidHoldDelayMs)
                    && Config.MidHoldTriggerAction > 0)
                {
                    // 按住图标拖动 ≠ 长按触发区：位移超过 4px 或已开始文件拖放就取消
                    if (Math.Abs(cp.X - _trigLeftDownX) > 4 || Math.Abs(cp.Y - _trigLeftDownY) > 4 ||
                        PopupForm.ListDragActive || PreviewForm.ExtDragActive)
                    {
                        _trigLeftDownInTrigger = false;
                        DebugLog("[mid] trigger zone left hold cancelled by drag");
                    }
                    else if (InTriggerZone(_lastTrigRect, cp.X, cp.Y, _lastTrigIcon))
                    {
                        _trigLeftHoldFired = true;
                        MiddleHoldBinding.SuppressNextLeftUp();
                        DebugLog("[mid] trigger zone left hold action=" + Config.MidHoldTriggerAction + " path=" + _lastTrigPath);
                        RunMiddleAction(Config.MidHoldTriggerAction, _lastTrigPath, null);
                    }
                }
                else if (!ldown && _trigLeftWasDown) _trigLeftDownInTrigger = false;
                _trigLeftWasDown = ldown;
            };
            _trayMidTimer.Start();
        }

        // 光标是否落在任一任务栏的托盘角或托盘溢出窗内
        private static bool CursorInTrayArea()
        {
            NativeMethods.POINT p;
            NativeMethods.GetCursorPos(out p);
            IntPtr tray = IntPtr.Zero;
            while ((tray = NativeMethods.FindWindowEx(IntPtr.Zero, tray, "Shell_TrayWnd", null)) != IntPtr.Zero)
                if (PointInRect(NativeMethods.FindWindowEx(tray, IntPtr.Zero, "TrayNotifyWnd", null), p)) return true;
            IntPtr sec = IntPtr.Zero;
            while ((sec = NativeMethods.FindWindowEx(IntPtr.Zero, sec, "Shell_SecondaryTrayWnd", null)) != IntPtr.Zero)
                if (PointInRect(NativeMethods.FindWindowEx(sec, IntPtr.Zero, "TrayNotifyWnd", null), p)) return true;
            if (PointInRect(NativeMethods.FindWindow("NotifyIconOverflowWindow", null), p)) return true;
            return false;
        }

        private static bool PointInRect(IntPtr hwnd, NativeMethods.POINT p)
        {
            if (hwnd == IntPtr.Zero) return false;
            NativeMethods.RECT r;
            if (!NativeMethods.GetWindowRect(hwnd, out r)) return false;
            return p.X >= r.Left && p.X < r.Right && p.Y >= r.Top && p.Y < r.Bottom;
        }

        private static void BuildTrayMenu()
        {
            var trayMenu = new ContextMenuStrip();
            trayMenu.ForeColor = Config.FG;
            trayMenu.Renderer = new ToolStripProfessionalRenderer(new DarkColorTable());
            var explorerItem = new ToolStripMenuItem(I18n.T("explorer_hover"));
            _trayExplorerItem = explorerItem;
            explorerItem.CheckOnClick = true;
            explorerItem.Checked = Config.ExplorerEnabled;
            explorerItem.CheckedChanged += (s, e) =>
            {
                Config.ExplorerEnabled = explorerItem.Checked;
                Config.Save();
                HoverExplorer.Wpf.WpfSettingsWindow.SyncFromTray();
            };
            if (Config.TrayShowExplorer) trayMenu.Items.Add(explorerItem);
            var previewItem = new ToolStripMenuItem(I18n.T("file_preview"));
            _trayPreviewItem = previewItem;
            previewItem.CheckOnClick = true;
            previewItem.Checked = Config.PreviewFiles;
            previewItem.CheckedChanged += (s, e) =>
            {
                Config.PreviewFiles = previewItem.Checked;
                Config.Save();
                HoverExplorer.Wpf.WpfSettingsWindow.SyncFromTray();
            };
            if (Config.TrayShowPreview) trayMenu.Items.Add(previewItem);
            var origItem = new ToolStripMenuItem(I18n.T("preview_orig"));
            origItem.CheckOnClick = true;
            origItem.Checked = Config.PreviewOriginalSize;
            origItem.CheckedChanged += (s, e) =>
            {
                Config.PreviewOriginalSize = origItem.Checked;
                Config.Save();
            };
            if (Config.TrayShowOrigSize) trayMenu.Items.Add(origItem);
            var debugItem = new ToolStripMenuItem(I18n.T("debug_log"));
            debugItem.CheckOnClick = true;
            debugItem.Checked = Config.DebugLog;
            debugItem.CheckedChanged += (s, e) => { Config.DebugLog = debugItem.Checked; Config.Save(); if (Config.DebugLog) LogBootInfo(); };
            if (Config.TrayShowDebugLog) trayMenu.Items.Add(debugItem);
            var tooltipItem = new ToolStripMenuItem(I18n.T("hide_tooltip"));
            tooltipItem.CheckOnClick = true;
            tooltipItem.Checked = Config.HideTooltip;
            tooltipItem.CheckedChanged += (s, e) => { Config.HideTooltip = tooltipItem.Checked; Config.Save(); };
            if (Config.TrayShowHideTooltip) trayMenu.Items.Add(tooltipItem);
            var tipsItem = new ToolStripMenuItem(I18n.T("button_tips"));
            tipsItem.CheckOnClick = true;
            tipsItem.Checked = Config.ShowTips;
            tipsItem.CheckedChanged += (s, e) =>
            {
                Config.ShowTips = tipsItem.Checked;
                Config.Save();
                Tips.ApplyConfig();
                foreach (var p in _panels) { if (!p.IsDisposed) p.RefreshPanel(); }
            };
            if (Config.TrayShowButtonTips) trayMenu.Items.Add(tipsItem);
            var autostartItem = new ToolStripMenuItem(I18n.T("autostart"));
            autostartItem.CheckOnClick = true;
            autostartItem.Checked = IsAutoStart();
            autostartItem.CheckedChanged += (s, e) => SetAutoStart(autostartItem.Checked);
            if (Config.TrayShowAutostart) trayMenu.Items.Add(autostartItem);
            var hideTrayItem = new ToolStripMenuItem(I18n.T("hide_tray"));
            hideTrayItem.CheckOnClick = true;
            hideTrayItem.Checked = Config.HideTrayIcon;
            hideTrayItem.CheckedChanged += (s, e) =>
            {
                Config.HideTrayIcon = hideTrayItem.Checked;
                Config.Save();
                _notifyIcon.Visible = !Config.HideTrayIcon;
            };
            if (Config.TrayShowHideTray) trayMenu.Items.Add(hideTrayItem);
            trayMenu.Items.Add(new ToolStripSeparator());
            var exitItem = new ToolStripMenuItem(I18n.T("exit"));
            var restartItem = new ToolStripMenuItem(I18n.T("restart"));
            restartItem.Click += (s, e) => Application.Restart();

            Action refreshExitText = () =>
            {
                exitItem.Text = I18n.T("exit");
            };
            exitItem.Click += (s, e) => Application.Exit();
            refreshExitText();

            var themeItem = new ToolStripMenuItem(I18n.T("theme"));
            var themeAuto = new ToolStripMenuItem(I18n.T("theme_auto")) { Checked = (Config.Theme == "auto") };
            var themeDark = new ToolStripMenuItem(I18n.T("theme_dark")) { Checked = (Config.Theme == "dark") };
            var themeLight = new ToolStripMenuItem(I18n.T("theme_light")) { Checked = (Config.Theme == "light") };
            Action refreshThemeMenus = () => { themeAuto.Checked = Config.Theme == "auto"; themeDark.Checked = Config.Theme == "dark"; themeLight.Checked = Config.Theme == "light"; };
            themeAuto.Click += (s, e) => { Config.Theme = "auto"; ApplyThemeChange(); refreshThemeMenus(); };
            themeDark.Click += (s, e) => { Config.Theme = "dark"; ApplyThemeChange(); refreshThemeMenus(); };
            themeLight.Click += (s, e) => { Config.Theme = "light"; ApplyThemeChange(); refreshThemeMenus(); };
            themeItem.DropDownItems.Add(themeAuto);
            themeItem.DropDownItems.Add(themeDark);
            themeItem.DropDownItems.Add(themeLight);

            var settingsItem = new ToolStripMenuItem(I18n.T("settings"), null, (EventHandler)((s, e) => OpenSettings()));

            int curLang = Array.IndexOf(I18n.LangCodes, Config.Language);
            var langItem = new ToolStripMenuItem("Language" + (curLang >= 0 ? "  " + I18n.LangCodes[curLang] : ""));
            var addCardItem = new ToolStripMenuItem(I18n.T("card_from_clip"), null, (EventHandler)((s, e) => AddCardFromClipboard()));

            for (int i = 0; i < I18n.LangCodes.Length; i++)
            {
                var code = I18n.LangCodes[i];
                var name = I18n.LangNames[i];
                var sub = new ToolStripMenuItem(code + "  " + name) { Checked = (code == Config.Language) };
                sub.Click += (s, e) =>
                {
                    Config.Language = code;
                    I18n.Lang = code;
                    Config.RefreshSortLabels();
                    Config.Save();
                    foreach (ToolStripMenuItem si in langItem.DropDownItems) si.Checked = false;
                    sub.Checked = true;
                    langItem.Text = "Language  " + code;
                    explorerItem.Text = I18n.T("explorer_hover");
                    previewItem.Text = I18n.T("file_preview");
                    origItem.Text = I18n.T("preview_orig");
                    debugItem.Text = I18n.T("debug_log");
                    tooltipItem.Text = I18n.T("hide_tooltip");
                    tipsItem.Text = I18n.T("button_tips");
                    autostartItem.Text = I18n.T("autostart");
                    hideTrayItem.Text = I18n.T("hide_tray");

                    langItem.Text = "Language  " + code;
                    themeItem.Text = I18n.T("theme");
                    themeDark.Text = I18n.T("theme_dark");
                    themeLight.Text = I18n.T("theme_light");
                    settingsItem.Text = I18n.T("settings");
                    restartItem.Text = I18n.T("restart");
                    addCardItem.Text = I18n.T("card_from_clip");
                    EntryListForm.NotifyChanged();
                    ApplyTrayIcon();   // 语言切换后刷新托盘 tooltip（含更新提示文案）
                    if (_entryCardForm != null && !_entryCardForm.IsDisposed) _entryCardForm.Relayout();
                    if (HoverExplorer.Wpf.WpfSettingsWindow.IsOpen)
                        HoverExplorer.Wpf.WpfSettingsWindow.Rebuild();
                    refreshExitText();
                };
                langItem.DropDownItems.Add(sub);
            }
            trayMenu.Items.Add(langItem);
            trayMenu.Items.Add(themeItem);

            if (Config.TrayShowAddCard) trayMenu.Items.Add(addCardItem);
            trayMenu.Items.Add(settingsItem);
            trayMenu.Items.Add(new ToolStripSeparator());

            trayMenu.Items.Add(restartItem);
            trayMenu.Items.Add(exitItem);

            TrayMenu = trayMenu;
            ThemeStripRecursive(trayMenu);
            trayMenu.Closed += (s, e) => { foreach (var p in _panels) p.MenuOpen = false; };
            _notifyIcon.ContextMenuStrip = trayMenu;
        }
    }

    // ---- GitHub 最新版本检测（托盘绿点与设置窗红点共用同一份结果，全局只发一次请求）----
    internal static class UpdateChecker
    {
        private static string _latest;      // null=尚未完成；""=检测失败；"x.y.z"=远端最新版
        private static bool _started;
        private static readonly object _lock = new object();
        private static readonly List<Action<string>> _waiters = new List<Action<string>>();

        internal static string Latest { get { return _latest; } }

        internal static bool HasNewer
        {
            get { return !string.IsNullOrEmpty(_latest) && Newer(_latest); }
        }

        // 语义版本逐段比较：latest 是否比当前 Program.Version 新
        internal static bool Newer(string latest)
        {
            try
            {
                string[] a = latest.Split('.');
                string[] b = Program.Version.Split('.');
                int n = Math.Max(a.Length, b.Length);
                for (int i = 0; i < n; i++)
                {
                    int x = i < a.Length ? int.Parse(a[i]) : 0;
                    int y = i < b.Length ? int.Parse(b[i]) : 0;
                    if (x != y) return x > y;
                }
            }
            catch { }
            return false;
        }

        // 异步拉取 latest release；结果缓存后依次回调等待者（回调在 UI 线程执行）
        internal static void Check(Action<string> done)
        {
            lock (_lock)
            {
                if (_latest != null)
                {
                    if (done != null) done(_latest);
                    return;
                }
                if (done != null) _waiters.Add(done);
                if (_started) return;
                _started = true;
            }
            try
            {
                var ctx = System.Threading.SynchronizationContext.Current;   // UI 线程上下文，完成后回投
                var wc = new System.Net.WebClient();
                wc.Headers.Add(System.Net.HttpRequestHeader.UserAgent, "HoverExplorer/" + Program.Version);
                wc.DownloadStringCompleted += (s, e) =>
                {
                    string res = "";
                    try
                    {
                        if (e.Error == null && !string.IsNullOrEmpty(e.Result))
                        {
                            var m = System.Text.RegularExpressions.Regex.Match(e.Result, "\"tag_name\"\\s*:\\s*\"v?([\\d.]+)\"");
                            if (m.Success) res = m.Groups[1].Value;
                        }
                    }
                    catch { }
                    try { wc.Dispose(); } catch { }
                    Action<string>[] snapshot;
                    lock (_lock) { _latest = res; snapshot = _waiters.ToArray(); _waiters.Clear(); }
                    if (ctx != null) ctx.Post(_ => { foreach (var cb in snapshot) { try { cb(res); } catch { } } }, null);
                    else foreach (var cb in snapshot) { try { cb(res); } catch { } }
                };
                wc.DownloadStringAsync(new Uri("https://api.github.com/repos/dlsdgj/HoverExplorer/releases/latest"));
            }
            catch
            {
                Action<string>[] snapshot;
                lock (_lock) { _latest = ""; snapshot = _waiters.ToArray(); _waiters.Clear(); }
                foreach (var cb in snapshot) { try { cb(""); } catch { } }
            }
        }
    }

    internal class HotkeyWindow : NativeWindow
    {
        public event Action HotkeyPressed;       // 悬停开关
        public event Action CardHotkeyPressed;   // 剪贴板→卡片
        public event Action EntryHotkeyPressed;  // 收藏列表
        private const int HoverId = 0xB001;
        private const int CardId = 0xB002;
        private const int EntryId = 0xB003;
        private bool _hoverRegistered, _cardRegistered, _entryRegistered;
        private readonly int _createdTick = Environment.TickCount;   // 启动防抖：忽略键状态残留导致的立即 WM_HOTKEY

        public HotkeyWindow()
        {
            var cp = new CreateParams { Caption = "HE_Hotkey" };
            CreateHandle(cp);
            RegisterHover();
            RegisterCard();
            RegisterEntry();
        }

        private void RegisterHover()
        {
            if (_hoverRegistered) return;
            if (!Config.HotkeyEnabled) return;
            if (Config.HotkeyModifiers == 0 && Config.HotkeyKey == 0) return;
            _hoverRegistered = NativeMethods.RegisterHotKey(Handle, HoverId, Config.HotkeyModifiers, Config.HotkeyKey);
        }

        private void RegisterCard()
        {
            if (_cardRegistered) return;
            if (!Config.CardHotkeyEnabled) return;
            if (Config.CardHotkeyModifiers == 0 && Config.CardHotkeyKey == 0) return;
            _cardRegistered = NativeMethods.RegisterHotKey(Handle, CardId, Config.CardHotkeyModifiers, Config.CardHotkeyKey);
        }

        private void RegisterEntry()
        {
            if (_entryRegistered) return;
            if (!Config.EntryHotkeyEnabled) return;
            if (Config.EntryHotkeyModifiers == 0 && Config.EntryHotkeyKey == 0) return;
            _entryRegistered = NativeMethods.RegisterHotKey(Handle, EntryId, Config.EntryHotkeyModifiers, Config.EntryHotkeyKey);
        }

        public bool ReRegister()
        {
            UnregisterHover();
            RegisterHover();
            return _hoverRegistered || !Config.HotkeyEnabled;
        }

        public bool ReRegisterCard()
        {
            UnregisterCard();
            RegisterCard();
            return _cardRegistered || !Config.CardHotkeyEnabled;
        }

        public bool ReRegisterEntry()
        {
            UnregisterEntry();
            RegisterEntry();
            return _entryRegistered || !Config.EntryHotkeyEnabled;
        }

        private void UnregisterHover()
        {
            if (_hoverRegistered) { NativeMethods.UnregisterHotKey(Handle, HoverId); _hoverRegistered = false; }
        }

        private void UnregisterCard()
        {
            if (_cardRegistered) { NativeMethods.UnregisterHotKey(Handle, CardId); _cardRegistered = false; }
        }

        private void UnregisterEntry()
        {
            if (_entryRegistered) { NativeMethods.UnregisterHotKey(Handle, EntryId); _entryRegistered = false; }
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == NativeMethods.WM_HOTKEY)
            {
                // 启动后 800ms 内忽略热键：RegisterHotKey 对仍处于按下状态的组合会立即投递 WM_HOTKEY，
                // 重启 he 时若 Ctrl+Alt 残留会误触发，把悬停关掉或误建卡片
                if (Environment.TickCount - _createdTick < 800) { base.WndProc(ref m); return; }
                int id = m.WParam.ToInt32();
                // 触发时刻的物理按键状态：三个都 true=真实按键；false=软件注入。
                // 典型病例：Ctrl/Alt 卡住（GetAsyncKeyState 残留）时正常打字按 Q 就会触发
                bool ctrlDn = (NativeMethods.GetAsyncKeyState(0x11) & 0x8000) != 0;
                bool altDn = (NativeMethods.GetAsyncKeyState(0x12) & 0x8000) != 0;
                bool qDn = (NativeMethods.GetAsyncKeyState(0x51) & 0x8000) != 0;
                NativeMethods.POINT _hp; NativeMethods.GetCursorPos(out _hp);
                Program.DebugLog("[hotkey] id=0x" + id.ToString("X") + " phys(ctrl/alt/q)=" + ctrlDn + "/" + altDn + "/" + qDn + " mouse=" + _hp.X + "," + _hp.Y);
                if (id == HoverId && HotkeyPressed != null) HotkeyPressed();
                else if (id == CardId && CardHotkeyPressed != null) CardHotkeyPressed();
                else if (id == EntryId && EntryHotkeyPressed != null) EntryHotkeyPressed();
            }
            base.WndProc(ref m);
        }

        public void Unregister()
        {
            UnregisterHover();
            UnregisterCard();
            UnregisterEntry();
            if (Handle != IntPtr.Zero) DestroyHandle();
        }
    }

    // 启停状态浮层：屏幕上方居中的短暂提示条（不抢焦点，1.4s 自动消失）
    internal class StatusToastForm : Form
    {
        private readonly System.Windows.Forms.Timer _tm;

        public StatusToastForm(string text)
        {
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            TopMost = true;
            BackColor = Config.BG;
            DoubleBuffered = true;
            var lbl = new Label
            {
                Text = text,
                TextAlign = ContentAlignment.MiddleCenter,
                ForeColor = Config.FG,
                BackColor = Config.BG,
                Font = new Font(Config.FontName, Config.FontSize + 3f, FontStyle.Bold),
                AutoEllipsis = true,
            };
            Size sz;
            using (var g = CreateGraphics()) sz = TextRenderer.MeasureText(g, text, lbl.Font);
            lbl.Size = new Size(sz.Width + 56, sz.Height + 22);
            ClientSize = lbl.Size;
            Controls.Add(lbl);
            var wa = Screen.PrimaryScreen.WorkingArea;
            Location = new Point(wa.Left + (wa.Width - Width) / 2, wa.Top + Math.Max(24, wa.Height / 6));
            _tm = new System.Windows.Forms.Timer { Interval = 1400 };
            _tm.Tick += (s, e) => { try { Close(); } catch { } };
            _tm.Start();
        }

        protected override bool ShowWithoutActivation { get { return true; } }

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= 0x08000000 /*WS_EX_NOACTIVATE*/ | 0x00000080 /*WS_EX_TOOLWINDOW*/;
                return cp;
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            Win11.ApplyRounded(Handle, Config.IsDark);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            if (Config.WindowCorners != 1)
                using (var p = new Pen(Config.Border, 1)) e.Graphics.DrawRectangle(p, 0, 0, Width - 1, Height - 1);
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            if (_tm != null) { _tm.Stop(); _tm.Dispose(); }
            base.OnFormClosed(e);
        }
    }
}