using System;
using System.Runtime.InteropServices;
using System.Text;

namespace HoverExplorer
{
    // Windows shell 原生右键菜单：通过 IContextMenu COM 接口弹出资源管理器同款菜单
    internal static class ShellContextMenu
    {
        [StructLayout(LayoutKind.Sequential)]
        struct CMINVOKECOMMANDINFOEX
        {
            public int cbSize;
            public int fMask;          // CMIC_MASK_UNICODE = 0x4000
            public IntPtr hwnd;
            public IntPtr lpVerb;      // MAKEINTRESOURCE 偏移（指针值=偏移数字）
            public IntPtr lpParameters;
            public IntPtr lpDirectory;
            public int nShow;
            public int dwHotKey;
            public IntPtr hIcon;
            [MarshalAs(UnmanagedType.LPWStr)] public string lpVerbW;
            [MarshalAs(UnmanagedType.LPWStr)] public string lpParametersW;
            [MarshalAs(UnmanagedType.LPWStr)] public string lpDirectoryW;
            [MarshalAs(UnmanagedType.LPWStr)] public string lpTitleW;
            // ptInvoke 不可省：EX 版结构必须完整，否则 cbSize 比 shell 期望小 8 字节
            // → 校验失败返回 E_INVALIDARG(0x80070057)（实测踩坑）
            public POINT ptInvoke;
        }

        [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("000214E4-0000-0000-C000-000000000046")]
        interface IContextMenu
        {
            [PreserveSig] int QueryContextMenu(IntPtr hMenu, uint indexMenu, uint idCmdFirst, uint idCmdLast, uint flags);
            [PreserveSig] int InvokeCommand(ref CMINVOKECOMMANDINFOEX info);
            // pszName 改 IntPtr：GCS_VERBW 需要 Unicode 缓冲，统一手动封送
            [PreserveSig] int GetCommandString(IntPtr idCmd, uint uType, IntPtr pwReserved, IntPtr pszName, uint cchMax);
        }

        // IContextMenu2/3 在本机 shell 菜单对象上 QI=E_NOINTERFACE（Win11 新管线，实测），
        // 转发路线不可用；子菜单 owner-draw 条目由 MenuOwnerWindow 自己绘制（见其注释）

