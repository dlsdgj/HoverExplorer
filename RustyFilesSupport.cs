using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Windows.Automation;

namespace HoverExplorer
{
    // rustyfiles（Rust + GPUI/AccessKit）文件管理器悬停检测。
    // 主窗口类为 "GPUI::Window"，单 HWND 自绘、无 Win32 子控件，但通过 AccessKit 暴露完整 UIA 树：
    //   1) 地址栏是 ControlType.Group（"地址"/"Address"），其子 Button 按序是路径面包屑
    //      （如 主页 / D: / 图片 / 绘画），据此还原当前文件夹真实路径；
    //   2) 文件列表是 ControlType.List（"文件列表"/"File list"），其子 ListItem 的 Name 即真实文件名，
    //      BoundingRectangle 是行/瓦片精确矩形（侧边栏另有同名 ListItem，按列表容器排除）；
    //   3) 逐候选目录枚举真实条目做精确/最长前缀匹配还原完整路径，匹配不到即放弃，不误报。
    internal static class RustyFilesSupport
    {
        private const string WinClass = "GPUI::Window";

        private static string _lastLog;
        private static void Log(string s)
        {
            if (s == _lastLog) return;
            _lastLog = s;
            Program.DebugLog("[rustyfiles] " + s);
        }

        // ---- 目录缓存 ----
        private static IntPtr _dirHwnd;
        private static string _dir;
        private static DateTime _dirAt = DateTime.MinValue;

        // ---- ListItem 快照 ----
        private sealed class ItemSnap { public string Name; public Rectangle Rect; }
        private static IntPtr _snapHwnd;
        private static string _snapDirKey;
        private static string _snapListKey;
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
            var hwnd = NativeMethods.WindowFromPoint(new NativeMethods.POINT { X = mx, Y = my });
            if (hwnd == IntPtr.Zero) return null;
            IntPtr rf = IntPtr.Zero;
            var cur = hwnd;
            while (cur != IntPtr.Zero)
            {
                if (NativeMethods.GetClassOf(cur) == WinClass) { rf = cur; break; }
                cur = NativeMethods.GetParent(cur);
            }
            if (rf == IntPtr.Zero) return null;

            string dir = GetPaneDir(rf);
            if (string.IsNullOrEmpty(dir)) { Log("no-address-dir"); return null; }

            // 静止缓存：微秒级，不碰 UIA
            if (_stillHwnd == rf && _stillX == mx && _stillY == my
                && string.Equals(_stillDirKey, dir, StringComparison.OrdinalIgnoreCase)
                && (DateTime.UtcNow - _stillAt).TotalMilliseconds < 250)
            {
                rect = _stillRect; isDir = _stillIsDir;
                return _stillPath;
            }

            // 命中缓存：鼠标仍在命中行内时续期
            if (_hitHwnd == rf && string.Equals(_hitDirKey, dir, StringComparison.OrdinalIgnoreCase)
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

            // miss 节流：静止指针移向空白/工具栏时避免每 tick 全量 UIA
            if (_missHwnd == rf && (DateTime.UtcNow - _missAt).TotalMilliseconds < 250)
                return null;

            bool stationary = mx == _stillX && my == _stillY;
            var items = EnsureItems(rf, dir, mx, my, stationary);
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
                    int tol = (r.Width <= r.Height * 3 && r.Height <= r.Width * 3) ? 6 : 2;
                    if (dx <= tol && dy <= tol && d < bestDist) { bestDist = d; best = s; }
                }
                if (best != null) { itemName = best.Name; itemRect = best.Rect; }
            }

            if (!string.IsNullOrEmpty(itemName))
            {
                string full = MatchEntry(dir, itemName);
                if (full != null && (File.Exists(full) || Directory.Exists(full)))
                {
                    result = full;
                    isDir = Directory.Exists(full);
                    rect = itemRect;
                    _hitHwnd = rf; _hitPath = full; _hitDirKey = dir;
                    _hitRect = itemRect; _hitIsDir = isDir; _hitAt = DateTime.UtcNow;
                    Log("hit " + (isDir ? "DIR " : "FILE ") + full);
                }
            }

