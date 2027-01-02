# HoverExplorer

鼠标悬停即可浏览文件夹内容与预览文件，无需点击打开。

> Hover to browse folder contents and preview files — no clicks needed.

## 界面预览 / Screenshots

**文件列表面板** —— 悬停桌面/资源管理器文件夹即时弹出；浅色/深色配色、格式筛选标签、行内操作按钮

**File list panel** — Hover desktop/Explorer folders to pop up instantly; light/dark palettes, format-filter chips and row action buttons

![文件列表面板](images/hover_list.png)


![浏览器悬停演示](images/github_hover.gif)

**文件列表视图与图片背景** —— 顶栏一键切换视图（列表 / 图标预览），可为列表设置背景图片，模糊度与遮罩浓度可调

**File list views & image background** — Switch between list and icon preview views from the header; set a custom background image for the list with adjustable blur and veil

![文件列表切换视图与图片背景](images/list_views_bg.gif)

**批量重命名与幻灯片浏览** —— 多选后批量查找替换 / 前后缀 / 模板改名；选中图片文件夹一键幻灯片轮播，可调间隔与全屏

**Batch rename & slideshow** — Find/replace, prefix/suffix or template rename for multi-selection; one-click slideshow for image folders with adjustable interval and fullscreen

![批量重命名与幻灯片浏览](images/batch_rename_slideshow.gif)

**文件对话框选入** —— 在打开/另存为对话框中悬停预览文件、悬停文件夹展开列表，点击即让对话框定位到目录并填入文件名

**File dialog pick** — Hover files to preview and folders to expand inside Open/Save dialogs; click to navigate the dialog and fill the filename

![文件对话框选入](images/file_dialog.gif)

**支持 Arke、rustyfiles** —— 在 Arke 与 rustyfiles 的文件列表中悬停，同样弹出文件列表与预览窗

**Arke & rustyfiles support** — Hover inside Arke and rustyfiles file lists to pop up the file list and previews just like Explorer

![支持 Arke、rustyfiles](images/arke_rustyfiles.gif)

**WPF 设置面板** —— 侧栏分页、7 语言与深浅主题分段切换；播放器倍速、暂停触控区、分类触发带均可配置

**WPF settings panel** — Sidebar pages, 7-language and light/dark segmented switches; player speed, pause corner and categorized trigger zones are all configurable

![设置面板](images/settings.png)

## 功能 / Features

