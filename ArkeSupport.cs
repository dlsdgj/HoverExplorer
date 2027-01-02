using System;
using System.Collections;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;
using System.Web.Script.Serialization;
using System.Windows.Automation;

namespace HoverExplorer
{
    // Arke（Rust + GPUI/AccessKit）文件管理器悬停检测。
    // Arke 主窗口类固定为 "ArkeWindow"（弹窗 "ArkeWindow.Popup"），单 HWND 自绘、无 Win32 子控件，
    // 但通过 AccessKit 暴露完整 UIA 树；配合 issue #193 落地的 Integration API（WM_COPYDATA / --api）
    // 即可精确拿到活动窗格目录与悬停文件：
    //   1) 向 ArkeWindow 发 WM_COPYDATA（dwData=0x454B5241 "ARKE"，{"v":1,"cmd":"state","selection":false}），
    //      Arke 在同步处理中把同样格式的 JSON 回发给 wParam 指定的本进程消息窗口（不动剪贴板、不模拟按键）；
    //      UIPI（Arke 提权而 HE 未提权）导致消息被拦时兜底调用 arke.exe --api -（单实例管道）。
    //   2) UIA 树里文件行是 ControlType.ListItem，BoundingRectangle 精确、Name 是整行拼接文本
    //      （"<文件名>, <修改日期>, <星期>, <类型>, <大小>"），分屏时可能有两个 pane 目录。
    //   3) 逐候选目录枚举真实文件名，做最长前缀匹配（行名以 "<真实文件名>, " 开头）还原完整路径，
    //      文件名本身含逗号也不会错切；匹配不到（搜索/回收站/压缩包/远程位置）即放弃，不误报。
    internal static class ArkeSupport
    {
        private const uint WM_COPYDATA = 0x004A;
        private const uint SMTO_ABORTIFHUNG = 0x0002;
        private const uint ARKE_DWDATA = 0x454B5241;   // "ARKE"
        private const string STATE_REQ = "{\"v\":1,\"cmd\":\"state\",\"selection\":false}";

        [StructLayout(LayoutKind.Sequential)]
        private struct COPYDATASTRUCT
        {
            public IntPtr dwData;
            public int cbData;
            public IntPtr lpData;
        }

        // 仅收消息窗口（HWND_MESSAGE，不入 Z 序、不抢焦点）：接收 Arke 同步回发的 WM_COPYDATA
        private sealed class CopyDataSink : NativeWindow
        {
            public string LastReply;

            public CopyDataSink()
            {
                var cp = new CreateParams { Caption = "HoverExplorer.ArkeBridge" };
                cp.Parent = new IntPtr(-3);   // HWND_MESSAGE：不入 Z 序、不抢焦点，仍可接收 SendMessage 回复
                CreateHandle(cp);
            }

            protected override void WndProc(ref Message m)
            {
                if (m.Msg == WM_COPYDATA)
                {
                    try
                    {
                        var cds = (COPYDATASTRUCT)Marshal.PtrToStructure(m.LParam, typeof(COPYDATASTRUCT));
                        if (cds.dwData == (IntPtr)ARKE_DWDATA && cds.cbData > 0 && cds.lpData != IntPtr.Zero)
                        {
                            var bytes = new byte[cds.cbData];
                            Marshal.Copy(cds.lpData, bytes, 0, cds.cbData);
                            LastReply = Encoding.UTF8.GetString(bytes);
                        }
                    }
                    catch { }
                    m.Result = (IntPtr)1;
                    return;
                }
                base.WndProc(ref m);
            }
        }

        private static CopyDataSink _sink;
        private static readonly JavaScriptSerializer _jss = new JavaScriptSerializer();

        private static string _lastLog;
        private static void Log(string s)
        {
            if (s == _lastLog) return;
            _lastLog = s;
            Program.DebugLog("[arke] " + s);
        }

        // ---- 缓存 ----
        private static IntPtr _dirHwnd;
        private static List<string> _dirs;      // 活动窗口所有 folder pane 路径（活动 pane 在前）
        private static DateTime _dirAt = DateTime.MinValue;
        private static string _dirExe;          // arke.exe 路径（--api 兜底用）
        private static DateTime _apiAt = DateTime.MinValue;