        [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("000214E6-0000-0000-C000-000000000046")]
        interface IShellFolder
        {
            [PreserveSig] int ParseDisplayName(IntPtr hwnd, IntPtr pbc, [MarshalAs(UnmanagedType.LPWStr)] string pszDisplayName, ref uint pchEaten, out IntPtr ppidl, ref uint pdwAttributes);
            [PreserveSig] int EnumObjects(IntPtr hwnd, uint grfFlags, out IntPtr ppenumIDList);
            [PreserveSig] int BindToObject(IntPtr pidl, IntPtr pbc, [In] ref Guid riid, out IntPtr ppv);
            [PreserveSig] int BindToStorage(IntPtr pidl, IntPtr pbc, [In] ref Guid riid, out IntPtr ppv);
            [PreserveSig] int CompareIDs(IntPtr lParam, IntPtr pidl1, IntPtr pidl2);
            [PreserveSig] int CreateViewObject(IntPtr hwnd, [In] ref Guid riid, out IntPtr ppv);
            [PreserveSig] int GetAttributesOf(uint cidl, [MarshalAs(UnmanagedType.LPArray)] IntPtr[] apidl, ref uint rgfInOut);
            [PreserveSig] int GetUIObjectOf(IntPtr hwndOwner, uint cidl, [MarshalAs(UnmanagedType.LPArray)] IntPtr[] apidl, [In] ref Guid riid, ref uint rgfReserved, out IntPtr ppv);
            [PreserveSig] int GetDisplayNameOf(IntPtr pidl, uint uFlags, IntPtr pName);
            [PreserveSig] int SetNameOf(IntPtr hwnd, IntPtr pidl, [MarshalAs(UnmanagedType.LPWStr)] string pszName, uint uFlags, out IntPtr ppidlOut);
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        static extern int SHParseDisplayName([MarshalAs(UnmanagedType.LPWStr)] string pszName, IntPtr pbc, out IntPtr ppidl, uint sfgaoIn, out uint psfgaoOut);
        [DllImport("shell32.dll")]
        static extern int SHBindToParent(IntPtr pidl, [In] ref Guid riid, out IntPtr ppv, out IntPtr ppidlLast);
        // SHCreateDefaultContextMenu 在本机触发 shell32 内部 AV（实测崩溃），改用经典 CDefFolderMenu_Create2
        [DllImport("shell32.dll")]
        static extern int CDefFolderMenu_Create2(IntPtr pidlFolder, IntPtr hwnd, uint cidl, IntPtr apidl, IntPtr psf, IntPtr pcmcb, uint nKeys, IntPtr aKeys, out IntPtr ppcm);
        [DllImport("shell32.dll")]
        static extern IntPtr ILClone(IntPtr pidl);
        [DllImport("shell32.dll")]
        static extern bool ILRemoveLastID(IntPtr pidl);
        [DllImport("user32.dll")]
        static extern IntPtr CreatePopupMenu();
        [DllImport("user32.dll")]
        static extern bool DestroyMenu(IntPtr hMenu);
        [DllImport("user32.dll", CharSet = CharSet.Auto)]
        static extern int TrackPopupMenu(IntPtr hMenu, uint uFlags, int x, int y, int nReserved, IntPtr hwnd, IntPtr prcRect);
        [DllImport("user32.dll", CharSet = CharSet.Auto)]
        static extern bool AppendMenu(IntPtr hMenu, uint uFlags, uint uIDNewItem, string lpNewItem);
        [DllImport("user32.dll")]
        static extern bool GetCursorPos(out POINT lpPoint);
        [DllImport("user32.dll")]
        static extern bool PostMessage(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll", SetLastError = true)]
        static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);
        [DllImport("user32.dll")]
        static extern IntPtr GetMenu(IntPtr hWnd);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern int GetMenuString(IntPtr hMenu, uint uIDItem, System.Text.StringBuilder lpString, int cchMax, uint flags);
        [StructLayout(LayoutKind.Sequential)] struct POINT { public int X, Y; }
        [StructLayout(LayoutKind.Sequential)] struct RECT { public int L, T, R, B; }
        [StructLayout(LayoutKind.Sequential)]
        struct MEASUREITEMSTRUCT
        {
            public uint CtlType;
            public uint itemID;
            public uint itemWidth;
            public uint itemHeight;
            public IntPtr itemData;
        }
        [StructLayout(LayoutKind.Sequential)]
        struct DRAWITEMSTRUCT
        {
            public uint CtlType;
            public uint CtlID;
            public uint itemID;
            public uint itemAction;
            public uint itemState;
            public IntPtr hwndItem;
            public IntPtr hDC;
            public RECT rcItem;
            public IntPtr itemData;
        }

        const uint SWP_NOSIZE = 0x0001;
        const uint SWP_NOZORDER = 0x0004;
        const uint SWP_NOACTIVATE = 0x0010;
        const uint CMIC_MASK_UNICODE = 0x4000;
        const uint CMIC_MASK_PTINVOKE = 0x02000000;

        // IContextMenu2/3：接收菜单消息（懒填充 WM_INITMENUPOPUP / owner-draw 绘制）。
        // GetUIObjectOf 返回的对象 QI=E_NOINTERFACE（Win11 新管线），SHCreateDefaultContextMenu
        // 创建的默认对象支持——转发生效则二级菜单正常；转发不可用时由 MenuOwnerWindow 自绘兜底
        [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("BCFCE0A0-EC17-11D0-8D10-00A0C90F2719")]
        interface IContextMenu2 : IContextMenu
        {
            [PreserveSig] int HandleMenuMsg(uint uMsg, IntPtr wParam, IntPtr lParam);
        }

        [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("BCFCE0A1-EC17-11D0-8D10-00A0C90F2719")]
        interface IContextMenu3 : IContextMenu2
        {
            [PreserveSig] int HandleMenuMsg2(uint uMsg, IntPtr wParam, IntPtr lParam, out IntPtr plResult);
        }

