using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace HoverExplorer
{
    internal partial class EntryListForm
    {
        // 原型 v2：搜索 + 可折叠二级分组 + 分组标题预览 + 工具栏/底栏
        private string _query = "";
        private bool _historyOpen = true;
        private Panel _protoScroll;
        private Label _protoInfo, _protoHint;
        private BorderLabel _slideBtn;   // "幻灯片浏览"入口：选中含图片文件夹时显示
        private BorderLabel _selDelBtn, _selCancelBtn;   // 选中操作栏：删除(选中数) / 取消选择
        private int _protoCols = 1;
        private bool _fnBuilding;
        private readonly List<ColumnInfo> _favColumns = new List<ColumnInfo>();
        private readonly List<LayoutBlock> _favBlocks = new List<LayoutBlock>();   // 当前收藏布局的块，供局部切换显示模式复用
        private readonly Dictionary<string, Stack<Control>> _protoPool = new Dictionary<string, Stack<Control>>();
        private Timer _resizeTimer;
        private Font _cachedFont, _cachedSubFont, _cachedInfoFont;

        // 收藏面板字体跟随"列表外观"分区字体设定（与文件夹列表一致）：
        // 正文=ListItemFont，大小/计数等元信息=ListMetaFont，底部提示=ListHintFont。
        // 缓存实例由本窗体独占持有，DisposeProtoResources 统一释放，不共享给外部 using
        private Font ProtoFont { get { return _cachedFont ?? (_cachedFont = Config.ListItemFont()); } }
        private Font ProtoSubFont { get { return _cachedSubFont ?? (_cachedSubFont = Config.ListMetaFont()); } }
        private Font ProtoInfoFont { get { return _cachedInfoFont ?? (_cachedInfoFont = Config.ListHintFont()); } }

        private static string RowPoolKey(string path, FavoriteGroup g)
        {
            string gid = g == null ? "" : g.GetHashCode().ToString(System.Globalization.CultureInfo.InvariantCulture);
            return "R|" + (path ?? "") + "|" + gid;
        }

        private static string HeaderPoolKey(FavoriteGroup g, List<FavoriteGroup> owner, bool virtualHeader, int depth)
        {
            string id = g == null ? "" : g.GetHashCode().ToString(System.Globalization.CultureInfo.InvariantCulture);
            string ownerId = owner == null ? "" : owner.GetHashCode().ToString(System.Globalization.CultureInfo.InvariantCulture);
            return "H|" + (virtualHeader ? "history" : id) + "|" + ownerId + "|" + depth;
        }

        private T RentProto<T>(string key, Func<T> factory) where T : Control
        {
            Stack<Control> stack;
            if (_protoPool.TryGetValue(key, out stack) && stack.Count > 0)
            {
                var c = stack.Pop();
                var t = c as T;
                if (t != null && !t.IsDisposed) return t;
            }
            return factory();
        }

        private void PoolProto(string key, Control c)
        {
            if (c == null || c.IsDisposed) return;
            Stack<Control> stack;
            if (!_protoPool.TryGetValue(key, out stack)) _protoPool[key] = stack = new Stack<Control>();
            stack.Push(c);
        }

        internal void ClearProtoPool(bool dispose)
        {
            foreach (var kv in _protoPool)
                foreach (var c in kv.Value)
                    if (dispose && !c.IsDisposed) { try { c.Dispose(); } catch { } }
            _protoPool.Clear();
        }

        internal void DisposeProtoResources()
        {
            if (_resizeTimer != null) { _resizeTimer.Stop(); _resizeTimer.Dispose(); _resizeTimer = null; }
            if (_cachedFont != null) { _cachedFont.Dispose(); _cachedFont = null; }
            if (_cachedSubFont != null) { _cachedSubFont.Dispose(); _cachedSubFont = null; }
            if (_cachedInfoFont != null) { _cachedInfoFont.Dispose(); _cachedInfoFont = null; }
            ClearProtoPool(true);
        }

        // 一级分组右侧拖拽手柄调整列宽：即时重排收藏面板（保留滚动位置）
        // 拖拽列宽手柄时即时重排：只复用已有块控件改位置/尺寸，不销毁正在捕获鼠标的分组头
        internal void ApplyColumnWidthChange()
        {
            if (IsDisposed || _protoScroll == null || _favBlocks.Count == 0) return;
            int top = _protoScroll.VerticalScroll.Value;
            int cy = Dpi.S(4);
            _fnLayoutFavBlocks(_protoScroll, ProtoFont, ref cy);
            _protoScroll.AutoScrollMinSize = new Size(0, cy + Dpi.S(8));
            try { _protoScroll.VerticalScroll.Value = Math.Min(top, Math.Max(0, _protoScroll.AutoScrollMinSize.Height - _protoScroll.Height)); } catch { }
            if (_protoScroll.IsHandleCreated) _protoScroll.Invalidate(true);
        }

        // 字体或列宽设置变更后即时生效：清掉字体缓存并按新配置重建整个收藏面板
        internal void ApplyFontAndColumnChange()
        {
            if (IsDisposed) return;
            if (_cachedFont != null) { _cachedFont.Dispose(); _cachedFont = null; }
            if (_cachedSubFont != null) { _cachedSubFont.Dispose(); _cachedSubFont = null; }
            if (_cachedInfoFont != null) { _cachedInfoFont.Dispose(); _cachedInfoFont = null; }
            if (_titleLbl != null)
            {
                var old = _titleLbl.Font;
                _titleLbl.Font = Config.ListTitleFont();
                if (old != null) old.Dispose();
            }
            _fnBuildRows();
        }

        private sealed class ColumnInfo
        {
            internal int Index;
            internal int X;
            internal int Width;
            internal readonly List<EntryRow> Rows = new List<EntryRow>();
        }
        internal const string GroupDragFmt = "EntryGroupDrag";
        internal class GroupDragData { public FavoriteGroup Group; }
        private readonly List<GroupHeader> _protoHeaders = new List<GroupHeader>();
        internal FavoriteGroup SelectedGroup;
        internal string QueryText { get { return _query; } }

        internal static IEnumerable<FavoriteGroup> EnumAllGroups(IEnumerable<FavoriteGroup> list)
        {
            if (list == null) yield break;
            foreach (var g in list)
            {
                yield return g;
                foreach (var c in EnumAllGroups(g.Children)) yield return c;
            }
        }

        internal static List<string> AllItemPaths(FavoriteGroup g)
        {
            var list = new List<string>(g.Items);
            foreach (var c in g.Children) list.AddRange(AllItemPaths(c));
            return list;
        }

        private bool ItemMatches(string path)
        {
            if (string.IsNullOrEmpty(path)) return false;
            if (string.IsNullOrEmpty(_query)) return true;
            return LinkEntry.Display(path).ToLowerInvariant().Contains(_query);
        }

        private bool GroupMatches(FavoriteGroup g)
        {
            if (string.IsNullOrEmpty(_query)) return true;
            if (!string.IsNullOrEmpty(g.Name) && g.Name.ToLowerInvariant().Contains(_query)) return true;
            if (g.Items.Any(ItemMatches)) return true;
            return g.Children.Any(GroupMatches);
        }

        private static void SetOpenRecursive(IEnumerable<FavoriteGroup> list, bool open)
        {
            if (list == null) return;
            foreach (var g in list) { g.Open = open; SetOpenRecursive(g.Children, open); }
        }

        internal static void RemoveFavEverywhere(IEnumerable<FavoriteGroup> list, string path)
        {
            if (list == null) return;
            foreach (var g in list)
            {
                g.Items.RemoveAll(x => string.Equals(x, path, StringComparison.OrdinalIgnoreCase));
                RemoveFavEverywhere(g.Children, path);
            }
        }

        internal static void RenamePathInGroups(IEnumerable<FavoriteGroup> list, string oldPath, string newPath)
        {
            if (list == null) return;
            foreach (var g in list)
            {
                for (int i = 0; i < g.Items.Count; i++)
                    if (string.Equals(g.Items[i], oldPath, StringComparison.OrdinalIgnoreCase)) g.Items[i] = newPath;
                RenamePathInGroups(g.Children, oldPath, newPath);
            }
        }

        private static bool FindGroupLoc(List<FavoriteGroup> list, FavoriteGroup target,
            out List<FavoriteGroup> owner, out int index, out FavoriteGroup parent, out List<FavoriteGroup> grandOwner)
        {
            owner = null; index = -1; parent = null; grandOwner = null;
            if (list == null) return false;
            for (int i = 0; i < list.Count; i++)
            {
                if (list[i] == target) { owner = list; index = i; return true; }
                List<FavoriteGroup> o2; int i2; FavoriteGroup p2; List<FavoriteGroup> g2;
                if (FindGroupLoc(list[i].Children, target, out o2, out i2, out p2, out g2))
                {
                    owner = o2; index = i2;
                    parent = p2 ?? list[i];
                    grandOwner = g2 ?? list;
                    return true;
                }
            }
            return false;
        }

        // Tab/Shift+Tab 调整大纲层级；编辑中的名称一并提交
        internal void IndentGroup(FavoriteGroup g, bool outdent, string editedName)
        {
            if (g == null) return;
            if (!string.IsNullOrEmpty(editedName)) g.Name = editedName;
            List<FavoriteGroup> owner; int idx; FavoriteGroup parent; List<FavoriteGroup> grandOwner;
            if (!FindGroupLoc(Config.FavoriteGroups, g, out owner, out idx, out parent, out grandOwner))
            {
                _dirty = true; _fnSave(); _fnRefreshGroupTreeLocal();
                return;
            }
            if (outdent)
            {
                // 大纲的一级分组 = 当前左侧分组的 Children；不能再反缩进到左侧分组栏
                if (parent == null || grandOwner == null || object.ReferenceEquals(grandOwner, Config.FavoriteGroups)) return;
                owner.RemoveAt(idx);
                int pidx = grandOwner.IndexOf(parent);
                grandOwner.Insert(Math.Max(0, pidx + 1), g);
            }
            else
            {
                if (idx <= 0) return;
                var prev = owner[idx - 1];
                owner.RemoveAt(idx);
                prev.Children.Add(g);
                prev.Open = true;
            }
            _dirty = true; _fnSave(); _fnRefreshGroupTreeLocal();
        }

        internal static Color BlendColor(Color fg, int percent, Color bg)
        {
            int p = Math.Max(0, Math.Min(100, percent));
            return Color.FromArgb(
                (fg.R * p + bg.R * (100 - p)) / 100,
                (fg.G * p + bg.G * (100 - p)) / 100,
                (fg.B * p + bg.B * (100 - p)) / 100);
        }

        internal static Color KindColor(string path)
        {
            string ext = (Path.GetExtension(path) ?? "").ToLowerInvariant();
            if (ext == ".bat" || ext == ".cmd") return ColorTranslator.FromHtml("#6b7b8c");
            if (ext == ".lnk" || ext == ".url") return ColorTranslator.FromHtml("#7a6fd0");
            if (ext == ".exe") return ColorTranslator.FromHtml("#3d8b5a");
            return ColorTranslator.FromHtml("#4a7fc1");
        }

        private int _fnBuildProtoMain(int x, int y, int w, bool isHist, Font font, Font subFont)
        {
            int toolH = Dpi.S(22), footH = Dpi.S(24);
            int listH = Config.EntryListH > 0
                ? Math.Max(Dpi.S(120), Dpi.S(Config.EntryListH) - y - toolH - footH - ListPadBottom)
                : Dpi.S(392);

            // 精简顶栏：仅保留列数/尺寸信息，移除搜索框及其右侧的展开/折叠/新建/置顶按钮
            var tools = new Panel
            {
                Location = new Point(x, y),
                Size = new Size(w, toolH - Dpi.S(2)),
                BackColor = Config.ListBg,
            };
            var info = new Label
            {
                Location = new Point(0, Dpi.S(2)),
                Size = new Size(Math.Max(Dpi.S(20), w), Dpi.S(18)),
                Font = ProtoInfoFont,
                ForeColor = Config.ListMu,
                BackColor = Config.ListBg,
                TextAlign = ContentAlignment.MiddleLeft,
                Visible = !isHist,
            };
            // "幻灯片浏览"入口：选中含图片的文件夹（支持多个）时显示（可见性由 _fnUpdateSlideBtn 同步）。
            // 顶栏只在未分组显示 info 文本，按钮始终右缘待命
            var slideBtn = new BorderLabel
            {
                Text = I18n.T("slide_browse"),
                Font = ProtoInfoFont,
                AutoSize = false,
                BackColor = Config.ListBg,
                ForeColor = Config.ListAc,
                BorderColor = Config.ListAc,
                Cursor = Cursors.Hand,
                Padding = new Padding(6, 1, 6, 1),
                Visible = false,
            };
            int slideW = TextRenderer.MeasureText(slideBtn.Text, ProtoInfoFont).Width + Dpi.S(14);
            slideBtn.Size = new Size(slideW, Dpi.S(20));
            slideBtn.Location = new Point(Math.Max(0, tools.Width - slideW - Dpi.S(2)), Dpi.S(1));
            slideBtn.Click += delegate
            {
                var pics = _fnCollectSlidePics();
                if (pics.Count == 0) return;
                PreviewForm.OpenSlideshow(pics);
            };
            tools.Controls.Add(slideBtn);
            tools.Controls.Add(info);
            tools.Controls.SetChildIndex(slideBtn, 0);   // 按钮置顶，避免 info 的底色矩形盖住它
            _protoInfo = info;
            _slideBtn = slideBtn;
            // 选中集合操作栏：删除(选中数) / 取消选择 —— 窗口上方、左对齐，与右侧"幻灯片浏览"同一行
            var selCancel = new BorderLabel
            {
                Text = I18n.T("cancel_sel"),
                Font = ProtoInfoFont,
                AutoSize = false,
                BackColor = Config.ListBg,
                ForeColor = Config.ListAc,
                BorderColor = Config.ListAc,
                Cursor = Cursors.Hand,
                Padding = new Padding(6, 1, 6, 1),
                Visible = false,
            };
            int cancelW = TextRenderer.MeasureText(selCancel.Text, ProtoInfoFont).Width + Dpi.S(14);
            selCancel.Size = new Size(cancelW, Dpi.S(20));
            selCancel.Location = new Point(Dpi.S(2), Dpi.S(1));
            selCancel.Click += delegate { _fnClearSelection(); };
            var selDel = new BorderLabel
            {
                Font = ProtoInfoFont,
                AutoSize = false,
                BackColor = Config.ListBg,
                ForeColor = Config.ListAc,
                BorderColor = Config.ListAc,
                Cursor = Cursors.Hand,
                Padding = new Padding(6, 1, 6, 1),
                Visible = false,
            };
            selDel.Click += delegate { _fnDeleteSelected(); };
            tools.Controls.Add(selCancel);
            tools.Controls.Add(selDel);
            tools.Controls.SetChildIndex(selCancel, 1);
            tools.Controls.SetChildIndex(selDel, 2);
            _selCancelBtn = selCancel;
            _selDelBtn = selDel;
            _fnUpdateSelBar();   // 重建后按当前选中集合恢复按钮可见性
            Controls.Add(tools);
            _rows.Add(tools);

            var scroll = new Panel
            {
                Location = new Point(x, y + toolH),
                Size = new Size(w, listH),
                BackColor = Config.ListBg,
                AutoScroll = true,
            };
            Win11.ApplyScrollTheme(scroll, Config.IsDark);
            _protoScroll = scroll;
            scroll.AllowDrop = !isHist;
            if (!isHist)
            {
                scroll.DragEnter += delegate(object s, DragEventArgs e)
                {
                    if (e.Data.GetDataPresent(DataFormats.FileDrop))
                        e.Effect = (e.KeyState & 4) != 0 ? DragDropEffects.Move : DragDropEffects.Copy;
                    else if (LinkEntry.HasLinkData(e.Data)) e.Effect = DragDropEffects.Copy;
                };
                scroll.DragOver += delegate(object s, DragEventArgs e)
                {
                    if (e.Data.GetDataPresent(DataFormats.FileDrop))
                    {
                        e.Effect = (e.KeyState & 4) != 0 ? DragDropEffects.Move : DragDropEffects.Copy;
                        var ht = _fnDropHeaderAt(new Point(e.X, e.Y));
                        _fnHighlightDropHeader(ht);
                    }
                    else if (LinkEntry.HasLinkData(e.Data))
                    {
                        // 链接同样按落点高亮分组头：可直接拖到目标分组落组
                        e.Effect = DragDropEffects.Copy;
                        var ht = _fnDropHeaderAt(new Point(e.X, e.Y));
                        _fnHighlightDropHeader(ht);
                    }
                    else { e.Effect = DragDropEffects.None; _fnHighlightDropHeader(null); }
                };
                scroll.DragLeave += delegate { _fnHighlightDropHeader(null); };
                scroll.DragDrop += delegate(object s, DragEventArgs e)
                {
                    _fnHighlightDropHeader(null);
                    // 内部行拖到分组标题/空白：移动语义（源分组移除），不走外部文件复制
                    var rd2 = e.Data.GetData(DragFmtRow) as RowDragData;
                    if (rd2 != null && rd2.Paths.Count > 0)
                    {
                        var ht2 = _fnDropHeaderAt(new Point(e.X, e.Y));
                        _fnDropRow(null, e, ht2 != null && ht2.Group != null ? ht2.Group : null);
                        return;
                    }
                    var files = e.Data.GetData(DataFormats.FileDrop) as string[];
                    if (files != null)
                    {
                        var ht = _fnDropHeaderAt(new Point(e.X, e.Y));
                        if (ht != null && ht.Group != null) AddFilesToGroup(ht.Group, files);
                        else _fnAddToCurrentGroup(files);
                    }
                    else
                    {
                        string link;
                        if (LinkEntry.TryGetDroppedLink(e.Data, out link))
                        {
                            // 链接按落点归组：落到分组标题上=该分组，空白=当前分组
                            var ht = _fnDropHeaderAt(new Point(e.X, e.Y));
                            if (ht != null && ht.Group != null)
                            {
                                var tg = ht.Group;
                                if (!tg.Items.Contains(link, StringComparer.OrdinalIgnoreCase))
                                {
                                    tg.Items.Insert(0, link);
                                    tg.Open = true;
                                    _dirty = true; _fnSave();
                                    RefreshGroupContentLocal(tg);
                                }
                            }
                            else _fnAddLinkToCurrentGroup(link);
                        }
                    }
                };
                // 收藏面板空白处右键：新建分组
                scroll.MouseUp += delegate(object s, MouseEventArgs e)
                {
                    if (e.Button != MouseButtons.Right) return;
                    var pt = Cursor.Position;
                    foreach (var b in _favBlocks)
                    {
                        if (b.Control != null && !b.Control.IsDisposed &&
                            b.Control.RectangleToScreen(b.Control.ClientRectangle).Contains(pt)) return;
                        if (b.Tiles != null)
                            foreach (var t in b.Tiles)
                                if (t != null && !t.IsDisposed &&
                                    t.RectangleToScreen(t.ClientRectangle).Contains(pt)) return;
                    }
                    var bm = new ContextMenuStrip { ShowImageMargin = false, BackColor = Config.BG, ForeColor = Config.FG,
                        Font = new Font(Config.FontName, Config.FontSize) };
                    bm.Renderer = new ToolStripProfessionalRenderer(new DarkColorTable());
                    bm.Items.Add(I18n.T("add_group"), null, delegate { _fnAddTopGroup(); });
                    bm.Show(pt);
                };
            }
            Controls.Add(scroll);
            _rows.Add(scroll);
            _protoHeaders.Clear();

            int cy = Dpi.S(4), zebra = 0;
            if (isHist) _fnRenderHistory(scroll, font, subFont, ref cy, ref zebra);
            else _fnRenderFavoritesColumns(scroll, font, subFont, ref cy, ref zebra);

            if (Config.EntryListH <= 0) listH = Math.Min(Dpi.S(392), Math.Max(Dpi.S(120), cy + Dpi.S(10)));
            scroll.Size = new Size(w, listH);
            scroll.AutoScrollMinSize = new Size(0, cy + Dpi.S(8));

            var foot = new Panel
            {
                Location = new Point(x, y + toolH + listH + Dpi.S(2)),
                Size = new Size(w, footH - Dpi.S(4)),
                BackColor = Config.ListBg,
            };
            // 底栏只保留拖拽提示：分组统计与“新建分组”已移除（分组在工具栏/侧栏操作）
            var hint = new Label
            {
                Text = I18n.T("proto_hint_drag"),
                Location = new Point(Dpi.S(2), Dpi.S(2)),
                Size = new Size(Math.Max(Dpi.S(60), w - Dpi.S(4)), Math.Max(Dpi.S(14), footH - Dpi.S(5))),
                Font = ProtoInfoFont,
                ForeColor = Config.ListHint, BackColor = Config.ListBg,
                AutoEllipsis = true,
            };
            _protoHint = hint;
            foot.Controls.Add(hint);
            Controls.Add(foot);
            _rows.Add(foot);

            return y + toolH + listH + footH + ListPadBottom;
        }

        private sealed class LayoutBlock
        {
            internal Control Control;
            internal int Height;
            internal bool IsHeader;
            internal bool IsSubHeader;
            internal string TopKey;
            internal Color TopColor;
            internal List<EntryRow> Tiles;   // 图标网格内 tile：参与列命中/高亮判定
            internal FavoriteGroup Group;    // 所属分组：切换该分组显示模式时只重建其块
            internal int Depth;              // 分组层级（0=顶层，>0=子分组）
            internal List<FavoriteGroup> Owner; // 分组所在的兄弟列表（供 GroupHeader 池键复用）
        }

        // 图标模式网格行容器：按列宽把 EntryRow(tile) 排成网格，每行作为一个 LayoutBlock 参与分栏流入，
        // 行内 tile 不拆开，行与行之间可跨列（续接处补色条）。tile 复用 _fnMakeRow 的全部悬停/点击/拖拽/预览管线。
        private sealed class IconTileGrid : Panel
        {
            internal IconTileGrid()
            {
                SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
                BackColor = Config.ListBg;
            }
            // 每次重绘动态读当前配色：滚轮切换方案时网格底色就地更新，不残留旧色
            protected override void OnPaintBackground(PaintEventArgs e)
            {
                using (var b = new SolidBrush(Config.ListBg)) e.Graphics.FillRectangle(b, ClientRectangle);
            }
        }

        // 分组级小图标尺寸：0=默认 92，可在图标上 Ctrl+滚轮实时调整并持久化到分组
        private static int GroupIconSize(FavoriteGroup g)
        {
            int v = g != null && g.IconSize > 0 ? g.IconSize : 92;
            return Math.Max(48, Math.Min(180, v));
        }

        // 由分组级 IconSize 计算 tile 尺寸
        // mode: 1=小图标(图标+单行名) 4=极简(仅图标，尺寸同列表)
        private static void IconTileMetrics(int mode, FavoriteGroup g, out int iconSz, out int tileW, out int tileH, out bool showName)
        {
            int b = GroupIconSize(g);
            if (mode == 4)
            {
                iconSz = 18; showName = false;
                tileW = iconSz + 10; tileH = iconSz + 10;
                return;
            }
            iconSz = Math.Max(28, Math.Min(48, (int)(b * 0.42)));
            showName = true;
            tileW = iconSz + 10; tileH = iconSz + 22;
        }

        private int CountGroupItems(FavoriteGroup g)
        {
            if (g == null) return 0;
            int n = g.Items.Count(ItemMatches);
            foreach (var c in g.Children) n += CountGroupItems(c);
            return n;
        }

        private void CollectFavBlocks(FavoriteGroup g, List<FavoriteGroup> owner, int depth,
            string topKey, Color topColor, List<LayoutBlock> blocks, Font font, Font subFont, int colW, ref int zebra)
        {
            if (g == null || !GroupMatches(g)) return;
            int count = CountGroupItems(g);
            if (!string.IsNullOrEmpty(_query) && count == 0) return;

            bool sub = depth > 0;
            var header = RentProto<GroupHeader>(HeaderPoolKey(g, owner, false, depth),
                () => new GroupHeader(this, g, owner, false));
            header.Bind(g, owner, false, depth, null, sub, !sub && string.IsNullOrEmpty(_query),
                count, object.ReferenceEquals(g, SelectedGroup));
            _protoHeaders.Add(header);
            blocks.Add(new LayoutBlock
            {
                Control = header,
                // 层级越深标题越矮：与 GroupHeader 的层级字号一起形成视觉层次
                Height = Dpi.S(depth <= 0 ? 30 : (depth == 1 ? 27 : 24)),
                IsHeader = true,
                IsSubHeader = sub,
                TopKey = topKey,
                TopColor = topColor,
                Group = g,
                Depth = depth,
                Owner = owner,
            });

            CollectGroupContent(g, owner, depth, topKey, topColor, blocks, font, subFont, colW, ref zebra);

            foreach (var child in g.Children)
                CollectFavBlocks(child, g.Children, depth + 1, topKey, topColor, blocks, font, subFont, colW, ref zebra);
        }

        // 只生成单个分组自身的内容块（列表行或图标网格 + 空提示），不含子分组递归。
        // 拆出来供切换显示模式时原地重建该分组，避免重建整个面板。
        private void CollectGroupContent(FavoriteGroup g, List<FavoriteGroup> owner, int depth,
            string topKey, Color topColor, List<LayoutBlock> blocks, Font font, Font subFont, int colW, ref int zebra)
        {
            bool open = !string.IsNullOrEmpty(_query) || g.Open;
            if (!open) return;
            int idx = 0;
            int iconMode = g.IconMode == 4 ? 4 : (g.IconMode == 1 ? 1 : 0);
            if (iconMode != 0)
            {
                // 图标模式：按网格"行"拆成独立小 LayoutBlock 流入各列（行内 tile 同列对齐不拆开），
                // 底部放不下时只换下一行而不是整组换列，避免列底大片空白；
                // 跨列处沿用 cont 续接色条，分栏时再由表头保护保证分组头不孤悬列底
                int iconSz, tileW, tileH;
                bool showName;
                IconTileMetrics(iconMode, g, out iconSz, out tileW, out tileH, out showName);
                int tw = Dpi.S(tileW), th = Dpi.S(tileH), gap = Dpi.S(4), pad = Dpi.S(4);
                var items = g.Items.Where(ItemMatches).ToList();
                int perRow = Math.Max(1, (colW - pad * 2 + gap) / (tw + gap));
                // Height 含 2px 内留白 + 块间 2px 间距 = 原行距 th+gap，视觉间距与拆前一致
                int blockH = th + Dpi.S(2);
                for (int r0 = 0; r0 < items.Count; r0 += perRow)
                {
                    int cnt = Math.Min(perRow, items.Count - r0);
                    var grid = new IconTileGrid { BackColor = Config.ListBg };
                    var tiles = new List<EntryRow>(cnt);
                    for (int j = 0; j < cnt; j++)
                    {
                        int i = r0 + j;
                        string itemPath = items[i];
                        var row = RentProto<EntryRow>(RowPoolKey(itemPath, g), () => new EntryRow());
                        row = _fnMakeRow(itemPath, true, idx++, font, subFont, zebra++, g, row);
                        row.Highlight = _query;
                        row.Location = new Point(pad + j * (tw + gap), 0);
                        row.Size = new Size(tw, th);
                        grid.Controls.Add(row);
                        tiles.Add(row);
                    }
                    blocks.Add(new LayoutBlock
                    {
                        Control = grid,
                        Height = blockH,
                        TopKey = topKey,
                        TopColor = topColor,
                        Tiles = tiles,
                        Group = g,
                        Depth = depth,
                        Owner = owner,
                    });
                }
            }
            else
            {
                foreach (var p in g.Items.Where(ItemMatches))
                {
                    string itemPath = p;
                    var row = RentProto<EntryRow>(RowPoolKey(itemPath, g), () => new EntryRow());
                    row = _fnMakeRow(itemPath, true, idx++, font, subFont, zebra++, g, row);
                    row.Highlight = _query;
                    blocks.Add(new LayoutBlock
                    {
                        Control = row,
                        Height = Dpi.S(26),
                        TopKey = topKey,
                        TopColor = topColor,
                        Group = g,
                        Depth = depth,
                        Owner = owner,
                    });
                }
            }
            if (CountGroupItems(g) == 0 && string.IsNullOrEmpty(_query))
            {
                var empty = new Label
                {
                    Text = I18n.T("fav_empty_hint"),
                    Font = subFont,
                    ForeColor = Config.ListMu,
                    BackColor = Config.ListBg,
                    AutoEllipsis = true,
                };
                blocks.Add(new LayoutBlock { Control = empty, Height = Dpi.S(24), TopKey = topKey, TopColor = topColor, Group = g, Depth = depth, Owner = owner });
            }
        }

        private readonly List<Panel> _favStrips = new List<Panel>();   // 跨列续接色条，随布局重算复用

        // 列宽可手动调整：Config.EntryColW（逻辑像素），决定列数；0/异常回退 190
        private static void FavColMetrics(Panel host, out int left, out int gap, out int n, out int actualW)
        {
            int targetColW = Config.EntryColW > 0 ? Config.EntryColW : 190;
            left = Dpi.S(6); gap = Dpi.S(14);
            int colW = Dpi.S(targetColW);
            int usable = Math.Max(Dpi.S(120), host.ClientSize.Width - left * 2);
            n = Math.Max(1, (usable + gap) / (colW + gap));
            if (n > 12) n = 12;
            actualW = Math.Max(Dpi.S(120), (usable - gap * (n - 1)) / n);
        }

        // 原型式自适应多列：按列宽/间距算列数，内容顺序流入各列；分组可跨列，续接处补左侧色条
        private void _fnRenderFavoritesColumns(Panel host, Font font, Font subFont, ref int cy, ref int zebra)
        {
            _favBlocks.Clear();
            int left, gap, n, actualW;
            FavColMetrics(host, out left, out gap, out n, out actualW);
            for (int i = 0; i < Config.FavoriteGroups.Count; i++)
            {
                var g = Config.FavoriteGroups[i];
                Color color = Config.ListMu;
                try { color = ColorTranslator.FromHtml(g.Color); } catch { }
                CollectFavBlocks(g, Config.FavoriteGroups, 0, "g" + i, color, _favBlocks, font, subFont, actualW, ref zebra);
            }
            if (_favBlocks.Count == 0)
            {
                var none = new Label
                {
                    Text = I18n.T("no_match"),
                    Font = font,
                    ForeColor = Config.ListMu,
                    BackColor = Config.ListBg,
                    TextAlign = ContentAlignment.MiddleCenter,
                };
                _favBlocks.Add(new LayoutBlock { Control = none, Height = Dpi.S(40) });
            }
            // 行序号按整个布局连续编号（Shift 区间选择依赖全局顺序）；
            // 不再按分组各自从 0 起（多分组下序号互相冲突，区间选择失灵）
            int runIdx = 0;
            foreach (var b in _favBlocks)
            {
                var er = b.Control as EntryRow;
                if (er != null) er.Index = runIdx++;
                if (b.Tiles != null)
                    foreach (var t in b.Tiles)
                        if (t != null) t.Index = runIdx++;
            }
            _fnLayoutFavBlocks(host, font, ref cy);
        }

        // 只做列流入与位置/尺寸重排，不销毁任何块控件（局部切换显示模式后复用未变分组的控件）
        private void _fnLayoutFavBlocks(Panel host, Font font, ref int cy)
        {
            var blocks = _favBlocks;
            _favColumns.Clear();
            int left, gap, n, actualW;
            FavColMetrics(host, out left, out gap, out n, out actualW);

            // 与文件列表一致：行数文本统一右对齐、文件大小按 log 比例画条（构建时预算，Paint 不读盘）
            long maxFile = 1;
            foreach (var b in blocks)
            {
                var r = b.Control as EntryRow;
                if (r != null && !r.IsDir && r.FileSize > maxFile) maxFile = r.FileSize;
            }
            double logMax = Math.Log10(maxFile + 1);
            int maxSizeW = 0;
            using (var g = host.CreateGraphics())
            {
                foreach (var b in blocks)
                {
                    var r = b.Control as EntryRow;
                    if (r == null || string.IsNullOrEmpty(r.SizeText)) continue;
                    r.SizeColW = (int)Math.Ceiling(g.MeasureString(r.SizeText, r.SizeFont ?? font).Width);
                    if (r.SizeColW > maxSizeW) maxSizeW = r.SizeColW;
                    if (!r.IsDir && r.FileSize > 0)
                        r.SizeRatio = Math.Max(0.06, Math.Min(1.0, Math.Log10(r.FileSize + 1) / logMax));
                }
            }
            foreach (var b in blocks)
            {
                var r = b.Control as EntryRow;
                if (r != null) r.SizeColW = maxSizeW;
            }

            // 先移除旧续接条（可能随列分布增减），复用或重建
            foreach (var s in _favStrips)
                if (!s.IsDisposed && s.Parent == host) host.Controls.Remove(s);
            _favStrips.Clear();

            int availH = Math.Max(Dpi.S(120), host.ClientSize.Height - Dpi.S(8));
            int totalH = blocks.Sum(b => b.Height + Dpi.S(2));
            int target = Math.Max(availH, (int)Math.Ceiling(totalH / (double)n));
            int[] heights = new int[n];
            for (int c = 0; c < n; c++)
                _favColumns.Add(new ColumnInfo { Index = c, X = left + c * (actualW + gap), Width = actualW });
            var headerInCol = new HashSet<string>(StringComparer.Ordinal);
            int col = 0, y = Dpi.S(4);
            for (int bi = 0; bi < blocks.Count; bi++)
            {
                var b = blocks[bi];
                int step = b.Height + Dpi.S(2);
                // 分组头不孤悬列底：表头自身放得下但第一块内容放不下时，表头一并移到下一列
                int needH = step;
                if (b.IsHeader && bi + 1 < blocks.Count)
                    needH += blocks[bi + 1].Height + Dpi.S(2);
                if (col < n - 1 && y > Dpi.S(4) && y + needH > target)
                {
                    col++;
                    y = Dpi.S(4);
                    headerInCol.Clear();
                }
                int x = left + col * (actualW + gap);
                bool cont = !b.IsHeader && !string.IsNullOrEmpty(b.TopKey) && !headerInCol.Contains(b.TopKey);
                if (b.IsHeader && !b.IsSubHeader) headerInCol.Add(b.TopKey);
                if (cont)
                {
                    var strip = new Panel
                    {
                        Location = new Point(x, y),
                        Size = new Size(Dpi.S(4), b.Height),
                        BackColor = b.TopColor,
                    };
                    host.Controls.Add(strip);
                    _favStrips.Add(strip);
                }
                b.Control.Location = new Point(x + (cont ? Dpi.S(4) : 0), y);
                b.Control.Size = new Size(Math.Max(Dpi.S(80), actualW - (cont ? Dpi.S(4) : 0)), b.Height);
                // 已在容器中的控件只改位置尺寸，不 Remove/Add，避免销毁重建 Win32 句柄造成整表闪烁
                if (b.Control.Parent != host) host.Controls.Add(b.Control);
                var row = b.Control as EntryRow;
                if (row != null) _favColumns[col].Rows.Add(row);
                if (b.Tiles != null) _favColumns[col].Rows.AddRange(b.Tiles);
                y += step;
                if (y > heights[col]) heights[col] = y;
            }
            cy = Math.Max(availH, heights.Max());
            _protoCols = n;
        }

        // 顶层不再渲染“与侧边栏同名”的根分组标题：直接列出一级分组（以及根分组下的直接条目）
        private void _fnRenderRoot(Panel host, FavoriteGroup root, Font font, Font subFont, ref int cy, ref int zebra)
        {
            if (root == null) return;
            int idx = 0;
            int width = Math.Max(Dpi.S(120), host.ClientSize.Width - Dpi.S(18));
            foreach (var p in root.Items.Where(ItemMatches))
            {
                var row = _fnMakeRow(p, true, idx++, font, subFont, zebra++, root);
                row.Highlight = _query;
                row.Location = new Point(Dpi.S(16), cy);
                row.Size = new Size(Math.Max(Dpi.S(100), width - Dpi.S(8)), Dpi.S(24));
                host.Controls.Add(row);
                _rows.Add(row);
                cy += Dpi.S(26);
            }
            foreach (var child in root.Children)
                _fnRenderGroup(host, child, root.Children, 0, font, subFont, ref cy, ref zebra, root);
        }

        private void _fnRenderGroup(Panel host, FavoriteGroup g, List<FavoriteGroup> owner, int depth,
            Font font, Font subFont, ref int cy, ref int zebra, FavoriteGroup parentGroup = null)
        {
            if (g == null || !GroupMatches(g)) return;
            bool open = !string.IsNullOrEmpty(_query) || g.Open;
            int indent = Dpi.S(8) + depth * Dpi.S(14);
            int width = Math.Max(Dpi.S(120), host.ClientSize.Width - indent - Dpi.S(10));

            var header = new GroupHeader(this, g, owner, false)
            {
                Depth = depth,
                ParentGroup = parentGroup,
                Selected = object.ReferenceEquals(g, SelectedGroup),
                Location = new Point(indent, cy),
                Size = new Size(width, Dpi.S(28)),
            };
            host.Controls.Add(header);
            _protoHeaders.Add(header);
            cy += Dpi.S(30);
            if (!open) return;

            int idx = 0;
            foreach (var p in g.Items.Where(ItemMatches))
            {
                var row = _fnMakeRow(p, true, idx++, font, subFont, zebra++, g);
                row.Highlight = _query;
                row.Location = new Point(indent + Dpi.S(8), cy);
                row.Size = new Size(Math.Max(Dpi.S(100), width - Dpi.S(8)), Dpi.S(24));
                host.Controls.Add(row);
                _rows.Add(row);
                cy += Dpi.S(26);
            }
            foreach (var child in g.Children)
                _fnRenderGroup(host, child, g.Children, depth + 1, font, subFont, ref cy, ref zebra, g);
        }

        private void _fnRenderHistory(Panel host, Font font, Font subFont, ref int cy, ref int zebra)
        {
            int width = Math.Max(Dpi.S(120), host.ClientSize.Width - Dpi.S(18));
            var header = new GroupHeader(this, null, null, true)
            {
                Location = new Point(Dpi.S(8), cy),
                Size = new Size(width, Dpi.S(28)),
            };
            host.Controls.Add(header);
            _protoHeaders.Add(header);
            cy += Dpi.S(30);
            if (!_historyOpen) return;
            int idx = 0;
            foreach (var p in Config.RecentFolders.Where(LinkEntry.IsEntryValid).Where(ItemMatches))
            {
                var row = _fnMakeHistRow(p, idx, idx, font, subFont, zebra++);
                row.Highlight = _query;
                row.Location = new Point(Dpi.S(16), cy);
                row.Size = new Size(Math.Max(Dpi.S(100), width - Dpi.S(8)), Dpi.S(24));
                host.Controls.Add(row);
                _rows.Add(row);
                cy += Dpi.S(26);
            }
        }

        internal void SetGroupName(FavoriteGroup g, string name)
        {
            if (g == null || string.IsNullOrEmpty(name)) return;
            g.Name = name;
            _dirty = true; _fnSave();
            RefreshGroupTitleLocal(g);
        }

        internal void SelectGroupHeader(GroupHeader h)
        {
            SelectedGroup = (h == null || h.Virtual) ? null : h.Group;
            foreach (var x in _protoHeaders) { x.Selected = false; x.Invalidate(); }
            if (h != null && !h.Virtual) { h.Selected = true; h.Focus(); h.Invalidate(); }
        }

        // 只重建右侧大纲区，避免展开/折叠时把侧栏、工具栏、标题栏一起刷掉
        internal void RefreshGroupList()
        {
            if (_protoScroll == null) return;
            _favBlocks.Clear();
            _favStrips.Clear();
            int top = _protoScroll.VerticalScroll.Value;
            foreach (var c in _protoScroll.Controls.Cast<Control>().ToList())
            {
                string key = null;
                var row = c as EntryRow;
                if (row != null && row.TriggerBandEnabled) key = RowPoolKey(row.Full, row.Group);
                var head = c as GroupHeader;
                if (head != null && !head.Virtual) key = HeaderPoolKey(head.Group, head.Owner, head.Virtual, head.Depth);
                if (key != null)
                {
                    _protoScroll.Controls.Remove(c);
                    PoolProto(key, c);
                }
                else
                {
                    // 图标网格容器内 tile 仍按 RowPoolKey 回收，避免每次刷新重建图标
                    var grid = c as IconTileGrid;
                    if (grid != null)
                        foreach (Control sub in grid.Controls.Cast<Control>().ToList())
                        {
                            var sr = sub as EntryRow;
                            grid.Controls.Remove(sub);
                            if (sr != null) PoolProto(RowPoolKey(sr.Full, sr.Group), sr);
                            else sub.Dispose();
                        }
                    c.Dispose();
                }
                _rows.Remove(c);
            }
            _rows.RemoveAll(r => r == null || r.IsDisposed || r.Parent == null || object.ReferenceEquals(r.Parent, _protoScroll));
            _protoHeaders.Clear();
            var font = ProtoFont;
            var subFont = ProtoSubFont;
            int cy = Dpi.S(4), zebra = 0;
            if (_curG < 0) _fnRenderHistory(_protoScroll, font, subFont, ref cy, ref zebra);
            else _fnRenderFavoritesColumns(_protoScroll, font, subFont, ref cy, ref zebra);
            _protoScroll.AutoScrollMinSize = new Size(0, cy + Dpi.S(8));
            try { _protoScroll.VerticalScroll.Value = Math.Min(top, Math.Max(0, _protoScroll.AutoScrollMinSize.Height - _protoScroll.Height)); } catch { }
            if (_protoInfo != null && _curG >= 0) _protoInfo.Text = string.Format(I18n.T("proto_cols"), _protoCols) + " · " + _listW + "×" + _fullH;
            _protoScroll.Invalidate(true);
        }

        internal void ToggleGroup(FavoriteGroup g)
        {
            if (g == null || !string.IsNullOrEmpty(_query)) return;
            g.Open = !g.Open;
            _dirty = true; _fnSave();
            // 只重建该分组的内容块：其它分组控件与滚动位置保持不动
            RefreshGroupContentLocal(g);
        }

        // 分组级显示模式：0=列表 → 1=小图标 → 4=极简 → 0（与 WinUI 版同序）
        internal void CycleGroupMode(FavoriteGroup g)
        {
            if (g == null) return;
            int[] modes = { 0, 1, 4 };
            int cur = Array.IndexOf(modes, g.IconMode);
            if (cur < 0) cur = 0;
            g.IconMode = modes[(cur + 1) % modes.Length];
            _dirty = true; _fnSave();
            // 延后重建：当前 Click 尚未派发完，立即重建会让紧随的 Click 落到同坐标的新分组头上（误触两次）
            BeginInvoke((Action)(() => { if (!IsDisposed) RefreshGroupContentLocal(g); }));
        }

        // 单个分组内容变化的局部刷新（拖入条目、展开/收起、切换显示模式、图标尺寸调整）：
        // 只回收并重建该分组的内容块，其余分组控件、工具栏、标题栏与滚动位置全部复用，
        // 避免整表销毁重建导致的闪烁与卡顿；布局缺失/历史分组/搜索过滤时回退到右侧大纲刷新。
        internal void RefreshGroupContentLocal(FavoriteGroup g)
        {
            if (g == null) { RefreshGroupList(); return; }
            // 标题上的条目数（含子分组）随内容变化：先按新数据重算并重绘，标题控件本身复用
            RefreshHeaderCounts(g);
            if (_protoScroll == null || _favBlocks.Count == 0 || _curG < 0 ||
                !string.IsNullOrEmpty(_query))
            {
                RefreshGroupList();
                return;
            }
            // 定位目标分组头块；其后连续的、Group==g 且非头部的块即该分组内容块（子分组是独立 Group）
            int hi = -1;
            for (int i = 0; i < _favBlocks.Count; i++)
                if (_favBlocks[i].IsHeader && object.ReferenceEquals(_favBlocks[i].Group, g)) { hi = i; break; }
            if (hi < 0) { RefreshGroupList(); return; }
            var hb = _favBlocks[hi];
            int from = hi + 1, to = from;
            while (to < _favBlocks.Count && !_favBlocks[to].IsHeader &&
                   object.ReferenceEquals(_favBlocks[to].Group, g)) to++;

            int top = _protoScroll.VerticalScroll.Value;
            var font = ProtoFont;
            var subFont = ProtoSubFont;
            int left, gap, n, actualW;
            FavColMetrics(_protoScroll, out left, out gap, out n, out actualW);

            // 只回收该分组内容块（图标网格里 tile 仍按 RowPoolKey 入池复用）
            for (int i = from; i < to; i++)
                RecycleFavBlock(_favBlocks[i].Control);
            _favBlocks.RemoveRange(from, to - from);

            // 按当前数据与显示模式重新生成该分组内容块
            int zebra = 0;
            var fresh = new List<LayoutBlock>();
            CollectGroupContent(g, hb.Owner, hb.Depth, hb.TopKey, hb.TopColor, fresh, font, subFont, actualW, ref zebra);
            _favBlocks.InsertRange(from, fresh);
            foreach (var b in fresh)
                if (b.Control.Parent != _protoScroll) _protoScroll.Controls.Add(b.Control);
            // 分组头模式按钮字形由 Group.IconMode 决定，刷新图标即可（头控件本身复用）
            hb.Control.Invalidate();

            int cy = Dpi.S(4);
            _fnLayoutFavBlocks(_protoScroll, font, ref cy);
            _protoScroll.AutoScrollMinSize = new Size(0, cy + Dpi.S(8));
            try { _protoScroll.VerticalScroll.Value = Math.Min(top, Math.Max(0, _protoScroll.AutoScrollMinSize.Height - _protoScroll.Height)); } catch { }
            _protoScroll.Invalidate(true);
        }

        // 重算该分组及其祖先标题上的条目数（含子分组）并重绘：标题控件复用，不重建
        private void RefreshHeaderCounts(FavoriteGroup g)
        {
            if (g == null) return;
            foreach (var h in _protoHeaders)
            {
                if (h == null || h.IsDisposed || h.Virtual || h.Group == null) continue;
                // 自身与所有祖先（计数含子分组，子组变化会传导到父标题）
                if (!object.ReferenceEquals(h.Group, g) && !IsDescendant(h.Group, g)) continue;
                h.ItemCount = CountGroupItems(h.Group);
                h.Invalidate();
            }
        }

        // 分组改名/换色：只在原控件上重绘（名称/配色/模式字形都在 OnPaint 里动态读取），不重建任何控件
        internal void RefreshGroupTitleLocal(FavoriteGroup g)
        {
            if (g == null) { RefreshGroupList(); return; }
            foreach (var h in _protoHeaders)
                if (h != null && !h.IsDisposed && !h.Virtual && object.ReferenceEquals(h.Group, g))
                    h.Invalidate();
        }

        // 图标上 Ctrl+滚轮：调整光标所在分组的独立小图标尺寸（48~180，步进 4），
        // 只重建该分组内容块，保留滚动位置与其它分组控件。
        internal bool AdjustIconSizeAt(Point screenPt, int dir)
        {
            if (IsDisposed || _protoScroll == null || _curG < 0 || !string.IsNullOrEmpty(_query)) return false;
            FavoriteGroup target = null;
            foreach (var b in _favBlocks)
            {
                if (b.IsHeader || b.Group == null || b.Group.IconMode != 1 || b.Tiles == null) continue;
                foreach (var t in b.Tiles)
                {
                    if (t == null || t.IsDisposed || !t.Visible) continue;
                    if (t.RectangleToScreen(t.ClientRectangle).Contains(screenPt)) { target = b.Group; break; }
                }
                if (target != null) break;
            }
            if (target == null) return false;
            int cur = GroupIconSize(target);
            int next = Math.Max(48, Math.Min(180, cur + dir * 4));
            if (next == cur) return true;
            target.IconSize = next;
            _dirty = true;
            _fnSave();
            RefreshGroupContentLocal(target);
            if (!IsDisposed && _protoScroll.IsHandleCreated) _protoScroll.Update();
            return true;
        }

        // 回收单个内容块控件：图标网格拆出 tile 入池、网格销毁；列表行入池；其它直接销毁
        private void RecycleFavBlock(Control c)
        {
            if (c == null || c.IsDisposed) return;
            var grid = c as IconTileGrid;
            if (grid != null)
            {
                foreach (Control sub in grid.Controls.Cast<Control>().ToList())
                {
                    var sr = sub as EntryRow;
                    grid.Controls.Remove(sub);
                    if (sr != null) PoolProto(RowPoolKey(sr.Full, sr.Group), sr);
                    else sub.Dispose();
                }
                if (grid.Parent != null) grid.Parent.Controls.Remove(grid);
                grid.Dispose();
                return;
            }
            var row = c as EntryRow;
            if (row != null && row.TriggerBandEnabled)
            {
                if (c.Parent != null) c.Parent.Controls.Remove(c);
                PoolProto(RowPoolKey(row.Full, row.Group), c);
                return;
            }
            if (c.Parent != null) c.Parent.Controls.Remove(c);
            c.Dispose();
        }

        internal void ToggleHistory()
        {
            _historyOpen = !_historyOpen;
            // 展开/收起历史只影响右侧大纲，标题栏与工具栏保持不动
            _fnRefreshGroupTreeLocal();
        }

        private void _fnAddTopGroup()
        {
            string name = PromptDialog.Show(I18n.T("group_name"), I18n.T("add_group"));
            if (string.IsNullOrEmpty(name)) return;
            var colors = new[] { "#4a7ab5", "#d99a1c", "#c0587a", "#3a8a5a", "#7a5ac0", "#b8603a" };
            var g = new FavoriteGroup(name, colors[Config.FavoriteGroups.Count % colors.Length]);
            Config.FavoriteGroups.Add(g);
            _curG = Config.FavoriteGroups.Count - 1;
            _lastFavG = _curG;
            Config.FavoriteCurGroup = _curG;
            SelectedGroup = g;
            _dirty = true; _fnSave();
            // 新分组只影响右侧大纲：局部重建大纲，标题栏/工具栏/窗口尺寸复用
            _fnRefreshGroupTreeLocal();
        }

        private void _fnAddSubGroup(FavoriteGroup parent)
        {
            if (parent == null) return;
            string name = PromptDialog.Show(I18n.T("group_name"), I18n.T("add_group"));
            if (string.IsNullOrEmpty(name)) return;
            var colors = new[] { "#4a7fc1", "#7a6fd0", "#c4567a", "#d9961a", "#3d8b5a", "#2fa3a3" };
            parent.Children.Add(new FavoriteGroup(name, colors[parent.Children.Count % colors.Length]));
            parent.Open = true;
            _dirty = true; _fnSave();
            // 子分组只影响右侧大纲：局部重建大纲即可
            _fnRefreshGroupTreeLocal();
        }

        internal void OpenGroupMenu(GroupHeader h)
        {
            if (h == null) return;
            if (h.Virtual)
            {
                var hm = new ContextMenuStrip { ShowImageMargin = false, BackColor = Config.BG, ForeColor = Config.FG };
                hm.Items.Add(_historyOpen ? I18n.T("fold_list") : I18n.T("settings_expand"), null, delegate { ToggleHistory(); });
                hm.Show(Cursor.Position);
                return;
            }
            var g = h.Group;
            if (g == null) return;
            var m = new ContextMenuStrip { ShowImageMargin = false, BackColor = Config.BG, ForeColor = Config.FG,
                Font = new Font(Config.FontName, Config.FontSize) };
            m.Renderer = new ToolStripProfessionalRenderer(new DarkColorTable());
            m.Items.Add(I18n.T("add_sub_group"), null, delegate { _fnAddSubGroup(g); });
            m.Items.Add(I18n.T("rename"), null, delegate
            {
                string nn = PromptDialog.Show(I18n.T("group_name"), g.Name);
                if (string.IsNullOrEmpty(nn)) return;
                g.Name = nn;
                _dirty = true; _fnSave();
                // 标题文字与计数在 OnPaint 里动态读取：只重绘该标题控件
                RefreshGroupTitleLocal(g);
            });
            // 文件夹分组：设定分组内显示的文件数量（默认 10）
            if (!string.IsNullOrEmpty(g.Folder))
                m.Items.Add(I18n.T("grp_file_count") + "…", null, delegate
                {
                    string s = PromptDialog.Show(I18n.T("grp_file_count"), g.FolderCount.ToString());
                    int n;
                    if (!int.TryParse((s ?? "").Trim(), out n)) return;
                    n = Math.Max(1, Math.Min(200, n));
                    if (n == g.FolderCount) return;
                    g.FolderCount = n;
                    g.Items.Clear();
                    g.Items.AddRange(FolderGroupItems(g.Folder, n));
                    _dirty = true; _fnSave();
                    RefreshGroupContentLocal(g);
                });
            int[] modeVals = { 0, 1, 4 };
            string[] modeKeys = { "fav_mode_list", "fav_mode_small", "fav_mode_minimal" };
            for (int mi = 0; mi < modeVals.Length; mi++)
            {
                int mv = modeVals[mi];
                bool isCur = g.IconMode == mv;
                var item = m.Items.Add((isCur ? "✓ " : "   ") + I18n.T(modeKeys[mi]), null, delegate
                {
                    if (g.IconMode == mv) return;
                    g.IconMode = mv;
                    _dirty = true; _fnSave();
                    // 只重建该分组的内容块，其它分组与滚动位置保持不动
                    RefreshGroupContentLocal(g);
                });
            }
            m.Items.Add(I18n.T("group_color"), null, delegate
            {
                using (var cd = new ColorDialog { Color = ColorTranslator.FromHtml(g.Color) })
                    if (cd.ShowDialog() == DialogResult.OK)
                    {
                        g.Color = "#" + cd.Color.R.ToString("x2") + cd.Color.G.ToString("x2") + cd.Color.B.ToString("x2");
                        _dirty = true; _fnSave();
                        _fnRefreshGroupTreeLocal();   // 换色影响标题底色与跨列续接色条
                    }
            });
            if (h.Owner != null)
                m.Items.Add(I18n.T("group_remove"), null, delegate
                {
                    h.Owner.Remove(g);
                    if (h.ParentGroup != null)
                    {
                        h.ParentGroup.Items.AddRange(g.Items);
                        h.ParentGroup.Children.AddRange(g.Children);
                    }
                    _dirty = true; _fnSave();
                    _fnRefreshGroupTreeLocal();   // 分组树变了：只重建右侧大纲
                });
            m.Show(Cursor.Position);
        }

        private static bool IsDescendant(FavoriteGroup root, FavoriteGroup node)
        {
            if (root == null || node == null) return false;
            foreach (var c in root.Children)
                if (object.ReferenceEquals(c, node) || IsDescendant(c, node)) return true;
            return false;
        }

        // 分组拖动：zone 0=插到目标前，1=成为目标子分组，2=插到目标后
        private void MoveGroup(FavoriteGroup target, FavoriteGroup dragged, int zone)
        {
            if (target == null || dragged == null || object.ReferenceEquals(target, dragged)) return;
            if (IsDescendant(dragged, target)) return;
            List<FavoriteGroup> owner; int idx; FavoriteGroup parent; List<FavoriteGroup> grandOwner;
            if (!FindGroupLoc(Config.FavoriteGroups, dragged, out owner, out idx, out parent, out grandOwner)) return;
            owner.RemoveAt(idx);
            if (zone == 1)
            {
                target.Children.Add(dragged);
                target.Open = true;
            }
            else
            {
                List<FavoriteGroup> toOwner; int ti; FavoriteGroup tp; List<FavoriteGroup> tg;
                if (!FindGroupLoc(Config.FavoriteGroups, target, out toOwner, out ti, out tp, out tg)) return;
                toOwner.Insert(zone == 0 ? Math.Max(0, ti) : Math.Min(toOwner.Count, ti + 1), dragged);
            }
            SelectedGroup = dragged;
            _dirty = true; _fnSave();
            // 拖动只改变大纲层级：局部重建右侧大纲，不改动标题栏与窗口
            _fnRefreshGroupTreeLocal();
        }

        // 外部文件落在多列面板的空白区时，按落点找归属分组：
        // 先直接命中分组标题；否则取同列中位于落点上方、离落点最近的标题（即该区块的分组）。
        // 这样空白区拖放也能进指定分组/子分组，而不是一律落到 CurrentGroup。
        private GroupHeader _fnDropHeaderAt(Point screenPt)
        {
            Panel host = _protoScroll;
            if (host == null || host.IsDisposed) return null;
            Point client = host.PointToClient(screenPt);
            Point content = new Point(client.X - host.AutoScrollPosition.X, client.Y - host.AutoScrollPosition.Y);
            GroupHeader direct = null, nearest = null;
            foreach (var h in _protoHeaders)
            {
                if (h == null || h.IsDisposed || !h.Visible || h.Virtual || h.Group == null) continue;
                if (h.Bounds.Contains(content)) { direct = h; break; }
                if (content.X >= h.Left && content.X < h.Left + h.Width && h.Top <= content.Y)
                {
                    if (nearest == null || h.Top > nearest.Top) nearest = h;
                }
            }
            return direct ?? nearest;
        }

        private void _fnHighlightDropHeader(GroupHeader target)
        {
            foreach (var h in _protoHeaders)
            {
                if (h == null || h.IsDisposed) continue;
                bool on = object.ReferenceEquals(h, target);
                if (h.DragOverState != on || h.DropZone != -1)
                {
                    h.DragOverState = on;
                    h.DropZone = -1;
                    h.Invalidate();
                }
            }
        }

        internal void DragEnterGroup(GroupHeader h, DragEventArgs e)
        {
            if (h == null || e == null) return;
            if (e.Data.GetDataPresent(GroupDragFmt) || e.Data.GetDataPresent(DragFmtRow)) e.Effect = DragDropEffects.Move;
            else if (!h.Virtual && e.Data.GetDataPresent(DataFormats.FileDrop))
            {
                e.Effect = (e.KeyState & 4) != 0 ? DragDropEffects.Move : DragDropEffects.Copy;
                // 外部文件拖到文件夹分组标题上：立即弹出该文件夹的级联列表（含子级联），
                // 让文件可以直接拖进子文件夹，而不是只能落进分组
                ShowFolderGroupDropCascade(h);
            }
            else if (!h.Virtual && LinkEntry.HasLinkData(e.Data))
                e.Effect = DragDropEffects.Copy;   // 浏览器链接可直接拖到分组标题落组
        }

        internal void DragOverGroup(GroupHeader h, DragEventArgs e, int zone)
        {
            if (h == null || e == null) return;
            foreach (var x in _protoHeaders)
            {
                if (x == null || x.IsDisposed) continue;
                if (x.DragOverState || x.DropZone != -1) { x.DragOverState = false; x.DropZone = -1; x.Invalidate(); }
            }
            bool group = e.Data.GetDataPresent(GroupDragFmt);
            bool row = e.Data.GetDataPresent(DragFmtRow);
            if (group) { h.DropZone = zone; e.Effect = DragDropEffects.Move; h.Invalidate(); }
            else if (row) { h.DragOverState = true; e.Effect = DragDropEffects.Move; h.Invalidate(); }
            else if (!h.Virtual && e.Data.GetDataPresent(DataFormats.FileDrop))
            {
                // 外部文件拖到分组标题 = 归入该分组（支持子分组）
                h.DragOverState = true;
                h.DropZone = -1;
                e.Effect = (e.KeyState & 4) != 0 ? DragDropEffects.Move : DragDropEffects.Copy;
                h.Invalidate();
            }
            else if (!h.Virtual && LinkEntry.HasLinkData(e.Data))
            {
                // 浏览器链接拖到分组标题 = 高亮并归入该分组
                h.DragOverState = true;
                h.DropZone = -1;
                e.Effect = DragDropEffects.Copy;
                h.Invalidate();
            }
            else e.Effect = DragDropEffects.None;
        }

        internal void DragLeaveGroup(GroupHeader h)
        {
            if (h != null) { h.DragOverState = false; h.DropZone = -1; }
        }

        internal void DropOnGroup(GroupHeader h, DragEventArgs e, int zone)
        {
            if (h == null || e == null) return;
            foreach (var x in _protoHeaders) { x.DragOverState = false; x.DropZone = -1; }
            var gd = e.Data.GetData(GroupDragFmt) as GroupDragData;
            if (gd != null && gd.Group != null && !h.Virtual) { MoveGroup(h.Group, gd.Group, zone); return; }
            if (h.Virtual) return;
            var rd = e.Data.GetData(DragFmtRow) as RowDragData;
            if (rd != null && rd.Paths.Count > 0)
            {
                // 内部行拖动优先于 FileDrop 分支（拖动数据同时带 FileDrop，先判会变成"复制"）
                FavoriteGroup srcGroup = rd.FromGroup;
                if (srcGroup == null && rd.FromG.HasValue && rd.FromG.Value >= 0 && rd.FromG.Value < Config.FavoriteGroups.Count)
                    srcGroup = Config.FavoriteGroups[rd.FromG.Value];
                RemoveDraggedSources(rd);   // 跨组移动：先从源分组移除，不是复制
                int at = h.Group.Items.Count;
                foreach (var p in rd.Paths)
                    if (!h.Group.Items.Contains(p, StringComparer.OrdinalIgnoreCase)) h.Group.Items.Insert(at++, p);
                h.Group.Open = true;
                _fnClearSelection();
                _dirty = true; _fnSave();
                RefreshGroupContentLocal(h.Group);
                if (srcGroup != null && !object.ReferenceEquals(srcGroup, h.Group))
                    RefreshGroupContentLocal(srcGroup);
                return;
            }
            // 外部文件拖到分组标题（含子分组）→ 直接归入该分组
            var files = e.Data.GetData(DataFormats.FileDrop) as string[];
            if (files != null && files.Length > 0) { AddFilesToGroup(h.Group, files); return; }
            // 浏览器链接拖到分组标题（含子分组）→ 直接归入该分组（局部刷新）
            string link;
            if (LinkEntry.TryGetDroppedLink(e.Data, out link))
            {
                if (string.IsNullOrEmpty(link) || h.Group.Items.Contains(link, StringComparer.OrdinalIgnoreCase)) return;
                h.Group.Items.Insert(0, link);
                h.Group.Open = true;
                _dirty = true; _fnSave();
                RefreshGroupContentLocal(h.Group);
            }
        }

        internal static void RemoveDraggedSources(RowDragData rd)
        {
            if (rd == null) return;
            foreach (var p in rd.Paths)
            {
                if (rd.FromGroup != null) rd.FromGroup.Items.RemoveAll(x => string.Equals(x, p, StringComparison.OrdinalIgnoreCase));
                else if (rd.FromG.HasValue && rd.FromG.Value < Config.FavoriteGroups.Count)
                    Config.FavoriteGroups[rd.FromG.Value].Items.RemoveAll(x => string.Equals(x, p, StringComparison.OrdinalIgnoreCase));
                else if (rd.FromH.HasValue)
                    Config.RecentFolders.RemoveAll(x => string.Equals(x, p, StringComparison.OrdinalIgnoreCase));
            }
        }
    }

    // 原型式分组标题：箭头 + 色点 + 名称 + 前 5 项图标预览 + 计数 + ⋯ 菜单
    internal class GroupHeader : Control
    {
        private readonly EntryListForm _form;
        private bool _hover;
        private Font _titleFont;
        private int _fontDepth = -1;     // 当前标题字体对应的层级（层级变浅/变深时换字号）
        private Point? _dragStart;
        private bool _colDragging;
        private int _colDragStartScreenX, _colDragStartW;

        internal FavoriteGroup Group;
        internal List<FavoriteGroup> Owner;
        internal FavoriteGroup ParentGroup;
        internal int Depth;
        internal bool Virtual;
        internal bool DragOverState;
        internal bool Selected;
        internal bool SubStyle;
        internal bool InlinePlus;
        internal int ItemCount;
        internal int DropZone = -1;   // 0=前 1=内 2=后

        internal GroupHeader(EntryListForm form, FavoriteGroup group, List<FavoriteGroup> owner, bool virtualHeader)
        {
            _form = form;
            Group = group;
            Owner = owner;
            Virtual = virtualHeader;
            // 跟随"列表外观·标题字体"设置，并按层级递减字号（见 LevelFont）
            _titleFont = LevelFont(0);
            _fontDepth = 0;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.ResizeRedraw, true);
            AllowDrop = true;
            TabStop = true;
            Cursor = Cursors.Hand;
        }

        // 不同层级用不同尺寸的标题文字：顶层=标题字体，一级子分组-1，二级及更深-2（下限 7.5pt）
        private static Font LevelFont(int depth)
        {
            Font f = Config.ListTitleFont();
            float shrink = depth <= 0 ? 0f : (depth == 1 ? 1f : 2f);
            if (shrink <= 0f) return f;
            try
            {
                var lf = new Font(f.FontFamily, Math.Max(7.5f, f.Size - shrink), f.Style);
                f.Dispose();
                return lf;
            }
            catch { return f; }
        }

        internal void Bind(FavoriteGroup group, List<FavoriteGroup> owner, bool virtualHeader, int depth,
            FavoriteGroup parentGroup, bool subStyle, bool inlinePlus, int itemCount, bool selected)
        {
            Group = group;
            Owner = owner;
            Virtual = virtualHeader;
            Depth = depth;
            ParentGroup = parentGroup;
            SubStyle = subStyle;
            InlinePlus = inlinePlus;
            ItemCount = itemCount;
            Selected = selected;
            DragOverState = false;
            DropZone = -1;
            _hover = false;
            _dragStart = null;
            _colDragging = false;
            if (_fontDepth != depth)
            {
                var old = _titleFont;
                _titleFont = LevelFont(depth);
                _fontDepth = depth;
                if (old != null && !object.ReferenceEquals(old, _titleFont)) old.Dispose();
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && _titleFont != null) _titleFont.Dispose();
            base.Dispose(disposing);
        }

        // 顶层分组右侧边界可拖动调整列宽（不显示手柄按钮，仅光标变左右箭头）
        private bool TopCol { get { return InlinePlus && !Virtual && !SubStyle; } }
        // 选项按钮（纵向 3 个粗点）：顶层与子分组均贴最右缘（子分组尺寸略小），顺序与一级一致=[模式][三点]
        private Rectangle MenuRect
        {
            get
            {
                if (Virtual || Group == null) return Rectangle.Empty;
                if (SubStyle)
                {
                    int sz = Dpi.S(14);
                    return new Rectangle(Width - Dpi.S(26), (Height - sz) / 2, sz, sz);
                }
                return new Rectangle(Width - Dpi.S(26), (Height - Dpi.S(20)) / 2, Dpi.S(18), Dpi.S(20));
            }
        }
        // 列宽拖拽区：顶层分组最右缘的隐形窄条，鼠标移入时光标成 SizeWE
        private Rectangle ColGripRect { get { return TopCol ? new Rectangle(Width - Dpi.S(8), 0, Dpi.S(8), Height) : Rectangle.Empty; } }
        // 模式按钮：显示在三点按钮左侧（子分组与顶层顺序一致），均随标题高度纵向居中
        private Rectangle ModeRect
        {
            get
            {
                if (Virtual || Group == null) return Rectangle.Empty;
                return SubStyle
                    ? new Rectangle(Width - Dpi.S(26) - Dpi.S(20), (Height - Dpi.S(20)) / 2, Dpi.S(20), Dpi.S(20))
                    : new Rectangle(Width - Dpi.S(50), (Height - Dpi.S(20)) / 2, Dpi.S(20), Dpi.S(20));
            }
        }
        private Rectangle ArrowRect { get { return new Rectangle(Dpi.S(4), Dpi.S(3), Dpi.S(16), Height - Dpi.S(6)); } }
        private Rectangle NameRect
        {
            get
            {
                int right = Width;
                var mode = ModeRect; if (!mode.IsEmpty) right = Math.Min(right, mode.Left);
                var menu = MenuRect; if (!menu.IsEmpty) right = Math.Min(right, menu.Left);
                return new Rectangle(Dpi.S(26), Dpi.S(2), Math.Max(Dpi.S(20), right - Dpi.S(32)), Height - Dpi.S(4));
            }
        }

        // 文件夹分组（"显示前10个文件"出来的一类）在名称前显示文件夹图标，与普通分组区分
        private Image FolderIcon()
        {
            if (Virtual || Group == null || string.IsNullOrEmpty(Group.Folder)) return null;
            return Directory.Exists(Group.Folder)
                ? PopupForm.GetEntryIconFor(Group.Folder)
                : PopupForm.GetEntryIcon();
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (_colDragging)
            {
                int dx = Dpi.UnS(Cursor.Position.X - _colDragStartScreenX);
                int w = Math.Max(120, Math.Min(420, _colDragStartW + dx));
                if (w != Config.EntryColW)
                {
                    Config.EntryColW = w;
                    Program.SaveConfigDebounced();
                    _form.ApplyColumnWidthChange();
                }
                return;
            }
            Cursor = ColGripRect.Contains(e.Location) ? Cursors.SizeWE : Cursors.Hand;
            if (!_hover) { _hover = true; Invalidate(); }
            if (!_dragStart.HasValue) return;
            if (Math.Abs(e.X - _dragStart.Value.X) + Math.Abs(e.Y - _dragStart.Value.Y) < 4) return;
            _dragStart = null;
            var data = new DataObject();
            data.SetData(EntryListForm.GroupDragFmt, new EntryListForm.GroupDragData { Group = Group });
            try { DoDragDrop(data, DragDropEffects.Move); } catch { }
        }

        // 文件夹分组标题悬停：延时弹出该文件夹的级联列表（与行悬停同语义）
        protected override void OnMouseEnter(EventArgs e)
        {
            base.OnMouseEnter(e);
            _hover = true; Invalidate();
            _form.HoverFolderGroupHeader(this);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (_hover) { _hover = false; Invalidate(); }
            _form.StopFolderGroupHeaderHover();
            _form.DragLeaveGroup(this);
        }

        protected override void OnClick(EventArgs e)
        {
            base.OnClick(e);
            var pt = PointToClient(Cursor.Position);
            if (ColGripRect.Contains(pt)) return;
            if (ModeRect.Contains(pt)) { _form.CycleGroupMode(Group); return; }
            if (MenuRect.Contains(pt)) { _form.OpenGroupMenu(this); return; }
            if (Virtual) { _form.ToggleHistory(); return; }
            if (ArrowRect.Contains(pt)) { _form.ToggleGroup(Group); return; }
            // 对话框场景点文件夹分组标题 = 让对话框进入该分组文件夹
            if (DialogSupport.IsInDialogScene() && Group != null && !string.IsNullOrEmpty(Group.Folder))
            {
                _form.ActivateFolderGroup(this);
                return;
            }
            _form.SelectGroupHeader(this);
        }

        protected override bool IsInputKey(Keys keyData)
        {
            if ((keyData & Keys.KeyCode) == Keys.Tab) return true;
            return base.IsInputKey(keyData);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.KeyCode == Keys.Tab && !Virtual && Group != null && !e.Handled)
            {
                e.SuppressKeyPress = true;
                e.Handled = true;
                _form.IndentGroup(Group, e.Shift, null);
            }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            _dragStart = null;
            if (e.Button != MouseButtons.Left || Virtual || Group == null) return;
            if (ColGripRect.Contains(e.Location))
            {
                _colDragging = true;
                _colDragStartScreenX = Cursor.Position.X;
                _colDragStartW = Config.EntryColW;
                try { Capture = true; } catch { }
                return;
            }
            if (object.ReferenceEquals(Group, _form.CurrentGroup())) return;
            if (MenuRect.Contains(e.Location) || ArrowRect.Contains(e.Location) || ModeRect.Contains(e.Location)) return;
            _dragStart = e.Location;
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (_colDragging)
            {
                _colDragging = false;
                try { Capture = false; } catch { }
                Program.FlushConfigSave();
                return;
            }
            _dragStart = null;
        }

        private int ZoneAt(Point pt)
        {
            if (pt.Y < Height * 0.30) return 0;
            if (pt.Y > Height * 0.70) return 2;
            return 1;
        }

        protected override void OnDragEnter(DragEventArgs e) { base.OnDragEnter(e); _form.DragEnterGroup(this, e); }
        protected override void OnDragOver(DragEventArgs e)
        {
            base.OnDragOver(e);
            _form.DragOverGroup(this, e, ZoneAt(PointToClient(new Point(e.X, e.Y))));
        }
        protected override void OnDragLeave(EventArgs e) { base.OnDragLeave(e); _form.DragLeaveGroup(this); }
        protected override void OnDragDrop(DragEventArgs e)
        {
            base.OnDragDrop(e);
            _form.DropOnGroup(this, e, ZoneAt(PointToClient(new Point(e.X, e.Y))));
        }

        // 仅“文件夹分组”（作为文件夹显示，Group.Folder 非空）在对话框场景下加下划线；
        // 普通收藏分组（如 收藏/exe/ob）不加
        private bool IsUnderlinedFolderGroup()
        {
            return !Virtual && Group != null && !string.IsNullOrEmpty(Group.Folder)
                && DialogSupport.IsInDialogScene();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            TextPaint.Begin(g);
            Color color = Virtual ? Config.Accent : ColorTranslator.FromHtml(Group.Color);
            bool open = Virtual || !string.IsNullOrEmpty(_form.QueryText) || Group.Open;
            string arrow = open ? "▼" : "▶";
            if (SubStyle)
            {
                Color bg = DragOverState ? Config.ListDrop : (_hover ? Config.ListHv : Config.ListBg);
                using (var b = new SolidBrush(bg)) g.FillRectangle(b, 0, 0, Width, Height);
                using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                using (var br = new SolidBrush(Config.ListMu)) g.DrawString(arrow, Font, br, ArrowRect, sf);
                var mr = ModeRect;
                var menu = MenuRect;
                int rightBtn = Math.Min(mr.IsEmpty ? Width : mr.Left, menu.IsEmpty ? Width : menu.Left);
                int nameX = Dpi.S(30);
                Image folder = FolderIcon();
                if (folder != null)
                {
                    // 文件夹分组：名称前显示文件夹图标
                    g.DrawImage(folder, Dpi.S(20), (Height - Dpi.S(14)) / 2f, Dpi.S(14), Dpi.S(14));
                    nameX = Dpi.S(40);
                }
                else
                    nameX = Dpi.S(26);
                Font titleFont = IsUnderlinedFolderGroup() ? TextPaint.Underline(_titleFont) : _titleFont;
                string name = RowLabel.MidEllipsis(g, Group.Name, titleFont, Math.Max(Dpi.S(20), rightBtn - nameX - Dpi.S(8)));
                using (var b = new SolidBrush(Config.ListFg))
                    g.DrawString(name, titleFont, b, nameX, (Height - titleFont.Height) / 2f);
                float nx = nameX + g.MeasureString(name, titleFont).Width + Dpi.S(6);
                if (nx < rightBtn - Dpi.S(6))
                    using (var p = new Pen(Config.ListMu) { DashStyle = System.Drawing.Drawing2D.DashStyle.Dash })
                        g.DrawLine(p, nx, Height / 2f, rightBtn - Dpi.S(6), Height / 2f);
                PaintModeButton(g);
                PaintMenuButton(g);
                return;
            }

            // 原型：顶层分组标题 = 分组色 15% 混入面板底
            Color normalBg = Depth == 0 && !Virtual ? EntryListForm.BlendColor(color, 15, Config.ListBg) : Config.ListBg;
            Color bg2 = DragOverState ? Config.ListDrop : (_hover ? Config.ListHv : normalBg);
            var rowRect = new RectangleF(0.5f, 0.5f, Width - 1, Height - 1);
            using (var path = RowLabel.RoundRect(rowRect, 5f))
            using (var b = new SolidBrush(bg2)) g.FillPath(b, path);
            if (Selected)
                using (var path = RowLabel.RoundRect(rowRect, 5f))
                using (var p = new Pen(Config.Accent, 2)) g.DrawPath(p, path);
            if (DragOverState)
                using (var path = RowLabel.RoundRect(new RectangleF(2.5f, 2.5f, Width - 5, Height - 5), 4f))
                using (var p = new Pen(color, 2)) g.DrawPath(p, path);
            if (DropZone == 0)
                using (var p = new Pen(color, 3)) g.DrawLine(p, 2, 1, Width - 2, 1);
            else if (DropZone == 2)
                using (var p = new Pen(color, 3)) g.DrawLine(p, 2, Height - 2, Width - 2, Height - 2);
            else if (DropZone == 1)
                using (var path = RowLabel.RoundRect(new RectangleF(2.5f, 2.5f, Width - 5, Height - 5), 4f))
                using (var p = new Pen(color, 2)) { p.DashStyle = System.Drawing.Drawing2D.DashStyle.Dash; g.DrawPath(p, path); }

            using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
            using (var b = new SolidBrush(Config.ListMu))
                g.DrawString(arrow, Font, b, ArrowRect, sf);
            Image folderBig = FolderIcon();

            // 收藏数量紧贴分组名称，以括号显示（如"收藏 (11)"）
            string name2 = Virtual ? ("🕘 " + I18n.T("hist_bar")) : Group.Name;
            string countTxt = " (" + ItemCount + ")";
            float countW = TextRenderer.MeasureText(g, countTxt, _titleFont,
                new Size(int.MaxValue, int.MaxValue), TextFormatFlags.NoPadding | TextFormatFlags.SingleLine).Width;
            int iconW = folderBig != null ? Dpi.S(18) : 0;
            Font hdrFont = IsUnderlinedFolderGroup() ? TextPaint.Underline(_titleFont) : _titleFont;
            string shown = RowLabel.MidEllipsis(g, name2, hdrFont, Math.Max(Dpi.S(20), NameRect.Width - countW - iconW));
            float nameY = (Height - hdrFont.Height) / 2f;
            if (folderBig != null)
                g.DrawImage(folderBig, NameRect.X, (Height - Dpi.S(16)) / 2f, Dpi.S(16), Dpi.S(16));
            using (var b = new SolidBrush(Config.ListFg))
                g.DrawString(shown, hdrFont, b, NameRect.X + iconW, nameY);
            float shownW = TextRenderer.MeasureText(g, shown, hdrFont,
                new Size(int.MaxValue, int.MaxValue), TextFormatFlags.NoPadding | TextFormatFlags.SingleLine).Width;
            using (var b = new SolidBrush(Config.ListMu))
                g.DrawString(countTxt, _titleFont, b, NameRect.X + iconW + shownW, nameY);
            PaintModeButton(g);
            PaintMenuButton(g);
        }

        // 选项按钮：纵向 3 个粗点（⋮）；子分组用更小的一档
        private void PaintMenuButton(Graphics g)
        {
            var mr = MenuRect;
            if (mr.IsEmpty) return;
            if (SubStyle && _hover)
                using (var path = RowLabel.RoundRect(new RectangleF(mr.X, mr.Y, mr.Width, mr.Height), 3f))
                using (var b = new SolidBrush(Config.ListHv)) g.FillPath(b, path);
            using (var b = new SolidBrush(Config.ListFg))
            {
                float cx = mr.Left + mr.Width / 2f;
                int cy = mr.Top + mr.Height / 2;
                int r = Math.Max(2, Dpi.S(SubStyle ? 1 : 2));
                int step = Dpi.S(SubStyle ? 4 : 6);
                for (int i = -1; i <= 1; i++)
                    g.FillEllipse(b, cx - r, cy + i * step - r, r * 2, r * 2);
            }
        }

        // 分组级显示模式切换：列表 → 小图标 → 极简（与 WinUI 版同序同字形）
        private void PaintModeButton(Graphics g)
        {
            var mr = ModeRect;
            if (mr.IsEmpty) return;
            int mode = Group.IconMode == 4 ? 4 : (Group.IconMode == 1 ? 1 : 0);
            string glyph = mode == 4 ? "\uE762" : (mode == 1 ? "\uE80A" : "\uE8FD");
            if (_hover && !SubStyle)
                using (var path = RowLabel.RoundRect(new RectangleF(mr.X, mr.Y, mr.Width, mr.Height), 3f))
                using (var b = new SolidBrush(Config.ListHv)) g.FillPath(b, path);
            using (var f = new Font("Segoe MDL2 Assets", Math.Max(9f, _titleFont.Size - 1f)))
            using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
            using (var b = new SolidBrush(Config.ListFg))
                g.DrawString(glyph, f, b, mr, sf);
        }
    }

    // 右下角可见缩放手柄（Enabled=false，不拦截窗体的 NC 命中缩放）
    internal sealed class ResizeGrip : Control
    {
        public ResizeGrip()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.SupportsTransparentBackColor, true);
            Enabled = false;
            BackColor = Color.Transparent;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            var g = e.Graphics;
            using (var p = new Pen(Config.ListMu, 1))
            {
                for (int i = 4; i <= 12; i += 4)
                    g.DrawLine(p, i, Height - 1, Width - 1, i);
            }
        }
    }
}