        private sealed class ItemSnap { public string Name; public Rectangle Rect; }
        private static IntPtr _snapHwnd;
        private static string _snapDirKey;
        private static List<ItemSnap> _snapItems = new List<ItemSnap>();
        private static DateTime _snapAt = DateTime.MinValue;

        private sealed class DirEntries { public Dictionary<string, string> Names; public DateTime At; }
        private static readonly Dictionary<string, DirEntries> _dirCache =
            new Dictionary<string, DirEntries>(StringComparer.OrdinalIgnoreCase);

        private static IntPtr _hitHwnd;
        private static string _hitPath;
        private static string _hitDirKey;
        private static Rectangle _hitRect;
        private static bool _hitIsDir;
        private static DateTime _hitAt = DateTime.MinValue;

        private static IntPtr _stillHwnd;
        private static int _stillX, _stillY;
        private static string _stillDirKey;
        private static string _stillPath;
        private static Rectangle _stillRect;
        private static bool _stillIsDir;
        private static DateTime _stillAt = DateTime.MinValue;

        private static IntPtr _missHwnd;
        private static DateTime _missAt = DateTime.MinValue;

        public static string DetectHoverItem(int mx, int my, out Rectangle rect, out bool isDir)
        {
            rect = Rectangle.Empty;
            isDir = false;
            var pt = new NativeMethods.POINT { X = mx, Y = my };
            var hwnd = NativeMethods.WindowFromPoint(pt);
            if (hwnd == IntPtr.Zero) return null;
            IntPtr arke = IntPtr.Zero;
            var cur = hwnd;
            while (cur != IntPtr.Zero)
            {
                // 精确匹配主窗口类，排除 "ArkeWindow.Popup"（菜单/提示弹窗）
                if (NativeMethods.GetClassOf(cur) == "ArkeWindow") { arke = cur; break; }
                cur = NativeMethods.GetParent(cur);
            }
            if (arke == IntPtr.Zero) return null;

            var dirs = GetPaneDirs(arke);
            if (dirs == null || dirs.Count == 0) { Log("no-folder-pane"); return null; }
            string dirKey = string.Join("|", dirs);

            // 静止缓存：微秒级，不碰 UIA / WM_COPYDATA
            if (_stillHwnd == arke && _stillX == mx && _stillY == my
                && string.Equals(_stillDirKey, dirKey, StringComparison.OrdinalIgnoreCase)
                && (DateTime.UtcNow - _stillAt).TotalMilliseconds < 250)
            {
                rect = _stillRect; isDir = _stillIsDir;
                return _stillPath;
            }

            // 命中缓存：鼠标仍在命中行（+8/4 容差）内时续期，避免延时窗口内反复探测
            if (_hitHwnd == arke && string.Equals(_hitDirKey, dirKey, StringComparison.OrdinalIgnoreCase)
                && (DateTime.UtcNow - _hitAt).TotalMilliseconds < 600)
            {
                var zone = Rectangle.Inflate(_hitRect, 8, 4);
                if (zone.Contains(mx, my))
                {
                    _hitAt = DateTime.UtcNow;
                    rect = _hitRect; isDir = _hitIsDir;
                    return _hitPath;
                }
            }

            // miss 节流：静止指针移动到空白/列分隔区时避免每 tick 全量 UIA FindAll + WM_COPYDATA
            if (_missHwnd == arke && (DateTime.UtcNow - _missAt).TotalMilliseconds < 250)
                return null;

            bool stationary = mx == _stillX && my == _stillY;
            var items = EnsureItems(arke, dirKey, stationary);
            string result = null;
            Rectangle itemRect = Rectangle.Empty;
            string itemName = null;
            if (items != null)
            {
                ItemSnap best = null;
                int bestDist = int.MaxValue;
                for (int i = 0; i < items.Count; i++)
                {
                    var s = items[i];
                    var r = s.Rect;
                    int dx = mx < r.X ? r.X - mx : (mx > r.Right ? mx - r.Right : 0);
                    int dy = my < r.Y ? r.Y - my : (my > r.Bottom ? my - r.Bottom : 0);
                    int d = dx + dy;
                    if (d == 0) { best = s; break; }
                    int tol = (r.Width <= r.Height * 3 && r.Height <= r.Width * 3) ? 8 : 2;
                    if (dx <= tol && dy <= tol && d < bestDist) { bestDist = d; best = s; }
                }
                if (best != null) { itemName = best.Name; itemRect = best.Rect; }
            }

            if (!string.IsNullOrEmpty(itemName))
            {
                for (int i = 0; i < dirs.Count; i++)
                {
                    string full = MatchEntry(dirs[i], itemName);
                    if (full != null && (File.Exists(full) || Directory.Exists(full)))
                    {
                        result = full;
                        isDir = Directory.Exists(full);
                        rect = itemRect;
                        _hitHwnd = arke; _hitPath = full; _hitDirKey = dirKey;
                        _hitRect = itemRect; _hitIsDir = isDir; _hitAt = DateTime.UtcNow;
                        Log("hit " + (isDir ? "DIR " : "FILE ") + full);
                        break;
                    }
                }
            }

            _stillHwnd = arke; _stillX = mx; _stillY = my; _stillDirKey = dirKey;
            _stillPath = result; _stillRect = result != null ? rect : Rectangle.Empty;
            _stillIsDir = result != null && isDir; _stillAt = DateTime.UtcNow;
            if (result == null) { _missHwnd = arke; _missAt = DateTime.UtcNow; }
            else _missHwnd = IntPtr.Zero;
            return result;
        }