        // 专用隐藏辅助窗口做菜单 owner：卡片是 MA_NOACTIVATE（Show 不激活 + 点击不激活），
        // SetForegroundWindow(卡片) 受前台权限限制常静默失败 → 菜单点击无效。
        // KB135788 模式：helper 窗口（普通窗口，可激活）前台化后 TrackPopupMenu 才能正常交互。
        // 优先把菜单消息转发给 IContextMenu3（懒填充+官方绘制）；失败则自己用 GetMenuString 画文字
        private class MenuOwnerWindow : System.Windows.Forms.NativeWindow
        {
            public IContextMenu3 Cm3;
            public bool TraceAll;   // 菜单打开期间记录所有原始消息（诊断用）
            public int _msgCount;
            private IntPtr _initHmenu;   // 最近一次 WM_INITMENUPOPUP 的菜单（MEASUREITEM 时取条目文字用）
            private static readonly System.Drawing.Font MenuFont = System.Drawing.SystemFonts.MenuFont ?? System.Windows.Forms.Control.DefaultFont;
            private const int IconPad = 22;   // 左侧图标占位（原图标无法取得，留空白）

            protected override void WndProc(ref System.Windows.Forms.Message m)
            {
                if (TraceAll && _msgCount < 40) { _msgCount++; Program.DebugLog("[shell-fwd] raw msg=0x" + m.Msg.ToString("X") + " wp=0x" + m.WParam.ToInt64().ToString("X")); }
                var cm3 = Cm3;
                switch (m.Msg)
                {
                    case 0x0117:   // WM_INITMENUPOPUP：记住即将打开的菜单；转发给 shell 触发懒填充
                        _initHmenu = m.WParam;
                        Program.DebugLog("[shell-draw] INITMENUPOPUP hmenu=0x" + m.WParam.ToInt64().ToString("X"));
                        if (cm3 != null)
                        {
                            IntPtr res;
                            int hr = cm3.HandleMenuMsg2(0x0117, m.WParam, m.LParam, out res);
                            Program.DebugLog("[shell-draw] fwd INITMENUPOPUP hr=0x" + hr.ToString("X"));
                            if (hr == 0) return;
                        }
                        break;
                    case 0x002C:   // WM_MEASUREITEM：子菜单条目尺寸
                        {
                            var mis = (MEASUREITEMSTRUCT)System.Runtime.InteropServices.Marshal.PtrToStructure(m.LParam, typeof(MEASUREITEMSTRUCT));
                            string text = mis.CtlType == 1 ? ItemText(_initHmenu, mis.itemID) : null;
                            Program.DebugLog("[shell-draw] MEASURE id=" + mis.itemID + " ctl=" + mis.CtlType + " text=" + (text ?? "<null>"));
                            if (cm3 != null)
                            {
                                IntPtr res;
                                int hr = cm3.HandleMenuMsg2(0x002C, m.WParam, m.LParam, out res);
                                Program.DebugLog("[shell-draw] fwd MEASURE hr=0x" + hr.ToString("X"));
                                if (hr == 0) { m.Result = res; return; }
                            }
                            if (MeasureItem(m.LParam)) { m.Result = (IntPtr)1; return; }
                            break;
                        }
                    case 0x002B:   // WM_DRAWITEM：子菜单条目绘制
                        {
                            var dis = (DRAWITEMSTRUCT)System.Runtime.InteropServices.Marshal.PtrToStructure(m.LParam, typeof(DRAWITEMSTRUCT));
                            IntPtr hmenu = dis.CtlType == 1 ? GetMenu(dis.hwndItem) : IntPtr.Zero;
                            string text = dis.CtlType == 1 ? (ItemText(hmenu, dis.itemID) ?? ItemText(_initHmenu, dis.itemID)) : null;
                            Program.DebugLog("[shell-draw] DRAW id=" + dis.itemID + " ctl=" + dis.CtlType + " text=" + (text ?? "<null>") + " hmenu=0x" + (hmenu != IntPtr.Zero ? hmenu.ToInt64().ToString("X") : "0"));
                            if (cm3 != null)
                            {
                                IntPtr res;
                                int hr = cm3.HandleMenuMsg2(0x002B, m.WParam, m.LParam, out res);
                                Program.DebugLog("[shell-draw] fwd DRAW hr=0x" + hr.ToString("X"));
                                if (hr == 0) { m.Result = res; return; }
                            }
                            if (DrawItem(m.LParam)) { m.Result = (IntPtr)1; return; }
                            break;
                        }
                }
                base.WndProc(ref m);
            }