- **桌面悬停 / Desktop hover**: 鼠标悬停桌面文件夹 → 弹出文件列表，悬停文件 → 直接预览 — Hover desktop folder → file list; hover file → direct preview
- **资源管理器悬停 / Explorer hover**: 资源管理器中悬停浏览（可选），详细/图标视图均可；详细视图默认仅图标/文件名区触发 — Hover inside Explorer (optional); works in details/icon views; details view triggers only on icon/name area
- **文件预览 / File preview**: 图片、文本、代码、压缩包(zip/7z/rar)、Office、字体、exe、epub、音视频、SVG 等 — Images, text, code, archives (zip/7z/rar), Office, fonts, exe, epub, audio/video, SVG, etc.
- **播放器倍速与关闭 / Player speed & close**: 播放条上可切 0.5×–2× 倍速（点击循环），一键 ✕ 关闭预览窗；视频/音频均支持 — Playback speed 0.5×–2× on the control bar (click to cycle) plus a ✕ to close the preview; video and audio
- **按类型开关预览 / Preview types on-off**: 逐类开关要预览的文件类型（图片/视频/音频/文档/文本/压缩包/字体/其他），关掉的类型不再弹预览窗 — Toggle previews per type (image/video/audio/document/text/archive/font/other); disabled types never open a preview
- **悬停门控 / Modifier-gated hover**: 开启后必须按住所选修饰键（Ctrl/Shift/Alt 或组合）悬停才触发，文件夹列表与文件预览可分别设置，重命名、多选不再被弹窗打扰 —  hover only triggers while a chosen modifier key (Ctrl/Shift/Alt or a combo) is held; folder lists and file previews can be gated separately, so renaming and multi-select stay undisturbed
- **视频预览默认静音 / Mute video previews by default**: 悬停触发的视频先静音，点击播放条 🔊 恢复声音；音频预览不受影响 — Hover-triggered videos start muted; click 🔊 on the control bar to unmute; audio previews unaffected
- **进度条悬停时间 / Seek-bar hover time**: 视频进度条上悬停显示圆角时间气泡，跟随指针指示该处进度 — Rounded time bubble follows the pointer above the video seek bar
- **视频 AB 循环 / Video A-B loop**: 视频控制条新增 `AB` 按钮：点击标记 A 点、再点标记 B 点并在 A–B 间循环（进度条显示橙色 A/B 标记与区间），循环中再点或右键取消 — `AB` button on the video control bar: click to set point A, click again to set point B and loop between A–B (orange A/B markers on the seek bar); click again or right-click to cancel
- **同类型滚轮切换 / Same-type wheel switching**: 预览窗滚动鼠标切换文件时只在同类型文件之间循环（音频、视频、图片、文本各自一队，混合类型目录不跨类跳转） — Scrolling in a preview cycles only among files of the same type (audio, video, image and text each keep their own list, so mixed folders never jump across types)
- **格式筛选 / Format filter**: 列表底部按实际格式显示标签（文件夹显示 DIR），单击只看该格式、长按反选（隐藏该格式）；可在设置中关闭 — Bottom chips show actual formats (folders as DIR); click to filter, long-press to invert (hide that format); toggleable in settings
- **m4v 等移动端容器 / m4v & mobile containers**: 补齐 `.m4v` `.m4b` `.3gp` `.mts` `.m2ts` `.webm` `.flv` 等扩展名，直接出画面而非只有元数据 — Adds `.m4v` `.m4b` `.3gp` `.mts` `.m2ts` `.webm` `.flv` so they preview instead of showing metadata only
- **高规格视频兜底解码 / High-spec video fallback**: 系统解码器打不开时（ProRes / 10bit / 4:2:2 / HEVC）自动改用 ffmpeg 帧流播放 — When the system decoder fails (ProRes / 10-bit / 4:2:2 / HEVC), falls back to an ffmpeg frame-stream player
- **音频波形播放器 / Audio waveform**: 迷你播放条，波形即进度，MF 后台解码峰值/RMS，点击/拖动 seek — Mini player bar, waveform = progress, MF background peak/RMS decode, click/drag to seek
- **收藏·历史列表 / Favorites · History**: 自定义触发区域或热键弹出常用文件夹；星标收藏；行悬停操作按钮；宽度可拖拽记忆 — Custom trigger area or hotkey; star to favorite; row hover action buttons; draggable width with memory
- **关闭延迟可调 / Adjustable close delay**: 50–2000ms 统一控制列表/预览/收藏离开后关闭速度 — 50–2000ms unified close speed for list/preview/favorites after mouse leaves
- **设置即改即生效 / Live settings**: 无确定/取消按钮，任何改动实时保存生效 — No OK/Cancel; all changes save and apply instantly
- **外观自定义 / Appearance**: 设置「自定义颜色」以四列表格（项目/颜色/字体/字号）统一配置，统一界面字体 + 各文字部位单独覆盖（表头/标题/副标题/正文/代码/徽标/元信息/来源）；列表与卡片配色方案下拉框滚轮直接切换、改动即时生效 — Settings "Custom colors" uses a 4-column table (item/color/font/size), one global interface font with per-part overrides (header/title/subtitle/body/code/badge/meta/source); scroll to cycle list/card color schemes, all applied live
- **设置窗口可调 / Resizable settings**: 拖边缘调整设置面板尺寸，记忆恢复 — Drag edges to resize the settings panel; size remembered
- **快捷键切换 / Hotkey toggle**: 全局快捷键启用/禁用悬停（默认 `Ctrl+Alt+Q`，可自定义） — Global hotkey to enable/disable hover (default `Ctrl+Alt+Q`, customizable)
- **悬停延时可调 / Adjustable hover delay**: 自定义触发延时，文件夹和文件统一生效 — Custom trigger delay, applies to folders and files
- **深浅主题 / Light/Dark theme**: 深色/浅色/跟随系统三选一；跟随系统时 Windows 切换深浅色（含 PowerToys 等自动切换）面板即时跟上 — Dark/light/follow-system; in follow-system mode panels switch instantly when Windows (incl. PowerToys schedulers) flips its app theme
- **卡片配色（逐张独立）/ Per-card color scheme**: 每张卡片独立配色，滚轮在卡片上切换该卡片方案，实时高亮，~1s 消失；出厂 9 套（默认 + 8 套预设），可在设置中自建/删除/导入导出 — Each card has its own scheme; scroll on a card to cycle its scheme with a live highlight that fades after ~1s; 9 built-in schemes (default + 8 presets), with save/delete/import/export in settings
- **拖拽弹簧式文件夹 / Drag-spring folders**: 拖文件悬停任意文件夹即弹内容，子文件夹逐层展开导航，松手放入 — Drag file over any folder to pop contents; navigate subfolders; drop at target level
- **暂停触控区 / Pause zone**: 框选屏幕区域，驻留可调时长切换启用/暂停（与收藏·历史触发区域的延时相互独立），与快捷键等效 — Screen region; dwell for an adjustable time to toggle pause (independent of the favorites/history trigger delay), equivalent to hotkey
- **MP3 秒开秒停 / MP3 instant play**: MCI 毫秒级打开，VBR 按 Xing 头校正时长；识别假 MP3 并超时保护 — MCI millisecond open; VBR corrected by Xing header; fake MP3 detection with timeout
- **MP3 修复工具 / MP3 fixer**: `Mp3Fixer.exe` 批量把容器型假 MP3 转真 MP3，ffmpeg 自动探测/下载 — `Mp3Fixer.exe` batch-converts fake MP3 to real; ffmpeg auto-detect/download
- **ffmpeg 一键下载 / One-click ffmpeg download**: 设置里可一键下载官方构建（gyan.dev），自动落到程序能探测到的位置，高规格视频兜底解码开箱即用 — One-click download of the official build (gyan.dev) from settings; lands where the app auto-detects it, so fallback decoding works out of the box
- **面板高度自适应 / Auto panel height**: 条目多时自动长高（以工作区为限）；手动拖过后转记忆模式 — Auto-grow with items (workspace limit); manual drag switches to memory mode
- **7 语言 / 7 languages**: 中文、English、日本語、한국어、Français、Русский、Español
- **关闭系统提示 / Disable system tooltip**: 可选隐藏 Windows 原生 tooltip — Optional hide Windows native tooltip
- **开机自启 / Autostart**: 可选写入注册表 Run 键，免安装 — Optional registry Run key, portable
- **隐藏托盘图标 / Hide tray icon**: 隐藏后右键面板空白处呼出菜单 — Right-click panel blank area for menu when hidden
- **托盘中键动作 / Tray middle-click**: 中键点击托盘图标可设为打开设置/重启/退出（可能与鼠标手势软件冲突） — Middle-click tray icon opens settings/restarts/exits (may conflict with mouse-gesture apps)
- **更新提示 / Update badge**: 后台检查 GitHub Releases，有新版时托盘图标显示绿点、悬停提示版本 — Background release check; green dot on tray icon with tooltip when a new version exists
- **固定文件卡片 / Pin file card**: 预览窗图钉固定为桌面卡片，▶ 执行，中键关闭，右键原生菜单 — Pin preview as desktop card; ▶ to run; middle-click close; right-click native menu
- **文件列表右键菜单 / List context menu**: 打开/编辑/新窗口/重命名/删除/复制路径·名称/原生菜单 — Open/edit/new window/rename/delete/copy path·name/native menu
- **历史·收藏文件预览 / History-favorite file preview**: 历史·收藏列表中悬停文件行直接弹出预览窗（与文件列表面板预览一致） — Hover file row in history/favorite list shows preview (same as file panel preview)
- **预览窗复制菜单 / Preview copy menu**: 复制选中文本/全文/文件/路径，移开自动收起 — Copy selected/all/file/path; auto-dismiss on leave
- **按钮提示 / Button tooltips**: 悬停时在宿主窗口底部显示说明条，不创建独立浮窗、不抢焦点，可关闭 — Hover shows a description bar at the bottom of the host window; no separate popup, no focus steal; disableable
- **预览尺寸记忆 / Preview size memory**: 拖手柄或 `Ctrl+滚轮` 缩放，尺寸自动记住 — Drag handle or `Ctrl+scroll` to resize; size remembered
- **音视频尺寸分开记忆 / Separate audio/video size**: 视频与音频各自记住窗口尺寸；视频按真实宽高比 — Video/audio remember size separately; video uses real aspect ratio
- **列表顶部文件夹名 / Folder name header**: 点击/✎ 就地重命名，双击用资源管理器打开，`Ctrl+F` 展开搜索 — Click/✎ to rename in place; double-click to open in Explorer; `Ctrl+F` for search
- **行号与翻页键 / Row numbers & page keys**: 悬停行显示等宽行号；PageUp/PageDown 翻页 — Hover row shows monospace row number; PageUp/PageDown to paginate
- **文本预览编码保留 / Text encoding preservation**: 保存按原 BOM 写回（UTF-8/16/32），不丢 BOM — Save preserves original BOM (UTF-8/16/32)
- **悬停触发更精准 / Precise hover trigger**: 指针必须移动才触发；重命名/地址栏输入时不弹 — Pointer must move to trigger; suppressed during rename/address input
- **输入法友好 / IME friendly**: 输入框持焦点时暂停置顶，候选窗不被遮挡 — Pause topmost when input focused; IME candidate not occluded
- **WPF 设置面板 / WPF settings shell**: 设置窗改用 WPF 外壳（XAML 作为嵌入资源运行时加载），侧栏分页、深浅主题跟随；顶栏左侧 7 语言分段切换、右侧深浅主题分段按钮，配色对齐统一蓝灰色相（激活项浅蓝底、侧栏撑满、实线分隔）— WPF shell with runtime-loaded XAML resources, sidebar pages and dark/light themes; top bar has 7-language and theme segmented buttons, palette unified to a blue-grey scheme (light-blue active nav, full-height sidebar, solid separators)
- **键盘导航 / Keyboard navigation**: `↑`/`↓` 选择行、`→` 显示选中行预览、`←` 返回列表；预览窗激活时 `←`/`→` 切换同目录文件，`Esc` 退出键盘模式 — Arrow keys select, preview and return; Esc leaves keyboard mode
- **预览窗标题栏操作 / Preview header actions**: 左上角重命名按钮与「默认程序打开」按钮 — Rename and open-with-default-app buttons at the header
- **复制确认 / Copy feedback**: 复制后按钮显示 `√`，窗口底部同时提示「已复制文件/路径/文本…」，均 1000ms 后自动还原 — Copy button shows `√` and a bottom-bar "Copied file/path/text…" hint; both revert after 1000ms
- **固定按钮状态 / Pin state**: 固定按钮只表示是否已固定（实心=已固定、空心=未固定），不再随窗口激活变色 — Pin button only shows pinned/unpinned, without active-window coloring
- **预览复制提示 / Preview copy hints**: 信息栏复制按钮悬停显示「复制文本/文件/路径…」，复制菜单按钮显示「复制（文本/文件/路径）」 — Hovering info-bar copy buttons shows what will be copied
- **信息/操作栏字体 / Info bar font**: 字体族下拉 + 6–24 整数步进字号，去掉 pt 单位，固定字号不随窗口缩放 — Font-family dropdown and integer 6–24 size stepper; fixed size, no pt suffix
- **列表圆角与大小条渐变 / Rounded rows & gradient size bars**: 悬停/选中/拖拽高亮统一圆角；文件大小指示条圆角并按名称左右方向渐变（淡端始终远离文件名） — Rounded hover/selection highlight; rounded size bars with a directional gradient fading away from the file name
- **行内操作按钮 / Row action buttons**: 4 个按钮统一弱化为灰色线稿、无边框；仅悬停的单个按钮出现淡圆角底（删除偏红、编辑偏主题色），鼠标在按钮列时整行保持悬停高亮 — Muted icon-only buttons with per-button hover tint; row highlight persists over the button column
- **壁纸配色默认 / Wallpaper-based default palette**: 新装用户默认从当前壁纸采样主色生成列表配色 — Fresh installs derive the default list palette from the current wallpaper
- **文本预览链接 / Clickable links in text**: 文本预览里的 `http(s)://`、`www.` 链接显示为蓝色下划线，单击用默认浏览器打开；只有链接本身可点击 — URLs in text previews render blue and underlined; a single click opens the default browser, and only the link itself is clickable
- **快捷方式标题标记 / Shortcut title marker**: 从文件夹快捷方式（.lnk）打开的列表面板，标题名称后显示 `· lnk`，一眼看出这是快捷方式的目标目录 — Panels opened from a folder shortcut show `· lnk` after the title
- **预览窗配色跟随列表 / Preview matches list palette**: 预览窗底色、文字、悬停、强调与分隔线全部取自列表配色（含滚动条深浅），两个界面上同一套视觉 — Preview chrome uses the list palette (background, text, hover, accent, separators, scrollbar tone), so both surfaces share one look
- **预览窗细节统一 / Unified preview chrome**: 文本/图片内容留白、操作栏与信息栏细分隔线、标题 13px 半粗 + 规格 11px 次要色、图片 6% 棋盘格底与右下角淡色手柄 — Content padding, hairline separators, 13px semibold title + 11px muted meta, 6% checkerboard behind images and a faint corner grip
- **资源占用显示 / Resource usage readout**: 可选在列表标题右侧紧凑显示 `2.4% · 112M`（CPU 全核占比 + 私有工作集，与任务管理器同口径），约 1 秒刷新，默认关闭 — Optional compact `2.4% · 112M` at the right of the list title (CPU share of all cores + private working set, same as Task Manager), refreshed about once per second; off by default
- **识别场景可扩展 / Extensible hover scenes**: 悬停检测拆成可插拔场景（桌面 / 文件对话框 / Total Commander / 资源管理器 / Arke / rustyfiles / Perch）；桌面场景常驻，文件对话框默认开启，资源管理器、Arke、rustyfiles 与 Perch 可在设置中开关（TC 暂停开发、保留开关）；新增场景只需实现 `IHoverSource` 并注册 — Hover detection is a pluggable provider list (desktop, file dialogs, Total Commander, Explorer, Arke, rustyfiles, Perch); desktop is always on, file dialogs are on by default, Explorer, Arke, rustyfiles and Perch have switches in settings (TC is paused, switch kept); new scenes only implement `IHoverSource`
- **文件对话框悬停 / File dialog hover**: 在打开/另存为对话框中悬停文件即可预览、悬停文件夹即可展开列表；UIA 只认列表项，不干扰输入框与按钮 — Hover files in Open/Save dialogs to preview, folders to expand; only list items respond
- **文件/选文件夹对话框选入与导航 / Pick & navigate in file & folder dialogs**: 只要文件对话框（打开/另存为）显示中，所有 HE 列表（任意级联层级）点文件会先让对话框进入文件所在目录再填入纯文件名（不提交；多选同目录文件同样只填文件名列表，选中/点击过程中绝不回退启动文件或 Explorer），点文件夹直接让对话框定位进入该目录并关闭更深层级联面板（另存为不会把目录写进文件名框）；收藏列表里 Ctrl/Shift 多选文件后点击顶部「📂 文件对话框场景 · 点击填入」标题即可一次填入全部选中文件（只选文件夹则进入该目录，且对话框场景点选文件不会自动收起未固定收藏列表），文件面板表头「填入」按钮支持多选文件或悬停项填入、选中文件夹则进入该目录；桌面固定卡片在对话框打开期间点击文件夹卡即导航到该文件夹、点击文件卡即进入所在目录并输入该文件名（文字卡仍粘贴文本）；同样支持「选择文件夹」对话框（经典 `SHBrowseForFolder` 树形弹窗通过跨进程 `BFFM_SETSELECTION` 选中目录，现代 `Folder:` 下拉框写入目录路径），在选文件夹对话框中点文件夹/卡片即在对话框里选中它而不打开 Explorer/文件；首次打开对话框或焦点在 HE 面板时同样能识别目标对话框 — While an Open/Save As dialog is open, all HE lists navigate the dialog to a file's folder and fill just its filename when you click a file (not submitted; multi-pick in one folder likewise fills names only), and navigate the dialog into the folder when you click a folder (HE panel follows; Save As never leaves a folder path as the filename). Folder-picker dialogs are also supported: classic tree `SHBrowseForFolder` uses cross-process `BFFM_SETSELECTION` and modern `Folder:` combo pickers get the folder path, so clicking a folder in HE or a folder desktop card selects it in the dialog instead of opening Explorer/files. Desktop cards also route clicks to the dialog (folder card navigates, file card enters its folder and fills its name), favorites multi-select fills via the accent header title, and dialog-scene rows never fall back to launching Explorer or the clicked file
- **高 DPI 适配 / High-DPI support**: PerMonitorV2 感知，逻辑像素与物理像素换算统一，200% 缩放下字体与布局不重复放大 — PerMonitorV2 aware with unified logical/physical pixel conversion; no double-scaling at 200%
- **文本颜色色块 / Color swatches**: 文本预览里的 `#RRGGBB`、`rgb()/rgba()` 直接在原取值旁内联渲染色块（不再是顶部独立色块条） — Hex and rgb()/rgba() values in text previews render a swatch inline right next to the original token (no separate strip at the top)
- **列表预览触发带 / Right-side trigger band**: 文件列表右侧固定一条可调宽度的预览触发带，带左侧有与「名称靠右」分栏线同款的 1px 分隔线；拖动分隔线调整宽度，触发带失效时整行触发；名称靠左时行内操作按钮排在分隔线左侧 — Each list row has a fixed preview-trigger band on the right with a draggable 1px divider matching the swap-layout splitter; drag it to resize (0 = whole row), and row action buttons stay left of the divider when names are left-aligned
- **文字卡片 / Text cards**: 剪贴板文字卡片徽章显示 `TEXT`；卡片关闭时固定中的预览窗保留；预览窗「固定为卡片」按文本类型重建卡片 — Text cards show a `TEXT` badge; a pinned preview survives closing the card; "pin to card" re-creates a text card
- **列表与预览修复 / List & preview fixes**: exe/ico/lnk 等按完整路径缓存图标（不再整类共用一个图标）、行内按钮上下移动不再残留悬停高亮、ffmpeg 兜底视频音轨从当前位置起播（不再重复/静音） — Per-file icon caching for exe/ico/lnk, no stale row hover when moving over action buttons, ffmpeg-fallback audio starts at the current position (no double or missing sound)
- **逐文件夹排序与图标预览 / Per-folder sort & icon preview**: 在全局默认排序基础上，仅对改成不同排序的文件夹单独记忆；表头 `▦` 切换图标预览模式（图片显示缩略图，方便找图），该模式与排序彼此独立、按文件夹单独记忆；图标模式下的预览/展开触发区与设置面板「触发区域 · 大图标视图」完全一致 — On top of the global default sort, only folders with a different sort remember their own order; the header `▦` toggles icon preview mode (image thumbnails for quick visual search), remembered per folder independently of sort; icon-mode hover trigger zone matches the settings panel's icon-view trigger area
- **图标密度档位 / Icon density levels**: 图标预览模式下表头 `⊞1`–`⊞4` 按钮循环切换，或在设置「预览选项 → 图标密度」选择 宽松 / 标准 / 紧凑 / 极密（默认紧凑）；档位越高列数越多、格子越小，缩略图始终等比完整显示、绝不裁切；`Aa` 仍可显示/隐藏叠印名称 — In icon view the `⊞1`–`⊞4` header button cycles Loose / Normal / Compact / Ultra dense (default Compact), also available in Settings → Preview options → Icon density; higher levels mean more columns and smaller tiles, thumbnails always fit in full and are never cropped; `Aa` still toggles the overlaid names
- **收藏图标分组按行跨列 / Favorites icon groups flow by row**: 收藏面板分组用图标模式时按网格行拆分成列块流入各列（行内不拆开），底部空间不足只换下一行而非整组换列，跨列续接处补色条，分组头不孤悬列底 — In Favorites icon mode, groups flow across columns one grid row at a time (tiles within a row stay together), so a lack of space at the bottom wraps only the next row instead of the whole group; continuation color bars mark column continuations and group headers never sit orphaned at a column bottom
- **卡片列表与「离开不自动关闭」同桌面规则 / Card lists follow desktop keep-on-leave rules**: 卡片弹出的文件列表与桌面一级列表走同一套关闭逻辑：鼠标离开或切换目标时照常按延迟自动关闭（卡片直接预览同样离开即关）；只有二级子列表与列表内预览在开启「离开不自动关闭」后保持，点击外部位置才关闭 — File lists opened from cards share the desktop level-1 close logic: leaving or switching targets still closes them after the normal delay (direct card previews likewise close on leave); only level-2+ sub-lists and in-list previews stay when "Keep open on leave" is enabled, until you click elsewhere
- **空格预览 / Space preview**: 在设置「预览选项」开启后，在资源管理器/桌面按 `Space` 开关键盘当前选中文件的预览（QuickLook 语义），预览中 `←`/`→` 切换上一个/下一个，再按 `Space` 关闭；与悬停预览并存，只在资源管理器/桌面且非输入态时拦截空格，按住空格有 300ms 重复死区 — Enable under Settings → Preview options: `Space` toggles the preview of the keyboard-selected file in Explorer/desktop (QuickLook semantics), `←`/`→` switch to the previous/next file, `Space` again closes; coexists with hover preview, only intercepted in Explorer/desktop and never while typing, with a 300ms hold-key dead zone
- **筛选架 / Selection tray**: 预览文件时按 `M` 或点预览控制条上的 `＋` 把当前文件加入/移出屏幕右上角的筛选架（`✓` 表示已加入）；卡片左键预览、右键移除、可直接拖出到其他程序（OLE FileDrop），支持一键复制全部到文件夹、清空；会话级不持久化，架子空了自动收起 — Press `M` or click `＋` on the preview control bar while previewing to add/remove the current file from the top-right selection tray (`✓` = added); click a card to preview, right-click to remove, drag out to other apps (OLE FileDrop); copy all to a folder or clear; session-only and collapses when empty
- **多选与区间选择 / Multi-select & range fill**: `Ctrl+单击` 逐项多选、`Shift+单击` 区间选择，点击行首序号区或配置的「进入多选」动作也可进入多选；已选首尾间夹着未选行时顶栏出现「区间选择」一键补齐；选中后支持 `Ctrl+A` 全选、`Esc` 取消、批量删除（可 `Ctrl+Z` 撤销）、`复制路径(N)`、拖到文件夹或收藏分组、「设为列表背景」等 — Ctrl+click toggles items, Shift+click selects a range, the row-number gutter or a configured "enter multi-select" action also enters multi-select; a "Range fill" button appears when unselected rows sit between the first and last selected; selected items support Ctrl+A, Esc, batch delete with Ctrl+Z undo, "Copy path (N)", dragging to folders or favorite groups, "Set as list background", etc.
- **批量重命名 / Batch rename**: 选中 2 项以上时顶栏出现「批量重命名」（或按 `F2`）；编辑器提供「查找替换」（可选正则/区分大小写，替换为空即删字）、「前后缀/删字」、「模板」（`{name}` `{n}` `{date}` `{size}`，序号可设起始/位数/步长，默认 1/3/1）；可拖拽框选名称、`Ctrl+单击` 多光标、`Del` 删除、`Ctrl+Z` 撤销；冲突/非法名实时标红并阻止应用，`Enter` 应用、`Esc` 取消，整批可 `Ctrl+Z` 撤销 — With 2+ items selected the header shows "Batch rename" (or press `F2`); the editor offers Find/Replace (regex & case options, empty replacement deletes), Prefix/Suffix/Cut, and Template (`{name}` `{n}` `{date}` `{size}`, numbering start/digits/step default 1/3/1); drag box-select, Ctrl+click multi-caret, Del, Ctrl+Z undo; conflicts/invalid names are highlighted and block applying, Enter applies and Esc cancels, and the whole batch can be undone with Ctrl+Z
- **幻灯片浏览 / Slideshow**: 选中含图片的文件夹（可多个）时顶栏出现「幻灯片浏览」；按间隔自动轮播，控制条可上一张/下一张/暂停并调整间隔（100ms–60s），`F11` 或中键点最大化按钮全屏，`Esc` 逐级退出（全屏 → 关闭预览） — Select folder(s) containing images and the header shows "Slideshow"; auto-plays at an adjustable interval (100ms–60s) with prev/next/pause controls, F11 or middle-click maximize toggles fullscreen, Esc exits step by step
- **Ctrl+拖出文件 / Ctrl-drag out**: 预览窗控制条按住 `Ctrl` 拖动头部，直接把当前文件拖出（OLE FileDrop），可丢进资源管理器、达芬奇、聊天窗口等 — Ctrl-drag the preview header to drag the current file out (OLE FileDrop) into Explorer, DaVinci, chat windows, etc.
- **视频预览延时 / Video preview delay**: 视频悬停预览默认比全局延时多等 0.8 秒触发（可调 0–5 秒或关闭），避免误触起播；开启边缘触发时不再额外延时 — Video hover previews wait an extra 0.8s by default (adjustable 0–5s or off) to avoid accidental playback; no extra delay when edge triggering is on
- **预览边缘触发 / Edge trigger zone**: 预览触发位置可选关/左/右/双侧，触发区宽度 1–50%，只在条目边缘触发预览，中间区域留给改名/右键/拖拽 — Preview trigger zone can be off/left/right/both with 1–50% width, so previews fire only at item edges and the middle stays free for rename/right-click/drag
- **大图标视图触发位置 / Icon view trigger zone**: 大/中图标视图下可选图标的左/右/上/整格区域触发，宽度 0=自动（上方取居中正方形、左右取图标区的 1/4） — In medium/large icon views choose left/right/top/whole tile trigger area; width 0 = auto (centered square for top, quarter of icon area for sides)
- **触发区域可视化编辑 / Visual trigger zone editor**: 设置里直观拖拽触发边界线/矩形（列表视图两条边界线、图标视图四框，框内可平移），双击复位、方向键微调；数值可按百分比或像素，全 0 = 整条目触发 — Drag trigger boundary lines/rectangles in settings (two lines in list view, a rectangle in icon view, pannable inside), double-click to reset, arrow keys to nudge; values in % or px, all zero = whole item
- **快捷操作（中键 / 左键长按）/ Quick actions (middle-click / long-press)**: 触发区域、列表标题、列表标题栏、列表行、预览窗标题、预览区域各可绑定中键点击与左键长按动作：重命名、删除到回收站、打开设置、重启、退出、切换深浅主题、固定为桌面卡片、设为列表背景、进入多选；长按判定时长 200–1500ms 可调 — Trigger area, list title, list header, list row, preview title and preview area can each bind middle-click and left long-press to rename/delete/settings/restart/exit/theme/pin card/set list background/enter multi-select; hold delay 200–1500ms
- **视频预览按键 / Video preview keys**: 视频预览打开且资源管理器/桌面为前台时，`P`/`J`/`L`/`N`/`[`/`]`/`X` 默认执行播放暂停、快退 5 秒、快进 5 秒、静音、倍速−、倍速+、关闭预览，各键动作可在设置中重映射 — With a video preview open and Explorer/desktop focused, P/J/L/N/[/]/X act as play·pause, rewind 5s, forward 5s, mute, speed−, speed+, close; each key is remappable in settings
- **视频结束后动作 / Video end action**: 设置「视频结束后」可选 暂停 / 循环播放 / 下一文件 / 上一文件（默认循环播放）；系统解码与 ffmpeg 兜底通道均生效，下一/上一文件按同目录可预览文件顺序切换 — Settings "When video ends" offers Pause / Loop / Next file / Previous file (default Loop); works for both the native decoder and the ffmpeg fallback, with next/previous following the folder's previewable file order
- **音频封面 / Audio cover art**: 封面按「替换封面 → 内嵌封面 → 同目录 cover/folder/front → 默认图」加载；把图片/剪贴板位图/网页图片拖到封面区即可替换（按文件哈希存于 `audio_covers`，并尝试写回音频元数据）；悬停封面右下角按钮可按文件名搜索封面图（中文百度、其他语言 Google，右键切换引擎） — Covers resolve in order override → embedded → folder cover/folder/front → default; drop an image, bitmap or web image onto the cover to replace it (stored under `audio_covers`, also written back to tags when possible); the corner button searches by filename (Baidu for Chinese, Google otherwise, right-click to switch)
- **音频可视化 / Audio visualizer**: 设置三选一 无 / 波形 / 频谱，波形需全量解码较占 CPU，频谱更轻 — Choose None / Waveform / Spectrum in settings; waveform decodes fully (heavier CPU), spectrum is lighter
- **自定义列表背景 / Custom list background**: 设置「自定义颜色」可为文件列表设置背景图片或图片文件夹，模糊度 0–40、遮罩浓度 0–255 滑块保证文字可读，支持定时换图（0=关闭，仅文件夹模式）与每次打开列表换图；文件夹多图时在列表标题栏 `Ctrl+滚轮` 手动换图；选中单张图片时顶栏出现「设为列表背景」 — Settings "Custom colors" lets you pick a background image or folder of images for the file list, with blur 0–40 and veil opacity 0–255 sliders for legibility, timed switching (0 = off, folder mode only) and switch-on-open; Ctrl+wheel on the list title cycles images of a folder; a single selected image shows "Set as list background" in the header
- **收藏列表视图与分组 / Favorites views & groups**: 每个分组可切换列表/图标/极简视图（极简仅显示图标），图标大小 48–180（`Ctrl+滚轮` 调整）；文件夹可「作为分组显示」并设置分组显示数量（1–200，默认 10）；支持拖拽排序、拖文件/文件夹进分组、Ctrl/Shift 多选；收藏列表可设快捷键（默认 `Ctrl+Alt+E`）与触发区域（色块可换色） — Each favorite group switches between list/icon/minimal view (minimal = icons only), icon size 48–180 (Ctrl+wheel); folders can be shown as a group with a display count (1–200, default 10); drag to reorder, drag files/folders into groups, Ctrl/Shift multi-select; favorites list supports a hotkey (default Ctrl+Alt+E) and a trigger area with cycleable color
- **图标模式增强 / Icon mode extras**: 表头 `Aa` 切换图标模式下文件名称显示/隐藏（全局记忆）；视频封面左上角显示时长角标（MP4/MOV 优先读取系统媒体时长，失败时回退估算） — Header `Aa` toggles file names in icon mode (remembered globally); video thumbnails show a duration badge at the top-left (system media duration for MP4/MOV with an estimation fallback)
- **悬停检测增强 / Hover detection refinements**: 图标/缩略图视图的格子间隙 8px 容差命中；UIA 命中点 250ms 缓存；按 desktop.ini 解析本地化显示名；目标保持稳定才提交触发 — 8px tolerance across tile gaps in icon/thumbnail views, 250ms UIA point cache, localized display names from desktop.ini, trigger committed only when the target is stable
- 

