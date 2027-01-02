using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Automation;

namespace HoverExplorer
{
    // 标准文件对话框（打开/另存为）里的悬停识别。
    // 思路：
    //   1) 从指针下的窗口向上找父窗口，直到类名 "#32770"（Windows 通用对话框外壳）；
    //   2) 用 UIA 在对话框内找"值是一个已存在目录"的 Edit（地址栏），拿到当前目录；
    //      不能用 CDM_GETFOLDERPATH——WM_USER 消息不跨进程封送指针，发到别的进程只会写坏内存；
    //   3) UIA 取指针下的列表项（ListItem/DataItem）名字与矩形；
    //   4) 目录 + 名字拼出真实路径，交给现有预览链路。
    // 只在指针命中列表项时触发，文件名编辑框、按钮、地址栏都不会误触发。
    internal static class DialogSupport
    {
        private const int MaxAncestor = 8;

        private static IntPtr _missHwnd;
        private static DateTime _missAt = DateTime.MinValue;
        private static string _lastAddrRaw;   // 诊断：最近读到的地址栏/UIA 文字

        private static IntPtr _hitHwnd;
        private static string _hitPath;
        private static Rectangle _hitRect;
        private static bool _hitIsDir;
        private static DateTime _hitAt = DateTime.MinValue;

        private static IntPtr _stillHwnd;
        private static int _stillX, _stillY;
        private static string _stillPath;
        private static Rectangle _stillRect;
        private static bool _stillIsDir;
        private static DateTime _stillAt = DateTime.MinValue;

        // 目录缓存：对话框切目录后 500ms 内复用；CDM_GETFOLDERPATH 本身很便宜，缓存只为省消息
        private static IntPtr _dirHwnd;
        private static string _dirPath;
        private static DateTime _dirAt = DateTime.MinValue;

        // 诊断日志节流：同一 key 800ms 内只写一条，避免鼠标移动刷爆日志
        private static readonly Dictionary<string, DateTime> _logAt = new Dictionary<string, DateTime>();
        private static void Log(string key, string msg)
        {
            DateTime t;
            if (_logAt.TryGetValue(key, out t) && (DateTime.UtcNow - t).TotalMilliseconds < 800) return;
            if (_logAt.Count > 200) _logAt.Clear();
            _logAt[key] = DateTime.UtcNow;
            Program.DebugLog("[dialog] " + msg);
        }

        // 指针下的窗口若是对话框，返回窗口类链（供 Program 在"未命中"时打日志）
        internal static string DialogChainAt(int x, int y)
        {
            IntPtr hwnd = NativeMethods.WindowFromPoint(new NativeMethods.POINT { X = x, Y = y });
            if (hwnd == IntPtr.Zero) return null;
            string chain = ClassChainOf(hwnd, 8);
            return chain.IndexOf("#32770", StringComparison.OrdinalIgnoreCase) >= 0 ? chain : null;
        }

        // 最近一次命中的对话框句柄：HE 面板据此变成"对话框操作面板"
        internal static IntPtr ActiveDialog;

        [DllImport("user32.dll")]
        private static extern bool IsWindow(IntPtr h);

        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        private static extern IntPtr GetWindow(IntPtr hWnd, uint uCmd);