            // 取条目文字；拿不到返回 null（交给系统默认，保持现状）
            private static string ItemText(IntPtr hmenu, uint id)
            {
                if (hmenu == IntPtr.Zero) return null;
                var sb = new System.Text.StringBuilder(256);
                int n = GetMenuString(hmenu, id, sb, 256, 0 /*MF_BYCOMMAND*/);
                return n > 0 ? sb.ToString() : null;
            }

            private bool MeasureItem(IntPtr lp)
            {
                try
                {
                    var mis = (MEASUREITEMSTRUCT)System.Runtime.InteropServices.Marshal.PtrToStructure(lp, typeof(MEASUREITEMSTRUCT));
                    if (mis.CtlType != 1 /*ODT_MENU*/) return false;
                    string text = ItemText(_initHmenu, mis.itemID);
                    if (text == null) return false;
                    var size = System.Windows.Forms.TextRenderer.MeasureText(text, MenuFont);
                    mis.itemWidth = (uint)(size.Width + IconPad + 12);
                    mis.itemHeight = (uint)Math.Max(size.Height + 6, 18);
                    System.Runtime.InteropServices.Marshal.StructureToPtr(mis, lp, false);
                    return true;
                }
                catch { return false; }
            }

            private bool DrawItem(IntPtr lp)
            {
                try
                {
                    var dis = (DRAWITEMSTRUCT)System.Runtime.InteropServices.Marshal.PtrToStructure(lp, typeof(DRAWITEMSTRUCT));
                    if (dis.CtlType != 1 /*ODT_MENU*/) return false;
                    IntPtr hmenu = GetMenu(dis.hwndItem);
                    string text = ItemText(hmenu, dis.itemID) ?? ItemText(_initHmenu, dis.itemID);
                    if (text == null) return false;
                    bool selected = (dis.itemState & 0x1 /*ODS_SELECTED*/) != 0;
                    bool disabled = (dis.itemState & 0x4 /*ODS_DISABLED*/) != 0 || (dis.itemState & 0x2 /*ODS_GRAYED*/) != 0;
                    using (var g = System.Drawing.Graphics.FromHdc(dis.hDC))
                    {
                        var rc = new System.Drawing.Rectangle(dis.rcItem.L, dis.rcItem.T, dis.rcItem.R - dis.rcItem.L, dis.rcItem.B - dis.rcItem.T);
                        g.FillRectangle(selected ? System.Drawing.SystemBrushes.Highlight : System.Drawing.SystemBrushes.Menu, rc);
                        var fg = disabled ? System.Drawing.SystemBrushes.GrayText
                               : selected ? System.Drawing.SystemBrushes.HighlightText : System.Drawing.SystemBrushes.MenuText;
                        var tx = new System.Drawing.Rectangle(rc.X + IconPad, rc.Y + 1, rc.Width - IconPad - 4, rc.Height - 2);
                        g.DrawString(text, MenuFont, fg, tx, new System.Drawing.StringFormat { LineAlignment = System.Drawing.StringAlignment.Center });
                    }
                    return true;
                }
                catch { return false; }
            }
        }
        private static MenuOwnerWindow _menuOwner;
        private static IntPtr MenuOwnerHwnd()
        {
            if (_menuOwner == null)
            {
                _menuOwner = new MenuOwnerWindow();
                _menuOwner.CreateHandle(new System.Windows.Forms.CreateParams { Caption = "HE_ShellMenuOwner", X = -32000, Y = -32000, Width = 1, Height = 1 });
            }
            return _menuOwner.Handle;
        }

        // shell 菜单的 owner 窗口句柄（供 DialogSupport 识别"由本菜单弹出的对话框"，避免 UIA 探测）
        internal static IntPtr OwnerHandle() { return MenuOwnerHwnd(); }