## 使用 / Usage

直接运行 `HoverExplorer.exe`，程序驻留系统托盘。

Run `HoverExplorer.exe` directly; the app resides in the system tray.

右键托盘图标（或列表面板空白处）可 / Right-click tray icon (or panel blank area) to:
- 切换语言 / 主题 — Switch language / theme
- 开关资源管理器悬停 / 文件预览 / 按钮提示 / 调试日志 / 系统提示 / 开机自启 / 隐藏托盘图标（各项均可在设置「托盘管理」中逐项控制显示与启用） — Toggle Explorer hover / file preview / button tooltips / debug log / system tooltip / autostart / hide tray (each entry's visibility and enablement is configurable under Settings → Tray management)
- **设置** → 自定义快捷键、悬停触发延时、关闭延迟（改动即生效） — **Settings** → hotkey, hover delay, close delay (live)
- 退出 — Exit

面板/预览窗口：拖动标题栏移动（移动后自动固定）；点固定按钮固定；右下角手柄调整尺寸。移动窗口不改变记住的尺寸，只有拖手柄/边缘才算。

Panel/preview: drag title bar to move (auto-pins after move); pin button to pin; bottom-right handle to resize. Moving doesn't change remembered size; only handle/edge drag does.

改名：面板顶部点文件夹名或 ✎ 就地重命名（`Enter` 提交 / `Esc` 取消）。

Rename: click folder name or ✎ at panel top (`Enter` to commit / `Esc` to cancel).

搜索：点击面板激活后按 `Ctrl+F` 展开搜索框（默认隐藏）。

Search: click panel to activate, then `Ctrl+F` to show search box (hidden by default).

键盘：鼠标移到列表面板上后，`↑`/`↓` 选择行，`→` 显示该行预览（子文件夹展开下一级列表），`←` 关闭预览回到列表；预览窗激活时 `←`/`→` 切换同目录文件，`PageUp`/`PageDown` 翻页，`Esc` 退出键盘模式。键盘接管仅在鼠标位于 HE 窗口或刚操作过键盘的短时间内生效，不会长期占用方向键。

Keyboard: with the pointer on a list panel, `↑`/`↓` select a row, `→` previews it (a subfolder opens the next level), `←` closes the preview and returns to the list; `←`/`→` inside an active preview switch files, `PageUp`/`PageDown` paginate, `Esc` leaves keyboard mode.

空格预览：先在 **设置 → 预览选项** 开启「空格预览」。在资源管理器/桌面选中文件后按 `Space` 弹出预览，再按 `Space` 关闭；预览窗打开时 `←`/`→` 切换到上一个/下一个文件。

Space preview: enable it under **Settings → Preview options** first. In Explorer/desktop select a file and press `Space` to preview it, `Space` again to close; `←`/`→` switch to the previous/next file while the preview is open.

筛选架：预览文件时按 `M`（或点预览控制条上的 `＋`）把当前文件加入/移出屏幕右上角的筛选架，`✓` 表示已在架中；在筛选架上左键卡片可预览、右键移除、拖出卡片可把文件拖到其他程序，底栏可一键复制全部到文件夹或清空。筛选架只在本次运行期间保留，清空后自动收起。

Selection tray: while previewing a file, press `M` (or click `＋` on the preview control bar) to add/remove the current file from the tray at the top-right; `✓` marks files already in the tray. Left-click a card to preview it, right-click to remove it, drag a card out to drop the file into another app; the bottom bar copies everything to a folder or clears the tray. The tray lasts for the current session only and collapses when empty.

多选与批量重命名：`Ctrl+单击` 或 `Shift+单击` 选择多项（也可点行首序号区进入多选）；选中 2 项以上时顶栏出现「批量重命名」，按 `F2` 或点它即可打开改名编辑器，支持查找替换、前后缀/删字与模板，`Enter` 应用、`Esc` 取消。

Multi-select & batch rename: `Ctrl+click` or `Shift+click` to select multiple rows (the row-number gutter also enters multi-select). With 2+ rows selected, click "Batch rename" in the header (or press `F2`) to open the editor with Find/Replace, Prefix/Suffix/Cut and Template modes; `Enter` applies, `Esc` cancels.

设置 → **关于** 页提供 GitHub Releases、GitHub 仓库、Issues 反馈与百度网盘下载链接，以及贡献者、打赏二维码和常见问题说明（MP3 修复工具、ffmpeg 下载、杀软误报等）。

**Settings → About** has GitHub Releases, the GitHub repo, Issues and Baidu Netdisk download links, plus contributors, a donation QR code and notes (MP3 fixer, ffmpeg download, antivirus false positives, etc.).

### 可选依赖：ffmpeg / Optional dependency: ffmpeg

大部分视频用系统解码器（Media Foundation）直接播放，无需任何额外依赖。
Windows 自带解码器的实际能力边界（实测）：H.264/HEVC **只支持 8bit 4:2:0**，
`yuv420p10le` / `yuv422p` / `yuv422p10le` / ProRes（Proxy·HQ·4444）等一律打不开。
只有这些"系统解不了"的规格才需要 ffmpeg 兜底：程序自动探测常见安装位置，
探测不到时该类视频只能显示缩略图。
可在 **设置 → 预览类型 → ffmpeg 路径** 指定 ffmpeg 可执行文件位置（留空=自动探测）。

> 兜底通道画面与声音都由 ffmpeg 处理，音频会先对齐到视频当前进度再起播；
> 系统解码器能开的文件仍走原生通道（带声音）。
> 码流高本身不是问题 —— 42 Mbps 的 8bit 4:2:0 文件系统解码器直接就播；
> 决定生死的是像素格式与编码（ProRes / 10bit / 4:2:2）。

Most videos play through the system decoder (Media Foundation) with no extra dependency.
Windows' built-in decoder only handles 8-bit 4:2:0 for H.264/HEVC — `yuv420p10le`,
`yuv422p`, `yuv422p10le` and ProRes (Proxy/HQ/4444) all fail to open.
Only those "system can't decode" specs need ffmpeg as a fallback: the app auto-detects common
install locations, and without it those videos fall back to a thumbnail.
Set an explicit path under **Settings → Preview types → ffmpeg path** (leave empty to auto-detect).

> The fallback channel now plays both picture and sound (ffmpeg), with audio aligned to the
> video position before it starts; files the system decoder can open still use the native path
> (with sound). High bitrate itself is not the problem — a 42 Mbps 8-bit 4:2:0 file opens
> natively; what matters is pixel format and codec.

## 快捷键 / Hotkey

默认 `Ctrl+Alt+Q`，功能为**切换悬停启用/禁用**。

Default `Ctrl+Alt+Q` — **toggle hover enable/disable**.

其他按键 / Other keys:
- `Space` — 空格预览开关（需在设置「预览选项」中开启） — Toggle space preview (enable under Settings → Preview options)
- `M` — 把当前预览的文件加入/移出筛选架 — Add/remove the previewed file to/from the selection tray
- `P` / `J` / `L` / `N` / `[` / `]` / `X` — 视频预览：播放暂停 / 快退 5 秒 / 快进 5 秒 / 静音 / 倍速− / 倍速+ / 关闭（可在设置中重映射） — Video preview: play·pause / rewind 5s / forward 5s / mute / speed− / speed+ / close (remappable in settings)
- `F2` — 选中 2 项以上时打开批量重命名 — Open batch rename with 2+ items selected
- `F11` — 预览窗进入/退出全屏；`Esc` — 退出全屏 / 关闭预览 / 取消多选 — Preview fullscreen toggle; Esc exits fullscreen / closes the preview / clears multi-select
- 收藏列表快捷键 — 默认 `Ctrl+Alt+E`，需在设置中启用 — Favorites list hotkey — `Ctrl+Alt+E` by default, enable in settings

在托盘「设置」面板中可 / In tray **Settings**:
- 勾选/取消「启用快捷键」 — Enable/disable hotkey
- 自由组合修饰键（Ctrl / Alt / Shift） — Combine modifiers (Ctrl / Alt / Shift)
- 点击按键框后按下任意键设置主键 — Click key box then press any key
- 调整悬停触发延时（0.1–3 秒） — Adjust hover delay (0.1–3s)

快捷键配置保存在 `config.json`，重启后生效。

Hotkey config saved in `config.json`, effective after restart.

## 编译 / Build

```powershell
cd <repo>
.\build.ps1   # 自动解析 GAC 引用、嵌入 WPF XAML 资源与图标，输出 HoverExplorer.exe / Mp3Fixer.exe
```

使用 .NET Framework 4.x 的 `csc.exe`；设置窗的 XAML 作为嵌入资源在运行时由 `XamlReader` 加载，无需 MSBuild / XAML 编译。

Build with .NET Framework 4.x `csc.exe`; settings XAML is embedded and loaded at runtime by `XamlReader` — no MSBuild / XAML compilation needed.

## 文件说明 / Files

| 文件 / File | 说明 / Description |
|------|------|
| `Program.cs` | 主循环、托盘菜单、快捷键、tooltip 隐藏 — Main loop, tray menu, hotkey, tooltip hide |
| `PopupForm.cs` | 悬停弹出面板、文件预览窗体 — Hover popup panel, preview form |
| `PreviewProvider.cs` | 各类文件预览渲染 — File preview renderers |
| `ExplorerSupport.cs` | 资源管理器 UIA 悬停检测 — Explorer UIA hover detection |
| `ExplorerUia.cs` | 名称区判定：表头查找、文字矩形/宽度估算 — Name area: header lookup, text rect/width |
| `RemoteReader.cs` | 桌面 ListView 远程读取 — Desktop ListView remote read |
| `NativeMethods.cs` | Win32 API P/Invoke — Win32 API P/Invoke |
| `Win11.cs` | DWM 毛玻璃/圆角/暗色标题区 — DWM blur/rounded corners/dark caption |
| `SettingsForm.cs` | 旧版 WinForms 设置面板（现以 WPF 设置窗为主） — Legacy WinForms settings panel (WPF shell is primary) |
| `MediaPreview.cs` | 音视频播放、波形/频谱、SVG、自绘进度条 — Audio/video play, waveform/spectrum, SVG, progress |
| `MediaDecoder.cs` | ffmpeg 定位/视频探测/帧流兜底播放器（系统解码器打不开时） — ffmpeg lookup, video probe, frame-stream fallback player |
| `WaveDecoder.cs` | 音频全量波形：MF 解码 + 峰值/RMS — Full waveform: MF decode + peak/RMS |
| `EntryListForm.cs` | 收藏·历史列表 — Favorites · History list |
| `EntryListPrototype.cs` | 收藏·历史列表的分组/图标视图/工具栏（`EntryListForm` 的 partial） — Favorites group/icon views & toolbar (partial of `EntryListForm`) |
| `CullTrayForm.cs` | 筛选架浮窗：收集标记文件、拖出/复制/清空 — Selection tray: marked files, drag-out/copy/clear |
| `AudioArtwork.cs` | 音频封面加载、拖入替换、搜索封面 — Audio cover art loading, drop-to-replace, cover search |
| `ColumnEditor.cs` / `ColumnBuffer.cs` | 批量重命名多列编辑器与文字宽度测量 — Batch rename column editor & text measurement |
| `HoverSources.cs` | 悬停场景统一接口（`IHoverSource`） — Unified hover scene interface |
| `DialogSupport.cs` | 打开/另存为对话框悬停与选入 — Open/Save dialog hover & pick |
| `TcSupport.cs` / `PerchSupport.cs` | Total Commander / Perch（及 Obsidian 联动）悬停场景 — TC / Perch (Obsidian links) hover scenes |
| `ArkeSupport.cs` | Arke（Rust/GPUI）悬停检测：WM_COPYDATA(state) 取目录 + UIA ListItem 取行 — Arke hover detection via WM_COPYDATA state API + UIA ListItem |
| `RustyFilesSupport.cs` | rustyfiles（Rust/GPUI）悬停检测：UIA 地址栏面包屑取目录 + 文件列表 ListItem — rustyfiles hover detection via UIA address breadcrumbs + file-list ListItem |
| `SlimScrollBar.cs` | 设置面板自绘细滚动条 — Settings self-drawn slim scrollbar |
| `MciAudioSession.cs` / `IMediaSession.cs` | MP3 MCI 播放会话与统一接口 — MP3 MCI session & unified interface |
| `Mp3Fixer.cs`（→ Mp3Fixer.exe） | 假 MP3 检测/批量转码工具 — Fake MP3 detect/batch transcode tool |
| `Config.cs` | 配置持久化 + 主题配色 — Config persistence + theme |
| `I18n.cs` | 7 语言国际化 — 7-language i18n |
| `PinCardForm.cs` | 固定文件桌面浮动卡片 — Pinned file desktop card |
| `CardPalette.cs` | 桌面卡片配色方案：默认 + 8 套出厂预设，支持自建/导入导出 — Card schemes: default + 8 presets, with custom save/import/export |
| `PaletteListForm.cs` | 滚轮切换配色的速查列表 — Scroll color cycle quick list |
| `ShellContextMenu.cs` | Windows 原生 shell 右键菜单 — Windows native shell context menu |
| `WpfSettingsWindow.cs` / `WpfSettingsBinding.cs` / `WpfControls.cs` | WPF 设置窗外壳、配置双向绑定与自绘控件 — WPF settings shell, config binding, custom controls |
| `WpfTriggerZoneEditor.cs` | 触发区域可视化编辑器（百分比/像素单位） — Visual trigger zone editor (% / px units) |
| `WpfSettings/*.xaml` | 设置窗页面 / 样式 / 深浅主题，作为嵌入资源运行时加载 — Settings pages, styles and themes, runtime-loaded XAML resources |
| `GeneratorLinks.cs` | 配色生成器本地 HTML / 在线链接入口 — Palette generator local HTML / online links |
| `build.ps1` | 一键编译脚本（自动解析 GAC 引用、嵌入 XAML 资源与图标） — One-click build script (auto GAC refs, embedded XAML and icon) |