        [DllImport("user32.dll")]
        private static extern int GetDlgCtrlID(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool PostMessageW(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll", EntryPoint = "SendMessageTimeoutW", CharSet = CharSet.Unicode)]
        private static extern IntPtr SendTextTimeout(IntPtr hWnd, uint Msg, IntPtr wParam, string lParam,
            uint fuFlags, uint uTimeout, out IntPtr lpdwResult);

        private const uint GW_OWNER = 4;
        private const uint WM_SETTEXT = 0x000C;
        private const uint WM_COMMAND = 0x0111;
        private const uint BM_CLICK = 0x00F5;

        internal static bool IsDialogAlive(IntPtr dlg)
        {
            try { return dlg != IntPtr.Zero && IsWindow(dlg); } catch { return false; }
        }

        private static bool _sceneCached;
        private static bool _lastScene;
        private static DateTime _sceneAt = DateTime.MinValue;
        // 供 Program 每 tick 调用：检测文件对话框场景的开/关跃迁，并同步下划线判定缓存。
        // 打开/关闭瞬间返回 true，触发桌面卡片/文件列表/收藏列表主动重绘，不必等鼠标移动。
        internal static bool SceneChanged()
        {
            if ((DateTime.UtcNow - _sceneAt).TotalMilliseconds < 120) return false;
            bool now = ResolveActiveDialog() != IntPtr.Zero;
            _sceneAt = DateTime.UtcNow;
            _sceneCached = now;
            bool changed = now != _lastScene;
            _lastScene = now;
            return changed;
        }

        // 供标题下划线等纯视觉用途：轻量判断当前是否处于文件对话框场景。
        // 双向短缓存避免一帧内每行重绘都走 UIA（真 300ms / 假 200ms，对话框弹出后最多滞后 200ms）。
        internal static bool IsInDialogScene()
        {
            double ms = (DateTime.UtcNow - _sceneAt).TotalMilliseconds;
            if (_sceneCached ? ms < 300 : ms < 200) return _sceneCached;
            _sceneAt = DateTime.UtcNow;
            _sceneCached = ResolveActiveDialog() != IntPtr.Zero;
            return _sceneCached;
        }

        // 是否"另存为"对话框（区别于"打开"）：标题含"另存为/Save As"，或 OK 按钮为"保存/Save"而非"打开/Open"
        internal static bool IsSaveAs(IntPtr dlg)
        {
            try
            {
                if (!IsDialogAlive(dlg)) return false;
                var sb = new StringBuilder(256);
                NativeMethods.GetWindowTextW(dlg, sb, sb.Capacity);
                string title = sb.ToString();
                if (title.IndexOf("另存为", StringComparison.Ordinal) >= 0
                    || title.IndexOf("Save As", StringComparison.OrdinalIgnoreCase) >= 0) return true;
                IntPtr ok = FindOkButton(dlg);
                if (ok != IntPtr.Zero)
                {
                    var b = new StringBuilder(64);
                    NativeMethods.GetWindowTextW(ok, b, b.Capacity);
                    string t = b.ToString();
                    if ((t.IndexOf("保存", StringComparison.Ordinal) >= 0
                         || t.IndexOf("Save", StringComparison.OrdinalIgnoreCase) >= 0)
                        && t.IndexOf("打开", StringComparison.Ordinal) < 0
                        && t.IndexOf("Open", StringComparison.OrdinalIgnoreCase) < 0) return true;
                }
            }
            catch { }
            return false;
        }

        // 对话框是否处于前台（或其所属进程窗口在前台）：历史·收藏面板据此判断"选入对话框"还是"打开"
        internal static bool IsDialogForeground(IntPtr dlg)
        {
            if (!IsDialogAlive(dlg)) return false;
            try
            {
                IntPtr fg = GetForegroundWindow();
                if (fg == dlg) return true;
                // 对话框本身可能不是前台（HE 面板 TopMost 抢焦点），前台是桌/资源管理器时不应算对话框场景
                uint pid;
                NativeMethods.GetWindowThreadProcessId(dlg, out pid);
                uint fgPid;
                NativeMethods.GetWindowThreadProcessId(fg, out fgPid);
                return pid != 0 && pid == fgPid;
            }
            catch { return false; }
        }

        // 可作为 HE 列表目标的对话框条件：存活、可见、非本进程窗口（防同线程/自窗口 UIA 死锁），
        // 且是文件对话框（有文件名框）或"选择文件夹"对话框（经典目录树 SHBrowseForFolder 或 Folder: 下拉框）。
        // 不要求对话框仍是前台——点击 HE 面板时焦点会落到 HE 窗口，但对话框仍在显示中，列表仍应输入到它。
        private static bool AsDialogTarget(IntPtr h)
        {
            try
            {
                if (h == IntPtr.Zero || !IsDialogAlive(h) || !NativeMethods.IsWindowVisible(h)) return false;
                uint pid;
                NativeMethods.GetWindowThreadProcessId(h, out pid);
                if (pid != 0 && pid == (uint)System.Diagnostics.Process.GetCurrentProcess().Id) return false;
                FindFileNameEdit(h);   // 顺带填充 _dlgIsFolderPick / _dlgTreeHwnd 缓存
                if (_fnDlg == h && _dlgIsFolderPick) return true;
                return _fnEdit != null;
            }
            catch { return false; }
        }

        // 列表点击/构建面板时解析目标对话框：优先该面板已绑定的对话框（仍有效时），
        // 否则用 ResolveActiveDialog（前台优先 → 最近记录的 → 屏幕上可见的其它文件/选文件夹对话框）。
        internal static IntPtr ResolveTargetDialog(IntPtr preferred)
        {
            if (AsDialogTarget(preferred))
            {
                ActiveDialog = preferred;
                return preferred;
            }
            return ResolveActiveDialog();
        }

        // 当前应视为"文件对话框场景"的句柄：前台窗口所在的文件/选文件夹对话框优先（用文件名框或目录树
        // 排除 MessageBox 等普通 #32770）；前台是 HE 面板或别的程序时，回退到最近命中的或可见的对话框。
        internal static IntPtr ResolveActiveDialog()
        {
            try
            {
                IntPtr fg = GetForegroundWindow();
                if (fg != IntPtr.Zero)
                {
                    IntPtr fgDlg = AncestorOfClass(fg, "#32770");
                    if (AsDialogTarget(fgDlg))
                    {
                        ActiveDialog = fgDlg;   // 回填，供后续面板/行操作沿用同一次会话
                        return fgDlg;
                    }
                }
            }
            catch { }

            if (AsDialogTarget(ActiveDialog)) return ActiveDialog;

            // 500ms 节流的全窗口枚举兜底：处理对话框刚弹出、ActiveDialog 尚未被悬停回填的情况
            if ((DateTime.UtcNow - _lastDlgEnumAt).TotalMilliseconds >= 500)
            {
                _lastDlgEnumAt = DateTime.UtcNow;
                IntPtr found = IntPtr.Zero;
                try
                {
                    NativeMethods.EnumWindows(delegate(IntPtr h, IntPtr l)
                    {
                        if (NativeMethods.GetClassOf(h) != "#32770") return true;
                        if (!AsDialogTarget(h)) return true;
                        found = h;
                        return false;
                    }, IntPtr.Zero);
                }
                catch { }
                if (found != IntPtr.Zero)
                {
                    ActiveDialog = found;
                    return found;
                }
            }
            return IntPtr.Zero;
        }

        private static DateTime _lastDlgEnumAt = DateTime.MinValue;

        private static IntPtr _fnDlg;
        private static AutomationElement _fnEdit;
        private static bool _dlgIsFolderPick;   // 当前缓存的对话框是"选择文件夹"弹窗
        private static bool _dlgHasTree;        // 当前缓存的对话框含可见/存在的 SysTreeView32 目录树
        private static IntPtr _dlgTreeHwnd;

        internal static bool IsFolderDialog(IntPtr dlg)
        {
            FindFileNameEdit(dlg);
            return _fnDlg == dlg && _dlgIsFolderPick;
        }

        // 对话框"文件名/文件夹"输入框（标准控件 AutomationId=1148 的 ComboBox 内的 Edit）；
        // 同一趟顺手标记是否"选择文件夹"对话框及是否带目录树，供路径分发用。
        private static AutomationElement FindFileNameEdit(IntPtr dlg)
        {
            if (_fnDlg == dlg)
            {
                if (_fnEdit == null) return null;   // 已查过：经典目录树对话框无 ComboBox 文件名框，直接复用标记
                try { int _ = _fnEdit.Current.NativeWindowHandle; return _fnEdit; }
                catch { _fnDlg = IntPtr.Zero; _fnEdit = null; }   // 对话框换目录后旧元素失效则重找
            }
            _fnDlg = dlg; _fnEdit = null;
            _dlgIsFolderPick = false; _dlgHasTree = false; _dlgTreeHwnd = IntPtr.Zero;
            // 原生树控件与 Shell 文件视图检测（无 UIA，开销小）
            try
            {
                IntPtr treeHwnd = IntPtr.Zero;
                NativeMethods.EnumChildWindows(dlg, delegate(IntPtr h, IntPtr l)
                {
                    if (NativeMethods.GetClassOf(h) == "SysTreeView32" && NativeMethods.IsWindowVisible(h)) { treeHwnd = h; return false; }
                    return true;
                }, IntPtr.Zero);
                _dlgTreeHwnd = treeHwnd;
                _dlgHasTree = treeHwnd != IntPtr.Zero;
            }
            catch { }
            try
            {
                AutomationElement root = AutomationElement.FromHandle(dlg);
                if (root != null)
                {
                    AutomationElement combo = null;
                    try { combo = root.FindFirst(TreeScope.Descendants, new PropertyCondition(AutomationElement.AutomationIdProperty, "1148")); } catch { }
                    if (combo == null)
                    {
                        var combos = root.FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.ComboBox));
                        for (int i = 0; i < combos.Count && combo == null; i++)
                        {
                            string n = "";
                            try { n = combos[i].Current.Name ?? ""; } catch { }
                            if (n.IndexOf("文件名", StringComparison.OrdinalIgnoreCase) >= 0
                                || n.IndexOf("文件", StringComparison.OrdinalIgnoreCase) >= 0
                                || n.IndexOf("文件夹", StringComparison.OrdinalIgnoreCase) >= 0
                                || n.IndexOf("File name", StringComparison.OrdinalIgnoreCase) >= 0
                                || n.IndexOf("Folder", StringComparison.OrdinalIgnoreCase) >= 0) combo = combos[i];
                        }
                    }
                    string comboName = "";
                    if (combo != null) { try { comboName = combo.Current.Name ?? ""; } catch { } }
                    AutomationElement edit = null;
                    if (combo != null)
                    {
                        try { edit = combo.FindFirst(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Edit)); } catch { }
                        if (edit == null) edit = combo;
                    }
                    _fnEdit = edit;
                    bool labelIsFolder = comboName.IndexOf("文件夹", StringComparison.Ordinal) >= 0
                                      || (comboName.IndexOf("Folder", StringComparison.OrdinalIgnoreCase) >= 0
                                          && comboName.IndexOf("File name", StringComparison.OrdinalIgnoreCase) < 0);
                    bool labelIsFile = comboName.IndexOf("文件名", StringComparison.Ordinal) >= 0
                                    || comboName.IndexOf("File name", StringComparison.OrdinalIgnoreCase) >= 0;
                    // 经典 SHBrowseForFolder：有目录树且无 Shell 文件列表视图；或现代 Folder: 下拉框
                    _dlgIsFolderPick = (_dlgHasTree && !HasShellFileView(dlg))
                                    || (labelIsFolder && !labelIsFile);
                    Log("fnedit:" + dlg, "edit ok=" + (edit != null) + " folderPick=" + _dlgIsFolderPick + " tree=" + _dlgHasTree + " comboName=" + comboName);
                }
            }
            catch { }
            return _fnEdit;
        }