        // 向 Arke 要当前窗口的目录列表（活动 pane 优先）。300ms 缓存，切目录/标签时能及时跟上
        private static List<string> GetPaneDirs(IntPtr arke)
        {
            if (_dirHwnd == arke && _dirs != null && (DateTime.UtcNow - _dirAt).TotalMilliseconds < 300)
                return _dirs;
            string json = AskState(arke);
            var dirs = ParsePaneDirs(json, arke);
            if (dirs.Count == 0 && _dirHwnd == arke && _dirs != null
                && (DateTime.UtcNow - _dirAt).TotalMilliseconds < 2500)
                return _dirs;   // 主/兜底通道瞬时失败时沿用最近一次成功目录，避免 hover 抖动
            _dirHwnd = arke; _dirs = dirs; _dirAt = DateTime.UtcNow;
            return dirs;
        }

        private static string AskState(IntPtr arke)
        {
            // 主通道：WM_COPYDATA（同步、几十毫秒、不起进程）
            string reply = AskViaCopyData(arke);
            if (!string.IsNullOrEmpty(reply)) return reply;
            // 兜底：WM_COPYDATA 被 UIPI 拦截或超时 → arke.exe --api -（≥1s 节流）
            if ((DateTime.UtcNow - _apiAt).TotalMilliseconds >= 1000)
            {
                _apiAt = DateTime.UtcNow;
                string viaApi = AskViaCommandLine();
                if (!string.IsNullOrEmpty(viaApi)) { Log("state via --api fallback"); return viaApi; }
            }
            return null;
        }

        private static string AskViaCopyData(IntPtr arke)
        {
            try
            {
                if (_sink == null || _sink.Handle == IntPtr.Zero) _sink = new CopyDataSink();
                _sink.LastReply = null;
                byte[] req = Encoding.UTF8.GetBytes(STATE_REQ);
                IntPtr pReq = Marshal.AllocHGlobal(req.Length + 1);
                IntPtr pCds = Marshal.AllocHGlobal(Marshal.SizeOf(typeof(COPYDATASTRUCT)));
                try
                {
                    Marshal.Copy(req, 0, pReq, req.Length);
                    Marshal.WriteByte(pReq, req.Length, 0);   // 可选 NUL 结尾
                    var cds = new COPYDATASTRUCT { dwData = (IntPtr)ARKE_DWDATA, cbData = req.Length, lpData = pReq };
                    Marshal.StructureToPtr(cds, pCds, false);
                    IntPtr res;
                    // SendMessageTimeout 等待期间会分发 Arke 同步回发给本线程的 WM_COPYDATA（勿加 SMTO_BLOCK）
                    NativeMethods.SendMessageTimeoutW(arke, WM_COPYDATA, _sink.Handle, pCds,
                        SMTO_ABORTIFHUNG, 800, out res);
                    if (_sink.LastReply == null) Log("copydata no reply res=" + res);
                    return _sink.LastReply;
                }
                finally
                {
                    Marshal.FreeHGlobal(pCds);
                    Marshal.FreeHGlobal(pReq);
                }
            }
            catch { return null; }
        }