            _stillHwnd = rf; _stillX = mx; _stillY = my; _stillDirKey = dir;
            _stillPath = result; _stillRect = result != null ? rect : Rectangle.Empty;
            _stillIsDir = result != null && isDir; _stillAt = DateTime.UtcNow;
            if (result == null) { _missHwnd = rf; _missAt = DateTime.UtcNow; }
            else _missHwnd = IntPtr.Zero;
            return result;
        }

        // 由地址栏面包屑还原当前文件夹路径；300ms 缓存
        private static string GetPaneDir(IntPtr rf)
        {
            if (_dirHwnd == rf && _dir != null && (DateTime.UtcNow - _dirAt).TotalMilliseconds < 300)
                return _dir;
            string d = ReadAddressDir(rf);
            _dirHwnd = rf; _dir = d; _dirAt = DateTime.UtcNow;
            return d;
        }

        private static string ReadAddressDir(IntPtr rf)
        {
            try
            {
                var root = AutomationElement.FromHandle(rf);
                var groups = root.FindAll(TreeScope.Children,
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Group));
                AutomationElement addr = null;
                for (int i = 0; i < groups.Count; i++)
                {
                    string n = groups[i].Current.Name ?? "";
                    if (n.IndexOf("地址", StringComparison.Ordinal) >= 0
                        || n.IndexOf("Address", StringComparison.OrdinalIgnoreCase) >= 0)
                    { addr = groups[i]; break; }
                }
                if (addr == null) return null;
                var btns = addr.FindAll(TreeScope.Children,
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button));
                if (btns.Count == 0) return null;
                var segs = new List<string>();
                for (int i = 0; i < btns.Count; i++)
                {
                    string n = (btns[i].Current.Name ?? "").Trim();
                    if (string.IsNullOrEmpty(n)) continue;
                    // 右端的“命令面板/搜索”等操作按钮不属于路径
                    if (ContainsAny(n, "命令面板", "Command", "搜索", "Search")) continue;
                    // 左端“主页/Home”是起点按钮，不参与路径拼接（否则后续盘符段会被 Path.Combine 当成盘符相对路径）
                    if (IsHomeLabel(n)) continue;
                    segs.Add(n);
                }
                if (segs.Count == 0) return null;
                string cur = RootFromSegment(segs[0]);
                if (string.IsNullOrEmpty(cur)) return null;
                for (int i = 1; i < segs.Count; i++)
                {
                    string resolved = ResolveSegment(cur, segs[i]);
                    if (resolved == null) return null;
                    cur = resolved;
                }
                return Directory.Exists(cur) ? cur : null;
            }
            catch { return null; }
        }

        // 面包屑显示名可能是本地化库名（"用户/桌面/下载"）或过长省略，映射到真实子目录
        private static string ResolveSegment(string parent, string seg)
        {
            foreach (var cand in SegmentNames(seg))
            {
                string next = Path.Combine(parent, cand);
                if (Directory.Exists(next)) return next;
            }
            string prefix = seg.TrimEnd('…', '.');
            if (prefix.Length >= 2)
            {
                try
                {
                    foreach (var sub in Directory.GetDirectories(parent))
                    {
                        string leaf = Path.GetFileName(sub);
                        foreach (var cand in SegmentNames(prefix))
                            if (leaf.StartsWith(cand, StringComparison.OrdinalIgnoreCase)) return sub;
                    }
                }
                catch { }
            }
            return null;
        }

        private static IEnumerable<string> SegmentNames(string seg)
        {
            yield return seg;
            // C 盘下系统目录在磁盘上是英文名（Users/Desktop/...），rustyfiles 面包屑/列表显示本地化名
            if (seg == "用户") { yield return "Users"; yield break; }
            if (seg == "Users") yield break;
            string en = null;
            if (seg == "桌面") en = "Desktop";
            else if (seg == "下载") en = "Downloads";
            else if (seg == "文档") en = "Documents";
            else if (seg == "图片") en = "Pictures";
            else if (seg == "音乐") en = "Music";
            else if (seg == "视频") en = "Videos";
            else if (seg == "收藏夹") en = "Favorites";
            else if (seg == "链接") en = "Links";
            else if (seg == "应用数据") en = "AppData";
            else if (seg == "联系人") en = "Contacts";
            else if (seg == "保存的游戏") en = "Saved Games";
            else if (seg == "搜索") en = "Searches";
            if (en != null) yield return en;
        }

        private static bool IsHomeLabel(string s)
        {
            return string.Equals(s, "主页", StringComparison.Ordinal)
                || string.Equals(s, "Home", StringComparison.OrdinalIgnoreCase);
        }

        private static bool ContainsAny(string s, params string[] keys)
        {
            for (int i = 0; i < keys.Length; i++)
                if (s.IndexOf(keys[i], StringComparison.OrdinalIgnoreCase) >= 0) return true;
            return false;
        }

        // 面包屑首段 → 根路径（盘符 / 已知库 / 主目录）
        private static string RootFromSegment(string s)
        {
            var m = Regex.Match(s, @"^([A-Za-z]):\\?$");
            if (m.Success) return m.Groups[1].Value.ToUpperInvariant() + ":\\";
            m = Regex.Match(s, @"\(([A-Za-z]:)\)");
            if (m.Success) return m.Groups[1].Value.ToUpperInvariant() + ":\\";
            // 注意：Directory.Exists("D:") 在 Windows 上为真（盘符相对路径），必须先排除纯盘符再判存在
            if (Directory.Exists(s)) return Path.GetFullPath(s);
            string up = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (ContainsAny(s, "桌面", "Desktop")) return Path.Combine(up, "Desktop");
            if (ContainsAny(s, "下载", "Downloads")) return Path.Combine(up, "Downloads");
            if (ContainsAny(s, "文档", "Documents")) return Path.Combine(up, "Documents");
            if (ContainsAny(s, "图片", "Pictures")) return Path.Combine(up, "Pictures");
            if (ContainsAny(s, "音乐", "Music")) return Path.Combine(up, "Music");
            if (ContainsAny(s, "视频", "Videos")) return Path.Combine(up, "Videos");
            return null;
        }

        // 取指针所在“文件列表”的 ListItem 快照；按列表矩形区分侧边栏与分屏
        private static List<ItemSnap> EnsureItems(IntPtr rf, string dir, int mx, int my, bool stationary)
        {
            int ttl = stationary ? 1200 : 450;
            string listKey = mx + "," + my;
            if (_snapHwnd == rf && string.Equals(_snapDirKey, dir, StringComparison.OrdinalIgnoreCase)
                && string.Equals(_snapListKey, listKey, StringComparison.Ordinal)
                && _snapItems != null && (DateTime.UtcNow - _snapAt).TotalMilliseconds < ttl)
                return _snapItems;

            var list = new List<ItemSnap>();
            try
            {
                var root = AutomationElement.FromHandle(rf);
                var lists = root.FindAll(TreeScope.Descendants,
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.List));
                AutomationElement target = null;
                for (int i = 0; i < lists.Count; i++)
                {
                    string n = lists[i].Current.Name ?? "";
                    // 排除侧边栏
                    if (ContainsAny(n, "侧边栏", "Sidebar")) continue;
                    var r = lists[i].Current.BoundingRectangle;
                    if (r.Width < 280 || r.Height < 120) continue;
                    // 优先指针所在的文件列表（分屏时命中对应窗格）
                    if (mx >= r.X && mx <= r.Right && my >= r.Y && my <= r.Bottom)
                    { target = lists[i]; break; }
                }
                if (target != null)
                {
                    var items = target.FindAll(TreeScope.Children,
                        new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.ListItem));
                    for (int i = 0; i < items.Count; i++)
                    {
                        try
                        {
                            var c = items[i].Current;
                            var w = c.BoundingRectangle;
                            if (w.Width <= 0 || w.Height <= 0 || double.IsInfinity(w.X) || double.IsNaN(w.X)) continue;
                            var r = new Rectangle((int)Math.Round(w.X), (int)Math.Round(w.Y),
                                (int)Math.Round(w.Width), (int)Math.Round(w.Height));
                            if (!string.IsNullOrEmpty(c.Name)) list.Add(new ItemSnap { Name = c.Name, Rect = r });
                        }
                        catch { }
                    }
                }
            }
            catch { }
            _snapHwnd = rf; _snapDirKey = dir; _snapListKey = listKey;
            _snapItems = list; _snapAt = DateTime.UtcNow;
            return list;
        }

        // ListItem Name → 真实条目（优先精确文件名；兼容带列分隔的整行文本）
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
                if (rowName[len] != ',') continue;
                if (rowName.StartsWith(kv.Key, StringComparison.OrdinalIgnoreCase))
                { bestLen = len; best = kv.Value; }
            }
            // rustyfiles 对系统目录显示本地化名（如 C:\ 根下“用户”实为 Users），
            // 磁盘上没有该名时按已知映射补一跳；磁盘真有同名目录则已在上面的精确匹配返回
            foreach (var cand in SegmentNames(rowName))
            {
                if (cand == rowName) continue;
                string p;
                if (dc.Names.TryGetValue(cand, out p)) return p;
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