        // 找"文件夹路径"输入框（非 ComboBox 的独立 Edit，如 BIF_EDITBOX 或现代 Folder 路径 Edit）
        private static AutomationElement FindFolderPathEdit(IntPtr dlg)
        {
            try
            {
                AutomationElement root = AutomationElement.FromHandle(dlg);
                if (root == null) return null;
                var edits = root.FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Edit));
                for (int i = 0; i < edits.Count && i < 20; i++)
                {
                    string n = "";
                    try { n = edits[i].Current.Name ?? ""; } catch { }
                    if (n.IndexOf("搜索", StringComparison.Ordinal) >= 0 || n.IndexOf("Search", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                    if (n.IndexOf("文件夹", StringComparison.Ordinal) >= 0 || n.IndexOf("Folder", StringComparison.OrdinalIgnoreCase) >= 0
                        || SafeVal(edits[i], false) == "1150") return edits[i];
                }
            }
            catch { }
            return null;
        }

        private static string SafeVal(AutomationElement e, bool name)
        {
            try { return name ? (e.Current.Name ?? "") : (e.Current.AutomationId ?? ""); } catch { return "?"; }
        }

        private static bool SetEditValue(AutomationElement edit, string text)
        {
            if (edit == null) return false;
            try
            {
                object pat;
                if (edit.TryGetCurrentPattern(ValuePattern.Pattern, out pat) && pat != null)
                {
                    ((ValuePattern)pat).SetValue(text);
                    return true;
                }
            }
            catch { }
            return SetNativeEditText(edit, text);
        }

        private static bool SetNativeEditText(AutomationElement edit, string text)
        {
            try
            {
                IntPtr eh = new IntPtr(edit.Current.NativeWindowHandle);
                if (eh == IntPtr.Zero) return false;
                IntPtr res;
                IntPtr r = SendTextTimeout(eh, WM_SETTEXT, IntPtr.Zero, text, NativeMethods.SMTO_ABORTIFHUNG, 800, out res);
                return r != IntPtr.Zero;
            }
            catch { return false; }
        }

        // 导航专用：UIA 写值后再写原生 Edit，确保跨进程 ComboBox 的 Win32 编辑缓冲同步更新
        private static bool SetEditTextHard(AutomationElement edit, string text)
        {
            bool ok = SetEditValue(edit, text);
            bool ok2 = SetNativeEditText(edit, text);
            return ok || ok2;
        }

        // 把文件名列表填进对话框（多选 → "a.txt" "b.txt"），不提交，仍由用户点"打开/保存"；
        // 若全部文件同处一个目录则先让对话框进该目录，再只填文件名列表（不带一长串完整路径）。
        internal static bool FillFileNames(IntPtr dlg, IList<string> names)
        {
            if (!IsDialogAlive(dlg) || names == null || names.Count == 0) return false;
            var edit = FindFileNameEdit(dlg);
            if (edit == null) return false;
            var shortSb = new StringBuilder();
            var fullSb = new StringBuilder();
            string commonDir = null;
            bool sameDirAll = true;
            foreach (var n in names)
            {
                if (string.IsNullOrEmpty(n)) continue;
                string fullP = Path.GetFullPath(n);
                string d = Path.GetDirectoryName(fullP);
                if (commonDir == null) commonDir = d;
                else if (!SameFolder(commonDir, d)) sameDirAll = false;
                if (shortSb.Length > 0) shortSb.Append(' ');
                shortSb.Append('"').Append(Path.GetFileName(fullP).Replace("\"", "")).Append('"');
                if (fullSb.Length > 0) fullSb.Append(' ');
                fullSb.Append('"').Append(fullP.Replace("\"", "")).Append('"');
            }
            if (shortSb.Length == 0) return false;
            if (sameDirAll && !string.IsNullOrEmpty(commonDir) && Directory.Exists(commonDir))
            {
                if (SameFolder(GetFolderFresh(dlg), commonDir))
                {
                    bool okSame = SetEditTextHard(edit, shortSb.ToString());
                    Log("fill:" + dlg, "fill short names in current folder ok=" + okSame);
                    return okSame;
                }
                return NavigateCore(dlg, commonDir, shortSb.ToString(), fullSb.ToString(), false);
            }
            bool ok = SetEditTextHard(edit, fullSb.ToString());
            Log("fill:" + dlg, "fill full paths ok=" + ok);
            return ok;
        }