        // 从 Arke 窗口 PID 定位 arke.exe 路径（与 TcSupport 同款），再经 --api - 走单实例管道取 state
        private static string AskViaCommandLine()
        {
            try
            {
                string exe = _dirExe;
                if (string.IsNullOrEmpty(exe) || !File.Exists(exe))
                {
                    var hwnd = NativeMethods.FindWindow("ArkeWindow", null);
                    if (hwnd == IntPtr.Zero) return null;
                    uint pid;
                    NativeMethods.GetWindowThreadProcessId(hwnd, out pid);
                    if (pid == 0) return null;
                    var hp = NativeMethods.OpenProcess(0x1000, false, pid);   // PROCESS_QUERY_LIMITED_INFORMATION
                    if (hp == IntPtr.Zero) return null;
                    try
                    {
                        var sb = new StringBuilder(1024); uint sz = 1024;
                        if (!NativeMethods.QueryFullProcessImageNameW(hp, 0, sb, ref sz)) return null;
                        exe = sb.ToString();
                        if (!string.IsNullOrEmpty(exe) && File.Exists(exe)) _dirExe = exe;
                    }
                    finally { NativeMethods.CloseHandle(hp); }
                }
                if (string.IsNullOrEmpty(exe) || !File.Exists(exe)) return null;
                var psi = new System.Diagnostics.ProcessStartInfo(exe, "--api -")
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardInput = true,
                    RedirectStandardOutput = true,
                    StandardOutputEncoding = Encoding.UTF8,
                };
                using (var p = System.Diagnostics.Process.Start(psi))
                {
                    p.StandardInput.Write(STATE_REQ);
                    p.StandardInput.Close();
                    string line = p.StandardOutput.ReadLine();
                    if (!p.WaitForExit(1200)) { try { p.Kill(); } catch { } return null; }
                    return line;
                }
            }
            catch { return null; }
        }