        const uint CMF_NORMAL = 0;
        const uint TPM_RETURNCMD = 0x0100;
        const uint TPM_LEFTALIGN = 0x0000;
        const uint TPM_TOPALIGN = 0x0000;
        const uint MF_SEPARATOR = 0x0800;
        const uint MF_STRING = 0x0000;
        const uint CMD_UNPIN = 0x8000;
        const uint CMD_ADDPALETTE = 0x8001;
        const uint CMD_EXTRA = 0x8002;
        const uint CMD_EXTRA2 = 0x8003;
        static readonly Guid IID_IContextMenu = new Guid("000214E4-0000-0000-C000-000000000046");
        static readonly Guid IID_IShellFolder = new Guid("000214E6-0000-0000-C000-000000000046");

        public static void Show(string path, IntPtr hwndOwner, Action onUnpin, Action onAddPalette = null,
            string extraText = null, Action extraAction = null,
            string extraText2 = null, Action extraAction2 = null)
        {
            try
            {
                var iidSF = IID_IShellFolder;
                var iidCM = IID_IContextMenu;
                uint attr;
                IntPtr pidlFull;
                if (SHParseDisplayName(path, IntPtr.Zero, out pidlFull, 0, out attr) != 0 || pidlFull == IntPtr.Zero) return;
                IntPtr sfPtr;
                IntPtr pidlLast;
                if (SHBindToParent(pidlFull, ref iidSF, out sfPtr, out pidlLast) != 0) { Marshal.FreeCoTaskMem(pidlFull); return; }
                var sf = (IShellFolder)Marshal.GetObjectForIUnknown(sfPtr);
                var apidl = new IntPtr[] { pidlLast };
                uint reserved = 0;
                // 注：本机 GetUIObjectOf / CDefFolderMenu_Create2 两种方式得到的菜单对象
                // QI IContextMenu2/3 均 = E_NOINTERFACE（疑似第三方 shell 扩展包装器破坏 QI），
                // 子菜单懒填充消息无法转发 → 发送到/打开方式等二级菜单为空，属平台限制；
                // 一级菜单条目完整、对话框定位/防卡死均已由其余代码保证
                IntPtr cmPtr;
                sf.GetUIObjectOf(hwndOwner, 1, apidl, ref iidCM, ref reserved, out cmPtr);
                Marshal.Release(sfPtr);
                if (cmPtr == IntPtr.Zero) { Marshal.FreeCoTaskMem(pidlFull); return; }
                var cm = (IContextMenu)Marshal.GetObjectForIUnknown(cmPtr);
                // 手动 QI IContextMenu3（RCW as-cast 实测返回 null）
                IContextMenu3 cm3 = null;
                var g3 = new Guid("BCFCE0A1-EC17-11D0-8D10-00A0C90F2719");
                IntPtr p3 = IntPtr.Zero;
                int qiHr = Marshal.QueryInterface(cmPtr, ref g3, out p3);
                Program.DebugLog("[shell] QI IContextMenu3 hr=0x" + qiHr.ToString("X") + (qiHr == 0 ? " ok" : " FAIL"));
                if (qiHr == 0 && p3 != IntPtr.Zero)
                {
                    try { cm3 = (IContextMenu3)Marshal.GetObjectForIUnknown(p3); }
                    finally { Marshal.Release(p3); }
                }
                var hMenu = CreatePopupMenu();
                int qhr = cm.QueryContextMenu(hMenu, 0, 1, 0x7FFF, CMF_NORMAL);
                Program.DebugLog("[shell] QueryContextMenu hr=0x" + qhr.ToString("X"));
                if (onUnpin != null || onAddPalette != null || (extraText != null && extraAction != null)
                    || (extraText2 != null && extraAction2 != null))
                {
                    AppendMenu(hMenu, MF_SEPARATOR, 0, null);
                    if (onAddPalette != null) AppendMenu(hMenu, MF_STRING, CMD_ADDPALETTE, I18n.T("card_add_palette"));
                    if (onUnpin != null) AppendMenu(hMenu, MF_STRING, CMD_UNPIN, I18n.T("unpin"));
                    if (extraText != null && extraAction != null) AppendMenu(hMenu, MF_STRING, CMD_EXTRA, extraText);
                    if (extraText2 != null && extraAction2 != null) AppendMenu(hMenu, MF_STRING, CMD_EXTRA2, extraText2);
                }
                POINT pt; GetCursorPos(out pt);
                Program.ShellMenuOpen = true;
                Program.DebugLog("[shell] menu opening, flag=true");
                // helper 窗口（可激活）前台化：不直接前台化卡片（MA_NOACTIVATE 权限受限静默失败）
                IntPtr ownerH = MenuOwnerHwnd();
                _menuOwner.Cm3 = cm3;
                _menuOwner.TraceAll = true; _menuOwner._msgCount = 0;
                // owner 挪到指针附近：shell 后续弹的对话框（打开方式/选择应用）以 owner 为父居中，
                // 固定在 -32000 会落到另一块屏幕；菜单结束后移回屏外
                SetWindowPos(ownerH, IntPtr.Zero, pt.X, pt.Y, 0, 0, SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE);
                bool fgOk = NativeMethods.SetForegroundWindow(ownerH);
                int cmd;
                try
                {
                    cmd = TrackPopupMenu(hMenu, TPM_LEFTALIGN | TPM_TOPALIGN | TPM_RETURNCMD, pt.X, pt.Y, 0, ownerH, IntPtr.Zero);
                    // 菜单结束发 WM_NULL：让系统正确完成菜单模态收尾（MSDN 标准做法）
                    PostMessage(ownerH, 0x0000, IntPtr.Zero, IntPtr.Zero);
                }
                finally
                {
                    SetWindowPos(ownerH, IntPtr.Zero, -32000, -32000, 0, 0, SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE);
                    _menuOwner.Cm3 = null;
                    Program.ShellMenuOpen = false; Program.DebugLog("[shell] menu closed, flag=false");
                }
                Program.DebugLog("[shell] fg=" + fgOk + " cmd=" + cmd);
                if (cmd == CMD_UNPIN) { if (onUnpin != null) onUnpin(); }
                else if (cmd == CMD_ADDPALETTE) { if (onAddPalette != null) onAddPalette(); }
                else if (cmd == CMD_EXTRA) { if (extraAction != null) extraAction(); }
                else if (cmd == CMD_EXTRA2) { if (extraAction2 != null) extraAction2(); }
                else if (cmd > 0)
                {
                    // 优先拿 Unicode 动词名（GCS_VERBW）；lpVerb 传字符串数字会被当"动词名"查表而失败
                    // （实测 hr=0x80070483）。拿不到动词名则 lpVerb 用 MAKEINTRESOURCE 偏移（指针值=偏移）
                    int offset = cmd - 1;
                    string verb = null;
                    try
                    {
                        IntPtr buf = Marshal.AllocHGlobal(512 * 2);
                        try
                        {
                            if (cm.GetCommandString((IntPtr)offset, 4 /*GCS_VERBW*/, IntPtr.Zero, buf, 512) == 0)
                                verb = Marshal.PtrToStringUni(buf);
                        }
                        finally { Marshal.FreeHGlobal(buf); }
                    }
                    catch { }
                    var info = new CMINVOKECOMMANDINFOEX
                    {
                        cbSize = Marshal.SizeOf(typeof(CMINVOKECOMMANDINFOEX)),
                        fMask = (int)(CMIC_MASK_UNICODE | CMIC_MASK_PTINVOKE),
                        nShow = 1,
                        hwnd = ownerH,
                        // CMIC_MASK_PTINVOKE + ptInvoke：shell 据此把"打开方式/选择应用"对话框
                        // 弹在调用点所在的屏幕（否则落到 owner 原点/另一块屏幕）
                        ptInvoke = pt,
                    };
                    if (!string.IsNullOrEmpty(verb))
                    {
                        info.lpVerbW = verb;
                        info.lpVerb = (IntPtr)offset;   // ANSI 版同步给偏移：部分实现仍读 lpVerb
                    }
                    else info.lpVerb = (IntPtr)offset;
                    Program.DebugLog("[shell] invoke begin cmd=" + cmd + " verb=" + (verb ?? "#" + offset));
                    int hr = cm.InvokeCommand(ref info);
                    Program.DebugLog("[shell] InvokeCommand cmd=" + cmd + " verb=" + (verb ?? "#" + offset) + " hr=0x" + hr.ToString("X"));
                }
                DestroyMenu(hMenu);
                Marshal.Release(cmPtr);
                Marshal.FreeCoTaskMem(pidlFull);
            }
            catch (Exception ex) { Program.DebugLog("[shellmenu] " + ex.Message); }
        }
    }
}