        // 把文件选入对话框：若对话框当前不在该文件所在目录，先导航进目录、确认后再填纯文件名（而非完整路径）；
        // 若本来就在该目录则直接写文件名。不提交时由用户点对话框的"打开/保存"。
        internal static bool SelectInDialog(IntPtr dlg, string path, bool submit)
        {
            if (!IsDialogAlive(dlg) || string.IsNullOrEmpty(path)) return false;
            if (Directory.Exists(path)) return Navigate(dlg, path);   // 目录一律导航，不塞文件名框
            var edit = FindFileNameEdit(dlg);
            if (edit == null) return false;
            string fullPath = Path.GetFullPath(path);
            string dir = Path.GetDirectoryName(fullPath);
            string fileName = Path.GetFileName(fullPath);
            string shortText = fileName.IndexOf(' ') >= 0 ? "\"" + fileName + "\"" : fileName;
            string fullFallback = "\"" + fullPath.Replace("\"", "") + "\"";
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir))
                return SetEditTextHard(edit, fullFallback);
            string curDir = GetFolderFresh(dlg);
            if (SameFolder(curDir, dir))
            {
                if (!SetEditTextHard(edit, shortText)) return false;
                Log("select:" + fullPath, "select short name in same folder ok submit=" + submit);
                if (submit) SendDefault(dlg, FindOkButton(dlg), true);
                return true;
            }
            return NavigateCore(dlg, dir, shortText, fullFallback, submit);
        }

        // 规范化目录路径：盘符根目录（C:\）保留反斜杠，其它目录去掉结尾反斜杠，避免 Path.GetFullPath("C:") 歧义
        private static string CleanDirPath(string dir)
        {
            string p = Path.GetFullPath(dir);
            if (p.Length > 3) p = p.TrimEnd('\\');
            return p;
        }

        private static string GetFolderFresh(IntPtr dlg)
        {
            _dirHwnd = IntPtr.Zero;
            _dirAt = DateTime.MinValue;
            return GetFolder(dlg);
        }

        // 让对话框进入指定文件夹（打开/另存为通用）：文件名框写入"目录\"并触发 IDOK 默认命令，
        // 标准对话框把目录路径当导航而不是打开/保存目标（另存为不再把目录留在文件名框里）；
        // 再用非阻塞定时器核对当前目录，未跳转且能确认时才补发按钮/回车。
        internal static bool Navigate(IntPtr dlg, string dir)
        {
            return NavigateCore(dlg, dir, null, null, false);
        }

        // fillAfterNav != null：确认进入目标目录后把文件名框写成该短文件名（选文件流程）；
        // fullFallback：导航多次仍未确认成功时的兜底文本（完整路径），避免短文件名落在错误目录里。
        private static bool NavigateCore(IntPtr dlg, string dir, string fillAfterNav, string fullFallback, bool submitAfter)
        {
            if (!IsDialogAlive(dlg) || string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return false;
            var edit = FindFileNameEdit(dlg);
            if (edit == null) return false;
            string fullDir = CleanDirPath(dir);
            string text = fullDir.EndsWith("\\") ? fullDir : fullDir + "\\";
            if (!SetEditTextHard(edit, text)) return false;
            IntPtr okBtn = FindOkButton(dlg);
            bool delivered = SendDefault(dlg, okBtn, false);
            ScheduleNavVerify(dlg, fullDir, text, edit, okBtn, delivered, fillAfterNav, fullFallback, submitAfter);
            Log("nav:" + dir, "navigate " + fullDir + " fillFile=" + (fillAfterNav ?? "-") + " delivered=" + delivered);
            return true;
        }

        // 在"选择文件夹"对话框里选中/定位指定文件夹（不自动点确定）：
        // 经典树形 SHBrowseForFolder → 跨进程 BFFM_SETSELECTIONW；现代 Folder: 下拉框 → 写入目录路径。
        internal static bool SelectFolderInDialog(IntPtr dlg, string dir, bool submit)
        {
            if (!IsDialogAlive(dlg) || string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return false;
            FindFileNameEdit(dlg);   // 确保 _dlgHasTree / _fnEdit 缓存已建立
            string fullDir = CleanDirPath(dir);
            if (_dlgHasTree && SendBffmSetSelection(dlg, fullDir))
            {
                var editForText = _fnEdit != null ? _fnEdit : FindFolderPathEdit(dlg);
                if (editForText != null) SetEditTextHard(editForText, fullDir);
                Log("fdir:" + fullDir, "folder-pick BFFM_SETSELECTION sent " + fullDir);
                if (submit) SendDefault(dlg, FindOkButton(dlg), true);
                return true;
            }
            AutomationElement target = _fnEdit != null ? _fnEdit : FindFolderPathEdit(dlg);
            if (target != null && SetEditTextHard(target, fullDir))
            {
                Log("fdir:" + fullDir, "folder-pick set folder field " + fullDir);
                if (submit) SendDefault(dlg, FindOkButton(dlg), true);
                return true;
            }
            // 没有可写目录框时退回普通目录导航（先进入该文件夹让用户看到内容）
            return Navigate(dlg, fullDir);
        }

        // 跨进程 BFFM_SETSELECTIONW（WM_USER+103）：路径字符串须位于对话框进程地址空间内，
        // 因此在目标进程 VirtualAllocEx 写入 UTF-16 路径后发消息，用完 VirtualFreeEx + CloseHandle。
        private static bool SendBffmSetSelection(IntPtr dlg, string fullDir)
        {
            IntPtr proc = IntPtr.Zero, local = IntPtr.Zero, remote = IntPtr.Zero;
            try
            {
                uint pid;
                NativeMethods.GetWindowThreadProcessId(dlg, out pid);
                if (pid == 0) return false;
                proc = NativeMethods.OpenProcess(NativeMethods.PROCESS_VM_OPERATION | NativeMethods.PROCESS_VM_WRITE, false, pid);
                if (proc == IntPtr.Zero) return false;
                byte[] bytes = Encoding.Unicode.GetBytes(fullDir + "\0");
                uint size = (uint)bytes.Length;
                local = Marshal.AllocHGlobal((int)size);
                Marshal.Copy(bytes, 0, local, bytes.Length);
                remote = NativeMethods.VirtualAllocEx(proc, IntPtr.Zero, size, NativeMethods.MEM_COMMIT, NativeMethods.PAGE_READWRITE);
                if (remote == IntPtr.Zero) return false;
                uint written;
                if (!NativeMethods.WriteProcessMemory(proc, remote, local, size, out written) || written != size) return false;
                // BFFM_SETSELECTION 消息本身返回 void(0)，用 SendMessageTimeoutW 的返回值判断是否送达处理
                IntPtr res;
                IntPtr ok = NativeMethods.SendMessageTimeoutW(dlg, (uint)(0x0400 + 103), (IntPtr)1, remote,
                    NativeMethods.SMTO_ABORTIFHUNG, 1500, out res);
                return ok != IntPtr.Zero;
            }
            catch { return false; }
            finally
            {
                try { if (remote != IntPtr.Zero && proc != IntPtr.Zero) NativeMethods.VirtualFreeEx(proc, remote, 0, NativeMethods.MEM_RELEASE); } catch { }
                try { if (local != IntPtr.Zero) Marshal.FreeHGlobal(local); } catch { }
                try { if (proc != IntPtr.Zero) NativeMethods.CloseHandle(proc); } catch { }
            }
        }

        // 查找对话框的"打开/保存"按钮：优先 Button 类且控件 ID=1，找不到再按按钮文字匹配（另存为是"保存"）
        private static IntPtr FindOkButton(IntPtr dlg)
        {
            try
            {
                IntPtr direct = NativeMethods.GetDlgItem(dlg, 1);
                if (direct != IntPtr.Zero && NativeMethods.GetClassOf(direct) == "Button") return direct;
                IntPtr byId = IntPtr.Zero, byText = IntPtr.Zero;
                NativeMethods.EnumChildWindows(dlg, delegate(IntPtr h, IntPtr l)
                {
                    if (NativeMethods.GetClassOf(h) != "Button") return true;
                    if (GetDlgCtrlID(h) == 1) { byId = h; return false; }
                    if (byText == IntPtr.Zero && NativeMethods.IsWindowVisible(h))
                    {
                        var sb = new StringBuilder(64);
                        NativeMethods.GetWindowTextW(h, sb, sb.Capacity);
                        string t = sb.ToString();
                        if (t.IndexOf("打开", StringComparison.Ordinal) >= 0
                            || t.IndexOf("保存", StringComparison.Ordinal) >= 0
                            || t.IndexOf("选择", StringComparison.Ordinal) >= 0
                            || t.IndexOf("确定", StringComparison.Ordinal) >= 0
                            || t.IndexOf("Open", StringComparison.OrdinalIgnoreCase) >= 0
                            || t.IndexOf("Save", StringComparison.OrdinalIgnoreCase) >= 0
                            || t.IndexOf("Select", StringComparison.OrdinalIgnoreCase) >= 0) byText = h;
                    }
                    return true;
                }, IntPtr.Zero);
                if (byId != IntPtr.Zero) return byId;
                return byText != IntPtr.Zero ? byText : direct;
            }
            catch { return IntPtr.Zero; }
        }

        // 触发对话框默认动作：useBmClick=true 走按钮 BM_CLICK，否则给对话框本体发 WM_COMMAND/IDOK
        // （现代 #32770 对话框按钮常在 DirectUI 宿主里，GetDlgItem(1) 取不到时 WM_COMMAND 仍由对话框处理）。
        // 统一带超时，防止跨进程同步消息卡死。
        private static bool SendDefault(IntPtr dlg, IntPtr okBtn, bool useBmClick)
        {
            try
            {
                IntPtr res;
                if (useBmClick && okBtn != IntPtr.Zero)
                {
                    IntPtr r = NativeMethods.SendMessageTimeoutW(okBtn, BM_CLICK, IntPtr.Zero, IntPtr.Zero,
                        NativeMethods.SMTO_ABORTIFHUNG, 1000, out res);
                    if (r != IntPtr.Zero) return true;
                }
                IntPtr r2 = NativeMethods.SendMessageTimeoutW(dlg, WM_COMMAND, (IntPtr)1, okBtn,
                    NativeMethods.SMTO_ABORTIFHUNG, 1200, out res);
                if (r2 != IntPtr.Zero) return true;
                return PostMessageW(dlg, WM_COMMAND, (IntPtr)1, okBtn);
            }
            catch { return false; }
        }

        private static bool SameFolder(string a, string b)
        {
            if (string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b)) return false;
            try
            {
                string ta = CleanDirPath(a.Trim().Trim('"'));
                string tb = CleanDirPath(b.Trim().Trim('"'));
                return string.Equals(ta, tb, StringComparison.OrdinalIgnoreCase);
            }
            catch { return string.Equals(a.Trim(), b.Trim(), StringComparison.OrdinalIgnoreCase); }
        }

        // 异步核对导航结果（UI 线程 Timer，不 Sleep 阻塞）：确认已进目标目录后填纯文件名（选文件）或清理残留目录路径；
        // 读不到当前目录且首次命令已送达时给两次采样窗口后按预期完成处理；确认未跳转才补发命令，最终失败回退完整路径。
        private static void ScheduleNavVerify(IntPtr dlg, string fullDir, string typedText,
            AutomationElement edit, IntPtr okBtn, bool initialDelivered,
            string fillAfterNav, string fullFallback, bool submitAfter)
        {
            try
            {
                int attempt = 0, unreadTicks = 0;
                var timer = new System.Windows.Forms.Timer { Interval = 450 };

                Action finishOk = delegate
                {
                    if (!string.IsNullOrEmpty(fillAfterNav))
                    {
                        SetEditTextHard(edit, fillAfterNav);
                        Log("navfill:" + fullDir, "nav done, wrote short name=" + fillAfterNav);
                    }
                    else ClearTypedNavText(edit, typedText);
                    if (submitAfter) SendDefault(dlg, okBtn, true);
                    timer.Dispose();
                };

                timer.Tick += delegate(object s, EventArgs e)
                {
                    timer.Stop();
                    if (!IsDialogAlive(dlg)) { timer.Dispose(); return; }
                    string cur = null;
                    try { cur = GetFolderFresh(dlg); } catch { }
                    if (SameFolder(cur, fullDir))
                    {
                        Log("navok:" + fullDir, "nav verified folder=" + cur);
                        finishOk();
                        return;
                    }
                    if (cur == null)
                    {
                        unreadTicks++;
                        if (initialDelivered && unreadTicks < 2)
                        {
                            timer.Start();   // 再给 450ms 让对话框完成目录切换后重读
                            return;
                        }
                        if (initialDelivered)
                        {
                            Log("navassumed:" + fullDir, "folder unreadable after 2 ticks, finish optimistically");
                            finishOk();
                            return;
                        }
                    }
                    attempt++;
                    if (attempt > 2)
                    {
                        // 多次仍未进目标目录：纯导航清掉残留目录文本；选文件回退完整路径，保证对话框仍能定位到该文件
                        if (!string.IsNullOrEmpty(fillAfterNav) && !string.IsNullOrEmpty(fullFallback))
                        {
                            SetEditTextHard(edit, fullFallback);
                            if (submitAfter) SendDefault(dlg, okBtn, true);
                            Log("navfallback:" + fullDir, "nav failed, filled full path fallback");
                        }
                        else ClearTypedNavText(edit, typedText);
                        timer.Dispose();
                        return;
                    }
                    Log("navretry:" + fullDir, "nav retry #" + attempt + " cur=" + (cur ?? "?"));
                    SetEditTextHard(edit, typedText);   // 重发默认命令前把目录文本重新写回（防中途被清空）
                    SendDefault(dlg, okBtn, attempt == 1);
                    if (attempt == 2)
                    {
                        try
                        {
                            NativeMethods.SetForegroundWindow(dlg);
                            edit.SetFocus();
                            NativeMethods.keybd_event(0x0D, 0, 0, UIntPtr.Zero);
                            NativeMethods.keybd_event(0x0D, 0, 2, UIntPtr.Zero);
                        }
                        catch { }
                    }
                    timer.Start();
                };
                timer.Start();
            }
            catch { }
        }

        private static void ClearTypedNavText(AutomationElement edit, string typedText)
        {
            try
            {
                object pat;
                string nowVal = null;
                if (edit.TryGetCurrentPattern(ValuePattern.Pattern, out pat) && pat != null)
                    nowVal = ((ValuePattern)pat).Current.Value;
                if (string.Equals(nowVal, typedText, StringComparison.Ordinal)) SetEditValue(edit, "");
            }
            catch { }
        }

        // 首次打开的对话框常常要激活一次才把文件项暴露给 UIA（表现为悬停文件夹没反应，
        // 点一下里面任意文件后才正常）。悬停同一对话框超过 1.2s 仍找不到条目时主动激活它
        private static IntPtr _noItemDlg;
        private static DateTime _noItemAt = DateTime.MinValue;

        private static void TryActivateForUia(IntPtr dlg)
        {
            if (_noItemDlg != dlg) { _noItemDlg = dlg; _noItemAt = DateTime.UtcNow; return; }
            if ((DateTime.UtcNow - _noItemAt).TotalMilliseconds < 1200) return;
            _noItemAt = DateTime.UtcNow;
            try
            {
                IntPtr fg = NativeMethods.GetForegroundWindow();
                if (fg == dlg) return;
                NativeMethods.SetForegroundWindow(dlg);
                Log("activate:" + dlg, "activate dialog for UIA (no item for 1.2s)");
            }
            catch { }
        }

        private static string ClassChainOf(IntPtr h, int max)
        {
            var sb = new StringBuilder();
            IntPtr cur = h;
            for (int i = 0; i < max && cur != IntPtr.Zero; i++)
            {
                if (i > 0) sb.Append(" < ");
                sb.Append(NativeMethods.GetClassOf(cur));
                cur = NativeMethods.GetParent(cur);
            }
            return sb.ToString();
        }

        // 对话框内是否含文件视图（打开/另存为对话框特有；"打开方式"等对话框没有）
        private static bool HasShellFileView(IntPtr dlg)
        {
            bool found = false;
            try
            {
                NativeMethods.EnumChildWindows(dlg, delegate(IntPtr h, IntPtr l)
                {
                    string c = NativeMethods.GetClassOf(h);
                    if (c == "SHELLDLL_DefView" || c == "DirectUIHWND") { found = true; return false; }
                    return true;
                }, IntPtr.Zero);
            }
            catch { }
            return found;
        }

        internal static string DetectHoverItem(int mx, int my, out Rectangle rect, out bool isDir)
        {
            rect = Rectangle.Empty;
            isDir = false;

            IntPtr hwnd = NativeMethods.WindowFromPoint(new NativeMethods.POINT { X = mx, Y = my });
            if (hwnd == IntPtr.Zero) return null;

            IntPtr dlg = AncestorOfClass(hwnd, "#32770");
            if (dlg == IntPtr.Zero) return null;
            // 本 UI 线程上的模态对话框（如 shell 右键"打开方式 → 选择应用"由 shell 在本线程弹出）：
            // 同线程 UIA 查询会与模态消息循环互相等待造成对话框卡死，且这类对话框也不该出预览面板，直接跳过
            uint dlgPid;
            uint dlgTid = NativeMethods.GetWindowThreadProcessId(dlg, out dlgPid);
            if (dlgTid != 0 && dlgTid == NativeMethods.GetCurrentThreadId()) return null;
            // 仅探真正的文件对话框（内含 SHELLDLL_DefView/DirectUIHWND 文件视图）。
            // "打开方式/选择应用"等 shell 对话框没有文件视图，UIA 探测它们会与其初始化期间
            // 发往 HE owner 窗口的同步消息互相等待，造成对话框"未响应"（实测卡死，杀 HE 即恢复）
            if (!HasShellFileView(dlg))
            {
                Log("skip:" + dlg, "skip dlg=" + dlg + " (no shell file view, avoid UIA)");
                return null;
            }
            // shell 菜单（打开方式等）弹出的对话框即使含文件视图也不能探测：其宿主线程
            // 初始化时会向 HE owner 窗口 SendMessage，UIA 探测与其互相等待 → 双方挂死（实测）
            if (GetWindow(dlg, GW_OWNER) == ShellContextMenu.OwnerHandle())
            {
                Log("skip:" + dlg, "skip dlg=" + dlg + " (owned by shell-menu helper)");
                return null;
            }
            Log("enter:" + dlg, "enter dlg=" + dlg + " chain=" + ClassChainOf(hwnd, 8));

            if (_missHwnd == dlg && (DateTime.UtcNow - _missAt).TotalMilliseconds < 300) return null;

            if (_stillHwnd == dlg && mx == _stillX && my == _stillY
                && (DateTime.UtcNow - _stillAt).TotalMilliseconds < 250)
            {
                rect = _stillRect; isDir = _stillIsDir;
                return _stillPath;
            }

            if (_hitHwnd == dlg && (DateTime.UtcNow - _hitAt).TotalMilliseconds < 600)
            {
                var zone = Rectangle.Inflate(_hitRect, 8, 4);
                if (zone.Contains(mx, my))
                {
                    _hitAt = DateTime.UtcNow;
                    rect = _hitRect; isDir = _hitIsDir;
                    return _hitPath;
                }
            }

            string folder = GetFolder(dlg);
            string result = null;
            Rectangle itemRect = Rectangle.Empty;
            bool itemIsDir = false;
            string name = ItemNameAt(mx, my, dlg, out itemRect);
            if (string.IsNullOrEmpty(name))
            {
                TryActivateForUia(dlg);
                Log("noitem:" + dlg, "no item at " + mx + "," + my + " probe=" + _lastItemProbe);
            }
            else _noItemDlg = IntPtr.Zero;
            Log("item:" + dlg, "folder=" + (folder ?? "null") + " item=" + (name ?? "null") + " rect=" + itemRect);
            if (!string.IsNullOrEmpty(name))
            {
                if (folder != null)
                {
                    string full = Path.Combine(folder, name);
                    if (!File.Exists(full) && !Directory.Exists(full))
                    {
                        // desktop.ini 本地化显示名（"下载"/"文档"等）→ 还原真实目录名
                        string real = ExplorerSupport.ResolveLocalizedName(folder, name);
                        if (real != null) full = real;
                    }
                    if (!File.Exists(full) && !Directory.Exists(full))
                    {
                        // 隐藏扩展名（.lnk/.url）：显示名没有扩展
                        string ext = Program.ResolveHiddenExt(full);
                        if (File.Exists(ext) || Directory.Exists(ext)) full = ext;
                    }
                    if (File.Exists(full) || Directory.Exists(full))
                    {
                        result = Program.ResolveHiddenExt(full);
                        itemIsDir = Directory.Exists(result);
                    }
                    else
                    {
                        // 侧边栏/导航窗格条目：名字就是"桌面/下载"等已知文件夹显示名
                        string known = KnownShellPath(name);
                        if (known != null) { result = Program.ResolveHiddenExt(known); itemIsDir = Directory.Exists(result); }
                    }
                }
                else
                {
                    // 「此电脑」/已知文件夹视图：地址栏只显示"此电脑"，条目本身就是盘符或桌面/下载等
                    string direct = KnownShellPath(name);
                    if (direct != null) { result = Program.ResolveHiddenExt(direct); itemIsDir = Directory.Exists(result); }
                }
            }
            if (result == null && folder == null)
                Log("nofolder:" + dlg, "folder=null addrRaw=[" + (_lastAddrRaw ?? "") + "]");

            rect = result != null ? itemRect : Rectangle.Empty;
            isDir = itemIsDir;

            _stillHwnd = dlg; _stillX = mx; _stillY = my;
            _stillPath = result; _stillRect = rect; _stillIsDir = isDir;
            _stillAt = DateTime.UtcNow;

            if (result == null) { MarkMiss(dlg); Log("miss:" + dlg, "no item at " + mx + "," + my); }
            else
            {
                _missHwnd = IntPtr.Zero;
                _hitHwnd = dlg; _hitPath = result; _hitRect = rect; _hitIsDir = isDir;
                _hitAt = DateTime.UtcNow;
                ActiveDialog = dlg;
                Log("hit:" + result, "hit " + (isDir ? "DIR " : "FILE ") + result);
            }
            return result;
        }

        private static void MarkMiss(IntPtr dlg)
        {
            _missHwnd = dlg;
            _missAt = DateTime.UtcNow;
        }

        private static IntPtr AncestorOfClass(IntPtr hwnd, string cls)
        {
            IntPtr cur = hwnd;
            for (int i = 0; i < MaxAncestor && cur != IntPtr.Zero; i++)
            {
                if (NativeMethods.GetClassOf(cur) == cls) return cur;
                cur = NativeMethods.GetParent(cur);
            }
            return IntPtr.Zero;
        }

        private static string GetFolder(IntPtr dlg)
        {
            if (_dirHwnd == dlg && (DateTime.UtcNow - _dirAt).TotalMilliseconds < 500)
                return _dirPath;

            string path = null;
            _lastAddrRaw = null;
            try
            {
                AutomationElement root = AutomationElement.FromHandle(dlg);
                if (root != null)
                {
                    // 首选地址栏：通用对话框里它是一个 ToolBar，Name 形如「地址: C:\dir」。
                    // Win11 的详情视图没有可读的地址 Edit（列表单元格反而是 Edit），只能靠这里
                    var barCond = new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.ToolBar);
                    AutomationElementCollection bars = root.FindAll(TreeScope.Descendants, barCond);
                    var rawNames = new StringBuilder();
                    for (int i = 0; i < bars.Count; i++)
                    {
                        string n = null;
                        try { n = bars[i].Current.Name; } catch { continue; }
                        if (rawNames.Length > 0) rawNames.Append(" | ");
                        rawNames.Append(n);
                        if (path == null) path = FolderFromAddressName(n);
                    }
                    _lastAddrRaw = "toolbars=" + bars.Count + " [" + rawNames + "]";

                    // 次选：值是一个已存在目录的 Edit（部分旧式/第三方对话框地址栏仍是 Edit）
                    if (path == null)
                    {
                        var cond = new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Edit);
                        AutomationElementCollection edits = root.FindAll(TreeScope.Descendants, cond);
                        int n = Math.Min(edits.Count, 24);
                        for (int i = 0; i < n; i++)
                        {
                            try
                            {
                                object pat;
                                if (!edits[i].TryGetCurrentPattern(ValuePattern.Pattern, out pat) || pat == null) continue;
                                string v = ((ValuePattern)pat).Current.Value;
                                if (string.IsNullOrEmpty(v)) continue;
                                v = v.Trim().Trim('"');
                                if (v.Length > 3 && Directory.Exists(v)) { path = v; break; }
                            }
                            catch { }
                        }
                    }

                    // 兜底：面包屑子项的 HelpText 通常是完整路径
                    if (path == null)
                    {
                        for (int i = 0; i < bars.Count && path == null; i++)
                        {
                            AutomationElement child;
                            try { child = TreeWalker.ControlViewWalker.GetFirstChild(bars[i]); } catch { continue; }
                            for (int k = 0; k < 24 && child != null; k++)
                            {
                                try
                                {
                                    string h = child.Current.HelpText;
                                    if (!string.IsNullOrEmpty(h) && Directory.Exists(h)) { path = h.Trim(); break; }
                                }
                                catch { }
                                try { child = TreeWalker.ControlViewWalker.GetNextSibling(child); } catch { break; }
                            }
                        }
                    }
                }
            }
            catch { }

            _dirHwnd = dlg;
            _dirPath = path;
            _dirAt = DateTime.UtcNow;
            return path;
        }

        // 已知文件夹/盘符的"本地化显示名 → 真实路径"表（桌面/下载/文档、系统 (C:) 等）。
        // 用 SHGetFileInfo 取系统显示名，不依赖界面语言
        private static List<KeyValuePair<string, string>> _knownDisplay;

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern int SHGetKnownFolderPath(ref Guid rfid, uint dwFlags, IntPtr hToken, out IntPtr ppszPath);

        // 用 Known Folder GUID 取真实路径（用户把"下载/文档"重定向到 D: 时也能拿到正确位置）
        private static string KnownFolder(string guid)
        {
            try
            {
                var id = new Guid(guid);
                IntPtr p;
                if (SHGetKnownFolderPath(ref id, 0, IntPtr.Zero, out p) != 0 || p == IntPtr.Zero) return null;
                try { return Marshal.PtrToStringUni(p); }
                finally { Marshal.FreeCoTaskMem(p); }
            }
            catch { return null; }
        }

        private static void EnsureKnownDisplay()
        {
            if (_knownDisplay != null) return;
            var list = new List<KeyValuePair<string, string>>();
            var cands = new List<string>();
            Action<Environment.SpecialFolder> addKnown = f =>
            {
                try { string p = Environment.GetFolderPath(f); if (!string.IsNullOrEmpty(p)) cands.Add(p); } catch { }
            };
            addKnown(Environment.SpecialFolder.Desktop);
            addKnown(Environment.SpecialFolder.MyDocuments);
            addKnown(Environment.SpecialFolder.MyPictures);
            addKnown(Environment.SpecialFolder.MyMusic);
            addKnown(Environment.SpecialFolder.MyVideos);
            // Known Folder GUID：桌面/文档/下载/图片/音乐/视频（含被重定向的情况）
            cands.Add(KnownFolder("B4BFCC3A-DB2C-424C-B029-7FE99A87C641"));
            cands.Add(KnownFolder("FDD39AD0-238F-46AF-ADB4-6C85480369C7"));
            cands.Add(KnownFolder("374DE290-123F-4565-9164-39C4925E467B"));
            cands.Add(KnownFolder("33E28130-4E1E-4676-835A-98395C3BC3BB"));
            cands.Add(KnownFolder("4BD8D571-6D19-48D3-BE97-422220080E43"));
            cands.Add(KnownFolder("18989B1D-99B5-455B-841C-AB7C74E4DDFC"));
            try
            {
                string prof = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                if (!string.IsNullOrEmpty(prof)) { cands.Add(prof); cands.Add(Path.Combine(prof, "Downloads")); cands.Add(Path.Combine(prof, "Documents")); }
            }
            catch { }
            try { foreach (var d in Directory.GetLogicalDrives()) cands.Add(d); } catch { }
            foreach (var p in cands)
            {
                try
                {
                    if (string.IsNullOrEmpty(p) || !Directory.Exists(p)) continue;
                    // 英文目录名（Desktop/Downloads）也认，便于非中文系统
                    string leaf = Path.GetFileName(p.TrimEnd('\\'));
                    list.Add(new KeyValuePair<string, string>(leaf, p));
                    foreach (var al in ShellFolderAliases(leaf)) list.Add(new KeyValuePair<string, string>(al, p));
                    var sh = new NativeMethods.SHFILEINFOW();
                    uint flags = 0x200;   // SHGFI_DISPLAYNAME
                    if (NativeMethods.SHGetFileInfo(p, 0, ref sh, (uint)Marshal.SizeOf(typeof(NativeMethods.SHFILEINFOW)), flags) != IntPtr.Zero
                        && !string.IsNullOrEmpty(sh.szDisplayName))
                        list.Add(new KeyValuePair<string, string>(sh.szDisplayName.Trim(), p));
                }
                catch { }
            }
            _knownDisplay = list;
        }

        // 常见壳文件夹的多语言显示名别名（系统未通过 desktop.ini 本地化时兜底）
        private static string[] ShellFolderAliases(string leaf)
        {
            switch ((leaf ?? "").ToLowerInvariant())
            {
                case "desktop": return new[] { "桌面", "デスクトップ", "바탕 화면", "Bureau", "Рабочий стол", "Escritorio" };
                case "downloads": return new[] { "下载", "ダウンロード", "다운로드", "Téléchargements", "Загрузки", "Descargas" };
                case "documents": return new[] { "文档", "ドキュメント", "문서", "Dokumente", "Документы", "Documentos" };
                case "pictures": return new[] { "图片", "ピクチャ", "사진", "Images", "Изображения", "Imágenes" };
                case "music": return new[] { "音乐", "ミュージック", "음악", "Musique", "Музыка", "Música" };
                case "videos": return new[] { "视频", "ビデオ", "동영상", "Vidéos", "Видео", "Vídeos" };
            }
            return new string[0];
        }

        // 显示名（"桌面"、"下载"、"系统 (C:)"）→ 已存在的目录；不认识返回 null
        internal static string KnownShellPath(string display)
        {
            if (string.IsNullOrEmpty(display)) return null;
            display = display.Trim().Trim('"');
            if (display.Length == 0) return null;
            EnsureKnownDisplay();
            foreach (var kv in _knownDisplay)
                if (string.Equals(kv.Key, display, StringComparison.OrdinalIgnoreCase)) return kv.Value;
            return null;
        }

        // 地址栏 Name → 目录：先按路径解析，再按本地化显示名解析（"地址: 桌面" → 桌面真实路径）
        private static string FolderFromAddressName(string barName)
        {
            if (string.IsNullOrEmpty(barName)) return null;
            string p = PathInText(barName);
            if (p != null) return p;
            p = KnownShellPath(barName);
            if (p != null) return p;
            int i = barName.IndexOf(": ", StringComparison.Ordinal);
            if (i > 0)
            {
                string tail = barName.Substring(i + 2);
                p = PathInText(tail) ?? KnownShellPath(tail);
                if (p != null) return p;
            }
            int j = barName.IndexOf('：');
            if (j > 0)
            {
                string tail = barName.Substring(j + 1);
                p = PathInText(tail) ?? KnownShellPath(tail);
                if (p != null) return p;
            }
            return null;
        }

        // 从一段文字里截出已存在的目录（"地址: C:\a\b" → "C:\a\b"），
        // 兼容盘符与 UNC 起点，并容忍尾部附加文本
        private static string PathInText(string s)
        {
            if (string.IsNullOrEmpty(s)) return null;
            for (int i = 0; i + 2 < s.Length; i++)
            {
                bool drive = char.IsLetter(s[i]) && s[i + 1] == ':' && (s[i + 2] == '\\' || s[i + 2] == '/');
                bool unc = s[i] == '\\' && s[i + 1] == '\\';
                if (!drive && !unc) continue;
                string cand = s.Substring(i).Trim().Trim('"');
                for (int guard = 0; guard < 20 && cand.Length > 3; guard++)
                {
                    try { if (Directory.Exists(cand)) return cand; } catch { }
                    int k = cand.LastIndexOf('\\');
                    if (k <= 2) break;
                    cand = cand.Substring(0, k).Trim();
                }
                try { if (cand.Length > 3 && Directory.Exists(cand)) return cand; } catch { }
            }
            return null;
        }

        // 指针下的列表项名字。取不到（在按钮/地址栏/文件名框上）返回 null
        private static string _lastItemProbe = "";

        private static string ItemNameAt(int mx, int my, IntPtr dlg, out Rectangle rect)
        {
            rect = Rectangle.Empty;
            try
            {
                System.Windows.Point pt = new System.Windows.Point(mx, my);
                AutomationElement el = AutomationElement.FromPoint(pt);
                if (el == null) { _lastItemProbe = "FromPoint=null"; return null; }
                try
                {
                    _lastItemProbe = el.Current.ControlType.ProgrammaticName + " name=[" + (el.Current.Name ?? "") + "] cls=" + (el.Current.ClassName ?? "");
                }
                catch { _lastItemProbe = "probe-fail"; }

                AutomationElement item = null;
                AutomationElement cur = el;
                for (int i = 0; i < 7 && cur != null; i++)
                {
                    ControlType ct;
                    try { ct = cur.Current.ControlType; } catch { break; }
                    if (ct == ControlType.ListItem || ct == ControlType.DataItem || ct == ControlType.TreeItem)
                    {
                        item = cur;
                        break;
                    }
                    try { cur = TreeWalker.ControlViewWalker.GetParent(cur); } catch { break; }
                }
                if (item == null) return null;

                string name = null;
                System.Windows.Rect r = System.Windows.Rect.Empty;
                try { name = item.Current.Name; r = item.Current.BoundingRectangle; } catch { return null; }
                if (string.IsNullOrEmpty(name)) return null;
                name = name.Trim();
                if (name == ".." || name.Length == 0) return null;

                NativeMethods.RECT wr;
                if (NativeMethods.GetWindowRect(dlg, out wr))
                {
                    var dialogRect = new Rectangle(wr.Left, wr.Top, wr.Right - wr.Left, wr.Bottom - wr.Top);
                    if (r.Width <= 0 || r.Height <= 0) return null;
                    var itemRect = Rectangle.FromLTRB((int)r.Left, (int)r.Top, (int)r.Right, (int)r.Bottom);
                    if (!dialogRect.IntersectsWith(itemRect)) return null;
                    rect = itemRect;
                }
                return name;
            }
            catch { return null; }
        }
    }
}