        // 解析 state JSON：找到 hwnd 匹配的窗口（找不到取首个），取其活动 tab 的 folder pane 路径，
        // 活动 pane 排在最前；非 folder 位置（搜索/归档/回收站/远程）不贡献路径
        private static List<string> ParsePaneDirs(string json, IntPtr arke)
        {
            var result = new List<string>();
            if (string.IsNullOrEmpty(json)) return result;
            try
            {
                var root = _jss.Deserialize<Dictionary<string, object>>(json);
                object winsObj;
                if (root == null || !root.TryGetValue("windows", out winsObj)) return result;
                var wins = winsObj as IList;
                if (wins == null || wins.Count == 0) return result;
                Dictionary<string, object> target = null;
                string wantHex = "0x" + arke.ToInt64().ToString("X");
                foreach (var o in wins)
                {
                    var w = o as Dictionary<string, object>;
                    if (w == null) continue;
                    object h;
                    if (w.TryGetValue("hwnd", out h) && h != null
                        && string.Equals(Convert.ToString(h), wantHex, StringComparison.OrdinalIgnoreCase))
                    { target = w; break; }
                }
                if (target == null) target = wins[0] as Dictionary<string, object>;
                if (target == null) return result;

                object tabsObj;
                if (!target.TryGetValue("tabs", out tabsObj)) return result;
                var tabs = tabsObj as IList;
                if (tabs == null) return result;
                Dictionary<string, object> activeTab = null;
                foreach (var o in tabs)
                {
                    var t = o as Dictionary<string, object>;
                    if (t == null) continue;
                    object a;
                    if (t.TryGetValue("active", out a) && Convert.ToBoolean(a)) { activeTab = t; break; }
                }
                if (activeTab == null && tabs.Count > 0) activeTab = tabs[0] as Dictionary<string, object>;
                if (activeTab == null) return result;

                object panesObj;
                if (!activeTab.TryGetValue("panes", out panesObj)) return result;
                var panes = panesObj as IList;
                if (panes == null) return result;
                // 活动 pane 优先，其次是分屏另一侧
                foreach (bool wantActive in new[] { true, false })
                {
                    foreach (var o in panes)
                    {
                        var p = o as Dictionary<string, object>;
                        if (p == null) continue;
                        object a;
                        bool isActive = p.TryGetValue("active", out a) && Convert.ToBoolean(a);
                        if (isActive != wantActive) continue;
                        object locObj;
                        if (!p.TryGetValue("location", out locObj)) continue;
                        var loc = locObj as Dictionary<string, object>;
                        if (loc == null) continue;
                        object kind, path;
                        if (loc.TryGetValue("kind", out kind) && Convert.ToString(kind) == "folder"
                            && loc.TryGetValue("path", out path) && path != null)
                        {
                            string dir = Convert.ToString(path);
                            if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir) && !result.Contains(dir))
                                result.Add(dir);
                        }
                    }
                }
            }
            catch { }
            return result;
        }

        // UIA ListItem 快照：名称 + 矩形。绑定目录签名，切目录自动失效；
        // 静止指针放宽 TTL（避免长时间停留时反复 FindAll），移动时快速过期
        private static List<ItemSnap> EnsureItems(IntPtr arke, string dirKey, bool stationary)
        {
            int ttl = stationary ? 1200 : 450;
            if (_snapHwnd == arke && string.Equals(_snapDirKey, dirKey, StringComparison.OrdinalIgnoreCase)
                && _snapItems != null && (DateTime.UtcNow - _snapAt).TotalMilliseconds < ttl)
                return _snapItems;

            var list = new List<ItemSnap>();
            try
            {
                var root = AutomationElement.FromHandle(arke);
                var cond = new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.ListItem);
                var found = root.FindAll(TreeScope.Descendants, cond);
                for (int i = 0; i < found.Count; i++)
                {
                    try
                    {
                        var c = found[i].Current;
                        var w = c.BoundingRectangle;
                        if (w.Width <= 0 || w.Height <= 0 || double.IsInfinity(w.X) || double.IsNaN(w.X)) continue;
                        var r = new Rectangle((int)Math.Round(w.X), (int)Math.Round(w.Y),
                            (int)Math.Round(w.Width), (int)Math.Round(w.Height));
                        if (!string.IsNullOrEmpty(c.Name)) list.Add(new ItemSnap { Name = c.Name, Rect = r });
                    }
                    catch { }
                }
            }
            catch { }
            _snapHwnd = arke; _snapDirKey = dirKey; _snapItems = list; _snapAt = DateTime.UtcNow;
            return list;
        }

        // 行名 → 真实文件名（目录真实条目最长前缀匹配），返回完整路径；匹配不到返回 null
        // 行名形如 "foo, 2026/12/19, 周六 13:18, EPUB File, 14 MB"；图标视图可能只有纯文件名
        private static string MatchEntry(string dir, string rowName)
        {
            var dc = GetDirEntries(dir);
            if (dc == null || string.IsNullOrEmpty(rowName)) return null;
            string exact;
            if (dc.Names.TryGetValue(rowName, out exact)) return exact;
            string best = null;
            int bestLen = 0;
            foreach (var kv in dc.Names)
            {
                int len = kv.Key.Length;
                if (len <= bestLen || len + 1 >= rowName.Length) continue;
                if (rowName[len] != ',') continue;   // 文件名后必须紧跟列分隔符 ","
                if (rowName.StartsWith(kv.Key, StringComparison.OrdinalIgnoreCase))
                {
                    bestLen = len;
                    best = kv.Value;
                }
            }
            return best;
        }

        private static DirEntries GetDirEntries(string dir)
        {
            DirEntries dc;
            if (_dirCache.TryGetValue(dir, out dc) && (DateTime.UtcNow - dc.At).TotalMilliseconds < 2500)
                return dc;
            try
            {
                var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var e in Directory.GetFileSystemEntries(dir))
                    names[Path.GetFileName(e)] = e;
                dc = new DirEntries { Names = names, At = DateTime.UtcNow };
                if (_dirCache.Count > 24) _dirCache.Clear();
                _dirCache[dir] = dc;
                return dc;
            }
            catch { return null; }
        }
    }
}
