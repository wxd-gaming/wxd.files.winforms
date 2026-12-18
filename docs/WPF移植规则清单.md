# WPF 移植规则清单（WinForms 行为规则 → WPF 对照）

> 目的：功能对照表（WPF移植对照表.md）回答「有什么」，本清单回答「每条功能**精确怎么运转**」——常量、公式、时序、顺序、默认值、边界行为、文案口径。移植前先查本清单，实现必须逐条命中；对不上就是偏离，必须写清原因。
> 格式：`Bx.y 规则名 —— 精确规则。[证据 文件:行号]`，每组末尾给 WPF 对照。
> 状态口径：**遵循** = WPF 行为与规则一致；**偏离** = 有差异（注明差异）；**未移植** = WPF 不存在；**待核** = 需实机验证。

---

## A. 主壳 · 窗格划分与顶栏（已摸清）

### A.1 布局模式

- A1.1 三种布局：0=横向、1=纵向、2=流式；`LayoutIndex` 持久化（默认 2）。[Form1.cs:1070-1075](file:///D:/work/wxd.files.winforms/wxd.files.winforms/Form1.cs#L1070-L1075)
- A1.2 可用区 = 容器 Client 减 4 边 Padding；**Padding = ThemeMetrics.Gap = 6**；`availW/availH` 各钳制最小 50。[Form1.cs:1133-1138](file:///D:/work/wxd.files.winforms/wxd.files.winforms/Form1.cs#L1133-L1138), [ThemeControls.cs:1226](file:///D:/work/wxd.files.winforms/wxd.files.winforms/ThemeControls.cs#L1226)
- A1.3 横向：`panelW = w / count`（**整数除法**），逐窗格 `x = Padding.Left + i*panelW`，**最后一格吃剩余** `w - i*panelW`（消除法舍入误差）。[Form1.cs:1149-1159](file:///D:/work/wxd.files.winforms/wxd.files.winforms/Form1.cs#L1149-L1159)
- A1.4 纵向：同 A1.3 换到高度维。[Form1.cs:1161-1171](file:///D:/work/wxd.files.winforms/wxd.files.winforms/Form1.cs#L1161-L1171)
- A1.5 流式**窗格间隙 gap = 4**。[Form1.cs:1176](file:///D:/work/wxd.files.winforms/wxd.files.winforms/Form1.cs#L1176)
- A1.6 流式 3/5/7 特例：左边 count-1 个按 `leftCols = leftCount<=2 ? 1 : 2` 列排；**右边最后一个占 1/3 宽**（`rightW = (w-gap)/3`，整数除法）**且满高**。[Form1.cs:1178-1209](file:///D:/work/wxd.files.winforms/wxd.files.winforms/Form1.cs#L1178-L1209)
- A1.7 流式其余数量的**固定网格表**：1→1×1、2→2×1、4→2×2、6→3×2、8→4×2、9→3×3、10→5×2。[Form1.cs:1215-1249](file:///D:/work/wxd.files.winforms/wxd.files.winforms/Form1.cs#L1215-L1249)
- A1.8 网格内 `cellW = (w - gap*(cols-1)) / cols`（整数除法），行/列**最后一格吃剩余**消除误差。[Form1.cs:1251-1267](file:///D:/work/wxd.files.winforms/wxd.files.winforms/Form1.cs#L1251-L1267)
- A1.9 窗口尺寸变化即重排（`ClientRectangle.Width > 10` 才执行）。[Form1.cs:1272-1279](file:///D:/work/wxd.files.winforms/wxd.files.winforms/Form1.cs#L1272-L1279)
- A1.10 切窗格数：**销毁重建全部面板**（Dispose + 清容器），`RestoreTabs(skipAutoNavigate:false)`，应用当前主题，重排，`SaveGlobalState`。[Form1.cs:1080-1100](file:///D:/work/wxd.files.winforms/wxd.files.winforms/Form1.cs#L1080-L1100), [:862-869](file:///D:/work/wxd.files.winforms/wxd.files.winforms/Form1.cs#L862-L869)
- A1.11 启动路径：**轻量建窗**（面板 `Visible=false`、`RestoreTabs(skipAutoNavigate:true)`），随后 `InitializeDeferredAsync` 逐个加载（「正在加载窗格 i/n…」）。[Form1.cs:1102-1124](file:///D:/work/wxd.files.winforms/wxd.files.winforms/Form1.cs#L1102-L1124), [:209-273](file:///D:/work/wxd.files.winforms/wxd.files.winforms/Form1.cs#L209-L273)

### A.2 顶栏

- A2.1 标题文字「多窗格文件管理」（Theme.Title），右侧**分段控件三段：窗格 / 布局 / 主题**，点段即激活该段并弹对应菜单（菜单锚点 = 该段矩形 `(left, bottom+2)`）。[Form1.cs:334-352](file:///D:/work/wxd.files.winforms/wxd.files.winforms/Form1.cs#L334-L352), [:768-778](file:///D:/work/wxd.files.winforms/wxd.files.winforms/Form1.cs#L768-L778)
- A2.2 动作按钮五枚：阅读器 / 日志分析 / 文本比对 / 工具箱 / 笔记，全部 `Primary=true, Raised=true`；**统一宽度 = max(各按钮 FitWidth(text, 84))**（FitWidth = 文字宽 + 24，最小 84）。[Form1.cs:358-421](file:///D:/work/wxd.files.winforms/wxd.files.winforms/Form1.cs#L358-L421), [:498-507](file:///D:/work/wxd.files.winforms/wxd.files.winforms/Form1.cs#L498-L507), [ThemeControls.cs:223-227](file:///D:/work/wxd.files.winforms/wxd.files.winforms/ThemeControls.cs#L223-L227)
- A2.3 右侧四枚 Ghost 按钮，**视觉顺序自左向右：保存状态、命令管理、设置、关于**（代码按 关于→设置→命令管理→保存状态 加入 RightToLeft 流）。[Form1.cs:423-471](file:///D:/work/wxd.files.winforms/wxd.files.winforms/Form1.cs#L423-L471)
- A2.4 顶栏底 1px Border 分隔线横跨整条；顶栏高 = `ThemeMetrics.BarHeight + TopBarExtraHeight`。[Form1.cs:473-481](file:///D:/work/wxd.files.winforms/wxd.files.winforms/Form1.cs#L473-L481), [:491-496](file:///D:/work/wxd.files.winforms/wxd.files.winforms/Form1.cs#L491-L496)
- A2.5 动态自定义命令按钮混排于动作按钮区（独立按钮带自定义底色，分组按钮「group ▾」下拉）。[Form1.cs:1346-1531](file:///D:/work/wxd.files.winforms/wxd.files.winforms/Form1.cs#L1346-L1531)

### A.3 三个菜单（构造与勾选规则）

- A3.1 菜单基座：`Font = Theme.List`、无图边距、有勾选边距；**勾选按组管理**（Tag = (组名, 值)，`CheckGroup` 只勾同组当前值）。[Form1.cs:780-806](file:///D:/work/wxd.files.winforms/wxd.files.winforms/Form1.cs#L780-L806)
- A3.2 窗格菜单：`1 个窗格`…`10 个窗格`（勾选当前数）→ 分隔线 → `显示隐藏文件`（勾选 = ShowHiddenFiles）。[Form1.cs:808-821](file:///D:/work/wxd.files.winforms/wxd.files.winforms/Form1.cs#L808-L821)
- A3.3 布局菜单：横向布局 / 纵向布局 / 纵横交错流式布局（勾选当前）。**没有增减窗格项**。[Form1.cs:823-831](file:///D:/work/wxd.files.winforms/wxd.files.winforms/Form1.cs#L823-L831)
- A3.4 主题菜单：深色 / 浅色（勾选当前明暗）→ 分隔线 → `界面设置…` → 分隔线 → 8 皮肤（纯中文名：天蓝提质/密集工具/北欧蓝灰/暖沙护眼/复古暖棕/德古拉紫/薄荷绿/淑女粉，勾选当前）。**没有字号 +/- 项**（字号在设置窗）。[Form1.cs:833-859](file:///D:/work/wxd.files.winforms/wxd.files.winforms/Form1.cs#L833-L859)
- A3.5 切窗格数/布局/明暗后调 `CheckGroup` 同步勾选 + `SaveGlobalState`。[Form1.cs:861-895](file:///D:/work/wxd.files.winforms/wxd.files.winforms/Form1.cs#L861-L895)

### A.4 窗口尺寸

- A4.1 主窗 1300×750、MinimumSize 600×450、起始 Maximized、CenterScreen。**不记忆窗口位置**。[Form1.cs:275-290](file:///D:/work/wxd.files.winforms/wxd.files.winforms/Form1.cs#L275-L290)

**WPF 对照**（§A 已移植，PaneGrid 离屏布局 3 布局×10 窗格数共 30 例全 PASS）：
- A1.1–A1.9：**遵循**。新增 [PaneGrid.cs](file:///D:/work/wxd.files.winforms/wxd.files.wpf/Controls/PaneGrid.cs) 精确复刻 DoHorizontal/DoVertical/DoFlow（整数除法、最后一格吃剩余、gap=4、3/5/7 特例、固定网格表、min-50 钳制），宿主 Margin=6 对应容器 Padding，尺寸变化自动重排。
- A1.10：**遵循**。SetPaneCount 先 SaveAllState 再销毁重建全部 FilePane + Restore。
- A1.11：**未移植**。启动仍同步枚举，轻量建窗 + InitializeDeferredAsync 延迟加载待做。
- A2.1：**待核**。分段三段「窗格/布局/主题」+ 段锚点菜单（Bottom+2px）+ 激活段 Accent 底已实现，视觉待实机核。
- A2.2：**遵循**。五动作按钮等宽 = max(FormattedText 宽+24, 84)，随字号重算。
- A2.3：**遵循**（顺序一致）。
- A2.4：**部分**（1px 线有，高度体系未对齐）。
- A3.2：**遵循**。窗格菜单「1 个窗格」…「10 个窗格」+ 分隔 + 显示隐藏文件，勾选当前。
- A3.3：**遵循**。布局菜单仅 3 项，无增减窗格。
- A3.4：**遵循**。深色/浅色 + 分隔 + 界面设置… + 分隔 + 8 纯中文皮肤，无字号 +/-。
- A4.1：**遵循**。1300×750、Min 600×450、Maximized、CenterScreen。

---

## B. CSV 阅读器宿主 · 目录树 / 工具区 / 冲突入口 / 列关联 / Tips / 对话框（已摸清）

> 证据缩写：**CRF**=CsvReaderForm.cs、**CSF**=CsvReaderStandaloneForm.cs、**DLT**=DataGridLinkToolTip.cs、**LND**=LineNumberJumpDialog.cs、**CED**=CellEditDialog.cs、**CMD**=ColumnManagerDialog.cs、**DDF**=DuplicateDetailForm.cs、**NID**=NewItemDialog.cs（均在 wxd.files.winforms/ 下）。表格浏览控件本体规则见 §C。

### B.1 窗口结构

- B1.1 主窗尺寸 —— ClientSize=1200×800，MinimumSize=800×800，StartPosition=CenterScreen，WindowState=Maximized，Text=「CSV/Excel阅读器」，Icon=WindowIcons.Reader，Font=Theme.Body。[CRF:191-197](file:///D:/work/wxd.files.winforms/wxd.files.winforms/CsvReaderForm.cs#L191-L197)
- B1.2 标题带目录 —— _currentDir 非空时 Text=「CSV/Excel阅读器 - {_currentDir}」，构造末尾与目录变化时调 UpdateTitle。[CRF:822-828](file:///D:/work/wxd.files.winforms/wxd.files.winforms/CsvReaderForm.cs#L822-L828)
- B1.3 左右主拆分 —— SplitContainer：SplitterDistance=400、FixedPanel=Panel1（左边固定），Panel1=左侧面板、Panel2=页签面板。[CRF:502-510](file:///D:/work/wxd.files.winforms/wxd.files.winforms/CsvReaderForm.cs#L502-L510)
- B1.4 左栏最小宽 300 —— Shown 事件内 await Task.Delay(200) 后若 SplitterDistance<300 则强制置 300（只补下限不覆盖更大值）。[CRF:164-176](file:///D:/work/wxd.files.winforms/wxd.files.winforms/CsvReaderForm.cs#L164-L176)
- B1.5 左栏三段 —— 顶部工具区 _pnlLeftTop(Dock=Top)、中间树容器 treeContainer(Dock=Fill, Padding.Bottom=RowH 防内容被状态栏遮挡)、底部状态栏 _pnlLeftBottom(Dock=Bottom, Height=RowH, BackColor=Header)。[CRF:416-453](file:///D:/work/wxd.files.winforms/wxd.files.winforms/CsvReaderForm.cs#L416-L453)
- B1.6 左栏顶部四行布局 —— LayoutLeftTop 按 margin/gap/RowH 逐行 SetBounds：行1 刷新目录+使用说明、行2 文件名过滤(宽 w=max(140,width-2*margin))、行3 内容搜索框(w-搜索按钮宽-gap)+搜索按钮、行4 Git拉取+仅显示冲突复选；_pnlLeftTop.Height=y+RowH+margin。[CRF:524-559](file:///D:/work/wxd.files.winforms/wxd.files.winforms/CsvReaderForm.cs#L524-L559)
- B1.7 左栏底部文件计数 —— 初始「共 0 个文件」，MiddleLeft、ForeColor=Muted、Padding=(Gap,0,0,0)。[CRF:227-236](file:///D:/work/wxd.files.winforms/wxd.files.winforms/CsvReaderForm.cs#L227-L236)
- B1.8 计数三段文案 —— 无过滤「共 {N} 个文件」；有过滤「共 {N} 个文件  文件匹配{X}个  内容匹配{Y}个」（双空格连接，缺项不显示，-1 表示无该过滤）；冲突模式「冲突文件: {X} 个（总{N}）」或「无冲突文件」。UpdateFileCountLabel 统一入口。[CRF:1855-1875](file:///D:/work/wxd.files.winforms/wxd.files.winforms/CsvReaderForm.cs#L1855-L1875), [:1922-1957](file:///D:/work/wxd.files.winforms/wxd.files.winforms/CsvReaderForm.cs#L1922-L1957)
- B1.9 树列头自绘 —— _pnlTreeHeader(Dock=Top, Height=RowHeight, BackColor=Header)：底部 1px Divider 线；「名称」左对齐(Theme.Head, Muted)、「大小」右对齐在右侧 SizeColumnWidth=72 宽列内。[CRF:437-448](file:///D:/work/wxd.files.winforms/wxd.files.winforms/CsvReaderForm.cs#L437-L448), [:1127-1143](file:///D:/work/wxd.files.winforms/wxd.files.winforms/CsvReaderForm.cs#L1127-L1143)
- B1.10 多页签宿主 —— ThemeTabControl：ItemSize=(200, ButtonHeight+4)、SizeMode=Fixed、Multiline、Padding=(12,4)；无页签时 Visible=false，ControlAdded/Removed 事件按 TabPages.Count>0 切换可见。[CRF:456-469](file:///D:/work/wxd.files.winforms/wxd.files.winforms/CsvReaderForm.cs#L456-L469)
- B1.11 ▼ 页签清单按钮 —— ThemeButton「▼」尺寸 RowH×RowH、Anchor=Top|Right、Ghost、位于页签面板右上角(gap 边距)，SizeChanged 时重算 Location，BringToFront 盖在 TabControl 上；点击 ShowTabMenu 列出全部页签，当前页 Checked+BodyBold，点击切 SelectedIndex。[CRF:471-499](file:///D:/work/wxd.files.winforms/wxd.files.winforms/CsvReaderForm.cs#L471-L499), [:2592-2616](file:///D:/work/wxd.files.winforms/wxd.files.winforms/CsvReaderForm.cs#L2592-L2616)
- B1.12 自绘页签 —— OwnerDrawFixed：先铺整格 Window 底色防系统灰；选中底 Accent/边框 Accent、未选中底 Selection/边框 Border；圆角 6 仅顶部两角（AddArc 180→90、270→90，底边直）；选中页签底部多延伸 2px 并画 2px 遮盖线；文本区 (X+10, Y+4, W-32, H-8) 左对齐垂直居中 EndEllipsis，选中用 AccentText 否则 SelectionText。[CRF:2469-2554](file:///D:/work/wxd.files.winforms/wxd.files.winforms/CsvReaderForm.cs#L2469-L2554)
- B1.13 页签 × 关闭热区 —— 绘制热区 (Right-18, Top+6, 12, 12) 交叉线 pen 1.5，选中色 Mix(Accent,White,0.5) 否则 Muted；命中热区 (Right-16, Top+4, 12, 12) 左键 → CloseTab(i)，右键在 tabRect 内 → ShowTabContextMenu。[CRF:2448-2465](file:///D:/work/wxd.files.winforms/wxd.files.winforms/CsvReaderForm.cs#L2448-L2465), [:2535-2542](file:///D:/work/wxd.files.winforms/wxd.files.winforms/CsvReaderForm.cs#L2535-L2542)
- B1.14 关窗流程 —— OnFormClosing：RemoveListener(VCS)+Cancel 加载/搜索 CTS+逐页签 ForceFlushBeforeClose（任一拒绝则 e.Cancel=true）；OnFormClosed 释放本窗口私有 _cache。[CRF:2734-2768](file:///D:/work/wxd.files.winforms/wxd.files.winforms/CsvReaderForm.cs#L2734-L2768)

**WPF 对照（B.1）**：**偏离**。ReaderWindow 无 300px 最小拆分约束、无自绘页签与 × 热区、无 ▼ 清单、无「共 N 个文件」计数、页签标题仅文件名；Tab 关闭只有按钮 OnCloseTab。[ReaderWindow.xaml.cs:236-240](file:///D:/work/wxd.files.winforms/wxd.files.wpf/ReaderWindow.xaml.cs#L236-L240)

### B.2 目录树与文件列表

- B2.1 图标缓存 —— ImageList 16×16/Depth32Bit；预置键「folder」("folder"+FILE_ATTRIBUTE_DIRECTORY=0x10)与「default」(".csv"，USEFILEATTRIBUTES)；SHGetFileInfo 后立刻 Icon.FromHandle→ToBitmap 入库，finally 里 DestroyIcon（Icon.FromHandle 不拥有句柄）。[CRF:360-382](file:///D:/work/wxd.files.winforms/wxd.files.winforms/CsvReaderForm.cs#L360-L382)
- B2.2 缓存键与回退 —— 目录键 "dir_"+path.GetHashCode()，文件键 "file_"+小写扩展名（无扩展名按 ".csv"）；命中 IndexOfKey 直接返回不调 Shell；目录用真实路径且不带 USEFILEATTRIBUTES，文件带 USEFILEATTRIBUTES；HICON 为空回退 "folder"/"default"。[CRF:593-639](file:///D:/work/wxd.files.winforms/wxd.files.winforms/CsvReaderForm.cs#L593-L639)
- B2.3 懒加载 —— BeforeExpand 仅在唯一子节点 Tag=="__placeholder__" 时清除并 LoadChildrenToNode，随后 BeginUpdate/EndUpdate 包住；加载后对该目录 VcsStatusCache.RefreshAsync（异步，UI 由事件回填）。[CRF:642-671](file:///D:/work/wxd.files.winforms/wxd.files.winforms/CsvReaderForm.cs#L642-L671)
- B2.4 子目录过滤 —— GetSubDirectories 排除目录名 .svn/.git/.wxd-work；ShowHiddenFiles=false 时再按 FileAttributes.Hidden 过滤（GetAttributes 异常则保留）。[CRF:771-795](file:///D:/work/wxd.files.winforms/wxd.files.winforms/CsvReaderForm.cs#L771-L795)
- B2.5 文件扫描扩展名表 —— 目录节点仅枚举 *.csv、*.xls、*.xlsx 三扩展（xls 与 xlsx 合并为 Excel 类型节点）；隐藏文件按全局 ShowHiddenFiles 过滤；目录级 UnauthorizedAccessException/Exception 静默吞。[CRF:694-768](file:///D:/work/wxd.files.winforms/wxd.files.winforms/CsvReaderForm.cs#L694-L768), [:1781-1838](file:///D:/work/wxd.files.winforms/wxd.files.winforms/CsvReaderForm.cs#L1781-L1838)
- B2.6 占位节点判定 —— 子目录用 Directory.EnumerateFileSystemEntries(subDir).Any() 判空（首个条目即停），非空才挂 "__placeholder__" 占位节点。[CRF:727-734](file:///D:/work/wxd.files.winforms/wxd.files.winforms/CsvReaderForm.cs#L727-L734)
- B2.7 根节点构建 —— BuildTreeFromRoot 用目录名做根节点并立即 rootNode.Expand() 触发首层加载；目录不存在则清空并计数 0。[CRF:1878-1909](file:///D:/work/wxd.files.winforms/wxd.files.winforms/CsvReaderForm.cs#L1878-L1909)
- B2.8 文件名过滤防抖 —— ThemeField 占位「文件名过滤，支持 || 和 &&」；TextChanged 重启 300ms System.Windows.Forms.Timer，到期 Stop 后 ApplyFileFilter；Esc 置空文本并 e.Handled=true。[CRF:239-258](file:///D:/work/wxd.files.winforms/wxd.files.winforms/CsvReaderForm.cs#L239-L258), [:1912-1916](file:///D:/work/wxd.files.winforms/wxd.files.winforms/CsvReaderForm.cs#L1912-L1916)
- B2.9 过滤语义 —— Trim 后 "||"→" | "、"&&"→" & "；匹配对象为 RelativePath 或备注名（备注非空才参与）任一命中；MatchesFilter：含 '|' 任一词命中（OrdinalIgnoreCase）、含 '&' 全部命中、否则子串。[CRF:1918-1983](file:///D:/work/wxd.files.winforms/wxd.files.winforms/CsvReaderForm.cs#L1918-L1983), [:2069-2088](file:///D:/work/wxd.files.winforms/wxd.files.winforms/CsvReaderForm.cs#L2069-L2088)
- B2.10 过滤树构建 —— 命中文件按 RelativePath 排序，按目录重建树（GetOrCreateParentNode 递归补中间目录，根外目录挂根下），BuildFilteredTreeFromFiles 后 ExpandAll 全展开。[CRF:1985-2067](file:///D:/work/wxd.files.winforms/wxd.files.winforms/CsvReaderForm.cs#L1985-L2067)
- B2.11 空过滤还原 —— 空 filter 时 _fileNameMatchCount=-1 并 BuildTreeFromRoot（懒加载树）；正常过滤会重置 _contentMatchCount=-1（可见列表已变）。[CRF:1959-1966](file:///D:/work/wxd.files.winforms/wxd.files.winforms/CsvReaderForm.cs#L1959-L1966)
- B2.12 树节点单击/双击打开 —— 仅左键；File.Exists 命中时：冲突模式→OpenConflictResolveInTab，否则 DetectFileType+OpenFile；目录节点且 e.X < Bounds.Left-6（展开标记格内）单击 Toggle 展开收起。[CRF:2091-2137](file:///D:/work/wxd.files.winforms/wxd.files.winforms/CsvReaderForm.cs#L2091-L2137)
- B2.13 备注名显示 —— GetFileDisplayText：有备注返回「{备注} ({文件名})」否则文件名；文件节点文本与打开页签标题都用它。[CRF:673-681](file:///D:/work/wxd.files.winforms/wxd.files.winforms/CsvReaderForm.cs#L673-L681), [:2384-2390](file:///D:/work/wxd.files.winforms/wxd.files.winforms/CsvReaderForm.cs#L2384-L2390)
- B2.14 VCS 状态前缀与颜色 —— VCS 刷新事件回填节点文本 prefix+baseText（递归子树）；自绘 DrawNode 时 Normal 状态色回落 Theme.P.Text，选中一律 SelectionText，其余用 GetStatusColor；避免在绘制中调 File.Exists。[CRF:880-1007](file:///D:/work/wxd.files.winforms/wxd.files.winforms/CsvReaderForm.cs#L880-L1007), [:1009-1113](file:///D:/work/wxd.files.winforms/wxd.files.winforms/CsvReaderForm.cs#L1009-L1113)
- B2.15 设置别名对话框 —— 树右键「设置别名」仅文件可点：380×120 FixedDialog/CenterParent；提示「为文件 "{名}" 设置别名：（留空则清除别名）」；按钮 确定(primary,OK)/清除(Cancel)，AcceptButton=确定、CancelButton=清除；OK 且 Trim 后与旧值不同才 SetFileRemark(_currentDir, relativePath, trimmed)，空串从字典移除，随后刷新该节点文本与已开页签标题（Tag 相等即改）。[CRF:2154-2227](file:///D:/work/wxd.files.winforms/wxd.files.winforms/CsvReaderForm.cs#L2154-L2227)
- B2.16 文件大小缓存 —— _fileSizes 按路径只 stat 一次（取不到记 -1 留空），自绘大小列右对齐 Muted 色，目录/占位节点不画；树 Resize/滚动/主题变化触发整树重绘。[CRF:1115-1125](file:///D:/work/wxd.files.winforms/wxd.files.winforms/CsvReaderForm.cs#L1115-L1125)

**WPF 对照（B.2）**：**偏离**。有懒展开占位与 300ms 防抖；无 SHGetFileInfo 图标缓存、无 .git/.svn/.wxd-work 排除（只滤 Hidden）、无单击打开（仅 OnFileActivate）、无大小列/列头、无别名对话框与备注显示；扩展名表多出 .xlsm。[ReaderWindow.xaml.cs:34](file:///D:/work/wxd.files.winforms/wxd.files.wpf/ReaderWindow.xaml.cs#L34)

### B.3 顶部工具区

- B3.1 刷新目录 —— 先退出冲突模式（_showConflictOnly=false 且复选框同步取消勾选），再 LoadFilesAsync 重扫（清 _fileSizes、Cancel 旧 CTS、后台 ScanDirectory、主线程 Invoke 重读备注+BuildTreeFromRoot+ApplyFileFilter+InitializeVcsStatusAsync）。[CRF:1353-1365](file:///D:/work/wxd.files.winforms/wxd.files.winforms/CsvReaderForm.cs#L1353-L1365), [:1709-1769](file:///D:/work/wxd.files.winforms/wxd.files.winforms/CsvReaderForm.cs#L1709-L1769)
- B3.2 使用说明 —— ThemeButton「使用说明」(Ghost, Hand) → HelpForm.ShowHelp(this,「使用说明 - CSV/Excel 阅读器」, helpText)，全文约 120 行（含 || 与 &&、Esc 清空、单击/双击打开、VCS 忽略目录、关联高亮等自述）。[CRF:260-268](file:///D:/work/wxd.files.winforms/wxd.files.winforms/CsvReaderForm.cs#L260-L268), [:1367-1491](file:///D:/work/wxd.files.winforms/wxd.files.winforms/CsvReaderForm.cs#L1367-L1491)
- B3.3 内容搜索触发 —— 占位「搜索文件内容...」；Enter 触发搜索（SuppressKeyPress）、Esc 调 OnCancelSearchClick；空关键词→Alert「请输入要搜索的内容关键词」；_allFiles 空→「请先选择目录加载文件」；可见集空→「文件名过滤后没有可见的文件」/「没有可搜索的文件」。[CRF:270-299](file:///D:/work/wxd.files.winforms/wxd.files.winforms/CsvReaderForm.cs#L270-L299), [:2775-2826](file:///D:/work/wxd.files.winforms/wxd.files.winforms/CsvReaderForm.cs#L2775-L2826)
- B3.4 搜索并行与进度 —— 快照 _allFiles 后按当前文件名过滤取可见集；Parallel.ForEach MaxDegreeOfParallelism=Environment.ProcessorCount；进度文本「{total} / {processing} / {completed} / {pct:F1}%」；UI 节流：done==1 或距上次≥300ms 或 done==total 才 Invoke，且 CAS 时间戳保证单线程 Invoke，版本号不等不更新；初始「{total} / 0 / 0 / 0.0%」、完成「{total} / 0 / {total} / 100.0%」。[CRF:2839-2970](file:///D:/work/wxd.files.winforms/wxd.files.winforms/CsvReaderForm.cs#L2839-L2970)
- B3.5 搜索取消/清除 —— 「清除」按钮 FillOverride=Danger、宽度 52、仅搜索中可见；点击 Cancel CTS+递增版本号+清空搜索框与 _lastContentSearchKeyword+隐藏进度+恢复按钮+_contentMatchCount=-1+ApplyFileFilter（保留文件名过滤）。[CRF:301-328](file:///D:/work/wxd.files.winforms/wxd.files.winforms/CsvReaderForm.cs#L301-L328), [:2944-2962](file:///D:/work/wxd.files.winforms/wxd.files.winforms/CsvReaderForm.cs#L2944-L2962)
- B3.6 命中替换树 —— 命中>0：_contentMatchCount=命中数，BuildFilteredTreeFromFiles(命中集)；命中=0：清空树、计数 0、Alert「未找到包含"{kw}"的文件」（标题「搜索结果」）。[CRF:2924-2941](file:///D:/work/wxd.files.winforms/wxd.files.winforms/CsvReaderForm.cs#L2924-L2941)
- B3.7 CSV 内容匹配 —— 优先 _cache.GetDataTableReadOnly 全格 ToString 匹配；未缓存则磁盘逐行读，编码回退顺序 UTF8→GBK(936)→Encoding.Default，StreamReader detectEncodingFromByteOrderMarks=true、FileShare.ReadWrite；全程 OrdinalIgnoreCase。[CRF:2994-3036](file:///D:/work/wxd.files.winforms/wxd.files.winforms/CsvReaderForm.cs#L2994-L3036)
- B3.8 Excel 内容匹配 —— 优先缓存；否则注册 CodePagesEncodingProvider 后 ExcelReaderFactory.CreateReader、AsDataSet(UseHeaderRow=false) 取第一表全格匹配。[CRF:3038-3089](file:///D:/work/wxd.files.winforms/wxd.files.winforms/CsvReaderForm.cs#L3038-L3089)
- B3.9 搜索关键字带入新页签 —— 命中后 _lastContentSearchKeyword 保持，此后 OpenFile 的 TableBrowserOptions.InitialContentFilter=该关键字，且 Cache=本窗口共享 _cache（复用 FileDataCache）。[CRF:2375-2381](file:///D:/work/wxd.files.winforms/wxd.files.winforms/CsvReaderForm.cs#L2375-L2381), [:2832](file:///D:/work/wxd.files.winforms/wxd.files.winforms/CsvReaderForm.cs#L2832)
- B3.10 Git/SVN 更新入口 —— 按钮文本按 VCS 类型「Git拉取」/「SVN更新」，FillOverride=绿 Signal(22,163,74)；点击时禁用+文本「正在更新...」；调用 VersionControlHelper.UpdateAsync（命令、936 编码、冲突行 C/CONFLICT/Automatic merge failed 解析在共享逻辑层）；finally 恢复按钮+文本「🔄 更新」。[CRF:330-337](file:///D:/work/wxd.files.winforms/wxd.files.winforms/CsvReaderForm.cs#L330-L337), [:1496-1552](file:///D:/work/wxd.files.winforms/wxd.files.winforms/CsvReaderForm.cs#L1496-L1552)
- B3.11 更新结果 Toast —— 无管控目录 Toast「当前目录不受 SVN 或 Git 管控」(Warning)；Started=false→Toast Error 5000ms(result.ErrorMessage ??「更新失败」)；有冲突→Alert Warning「{VCS} 更新完成，但检测到 {N} 个冲突。{NL}请手动解决冲突后提交。{NL}{NL}冲突详情：{NL}{前20行}{... 以及另外 N 行冲突信息}」（超 20 行才加尾巴）；成功→Toast「{VCS} 更新成功」；失败→Toast「{VCS} 更新失败：{Shorten}」5000ms；结束后 Invalidate+RefreshAsync+OnRefreshClick。[CRF:1496-1552](file:///D:/work/wxd.files.winforms/wxd.files.winforms/CsvReaderForm.cs#L1496-L1552)
- B3.12 仅显示冲突复选 —— ThemeCheckBox AutoCheck=false 手动翻转；无 VCS 时 Alert「当前目录不受 SVN 或 Git 管控。」；进入：清空文件名过滤框、_showConflictOnly=true、ApplyFileFilter（不预检有无冲突）；退出：还原过滤。冲突列表=状态 Conflicted 按 RelativePath 排序，与文本过滤取交集。[CRF:339-348](file:///D:/work/wxd.files.winforms/wxd.files.winforms/CsvReaderForm.cs#L339-L348), [:1554-1580](file:///D:/work/wxd.files.winforms/wxd.files.winforms/CsvReaderForm.cs#L1554-L1580), [:1922-1957](file:///D:/work/wxd.files.winforms/wxd.files.winforms/CsvReaderForm.cs#L1922-L1957)
- B3.13 VCS 面板显隐 —— ShowVcsPanel 用 _btnVcsUpdate.Enabled 与 _chkShowConflictOnly.Enabled 控制，InvokeRequired 时 Invoke 重入；VCS 监听用 AddListener/RemoveListener 实例派发避免多窗体互相误删订阅。[CRF:832-874](file:///D:/work/wxd.files.winforms/wxd.files.winforms/CsvReaderForm.cs#L832-L874)

**WPF 对照（B.3）**：**未移植**。刷新/使用说明/内容搜索/VCS 更新/仅显示冲突/搜索进度全部缺失，ReaderWindow 只有目录树+过滤框+打开文件对话框。

### B.4 冲突入口编排

- B4.1 页签去重 —— 冲突页签 Tag=「__conflict__{filePath}」，已存在则只 SelectedTab 不重建。[CRF:1588-1597](file:///D:/work/wxd.files.winforms/wxd.files.winforms/CsvReaderForm.cs#L1588-L1597)
- B4.2 配置透传 —— 按扩展名取目录级 4 项：.csv→GetCsv*/其余→GetExcel*（FrozenRows/HeaderRowIndex/UniqueColumnIndex/MappingRowIndex）。[CRF:1599-1615](file:///D:/work/wxd.files.winforms/wxd.files.winforms/CsvReaderForm.cs#L1599-L1615)
- B4.3 远程版本加载 —— 本地版本 ConflictResolveControl.LoadDataTableFromFile（null→Alert「无法读取文件: {path}」）；远程版本导出到 %TEMP%\wxd_conflict_load_{Guid:N}，Git revision=MERGE_HEAD、SVN=BASE，ExportRevisionAsync 成功才 LoadDataTableFromFile；remoteData==null 时用 localData.Copy()+localFileData 兜底；构造 ConflictResolveControl(filePath, vcsType, remoteData, localData, frozenRows, headerRowIndex, rootDir, uniqueColumnIndex, mappingRowIndex, remoteFileData, localFileData, cache)。[CRF:1617-1668](file:///D:/work/wxd.files.winforms/wxd.files.winforms/CsvReaderForm.cs#L1617-L1668)
- B4.4 冲突页签外观 —— TabPage 标题「⚠️ 冲突: {文件名}」、ToolTipText=全路径、BackColor=Surface，加入后 SelectedTab+AddCloseButtonToTab，随后 await LoadComparisonAsync，最后删除临时目录（失败吞）。[CRF:1670-1699](file:///D:/work/wxd.files.winforms/wxd.files.winforms/CsvReaderForm.cs#L1670-L1699)
- B4.5 保存后宿主刷新 —— control.SaveCompleted → VcsStatusCache.Invalidate+RefreshAsync(_currentDir)，若 _showConflictOnly 则 ApplyFileFilter 刷新冲突列表。[CRF:1681-1693](file:///D:/work/wxd.files.winforms/wxd.files.winforms/CsvReaderForm.cs#L1681-L1693)
- B4.6 右键入口 —— 树右键菜单「编辑冲突」Enabled = File.Exists && VcsStatusCache.GetFileStatus==Conflicted；冲突模式下树单击/双击文件节点也直开 OpenConflictResolveInTab。[CRF:2099-2130](file:///D:/work/wxd.files.winforms/wxd.files.winforms/CsvReaderForm.cs#L2099-L2130), [:2328-2335](file:///D:/work/wxd.files.winforms/wxd.files.winforms/CsvReaderForm.cs#L2328-L2335)
- B4.7 页签右键菜单顺序 —— 复制文件名 / 复制文件路径 / 编辑文件 → 分隔 → 关闭当前页签 / 关闭其它页签(>1 才可点) / 关闭全部页签；关闭其它/全部从后往前 CloseTab 遇取消即停。[CRF:2619-2686](file:///D:/work/wxd.files.winforms/wxd.files.winforms/CsvReaderForm.cs#L2619-L2686)

**WPF 对照（B.4）**：**未移植**。__conflict__ 页签、MERGE_HEAD/BASE 加载、MarkConflictResolved 刷新链均无对应实现。

### B.5 列关联跳转

- B5.1 独立窗打开链（查看关联表）—— LinkTableRequested → LinkTableSelectorDialog（条目=全部 _allFiles 的 (GetFileDisplayText, FullPath)），OK 且文件存在后 new CsvReaderStandaloneForm(new TableBrowserOptions(linkedPath){RootDir=_currentDir, Cache=_cache}, new LinkOpenOptions{DisplayName=displayName})，Show(this)。[CRF:2404-2428](file:///D:/work/wxd.files.winforms/wxd.files.winforms/CsvReaderForm.cs#L2404-L2428)
- B5.2 编辑关联表 —— EditLinkTableRequested 且 TargetFilePath 存在 → 本窗体 OpenFile(目标, DetectFileType) 开页签（复用去重与 InitialContentFilter 链）。[CRF:2431-2438](file:///D:/work/wxd.files.winforms/wxd.files.winforms/CsvReaderForm.cs#L2431-L2438)
- B5.3 独立窗标题与尺寸 —— Text=DisplayName 非空则用之否则文件名；IsLinkedFromCell=true → ClientSize 1300×350、MinimumSize 300×200；否则 1060×620、MinimumSize 560×350；StartPosition=CenterScreen、Icon=WindowIcons.Reader。[CSF:16-31](file:///D:/work/wxd.files.winforms/wxd.files.winforms/CsvReaderStandaloneForm.cs#L16-L31)
- B5.4 ShowMinimalUI 置位 —— IsLinkedFromCell=true 时 options.ShowMinimalUI=true（精简工具条由 TableBrowserControl 实现，见 §C）。[CSF:37-39](file:///D:/work/wxd.files.winforms/wxd.files.winforms/CsvReaderStandaloneForm.cs#L37-L39)
- B5.5 SetHighlight 参数 —— 构造后无条件调用 viewer.SetHighlight(linkOpt.HighlightColumnIndex, linkOpt.HighlightValue, linkOpt.HighlightColumnName, linkOpt.LinkConfig)。[CSF:41-43](file:///D:/work/wxd.files.winforms/wxd.files.winforms/CsvReaderStandaloneForm.cs#L41-L43)
- B5.6 旧构造映射 —— 废弃构造把 frozenRows/headerRowIndex 放进 TableBrowserOptions、highlight/linkConfig/displayName/isLinkedFromCell 放进 LinkOpenOptions，委托新构造。[CSF:54-72](file:///D:/work/wxd.files.winforms/wxd.files.winforms/CsvReaderStandaloneForm.cs#L54-L72)
- B5.7 缓存复用口径 —— 本窗体所有页签共用构造时 new 的 FileDataCache（CRF:50-51, 2380）；独立关联窗由调用方传同一 cache 实例；DisableColumnManagement 为 TBC 标志位（见 §C）。[CRF:50-51](file:///D:/work/wxd.files.winforms/wxd.files.winforms/CsvReaderForm.cs#L50-L51), [:2425](file:///D:/work/wxd.files.winforms/wxd.files.winforms/CsvReaderForm.cs#L2425)

**WPF 对照（B.5）**：**偏离**。OpenLinked(path,value)=OpenFile+SetContentFilter（内容过滤，非 SetHighlight/linkConfig），无 1300×350 独立窗、无 ShowMinimalUI/DisableColumnManagement、无备注名标题。[ReaderWindow.xaml.cs:187-191](file:///D:/work/wxd.files.winforms/wxd.files.wpf/ReaderWindow.xaml.cs#L187-L191), [TablePane.xaml.cs:944](file:///D:/work/wxd.files.winforms/wxd.files.wpf/Controls/TablePane.xaml.cs#L944)

### B.6 DataGridLinkToolTip 渲染引擎

- B6.1 字体三档 —— static：标题 Microsoft YaHei UI 10f Bold、正文 9f、提示 8f Italic；static 字体不随 Dispose 释放（后续实例复用）。[DLT:28-30](file:///D:/work/wxd.files.winforms/wxd.files.winforms/DataGridLinkToolTip.cs#L28-L30), [:274-275](file:///D:/work/wxd.files.winforms/wxd.files.winforms/DataGridLinkToolTip.cs#L274-L275)
- B6.2 主题色映射 —— 底 Surface、边框 Border、标题 Link、正文 Text、警告 Signal(200,40,40)、提示 Muted、分隔 Divider。[DLT:32-38](file:///D:/work/wxd.files.winforms/wxd.files.winforms/DataGridLinkToolTip.cs#L32-L38)
- B6.3 容器 —— ToolStripDropDown：AutoClose=false、DropShadowEnabled=false、Padding/Margin=Empty、Renderer=NoBorderRenderer（OnRenderToolStripBorder 空实现，DropDownBackground/ImageMargin 全 Transparent）；内容=ToolStripControlHost(自绘 Panel)。[DLT:67-85](file:///D:/work/wxd.files.winforms/wxd.files.winforms/DataGridLinkToolTip.cs#L67-L85), [:278-291](file:///D:/work/wxd.files.winforms/wxd.files.winforms/DataGridLinkToolTip.cs#L278-L291)
- B6.4 悬停时序 —— 注册网格时 ShowCellToolTips=false 并挂 MouseLeave→Hide、CellMouseMove、MouseMove、CellMouseDown→Hide（防挡右键菜单）；ColumnIndex<0 直接 Hide；行/列与上次不同 → 先 _dropDown.Close()（切格即隐）再重启 400ms 定时器。[DLT:87](file:///D:/work/wxd.files.winforms/wxd.files.winforms/DataGridLinkToolTip.cs#L87), [:107-141](file:///D:/work/wxd.files.winforms/wxd.files.winforms/DataGridLinkToolTip.cs#L107-L141)
- B6.5 移空白停表 —— MouseMove 且 HitTest 非 Cell → Stop 定时器并置 _lastRow/_lastCol=-1（防到期残留）；定时器到期先 Stop 再用 Cursor.Position 反向 HitTest 校验仍是 Cell 才 Show。[DLT:143-176](file:///D:/work/wxd.files.winforms/wxd.files.winforms/DataGridLinkToolTip.cs#L143-L176)
- B6.6 Show 内容空判 —— title==null && lines.Count==0 && rawText 空 → Hide；否则缓存 content 并 MeasureLayout。[DLT:178-192](file:///D:/work/wxd.files.winforms/wxd.files.winforms/DataGridLinkToolTip.cs#L178-L192)
- B6.7 悬浮位置与翻转 —— 基准 (鼠标X+14, 鼠标Y+8)；工作区=Screen.FromPoint(基准).WorkingArea；maxTipHeight=屏高×0.8；X 右侧放不下 → 左翻 (X-宽-14)，左翻也越界 → Right-宽-5，仍 <Left → Left+5；Y 下方放不下 → 上翻 (Y-高-8)，再越界 → max(Top, Bottom-高-5)，<Top → Top+5；面板/宿主/下拉三者 Size 同步后 _dropDown.Show(screenPos)。[DLT:194-236](file:///D:/work/wxd.files.winforms/wxd.files.winforms/DataGridLinkToolTip.cs#L194-L236)
- B6.8 宽高常量 —— PaddingH=14、PaddingV=10、LineSpacing=3、SeparatorHeight=1、SeparatorMargin=6、CornerRadius=6、MinWidth=160、MaxWidth=520、悬浮最大行 MaxHoverLines=10；宽=min(内容最大宽+28, 520) 且下限 160。[DLT:304](file:///D:/work/wxd.files.winforms/wxd.files.winforms/DataGridLinkToolTip.cs#L304), [:313-323](file:///D:/work/wxd.files.winforms/wxd.files.winforms/DataGridLinkToolTip.cs#L313-L323), [:600-601](file:///D:/work/wxd.files.winforms/wxd.files.winforms/DataGridLinkToolTip.cs#L600-L601)
- B6.9 行模式测量 —— 每行按 '\n' 拆子行（每子行继承 IsWarning），含 '→' 的原始行置 _hasLinkMapping；超过 10 行截断 Take(10)；截断或关联映射决定底部提示。[DLT:558-598](file:///D:/work/wxd.files.winforms/wxd.files.winforms/DataGridLinkToolTip.cs#L558-L598)
- B6.10 底部提示三态 —— _hasLinkMapping →「右键 → 查看关联表」优先；否则截断 →「更多内容 → 右键固定查看」；都无 → 空。提示画在分隔线（6+1+6 边距）下方 Muted 色。[DLT:596-598](file:///D:/work/wxd.files.winforms/wxd.files.winforms/DataGridLinkToolTip.cs#L596-L598), [:896-907](file:///D:/work/wxd.files.winforms/wxd.files.winforms/DataGridLinkToolTip.cs#L896-L907)
- B6.11 行模式高度 —— total=PaddingV+标题段(高+6+1+6)+Σ(每行约束宽测量高+3)-3(末行减)+提示段+PaddingV；maxTipHeight>0 时从后往前删行至 ≤可用高（至少留 1 行），删行后若提示为空则补「更多内容 → 右键固定查看」并重算可用高。[DLT:603-669](file:///D:/work/wxd.files.winforms/wxd.files.winforms/DataGridLinkToolTip.cs#L603-L669)
- B6.12 表模式判定与提示 —— 任一行 IsTableRow 即表模式（_hasLinkMapping=true 恒显提示）；列数=各行 Cells.Count 最大值；表头无则生成「列{i}」；自定义表头作为首行 TipLine(IsHeader=true) 插到警告行之后、普通行之前；行序=警告行在前。[DLT:444-448](file:///D:/work/wxd.files.winforms/wxd.files.winforms/DataGridLinkToolTip.cs#L444-L448), [:685-715](file:///D:/work/wxd.files.winforms/wxd.files.winforms/DataGridLinkToolTip.cs#L685-L715)
- B6.13 悬浮表模式行数 —— maxDataRows=10，truncated=行数>10；可见行=min(行数,10)，高=可见行×24+2；提示=截断「更多内容 → 右键固定查看」否则「右键 → 查看关联表」；受 maxTipHeight 挤压时减可见行（至少 1 行，24px/行）。[DLT:494-555](file:///D:/work/wxd.files.winforms/wxd.files.winforms/DataGridLinkToolTip.cs#L494-L555)
- B6.14 内嵌表去表格化 —— DataGridView：无增删/缩放/行头/列头/边框/网格线、ReadOnly、FullRowSelect 单选、ScrollBars=None（悬浮）、行高 24、Selection 色=底色；缺列单元格补「-」（悬浮）/「」（固定）。[DLT:717-750](file:///D:/work/wxd.files.winforms/wxd.files.winforms/DataGridLinkToolTip.cs#L717-L750), [:771-809](file:///D:/work/wxd.files.winforms/wxd.files.winforms/DataGridLinkToolTip.cs#L771-L809), [:1373-1406](file:///D:/work/wxd.files.winforms/wxd.files.winforms/DataGridLinkToolTip.cs#L1373-L1406)
- B6.15 内嵌表样式 —— 表头行：加粗+Link 色+底 Theme.CellTint(235,245,255)；警告行：Signal 红字+底 CellTint(255,240,240)（固定版 255,240,230）；列宽=max(40, min(该列最大内容宽+8, 200))；悬浮宽=Σ列宽+2。[DLT:779-822](file:///D:/work/wxd.files.winforms/wxd.files.winforms/DataGridLinkToolTip.cs#L779-L822), [:1431-1472](file:///D:/work/wxd.files.winforms/wxd.files.winforms/DataGridLinkToolTip.cs#L1431-L1472)
- B6.16 自绘圆角 —— OnPaint：AntiAlias+ClearTypeGridFit，四弧圆角矩形(CornerRadius=6)填 Surface 再描 1px Border；标题 Link 色；标题与内容间、提示前各画 1px Divider 分隔线（两端 PaddingH）。[DLT:827-908](file:///D:/work/wxd.files.winforms/wxd.files.winforms/DataGridLinkToolTip.cs#L827-L908), [:910-920](file:///D:/work/wxd.files.winforms/wxd.files.winforms/DataGridLinkToolTip.cs#L910-L920)
- B6.17 SafeDrawString 兜底 —— 空文本直接返回；DrawString 异常 → 截 2000 字符+过滤可打印字符(≥0x20 或 \n\r\t)重试；再异常放弃。[DLT:333-360](file:///D:/work/wxd.files.winforms/wxd.files.winforms/DataGridLinkToolTip.cs#L333-L360)
- B6.18 SafeMeasureString 兜底 —— MeasureString 异常 → TextRenderer.MeasureText（约束宽版带 WordBreak|NoPrefix）→ 再异常净化重试 → 最终返回 (50,16)。[DLT:363-431](file:///D:/work/wxd.files.winforms/wxd.files.winforms/DataGridLinkToolTip.cs#L363-L431)
- B6.19 固定 Tips 创建 —— CreatePinnedWindow 内容全空返回 null；先 RemoveAll(IsDisposed) 清理引用；PinnedTipWindow 同样 AutoClose=false+NoBorderRenderer。[DLT:248-258](file:///D:/work/wxd.files.winforms/wxd.files.winforms/DataGridLinkToolTip.cs#L248-L258), [:956-977](file:///D:/work/wxd.files.winforms/wxd.files.winforms/DataGridLinkToolTip.cs#L956-L977)
- B6.20 固定 Tips 高度钳制 —— maxVisibleHeight=min(450, 屏高×0.7)；行模式 >15 行启用自绘滚动（VScrollBar 宽 18、SmallChange=行高+3、LargeChange=5×(行高+3)、Maximum=范围+LargeChange-1、位于右缘 PaddingV 处）；表模式固定窗用 DataGridView 自带垂直滚动（ScrollBars.Vertical，内容高上限 450，无自绘滚动条）。[DLT:984-986](file:///D:/work/wxd.files.winforms/wxd.files.winforms/DataGridLinkToolTip.cs#L984-L986), [:1061-1062](file:///D:/work/wxd.files.winforms/wxd.files.winforms/DataGridLinkToolTip.cs#L1061-L1062), [:1206-1211](file:///D:/work/wxd.files.winforms/wxd.files.winforms/DataGridLinkToolTip.cs#L1206-L1211), [:1477-1514](file:///D:/work/wxd.files.winforms/wxd.files.winforms/DataGridLinkToolTip.cs#L1477-L1514)
- B6.21 固定 Tips 滚轮 —— 每格 3×(行高+3)px，方向与 Delta 相反，钳制 0..(内容高-可见高)，同步 _vScrollBar.Value 并 Invalidate。[DLT:1527-1544](file:///D:/work/wxd.files.winforms/wxd.files.winforms/DataGridLinkToolTip.cs#L1527-L1544)
- B6.22 固定 Tips 宽度 —— 宽=min(max(行宽/标题宽+28, 160), 520)，需要滚动时再 +18（内容测量宽再 -18）；标题宽含右侧关闭按钮预留 6+20+6。[DLT:1185-1298](file:///D:/work/wxd.files.winforms/wxd.files.winforms/DataGridLinkToolTip.cs#L1185-L1298)
- B6.23 固定 Tips 关闭钮 —— 20×20 位于右上 (宽-6-20, 6)；悬停底色 CellTint(240,220,220)+边框 Signal(220,80,80)+X 线 Signal(200,50,50) pen1.8/pad5，常态 Surface/Border/Muted；点击 Close；Cursor 悬停 Hand 否则 SizeAll。[DLT:1569-1586](file:///D:/work/wxd.files.winforms/wxd.files.winforms/DataGridLinkToolTip.cs#L1569-L1586), [:1645-1691](file:///D:/work/wxd.files.winforms/wxd.files.winforms/DataGridLinkToolTip.cs#L1645-L1691)
- B6.24 固定 Tips 拖动 —— 非关闭钮区域 MouseDown 记录起点，移动超 ±2px 后按增量改 _dropDown.Location，MouseUp 结束。[DLT:1663-1691](file:///D:/work/wxd.files.winforms/wxd.files.winforms/DataGridLinkToolTip.cs#L1663-L1691)
- B6.25 固定 Tips 标题 —— 绘制时 Trimming=EllipsisCharacter，标题最大宽=contentWidth-32 且下限 40；行绘制按 _lineYPositions-_scrollOffset 定位并跳过可见区外行。[DLT:1588-1640](file:///D:/work/wxd.files.winforms/wxd.files.winforms/DataGridLinkToolTip.cs#L1588-L1640)
- B6.26 换肤重绘 —— Theme.Changed：宿主 _dropDown.BackColor=Surface+_panel.Invalidate；遍历未 Dispose 的固定窗调 ApplyTheme（同样刷底色+Invalidate）。[DLT:91-105](file:///D:/work/wxd.files.winforms/wxd.files.winforms/DataGridLinkToolTip.cs#L91-L105), [:1014-1020](file:///D:/work/wxd.files.winforms/wxd.files.winforms/DataGridLinkToolTip.cs#L1014-L1020)
- B6.27 Dispose 链路 —— 取消主题订阅、Dispose 定时器/下拉/面板，并 Close 所有固定 Tips 防孤儿窗口（AutoClose=false 不随宿主关）。[DLT:260-276](file:///D:/work/wxd.files.winforms/wxd.files.winforms/DataGridLinkToolTip.cs#L260-L276)

**WPF 对照（B.6）**：**偏离**。悬停定时 260ms（应 400ms，[TablePane.xaml.cs:136](file:///D:/work/wxd.files.winforms/wxd.files.wpf/Controls/TablePane.xaml.cs#L136)）、原生 ToolTip+StackPanel 纯文本、无表模式内嵌表/无圆角/无边界翻转/无底部三态提示；PinTip 为普通 Window 禁滚动条 SizeToContent，无 min(450,70%) 钳制/无拖动/无自绘滚动条/无换肤重绘。[TablePane.xaml.cs:406-431](file:///D:/work/wxd.files.winforms/wxd.files.wpf/Controls/TablePane.xaml.cs#L406-L431)

### B.7 各对话框规则

- B7.1 跳行对话框外观 —— 标题「跳转到行号」、Icon=Jump、FixedDialog、禁缩放、ShowInTaskbar=false、CenterParent、body 宽 280；标签「有效行号：1–{max}」、输入框预填 initialLine(默认 1) 并 Select+SelectAll。[LND:16-61](file:///D:/work/wxd.files.winforms/wxd.files.winforms/LineNumberJumpDialog.cs#L16-L61)
- B7.2 跳行提交 —— 确定=「跳转」(primary)、取消=「取消」，AcceptButton/CancelButton 绑定，Enter 即提交；long.TryParse(Trim) 且 1≤line≤max → 返回 OK 并 Close；否则同位置标签变 Danger 色文案「请输入 1–{max} 之间的行号」（不改变对话框高度）；取消时 LineNumber 保持 -1。[LND:14](file:///D:/work/wxd.files.winforms/wxd.files.winforms/LineNumberJumpDialog.cs#L14), [:41-53](file:///D:/work/wxd.files.winforms/wxd.files.winforms/LineNumberJumpDialog.cs#L41-L53), [:75-87](file:///D:/work/wxd.files.winforms/wxd.files.winforms/LineNumberJumpDialog.cs#L75-L87)
- B7.3 单元格编辑窗 —— RichTextBox：BorderStyle=None、默认 WordWrap=false、ScrollBars=Both、AcceptsTab=true、字体 Theme.Code、底 Surface；尺寸 800×600 CenterParent 可缩放。[CED:64-152](file:///D:/work/wxd.files.winforms/wxd.files.winforms/CellEditDialog.cs#L64-L152)
- B7.4 分段切换 —— ThemeSegmented「默认格式/自动换行」ActiveIndex=0，点击 i==1 才 WordWrap=true（两态都保持 ScrollBars.Both）。[CED:80-85](file:///D:/work/wxd.files.winforms/wxd.files.winforms/CellEditDialog.cs#L80-L85)
- B7.5 标题格式 —— 有 fileName：「单元格编辑 — {文件名} — 列：{colDisplay}，第 {row+1} 行」；无 fileName：「编辑单元格 — 行 {row+1}  列 {colDisplay}({col})」（两空格）；colDisplay=colName 非空则用之，否则 col<26 用 Excel 字母 A-Z，否则「Col{col}」。[CED:55-62](file:///D:/work/wxd.files.winforms/wxd.files.winforms/CellEditDialog.cs#L55-L62)
- B7.6 保存行为 —— `onSave` 为 `Func<string,bool>`（返回是否真的落盘）。非 closeOnSave：先 `_onSave(CellValue)`，成功才设「已保存 {DateTime.Now:HH:mm:ss}」（绿），失败设「未保存 …」并用 `Theme.P.Danger`，再重排底栏（不关窗）；closeOnSave：先 `_onSave` 再 DialogResult=OK+Close。[CED:99-120](file:///D:/work/wxd.files.winforms/wxd.files.winforms/CellEditDialog.cs#L99-L120)
- B7.7 CRLF 归一 —— 提交值 CellValue=文本.Replace("\r\n","\n")；显示前 NormalizeLineBreaksForDisplay：\r\n→\n、\r→\n、\n→\r\n 三步归一为 CRLF。[CED:18](file:///D:/work/wxd.files.winforms/wxd.files.winforms/CellEditDialog.cs#L18), [:23-31](file:///D:/work/wxd.files.winforms/wxd.files.winforms/CellEditDialog.cs#L23-L31)
- B7.8 只读与标题覆盖 —— readOnly 时保存钮禁用、底栏左侧显示 readOnlyMessage（Danger 色）；customTitle 非空时直接作窗口标题并提前 return（跳过默认标题拼装），closeOnSave 时取消钮文本改「取消」（默认「关闭」）；保存时间标签 140×28 右对齐绿色 Signal(22,163,74) 贴在保存钮左侧。[CED:47-53](file:///D:/work/wxd.files.winforms/wxd.files.winforms/CellEditDialog.cs#L47-L53), [:92-130](file:///D:/work/wxd.files.winforms/wxd.files.winforms/CellEditDialog.cs#L92-L130), [:160-167](file:///D:/work/wxd.files.winforms/wxd.files.winforms/CellEditDialog.cs#L160-L167)
- B7.9 列管理窗外观 —— 980×520、最小 600×300、CenterParent、禁缩放；ListView Details+GridLines+CheckBoxes+FullRowSelect+HideSelection=false+HeaderStyle=Nonclickable；底栏顺序 管理模板/引用模板/关联设置/取消/确定(primary)，AcceptButton=确定。[CMD:174-247](file:///D:/work/wxd.files.winforms/wxd.files.winforms/ColumnManagerDialog.cs#L174-L247)
- B7.10 列管理 5 组列 —— 固定「选择」(50 居中)；「字段名(行{header+1})」宽 140 仅当表头行有效且<冻结行数；「映射名(行{mapping+1})」宽 140 仅当映射行有效且<冻结行数且≠表头行；其余冻结行各一列「行{r+1}」宽 130；最后「关联」(100 居中)；行值取对应行该列 ToString。[CMD:73-126](file:///D:/work/wxd.files.winforms/wxd.files.winforms/ColumnManagerDialog.cs#L73-L126)
- B7.11 关联列文本四态 —— TemplateUid 非空：模板存在「📋{模板名}」、不存在「📋(模板已删除)」；无模板：FieldLinks 中 TargetFile 非空计数>0 →「⚡{N}字段」，否则「📋格式」；配置查找键=相对路径(OrdinalIgnoreCase)+SourceColumnIndex。[CMD:128-150](file:///D:/work/wxd.files.winforms/wxd.files.winforms/ColumnManagerDialog.cs#L128-L150), [:391-425](file:///D:/work/wxd.files.winforms/wxd.files.winforms/ColumnManagerDialog.cs#L391-L425)
- B7.12 锁定列守卫 —— ItemCheck 中锁定列（第 0 行号列）被取消勾选时强制改回 Checked；全选/取消全选时锁定列恒 true 并同步 _checkedStates。[CMD:212-217](file:///D:/work/wxd.files.winforms/wxd.files.winforms/ColumnManagerDialog.cs#L212-L217), [:427-446](file:///D:/work/wxd.files.winforms/wxd.files.winforms/ColumnManagerDialog.cs#L427-L446)
- B7.13 搜索列 —— 占位「搜索列...」，TextChanged 即重建列表（Trim 过滤），命中任一 SubItem 文本(OrdinalIgnoreCase)即保留。[CMD:153-166](file:///D:/work/wxd.files.winforms/wxd.files.winforms/ColumnManagerDialog.cs#L153-L166), [:194-195](file:///D:/work/wxd.files.winforms/wxd.files.winforms/ColumnManagerDialog.cs#L194-L195)
- B7.14 三个前置提示 —— 管理模板：_rootDir 空→「未设置目录路径，无法管理模板」；关联设置：未选列→「请先在列表中选择要设置关联的列（点击行选中）」；引用模板：先未选列→「请先在列表中选择要引用模板的列（点击行选中）」再查 rootDir。均为 Alert Information。[CMD:292-361](file:///D:/work/wxd.files.winforms/wxd.files.winforms/ColumnManagerDialog.cs#L292-L361)
- B7.15 关联设置保存 —— ShowDialog==Yes：GetResult() 非 null 则先 RemoveAll 同(相对路径,列)旧配置再 Add，null 表示删除配置；引用模板 OK 且 IsTemplateSelected：RemoveAll 旧配置后 Add 只含 SourceFile/SourceColumnIndex/TemplateUid 的新 ColumnLinkConfig（不复制字段，运行时实时读模板）。[CMD:308-389](file:///D:/work/wxd.files.winforms/wxd.files.winforms/ColumnManagerDialog.cs#L308-L389)
- B7.16 重复详情窗外观 —— 750×550 最小 500×350、CenterParent、Sizable、ShowInTaskbar=false；摘要「共 {N} 个重复值，{M} 处冗余  |  双击某行可跳转到对应位置」，M=Σ(Count-1)；摘要前景 Signal(180,50,30)、底色 Mix(该色, Surface, 0.88)。[DDF:44-64](file:///D:/work/wxd.files.winforms/wxd.files.winforms/DuplicateDetailForm.cs#L44-L64), [:126-129](file:///D:/work/wxd.files.winforms/wxd.files.winforms/DuplicateDetailForm.cs#L126-L129)
- B7.17 重复详情网格 —— 列 重复值(FillWeight40)/次数(10, 居中)/所在行号(50)，AutoSizeColumnsMode=Fill、CellBorderStyle=SingleHorizontal、FullRowSelect；按 Count 降序；行号取 DisplayLineNumber??(idx+1) 仅前 20 个、", " 连接，超过追加「 ... 还有 {N} 行」。[DDF:77-89](file:///D:/work/wxd.files.winforms/wxd.files.winforms/DuplicateDetailForm.cs#L77-L89), [:139-176](file:///D:/work/wxd.files.winforms/wxd.files.winforms/DuplicateDetailForm.cs#L139-L176)
- B7.18 重复详情筛选 —— 占位「按重复值或行号筛选...」；命中 Value 或 Rows 子串(OrdinalIgnoreCase)；空→全表；无命中→空克隆表。[DDF:70-73](file:///D:/work/wxd.files.winforms/wxd.files.winforms/DuplicateDetailForm.cs#L70-L73), [:178-199](file:///D:/work/wxd.files.winforms/wxd.files.winforms/DuplicateDetailForm.cs#L178-L199)
- B7.19 双击跳行与复制 —— 双击取该行 Value 反查 dup.RowIndices[0]，owner.NavigateToRow 后 Close；复制：表头「重复值\t出现次数\t所在行号」、每行 TSV、行号取前 50 个、超 50 追加「 ... 还有 {N} 行」，随后 Alert「已复制到剪贴板」。[DDF:201-234](file:///D:/work/wxd.files.winforms/wxd.files.winforms/DuplicateDetailForm.cs#L201-L234)
- B7.20 新建项输入框 —— 480×190 FixedDialog/CenterParent/ShowIcon=false/禁缩放；标题 TitleBold 28px、提示行 22px Muted、输入 Font=Theme.List、错误行高 38 AutoEllipsis Signal(200,60,60)；确定(primary)/取消，AcceptButton/CancelButton；_validate 返回非空 → 显示错误+Focus 输入框不关窗，Value=Trim；Shown 时 Focus 并选中「去扩展名后的文件名」长度。[NID:19-121](file:///D:/work/wxd.files.winforms/wxd.files.winforms/NewItemDialog.cs#L19-L121)

**WPF 对照（B.7）**：**偏离/未移植**。WPF 有 JumpByDialog（Ctrl+G，[TablePane.xaml.cs:1088](file:///D:/work/wxd.files.winforms/wxd.files.wpf/Controls/TablePane.xaml.cs#L1088)）且失败文案两条在 1244-1245，但输入校验与「有效行号：1–N」提示待核；CellEditDialog/ColumnManagerDialog/DuplicateDetailForm 未移植（TablePane 无调用）；NewItemDialog 未移植（csproj Exclude 之列）。

---

## C. 表格浏览控件 TableBrowserControl 规则

> 证据缩写：`TBC:` = [TableBrowserControl.cs](file:///D:/work/wxd.files.winforms/wxd.files.winforms/TableBrowserControl.cs)，`CM:` = [ContentFilterMatcher.cs](file:///D:/work/wxd.files.winforms/wxd.files.winforms/ContentFilterMatcher.cs)，`LJ:` = [LineNumberJumpDialog.cs](file:///D:/work/wxd.files.winforms/wxd.files.winforms/LineNumberJumpDialog.cs)。全量读完 TBC 1–6418 行（含末尾 Dispose）。

### C.1 双网格布局与同步
- C1.1 容器结构 —— `SplitContainer`：水平方向、`FixedPanel=Panel1`、`IsSplitterFixed=true`、`SplitterWidth=1`、初始 `SplitterDistance=28`、`Panel1Collapsed=true`（无冻结行时冻结面板默认折叠）。[TBC:812-822,1000]
- C1.2 冻结网格配置 —— `_dataGridHeader`：`ScrollBars=None`、`RowHeadersVisible=true`、`RowHeadersWidth=50`、`ColumnHeadersVisible=true`、`ReadOnly=true`、`AllowUserToResizeColumns=true`、`AllowUserToResizeRows=false`、`TabStop=false`；外层 `headerPanel` 右侧 `Padding=SystemInformation.VerticalScrollBarWidth` 补偿滚动条宽，`_headerPanel` 缓存复用防空 Panel 堆积。[TBC:824-836,991-998,5447-5468]
- C1.3 内容网格配置 —— `_dataGrid`：`RowHeadersWidth=50`、`SelectionMode=CellSelect`、`MultiSelect=false`、`ReadOnly=true`（默认浏览态）、`EditMode=EditOnKeystrokeOrF2`、`AllowUserToAddRows/DeleteRows=false`、`ColumnHeadersHeightSizeMode=DisableResizing`、`RowHeadersWidthSizeMode=DisableResizing`。[TBC:901-905,1380-1390]
- C1.4 横向滚动主→副 —— `_dataGrid.Scroll`：若 `_syncingScroll` 直接返回；先记 `_preferredHorizontalOffset=_dataGrid.HorizontalScrollingOffset`，再置 `_syncingScroll=true` 写入 `_dataGridHeader.HorizontalScrollingOffset`，`finally` 复位。[TBC:907-914]
- C1.5 横向滚动副→主 —— `_dataGridHeader.Scroll`：同样以 `_syncingScroll` 防回环，把 `HorizontalScrollingOffset` 写回主表；此路径不更新 `_preferredHorizontalOffset`。[TBC:918-924]
- C1.6 `_preferredHorizontalOffset` 语义 —— 只由两处写：主表 `Scroll`（用户滚动）与冻结网格 `CurrentCellChanged`（键盘导航）；代表"用户真实滚动意图"。冻结网格无横向滚动条，改列宽时其偏移被布局夹回 0，恢复时必须读这个值而不是读已被夹回的当前偏移。[TBC:110-113,910,896]
- C1.7 列宽双向同步 —— 两侧 `ColumnWidthChanged` 都挂 `SyncColumnWidths`；内部 `_syncingColumnWidth` 防重入，且同步期间同时置 `_syncingScroll=true` 屏蔽 Scroll 互写；全量比对但只写有差异的列（`min(两侧列数)`）；结束后先按 `_preferredHorizontalOffset` 复位 `_dataGrid.HorizontalScrollingOffset`（触发 Scroll 记账并带回复制到冻结网格），再对齐 `_dataGridHeader.HorizontalScrollingOffset`。这就是"拖列宽不跳回最左"的全部机制。[TBC:915,927,1124-1153]
- C1.8 冻结面板折叠列头交还 —— `SetFrozenPanelVisible(visible)`：`Panel1Collapsed=!visible` 且 `_dataGrid.ColumnHeadersVisible=!visible`；即面板折叠时内容网格自己显示列头，展开时全表只有冻结网格一条列头。[TBC:1205-1210]
- C1.9 点冻结区滚回首行 —— 冻结网格 `CellMouseDown`：先 `ClearRowSelection()`；若 `FirstDisplayedScrollingRowIndex>0` 置 0（不直接滚，靠赋值钳制）；`CurrentCellChanged` 中同样把 `FirstDisplayedScrollingRowIndex` 钳回 0。[TBC:845-847,889-897]
- C1.10 冻结面板高度公式 —— 每次重建布局 `_pnlGridContainer.SplitterDistance = _frozenRows * 24 + 28`。[TBC:2346,3109,3674]
- C1.11 双缓冲 —— `BufferedDataGridView` 子类开 `DoubleBuffered`（52 列逐行滚动 91ms→12ms）；背景图开启时 `PaintBackground` 画壁纸切片 + `Veil` 遮罩，单元格底色由 `StyleGrid` 给半透明。[TBC:1254-1272,1292-1302]
- C1.12 冻结区数据源 —— `_headerTable` 只含可见列，行数 `min(_frozenRows, 数据行数)`，逐格从 `_dataTable` 按 `_visibleColumnIndices` 拷贝；冻结网格列 `SortMode=NotSortable`、`DisplayIndex` 顺序重置、`Width=120`。[TBC:2327-2372]

### C.2 行号体系
- C2.1 ResolveRowNumber 回退链 —— `tagRow?.DisplayLineNumber ?? displayRowIndex + 1 + frozenRows`：有映射取物理行号，映射缺失（刷新中间态）退回显示位置推算，绝不画空。[TBC:5087-5088]
- C2.2 两网格取号出口 —— 内容区 `GetDisplayLineNumber` 走 `_rowTags` 映射（frozenRows 参与回退）；冻结区 `GetFrozenDisplayLineNumber` 直接按 `_fileData.Rows[rowIndex]` 取（回退偏移 0）。[TBC:5091-5101]
- C2.3 占位行画「—」 —— `FormatRowNumber(null)` 返回 `"—"`（占位行/无对应源行）。[TBC:5120]
- C2.4 跨行区间 L12–L14 —— `FormatLineRange`：`DisplayLineNumber==null` 返回 `"—"`；`PhysicalEndLine > start` 才返回 `L{start}–L{PhysicalEndLine}`，否则 `L{start}`。状态栏坐标文本用此格式：`行号 {range}  列 {A-Z}({idx})`（idx<26 用字母，否则 `Col{idx}`）。[TBC:5133-5139,4044-4047]
- C2.5 GetRowOf 兜底 —— 冻结区按 `_fileData.Rows[rowIndex]`；内容区按 `RowTagAt`；都失败时构造 `OriginalRowIndex = rowIndex + (dgv==_dataGrid ? _frozenRows : 0)` 的临时 TableRow，口径与 RowHeader 兜底一致。[TBC:5123-5131]
- C2.6 行号列宽公式 —— `width = max(50, TextRenderer.MeasureText(new string('9', maxLine位数), _rowNumberFont).Width + 14)`，同时写入两个网格；`RowHeadersWidthSizeMode=DisableResizing` 防 AutoSize 覆盖。[TBC:5211-5219,1389]
- C2.7 最大行号公式 —— `MaxDisplayLineNumber() = max(_fileData.Rows.Count + _frozenRows, 所有行 PhysicalEndLine)`（一条记录可占多行）。[TBC:5199-5205]
- C2.8 跳转对话框 —— 标题「跳转到行号」、提示「有效行号：1–{max}」、`AcceptButton`=跳转按钮（Enter 提交）、初始值 1 并全选；非法输入把提示文本变 Danger：「请输入 1–{max} 之间的行号」。[LJ:16-61,75-87]
- C2.9 两种跳转失败文案 —— `NavigateToPhysicalLine`：先在显示行按 `DisplayLineNumber` 查；再认冻结区（1≤line≤frozenRows 且行存在）；都失败且 `_fileData` 存在该行号 → 红色「行号 {N} 被当前过滤条件隐藏，清空高级过滤后再跳转」；否则「没有行号为 {N} 的行（当前最大行号 {max}）」。颜色 `Theme.Signal(Color.FromArgb(200,30,30))` 写在 `_lblInfo`。[TBC:2660-2683]
- C2.10 RevealRow —— 清选中 → `Rows[i].Selected=true` → `FirstDisplayedScrollingRowIndex=max(0, i-5)` → `CurrentCell=Cells[min(1, cols-1)]`（CurrentCell 必须跟走，否则被原当前格抢回选中）。[TBC:5188-5196]
- C2.11 行号绘制 —— `RowPostPaint`/`OnFrozenRowPostPaint` 用缓存的 `_rowNumberBrush`（Muted 色）与 `_rowNumberFormat`（水平垂直居中）画在 `RowHeadersWidth` 矩形内；每帧不 new GDI 对象。[TBC:5103-5117,5234-5240]

### C.3 过滤
- C3.1 内容过滤词法 —— 先 `Replace("||"," | ").Replace("&&"," & ")`；含 `|` → 按 `|` Split（去空去首尾空格）任一词命中即保留；否则含 `&` → 全词命中才保留；否则整串包含匹配。全部 `OrdinalIgnoreCase` 的 `IndexOf`；空过滤=全部命中。单 `|`/`&` 字符会被当成分隔符。[CM:25-43,46-67]
- C3.2 内容搜索语义 —— 只记录匹配单元格（原始行索引→原始列索引集合），不过滤行；扫描全部行**包括冻结行**，只扫可见列。[TBC:3291-3315]
- C3.3 内容框/高级框交互 —— Enter → `TriggerFilter()` 且 `SuppressKeyPress`；Esc → 清空文本再 `TriggerFilter()`；「高亮匹配」「高级过滤」两按钮同入口。[TBC:622-626,646-650]
- C3.4 高级过滤编译 —— 去外层括号（仅当 `IsBalanced`）；在括号深度 0 层找**第一个** or（词边界=前后非字母数字）→ 先 or；否则找第一个 and（记录首位置后 `i+=3` 继续扫，取最左）。左结合递归。[TBC:3383-3432]
- C3.5 运算符识别优先级 —— `" like "`（必须带空格）优先；否则按序找 `>=`、`<=`、`!=`、`<>`、`>`、`<`、`=`；单字符 `>/</!` 后紧跟 `=` 时跳过该处（`FindOperator`）。[TBC:3434-3459,5300-5311]
- C3.6 引号值与列名 —— 值两侧成对的 `'` 或 `"` 剥掉；列名只有**以字母开头**才认定为指定列，否则视为"无列名+操作符=全列搜索"；`@line`（不区分大小写、op≠like）标记 `IsLineFilter` 虚拟列。[TBC:3467-3488]
- C3.7 括号平衡校验 —— `IsBalanced`：扫描中深度出现负值即 false，最终深度必须为 0（仅用于去外层括号判断）。[TBC:5268-5273]
- C3.8 数值优先比较 —— `CompareValue`：op≠like 且 cellValue 与 filterValue 都能 `double.TryParse` → 数值比较；`=` 用 `Math.Abs(a-b) < 0.000001`，`!=`/`<>` 取反；否则 `=`/`!=` 用 `OrdinalIgnoreCase` 相等、`>`/`>=`/`<`/`<=` 用 `OrdinalIgnoreCase` 字符串比较；默认分支=包含。[TBC:5313-5351]
- C3.9 like 通配 —— 值含 `*` 或 `%` → `Regex.Escape` 后把 `\*`→`.*`、`\%`→`.*`，整体 `^…$` + `IgnoreCase` 匹配；无通配 → `IndexOf` 包含（忽略大小写）。[TBC:5322-5328]
- C3.10 列名解析回退链 —— `ResolveColumnIndex`：①`DataTable.ColumnName`；②表头行各格值；③扫 `min(_frozenRows, 行数)` 行（跳过表头行本身）。全 `OrdinalIgnoreCase`。结果缓存在 `cond.ColumnIndex`。[TBC:5275-5298,3537-3543]
- C3.11 未知列名报错口径 —— `TriggerFilter` 先 `FindUnknownFilterColumns`（AST 遍历，`@line` 与全列搜索跳过），非空则 `_lblInfo` 红字「高级过滤里的列名不存在：{顿号连接}（可用偏左的"列管理"查看实际列名）」并**保留当前视图**，不执行过滤。[TBC:2806-2820,2823-2846]
- C3.12 保留所有行 —— `_chkFilterKeepAll`（文案「保留所有行」，默认 false）`CheckedChanged→TriggerFilter`；true 时高级过滤不裁行只记录匹配格，且**零命中时回退显示全部内容行**；只影响高级过滤不影响内容搜索。[TBC:1048-1059,2888-2892,3005-3030,3351-3355]
- C3.13 @line 求值 —— `IsLineFilter`：取 `row.DisplayLineNumber`，null（占位行）不参与匹配；比较走 `CompareValue(line.ToString(), …)`，口径与行号区一致；`@line` 不产生单元格高亮。[TBC:3512-3517,3587-3588]
- C3.14 匹配格收集 —— `CollectCondMatchCols`：无操作符/无列名 → 所有可见列中 `IndexOf` 命中的列；有列名+操作符 → **必须该格真的匹配条件**才加入（防整列高亮）；`@line` 直接跳过。行命中与格命中各自独立计算。[TBC:3563-3633]
- C3.15 后台过滤版本闸 —— `TriggerFilter` 里 `myVersion=Interlocked.Increment(_filterVersion)`；`RunFilterAsync`：`version <= _pendingFilterVersion` 直接弃；UI 线程快照（两个过滤文本/keepAll/frozenRows/可见列/表引用/表头行/排序列源索引/排序方向）→ `Task.Run` 后台算 → 回 UI 时 `version != _filterVersion` 丢弃结果；`finally` 仅在 `_pendingFilterVersion==version` 时清零。[TBC:2818-2819,2848-2886]
- C3.16 后台分批取消 —— 内容搜索与高级过滤每 500 行、`BuildFilteredTableBackground` 每 2000 行查一次版本，过期直接返回半成品。[TBC:2962,3001,3049]
- C3.17 过滤结果绑定 —— `ApplyFilterResultToUI`：先强制退出行编辑（commit=true，`_enteringEditMode` 包裹）；清空全部匹配集；冻结行场景重建 `_headerTable` 再绑两网格；`_dataGrid.DataSource=result.FilteredTable`（全 string 列）；`BuildRowTagMap(result.VisibleRowIndices)`；`_lblCellPos.Text=「显示 {列数} 列, {行数} 行」`；无匹配时红字「高级过滤 "{原文}" 未匹配到任何行」（覆盖重复警告）；末了 `ApplyFrozenColumns()` + `RebuildSelectedRowIndices()` + `ScrollFirstContentMatchToCenter`。[TBC:3067-3220]
- C3.18 自动滚到首个命中 —— 仅内容搜索有命中时执行；**若任一命中行在冻结区则整个跳过**；否则找第一个出现在 `VisibleRowIndices` 里的命中行，`BeginInvoke`（延迟到重绑布局落定）时校验 `_filterVersion` 未变才 `CenterGridRow`；`first = max(0, rowIndex - visibleRows/2)`，visibleRows 取 `DisplayedRowCount(false)`，失败兜底 `max(1, ClientHeight/rowHeight)` 或 20。[TBC:3226-3277]
- C3.19 命中染色 —— `BoldCellStyleFont`：基准 Font 引用变化才重建 Bold 字体（缓存防 GDI 泄漏）；命中格 `Font=粗体`、`ForeColor=SelectionForeColor=Theme.Signal(Color.Red)`；冻结区走 `OnHeaderCellFormatting` 用 `_headerFilterMatchCells`（显示行索引→显示列集合），内容区走 `OnCellFormatting` 用 `_filterMatchCells`。[TBC:4551-4581,4663-4672]
- C3.20 加载遮罩 —— 文案「正在加载数据，请稍候...」+ 进度条（400×24，垂直居中+20）；阶段文案「正在准备数据...」→「正在加载行数据... {added}/{total}」→「正在渲染表格（可能需要数秒，请稍候）...」→「完成」；进度 5%→80% 数据、85% 渲染、100% 完成；关闭遮罩后 `Invalidate(covered,true)+Update` 防冻结区残留白底。[TBC:2038-2098,2135-2174,2177-2196]

### C.4 排序
- C4.1 三态切换 —— 列头左键：同列则 Asc↔Desc 翻转，异列则切到该列+Ascending；右键列头走冻结菜单不触发排序；`SortMode=Programmatic`（冻结网格列 `NotSortable`）。[TBC:3917-3934,2121,2370]
- C4.2 排序只作用于视图 —— 不重排 `_dataTable`、不重建 `_fileData`，只生成 `visibleRowIndices` 顺序；先过滤后排序；冻结行不参与排序。[TBC:3930-3932,2387-2388]
- C4.3 排序键 —— `SortEntry`：`double.TryParse(Float|AllowThousands, CurrentCulture)` 预解析一次；双数值比数值，否则 `OrdinalIgnoreCase` 字符串比较；同键按输入顺序稳定；Desc 只翻转非平局项。[TBC:3959-4011]
- C4.4 行操作与排序交互 —— 插入/复制前弹确认「当前处于排序状态，插入行前需要先取消排序。是否继续？」（标题「提示」，Warning），Yes 则 `_sortColumnIndex=-1,_sortOrder=None`；删除前**静默**取消排序（不弹窗）。[TBC:6072-6081,6153-6162,6243-6248]
- C4.5 排序态下编辑 —— 点击列头排序前若在行编辑，先 `ExitRowEditMode(commit:true)`。[TBC:3922-3924]
- C4.6 排序指示 —— `HeaderCell.SortGlyphDirection`：当前排序列显示当前方向，其余 None。[TBC:4013-4017]

### C.5 行标记
- C5.1 记账口径 —— `_markedLineNumbers` 只存**源文件物理行号**（`DisplayLineNumber`）；`GetMarkableLineNumber(displayRow)=RowTagAt(displayRow)?.DisplayLineNumber`，占位行返回 null 不参与标记。[TBC:197-200,4090-4094]
- C5.2 普通点击整行替换 —— `ReplaceRowSelection`：行号 null 直接返回；已标记且只标记了这一行 → 仅刷状态栏；否则清空全部、加入该行号、`_selectedRows={displayRow}`、旧行+新行各 `InvalidateRow`（且多刷下一行擦边框残留）、刷状态栏。[TBC:4051-4068]
- C5.3 Ctrl 追加/取消 —— `ToggleRowSelection`：`_selectedRows` 已含 → 从两个集合同时移除；否则同时加入；刷该行+状态栏。[TBC:4070-4087]
- C5.4 点击行为分派 —— 内容区任意单元格点击：Ctrl→Toggle 否则 Replace；冻结行区点击：`_markedLineNumbers.Count>0` 才 `ClearRowSelection()`；行号区（RowHeader）左键点击同 Ctrl/Toggle 规则，但**仅内容网格**（`ReferenceEquals(sender,_dataGrid)`），冻结区行号不支持标记。[TBC:4025-4048,4133-4141]
- C5.5 重绑后重建 —— `RebuildSelectedRowIndices` 清 `_selectedRows` 后按 `_rowTags` 重扫匹配行号；被过滤隐藏的标记保留在 `_markedLineNumbers`，过滤去掉后自动回视图。[TBC:4098-4113]
- C5.6 绘制优先级链 —— `OnCellFormatting` 顺序：①标记行铺 `Theme.P.Selection` 底（SelectionBackColor=`Mix(Selection,Text,0.08f)`）；②行编辑行：改过的格 `CellTint(255,180,180)`/选中 `255,140,140`，未改的格 `CellTint(255,253,210)`/选中 `255,250,180`；③未保存行：整行 `CellTint(255,253,210)`/选中 `255,250,180`，其中改过的格转 `255,180,180`；④关联色 Missing `CellTint(255,180,180)`/选中 `255,150,150`，Ok 显式还原默认底（后写覆盖前写，语义色优先于标记底）。[TBC:4583-4661]
- C5.7 3px 左强调条 —— `RowPostPaint` 中若该行被标记且 `Theme.P.LeftAccent`：`FillRectangle(RowBounds.Left, RowBounds.Top, 3, RowBounds.Height)`，颜色 `Theme.P.Accent`。[TBC:5103-5111]
- C5.8 三处清除入口 —— ①行号区右键「清除标记（N 行）」；②单元格右键同文案；③`OnDataLoadedAsync`/`SetDataTable` 换绑时、每次插/删/复制行后、新增行 Esc 删除后都显式 `ClearRowSelection()`（行数变化后行号口径失效）。[TBC:5178-5183,4923-4929,1551-1552,5556-5557,6029-6035,6109,6186,6265]
- C5.9 状态栏摘要 —— `已标记 {N} 行（源文件 L{min}–L{max}）`；空集清空文本。[TBC:5222-5232]
- C5.10 恢复滚动与当前格 —— `RestoreScrollAndCurrentCell(scrollRow, currentRow, currentCol)`：越界则跳过；用于行操作/保存刷新后的复位。[TBC:4124-4131]

### C.6 编辑与保存全链
- C6.1 进入编辑拦截 —— `OnCellBeginEdit`：`_isEmbeddedMode`→Cancel；`_isEditLocked`→Cancel；非行编辑态且非 `_enteringEditMode` 触发的编辑 → Cancel 后转 `EnterRowEditMode(row,col)`；行编辑态点击**非当前编辑行**→Cancel。[TBC:4272-4294]
- C6.2 双击进入编辑 —— `OnCellDoubleClick`：仅内容网格（冻结网格走 `OnFrozenCellDoubleClick`→弹窗编辑），`!_isEmbeddedMode && !_isEditLocked` 才 `EnterRowEditMode(e.RowIndex, e.ColumnIndex)`。[TBC:4254-4270]
- C6.3 EnterRowEditMode —— 守卫 embedded/locked/越界；同编辑行直接返回；编辑另一行先 commit 退出；`_enteringEditMode=true` 期间：快照整行所有格值到 `_editingRowOriginalValues`、记 `_editingRowIndex`、清理 `_editingRowOrigIndex` 对应的修改记录、解析 `_editingRowOrigIndex`（`RowTag.OriginalRowIndex` 或 `displayRow+frozenRows`）、`ReadOnly=false`、`EditMode=EditProgrammatically`（阻断方向键导航）、刷行、`CurrentCell=目标列或第0列` + `BeginEdit(true)`。[TBC:5740-5795]
- C6.4 冻结区编辑换算 —— `_editingFromFrozen=true` 时 `GetOriginalIndices` 返回 `(displayRowIndex, _visibleColumnIndices[displayColumnIndex])`，行号直接用显示行索引（冻结行即原始行）。[TBC:4404-4415]
- C6.5 EndEdit 自动跳列 —— 行编辑态且非最后一列且非 `_enteringEditMode`：`BeginInvoke` 延迟执行（避免 EndEdit 栈内重入）；延迟回调里校验编辑行未变；若 `CurrentCell` 已被用户鼠标移到别处**不再强制跳转**（同行的仅 `BeginEdit(true)`）；CurrentCell 恰在预期位置则直接 `BeginEdit(true)`；否则置 `_enteringEditMode` 手动设 `CurrentCell=下一列` 再 `BeginEdit(true)`。[TBC:4296-4347]
- C6.6 变更记账 —— `OnCellValueChangedInEdit`：仅编辑行；与快照不同 → `_modifiedCellsInEdit[(origRow,origCol)]` 加入，改回原值则移除（空行组删除）；`InvalidateCell`。键用原始行列，网格重建后仍有效。[TBC:4363-4402]
- C6.7 行编辑态快捷键 —— Esc → `CancelRowEditMode`；Enter（无 Ctrl）→ 先 `EndEdit()` 再 `ExitRowEditMode(commit:true)`；Ctrl+D 与 Delete（无 Ctrl）被 `Handled=true` 吞掉；均 `SuppressKeyPress`。[TBC:938-961]
- C6.8 ExitRowEditMode(commit=true) —— 先清状态字段（编辑行/快照/`_editingRowOrigIndex`/`wasNewRow`）再恢复 `ReadOnly=true`+`EditMode=EditOnKeystrokeOrF2`；`_modifiedCellsInEdit` 暂不清（保存成功才清，失败保留红标记）；逐列与快照 diff，有变化写回 `_dataTable`（列经 `_visibleColumnIndices` 换算）；`hasChanges||wasNewRow` 时：行数未变先 `TryPatchFileDataRow` 否则 `BuildFileData(inheritFrom:_fileData)`、有列关联则重建 lookup、`SaveCurrentFile()`、成功清 `_unsavedRowIndices`+移除该行修改记录、失败置 `_hasUnsavedChanges`+`_unsavedRowIndices.Add(origIndex)`；显示刷新先试 `TryRefreshRowInPlace` 否则 `RefreshGridLayout()+RestoreScrollAndCurrentCell`；保存失败后补 `ShowDirtyIndicator()`；无任何变化只 `InvalidateRow`。[TBC:5799-5920]
- C6.9 ExitRowEditMode(commit=false)/Esc 回滚 —— `CancelRowEditMode`：`CancelEdit()` 后若 `wasNewRow` 且 origIndex 合法 → `RemoveAt`、`BuildFileData(inheritFrom:null)`、重建 lookup、`ClearRowSelection`、`RefreshGridLayout()+RestoreScrollAndCurrentCell`；否则把快照逐格写回网格行并 `InvalidateRow`（否则取消的值会残留在网格并在之后任意保存时写盘）。[TBC:5985-6049]
- C6.10 上方/下方插入 —— 菜单项「在上方插入行」传 `InsertRowAt(origRowIndex-1)`、「在下方插入行」传 `InsertRowAt(origRowIndex)`；embedded → Alert「当前状态不支持插入行」(Information)；排序 → 确认取消；插入规则：`0≤idx<Rows.Count-1` → `InsertAt(idx+1)`，`idx<0` → `InsertAt(0)`，否则 `Add`；新行全空字符串；重建 `_fileData(inheritFrom:null)`+lookup+清标记+`RefreshGridLayout`+恢复滚动；`_isNewRowForEdit=true`、`_editingRowOrigIndex=newOrigIndex`、`EnterRowEditMode(displayRow)`；**不即时落盘**（退出编辑时统一保存）。[TBC:6062-6139]
- C6.11 复制当前行（Ctrl+D） —— embedded → Alert「当前状态不支持复制行」；排序 → 确认取消（文案同插入但说"复制行"）；拷贝整行到 `InsertAt(orig+1)`；重建+清标记+刷新+恢复；`_isNewRowForEdit=false`（**复制行 Esc 不删**）；`_editingRowOrigIndex=orig+1` 后 `EnterRowEditMode`。[TBC:964-969,6141-6208]
- C6.12 删除当前行（Delete） —— embedded → Alert「当前状态不支持删除行」；正编辑该行 → Alert「请先完成或取消当前行的编辑再删除。」；冻结行 → Alert「冻结行不允许删除。请先调整冻结行设置。」；确认框「确认删除第 {orig+1} 行？此操作不可撤销。」（标题「确认删除」，Yes 才继续）；静默取消排序；删除后重建+清标记+刷新+恢复；**立即 `SaveCurrentFile()`**。[TBC:970-975,6210-6278]
- C6.13 CSV 回写 —— 全量遍历 `_dataTable`；值含分隔符/`"`/`\n`/`\r` 才包双引号并把 `"` 双写 `""`；行用分隔符 join + `AppendLine`；`Encoding.UTF8.GetBytes`（无 BOM）；`FileStream(FileMode.Create, FileAccess.Write, FileShare.ReadWrite)`。[TBC:4435-4455]
- C6.14 Excel 回写 —— 备份名 `{filePath}.{yyyyMMddHHmmssfff}.bak`；`File.Copy(overwrite:true)` → `File.Delete(原文件)` → `MiniExcel.SaveAs(path, _dataTable, printHeader:false)` → 成功删备份；失败：删新文件、`File.Move(backup, 原文件)` 还原（还原失败保留备份）。[TBC:4485-4504]
- C6.15 保存失败文案与重试 —— 写盘异常统一走 `FileDataCache.DescribeWriteFailure(ex, filePath, extra)`：按 Win32 码分类（32/33 占用、5 权限、112 磁盘满、2/3/21/22/53/67/1200/161 路径不可用、其他 IOException 归占用），输出「无法保存 {文件名}／原因：…／详情：{ex.Message}／位置：{完整路径}」再加调用方补充行——CSV「请关闭占用该文件的程序后重试，或另存到其他位置（修改仍在内存中，会自动重试）。」，Excel 先「备份文件已保留在：{backupPath}」（仅备份仍存在时）再「请关闭占用该文件的程序后重试（修改仍在内存中，会自动重试）。」；均弹「保存失败」Warning 后 `MarkDirtyAndStartSaveTimer()`。[TBC:4457-4474,4521-4537]
- C6.16 3s 防抖重试 —— `SaveDebounceMs=3000`；`MarkDirtyAndStartSaveTimer`：置 `_hasUnsavedChanges`、Stop+Start 定时器、`ShowDirtyIndicator`；Tick → Stop + `TryFlushToDisk()`；`TryFlushToDisk`：`_cache.SaveFile(path,_dataTable,_delimiter)` 成功 → 清脏、清 `_unsavedRowIndices`、`HideDirtyIndicator`、`RefreshGridLayout+Restore`、`_cache.NotifyFileSaved`；失败 → 定时器重排。[TBC:96,575-581,6293-6326]
- C6.17 未保存视觉 —— 按 `RowTag.OriginalRowIndex ∈ _unsavedRowIndices` 匹配：整行 `CellTint(255,253,210)`/选中 `255,250,180`，改过的格转 `255,180,180`/选中 `255,140,140`；未保存行跳过关联色检查。[TBC:4617-4638]
- C6.18 状态栏脏提示 —— 「⚠ 文件被占用，{N} 行修改未保存（等待重试...）」，`Theme.Signal(200,130,30)`；成功保存 `HideDirtyIndicator` 清空并复原色。[TBC:6344-6360]
- C6.19 关页签前强制落盘 —— `ForceFlushBeforeClose()`：停定时器；无脏直接 true；`TryFlushToDisk()` 后仍脏 → `ShowConfirm`「文件被占用无法保存，{N} 行修改仅保留在内存中。\n关闭后修改将丢失，是否继续？」（标题「保存失败」，Warning），Yes 才返回 true。[TBC:6329-6342]
- C6.20 只读拦截 —— `_isEmbeddedMode`（`SetDataTable` 自动置位）拦截：键盘 Ctrl+D/Delete 整体 return、`OnCellBeginEdit` Cancel、`EnterRowEditMode` return、插/删/复各行操作弹「当前状态不支持…」。[TBC:5551,932,4275,5742-5743,6066-6070,6144-6148,6213-6217]
- C6.21 锁定切换 —— `_isEditLocked` 构造时按 `fileType==Excel` 默认 true；`_lblLock` 点击：已解锁 → 行编辑先 commit 退出，直接锁上；已锁定 → ShowConfirm「Excel文件如果包含公式、宏定义等，编辑后保存可能导致这些内容丢失。\n确认要解锁编辑吗？」（标题「解锁编辑确认」），Yes 解锁；显示文案「已锁定」(Muted)/「可编辑」(Theme.P.Mark 橙)。[TBC:224,5040-5079]
- C6.22 只读三种文案 —— 弹窗编辑：embedded → readOnly「当前状态不支持修改」；Excel(.xlsx) 锁定 → 「当前模式不允许编辑（文件已锁定）」；非 .xlsx 的 Excel（.xls）→ 「不支持此文件类型的修改」（同样开只读弹窗）。CSV embedded 同第一种。[TBC:4163-4251]
- C6.23 弹窗编辑保存链 —— `CellEditDialog.onSave`：先写 `_dataTable[origRow][origCol]` 与 `_fileData` 同步 → `SaveCsvFile()/SaveExcelFile()` → 只更新网格中该显示格（`_visibleColumnIndices.IndexOf` + `FindDisplayRowByOrigIndex`），不重建网格。[TBC:4174-4242]
- C6.24 保存成功收尾 —— `CheckUniqueColumnDuplicates()`（不弹窗）→ `_cache.InvalidateFile(path)` → `_cache.NotifyFileSaved(path)`（触发同缓存页签关联色重算）。[TBC:4477-4482,4540-4545]
- C6.25 单行补丁路径 —— `TryPatchFileDataRow`：变更集空/越界/`_fileData` 与 `_dataTable` 行数不一致 → false；原地写 `Cells[origCol]`，不足补空串。`TryRefreshRowInPlace`：有排序/内容过滤/高级过滤/目标是冻结行 → false；绑定表≠`_dataTable` 时先全量校验目标格再统一写入显示表+`InvalidateRow`；无冻结行直绑时仅 `InvalidateRow(origRow)`。[TBC:5927-5983]

### C.7 表头行 / 映射行 / 唯一列
- C7.1 语义定义 —— 冻结行=前 N 行固定显示；表头行=列标题来源（未设置=-1）；映射行=列头 Tooltip/标题的第二名称来源；唯一列=查重列（未设置=-1）。[TBC:57-62]
- C7.2 三个下拉 —— 冻结行 0–10（无 FrozenDir 时用 `CsvSettings.DefaultValue` 兜底）；表头行「未设置」+第 1–10 行；映射行「未设置」+第 1–min(冻结行,10) 行；每次变更写对应 `SetCsv*/SetExcel*ByDirectory` + `CsvSettings.Save()` + `RefreshGridLayout()`；唯一列变更写 `SetFileUniqueColumn` + Save + `CheckUniqueColumnDuplicates(showMessageBox:true)`。[TBC:424-537]
- C7.3 Excel 列名兜底 —— 表头行未设置或取值为 null 时列头用 `GetExcelColumnName(i)`（0→A、25→Z、26→AA）。[TBC:2357-2369,5354-5360]
- C7.4 列名解析优先级 —— 构造：传入值 > CSV/Excel 目录配置；唯一列：传入值 > 文件级 `GetFileUniqueColumn` > 目录级 > 默认 0；映射行：传入值 > 目录配置。[TBC:230-264]
- C7.5 唯一列下拉项 —— 「未设置」+ 每列 `{表头行值或Col{i}} (Col{i})`；默认选中第一数据列（SelectedIndex=1）。[TBC:2286-2305]
- C7.6 唯一列查重流程 —— 清旧警告 → 索引非法或行数≤frozenRows → `RestoreInfoStyle` 直接返回 → 按 `.ToString().Trim()` 分组、跳过空值、Count>1、按 Count 降序 → 存 `_duplicateDetails`；`showMessageBox` 才弹「唯一列重复警告」：列 "{显示名}" 存在重复值：\n共 {N} 个重复值，{M} 处冗余\n（最多 3 组、每组最多 5 行，行号用 `DisplayLineNumber??idx+1`，超限补「... 还有 {c-5} 行」/「... 还有 {N-3} 个重复值组未显示」）\n点击状态栏可查看完整详情。[TBC:2513-2599]
- C7.7 状态栏重复提示 —— 「⚠ 唯一列"{名}"有{N}个重复值({M}处冗余)」+（>3 组时补「…点击查看详情」）；`_lblInfo` 红 `200,30,30` + Hand 光标 + 状态栏底 `CellTint(255,235,235)`；点击 → `DuplicateDetailForm(_duplicateDetails, _fileData, this)`；无重复恢复默认样式。[TBC:2602-2640]
- C7.8 映射行对 Tooltip 的影响 —— 列头悬停：映射名非空 → 「{映射名} ({表头名}) - 第{映射行+1}行」；冻结区/无关联单元格标题：映射+表头都有 → 「{映射名}({表头名})」，只有映射 → 映射名，都没有 → Excel 列名；格式统一「{列名}  --  第{line}行」。[TBC:1643-1652,1682-1746]

### C.8 列管理
- C8.1 显隐持久化键 —— `CsvSettings.SetColumnVisibility(FrozenDir, GetCurrentRelativePath(), _columnCheckStates)`（目录+相对路径），列管理对话框确认时写；加载时 `GetColumnVisibility` 恢复，长度不符则全 true，恢复后强制 `[0]=true`。[TBC:1560,2733,1558-1570]
- C8.2 第 0 列守卫 —— `GetVisibleColumnIndices` 无条件先加 0，再收 `_columnCheckStates[i]` 为 true 的列；行号不是数据列（画在 RowHeader）。[TBC:2686-2698]
- C8.3 隐藏列换算公式 —— display→original：`_visibleColumnIndices[displayColIndex]`（越界回退自身）；original→display：`_visibleColumnIndices.IndexOf(origCol)`（-1=被隐藏）；`GetOriginalIndices` 在冻结编辑/过滤视图两条路径上都走同一换算。[TBC:4959-4964,4404-4432,4191-4193]
- C8.4 按钮文案与红色警示 —— `列管理({checkedData}/{dataColumns})`，口径均**不含第 0 列**（`length-1`）；`checkedData<dataColumns` 时按钮 `Danger=true`（有隐藏列转红）；文本变化时按新文本重新量宽；版本对比场景用外部注入的 `_externalTotalColumns/_externalVisibleColumns`。[TBC:2769-2802]
- C8.5 冻结列上限与持久化 —— `SetFrozenColumnCount`：`Clamp(0, max(0, Columns.Count-1))`（最多倒数第二列）；相同直接返回；非 embedded/非禁用/有 FrozenDir 时 `SetFileFrozenColumnCount(FrozenDir, relPath, count)`；然后 `ApplyFrozenColumns()`。[TBC:1194-1203]
- C8.6 先解冻再冻结 —— `ApplyFrozenColumnsToGrid`：按 `DisplayIndex` 排序比对，无变化直接 return；先**从右往左**解冻 count 之外的列，再按显示顺序冻结最左侧 count 列（防冻结区中间出现空洞）；`ApplyFrozenColumns` 把隐藏列导致的越界数回写字段，再用 `_preferredHorizontalOffset` 复位两侧滚动。[TBC:1213-1252]
- C8.7 冻结菜单项 —— 「冻结到此列（前 {display+1} 列）」（`desired < Columns.Count` 才出现，`Checked = _frozenColumnCount==desired`）+「取消冻结列」（`Enabled = _frozenColumnCount>0`）；`_columnManagementDisabled || Columns.Count<=1` 时整个菜单不出现。[TBC:1169-1192]
- C8.8 列管理禁用模式 —— `DisableColumnManagement()`：置标志位拦截 Click（**不设 `Enabled=false`** 以免灰掉红色警示），禁用 `_flowTop` 内所有 ComboBox；冻结菜单与列管理对话框同受标志位拦截。[TBC:2702,5719-5733,1160,1172]

### C.9 列关联
- C9.1 快速计划 —— `RebuildColumnLinkPlans`：一次算好 `_linkRelPath` + `ColumnLinkChecker.BuildPlan`，CellFormatting 逐格只剩 bool 数组判断；在配置变化/加载/保存后重建。[TBC:4951-4956]
- C9.2 后台构建 —— `FireAndForgetBuildLinkLookups`：`Task.Run(_cache.BuildLinkLookupsAsync)`，完成后 `BeginInvoke` 双双 `Invalidate`；异常只 `Debug.WriteLine`。触发点：加载、重载、列管理确认、保存后、`OnCacheFileSaved`。[TBC:4966-4989,1576-1577,2729-2732,5860-5861]
- C9.3 染色规则 —— Missing → `Theme.CellTint(255,180,180)`/选中 `255,150,150`；Ok → **显式还原** `DefaultCellStyle.BackColor/SelectionBackColor`；高亮行 → `CellTint(255,255,200)`/选中 `255,240,150`；关联色在未保存行上被跳过（未保存优先）。[TBC:4640-4659]
- C9.4 三种 Tooltip —— 列头（rowIndex=-1）：映射名拼接「{映射} ({表头}) - 第{N}行」；冻结行单元格：不走关联，标题「{列名}  --  第{line}行」+ 原值一行；内容单元格：无关联配置同样式；空值直接不弹。[TBC:1629-1746]
- C9.5 关联标题拼接 —— 「关联: {备注名 (文件名)}[{目标列名|列{idx}}], …\n来自: {列名} — 第{line}行」；字段 lookup 前缀键 `{rel}|{origCol}->field{FieldIndex}->{TargetFile}:{TargetColumnIndex}`；命中显示「{值}({显示名})」、lookup 有但值缺失显示「{值}(未找到)」并置警告行；警告行排最前；表头不足补「列{序号}」。[TBC:1799-1893,1844-1868]
- C9.6 格式模式 —— 无任何 FieldLink 带 TargetFile 时走 `BuildFormatOnlyToolTipContent`：`ExtractRows` 展开，缺列补「-」，标题无「关联:」前缀。[TBC:1756-1760,1896-1967]
- C9.7 IsLinkValueValid —— 决定「查看关联表/编辑关联表」Enabled；无 link 配置 → 两者都禁用；「编辑关联表」Enabled 与「查看关联表」同值。[TBC:4779-4784,4824-4827]
- C9.8 查看关联表 —— 取 `FieldLinks.FirstOrDefault(TargetFile 非空)`；目标 `Path.Combine(FrozenDir, targetFile)` 不存在 → Alert「关联文件不存在: {targetFile}」(Error)；显示名用备注名「{remark} ({filename})」；新窗 `TableBrowserOptions`：RootDir/FrozenRows/HeaderRowIndex/MappingRowIndex 全透传、`Cache=_cache` 共享；`LinkOpenOptions{HighlightColumnIndex=TargetColumnIndex, HighlightValue=cellValue, HighlightColumnName, LinkConfig, IsLinkedFromCell=true}`；`CsvReaderStandaloneForm.Show(this)`。[TBC:4779-4818]
- C9.9 编辑关联表 —— 同目标校验后触发 `EditLinkTableRequested(TargetFilePath, DisplayName=Path.GetFileName)`，由父窗体开新页签。[TBC:4822-4845]
- C9.10 FileSaved 订阅 —— `OnCacheFileSaved`：own 保存或（本文件关联配置的 `LinkSourceMatcher` 命中且任一 FieldLink 的 TargetFile 文件名 == savedPath 文件名）→ 重建 lookup + 双双 Invalidate；跨线程 BeginInvoke；构造订阅、Dispose 退订。[TBC:219,4995-5028,6400]
- C9.11 SetHighlight 回填 —— `RebuildHighlightRows`：从 frozenRows 起比对 `_highlightValues`（OrdinalIgnoreCase），有命中则把高级过滤框填成 `{列}='{v}'`（多值 `or` 串联），`_highlightsReady=true`。[TBC:338-350,5243-5266]

### C.10 右键菜单
- C10.1 内容区单元格菜单顺序 —— 复制 → 编辑 → 编辑行/退出行编辑（按 `_editingRowIndex` 切文案）→ 弹窗编辑 → ─ → 查看关联表 → 编辑关联表 → ─ → 固定Tips → ─ → 在上方插入行 → 在下方插入行 → 复制当前行 → 删除当前行 →（有标记时）清除标记（N 行）→ ─ → 冻结到此列/取消冻结列。[TBC:4722-4936]
- C10.2 禁用条件 —— 编辑/编辑行：`_isEmbeddedMode || _isEditLocked` 禁用；弹窗编辑：仅 `_isEmbeddedMode` 禁用；查看/编辑关联表：无 link 或 `IsLinkValueValid` 为 false 禁用；四个行操作：`_editingRowIndex>=0 || _isEditLocked` 禁用（不检查 embedded，由处理函数再拦）；冻结项：`_columnManagementDisabled || Columns.Count<=1` 不出现；`ContextMenuMode.None` → 整菜单不弹；`Conflict` → 转发 `OnExternalCellMouseDown` 后返回。[TBC:4701-4708,4729-4775,4873-4876]
- C10.3 行号区菜单 —— 复制行号 L{N}（剪贴板存纯数字）→ 只看该行号（@line={N}）（写入高级过滤框并 `TriggerFilter`）→ 跳转到行号…（LineNumberJumpDialog(max)；OK 后 `NavigateToPhysicalLine`）→（有标记时）清除标记（N 行）；无源行号的行首项换成禁用项「该行没有源文件行号」；**不受 ContextMenuMode 限制**。[TBC:4694-4699,5141-5186]
- C10.4 冻结区单元格菜单 —— 复制 → 编辑（`_editingFromFrozen=true` 后 `EditCell`）→ 固定Tips → ─ → 冻结列两项；受 `ContextMenuMode.None` 限制；点击前 `ClearRowSelection` + 滚回顶。[TBC:845-887]
- C10.5 列头菜单 —— 冻结网格列头右键、无冻结行时内容网格列头右键都走 `ShowColumnFreezeMenu`；菜单不绑 owner 直接 `Show(Cursor.Position)`（面板折叠时列头在 `_dataGrid` 上也能弹）。[TBC:837-844,1158-1167,4684-4691]
- C10.6 Tips 防遮挡 —— 每个菜单弹出前调用 `_linkToolTip?.Hide()`。[TBC:885,1164,4935]

### C.11 快捷键
- C11.1 Ctrl+D / Delete —— 内容网格 KeyDown：`_isEmbeddedMode` 或 `CurrentRow==null` 直接 return；非行编辑态 Ctrl+D → `DuplicateRowAt(origIdx)`、Delete（无 Ctrl）→ `DeleteRowAt(origIdx)`；origIdx 经 `GetOriginalRowIndexFromDisplay`（`RowTag.OriginalRowIndex`，兜底=显示索引）。[TBC:929-976,6054-6060]
- C11.2 行编辑态压制 —— Esc/Enter 见 C6.7；Ctrl+D 与 Delete 被吞掉，其余键 return（行编辑期间不响应任何行操作快捷键）。[TBC:938-961]
- C11.3 编辑框方向键 —— `EditingControlShowing` 给 TextBox 挂 PreviewKeyDown/KeyDown（先 -= 再 += 防重复）；行编辑态四向键 `e.IsInputKey=true`（在 ProcessDialogKey 之前拦截）；KeyDown 里 `Handled+SuppressKeyPress`，左/右在边界内 `tb.Select(±1,0)` 模拟光标，上/下原地不模拟。[TBC:978-990,6362-6394]
- C11.4 过滤框 Enter/Esc —— 见 C3.3。[TBC:622-626,646-650]
- C11.5 双击冻结区单元格 → 直接弹窗编辑（`OnFrozenCellDoubleClick`）。[TBC:898,4264-4270]

### C.12 弹窗与提示（文案原文）
- C12.1 加载失败 —— 「加载CSV文件失败:」/「加载Excel文件失败:」/「重新加载失败:」+ 换行 + `ex.Message`，标题「错误」，Error 型（重载失败还还原列状态/冻结行/两个过滤框文本）。[TBC:1461-1462,1505-1506,2251-2257]
- C12.2 文件缺失 —— 「CSV文件不存在」/「Excel文件不存在」（Error）；「Excel文件没有工作表」（Warning）。[TBC:1520-1521,1533-1535,1542]
- C12.3 高级过滤帮助气泡 —— 30 秒 Balloon、标题「高级过滤语法」、InitialDelay=0、Info 图标；示例文案「如: id=123 or name like test」常驻；占位符「按回车搜索...」/「按回车过滤，支持 @line=128」；`wenhao.jpg` 加载失败自绘「?」（静态字体防 GDI 泄漏）。[TBC:651-731]
- C12.4 关联文件缺失 —— 「关联文件不存在: {targetFile}」，标题「错误」，Error 型（查看/编辑关联表各一处）。[TBC:4792,4835]
- C12.5 行操作拦截 —— 「当前状态不支持插入行/复制行/删除行」（Information）；「请先完成或取消当前行的编辑再删除。」（Warning）；「冻结行不允许删除。请先调整冻结行设置。」（Warning）。[TBC:6068,6146,6215,6225,6233]
- C12.6 排序取消确认 —— 插入/复制前：「当前处于排序状态，插入行前需要先取消排序。是否继续？」/「当前处于排序状态，复制行前需要先取消排序。是否继续？」（标题「提示」，Warning）。[TBC:6075-6077,6156-6158]
- C12.7 删除确认 —— 「确认删除第 {N} 行？此操作不可撤销。」，标题「确认删除」，Warning。[TBC:6238-6240]
- C12.8 其余文案索引 —— 保存失败见 C6.15；解锁确认见 C6.21；关页签确认见 C6.19；脏提示见 C6.18；唯一列弹窗见 C7.6；跳转失败见 C2.9；未知列名见 C3.11；无匹配见 C3.17；加载遮罩见 C3.20。

**WPF 对照（§C，TablePane.xaml/.xaml.cs）**：
- C.1 双网格与同步 —— **部分遵循**：左右分栏（左=行号+冻结列，右=滚动区），各栏顶部冻结行带（band）；垂直同步有 `_syncingScroll`+`_pushedToLeft`+延迟跟随（8 次重试），冻结栏滚轮重定向主表每次 3 行。**偏离**：无横向双向同步（左栏无横向滚动条，band 用 TranslateTransform 横随）、无 `_preferredHorizontalOffset` 机制、无列宽拖拽同步、冻结面板折叠时列头交还语义不同（band 隐藏但两栏列头常驻）、点冻结区只清标记无"滚回首行"钳制。
- C.2 行号体系 —— **部分遵循**：`LineText = DisplayLineNumber?.ToString() ?? "—"`、最大行号公式相同。**偏离**：行号列固定 62px（无 ≥50px 自适应公式）、无 L12–L14 区间文本、跳转失败文案简写（缺「清空高级过滤后再跳转」）、冻结区跳转用 Toast。
- C.3 过滤 —— **部分遵循**：共享 ContentFilterMatcher/TableFilterExpression、未知列名报错类似、命中红粗字。**偏离/未移植**：内容框 `@` 开头按表达式解析（WinForms 内容框纯词法）、300ms 防抖同步重建（无 `_filterVersion` 后台闸）、无保留所有行复选框、无自动滚到首个命中、无加载遮罩分批绑定。
- C.4 排序 —— **遵循**：列头三态、数值优先+稳定排序键、视图排序不动物理行号；行编辑交互因编辑未移植而 N/A。
- C.5 行标记 —— **遵循**：按 DisplayLineNumber 记账、Ctrl 追加/普通替换（可见行口径）、3px 强调条、点冻结带清标记。**偏离**：无 RestoreScrollAndCurrentCell 需求、普通点击替换是"移除可见旧标记"而非"清空全部"（隐藏标记留在账上）。
- C.6 编辑与保存 —— **未移植（整块）**：无行编辑/插删复制/CSV/Excel 回写/防抖保存/锁定/只读。**冲突**：双击行为是复制整行到剪贴板（§R7.2 点名）。
- C.7 表头/映射/唯一列 —— **部分遵循**：表头行/冻结行读目录配置（只读）。**未移植**：映射行读入（HeaderName 不含映射拼接）、唯一列查重/下拉/状态栏提示/弹窗。
- C.8 列管理 —— **部分遵循**：显隐按同键持久化、冻结列上限与持久化、先改列集合再重建。**偏离**：无第 0 列强制可见守卫、无「列管理(x/y)」计数与红色警示、列名用「列N」而非 Excel A/B/C。
- C.9 列关联 —— **部分遵循**：BuildPlan/CheckCell/IsLinkValueValid 共用、Missing 红底、命中红粗字、Tips 走 ColumnLinkTips。**偏离/未移植**：红底用半透明叠加（alpha 200/215 vs WinForms 不透明 CellTint）、Ok 无显式还原、Tooltip 为普通 StackPanel（无表格富渲染/翻转/Pinned）、「查看关联表」走 `OpenLinked` 而非独立窗且无 HighlightColumn 透传、无「编辑关联表」、无 FileSaved 订阅重算。
- C.10 右键菜单 —— **偏离**：单菜单合并两栏（复制单元格/整行/行号/只看该行号/跳转到行号…（Ctrl+G）/固定Tips/查看关联表/清除标记/冻结两项），行号区与单元格无分菜单、无编辑类与行操作项、无 ContextMenuMode 分支、无分隔线顺序对齐。
- C.11 快捷键 —— **部分遵循 + 反向多出**：Ctrl+G/Ctrl+C（§R10.7 待确认是否删）；**未移植**：Ctrl+D/Delete/Esc/Enter 行编辑链、过滤框 Enter/Esc、编辑框方向键拦截。
- C.12 弹窗与提示 —— **部分**：Toast 化状态提示、未知列名文案微差；**未移植**：唯一列/保存失败/解锁确认/删除确认/排序取消确认等全部弹窗链、加载遮罩。

---

## D. 主壳其余 + 文件面板规则

> 证据缩写（路径基址 [wxd.files.winforms/](file:///D:/work/wxd.files.winforms/wxd.files.winforms/)）：`F1:`=[Form1.cs](file:///D:/work/wxd.files.winforms/wxd.files.winforms/Form1.cs)、`FB:`=[FileBrowserPanel.cs](file:///D:/work/wxd.files.winforms/wxd.files.winforms/FileBrowserPanel.cs)、`TBP:`=[TabbedFileBrowserPanel.cs](file:///D:/work/wxd.files.winforms/wxd.files.winforms/TabbedFileBrowserPanel.cs)、`FSF:`=[FileSearchForm.cs](file:///D:/work/wxd.files.winforms/wxd.files.winforms/FileSearchForm.cs)、`BRF:`=[BatchRenameForm.cs](file:///D:/work/wxd.files.winforms/wxd.files.winforms/BatchRenameForm.cs)、`TCF:`=[TransferCenterForm.cs](file:///D:/work/wxd.files.winforms/wxd.files.winforms/TransferCenterForm.cs)、`CD:`=[ConflictDialog.cs](file:///D:/work/wxd.files.winforms/wxd.files.winforms/ConflictDialog.cs)、`WSCM:`=[WindowsShellContextMenu.cs](file:///D:/work/wxd.files.winforms/wxd.files.winforms/WindowsShellContextMenu.cs)、`SSCM:`=[SimpleShellContextMenu.cs](file:///D:/work/wxd.files.winforms/wxd.files.winforms/SimpleShellContextMenu.cs)、`NIS:`=[NewItemService.cs](file:///D:/work/wxd.files.winforms/wxd.files.winforms/NewItemService.cs)、`SIG:`=[SingleInstanceGuard.cs](file:///D:/work/wxd.files.winforms/wxd.files.winforms/SingleInstanceGuard.cs)、`PROG:`=[Program.cs](file:///D:/work/wxd.files.winforms/wxd.files.winforms/Program.cs)。Mxx.y 为对照表主编号，保持不变便于交叉引用。9 个文件全读到末尾。

### D.1 Form1 其余（启动/托盘/关闭/Toast/命令按钮/换肤/单例）
- M1.34 加载窗尺寸样式 —— StartupLoadingForm：420×200、FormBorderStyle.None、StartPosition.Manual、ShowInTaskbar=false、TopMost=true、BackColor=Theme.P.Surface；标题 Label 380×28@(20,15) 文案「正在初始化文件管理器...」Theme.TitleBold+Accent；进度条 ThemeProgressBar 380×8@(20,55)；详情 Label 380×20@(20,72) Theme.Muted；3 个「●」Label 位于 x=150+d*28,y=0，Font="Segoe UI" 字号 Theme.Body.Size+1。[F1:1546-1616]
- M1.34b 加载窗动画 —— Timer Interval=16ms（~60FPS），_angle=(_angle+6)%360；跳点动画 step=(_angle/10)%4，第 step%3 个点 Accent 其余 Border；只 Invalidate(20,130,72,72) 圆弧区。[F1:1626-1638]
- M1.34c spinner —— 圆心(56,155) 半径18 线宽3f；背景整圆 Divider，Accent 圆弧自 _angle 扫 270° 圆头线帽；外框 RoundRect(rect,8) 1f Border 抗锯齿。[F1:1677-1709]
- M1.34d 加载窗线程模型 —— 独立 STA 后台线程 Application.Run(loadingForm)；主线程 ManualResetEvent 等 Shown 最多 3000ms；Load 事件里按主窗 Location/Size 居中；期间主窗 Enabled=false。[F1:116-156]
- M1.35 静默隐藏顺序 —— Enabled=true → SuspendLayout → 全部面板 Visible=true → ResumeLayout(false) → Refresh() → Application.DoEvents()（强制 WM_PAINT）→ SetWindowPos(HWND_TOPMOST, NOMOVE|NOSIZE|NOACTIVATE) → LoadingForm.BeginInvoke(Close) + Join(1000) + Dispose → Task.Delay(50) → BeginInvoke{SetWindowPos(HWND_NOTOPMOST, NOMOVE|NOSIZE|NOACTIVATE) → SetWindowPos(IntPtr.Zero, NOMOVE|NOSIZE)（温和激活）}。[F1:158-206]
- M1.36 延迟初始化 —— OnFirstVisible：首次 Visible 即退订并 BeginInvoke(AsyncInitializePanels)；AsyncInitializePanels：AppStateStore.Load() → CreatePanelsLightweight → ApplyLayout → 逐窗格 await InitializeDeferredAsync，每轮 BeginInvoke 更新进度 percent=i*100/n 与「正在加载窗格 {i+1}/{n}...」→ 完成后「初始化完成！」100% → Task.Delay(300) → HideStartupLoadingAsync → 一次性 3000ms Timer 触发 UpdateHelper.CheckSilentAsync（吞异常）；异常路径面板全 Visible 并隐藏 loading。[F1:100-113, 208-273]
- M1.38 主窗 —— ClientSize 1300×750、MinimumSize 600×450、StartPosition.CenterScreen、WindowState.Maximized、Text「多窗格文件夹管理器」、Icon=WindowIcons.App、Font=Theme.Body。[F1:275-290]
- M1.39 失败 Toast —— 订阅 FileOperationQueue.Shared.JobFailed；OperationErrorPresenter.Build 超 300 字截断加「…」；ToastKind.Error 6000ms；InvokeRequired 走 BeginInvoke；IsDisposed 双重防护。[F1:1281-1303]
- M10.9 托盘开关联动 —— SyncTrayIcon 按 CsvSettings.TrayIconEnabled：开且未建 → CreateTrayIcon；关且已建 → Visible=false + Dispose + _trayMenu Dispose 置 null。[F1:640-657]
- M10.10 托盘菜单顺序 —— 「显示主界面」(Theme.ListBold) → ─ → 打开阅读器 → 日志分析 → 文本比对 → 工具箱 → 笔记 → ─ → 退出；菜单 Font=Theme.List、无图标/勾选边距。[F1:659-682]
- M10.11 托盘图标 —— NotifyIcon{Icon=WindowIcons.App ?? SystemIcons.Application, Text=「多窗格文件管理」, Visible=true, ContextMenuStrip}；DoubleClick → ShowMainWindow。[F1:684-691]
- M10.11b 恢复 —— ShowMainWindow：IsDisposed 返回；!Visible → Show()；Minimized → Normal；Activate()；BringToFront()。[F1:701-709]
- M10.12 收起气泡 —— HideToTray：Hide()；仅首次 ShowBalloonTip(3000,「程序仍在运行」,「已收起到托盘：双击图标恢复窗口，右键菜单可退出。」, Info)，InvalidOperationException 吞。[F1:733-744]
- M10.14 关窗转托盘 —— OnFormClosing：!_allowExit && CloseReason==UserClosing && _trayIcon!=null → e.Cancel=true、SaveAllState()、HideToTray()、return；否则 SaveAllState() → Dispose 三个菜单 → 退订 JobFailed → base。[F1:1305-1323]
- M10.15 退出保存链 —— SaveAllState 精确顺序：①for 每窗格 ForceSaveState() ②AppStateStore.Save() ③SaveGlobalState（PaneCount=_panels.Length、LayoutIndex、ThemeMode）④CsvSettings.FlushSettings() ⑤CsvSettings.FlushRecentPaths()。[F1:917-935]
- M1.13 退出收尾 —— ExitFromTray：_allowExit=true、托盘 Visible=false、Close()；OnFormClosed：退订 AppBackground.Changed、Theme.Changed，Dispose 托盘与菜单。[F1:746-751, 1325-1334]
- M8.7 动态按钮重建 —— RebuildCmdActionButtons：先 Dispose 旧按钮并清空；GroupName 空白=独立按钮（Text=Name、FillOverride=ColorTranslator.FromHtml(ButtonColor) 解析失败→Theme.P.Accent、Size=(FitWidth(Name), RowH)）；非空白按 GroupName 分组：按钮 Text=组名+" ▾"、FillOverride=组内第一个命令的颜色（失败→Accent）、tooltip=组内全部命令名 join "\n"（AutoPopDelay 10000/InitialDelay 300/ReshowDelay 100）；命令为空时只 LayoutTopBar 返回；末尾 LayoutTopBar 统一垂直居中。[F1:1346-1425]
- M8.7b tooltip —— SetButtonTooltip：Command 非空 → 行「命令: {Command}」；WorkDir 非空 → 行「目录: {WorkDir}」；join "\n"。[F1:1518-1531]
- M8.7c 分组下拉 —— 点击分组按钮弹 ContextMenuStrip（Theme 三色+Font=Theme.Body），每项 Text=命令名、tooltip 同上；menu.Show(btn, new Point(0, btn.Height))。[F1:1427-1467]
- M8.6 命令执行 —— 多行按 CrLf/Cr/Lf 拆分 → 逐行 Trim → 去空行 → join " & "；空则 return；ProcessStartInfo{FileName="cmd.exe", Arguments="/d /s /c \""+fullCmd+"\"", UseShellExecute=false, CreateNoWindow=!ShowWindow}；WorkDir 非空且存在 → WorkingDirectory；异常 Toast「执行命令 [{Name}] 失败：{msg}」Error 5000。[F1:1478-1516]
- M8.7d 换肤句柄重建 —— ApplyThemeCore 结尾 ThemeRefresh.ApplyToOpenForms(recreateNativeHandles: Theme.PreviousDark is bool prevDark && prevDark != isDark)——仅明暗翻转重建原生句柄，纯皮肤切换只重绘；ApplyTheme 用 _applyingTheme 闸门防广播重入。[F1:957-971, 1058-1061]
- M1.1/M1.2 标题 —— 构造期 Text += " v{程序集版本}"；ProcessIntegrity.IsLow → 再追加「（低权限：SVN 右键可能不可用）」；构造期先 Clamp 恢复 PaneCount(1..10)/LayoutIndex(0..2)/ThemeMode 并 Theme.Set 再建控件。[F1:63-78]
- M10.5 单例锁 —— TryAcquire：先 EnsureActivateEvent 再独占 {BaseDirectory}\.wxd-work\app.lock（FileShare.None）；IOException 仅 HResult&0xFFFF∈{32,33} 判已有实例，其余异常放行。[SIG:37-67]
- M10.6 事件命名 —— "wxd.files.winforms.activate." + SHA256(全大写 exe 目录全路径) 前 8 字节 Hex；目录不可得退进程级名；EventWaitHandle(false, AutoReset)。[SIG:126-152]
- M10.6b 第二实例 —— SignalRunningInstance：AllowSetForegroundWindow(-1) → _activateEvent.Set()；送达失败才 MessageBox「同一目录已经有一个实例在运行，但没能唤起它的窗口。\n\n请从任务栏或右下角托盘手动打开；如需多开，请使用另一个目录的程序副本。」标题「多窗格文件夹管理器」，随后退出。[PROG:79-91]
- M10.7 监听 —— StartListener（F1 OnShown 调用）：后台线程 WaitOne 循环，onActivate 异常吞掉不崩线程，ObjectDisposedException 退出；ActivateFromSecondLaunch：InvokeRequired → BeginInvoke 自身 → ShowMainWindow，InvalidOperationException 吞。[SIG:91-124, F1:711-731]

### D.2 FileBrowserPanel
- M2.1 列定义 —— 仅 3 列：名称 220 Left、修改日期 130 Left、大小 70 Right；ListView：View.Details、FullRowSelect=true、GridLines=false、HeaderStyle.Clickable、MultiSelect=true、ShowItemToolTips=true、SmallImageList=16px。[FB:908-921]
- M2.2 视图模式 —— 枚举 Details/List/SmallIcon/LargeIcon/Tile；PopulateListView 每次先清空并重置 Details+两个 ImageList=null；Details→16px SmallImageList；List→HeaderStyle.None+16px；LargeIcon→清大图缓存+48px LargeImageList+None；Tile→清缓存+Tile+TileSize(180,56)；SmallIcon 先以 View.List 填充、EndUpdate 后再切 View.SmallIcon（绕过原生布局 bug）。[FB:2211-2304]
- M2.43 autofit —— 名称列宽=ClientSize.Width−其余列宽−4，下限 100；仅 Details 模式执行；非 0 列手动调宽后重算。[FB:2719-2749]
- M2.6 自然比较器 —— NaturalSortComparer：两字符皆数字 → 提取完整数字段，先比位数（短者前），位数同逐位比；否则 char.ToUpperInvariant 逐字符；前缀耗尽按剩余长度比。[FB:376-420]
- M2.4 目录恒前 —— PopulateListView 先枚举 dirs 再 files；SortDirectories 恒按名称自然序（Descending 时反向），不受排序字段影响。[FB:2263-2274, 2607-2614]
- M2.3 文件排序 —— SortFiles：Size/Date 用主键比较、相等时名称自然序升序（tie-break 恒升序不受方向影响）；Name=名称自然序×方向。[FB:2617-2641]
- M2.5 列头 —— 列头点击：换字段 → 方向重置 Ascending；同列再点 → 方向翻转；列头文本每次重置为「名称/修改日期/大小」，当前排序字段加「 ▲」(Asc)或「 ▼」(Desc)；仅 Details 显示。[FB:2643-2704]
- M2.7 Shell 图标 —— InitImageList：16px 预置 "folder"（SHGetFileInfo(@"C:\Windows", FILE_ATTRIBUTE_DIRECTORY)）与 "file_default"（".txt"）；48px 列表同法（无 SMALLICON）；flags=SHGFI_ICON|SHGFI_USEFILEATTRIBUTES(+SMALLICON)。[FB:1297-1326]
- M2.7b 图标缓存 —— GetFileIconKeyInternal：key=小写扩展名；不在列表则 SHGetFileInfo(扩展名) 加入并返回 key，失败返回 "file_default"；用扩展名而非完整路径防 Shell 锁定文件。[FB:2443-2466]
- M2.7c 缓存销毁 —— ClearLargeImageListCache：切目录/切 LargeIcon/Tile 时清大图列表除 "folder" 外所有键并 Dispose 图标。[FB:2519-2532]
- M2.8 缩略图 —— 图片扩展名集合共 10 个：.jpg/.jpeg/.png/.bmp/.gif/.tiff/.tif/.webp/.ico/.wdp（OrdinalIgnoreCase）；TryGetShellThumbnail：SHCreateItemFromParsingName(IID_IShellItemImageFactory) → GetImage(size, SIIGBF.ThumbnailOnly|BiggerSizeOk) → Image.FromHbitmap+DeleteObject；失败静默回退系统图标。[FB:2479-2517]（对照表 M2.8 写的 12 种与实际代码 10 种不符，以代码为准）
- M2.8b 缩略图键 —— 大图标/Tile 模式图片项用 "thumb_"+|FullName.GetHashCode()| 键，且仅当该键不存在时才取缩略图。[FB:2397-2410]
- M2.10 过滤语义 —— FilterItems：Trim；"||"→" | "、"&&"→" & "；含 '|' → 任一词命中（Any）；否则含 '&' → 全部词命中（All）；否则单词；Split 用 RemoveEmptyEntries|TrimEntries。[FB:2311-2332]
- M2.10b 锚定 —— MatchTerm：词首 '*'=后缀锚定（EndsWith）、词尾 '*'=前缀锚定（StartsWith）、两头皆无=Contains，全部 OrdinalIgnoreCase；core 为空 → true；占位文案「关键词过滤，支持 ||、&&、*锚定」。[FB:2334-2353, 1193]
- M2.11 防抖 —— 过滤 300ms Timer 重启制（Tick 时 ApplyFilter）；状态 3000ms Timer（有 _hasUnsavedChanges 才 SavePanelState 并清标志）；Esc → 清 Text 与 _filterText + ApplyFilter + Handled + SuppressKeyPress。[FB:1125-1156]
- M2.12 加载 —— LoadFileListAsync：先 Cancel 上一 _loadCts 并新建；ShowLoading（Label「正在加载...」盖满列表居中 Theme.Title，_isLoading=true）；Task.Run 枚举（每循环体检查 token；隐藏过滤用 GetAttributes&Hidden，异常吞；UnauthorizedAccessException 吞）→ UI 线程 Invoke(ApplyFilter)（IsHandleCreated&&!IsDisposed）→ _ = InitializeVcsStatusAsync() → finally HideLoading。[FB:1831-1954]
- M2.14 右键路由 —— MouseUp 右键：Y≤列头高（LVM_GETHEADER+WM_GETFONT 算出 font.Height+8，失败 24）→ 系统菜单 for {_currentDir}；命中未选中项 → 清空选择仅选该项（已选中保持多选）→ ShowContextMenuForSelectedItems；空白 → 清空选择 + 系统菜单 for {_currentDir}。[FB:2752-2794, 2831-2853]
- M2.14b 菜单分派 —— ShowContextMenuForSelectedItems：0 条 → 目录系统菜单；1 条 → WindowsShellContextMenu.ShowAtCursor；多条 → 内置多选菜单。[FB:2808-2829]
- M2.15 更多动作菜单 —— 顺序：打开目录 → 新建(子) → 粘贴 → ─ → 搜索 → 批量重命名 → 传输中心 → ─ → 视图(子) → ─ → 工具(子)；按钮「···」FitWidth("···",32)；菜单弹出于 (btn.Width−menu.Width, −menu.Height−2)（右对齐上翻）；Closed 后 200ms 延迟清可见标志防重入；首次 Show(-9999,-9999) 预热求高度。[FB:962-1101]
- M2.16 新建子菜单 —— 文件夹(Ctrl+Shift+N) → 文本文档(新建文本文档.txt) → Excel 工作表(新建工作表.xlsx) → Word 文档(新建文档.docx) → CSV 表格(新建表格.csv) → JSON 文件(新建文件.json) → Markdown 文档(新建文档.md) → ─ → 其他文件…(Ctrl+Alt+N)。[FB:975-991]
- M2.17 视图/排序子菜单 —— 视图模式：详细信息/列表/小图标/大图标/平铺；排序方式：名称/文件大小/修改日期 → ─ → 递增/递减。[FB:1001-1046]
- M2.18 工具子菜单 —— SVN 更新 → SVN 清理 → ─ → Git 更新 → Git 清理 → ─ → 日志分析；4 个 VCS 项初始 Enabled=false，每次导航后 UpdateVcsMenuText 按 DetectVcs 置位。[FB:1050-1067, 2000-2019]
- M2.19 多选菜单 —— 复制 → 剪切 → 粘贴（仅 HasFileDropInClipboard 时 Enabled）→ ─ → 删除 → ─ → 复制路径 → 新建文件夹；menu.Show(Cursor.Position)。[FB:2894-2926]
- M2.20 单项回退菜单 —— 打开 → （目录）在资源管理器中打开(verb=explore) → ─ → 属性(ShellExecuteEx "properties", SEE_MASK_FLAG_NO_UI) → 复制路径；仅当 Shell 原生菜单抛异常时使用。[FB:3378-3415]
- M2.21 双击 —— 目录 → NavigateTo(FullName)；文件 → OpenWithShell(path, "open")。[FB:2707-2717]
- M2.30 打开方式 —— 文件：ProcessStartInfo{FileName, UseShellExecute=true, Verb}；目录：ShellExecuteEx{lpVerb, SEE_MASK_FLAG_NO_UI, nShow=1}；无「打开方式」对话框；失败 Toast「无法打开：{ShortText}」Error 5000。[FB:3421-3467]
- M2.31 资源管理器中打开 —— Process.Start("explorer.exe", _currentDir)；失败 Toast Error 5000。[FB:1957-1970]
- M2.22 导航链 —— NavigateTo：GetFullPath → 不存在 return → TrimEnd 分隔符（盘符根保留尾杠）→ 旧目录非空且不等（忽略大小写）→ 先 VcsStatusCache.Invalidate(旧) → recordHistory 时 _navBack.Add(旧)+_navForward.Clear → 设 _currentDir → UpdateNavButtons → DirectoryChanged?.Invoke → CsvSettings.AddRecentPath → RebuildPathComboItems → RefreshUI → RebuildBreadcrumb → saveState 时置脏+重启 3000ms 定时器 → _ = LoadFileListAsync() → UpdateVcsMenuText；异常 Toast「无法访问：{ShortText}」Error 5000。[FB:1382-1433]
- M2.22b 历史 —— NavigateBack/Forward：取栈顶弹出、当前目录推入对向栈、recordHistory:false 导航；按钮 Enabled=对应栈非空；上级=Directory.GetParent→NavigateTo。[FB:1477-1511]
- M3.11/M3.12 路径下拉 —— 项=就绪盘符 → 分隔线「──────────」 → GetRecentPaths 中存在且未重复的路径；选中（非分隔线且目录存在）→ NavigateTo；输入 Enter → 相对路径先 Combine(_currentDir) 再导航；下拉 AutoComplete=SuggestAppend+FileSystem。[FB:1328-1379, 1783-1797]
- M2.23 复制/剪切 —— CopyFilesToClipboard：StringCollection → SetFileDropList → MemoryStream 写 4 字节 DragDropEffects（Move=2/Copy=1）→ SetData("Preferred DropEffect") → SetDataObject（流不 using）；OperationLog「clipboard-copy N 项 cut=… dirs=…」；失败 Toast Error 5000。[FB:2929-2957]
- M2.24 粘贴 —— GetDataObject → FileDrop string[] → 读 Preferred DropEffect 4 字节判 move → 空 return → OperationLog → EnqueueFileOperation(paths, _currentDir, move) 成功且 move → Clipboard.Clear()。[FB:2965-2994]
- M2.25 删除 —— 确认：单项「确定要删除 "{文件名}" 吗？」/多项「确定要删除选中的 N 个项目吗？」AlertForm.ShowConfirm 标题「确认删除」Warning，非 Yes 返回；SHFileOperation{FO_DELETE, pFrom=paths join "\0"+"\0\0", fFlags=FOF_ALLOWUNDO|FOF_SIMPLEPROGRESS|FOF_WANTNUKEWARNING}；用户取消(1223/fAnyOperationsAborted)静默；ret=0x78(DE_SAMEFILE)静默；其余非 0 仅 Debug 不弹框；异常兜底 Task.Run 逐文件/目录删除，完成后 BeginInvoke(RefreshCurrent)。[FB:3310-3375]
- M2.27 内联重命名 —— StartRename：TextBox 覆盖层 Text=item.Text（含 VCS 前缀原样带入）、Bounds=item.Bounds 但 Left+18/Width−20、BackColor 白(暗色)/FixedSingle；Enter→Commit（Trim 后非空且≠原名：目标不存在 → File.Move/Directory.Move+重载，存在 → Toast「该名称已存在」Warning）；LostFocus→Commit；Esc→直接销毁不提交；创建后 Focus+SelectAll。[FB:3688-3759]
- M2.28 新建文件 —— 固定项 → NewItemService.TryCreateTypedFile，失败 Toast「新建文件失败：{ShortText}」Error 5000，成功 → _ = LoadFileListAsync() + SelectPath(path)（不自动进入重命名）；「其他文件…」→ NewItemDialog(标题「新建文件」、提示「文件名（含扩展名，例如 cfg_quest.csv）」、默认「新建文件.txt」、验证 NewItemService.Validate)。[FB:3226-3262]
- M2.29 新建文件夹 —— 名称「新建文件夹」，存在则「新建文件夹 (2)」「 (3)」…自增；CreateDirectory → await LoadFileListAsync → 按 Text 忽略大小写找项 → 选中+聚焦 → StartRename()（自动进入重命名）。[FB:3264-3297]
- M2.32 定位 —— SelectPath：目录 → 不等则 NavigateTo 后返回；文件 → 导航到所在目录后启动 120ms Timer，最多 40 轮，每轮按 Tag.FullName 忽略大小写查找；找到或超轮 → 停表；找到 → ClearSelection+Selected+Focused+EnsureVisible+_lstFiles.Focus()。[FB:3073-3123]
- M2.34 递归防护 —— EnqueueFileOperation：逐源 FileOperationGuard.WouldRecurse 拦截；blocked 非空 → Toast（单个「不能把"{名}"粘贴到它自己或子目录里」/多个「不能把选中的 N 个文件夹粘贴到它自己或子目录里」，名字取前 3 个 join "、"）Error 级；valid 为空 → 不排队返回 false；Conflict=ConflictPolicy.Ask；Enqueue(kind, valid, targetDir, options, AskConflict)。[FB:3127-3181]
- M2.35 冲突回调 —— AskConflict：IsDisposed||!IsHandleCreated → 记录「conflict-skip: 窗体已释放」按 Skip；否则 Invoke(ConflictDialog.Ask)；任何异常 → Skip。[FB:3183-3201]
- M2.36 任务收尾 —— OnSharedJobChanged：仅 Completed/Failed 且目的地或任一源所在目录==当前目录才 BeginInvoke(LoadFileListAsync)。[FB:3203-3224]
- M2.37 VCS 状态 —— AddListViewItem 对文件加 VcsStatusCache.GetStatusPrefix（目录无前缀）；非 Normal → ForeColor=GetStatusColor；日期 yyyy-MM-dd HH:mm、大小 size>0 才 FormatFileSize；InitializeVcsStatusAsync 用 RemoveListener+AddListener（实例隔离），回调忽略大小写比对目录、Invoke 线程安全、Normal 恢复 _colorTextPrimary。[FB:2131-2193, 2356-2435]
- M2.38 VCS 操作 —— 更新：重新 Detect 不一致 → Toast「当前目录不是 {SVN|Git} 工作副本」Warning；!Started → Error 5000；HasConflicts → AlertForm 冲突详情（前 20 行+超出计数）；Success →「{vcs} 更新完成」Info；否则「{vcs} 更新失败（ExitCode: N）\n{ShortText}」Error 5000；清理：Git 先确认框「Git 清理将执行 git gc --prune=now，压缩仓库并清理不可达对象。\n不会删除工作区中未跟踪的文件。是否继续？」(OKCancel 默认按钮 2)。[FB:2029-2129]
- M2.40 大小格式 —— <1024→"N B"；<1MB→F1 KB；<1GB→F1 MB；否则 F2 GB。[FB:2469-2475]
- M2.42 Tooltip —— 非目录非图片 → item.ToolTipText=完整路径；图片 → null（走 ImagePreviewToolTip）。[FB:2368-2374]
- M3.14 图片悬停预览 —— ImagePreviewToolTip：悬停图片 400ms 后后台 Image.FromFile（CancellationToken 取消上一次）；等比缩到 ≤400×400；ToolStripDropDown+PictureBox(Zoom, FixedSingle) 显示于 Cursor.Position+10,10，越界贴工作区边−5；列表/下拉 MouseLeave 或路径改变 → Hide 并 Dispose 图片。[FB:3846-4033]
- M2.44 快捷键全集 —— 仅当 _lstFiles.Focused：Ctrl+C/X/V；全局（非文本编辑态）：Alt+← 后退、Alt+→ 前进、Back 上级、F5 刷新、F2（多选→OpenBatchRename，单选→StartRename）、Delete（有选择→DeleteFiles）、Ctrl+A 全选、Ctrl+Shift+N 新建文件夹、Ctrl+Alt+N 新建文件（弹对话框）、Ctrl+F OpenSearch。[FB:3514-3600]
- M2.45 编辑态抑制 —— IsTextEditing：_cboPath 或 _txtFilter 有焦点，或列表内任何 TextBoxBase 有焦点 → 全部快捷键交还 base.ProcessCmdKey。[FB:3504-3512, 3517-3520]
- M3.5 拖出 —— ItemDrag：FileDrop + Preferred DropEffect（Shift=Move 否则 Copy）→ DoDragDrop(Copy|Move)；结果==Move → _ = LoadFileListAsync()。[FB:3633-3649]
- M3.6/M3.7 拖入 —— DragEnter/DragOver：非 FileDrop → None，否则 Shift=Move/默认 Copy；DragDrop：目标=_currentDir，落点在目录项上改该目录为目标；move=e.Effect==Move；EnqueueFileOperation。[FB:3651-3685]
- M2.46 状态快照 —— GetCurrentState 字段全集：Directory/Filter/ViewMode/SortField/SortDirection（无选中项持久化）；SavePanelState 经 StateChanged 事件 → TabbedFileBrowserPanel → AppStateStore.SetTabState（仅内存）。[FB:3774-3801, TBP:524-532]
- M2.47 去抖与退订 —— 脏标记触发点：NavigateTo(saveState)、OnFilterTextChanged（均重启 3000ms 保存定时器）；视图/排序切换立即 SavePanelState；ForceSaveState=停表+清脏+立即保存；Dispose：RemoveListener(VCS)+退订 JobChanged+退订 AppBackground+_listScrollWatcher.ReleaseHandle+停两定时器+有脏先保存+Dispose 全部 ImageList/ToolTip/菜单。[FB:3813-3843]
- 备注 —— RunFileOperation（FB:2996-3046，SHFileOperation 复制/移动）无任何调用点，是死代码，粘贴/拖放实际全部走 FileOperationQueue。

### D.3 TabbedFileBrowserPanel
- M1.30 页签栏绘制 —— 高 28；底部分隔线 1px Border；激活页签：Surface 底色 + 底部 2px Accent 强调线（tabRect.Bottom−2 起）；悬停页签 Hover 底；文字居中 EllipsisCharacter 单行，激活 Text 色、非激活 Muted（不加粗）；× 按钮 14×14 距右 6 仅 tabCount>1 绘制（1.5f 线，悬停画 Mix(Divider,Text,0.14) 圆底+线变 Danger 色）；「+」按钮占右 26px（横线恒画，竖线仅可添加时画；达上限禁用色 Mix 0.22，悬停 Accent）。[TBP:20-29, 379-478]
- M1.30b 卡片与聚焦环 —— 卡片圆角 8、CardInset 2、CardPadding 5；焦点窗格描边 2f Accent，否则 1f Border；壁纸开启时卡片填 Veil(Surface, CardAlphaFor)。[TBP:33-35, 143-166]
- M1.31 页签上限 —— MaxTabCount=10；AddTab 达上限返回 false 不新增；「+」tooltip：可加「新增页签」/达上限「已达到页签上限（10个）」；tooltip InitialDelay=300/ReshowDelay=100/ShowAlways=true。[TBP:20, 120-126, 215-250, 635-640]
- M1.32 宽度公式 —— TabWidthFor = Clamp(tabAreaWidth/tabCount, 44, 200)，tabAreaWidth=总宽−26(加号区)；TabMinWidth=80 常量实际未参与公式；绘制与命中测试共用同一函数。[TBP:22-25, 668-669]
- M1.33 tooltip —— 悬停页签 → 完整路径（空则显示名）；悬停 × →「关闭页签」；悬停 + →「新增页签」；离开清空；× 仅 tabCount>1 显示。[TBP:439-457, 618-660]
- M1.33b 页签名 —— 根目录（≤3 字符且 ":\" 结尾）显示盘符原样；否则末段名；空路径 →「页签 N」。[TBP:480-499]
- M1.33c 页签交互 —— 左键：先判 ×（CloseTab，≤1 页返回 false；激活页关闭 → active=Min(idx,count−1)，前部关闭 → active−−；退订事件+Dispose+持久化 TabCount/ActiveTab）→ 再判 + 区（AddTab(当前激活页目录)，新面板 skipAutoNavigate、有路径则 NavigateTo(restoreFilter:false, saveState:false)、激活之）→ 再判页签切换；右键无任何菜单（仅处理 e.Button==Left，无 ContextMenu 成员）。[TBP:215-298, 536-579]
- M1.33d 恢复 —— RestoreTabs：按 AppStateStore.GetPaneTabCount 建 FileBrowserPanel(paneIndex, i, skipAutoNavigate)，不足 1 补 1；active=Min(saved, count−1)；每个面板挂 DirectoryChanged/StateChanged 订阅。[TBP:173-207]

### D.4 FileSearchForm
- M4.1 条件区 —— 3 行表：目录(TextBox+「浏览…」80px；FolderBrowserDialog SelectedPath=当前文本) / 名称(TextBox+「正则」) / 内容(TextBox+「正则」)；窗体 960×600、Min 760×420、CenterParent、ShowIcon=false、Text「搜索文件」；startDirectory 空 → UserProfile。[FSF:41-98, 224-229]
- M4.2/M4.4 选项行 —— 「含子目录」默认勾选；「含隐藏」默认不勾；大小(字节) ≥/≤ NumericUpDown 0..10^12、宽 84、千分位；修改时间 Short 格式 DateTimePicker 起/止均 ShowCheckBox 默认不勾选、宽 112。[FSF:100-145]
- M4.5 多根目录 —— 目录文本按 ';' 拆分、TrimEntries、Trim('"')、须 File/Directory 存在；全无效 → AlertForm「目录不存在，请检查路径。」Warning；MinSize>MaxSize（均>0）→ AlertForm「最小大小不能大于最大大小。」；MaxResults=5000；ModifiedAfter/Before 仅勾选时非 null。[FSF:236-275]
- M4.6 结果列 —— 名称220/位置320/大小90右/修改时间140/行52右/预览320；目录大小空、LineNumber>0 才显示行、时间 UTC→本地 yyyy-MM-dd HH:mm；行 Tag=FileSearchHit。[FSF:151-162, 323-356]
- M4.7 按钮与状态 —— 搜索(82, Primary, AcceptButton)/取消(82, 仅运行中 Enabled)/关闭(82, CancelButton)；初始「输入条件后回车开始搜索」；进度「已扫描 N 个文件，命中 M 条 · {当前文件}」；完成「扫描 N 个文件，命中 M 条(已达上限，请缩小范围)? · K 个目录读取失败」；取消「已取消」；失败 AlertForm「搜索失败: {msg}」Error；运行中全部输入禁用+UseWaitCursor+_running 防重入；名称/内容框 Enter 触发搜索；FormClosed 取消 CTS。[FSF:163-202, 277-321, 358-382]
- M4.8 双击跳转 —— 双击取首行 Tag 的 FileSearchHit → _onNavigate(hit.Path)（面板 SelectPath 导航+120ms×40 轮定位选中）。[FSF:358-363]

### D.5 BatchRenameForm
- M5.1-M5.4 规则区 —— 查找/替换（+「正则」「区分大小写」勾选）；模板默认「{name}」；大小写 ComboBox DropDownList 四项：保持原样/全部大写/全部小写/首字母大写，默认 0；序号 NumericUpDown：起始 0..999999 默认1、步长 1..9999 默认1、位数 1..12 默认2；「扩展名参与查找替换」勾选；任一输入变化即时 RefreshPreview。[BRF:55-178]
- M5.5/M5.6 预览与状态 —— 列：原名称240/新名称240/状态90/说明300，MultiSelect=false；状态文案五值：待改/未变化/冲突/重名/无效；行色 Ready=Text、Unchanged=Muted、其余 Signal(200,60,60)；BuildPlan 抛异常 → 状态「规则无效: {msg}」+Apply 禁用+清列表。[BRF:123-131, 234-295]
- M5.7 汇总 —— 「共 N 项，待改 M 项(，冲突 C)?(，重名 D)?(，无效 E)?」；Apply.Enabled = !HasErrors && ChangeCount>0；窗体 940×600、Min 760×420、CenterParent、ShowIcon=false。[BRF:35-53, 276-286]
- M5.8 执行/撤销 —— Apply：失败 AlertForm「重命名失败: {errors}」；成功 _journal=result.Journal、_paths 改写为 TargetPath(Ready)/SourcePath、Undo Enabled、状态「已重命名 N 项，可撤销」；Undo：BatchRenameEngine.Undo(_journal) 失败 AlertForm「撤销失败: {err}」，成功 _paths=各 Source、清 journal、Undo 禁用、状态「已撤销」；按钮：执行(82,Primary)/撤销上次(96, 初始禁用)/关闭(82, CancelButton)。[BRF:138-166, 297-337]

### D.6 TransferCenterForm
- M6.1 单例 —— static _instance；ShowCenter(owner)：未销毁 → 恢复 Minimized+Activate 返回；否则新建 Show(owner|null)。[TCF:42-56]
- M6.2 列与窗体 —— 920×440、Min 720×320、CenterParent、ShowIcon=false；列：状态70/类型55/来源300/目标170/进度150/信息220；MultiSelect=false。[TCF:23-30, 60-72]
- M6.3 进度格式 —— 「{Percent:0}%  ({单位串})」；TotalBytes>0 → FormatSize(DoneBytes)+" / "+FormatSize(TotalBytes)；否则 DoneItems+"/"+TotalItems+" 项"；大小 0.## + B/KB/MB/GB/TB。[TCF:185-206]
- M6.4 双驱动 —— 400ms Timer + JobChanged(BeginInvoke(RefreshJobs))；行字典按 Id 增删（Tag=Id）；信息列=Error ?? (FailedItems>0→「失败 N 项」: CurrentItem 文件名或空)；行色 Failed=Signal(200,60,60)、Cancelled/Completed=Muted、其余 Text；来源列=CurrentItem ?? Sources[0]，多源加「 等 N 项」；目标空显示「—」。[TCF:16-17, 35-39, 116-176]
- M6.5/M6.6 按钮态 —— 暂停/继续同一按钮：SelectedJob 唯一（Tag→Find），Paused→Resume 否则 Pause，Enabled 仅 Running/Paused，文案 Paused→「继续」否则「暂停」；取消 Enabled 仅 Pending/Running/Paused；清除已完成 Enabled=存在 Completed/Failed/Cancelled；关闭 → 停表 Dispose+退订 JobChanged/Theme+_instance=null。[TCF:93-114, 208-217, 237-245]

### D.7 ConflictDialog
- M2.35b 窗格 —— 600×330、Text「文件已存在」、FixedDialog、无 Max/Min、CenterParent、ShowIcon=false；标题：目录→「目标位置已存在同名文件夹，继续合并吗？」文件→「目标位置已存在同名文件」；4 行信息表：来源/目标/来源信息/目标信息（行高 30，值 AutoEllipsis），信息格式 {FormatSize} + " · " + yyyy-MM-dd HH:mm:ss（default→「未知」）；勾选「对全部同类冲突应用此选择」；按钮：覆盖/跳过/重命名(Primary 且 AcceptButton)/取消(CancelButton)。[CD:21-112]
- M2.35c 决策映射 —— Ask(owner, info)：ShowDialog 后返回 Answer（初始 Cancel）；Choose：勾选时 Overwrite/Skip/Rename 映射为 ConflictPolicy（Cancel 不映射）；DialogResult：Cancel→Cancel 否则 OK；Close。窗口直接关闭 → Answer 保持 Cancel；面板侧 AskConflict 将「窗体已销毁/Invoke 异常」统一按 Skip 处理。[CD:19, 41-48, 114-131, FB:3183-3201]

### D.8 WindowsShellContextMenu / SimpleShellContextMenu
- M3.1 COM 链路 —— Show(path, control, x, y)：校验控件/路径/Windows → CoInitializeEx(APARTMENTTHREADED)（hr∈{0,1}=已初始化，RPC_E_CHANGED_MODE 不记已初始化）→ SHGetDesktopFolder → 父目录为空且是目录：parentFolder=desktopFolder、fileName=去尾杠盘符；否则 ParseDisplayName(父) → BindToObject(父, IID_IShellFolder) → CoTaskMemFree(父 PIDL) → ParseDisplayName(文件名) → AllocCoTaskMem 单元素 PIDL 数组 → GetUIObjectOf(1, apidl, IID_IContextMenu) → FreeCoTaskMem → QI IContextMenu3（成功则 cm2=cm3）否则 QI IContextMenu2 → CreatePopupMenu → QueryContextMenu(hMenu, 0, 1, 0x7FFF, CMF_NORMAL)（<0 失败返回）→ MenuHostWindow(control.Handle, cm2, cm3) → TrackPopupMenuEx(hMenu, TPM_RETURNCMD|TPM_RIGHTBUTTON, x, y, control.Handle, null)（finally ClearHandlers）→ commandId>0 → CMINVOKECOMMANDINFOEX{cbSize, hwnd, lpVerb=(IntPtr)(commandId−1), nShow=1} → InvokeCommand。[WSCM:37-251]
- M3.3 释放顺序 —— finally：DestroyMenu(hMenu) → ReleaseComObject(cm3) → (cm2!=cm3 时) ReleaseComObject(cm2) → ReleaseComObject(cm) → (parentFolder!=desktopFolder 时) ReleaseComObject(parentFolder) → ReleaseComObject(desktopFolder) → CoUninitialize（仅本方法初始化了 COM 才调用）；入口 Show(path, control)=控件 PointToScreen(0,0)；ShowAtCursor=Cursor.Position。[WSCM:264-317]
- M3.2 消息转发 —— MenuHostWindow:NativeWindow，AssignHandle(owner)；WndProc 拦截 WM_INITMENUPOPUP(0x0117)/WM_DRAWITEM(0x002B)/WM_MEASUREITEM(0x002C)/WM_MENUCHAR(0x0120)：cm3 非空 → HandleMenuMsg2(msg,wParam,lParam,ref result)，hr==0 → m.Result=result 且 handled；否则 cm2 → HandleMenuMsg；未处理或异常 → base.WndProc；ClearHandlers=ReleaseHandle（必须解除子类化防挂失效指针）。[WSCM:595-651]
- M3.4 SimpleShellContextMenu —— 非菜单：ShellExecuteEx{lpVerb="properties", fMask=SEE_MASK_INVOKEIDLIST, nShow=SW_SHOWNORMAL}（注释「测试用」）；校验控件/路径存在；异常 rethrow。[SSCM:44-69]

### D.9 NewItemService
- M9.1 名称校验顺序 —— Trim；空→「名称不能为空」；>255→「名称不能超过 255 个字符」；含非法字符→「名称不能包含 \ / : * ? " < > | 等字符」；以空格或点结尾→「名称不能以空格或点结尾」；去掉扩展名的 stem 命中保留名（CON/PRN/AUX/NUL/COM1-9/LPT1-9，忽略大小写）→「该名称是 Windows 保留名」；已存在文件或目录→「已存在同名文件或文件夹」；通过返回 null。[NIS:10-34]
- M9.2 类型化创建 —— TryCreateTypedFile：小写扩展名 .xlsx → OfficeFileTemplates.CreateXlsx、.docx → CreateDocx，其余 File.Create 空文件；失败删除已创建残留并回传异常消息。[NIS:56-86]
- M9.3 默认名清单 —— 文本文档=新建文本文档.txt、Excel=新建工作表.xlsx、Word=新建文档.docx、CSV=新建表格.csv、JSON=新建文件.json、Markdown=新建文档.md、对话框默认=新建文件.txt、文件夹=新建文件夹 自增「 (2)」。目录创建走 TryCreateDirectory(Directory.CreateDirectory)。[FB:976-990, 3246-3249, 3271-3278, NIS:88-105]

**WPF 对照（§D，MainWindow.xaml.cs=MW / Controls\FilePane.xaml.cs=FP）**：
- D.1 Form1 其余 —— **偏离**：无启动加载窗/延迟异步初始化/托盘/关窗转托盘/动态命令按钮（MW 构造同步 BuildPanes+同步枚举 FP:163-220）；SaveAllState 无 ForceSaveState+FlushSettings/FlushRecentPaths（MW:91-95）；标题与低权限后缀遵循（MW:30-35）；未订阅 JobFailed Toast；单例/加载窗待核（逻辑层已链接但 MW 未调 StartListener 与 SignalRunningInstance 入口）。
- D.2 FileBrowserPanel —— **偏离**：列宽 420/150/90 vs WinForms 220/130/70（待核 XAML）；只有 Details；排序三态存在但 FP:Sort 的 Modified/Size 分支升序方向写反（FP:274-279）；自然序已用 NaturalStringComparer；Shell 图标未移植（ExtensionGlyph 字形代替 FP:249-256）；无缩略图/ImagePreviewToolTip；过滤无 300ms 防抖（每次 TextChanged 同步 Load FP:364）；无「正在加载...」与取消令牌；右键菜单/复制剪切粘贴/删除/重命名/新建/定位/拖放/VCS 全部未移植（OnMore 仅 Toast FP:399-400）；双击非表格文件仅 Toast（FP:383-385）；大小格式 GB 用 0.## vs WinForms F2（FP:227-233）。
- D.3 TabbedFileBrowserPanel —— **偏离**：页签上限 10 未实现（FP:78 Clamp 上限 12 且无提示）；无 2px 强调下划线/圆角卡片/聚焦环（ItemsControl 样式待核）；关闭行为可删至 0 再补默认文档目录页签（FP:311-324，WinForms 保底 1 个不删）；tooltip 未移植。
- D.4 FileSearchForm —— **未移植**（WPF 无对应窗体）。
- D.5 BatchRenameForm —— **未移植**（引擎已链接但无 UI）。
- D.6 TransferCenterForm —— **未移植**（队列逻辑层已有，无窗体）。
- D.7 ConflictDialog —— **未移植**（无冲突询问 UI；Ask 回调无人接）。
- D.8 WindowsShellContextMenu/SimpleShellContextMenu —— **未移植**（WPF 无任何调用）。
- D.9 NewItemService —— **待核**：逻辑层应已随 csproj 链接（WPF 侧未发现调用点）。
- D.10 VCS 状态回调的刷新口径 —— **遵循（本轮修复）**：`VcsStatusCache` 事件回来只就地改已显示条目的前缀与画刷（FP:RefreshVcsDecorations→PrepVcs FP:499-516, 813-816），与 WinForms `FileBrowserPanel.OnVcsStatusRefreshed`/`CsvReaderForm.OnVcsStatusRefreshed`（BeginUpdate/EndUpdate + 改 node.Text）一致；以前是 `Repopulate()`：`_items.Clear()`+逐条 Add 让 ListView 整列重建，表现为状态一刷新列表就闪、选中与滚动位置丢失。配套两点：① `Entry` 实现 `INotifyPropertyChanged`（Name/NameBrush 带相等守卫），否则就地改完界面看不到、只能靠重建"顺便"刷新；② 同色共用冻结画刷（FP:BrushOf FP:527-539、RW:BrushOf ReaderWindow.xaml.cs:200-208），每次新建 `SolidColorBrush` 会让绑定判定"值变了"而整列/整树重绘。主题切换同样走这条（FP:OnThemeChanged FP:799），不再整表重扫；`Prep` 拆成 PrepVcs + 图标补算，VCS-only 刷新不碰 Shell 图标。验收：`wxd.files.wpf.TableTests/VcsRefreshTests.cs`（导航后触发 5 次回调，断言无 Reset/Add/Remove、前缀已写入、BrushOf/VcsTextBrush 同参返回同一实例）。**注**：离线像素探针未能复现用户看到的持续闪烁，需实机确认。

---

## E. 版本控制 / 版本比对 / 冲突解决 / 文本比对规则

> 证据缩写（路径基址 [wxd.files.winforms/](file:///D:/work/wxd.files.winforms/wxd.files.winforms/)）：`VCH:`=[VersionControlHelper.cs](file:///D:/work/wxd.files.winforms/wxd.files.winforms/VersionControlHelper.cs)、`VSC:`=[VcsStatusCache.cs](file:///D:/work/wxd.files.winforms/wxd.files.winforms/VcsStatusCache.cs)、`VCF:`=[VersionCompareForm.cs](file:///D:/work/wxd.files.winforms/wxd.files.winforms/VersionCompareForm.cs)、`CRC:`=[ConflictResolveControl.cs](file:///D:/work/wxd.files.winforms/wxd.files.winforms/ConflictResolveControl.cs)、`TCF2:`=[TextCompareForm.cs](file:///D:/work/wxd.files.winforms/wxd.files.winforms/TextCompareForm.cs)、`FDC:`=[FileDataCache.cs](file:///D:/work/wxd.files.winforms/wxd.files.winforms/FileDataCache.cs)、`F1:`=[Form1.cs](file:///D:/work/wxd.files.winforms/wxd.files.winforms/Form1.cs)。

### E.1 VersionControlHelper（探测/解析/导出/更新/清理/resolved）
- E1.1 VCS 探测 —— dir = 传入是目录则取自身，否则 Path.GetDirectoryName；循环向上：当前目录含 `.svn` 目录→Svn；含 `.git`（目录或文件，兼容 worktree/子模块）→Git；父目录为 null 或与当前相同（OrdinalIgnoreCase）即停；无→None。 [VCH:26-44]
- E1.2 VCS 根 —— 同向上算法，marker=.svn/.git，.git 兼认文件；找不到时回退为传入目录或父目录。 [VCH:47-63]
- E1.3 相对路径 —— Path.GetRelativePath(root, filePath) 后把 `\` 全换 `/`。 [VCH:66-72]
- E1.4 svn.exe 查找 —— 依次找 ProgramFiles/ProgramFilesX86 下 TortoiseSVN\bin\svn.exe、SlikSvn\bin\svn.exe、VisualSVN\bin\svn.exe；全无返回字面 `"svn"`。 [VCH:75-96]
- E1.5 svn --version 自检 —— 10s 超时；未启动：ToolMissing→"本功能需要安装 SVN 命令行工具。请安装 TortoiseSVN（安装时需勾选 \"command line client tools\"）或 SlikSVN，并确保 svn.exe 在 PATH 中。"，否则 $"无法启动 SVN 命令行工具（{exe}）：{run.Error}"；超时→$"SVN 命令行工具响应超时（{exe}）。"；exit≠0→$"SVN 命令行工具异常（{exe}）：{run.Error.Trim()}"；DirectoryNotFound→"文件所在目录不存在，文件可能已被移动或删除。"；其它→$"SVN 命令行工具异常：{ex.Message}"。 [VCH:99-128]
- E1.6 git --version 自检 —— 同上逻辑，文案 Git 版："本功能需要安装 Git 命令行工具。请安装 Git for Windows（https://git-scm.com/）并确保 git.exe 在 PATH 中。"、"Git 命令行工具响应超时（git）。"、$"Git 命令行工具异常：{run.Error.Trim()}"。 [VCH:131-156]
- E1.7 svn log —— 先自检；命令 `log --xml -l {maxCount} --non-interactive "{filePath}"`（默认 maxCount=100），WorkingDirectory=VCS 根，UTF-8，60s，禁交互；超时→"SVN log 命令超时（60 秒），已终止。请检查网络或凭据配置。"；exit≠0→$"SVN log 命令执行失败 (exit={code})：{run.Error}"；解析 0 条且 stdout 非空白→"SVN log 解析失败：返回的 XML 无法解析为历史记录。请检查文件路径是否正确。"；Win32Exception→SVN 安装文案；DirectoryNotFound→文件目录不存在文案；其它→$"SVN 历史记录获取失败：{ex.Message}"。 [VCH:159-235]
- E1.8 svn XML 解析 —— XDocument.Parse；逐 `logentry` 取 revision 属性、author、date、msg（Trim）；日期 TryParseExact 依次试 3 种格式 `yyyy-MM-ddTHH:mm:ss.ffffffZ`（6 位微秒）、`yyyy-MM-ddTHH:mm:ss.fffZ`（3 位毫秒）、`yyyy-MM-ddTHH:mm:ssZ`（无小数），Culture=Invariant、AdjustToUniversal|AssumeUniversal；失败兜底 DateTime.TryParse(AdjustToUniversal)，再失败 DateTime.MinValue；HasFileChange=true、Index 自增；整段 XML 异常被吞返回空列表。 [VCH:237-295]
- E1.9 git log —— 先自检；命令 `log --follow --pretty=format:%H|%h|%ai|%an|%s -{maxCount} -- "{relativePath}"`，cwd=根，UTF-8，60s，禁交互；超时→"Git log 命令超时（60 秒），已终止。"；exit≠0→$"Git log 命令执行失败 (exit={code})：{run.Error}"。 [VCH:298-364]
- E1.10 git log 解析 —— 按 `\n`/`\r` 去空拆分；每行 Split('|',5)（限 5 段保 subject 内 |）；不足 5 段跳过；parts[2] 日期 TryParse(InvariantCulture, DateTimeStyles.None) 失败整行跳过（坏行不拖垮整段）；FullRevision=parts[0]、Revision=parts[1]、Author=parts[3]、Message=parts[4]，均 Trim，HasFileChange=true、Index 自增。 [VCH:366-396]
- E1.11 版本导出 —— 先按 vcs 自检；tempFile = Path.Combine(tempDir, $"r{revision 中 /、\ 换为 _}_{fileName}")；SVN：`cat -r {revision} --non-interactive "{filePath}"`；Git：`show "{revision}:{relativePath}"`；RunProcessToFileAsync 120s；未启动→$"无法启动 {SVN|Git} 导出进程：{run.Error}"（ToolMissing 时 $"本功能需要安装 {tool} 命令行工具。"）；超时→$"{tool} 导出超时（120 秒），已终止。"；exit≠0→$"{tool} 导出失败 (exit={code})：{err}"；三类失败均删临时文件；exit=0 即成功，空文件合法不误判。 [VCH:400-508]
- E1.12 进程运行（内存） —— 未禁用交互时设环境 GIT_TERMINAL_PROMPT=0、GCM_INTERACTIVE=Never、GIT_EDITOR=true；stdout/stderr 必须并发 ReadToEndAsync（防管道互锁）；WaitForExitAsync(CTS(timeout))；OperationCanceled→Kill(entireProcessTree:true)、TimedOut=true、ExitCode=-1；超时在 stderr 追加 `命令超时（{timeout/1000} 秒），已终止。`（前面已有内容则先补 \n）。 [VCH:553-633]
- E1.13 进程运行（stdout 直写文件） —— 不设 StandardOutputEncoding（BaseStream 二进制原样），stderr=UTF-8；FileStream(outputFile, Create, Write, FileShare.Read) 接 StandardOutput.BaseStream.CopyToAsync；同环境变量/整树 Kill/超时；拷贝异常在 stderr 追加 `写入导出文件失败：{msg}`；Output 恒为空串。 [VCH:639-728]
- E1.14 svn update 参数 —— $"update \"{Path.TrimEndingDirectorySeparator(directory)}\" --non-interactive"（去尾部 `\` 防 argv 转义）。 [VCH:733-734]
- E1.15 冲突行解析 —— 对 stdout+\n+stderr 按 \n/\r 去空拆分，命中即收：TrimStart 后 StartsWith("C ", Ordinal 大小写敏感)｜StartsWith("CONFLICT", 忽略大小写)｜Contains("Conflict discovered", 忽略大小写)｜Contains("Automatic merge failed", 忽略大小写)｜StartsWith("Summary of conflicts", 忽略大小写)；只认这 5 类，防 "no conflicts" 误报；列表顺序 = 原输出顺序。 [VCH:740-750]
- E1.16 更新 —— 目录空/不存在→"指定的目录不存在。"；SVN：svn update，outputEncoding=936，120s；未启动→$"无法启动 SVN 进程（{exe}）：{run.Error}"；Git：`pull --no-edit`，cwd=目录，180s；未启动→$"无法启动 Git 进程：{run.Error}"；其它 vcs→"不支持的版本控制类型。"；超时→"SVN 更新超时（120 秒），已终止。请检查网络或凭据配置。"/"Git 更新超时（180 秒），已终止。请检查网络或凭据配置。"；ConflictLines=ParseConflictLines(Output+\n+Error)；Win32Exception→安装文案、DirectoryNotFound→"目录不存在，可能已被移动或删除。"、其它→$"更新操作异常：{ex.Message}"。 [VCH:756-836]
- E1.17 清理 —— 目录校验同上；SVN：`cleanup "{root}" --non-interactive`，936，120s；Git：`gc --prune=now`，cwd=root，180s；超时→"SVN 清理超时（120 秒），已终止。"/"Git 清理超时（180 秒），已终止。"；其它→$"清理操作异常：{ex.Message}"；不做冲突解析。 [VCH:841-921]
- E1.18 resolved —— SVN：`resolved "{filePath}" --non-interactive`，10s；Git：`add "{filePath}"`，cwd=根，10s；同步阻塞执行，一切异常吞掉。 [VCH:924-948]

### E.2 VcsStatusCache（状态枚举/缓存/颜色）
- E2.1 枚举 —— 8 值：Normal(0)/Modified/Added/Deleted/Conflicted/Untracked/Ignored/Unknown。 [VSC:14-24]
- E2.2 快照过期 —— IsStale = !IsRefreshing && (UtcNow-LastRefreshTime).TotalSeconds > 30；FileStatuses 的 key 是纯文件名（OrdinalIgnoreCase），不含路径。 [VSC:35-44]
- E2.3 获取与 LRU —— GetOrRefresh：key 统一 ToLowerInvariant；命中且未过期→刷新访问时间直接返回；否则 EnsureRefresh 后返回旧值（无旧值给 IsRefreshing=true 的空快照）；上限 100 目录，超出按 _accessOrder 升序淘汰最旧 (count-100) 个。 [VSC:120-140, 302-317]
- E2.4 刷新去重 —— EnsureRefresh：任务运行中复用；已完成未清理的移除重建（防新订阅者错过事件）；TryAdd 失败丢弃；ContinueWith ExecuteSynchronously 清理任务字典。 [VSC:149-180]
- E2.5 刷新流程 —— DetectVcs=None→清空状态/RepoRoot=""、VcsType=None、记 LastRefreshTime、IsRefreshing=false、发事件返回；否则取根后 git 或 svn 状态；异常→ErrorMessage=$"刷新 VCS 状态失败: {ex.Message}" 且仍记时间；成功/失败均末尾 NotifyStatusRefreshed。 [VSC:182-226]
- E2.6 事件派发 —— 锁下快照 listener 列表，逐个 try listener(null, status)，单监听器异常被吞；AddListener 去重。 [VSC:85-117]
- E2.7 冲突探测 —— HasAnyConflictedFiles：root=TrimEnd('\\').ToLowerInvariant，遍历缓存，key StartsWith(root, OrdinalIgnoreCase) 的目录内任一文件状态为 Conflicted 即 true。 [VSC:232-248]
- E2.8 单文件状态 —— GetFileStatus：从文件目录向上找缓存；命中且含该文件名→返回状态；命中但不含→直接返回 Normal（不再向上）；无缓存→Normal。 [VSC:255-281]
- E2.9 Invalidate —— 只把 LastRefreshTime 置 DateTime.MinValue，不删缓存；下次 GetOrRefresh 返回旧数据并后台刷新。 [VSC:288-294]
- E2.10 状态前缀 —— Modified"✏️ "、Added"➕ "、Deleted"➖ "、Conflicted"⚠️ "、Untracked"🆕 "，其余空串。 [VSC:322-333]
- E2.11 状态颜色 —— Modified(66,133,244)、Added(52,168,83)、Deleted(197,197,197)、Conflicted(234,67,53)、Untracked(154,160,166)，其余 Black。 [VSC:336-347]
- E2.12 Git 状态 —— `-c core.quotepath=false status --porcelain -u .`，cwd=目录，30s；行<3 跳过；xy=前2字符，path=第3字符起 TrimEnd('\r')；R/C 行取 LastIndexOf(" -> ")+4 之后为新路径；仅直接子文件（fileName==path 换 / 为 \ 时）入集；判定顺序：xy=="??"→Untracked，=="!!"→Ignored，工作或暂存位=='U' 或 xy∈{DD,AA,UU}→Conflicted，M→Modified，A→Added，D→Deleted，暂存位 R/C→Added（重命名/复制新路径按新增），其余 Unknown；同名后者覆盖。 [VSC:355-414]
- E2.13 SVN 状态 —— `status --depth=immediates --non-interactive "{directoryPath}"`，936，30s，不设 WorkingDirectory（避中文目录问题）；行<8 跳过；statusChar=line[0]，path=line[8..].Trim()；path 以 \ 或 / 结尾（目录条目）跳过；映射 M/A/D/C/?/I→Modified/Added/Deleted/Conflicted/Untracked/Ignored，其它 Unknown；不查 File.Exists（信任 SVN 输出）；子目录文件会为该子目录建缓存条目（VcsType=Svn, LastRefreshTime=UtcNow）并写其 FileStatuses，当前目录文件入返回字典。 [VSC:422-499]

### E.3 VersionCompareForm（历史/导出/LRU/ID 对齐/配色/滚动）
- E3.1 构造与临时目录 —— 参数 filePath/vcsType/frozenRows/headerRowIndex/rootDir?/columnVisibility?/uniqueColumnIndex=-1/mappingRowIndex=-1/cache?；columnVisibility 未传时回退 CsvSettings.GetColumnVisibility(dir, relPath)（relPath=filePath 相对 dir 否则文件名）；_tempDir=Path.Combine(GetTempPath(), $"wxd_vcs_diff_{Guid:N}")；FormClosed→递归删临时目录。 [VCF:128-170, 1101-1110]
- E3.2 窗体骨架 —— 标题 $"版本对比 - {文件名} [SVN|Git]"；1400×900、Maximized、CenterScreen；KeyPreview+Escape 关窗。 [VCF:194-208]
- E3.3 历史表 —— 四列 版本号/提交时间/提交人/提交信息（DataPropertyName=列名），FillWeight 15/25/15/45，只读、整行单选、AutoGenerateColumns=false；行值：日期 "yyyy-MM-dd HH:mm"，信息 >80 字取 Substring(0,77)+"..."。 [VCF:356-389, 651-660]
- E3.4 加载时序 —— Shown→置分栏（历史 160、左右各半）→Task.Delay(500)→LoadHistoryAsync；历史空→"该文件没有提交历史记录"；成功→"共 N 条历史记录"并手动选第 0 行（先摘事件防重入）触发 LoadComparisonAsync(0)。 [VCF:340-348, 621-683]
- E3.5 对比侧选择 —— 左=选中条目 FullRevision；右侧永远最新或 selectedIndex==0→revision=""（当前文件）、标签"当前文件 (最新)"；否则 history[selectedIndex-1]，标签 $"r{rev} ({date:yyyy-MM-dd HH:mm})"；同 pair 去重跳过；_isLoading 闸。 [VCF:702-741]
- E3.6 加载流水线 —— RecreateViews（销毁重建 TableBrowserControl，传 RootDir/FrozenRows/HeaderRowIndex/UniqueColumnIndex/MappingRowIndex/SkipAutoLoad/Cache，SetColumnVisibility+DisableColumnManagement）→ShowLoading→Delay(50)→两侧 Task.Run 并行 LoadDataTableAsync→任一侧 null：显示该侧错误（"导出 {label} 失败: {msg}"／"{label} 导出结果为空，未取到版本内容"／"{label} 读取失败: {err}"），清去重标记；兜底文案"版本数据加载失败"；否则 SetDataTable→保存 _leftFullFileData/_rightFullFileData→ComputeDiffAsync→回写 IsDiffRow/DiffType（Deleted/Added/Modified/None）→可用则 BuildAlignedTables→按可见列投影重绑→高亮→diffOnly 筛选→SetupSyncScroll→finally AttachGridToParent+HideLoading。 [VCF:742-930, 935-996]
- E3.7 版本 LRU —— MaxCachedVersions=10；key=revision，空串用 "__CURRENT_FILE__"；命中移到队尾；写满 10 淘汰 accessOrder[0]；锁保护；导出结果交给视图前 CloneFileData。 [VCF:53-60, 1013-1099]
- E3.8 列可见性 —— GetVisibleColsFromVisibility 恒含第 0 列，再收 visibility[i]==true 的列；_columnVisibility 是唯一权威来源。 [VCF:998-1007]
- E3.9 差异计算 —— 清空全部集合；useIdAlign=_chkIdAlign.Checked && DetectIdColumn()；dataStartRow=_frozenRows；后台：ID 模式（IsIdAlignUsable）两侧各建 ID→行 映射（Trim、空/重复取首个、OrdinalIgnoreCase）；并集遍历：左有右无→左 DiffRows+DeletedRows+整行单元格；右有左无→右 DiffRows+AddedRows+整行单元格；双有→逐列 ToString 比较，!= 记两侧差异列；否则行号对齐：maxRows 循环、越界侧值取 null、仅给存在侧记单元格；结束 _diffRowCount=两侧 DiffRows 计数和、_diffComputed=true。 [VCF:1162-1310]
- E3.10 ID 列检测（本窗体）—— _uniqueColumnIndex>=0 用之，否则恒用第 0 列；恒返回 true（无关键词扫描）。 [VCF:1313-1325]
- E3.11 比较器 —— BuildIdComparison：全部 ID 可 int.TryParse→数值比较；否则 OrdinalIgnoreCase；相等再按 Ordinal 细分（"02"vs"2" 只同值不同串不判等）；排序与归并共用同一比较器。 [VCF:1412-1426]
- E3.12 归并 —— MergeOrderedIds 双指针：lp/rp 越界取另一侧；comparison==0 取左值两指针同进；<0 取左；>0 取右。 [VCF:1440-1460]
- E3.13 单元格编码 —— EncodeDiffCell = ((long)row << 16) | col，必须 long（row≥65536 时 int 回绕）；格式不可变更。 [VCF:1466]
- E3.14 ID 行映射与跳过统计 —— BuildIdRowMap：OriginalRowIndex<dataStartRow 不参与；id=Cells[idCol]?.Trim()；空或重复→skipped++ 跳过；map 值=FileTableData 行下标；左右跳过数合计=_idAlignSkippedRows。 [VCF:1472-1486]
- E3.15 回退条件 —— IsIdAlignUsable = useIdAlign && idColumnIndex>=0 && 同时 < 两侧列数；不满足即行号对齐（含补空行逻辑由 BuildAlignedTables 空白行实现）。 [VCF:1492-1493]
- E3.16 对齐表构建 —— 固定行（OriginalRowIndex<dataStartRow）先原样克隆；再按有序 ID 并集：双有→各克隆；仅左→左行 DiffType=Deleted/IsDiffRow=true + 右空白行（OriginalRowIndex=-1、IsDiffRow=false、DiffType=Deleted、IsBlankRow=true、colCount 个空串，行号取对侧数据行 OriginalRowIndex）；仅右镜像（Added）；列名各自复制。 [VCF:1328-1405, 1505-1536]
- E3.17 投影/筛选 —— BuildProjectedFileData：可见列名越界补 $"Col{idx}"；冻结行（0≤OriginalRowIndex<_frozenRows）与空白行恒保留；diffOnly 时丢 !IsDiffRow 行；BuildRowIndexMap 跳过前 _frozenRows 行生成 DGV 行→原始行映射与行属性。 [VCF:1539-1626]
- E3.18 提示文案 —— "对比: {left} ← → {right}  (差异行: {n})"；_idAlignSkippedRows>0 追加 "  (ID对齐跳过N行:空/重复ID,取消勾选看全部)"；错误 ShowError：_lblInfo 变 Danger 色 + BeginInvoke AlertForm("错误")；加载中 "正在加载对比: {left} ← → {right}"、左右头 "旧版本 - {label}"／"新版本 - {label}"、SetDataTable 副标题 "旧版本 {label} | 行数: {n}"。 [VCF:912-916, 602-612, 756-804]
- E3.19 配色 —— 底色全部 Theme.CellTint：差异格(255,200,200)、差异行(255,253,220)、新增行(213,245,227)、删除行(250,219,216)、新增空白(232,250,240)、删除空白(253,235,233)；选中态：差异格(255,170,170)、差异行(250,245,190)、新增(190,235,210)、删除(246,195,190)、新增空白(215,240,228)、删除空白(250,200,196)；中性 Surface/Hover；左侧头 Theme.Signal(200,50,50)、右侧头 Theme.Signal(50,160,50)，头背景 (255,245,245)/(245,255,245)。 [VCF:103-125, 185-188]
- E3.20 单元格染色 —— 空白行按 DiffType 选空白色；Deleted/Added 整行色；Modified/None 行先经行映射取原始行，再经列映射（_leftColToOriginalIndex）把 DGV 列号转原始列号，EncodeDiffCell 命中→差异格色否则差异行色。 [VCF:1640-1726]
- E3.21 同步滚动 —— _syncingScroll 互斥；垂直：源 FirstDisplayedScrollingRowIndex 经 ClampSyncScrollIndex（目标≤0 行或索引<0→null，否则 min(idx, RowCount-1)）钳制写入对侧；水平：直接复制 HorizontalScrollingOffset；两侧双向，先 -= 再 += 防重复。 [VCF:1499-1503, 1729-1794]
- E3.22 STA 加载动画 —— 独立 STA 后台线程 Application.Run(LoadingForm)，主线程先取 Handle/Location/Size 用于居中；父窗体 Enabled=false；HideLoading 恢复 Enabled→BeginInvoke Close→Join(1000)→Dispose；LoadingForm 340×160、TopMost、无边框、ShowInTaskbar=false，标题"正在加载对比数据..."，16ms 定时器（~60FPS），_angle=(_angle+6)%360，画 270° 圆弧（半径 22、线宽 3.5、圆心 56,50、Accent 色），圆角 8 边框。 [VCF:395-597]
- E3.23 三个复选语义 —— "仅显示差异行"默认不勾，切换只 RefreshDiffView（重投影）；"右侧永远显示最新版本"默认不勾，切换重载对比；"ID对齐匹配"默认勾选，切换重载对比且真正决定差异算法（取消勾选→行号对齐）。 [VCF:227-252, 1113-1159, 1177]

### E.4 ConflictResolveControl（三栏/冲突计算/合并/保存/另存/CSV）
- E4.1 构造与临时目录 —— 参数 filePath/vcsType/remoteData/localData/frozenRows/headerRowIndex/rootDir?/uniqueColumnIndex=-1/mappingRowIndex=-1/remoteFileData?/localFileData?/cache?；_tempDir=Path.Combine(GetTempPath(), $"wxd_conflict_{Guid:N}")。 [CRC:127-156]
- E4.2 布局 —— 工具栏高 48：8 键（← 使用远程此行／使用本地此行 →／保存(primary)／另存为...／全部使用远程／全部使用本地／全选远程／全选本地）；横向分栏 300 上下（min 150/150），上半竖分远程|本地（28px 头+表格），头文案"远程版本 (服务器)"红(200,50,50)／"本地版本 (工作区)"绿(50,160,50)，背景 (255,245,245)/(245,255,245)；下半"合并结果 (可编辑)"Accent 头；合并视图 ContextMenuMode.None、SkipAutoLoad、ShowMinimalUI；ToolTip AutoPopDelay=5000/InitialDelay=500/ReshowDelay=100。 [CRC:181-376]
- E4.3 加载编排 —— EnsureViewsCreated（远程/本地 ContextMenuMode.Conflict、SkipAutoLoad、ShowMinimalUI）→ComputeDiffAsync→BuildAlignedTables→SetDataTable（"远程版本 | 行数: N"／"本地版本 | 行数: N"）→行/列映射（跳过前 _frozenRows 行）→ApplyDiffHighlight→InitializeMergedTable→分栏各半→info $"差异行: {a}  |  冲突单元格: {b}  |  提示: 点击远程/本地行头选中行，然后点击工具栏按钮合并"；异常 AlertForm 带 exception。 [CRC:399-485]
- E4.4 冲突计算 —— 后台 Task.Run；清空全部集合含 _remoteNewRowOriginalIndices/_localDeletedRowOriginalIndices；_useIdAlign=DetectIdColumn()；ID 模式：远程独有行→_remoteDiffRows+_remoteNewRowOriginalIndices+整行单元格；本地独有→_localDiffRows+_localDeletedRowOriginalIndices+整行单元格；双有→差异列两侧记，(remoteRow<<16)|c 加入 _conflictCells 仅当列在 remoteDiffCols∩localDiffCols（共同变动的列才是冲突）；行号模式不产生冲突格；单元格键此处用 int (row<<16)|col。 [CRC:489-631]
- E4.5 ID 列识别优先级 —— ① _uniqueColumnIndex>=0 且 < min(两侧列数)→用之；② 两侧均有列→恒用第 0 列；③ 关键词扫描：第 0..min 列，两侧表头行 _headerRowIndex 行该列值 Trim 后 ToLowerInvariant，须都非空、相等且 Contains 任一关键词 {id,编号,序号,key,code,编码}（子串匹配，数组顺序即优先级）→该列；全败→-1/不启用。 [CRC:853-892]
- E4.6 对齐表 —— 文件解析 FileTableData 行数与 DataTable 行数相等则用它（保物理行号），否则按 DataTable 行索引造临时 FileTableData；ID 映射跳过固定行、空/重复静默跳过；SortIds：全部可 int.TryParse→OrderBy(int.Parse) 否则 OrderBy OrdinalIgnoreCase；归并比较器恒为 string.Compare(OrdinalIgnoreCase)（与本窗排序口径不同，与 VersionCompareForm 不同）；三态同 E3.16（远程独有=Added、本地独有=Deleted）。 [CRC:638-778]
- E4.7 同步滚动 —— 垂直只远程↔本地（合并视图行数可能不同，不同步），钳 Math.Min(idx, RowCount-1) 且 RowCount>0；水平三表全同步 HorizontalScrollingOffset；_syncingScroll 互斥。 [CRC:948-1040]
- E4.8 右键（远程/本地）—— 仅 Right 键且行列≥0；空白行、固定行不弹；菜单：使用此单元格（记 _selectedRemoteCell/_selectedLocalCell=(originalRow,colIndex) 并清行选执行）／使用此行（行选={originalRow}、清格选）／分隔／删除此行（红字，DeleteMergedRow）。 [CRC:1043-1170]
- E4.9 右键（合并侧）—— 复制（非空才 Clipboard.SetText）／编辑单元格（CurrentCell=该格+BeginEdit(true)）／分隔／删除行（红字：_mergedTable.Rows.RemoveAt(rowIndex)+RefreshMergedView+info $"已从合并结果中删除行 {rowIndex + 1}"）。 [CRC:1080-1114]
- E4.10 删除行 —— FindMergedRowById 失败→originalRow<合并行数则行号回退，否则 AlertForm "无法在合并结果中找到对应的行。" Warning；成功→删+info $"已从合并结果中删除行 (原始行 {originalRow})"。 [CRC:1172-1196]
- E4.11 选择模型 —— 行头：Ctrl 切换、Shift 从 _selectedRemoteRows.Last() 到当前连续加（首击无历史则只加当前）、无修饰符替换；空白行与固定行点击无效；记 _selectionFromRemote；info $"已选择远程单元格 [行{r}, 列{c}]"／$"已选择远程 {n} 行"（本地同构）；全选按钮只收 ≥_frozenRows 的差异行，info $"已全选远程 {n} 差异行"。 [CRC:1286-1436, 1572-1600]
- E4.12 应用选中 —— 单元格：FindMergedRowById 否则 mergedRow=row 回退，全边界检查后按字符串写入；行集：OrderBy 行号升序，找到 ID→整行覆盖（min 列数）、找不到且行号在范围内→行号覆盖、否则 NewRow 追加；结束后 info "已应用远程版本选择内容到合并结果"／"已应用本地版本选择内容到合并结果"。 [CRC:1439-1554]
- E4.13 全部使用 —— UseAllRemote：_mergedTable=_remoteData.Copy()，info $"已全部使用远程版本 ({n} 行)"；UseAllLocal 镜像。 [CRC:1556-1570]
- E4.14 初始合并策略 —— 基=_localData.Copy()（无本地才取远程）；ID 对齐可用：按 _remoteNewRowOriginalIndices 升序追加远程独有行；否则 _idColumnIndex>=0：按 ID 集合差追加远程独有（追加即入集防重复）；再否则按行号追加远程尾部多出行；随后若 ID 列合法且行数>1 且 0<dataStartRow<行数：固定行不动，数据行 OrderBy(id→int.TryParse? id : int.MaxValue) ThenBy(id 字符串) 重排并 CopyToDataTable；排序异常静默保持原序。 [CRC:1675-1771]
- E4.15 合并侧染色 —— originalRow=e.RowIndex+_frozenRows；冲突格→冲突色；否则远程/本地差异行命中→差异格（merged 黄）或差异行色。 [CRC:1774-1808]
- E4.16 编辑清冲突 —— OnMergedCellEndEdit：_conflictCells.Remove((originalRow<<16)|col)、Invalidate、info "合并结果已手动编辑"；Ctrl+S→SaveMergedResult 且 Handled=true。 [CRC:1810-1828]
- E4.17 保存链 —— 空表→AlertForm "合并结果为空，无法保存。" Warning 拒存；目标存在才做备份；同目录临时文件 $"{原名}.{Guid:N}.tmp{ext}"；SaveFileDirect 失败→IOException("写入临时文件失败")；临时不存在或 Length==0→IOException("写入的临时文件为空")；异常删临时并重抛；ReplaceFileSafely→MarkConflictResolved→_ownerCache.InvalidateFile+NotifyFileSaved→info $"已保存到 {名} ({backupInfo})"（backupInfo="无备份"或"备份: {path}"）→AlertForm "合并结果已保存。\n{backupInfo}" Information→SaveCompleted 事件；catch→AlertForm $"保存失败，原文件未改动：\n{ex.Message}" Error+exception。 [CRC:1831-1895]
- E4.18 备份路径 —— 文件所在目录\.wxd-work\backup\原名_yyyyMMdd_HHmmss.ext.bak（DateTime.Now，先 CreateDirectory）；异常返回 ""。 [CRC:1897-1913]
- E4.19 安全替换 —— 目标不存在→File.Move(temp,target)；有备份→先 File.Replace(temp,target,backup,ignoreMetadataErrors:true)，遇 PlatformNotSupported/IOException/UnauthorizedAccess→File.Copy(target,backup,true) 后 File.Move(temp,target,true)；无备份直接 Move 覆盖。 [CRC:1915-1940]
- E4.20 另存为 —— Title "另存为合并结果"，Filter "CSV 文件 (*.csv)|*.csv|Excel 文件 (*.xlsx)|*.xlsx"，默认名 原名+"_merged.csv"；.csv→SaveFileDirect(file,table,',') 失败 IOException("写入CSV文件失败")；其它→SaveFileDirect(file,table) 失败 IOException("写入Excel文件失败")；成功 info $"已另存为: {path}" + AlertForm "合并结果已另存。"。 [CRC:1947-1981]
- E4.21 CSV 逐字节 —— UTF-8 无 BOM（new UTF8Encoding(false)）、NewLine=CRLF、不写列名；逐格：含分隔符/引号/LF/CR 才加引号并把内部 `"` 翻倍 `""`，否则原样；先写同目录临时文件 {文件名}.{Guid:N}.tmp（CreateNew、FileShare.None），成功后 File.Move(temp, full, overwrite:true)，异常删临时重抛；外层 IOException 重试 3 次、每次 Sleep(300)。 [FDC:494-564]
- E4.22 静态加载 —— LoadDataTableFromFile：不存在→(null,null)；FileDataCache.LoadFileDirect；异常→(null,null)。 [CRC:1983-1994]
- E4.23 冲突配色 —— 冲突格(255,180,180)/选中(255,140,140)、差异格(255,200,200)/(255,170,170)、差异行(255,253,220)/(240,230,180)、新增行(213,245,227)/(190,230,200)、删除行(250,219,216)/(240,200,190)、新增空白(232,250,240)/(210,240,225)、删除空白(253,235,233)/(245,225,220)、合并差异格(255,240,200)/(255,220,180)、合并差异行(255,250,235)、选中远程(180,210,255)、选中本地(180,255,200)，均 Theme.CellTint。 [CRC:94-114]
- E4.24 合并视图行号 —— BuildMergedFileData：本地有 ID→用本地物理行号；远程独有→IsBlankRow=true 使行号列画 "—"；固定行取 _localFileData ?? _remoteFileData 对应索引行号；两者均无文件解析→返回 null 退回视图序号口径。 [CRC:1608-1672]

### E.5 TextCompareForm（入口/路径/模式/选项/配色/竞态）
- E5.1 入口单例 —— Form1 持有 _textCompareForm；已开未释放→还原最小化+Activate；否则新建，FormClosed 置 null，Show(Visible ? this : null)——主窗隐藏（托盘）时不设 Owner。 [F1:590-604]
- E5.2 窗体 —— 1280×780、Min 900×560、标题"文本比对"、CenterScreen、壁纸窗体；Shown 时 _split.SplitterDistance=Max(240, Width/2)、两侧 MinSize=240、NormalizePaneLayout、焦点左输入框。 [TCF2:60-96]
- E5.3 浏览 —— 左/右标题 "选择左侧文件"/"选择右侧文件"；Filter 文本类 txt;csv;json;xml;log;ini;cfg;yaml;yml + 所有文件；InitialDirectory 优先当前框已有文件目录，否则 CsvSettings.TextCompareLastDirectory（非空且存在时）；选定 SetFile。 [TCF2:410-435]
- E5.4 目录记忆与自动比对 —— SetFile 写路径后置 CsvSettings.TextCompareLastDirectory=所选文件目录并 UpdateSortKeysVisibility；两侧文件都存在且 _diff.Count==0（尚未比过）才自动 BeginCompare。 [TCF2:437-451]
- E5.5 拖放 —— 窗体与两网格均 AllowDrop（FileDrop→Copy）；窗体：≥2 个→files[0] 左、files[1] 右；1 个→补空侧（左框 IsNullOrWhiteSpace 则落左）；网格：落拖入侧、取 files[0]。 [TCF2:189-197, 916-943]
- E5.6 触发条件 —— 比对按钮、路径框 Enter（Handled+SuppressKeyPress）、自动比对、排序复选切换（两侧存在时）；_busy 期间一律忽略。 [TCF2:504-516, 134, 461-467]
- E5.7 前置校验 —— 左/右文件不存在→AlertForm "左文件不存在，请先选择。"/"右文件不存在，请先选择。" Warning；>20MB（20L*1024*1024，取两侧最大值）→ShowConfirm $"文件较大（最大 {size/1024/1024} MB），比对可能需要较长时间，是否继续？"，非 Yes 中止。 [TCF2:521-540, 627-636]
- E5.8 模式判定 —— SimpleTableReader.IsTableFile 两侧；不一致→AlertForm "两边文件类型不一致：表格（csv/xlsx/xls）请对表格，文本请对文本。" Warning；一致按表格/文本走 TableDiffEngine/TextDiffEngine。 [TCF2:542-550]
- E5.9 排序选项 —— "对比前按 key 排序"初始 Visible=false；仅两侧都存在且都非表格且扩展名∈{json,yaml,yml} 时可见（BeginCompare 里最终以非表格+可排序为准）；JSON 用 JsonToolEngine.Parse 失败返原文+错误"JSON 解析失败"、成功 Format(sortKeys:true)；YAML 用 YamlKeySorter.TrySort 失败返原文+"YAML 结构暂不支持排序（含锚点/根序列/多文档等）"；排序后统一把 CRLF/CR 归一为 \n 再 Split；两个文件各自独立排序。 [TCF2:142-147, 453-502, 552, 583-591]
- E5.10 竞态闸 —— version=++_compareVersion；每个 await Task.Run 之后 if(version != _compareVersion || IsDisposed) return；catch 与 finally 只在 version==_compareVersion 时弹错/恢复；状态耗时 _compareNote=$" · 用时 {ms} ms"，排序成功追加 " · 已按 key 排序"，失败追加 " · key 排序失败："+错误。 [TCF2:554-624]
- E5.11 列结构 —— 文本：行号(64 宽、min 48、右对齐、Mono、Muted、不可调宽)+内容(Fill、min 120、Mono)；表格：行号+列名 A/B/C…（Excel 口径 A..Z..AA..），宽 96/min 60，最后一列 Fill min 96；网格 ReadOnly、CellSelect、EditProgrammatically、RowHeadersVisible=false、AutoGenerateColumns=false、表头禁调高；绑定后两侧滚回第 0 行。 [TCF2:244-340, 665-693]
- E5.12 视图配色 —— 文本：修改→CellTint(255,238,170)；删除→左(255,200,200)/右(242,242,242)；新增→左(242,242,242)/右(200,238,200)；选中底色恒 CellTint(210,220,235)；对侧无该行时内容列 ForeColor=Muted。表格：修改只染 DiffColumns 内单元格 (255,200,200)；增/删整行同文本四色；行号列不染色（e.ColumnIndex<=0 直接返回）；该侧无行→整行 ForeColor=Muted。 [TCF2:822-892]
- E5.13 同步滚动 —— _syncingScroll 互斥；任一侧 Scroll 事件（不区分方向）把源 FirstDisplayedScrollingRowIndex 写入对侧，仅当 row>=0 && row<目标行数 && 与目标当前值不同；InvalidOperationException 吞掉；两侧行数天然一致（共用同一份 diff 结果）。 [TCF2:896-914]
- E5.14 状态栏文案 —— 文本：无差异→"两文件内容一致"+note（未比过→"选择左右两个文件后点「比对」"）；否则 "左 {n} 行 · 右 {n} 行 · 修改 {n} · 新增 {n} · 删除 {n}"（勾选时加 " · 仅显示差异 {n} 行"）+note；表格：空→"两边都是空表"+note；否则 "表格比对 · 左 {n} 行 × {c} 列 · 右 {n} 行 × {c} 列 · 修改 {n} 行（{n} 处单元格） · 新增 {n} 行 · 删除 {n} 行"（同勾选项）+note；计数基于全量 diff（非筛选后），左右行数为读入行数。 [TCF2:728-820]
- E5.15 其它 —— SetBusy 禁 5 控件+WaitCursor，文本过程状态 "正在读取并比对…"/表格 "正在读取并比对表格…"；标题 "左：{文件名}（表格）" 表格模式加后缀；表格模式不认表头/冻结行；比对按钮禁用状态不影响拖放换文件。 [TCF2:638-655]

**WPF 对照（§E）**：**全部未移植**。wxd.files.wpf 下不存在 VersionCompareForm/ConflictResolveControl/TextCompareForm/ConflictDialog/VcsStatusCache/VersionControlHelper 同名文件（grep 无结果）；[MainWindow.xaml.cs:185](file:///D:/work/wxd.files.wpf/MainWindow.xaml.cs) 仅有 "文本比对窗口（WPF 版）待接入" 占位 Toast，与对照表「## 4」缺口结论一致。（逻辑层 VCH/VSC/FDC 随 csproj 链接可用，缺的是全部 UI 窗体与三栏/双栏对比交互。）

---

## F. 工具箱规则

> 证据路径基址 [wxd.files.winforms/](file:///D:/work/wxd.files.winforms/wxd.files.winforms/)。缩写：`ToolboxForm`/`ToolPanelBase`/`ThemeControls`/`JsonToolPanel`/`JsonToolEngine`/`HttpToolPanel`/`HttpToolEngine`/`TimeToolPanel`/`TimeToolEngine`/`EncodingToolPanel`/`EncodingToolEngine`/`HashToolEngine`/`CronToolPanel`/`CronToolEngine`/`CronBuilderControl`/`YamlToolPanel`/`YamlToolEngine`/`YamlKeySorter`/`TextFileReader`/`AtomicFileWriter` 均对应同名 .cs。`skills\Toolbox.md` 与源码冲突处均以源码为准（见各组「冲突标注」）。各规则括号内「对应编号」为对照表 §5 主编号。

### F.1 窗体与页签骨架（对应编号 1、2、46）
- F1.1 窗口尺寸 —— ClientSize=1320×820，MinimumSize=1000×620，Text=「工具箱」，StartPosition=CenterScreen，KeyPreview=true，Font=Theme.Body，Icon=WindowIcons.Reader。[ToolboxForm.cs:33-39]
- F1.2 单例 —— Form1 持有 `_toolboxForm`；已存在且未释放则 Normal+Activate，否则 new+Show(Visible?this:null)，FormClosed 时置空。[Form1.cs:608-620]
- F1.3 页签控件 —— Dock=Fill，ItemSize=(160, Theme.P.ButtonHeight+8)，SizeMode=Fixed，Multiline=true，Padding=(12,4)，DrawMode=OwnerDrawFixed，BackColor=Theme.P.Window。[ToolboxForm.cs:47-56]
- F1.4 页签顺序 —— JSON → YAML → 时间戳 → 编码 → HTTP → Cron；每页内容 Dock=Fill，TabPage.Padding=0，BackColor=Window。[ToolboxForm.cs:58-79]
- F1.5 自绘规则 —— 每格先铺 Window 底色（盖 2px 缝）；圆角矩形 inset(2,2,4,2)，选中时底边再下探 2px；radius=Theme.P.Radius+2；选中填充 Accent/边框 Accent，未选中填充 Selection/边框 Border（1f 笔宽）；文字区 (+8,+2,宽-16,高-4)，选中 Theme.BodyBold 否则 Theme.Body，居中+EndEllipsis。[ToolboxForm.cs:106-145]
- F1.6 JSON 标题联动 —— `_jsonPage.Text = _json.TabCaption` 后 `_tabs.Invalidate()`；CaptionChanged 事件驱动。[ToolboxForm.cs:27,81-86]
- F1.7 关闭拦截 —— FormClosing 时 `_json.ConfirmClose()` 为 false 则 e.Cancel=true。[ToolboxForm.cs:147-150]
- F1.8 不持久化 —— ToolboxForm 全文无设置读写；窗口位置/尺寸/当前页签/面板状态均不落盘。[ToolboxForm.cs:全文]
- F1.9 冲突标注 —— Toolbox.md 未写页签 ItemSize 的公式（160 宽、ButtonHeight+8 高）与选中态 2px 下探，此处补自源码。

### F.2 面板骨架（对应编号 3）
- P1.1 顶部工具条 —— FlowLayoutPanel（GlassFlowPanel），Dock=Top，Height=46，LeftToRight，WrapContents=false，AutoScroll=true（横向滚动不裁按钮），Padding=(Margin,9,0,0)，BackColor=Chrome。[ToolPanelBase.cs:16,25-31]
- P1.2 底部状态栏 —— Label，Dock=Bottom，Height=26，TextAlign=MiddleLeft，Padding=(Margin,0,0,0)，Font=Theme.Caption，BackColor=Transparent，ForeColor=Muted。[ToolPanelBase.cs:17,33-39]
- P1.3 挂载顺序 —— FinishChrome(content)：先 Add(content) 再 Add(Top) 最后 Add(Status)，保证 顶→内容→底 贴边。[ToolPanelBase.cs:46-52]
- P1.4 按钮工厂 AddButton —— ThemeButton，Font=Body，Margin=(0,0,Gap,Gap)（底留一行距供换行工具条），Size=(ThemeButton.FitWidth(text), ThemeMetrics.RowH)，BackColor=Chrome，primary 透传。[ToolPanelBase.cs:54-70]
- P1.5 输入框工厂 AddField —— Size=(width, RowH)，Margin=(0,0,Gap,Gap)，Placeholder=placeholder。[ToolPanelBase.cs:72-82]
- P1.6 复选工厂 AddCheckBox —— AutoSize=true，Margin=(0,5,Gap,0)。[ToolPanelBase.cs:84-95]
- P1.7 只读编辑器工厂 MakeEditor —— Multiline，ScrollBars=Both，WordWrap=false，AcceptsTab=true，BorderStyle=None，Font=Theme.Mono，ReadOnly=参数（默认 false），HideSelection=false，BackColor=Surface，ForeColor=Text。[ToolPanelBase.cs:140-155]
- P1.8 复制三态 —— 空/null→状态栏「没有可复制的内容」红；成功→「已复制到剪贴板（{text.Length} 字符）」；异常→「复制失败：{ex.Message}」红。[ToolPanelBase.cs:164-181]
- P1.9 状态栏错误色 —— SetStatus(text,error)：error 时 ForeColor=Theme.P.Danger 否则 Muted。[ToolPanelBase.cs:134-138]
- P1.10 主题尺寸常量 —— ThemeMetrics：Margin=10、Gap=6、Group=14、RowPad=8、RowH=Theme.P.ButtonHeight（按皮肤 24 或 26）。[ThemeControls.cs:1220-1235]

### F.3 JSON 面板（对应编号 4–13）
- J1.1 工具条 —— Height=46，按钮顺序：打开文件… / 保存 / 另存为… / 格式化 / 压缩 / key 排序 / 全部展开 / 全部折叠 / 复制结果；搜索框宽 210、占位「搜索 key / 值」、左边距 Group(14)；随后 上一个 / 下一个。[JsonToolPanel.cs:88-127]
- J1.2 打开过滤 —— OpenFileDialog：Title「打开 JSON 文件」、CheckFileExists=true、Filter「JSON 文件 (*.json;*.jsonc)|*.json;*.jsonc|所有文件 (*.*)|*.*」。[JsonToolPanel.cs:280-287]
- J1.3 拖放 —— 面板/文本框/树均 AllowDrop；DragEnter 仅 FileDrop 给 Copy；Drop 取第一个文件 LoadFile。[JsonToolPanel.cs:84-86,136-138,151-153,730-741]
- J1.4 防抖 —— _parseTimer.Interval=400ms；TextChanged 时 MarkDirty+重启定时器；Tick 停表并 ParseAndRender；程序改文本必须置 _suppressTextChanged。[JsonToolPanel.cs:174-179,397-403]
- J1.5 打开流程 —— 有脏且路径不同（OrdinalIgnoreCase 比较）先确认「当前文件有未保存的修改，打开新文件会丢失，是否继续？」（标题「JSON 工具」）；读取用 TextFileReader.ReadAllText，编码取 DetectEncoding；含注释→显示原文+「已打开 {文件名} · 含注释，未自动格式化」，否则 Format(root)+「已打开 {文件名} · 已格式化」；打开不标脏（suppressChanged+_dirty=false）；解析失败→原文+树按失败渲染；IO 异常→「读取失败：{msg}」红。[JsonToolPanel.cs:293-337]
- J1.6 保存 —— 无 _currentPath 转 SaveAs；否则 WriteToFile(path, _currentEncoding ?? UTF8(无 BOM))，即沿用打开时的编码（含 BOM）。[JsonToolPanel.cs:345-353]
- J1.7 另存为 —— Title「保存 JSON」、Filter「JSON 文件 (*.json)|*.json|所有文件 (*.*)|*.*」、FileName 无档时「untitled.json」、InitialDirectory 取当前目录；新文件统一 UTF-8 无 BOM。[JsonToolPanel.cs:355-369]
- J1.8 原子写与文案 —— AtomicFileWriter.TryWriteAllText 失败→「保存失败（没有写权限或文件被占用）：{error}」红；成功→更新 path/encoding、_dirty=false、状态栏「已保存：{path}」。[JsonToolPanel.cs:371-385]
- J1.9 关闭确认 —— ConfirmClose：脏时弹「JSON 页签有未保存的修改，关闭后丢失。确定关闭吗？」（Warning，标题「JSON 工具」）。[JsonToolPanel.cs:387-395]
- J1.10 标题公式 —— `"JSON" + (path==null ? "" : " · " + 文件名) + (dirty ? " *" : "")`；与缓存值相同不重复发事件。[JsonToolPanel.cs:412-420]
- J1.11 JSONC 保护 —— _hasComments=ContainsComments(text)；打开时不自动格式化；格式化/压缩/key 排序前统一弹「当前 JSON 包含注释，此操作会移除注释，是否继续？」取消即不动。[JsonToolPanel.cs:309-319,544-556]
- J1.12 三变换 —— 格式化→Format(root) 文案「已格式化」；压缩→Minify(root)「已压缩为一行」；key 排序→Format(SortKeys(root))「已按 key 排序（递归）」；变换结果与原文 Ordinal 相等时只 ParseAndRender 不标脏，否则 SetSourceText+MarkDirty+ParseAndRender。[JsonToolPanel.cs:531-569]
- J1.13 状态栏计数 —— 成功：「解析成功 · {CountNodes} 个节点」或「{successMessage} · {n} 个节点」；NormalizedKeys 时追加「 · 已为数字 key 补引号」；失败→树清空+红字错误。[JsonToolPanel.cs:437-464]
- J1.14 树渲染 —— 树：ShowLines/PlusMinus/RootLines、ItemHeight=22、HideSelection=false、Font=Mono；根标签 `"$ " + Preview(root)`；对象子节点 `"key": 预览`（key 经 JsonValue.Create(key).ToJsonString 加引号转义）；数组子节点 `[i]: 预览`；对象预览 `{ } (n)`、数组 `[ ] (n)`（n>0 才带）、null→`null`；字符串/标量预览 ToJsonString(UnsafeRelaxedJsonEscaping)，长度>80 截为前 77 字符+「…」；仅根 Expand()。[JsonToolPanel.cs:142-153,466-527]
- J1.15 展开/折叠 —— 全量递归 Expand()/Collapse()，BeginUpdate/EndUpdate 包裹。[JsonToolPanel.cs:590-611]
- J1.16 搜索 —— 搜索框 Enter 触发（Shift+Enter 反向）；term 变化才重建匹配集合；匹配=node.Text.IndexOf(term, OrdinalIgnoreCase)>=0，命中 ForeColor=Theme.P.Danger；无命中→「未找到“{term}”」红；索引双向回绕 `(i±1+m)%m`；当前命中 ExpandAncestors+SelectedNode+EnsureVisible；状态栏「搜索“{term}”：第 {i}/{m} 处」；空 term→ClearSearch+「搜索已清除」；每次 ParseAndRender 清空匹配集合。[JsonToolPanel.cs:437-444,615-700]
- J1.17 冲突标注 —— Toolbox.md:60 写「状态栏显示"第 n/m 处"」，源码实际是 `搜索“{term}”：第 {i}/{m} 处`；Toolbox.md:53 写「对象子节点 "key": 值或 { } (n)」，源码空对象为 `{ }` 不带 (0)。[JsonToolPanel.cs:516-518,654]
- J1.18 快捷键 —— ProcessCmdKey：Ctrl+O 打开、Ctrl+S 保存、Ctrl+F 聚焦搜索框并全选、F3 下个、Shift+F3 上个。[JsonToolPanel.cs:704-728]
- J1.19 分栏 —— SafeSplitContainer 纵向、SplitterWidth=6；min=Math.Min(240, Math.Max(25, (width-splitter)/3))；distance=Clamp(width/2, min, width-min)；Panel1/Panel2MinSize=min；SizeChanged 与 Load 时重算，InvalidOperationException 吞掉；宽度<120 不处理。[JsonToolPanel.cs:155-222]

### F.4 JSON 引擎（对应编号 7–9）
- JE1.1 解析选项 —— AllowTrailingCommas=true、CommentHandling=Skip；格式化 WriteIndented=true、IndentSize=2、Encoder=UnsafeRelaxedJsonEscaping；压缩 WriteIndented=false 同 Encoder。[JsonToolEngine.cs:28-45]
- JE1.2 宽松解析 —— 空白→「内容为空」；JsonNode.Parse 失败→QuoteNonStringKeys 给对象里未加引号 key 补引号（字符串/注释/数组不受影响），changed=false 报原始错误；补后仍失败仍报原始错误（行列对应原文）。[JsonToolEngine.cs:47-75,88-149]
- JE1.3 错误文案 —— `JSON 语法错误（第 {LineNumber+1} 行，第 {BytePositionInLine+1} 列）：{ex.Message}`。[JsonToolEngine.cs:77-86]
- JE1.4 注释检测 —— ContainsComments 跳过字符串内容，见 `//` 或 `/*` 即 true。[JsonToolEngine.cs:331-353]
- JE1.5 key 排序 —— 递归：JsonObject 按 key StringComparer.Ordinal 升序重排（区分大小写），数组元素顺序不变，值 DeepClone；顶层 null 格式化输出「null」。[JsonToolEngine.cs:292-325]
- JE1.6 节点计数 —— CountNodes：每个节点计 1（含 null 计 1），递归求和。[JsonToolEngine.cs:355-376]

### F.5 HTTP 面板与引擎（对应编号 14–25）
- H1.1 顶部控件 —— 顺序：方法下拉（86 宽，GET/POST/PUT/DELETE，SelectedIndex=0）→ URL 输入框（400 宽，占位 https://example.com/api）→ Label「次数」+ 输入框（44 宽，默认文本 "1"）→ Label「线程」+ 输入框（44 宽，"1"）→ 发送（primary）→ 格式化响应 → 复制结果。[HttpToolPanel.cs:108-155]
- H1.2 Body 单选 —— 仅 POST/PUT 显示：none / application/json / x-www-form-urlencoded / multipart/form-data 四 RadioButton（Margin(0,4,14,0)），默认 index 3=multipart；CheckedChanged→UpdateBodyEditor；GET/DELETE 整行收起（RowStyles[1].Height=0）。[HttpToolPanel.cs:121-148,489-500]
- H1.3 none 提示 —— 居中：「none：无请求体。请求头里手写 Content-Type 时，参数会按原样 k=v&k=v 组体（游戏服手写解析用）」；选中 none 时隐藏网格显示此提示。[HttpToolPanel.cs:187-196]
- H1.4 五页签 —— 参数 (Params) / 请求头 (Headers) / 响应 / 请求 / 响应头；ItemSize=(132,26)、Padding=(6,2)、OwnerDrawFixed、圆角块绘制与主窗体同参数；发送流程不切换 SelectedIndex。[HttpToolPanel.cs:165-277]
- H1.5 参数页 —— 三行：22 高提示「参数（GET / DELETE 拼到 URL；POST / PUT 按下方类型组请求体）」+ 30 高单选行 + 100% 网格。[HttpToolPanel.cs:174-197]
- H1.6 请求头页 —— 提示行「请求头（键、值可下拉选择，也可自定义）」+「编码」+ 编码下拉（76 宽，UTF-8/GBK/GB18030，默认 UTF-8）。[HttpToolPanel.cs:150-151,199-219]
- H1.7 请求页 —— 行高 38/22/110/22/100%：请求行（只读编辑器）+ 提示「发送的请求头（Content-Type 为实际发送值，multipart 含 boundary）」+ 只读头网格 + 「请求体」+ 只读体编辑器。[HttpToolPanel.cs:237-257]
- H1.8 响应头页 —— 22 高状态行 + 100% 只读网格。[HttpToolPanel.cs:259-266]
- H1.9 网格工厂 —— RowHeadersVisible、RowHeadersWidth=24、AllowUserToDeleteRows、Fill 模式；AllowUserToAddRows 先 false→ColumnCount=2（键 FillWeight 35/值 65，HeaderText 键/值）→换 CellTemplate→再 true；点行头选中整行后 Del 删整行（IsNewRow 除外），否则 Del 清单元格。[HttpToolPanel.cs:551-591]
- H1.10 下拉单元格 —— DropDown 风格+AutoCompleteMode.Suggest+ListItems；GotFocus 一次性 200ms 定时器后若 Focused&&!DroppedDown&&Items>0 自动展开；键列候选=CommonHeaderKeys 共 17 个（Accept、Accept-Encoding、Accept-Language、Authorization、Cache-Control、Connection、Content-Encoding、Content-Length、Content-Type、Cookie、Host、If-None-Match、Origin、Referer、User-Agent、X-Forwarded-For、X-Requested-With）；值列按当前行键（Trim 后 OrdinalIgnoreCase）给：Content-Type→multipart/form-data,application/x-www-form-urlencoded,application/json,text/plain,application/xml；User-Agent→Mozilla/5.0 (Windows NT 10.0; Win64; x64),PostmanRuntime/7.42.0；Accept→*/*,application/json,text/html；Accept-Language→zh-CN,en-US；Accept-Encoding→gzip, deflate,identity。[HttpToolPanel.cs:38-54,606-724]
- H1.11 读网格 —— ReadPairs：跳过 IsNewRow；键 Trim，空键整行忽略；值原样取。[HttpToolPanel.cs:752-763]
- H1.12 发送前检查 —— URL 空→「请先填 URL」红；_sending→「上一个请求还在进行…」红。[HttpToolPanel.cs:765-777]
- H1.13 方法分流 —— method=选中或 "GET"；radioCt=BodyTypeValues[index]；manualCt=请求头首个 Content-Type（OrdinalIgnoreCase）值 Trim；wantBody=isBodyMethod && pairs.Count>0 && (radioCt 或 manualCt 非空)；assembleCt=radioCt 优先；GET/DELETE 且有参数→url=BuildUrl(url,pairs)（已有 ? 用 & 续接）。[HttpToolPanel.cs:779-827, HttpToolEngine.cs:25-29]
- H1.14 组装 —— multipart（Contains "multipart"）：boundary=`"----wxd" + Guid.NewGuid().ToString("N")`，用同一边界先 ReadAsStringAsync 出预览，发送时重建 MultipartFormDataContent 保证预览=实际发送，sentContentType=Content.Headers.ContentType；urlencoded→BuildFormBody(pairs, encoding)；json→BuildJsonBody（JsonObject 保序、同名后者覆盖、值全按字符串）；其余→BuildRawBody（k=v&k=v 原样不转义）；非 multipart 的 sentContentType=手写 CT 优先否则单选值；multipart 每个字段一个 StringContent(kv.Value, encoding)。[HttpToolPanel.cs:799-823, HttpToolEngine.cs:31-46]
- H1.15 请求构造 —— 每请求独立 HttpRequestMessage；multipart 重建内容；bodyText 用 ByteArrayContent(encoding.GetBytes)+TryAddWithoutValidation Content-Type；其余请求头 TryAddWithoutValidation 透传（跳过 Content-Type，无请求体时不发）。[HttpToolPanel.cs:829-853]
- H1.16 边界夹紧 —— count=ParseBounded(text,1,1,500)（非数字回退 1）；threads=Clamp(ParseBounded(text,1,1,64),1,count)。[HttpToolPanel.cs:855-856,967-971]
- H1.17 单次 —— Stopwatch+SendAsync(ResponseHeadersRead)+ReadAsByteArrayAsync；charset=ResolveCharset；请求视图=FillRequestView(method,url,headerPairs,sentContentType,bodyPreview)；响应视图=FillResponseView；正文=DecodeBody ?? 「(二进制响应，未显示)」；状态栏 `HTTP {code} {ReasonPhrase} · {ms} ms · {bytes:N0} 字节`，code>=400 红。[HttpToolPanel.cs:863-880]
- H1.18 压测 —— 线程 t 认领 i=t,t+threads,…；latencies 按下标写；失败 Interlocked 计数并记录 firstError；结束时请求/响应头页显示最后一次成功响应；汇总：`总请求 {count} · 线程 {threads} · 成功 {ok} / 失败 {fail}`+`总耗时 {seconds:F2} 秒 · QPS ≈ {qps:F1}`+`平均 {avg:N0} ms · 最快 {min:N0} ms · 最慢 {max:N0} ms`（+`首个错误：{err}`）；无任何响应头→「全部请求失败，没有响应头可显示」；状态栏 `{count} 次 / {threads} 线程 · 成功 {ok} 失败 {fail} · QPS ≈ {qps:F1}`，ok==0 才红。[HttpToolPanel.cs:882-949]
- H1.19 超时与释放 —— HttpClient 单例：AutomaticDecompression=GZip|Deflate（自动 Accept-Encoding+透明解压），Timeout=30s；TaskCanceledException→「请求超时（30 秒）」红；其余→「请求失败：{msg}」红；finally 恢复按钮。[HttpToolPanel.cs:31-36,952-964]
- H1.20 格式化响应 —— 空→「还没有响应内容」红；JsonNode.Parse 成功→WriteIndented+宽松转义重写+「响应 JSON 已格式化」；失败→「响应不是 JSON，保持原样」红。[HttpToolPanel.cs:1166-1190]
- H1.21 存档路径与容错 —— `AppContext.BaseDirectory\.wxd-work\http-requests.json`（异常回退 `%TEMP%\wxd-http-requests.json`）；加载失败先 Copy 为 `{file}.bad` 再当空表；保存=Directory.CreateDirectory+写 `{file}.tmp`+File.Move(overwrite)，失败→「保存失败：{msg}」红。[HttpToolPanel.cs:973-1001,1123-1139]
- H1.22 回读映射 —— 方法不在四值内回退 GET；POST/PUT 行取 BodyParams ?? Params（旧档无 BodyParams 时 Params 即请求体）；ContentType==null（旧档）→按 BodyFormat（"Form"→urlencoded 否则 json，GET 类为 ""）；非空 CT 按 contains multipart/urlencoded/json 定单选（3/2/1/0），radioIndex==0 且 CT 非空→补一行 Content-Type 请求头；Count/Threads 回填。[HttpToolPanel.cs:1025-1056]
- H1.23 保存档 —— 名称空→「先在左侧名称框里输入一个名称再保存」红；contentType=手写 CT 优先否则单选值（none 存 ""）；BodyFormat=urlencoded?"Form":"JSON"；同名覆盖；成功→「已覆盖 {name}」/「已保存 {name}」；删除未选中→「先在左侧列表里选中要删除的请求」红，成功→「已删除 {name}」；点列表项→ApplySaved+「已加载 {name}」。[HttpToolPanel.cs:1016-1121]
- H1.24 请求/响应视图文案 —— FillRequestView：`{method} {url}`；头网格=用户头（去 Content-Type）+（body!=null 且 CT 非空时补 Content-Type 行）；体=body ?? ""；FillResponseView：`HTTP {code} {reason} · {ms} ms · {bytes:N0} 字节 · {charset}`，响应头+内容头以 "; " 合并值逐行填。[HttpToolPanel.cs:1141-1164]
- H1.25 引擎编码 —— 静态构造注册 CodePagesEncodingProvider；GetEncoding 空名回退 UTF-8；ResolveCharset/DecodeBody：charset 命中用 charset 否则面板编码；data 空→""；media 以 image//audio//video/ 开头或含 octet-stream→null；charset 提取 `charset=` 到 `;`，Trim+去引号。[HttpToolEngine.cs:18-22,48-89]
- H1.26 URL 编码 —— 查询串用 Uri.EscapeDataString；form 体逐字节：a-z/A-Z/0-9/-/_/./~ 原样，其余 `%XX` 大写；同名键保留多份。[HttpToolEngine.cs:25-29,40-42,91-107]
- H1.27 SavedHttpRequest 字段 —— Name="" / Method="GET" / Url="" / ContentType(string?, 旧档 null) / BodyFormat="JSON" / Params=string[][] 默认空 / BodyParams=string[][]? 默认 null / Headers=string[][] 默认空 / Count=1 / Threads=1；序列化 WriteIndented+宽松转义，反序列化失败返回空列表。[HttpToolEngine.cs:109-135]

### F.6 时间戳（对应编号 26–29）
- T1.1 布局尺寸 —— HeaderRowH=24、DataRowH=32、当前区 64、时间戳区 132、日期时间区 100；根四行+100% 报告区。[TimeToolPanel.cs:14-18,56-74]
- T1.2 当前时间 —— 标签 `当前本地时间  {yyyy-MM-dd HH:mm:ss}  (UTC±hh:mm)`；同排三个只读框 秒(120)/毫秒(150)/纳秒(200)，居中，TabStop=false；纳秒由 TryToUnixTime(Nanoseconds) 计算，失败显示「超出范围」。[TimeToolPanel.cs:38-40,405-417]
- T1.3 计时器 —— Interval=1000ms；VisibleChanged→UpdateClock：可见才 Start，不可见 Stop；变可见立即刷一次；Disposed 时 Dispose。[TimeToolPanel.cs:79-87,398-403]
- T1.4 三档单位 —— UI 三行固定为 秒/毫秒/纳秒（非微秒），占位「如 1700000000」「如 1700000000123」「如 1700000000123456789」；列宽 52/260/82/100%；每行「转换」按钮+回车触发；单位按行显式传参不猜位数。[TimeToolPanel.cs:20-25,128-164,265-285]
- T1.5 输入失配清空 —— 输入框 TextChanged 即把输入/结果 ForeColor 还原 Text 并清空结果文本。[TimeToolPanel.cs:272-277]
- T1.6 时间戳→时间 —— 失败：输入/结果 Danger 红、结果「转换失败」、状态栏引擎错误；成功：秒/毫秒格式 `yyyy-MM-dd HH:mm:ss.fff`，纳秒 `yyyy-MM-dd HH:mm:ss.fffffff`，末尾拼 `  (UTC±hh:mm)`；_output=Report；状态栏「已换算 · {InputKind}」。[TimeToolPanel.cs:438-460]
- T1.7 时间→时间戳 —— 下拉：年 1900–2100（DropDownHeight 260）、月/日 60 宽、时/分/秒 60 宽（DropDownHeight 240）、单位 90 宽默认「秒」；日随年月按 DaysInMonth 重建（保留选择并夹紧）；任一选择或单位变化自动 ConvertDate(reportErrors:false)（_dateUpdating 守卫）；「转换」按钮强制带报错刷新。[TimeToolPanel.cs:166-268,309-331]
- T1.8 缺项文案 —— 「请选择年份」「请选择有效的年月日」「请选择时、分、秒」；时间按 DateTimeKind.Local 组装；纳秒超 long→结果「超出范围」红+「纳秒时间戳超出 long 范围（约 1677-09-21 至 2262-04-11）」；成功→整数时间戳+状态栏「已换算 · 指定时间 → {单位}时间戳 {ts}」。[TimeToolPanel.cs:462-517]
- T1.9 填入当前 —— 三行输入框+年月日时下拉全填当前；清空日期结果；_output=「已填入当前时间。时间戳各栏和下方的时间可以分别点击「转换」。」；状态栏「已填入当前时间；秒 / 毫秒 / 纳秒和年月日时间都可单独转换。」；「复制详细结果」=CopyToClipboard(_output.Text)。[TimeToolPanel.cs:53-54,419-434]
- T1.10 自动识别 —— Convert：空→「请输入时间戳或日期时间」；long 按绝对值 <1e11 秒 / <1e14 毫秒 / <1e17 微秒 / 其余纳秒（/100 后 AwayFromZero 取整）；decimal 阈值 <1e11/<1e14/<1e17/<1e19，≥1e19→「时间戳位数过多，无法识别（支持秒 / 毫秒 / 微秒 / 纳秒）」；再试 DateTimeOffset.TryParse(AssumeLocal)（HasExplicitOffset 判「带时区」），再试 7 种 DateFormats（含 yyyyMMddHHmmss）；最终→「无法识别：支持秒 / 毫秒 / 微秒 / 纳秒时间戳，或 2024-01-01 12:00:00、ISO 8601 等写法」。[TimeToolEngine.cs:33-154]
- T1.11 显式单位转换 —— 空→「请输入{单位}时间戳」；非 decimal（AllowLeadingSign|AllowDecimalPoint）→「{单位}时间戳必须是数字」；秒=number×TicksPerSecond、毫秒=×TicksPerMillisecond、纳秒=÷100，Round AwayFromZero 后过 DateTime Min/Max 校验，否则「时间戳超出可表示范围」；kind=「{单位}级时间戳」+（带 '.' 时「（带小数）」）。[TimeToolEngine.cs:57-72,156-177,248-268]
- T1.12 报告 —— 12 行固定格式：识别为/UTC/UTC 高精度/UTC ISO('Z')/本地时间(+UTC±hh:mm)/本地高精度/本地 ISO(zzz)/秒时间戳/毫秒时间戳/纳秒时间戳/星期(中文)/相对现在；相对：<10s「刚刚」、<60「{n} 秒前/后」、<3600 分钟、<86400 小时、否则天。[TimeToolEngine.cs:284-322]
- T1.13 冲突标注 —— Toolbox.md 说「纳秒只保留 .NET tick 的 100ns 精度」与源码一致（×100 ticks）；但 UI 三栏是秒/毫秒/纳秒，「微秒」只存在于自动识别路径（整数 1e14–1e17 按微秒），移植时别把 UI 第三栏做成微秒。

### F.7 编码（对应编号 39–43）
- E1.1 工具条 —— Top.Height=84、WrapContents=true（两行）；顺序：Unicode 转义(primary) / Unicode 还原 / [仅转义非 ASCII] / UTF-8 Hex / Hex → 文本 / Base64 编码 / Base64 解码 / URL 编码 / URL 解码 / HTML 编码 / HTML 解码 / MD5 / SHA256 / [大写输出] / 文件 MD5 / 文件夹 MD5 / 复制结果。[EncodingToolPanel.cs:31-63]
- E1.2 双栏与交换 —— 左右 SplitContainer（SafeSplitContainer）纵向、SplitterWidth=6，min=Math.Min(180, Math.Max(25,(w-sw)/3))、distance=Clamp(w/2)；⇄ 按钮 30×30、Font "Segoe UI Symbol" 12f、ToolTip「左右交换」、定位在分割条中点；点击互换两侧文本+「已交换左右两侧内容」。[EncodingToolPanel.cs:20-26,65-71,98-127]
- E1.3 转换执行 —— Run：输入空→「请先在左侧输入内容」红；失败→引擎 Error；成功→写输出+`{action} · 输出 {N} 字符`。[EncodingToolPanel.cs:142-161]
- E1.4 哈希执行 —— RunHash 不做非空校验：空文本→`空文本也有{label}（UTF-8 0 字节）`，否则 `{label} · 输出 {N} 字符`。[EncodingToolPanel.cs:163-174]
- E1.5 文件 MD5 —— OpenFileDialog Title「选择文件计算 MD5」；输出三行：`文件   : {path}`、`MD5    : {hex}`、`大小   : {N:N0} 字节`；状态栏「已计算文件 MD5」；异常→「读取失败：{msg}」红。[EncodingToolPanel.cs:176-197]
- E1.6 文件夹 MD5 —— FolderBrowserDialog「选择文件夹计算 MD5」；重入→「上一次文件夹计算还在进行，请稍等」红；后台 Task.Run+EnumerationOptions(RecurseSubdirectories=true, IgnoreInaccessible=true)；每行 `{相对路径} : {hex}` 或 `{相对路径} : 读取失败`（计入 failed）；行按 OrdinalIgnoreCase 排序；头部：`文件夹 : {root}`、`共 {files} 个文件，{bytes:N0} 字节[，{n} 个读取失败]`、空行；状态栏 files==0→「文件夹里没有文件」否则 `文件夹 MD5 完成 · {files} 个文件[，{n} 个失败]`；异常→「文件夹读取失败：{msg}」红。[EncodingToolPanel.cs:199-274]
- E1.7 Unicode 转义 —— asciiOnly 且 c<=0x7F 原样，否则 `\u`+4 位大写十六进制（UTF-16 码元）。[EncodingToolEngine.cs:29-40]
- E1.8 Unicode 还原 —— \u 需 4 位 hex 否则「第 {i+1} 个字符处的 \u 转义不完整（需要 4 位十六进制）」；\U 需 8 位 hex、码点>0x10FFFF 或代理区→「第 {i+1} 个字符处的 \U 转义不是合法码点」；\n \r \t \0 \\ \" \' 还原成字符；未知转义保留反斜杠（只吃一个字符）。[EncodingToolEngine.cs:43-87]
- E1.9 UTF-8 Hex —— 输出大写 hex 每字节空格分隔、末尾 TrimEnd；解析忽略空白和 `, ; - : |` 分隔符、跳过 `0x` 前缀；非法字符→「包含非法十六进制字符“{c}”」；空→「没有可解析的十六进制内容」；奇数→「十六进制位数是奇数，无法按字节解析」；严格 UTF-8 解码失败→「字节不是合法的 UTF-8 文本」。[EncodingToolEngine.cs:104-166]
- E1.10 Base64 —— 先去空白；空→「没有可解码的 Base64 内容」；长度非 4 倍数自动补 '='；FormatException→「不是合法的 Base64 文本」；解码字节非合法 UTF-8→「解码出的字节不是合法 UTF-8 文本」。[EncodingToolEngine.cs:178-206]
- E1.11 URL/HTML —— URL 编码=Uri.EscapeDataString；解码=Uri.UnescapeDataString，UriFormatException 时返回原文不报错；HTML=WebUtility.HtmlEncode/HtmlDecode。[EncodingToolEngine.cs:210-226]
- E1.12 哈希 —— MD5/SHA256 均按 UTF-8 取字节；十六进制默认小写（ToLowerInvariant），upper=true 保持大写；文件 MD5 流式 MD5.HashData(stream)，不整读内存。[HashToolEngine.cs:10-27]
- E1.13 文件缺失说明 —— HashToolPanel.cs 不存在：哈希已并入编码页（与 Toolbox.md:24「原独立哈希页已并入本页」一致），勿按文件清单补建面板。

### F.8 Cron（对应编号 30–38）
- C1.1 方言下拉 —— 140 宽，「标准 cron」「Quartz」「Spring」，默认 SelectedIndex=1（Quartz）；占位随方言：Quartz「例如 0 0/5 9-18 ? * MON-FRI」、标准「例如 */5 9-18 * * 1-5」、Spring「例如 0 0/5 9-18 * * MON-FRI 或 @daily」。[CronToolPanel.cs:63-74,181-190]
- C1.2 方言切换状态栏 —— 标准「标准 cron：5 段（分 时 日 月 周），日/周同时限定时取“或”；不支持 L / W / #。」；Spring「Spring：6 段（秒 分 时 日 月 周），无年字段；周字段 0/7=周日；日/周同时限定时需同时满足；支持宏 @daily 等。」；Quartz「Quartz：6 段或 7 段（末尾年），日/周必须有一列写 ?；周字段 1=周日。」；切换即 ParseNow，不改输入框文本。[CronToolPanel.cs:192-199]
- C1.3 防抖与回车 —— 350ms 防抖（空文本不启动）；Enter 停表立即 ParseNow；按钮「解析」(primary)/「示例」/「语法参考」/「复制结果」；表达式框宽 440。[CronToolPanel.cs:74-93,116-121]
- C1.4 分栏 —— 上下 SplitContainer，SplitterWidth=6；高度<460 不动；首次设置 Panel1MinSize=250/Panel2MinSize=160；用户未拖过（_splitPinned=false）时 SplitterDistance=Clamp(Height-210, 280, 340)；SplitterMoved 后不再自动改。[CronToolPanel.cs:95-102,139-158]
- C1.5 结果区 —— 只读编辑器 WordWrap=true、ScrollBars=Vertical（长行换行）；初始三行引导文案；每次输出后 SelectionStart=0+ScrollToCaret。[CronToolPanel.cs:108-128,249-255]
- C1.6 示例池 —— Quartz 7 条：`0 0/5 9-18 ? * MON-FRI`、`0 0 12 L * ?`、`0 0 9 ? * 6#3`、`0 0 0 1 1 ? 2027`、`0/30 * * * * ?`、`0 15 10 ? * MON-FRI`、`0 0 2 ? * SAT`；标准 7 条：`0/5 9-18 * * MON-FRI`、`0 3 * * *`、`30 8 * * MON`、`0 0 1 * *`、`15 10 * * MON-FRI`、`0 0/2 * * *`、`0 0 * * SUN`；Spring 6 条：`0 0/5 9-18 * * MON-FRI`、`0 0 12 L * *`、`0 0 9 * * 5#3`、`0 0 0 1 * *`、`0 0/15 * * * *`、`0 30 8 * * 1-5`。[CronToolPanel.cs:18-48]
- C1.7 示例挑选 —— 排除上次示例与当前输入框内容，Random.Shared 随机；LoadExpression 成功则以生成器结果为准回填，失败直接用原文；随即 ParseNow。[CronToolPanel.cs:211-238]
- C1.8 解析报告 —— 成功：`规范   : {DialectName}`、`表达式 : {expr}`、有宏加 `宏     : {macro}  →  {normalized}`、有提示加 `提示   : {warning}`、`说明   : {Summary}`、空行、`字段明细`、每字段 `  {label.PadRight(2)}    {note}`、空行、`接下来 10 次（本地时间 UTC±hh:mm）`、每行 `  {i,2}. {yyyy-MM-dd HH:mm:ss}  {星期中文}`；无命中：Quartz 带年→`  指定年份范围内没有可匹配的时间，请检查表达式`，否则→`  8 年内没有可匹配的时间，请检查表达式`；状态栏 `{DialectName} · 解析成功 · 找到 {n} 次触发时间`。[CronToolPanel.cs:257-316]
- C1.9 解析失败报告 —— `解析失败（{DialectName}）`+空行+`  {error}`+空行+`检查字段段数、星期编号和特殊字符；`+`需要对照说明时点上方“语法参考”。`；状态栏红。[CronToolPanel.cs:268-276]
- C1.10 语法参考 —— 内置 80 行中文原文，LF 归一为 Environment.NewLine；状态栏「已显示 Quartz / Spring 语法参考，可点“复制结果”带走」。[CronToolPanel.cs:240-247,318-397]
- C1.11 引擎段数 —— 空白切分；5 段在 Quartz/Spring 下回退标准并给提示 `5 段表达式按标准 cron 解析（{方言} 需要 6 段起步）`；Quartz 只收 6/7 段（错误「Quartz 需要 6 段（秒 分 时 日 月 周）或 7 段（末尾加年）」）；Spring 必须 6 段（「Spring 需要 6 段（秒 分 时 日 月 周），可选年字段请改用 Quartz」）；标准 5/6 段（「需要 5 段（分 时 日 月 周）或 6 段（秒 分 时 日 月 周）」）。[CronToolEngine.cs:141-183]
- C1.12 ? 规则 —— 标准：秒/分/时/月字段的 ? 归一为 *，日/周 ? 视为通配；Quartz/Spring：非日/周字段写 ? 报「? 只能用在日或周字段」；Quartz 日/周同时具体报「Quartz 要求日/周其中一列写 ?（两列不能同时指定具体值）」；Spring 的 ? 等同 *（与语义见 C1.16）。[CronToolEngine.cs:197-240]
- C1.13 星期编号 —— Quartz 1–7=周日–周六（ToInternalWeekday=raw-1）；标准/Spring 0–7（0/7=周日，raw%7）；名字表 SUN=1..SAT=7（Quartz）、SUN=0..SAT=6（其余）；月份 JAN–DEC=1–12（OrdinalIgnoreCase）。[CronToolEngine.cs:81-97,484-489]
- C1.14 特殊字符 —— 日：L / LW / L-n（n 1–30，否则「“{t}”不合法；L-n 的 n 应在 1-30」）/ nW（n 1–31，否则「“{t}”不合法；W 只能写成 15W 这种单日形式」）；周：Quartz 单 L=6（周六），Spring 单 L 报「Spring 的 L 需要带星期前缀，例如 5L / FRIL」；dL（d 无效→「“{t}”不合法；dL 的 d 应是星期值或 SUN-SAT」）、d#n（n 1–5，否则「“{t}”不合法；# 应写成 6#3（当月第 3 个周五）」）；标准方言遇 L/W/#→「标准 cron 不支持 L / W / #（“{t}”）」；混合列表→「“{t}”不合法；L / W / # 不能和列表或范围混用」。[CronToolEngine.cs:317-470]
- C1.15 列表语法 —— 逗号分项（空项→「取值列表里有空项」）；步长 1–10000（否则「步长“{item}”不合法」），`/` 前为空→「“{item}”缺少起始值」；范围起点>终点→「范围“{range}”起点大于终点」；越界→「取值“{item}”超出范围 {min}-{max}」；`*` 为通配；结果 SortedSet 去重升序。[CronToolEngine.cs:491-583]
- C1.16 匹配语义 —— 日/周：都通配→true；只一通配→取另一；Spring→dom&&dow（与）；标准→dom||dow（或）；Quartz 解析期已保证互斥；日 L-n 命中 `day == DaysInMonth-n+1`；周 dL 命中 `星期==d 且 day+7 跨月`；d#n 命中 `(day-1)/7+1 == n`；nW：周六 n==1→+2 否则 -1，周日 n==月末→-2 否则 +1，n 超当月→-1 当月末命中；跳过 TimeZoneInfo.Local.IsInvalidTime（DST 跳变小时）。[CronToolEngine.cs:713-791]
- C1.17 推算上限 —— 从 from.Date 起逐日扫；Quartz 且年字段限定→上限=最大年份 12/31，否则 +8 年；命中必须 >from；取满 count=10 停。[CronToolEngine.cs:668-711]
- C1.18 生成器字段页签 —— 标准 5：分/时/日/月/周；Quartz 7：秒/分/时/日/月/周/年；Spring 6：无年；周网格按周一在前显示（WeekOrder=1,2,3,4,5,6,0）中文标签，输出 token 用 SUN-SAT；秒/分两位显示「00」，月「N 月」；年网格 1970–2099 共 130 格。[CronBuilderControl.cs:30-35,425-432,902-915]
- C1.19 生成器模式 —— 单选：指定 / 周期 / 间隔 / 特殊；特殊仅日/周且方言非标准时显示（切标准时若当前模式为特殊自动清空回指定）；「每 (*)」与「指定」合并：网格常显、空选即 `*`；网格固定每行 10 个 FlowBreak 强制换行，格宽按该字段最宽项归一（等宽对齐），切页签只换 z 序不重建。[CronBuilderControl.cs:179-202,483-495,775-884]
- C1.20 生成器数字 —— 周期「从/到」（rangeStart>rangeEnd 输出时自动交换）；间隔「从/每 N」（step Max(1,·)，起始可 `*` 回填）；数字框宽 64，TextChanged 解析并 Clamp(min,max)，Leave 时非数字回退原值并回写+预览+触发；秒步长默认 5、分 5、时 1、日 2、月 1、周 1、年 1；起始默认 秒/分=0–59、时 0–23、日 1–31、月 1–12、周 1–5、年 1970–2099。[CronBuilderControl.cs:84-122,505-541,729-756]
- C1.21 生成器特殊 —— 日下拉「最后一天 (L)」「倒数第 n 天 (L-n)」「最后一个工作日 (LW)」「最接近 n 号的工作日 (nW)」（190 宽，n 1–31 仅 L-n/nW 显示，占位「天」/「号」）；周：星期下拉（周一在前 90 宽）+「最后一个 (dL)」「第 n 个 (d#n)」（150 宽，n 1–5 仅 d#n 显示）；输出 token：L-n clamp 1–30、nW clamp 1–31、d#n clamp 1–5；周数字 Quartz 输出 `_specialWeekday+1`、其余原值。[CronBuilderControl.cs:567-637,996-1013]
- C1.22 Quartz 互斥与年省略 —— 日/周一侧被指定（非空选）时另一侧自动退回空选输出 `?`；两侧都空→日 `*` 周 `?`；年字段空选时省略第 7 段（生成 6 段）。[CronBuilderControl.cs:459-472,677-706,926-963]
- C1.23 表达式输出 —— 指定模式：升序、连续 ≥3 压缩为 `a-b`、单值/双值用逗号；周期 `a-b`（相等输出单值）；间隔 `a/n`；预览行 `生成：{expr}　（{DialectName}）`；任何变化 RaiseChanged→面板回填输入框（与当前文本相同则不写）并立即解析。[CronBuilderControl.cs:919-1038, CronToolPanel.cs:201-209]

### F.9 YAML（对应编号 44–45）
- Y1.1 面板按钮 —— YAML → JSON(primary) / JSON → YAML / 校验 YAML / 复制全部 / 清空（「已清空」）；初始状态栏「粘贴 YAML 或 JSON，再点转换；普通标量会按 null / 布尔 / 数字 / 字符串推断」；转换成功状态栏 `{action} · {N} 字符`；JSON 含注释转 YAML 前弹「当前 JSON 包含注释，转成 YAML 会移除注释，是否继续？」（标题「工具箱」）。[YamlToolPanel.cs:12-72]
- Y1.2 YAML→JSON —— 空白→「内容为空」；0 文档→「没有 YAML 文档」；多文档→「暂不支持多文档 YAML（--- 分隔）」；锚点/别名循环→「YAML 中存在循环引用（锚点 / 别名），无法转换为 JSON」；映射 key 非标量→「YAML 映射的 key 必须是标量，无法转换为 JSON」；YamlException→`YAML 语法错误（第 {Start.Line} 行，第 {Start.Column} 列）：{msg}`（行列不加 1）；输出走 JsonToolEngine.Format（缩进 2、中文不转义）。[YamlToolEngine.cs:19-48]
- Y1.3 标量推断 —— Style 非 Plain→字符串（raw??""）；Plain 空→null；`null`/`~`→null；`true`/`false`→bool；long→整数；含 '.'/'e'/'E' 且有限 double→数字；其余→原串。[YamlToolEngine.cs:118-148]
- Y1.4 校验 —— 先 YamlToJson 再 JsonToolEngine.Parse，成功→`YAML 合法 · {n} 个节点`，失败透传错误。[YamlToolEngine.cs:50-58]
- Y1.5 JSON→YAML —— 经 JsonToolEngine.Parse（容忍尾逗号/注释）；SerializerBuilder().WithIndentedSequences()；JsonValue 提取顺序 bool→long→decimal→double→string。[YamlToolEngine.cs:60-78,150-182]
- Y1.6 YamlKeySorter（供比对归一，非工具箱 UI） —— 只排块状映射；直接放弃：空白文本、`---`/`...`/`--- x` 文档标记、tab 缩进行、锚点/别名（& 或 * 且前为空白或行首）、根为序列（`- `/`-`）、子块缩进越级、行尾有未消费内容；key 识别：引号 key 找闭引号后的 `:`，裸 key 取首个 `:`（colon<=0 拒绝），`:` 后必须空白/#/行尾否则视为标量整行；值在下一层→递归排序子映射；值为序列→原样保留（顺序语义）；块标量 `|`/`>`→更深行（含空行/# 行）全归该 key；普通标量只带更深非空行；排序 OrderBy Key Ordinal；尾部悬空注释/空行附在排序块后；输出 "\n" 连接，原文以 "\n" 结尾则补回；首行缩进即根缩进。[YamlKeySorter.cs:15-154]

### F.10 支撑件
- S1.1 TextFileReader 探测 —— 取头 64KB：BOM 优先（EF BB BF→UTF8 带 BOM；FF FE 00 00→UTF32 LE；00 00 FE FF→UTF32 BE；FF FE→UTF16 LE；FE FF→UTF16 BE）；无 BOM 用严格 UTF-8 解码 64KB，失败从尾部回退 0–3 字节重试（防切在多字节字符中间）；仍失败→注册 CodePagesEncodingProvider 后取代码页 936（GB18030）；再失败→UTF-8 无 BOM。[TextFileReader.cs:14,41-93]
- S1.2 AtomicFileWriter —— 同目录临时文件 `{原文件名}.{Guid:N}.tmp`，锁内 WriteAllText+File.Move(path, overwrite:true)；失败→error=ex.Message+尽力删除临时文件；另有无编码重载（默认 UTF-8）。[AtomicFileWriter.cs:12-62]
- S1.3 冲突标注 —— Toolbox.md:68 写「无 BOM 再按严格 UTF-8→GB18030」与源码一致；但源码 BOM 判定顺序是 UTF8→UTF32LE→UTF32BE→UTF16LE→UTF16BE，Toolbox.md:67 只提 UTF-8/UTF-16/UTF-32 未给顺序，按源码顺序移植。

**WPF 对照（§F）**：**UI 全部未移植**。wxd.files.wpf 无任何 Tool* 文件，[MainWindow.xaml.cs:187-188](file:///D:/work/wxd.files.wpf/MainWindow.xaml.cs) 「工具箱」按钮仅弹 Toast「工具箱（WPF 版）待接入」；引擎逻辑层（Json/Http/Time/Encoding/Hash/Cron/Yaml ToolEngine + ToolPanelBase 依赖）已由 csproj 链接共用，缺的是 6 个面板 UI + CronBuilderControl 生成器 + ToolboxForm 窗体骨架（页签自绘、面板 Chrome 工厂、分栏、拖放、存档 IO）。

---

## G. 日志阅读器规则

> 证据路径基址 [wxd.files.winforms/](file:///D:/work/wxd.files.winforms/wxd.files.winforms/)。缩写：`LFV:`=[LargeFileViewer.cs](file:///D:/work/wxd.files.winforms/wxd.files.winforms/LargeFileViewer.cs)、`LFRC:`=[LargeFileReaderControl.cs](file:///D:/work/wxd.files.winforms/wxd.files.winforms/LargeFileReaderControl.cs)、`LLV:`=[LineListView.cs](file:///D:/work/wxd.files.winforms/wxd.files.winforms/LineListView.cs)、`FCS:`=[FileCacheStore.cs](file:///D:/work/wxd.files.winforms/wxd.files.winforms/FileCacheStore.cs)、`FSP:`=[FileSplitter.cs](file:///D:/work/wxd.files.winforms/wxd.files.winforms/FileSplitter.cs)、`SHS:`=[SearchHistoryStore.cs](file:///D:/work/wxd.files.winforms/wxd.files.winforms/SearchHistoryStore.cs)、`F1:`=[Form1.cs](file:///D:/work/wxd.files.winforms/wxd.files.winforms/Form1.cs)、`FB:`=[FileBrowserPanel.cs](file:///D:/work/wxd.files.winforms/wxd.files.winforms/FileBrowserPanel.cs)。Dxx.y 为对照表主编号（条目 94–134），保持不变便于交叉引用。

### G.1 入口与文件列表（对应条目 94-97）
- D94.1 入口A（主窗工具栏「日志分析」按钮→`OnOpenLargeFileViewerClick`）：先弹 `FolderBrowserDialog` 选目录，若已记忆 `CsvSettings.LargeFileViewerLastDirectory` 则作 `dialog.SelectedPath`；确定后把选中路径写回该记忆键，再 `new LargeFileViewer(dialog.SelectedPath)`。[F1:570-588]
- D94.2 入口B（文件面板「工具→日志分析」）：直接以当前目录 `new LargeFileViewer(_currentDir)`，异常 Toast「无法打开日志分析：{ShortText(ex.Message)}」Error 5000ms。[FB:1986-1998]
- D94.3 托盘菜单「日志分析」走入口A同函数。[F1:674]
- D96.1 窗内「选择目录」：`FolderBrowserDialog{Description="选择包含文本文件的目录", ShowNewFolderButton=false}`；`_currentDir` 非空作初始 `SelectedPath`；确认后 `_currentDir=SelectedPath`→`LoadFilesAsync()`+`UpdateTitle()`。[LFV:550-567]
- D96.2 窗体标题：有目录 `$"日志分析 - {_currentDir}"`，无目录「日志分析」。[LFV:569-575]
- D96.3 「刷新」：仅当 `_currentDir` 非空且 `Directory.Exists` 才重扫。[LFV:577-581]
- D96.4 「使用说明」：`HelpForm.ShowHelp(this,"使用说明 - 日志分析",helpText)`；正文含：|| 或过滤、&& 与过滤、Esc 清空、单击预览/双击新页签、虚拟滚动 10GB+ 秒开、Aa/.* 开关、|< 首条/上一个/下一个/>| 末条、上下文行 0~999、导出带上下文。[LFV:583-668]
- D96.5 `LoadFilesAsync`：先 `_loadingCts?.Cancel()` 再新建 CTS；`_lblFileCount.Text="加载中..."`；`Task.Run(()=>ScanFiles(...))`；未取消则回 UI `RefreshFileList()+ApplyFileFilter()`；`OperationCanceledException` 吞，其它异常 AlertForm「加载文件失败:{GlobalConst.NewLine}{ex.Message}」Error。[LFV:670-699]
- D97.1 扩展名白名单（`StringComparer.OrdinalIgnoreCase` 集合）：.txt .log .csv .json .xml .yaml .yml .ini .cfg .conf .cs .cpp .c .h .hpp .py .js .ts .jsx .tsx .java .rb .go .rs .swift .kt .dart .md .rst .html .css .scss .less .sql .sh .bat .ps1 .vbs .config .props .targets .sln .csproj .vcxproj .toml（.cfg/.json/.xml/.yml/.yaml 重复出现两次）。[LFV:701-711]
- D97.2 `IsTextFile`：`Path.GetExtension` 为空返回 true；否则白名单包含该扩展名 **或** `ext.Length<=5`（含点号，如 `.abcd`）均收录。[LFV:713-718]
- D97.3 递归扫描 `ScanDirectory`：每文件、每子目录迭代前 `token.ThrowIfCancellationRequested()`；`showHidden=CsvSettings.ShowHiddenFiles`；关闭时跳过 `FileAttributes.Hidden` 的文件与子目录（属性读取用 try/catch 忽略）；`UnauthorizedAccessException` 与其它异常整目录静默吞。[LFV:731-772]
- D97.4 列表项：Text=RelativePath（`fullPath.StartsWith(basePath, OrdinalIgnoreCase)` 则去掉前缀并 `TrimStart(Path.DirectorySeparatorChar)`，否则返回全路径）、ToolTipText=FullPath、Tag=FileInfo、ImageKey=扩展名小写图标键；按 RelativePath 升序。[LFV:774-812]
- D97.5 空列表显示单项「未找到文本文件」（ForeColor=Theme.P.Muted），计数「共 0 个文件」；正常计数「共 {Items.Count} 个文件」（过滤后数量）。[LFV:784-812,814-870]
- D97.6 文件名过滤 `ApplyFileFilter`（输入 Trim）：含 `||` → 按 `||` Split(RemoveEmptyEntries|TrimEntries) 后 **Any** 命中；含 `&&` → **All** 命中；单关键词 → `IndexOf(filter, OrdinalIgnoreCase)>=0`；空 → 全部；全部 OrdinalIgnoreCase；TextChanged 走 300ms 防抖 Timer；Esc 清空过滤框。[LFV:144-162,814-870]
- D97.7 文件列最小宽 280（ColumnWidthChanging 中 `e.NewWidth<280` 强制 280）；`FitFileColumn` 设列宽=`ClientSize.Width-4`（ListView ClientSize 已扣滚动条）。[LFV:191-202,259-264]
- D97.8 单击与双击行为一致：取 SelectedItems[0] 且 `File.Exists` 则 `OpenFile`。[LFV:896-918]
- D98.5 「打开文件」按钮过滤器：`OpenFileDialog{Filter="文本文件|*.txt;*.log;*.csv;*.json;*.xml;*.cs;*.cpp;*.h;*.py;*.js|所有文件|*.*"}`。[LFRC:537-542]

### G.2 索引引擎（对应条目 98-103）
- D98.1 `Open(path)` 顺序：`Cleanup()`→`File.Exists` 失败 AlertForm「文件不存在: {path}」Error 并 return→记 `_filePath/_fileLength`→重置 `_cancel=false/_indexReady=false/_idxCount=0/_indexBytesDone=0/_lastIndexPct=-1/_longestLineOffset=-1/_longestLineBytes=0`→`SetMaxLineWidth(0)/SetTotalLines(0)/ClearSelection()`→`FileCacheStore.CheckFileValid(path,_fileLength,File.GetLastWriteTime(path))`（后台不阻塞）→状态栏「最后修改：{yyyy-MM-dd HH:mm:ss}」「大小：{FormatSize}」「行数：索引中...」「缓存：0B」→首屏扫描→`Status($"前 {loaded} 行已加载，正在构建索引...")`→`_timer.Start()`→`Task.Run(BuildIndex)`。[LFRC:544-631]
- D98.2 `CHUNK=4*1024*1024`=4,194,304 字节。[LFRC:82]
- D98.3 首屏快路径：`_readStream=new FileStream(path,Open,Read,FileShare.ReadWrite,65536,FileOptions.RandomAccess)`；目标 `firstOffsets.Count<=50`：循环 seek+读 64KB 缓冲，逐字节找 `GlobalConst.LfChar`，行起始=`scanPos+i+1`，直到凑满 51 条或 EOF；仅 1 条且文件非空则补 `_fileLength`；逐行读取 `lineLen=(int)Math.Min(e-s, FULL_LINE_LIMIT)`、UTF8 解码、`TrimEnd(CrChar,LfChar)`、`TruncateLineText` 入 `_cache[idx]`；`SetTotalLines(Math.Max(loaded,1))`、`_cS=0,_cE=loaded-1`。[LFRC:573-626]
- D98.4 `FileCacheStore.CheckFileValid`：后台 Task 读 `%Temp%\wxd_files_winforms\search_cache\{FileHashDir}\meta.json`（内容 `{Size,LastWrite}`）；`meta.Size==size && meta.LastWrite==lastWrite` 则缓存有效直接返回；否则 `Directory.Delete(dir,true)` 清磁盘缓存并重写新 meta；首次同样建目录写 meta；内存层文件路径未变不清。[FCS:62-66,84-124]
- D99.1 并行常量：`BLOCK_SIZE=100L*1024*1024`（100MB）；`MAX_BLOCK_COUNT=128`；`MAX_PARALLEL=4`；`BACK_SEARCH_STEP=64*1024`（64KB）。[LFRC:103-107]
- D99.2 动态块数：`_blockCount = _fileLength<=BLOCK_SIZE ? 1 : (int)Math.Min((_fileLength+BLOCK_SIZE-1)/BLOCK_SIZE, MAX_BLOCK_COUNT)`。[LFRC:646]
- D99.3 小文件单线程快路径阈值：`_blockCount<=1`（即文件 ≤100MB）→ `BuildIndexSingleThread`。[LFRC:648-653]
- D99.4 单线程扫描：`List<long>` 预估容量 `Math.Max(_fileLength/40,1024)` 封顶 int.MaxValue、首元素 0；4MB 缓冲 `FileOptions.SequentialScan`；逐字节找 LF：`off.Add(pos+1)`、行字节长=`pos-lineStart`（不含 LF）跟踪 maxLen/maxOff；每块 `_idxCount=off.Count-1` 并 `Interlocked.Add(ref _indexBytesDone,n)`；文件末尾无 LF 的最后一行参与最长行统计；若 `off[^1]>=_fileLength` 移除该虚拟行；置 `_longestLineOffset/_longestLineBytes`、`_indexBytesDone=_fileLength`、`_indexReady=true`。[LFRC:719-763]
- D100.1 `ComputeBlockBoundaries`：`baseSize=_fileLength/_blockCount`，`remainder=_fileLength%_blockCount`，前 remainder 块各多 1 字节，边界累加。[LFRC:766-779]
- D100.2 `FindPrevNewlineEndCore`：`maxBack=FULL_LINE_LIMIT`(64MB)、`step=BACK_SEARCH_STEP`(64KB)；从 position 往回按 step 分片从后往前读（每片读满 need 字节），逐字节倒序找 LF，命中返回 `chunkStart+i+1`（LF 之后位置）；读满 maxBack 未命中返回 `searchStart`；每片 `onBytesRead` 计入 `_indexBytesDone`（Interlocked.Add）。[LFRC:783-820]
- D100.3 `BuildBlockIndex`：块 0 `firstLineStart=0, addFirstLine=false`；块 N>0 调 `FindPrevNewlineEnd(blockStart,fs,out addFirstLine)`；上一块最后的 LF 恰落块尾时 addFirstLine=true，本块补该行起始；独立 FileStream(65536,SequentialScan,FileShare.ReadWrite)；ScanBlock 返回 null 表示取消。[LFRC:822-845]
- D100.4 `ScanBlock`：扫 `[firstLineStart, blockEnd)`；遇 LF：`nextLineStart=pos+i+1`、行字节长=`pos+i-lineStart` 参与块内最长行统计；仅当 `nextLineStart<blockEnd` 才 Add 行起始（块尾半行不进本块）；块尾无 LF 的部分行兜底统计；每读一片 onBytesRead；token 取消返回 null。[LFRC:854-901]
- D100.5 `MergeBlockLineStarts`：一次性精确分配 `count=1+Σ(perBlock[i].Count)`；`merged[0]=0`；按块 0→N-1 顺序、`off>merged[w-1]` 判据去重（跨块边界行可能被两块收录）；最后一条 `>=fileLength` 则 w--（文件末尾 LF 虚拟行）；`Array.Resize` 收尾。[LFRC:928-948]
- D100.6 `MergeBlockResults`：逐块 TryRemove，maxLen/maxOff 全局取 max 置 `_longestLineOffset/_longestLineBytes`。[LFRC:904-920]
- D101.1 `UpdatePartialIndex`：`CountContinuousBuiltLines` 从块 0 起连续（第一个未完成块 break，total 从 1 起）；`continuous<=_partialMaxLine` 直接 return；更新 `_partialMaxLine/_idxCount`；BeginInvoke 回 UI：`_indexReady` 后忽略；`newSize=(int)Math.Min(_partialMaxLine,int.MaxValue)`，仅当 >TotalLines 才 SetTotalLines+Invalidate。[LFRC:950-985]
- D101.2 并行主流程：`Parallel.For(0,_blockCount, MaxDegreeOfParallelism=4, token)`；每块 `_blockResults[blockId]=result` 后立即 `UpdatePartialIndex()`；全部完成 `_lineOffsets=MergeBlockResults()`、`_idxCount=长度`、`_indexBytesDone=_fileLength`、`_indexReady=true`；OperationCanceledException 静默 return；其它异常 → `ReportIndexFailure`。[LFRC:661-695]
- D101.3 `ReportIndexFailure`：`_indexReady=false`；BeginInvoke 设 `_lblFileLines.Text="行数：索引失败"`、`Status("行索引构建失败")`、AlertForm「行索引构建失败：{msg}」Error。[LFRC:698-716]
- D102.1 进度定时器 `_timer` Interval=200ms；滚动定时器 `_timerScroll` Interval=300ms。[LFRC:300-303]
- D102.2 Tick 索引完成分支：`_timer.Stop()`；`_lineOffsets.Length > SPLIT_LINE_THRESHOLD(10亿)` → `CheckAndPromptSplit` 并 return；否则 `Status("")`、`_lblFileLines=$"行数：{_idxCount:N0}"`、`RefreshCacheSizeStatus()`、`SetTotalLines(_idxCount+TAIL_EMPTY_LINES)`（TAIL_EMPTY_LINES=2 条尾部空白行）、`SetHorizontalScrollOnce()`、`_timerScroll.Start()`。[LFRC:987-1013]
- D102.3 Tick 索引中分支：`pct=(int)Math.Min(99, _indexBytesDone*100/_fileLength)`；`scanned=$"{FormatSize(_indexBytesDone)} / {FormatSize(_fileLength)}"`；`_partialMaxLine>0` → `_lblFileLines=$"行数：已构建 {_partialMaxLine:N0} 行（扫描 {pct}%）"` 否则 `$"行数：索引中 {pct}%（{scanned}）"`；pct 与 `_lastIndexPct` 不同才 `Status($"正在构建索引 {pct}%（{scanned}）")`；每次 Tick 均 `RefreshCacheSizeStatus()`。[LFRC:1014-1027]
- D102.4 `FormatSize`：单位 B/KB/MB/GB/TB，`while(v>=1024 && o<4){o++;v/=1024;}`，输出 `{v:0.##}{unit}`。[LFRC:1306]
- D102.5 `UpdateScrollPos`（300ms）：`RefreshCurLineLabel()`（有选中显示最小选中行号「行：第{N+1:N0}行」，否则视口顶行）+`RefreshCacheSizeStatus()`+`EnsureVisibleCache()`。[LFRC:1029-1042,1409-1416]
- D102.6 `EnsureVisibleCache`：范围=`[top-5, top+visible+5]`（visible=ClientHeight/max(Font.Height+6,1) 下限 1）；`_cS/_cE` 已覆盖则跳过；剔除范围外缓存；范围内逐行 ReadLine 填 `_cache`。[LFRC:1044-1058]
- D102.7 `SetHorizontalScrollOnce`（索引完成后仅一次）：二分 `_lineOffsets` 定位 `_longestLineOffset` 行号，`ReadLine`（已截断 8KB）用 `TextRenderer.MeasureText(NoPadding|SingleLine)` 测量，宽 `+60` px 充裕；定位失败退化为 `_cache` 中最长文本；`maxW=Math.Min(Math.Max(clientW,candidate), MAX_SCROLL_RANGE)` 后 `SetMaxLineWidth`。[LFRC:1068-1116]
- D103.1 切割常量：`SPLIT_LINE_THRESHOLD=1_000_000_000L`（严格 `>` 触发）；`SPLIT_LINES_PER_FILE=500_000_000L`；`TAIL_EMPTY_LINES=2`。[LFRC:89-92]
- D103.2 切割确认弹窗（MessageBox OKCancel Warning 标题「文件切割」）：文案「文件 {文件名} 总行数 {N:N0}，\n超过显示上限，将按照每 500,000,000 行一个文件进行切割。\n\n切割后文件示例：\n  {base}-0{ext}\n  {base}-1{ext}\n  ...\n\n共切割为 {fileCount} 个文件，是否继续？」；Cancel 直接 return；fileCount=`FileSplitter.GetFileCount(totalLines,5亿)`=ceil(total/linesPerFile)。[LFRC:3691-3712, FSP:66-70]
- D103.3 CSV/TSV 表头确认：扩展名小写 `.csv`/`.tsv` 时 AlertForm.ShowConfirm「是否在每个分片文件顶部保留首行作为表头？\n\n选择"确定"保留（推荐），选择"取消"不保留。」标题「文件切割」；Yes→headerLineCount=1。[LFRC:3714-3724]
- D103.4 切割执行：Status「正在切割文件...」、`_lblFileLines="行数：切割中..."`；后台 `FileSplitter.Split(path, offsets, length, 5亿, 进度回调, headerLineCount)`；进度回调 Status「正在切割文件... ({current}/{total}, {percent}%)」+「行数：切割中 {percent}%」；成功 Status「切割完成，共生成 {N} 个文件」、`_lblFileLines="行数：已切割"`、AlertForm「文件切割完成！…原始文件/总行数/切割文件数…请分别打开切割后的文件进行查看。」；失败 Status「文件切割失败」、`_lblFileLines="行数：切割失败"`、AlertForm「文件切割失败：{ex.Message}」Error。[LFRC:3726-3769]
- D103.5 `FileSplitter.Split` 命名 `{baseName}-{part}{ext}`（-0、-1…）；`part>0 && headerLines>0` 先 `CopyRange(lineOffsets[0], lineOffsets[headerLines])` 补表头再复制本片字节区间；进度回调 `(part+1, fileCount, (part+1)*100/fileCount)`。[FSP:22-63]

### G.3 LineListView 行视图（对应条目 104-114）
- D104.1 控件样式：`UserPaint|AllPaintingInWmPaint|OptimizedDoubleBuffer|ResizeRedraw`+DoubleBuffered；右侧 VScrollBar、底部 HScrollBar 初始 Visible=false；回调 `Func<long,string>? GetLineText`。[LLV:39-65]
- D104.2 OnPaint：`AppBackground.PaintSlice` 失败则 `g.Clear(BackColor)`；`_totalLines<=0` return；`bgWidth=Math.Max(_maxLineWidth,clientW)`（选中行底色铺满）；仅绘制 `start=_vPos` 至 `end=Math.Min(_totalLines, start+FullyVisibleRowCount)`；`y=(int)(i-start)*rowH`，`y>=clientH` 即 break；选中行用 `_brushSelected` 否则 `_brushNormal`（两把 SolidBrush 缓存，壁纸开启时普通行刷为 Veil 半透明）。[LLV:215-271]
- D104.3 文本绘制：`TextRenderer.DrawText` 起点 `x=LeftMargin(4)-_hPos`、`y=y+(rowH-Font.Height)/2`，格式 `Left|NoPrefix|SingleLine`。[LLV:253-266]
- D105.1 行高公式：`RowHeight = Font.Height + _rowPad`；`_rowPad = Theme.Skin==UiSkin.Dense ? 3 : 6`（默认 6）；Font=Theme.Code；ApplyTheme 后只 ClampVPos+UpdateVScroll+重建画刷+Invalidate，滚动位置不动。[LLV:28,95,98-119]
- D106.1 鼠标选择：OnMouseDown 先 `Focus()`；`HitTest(y)=_vPos + y/rowH`；越界 return；Shift 且 `_anchorIndex>=0` → 清空后按 `[min(anchor,idx), max(anchor,idx)]` 全量添加；Ctrl → toggle 该行并把 `_anchorIndex=idx`；普通 → 清空加单击行、`_anchorIndex=idx`；随后 SelectedIndexChanged+Invalidate。[LLV:352-381,409-414]
- D106.2 双击：HitTest 有效才 `ItemDoubleClick?.Invoke(idx)`。[LLV:383-389]
- D107.1 `GetSelectedText`：空选择返回 ""；拷贝 `List<long>` 排序升序；逐行 GetLineText 后 `AppendLine`；结果 `TrimEnd('\r','\n')`。[LLV:176-189]
- D107.2 Ctrl+C：控件内部 OnKeyDown 处理；空文本不写剪贴板；`Clipboard.SetText` 失败退 `SetDataObject(text,true)`；外层 OnListViewKeyDown 兼容路径失败时 `Thread.Sleep(100)` 重试一次；均置 `e.Handled=true, e.SuppressKeyPress=true`。[LLV:417-430, LFRC:1331-1361]
- D108.1 键盘：Ctrl+C 优先；`_totalLines<=0` 交给 base；`cur=_anchorIndex` 有效否则 0；Up/Down=`cur∓1`；PageUp/PageDown=`cur∓Math.Max(1,FullyVisibleRowCount-1)`（翻页少跳 1 行保留 1 行重叠）；Home=0；End=`_totalLines-1`；Left/Right 水平滚 40px（Shift 时整 `ClientRectangle.Width`），改后 UpdateHScroll+Invalidate 并 `e.Handled=true` 直接 return；newIdx 夹 `[0,total-1]`；`newIdx==cur` 时 e.Handled 返回；Shift 按锚点区间连选否则单选；`EnsureVisible(newIdx)`+SelectedIndexChanged+e.Handled。[LLV:417-490]
- D108.2 `IsInputKey` 认 Up/Down/Left/Right/PageUp/PageDown/Home/End 为输入键（方向键不被外层抢焦点）。[LLV:492-507]
- D109.1 滚轮：`delta=e.Delta/120`；`step=Shift?FullyVisibleRowCount:3`；`newPos=_vPos-delta*step` 夹 `[0, total-FullyVisibleRowCount]`；变化才 UpdateVScroll+Invalidate+VScrollChanged。[LLV:391-407]
- D110.1 垂直滚动条：`need=_totalLines>visible`；`Maximum=Math.Max(0,(int)Math.Min(_totalLines,int.MaxValue)-1)`（上界）；`LargeChange=Math.Max(1,visible)`；`SmallChange=1`；`Value=_vPos`；超界回夹 `_vPos=Maximum-LargeChange+1`。[LLV:297-311]
- D110.2 水平滚动条：`need=_maxLineWidth>clientW`；`Maximum=Math.Max(0,_maxLineWidth-1)`；`LargeChange=Math.Max(1,clientW)`；`SmallChange=40`；同样回夹 `_hPos`。[LLV:313-326]
- D110.3 滚动事件：newVal 夹 `[0, Maximum-LargeChange+1]`；与当前相同忽略；更新 _vPos/_hPos+Invalidate；垂直另发 `VScrollChanged`（外层预读缓存）。[LLV:328-349]
- D111.1 `MAX_SCROLL_RANGE=10*1024*1024`=10,485,760 像素：`SetMaxLineWidth` 把宽度夹 `[0,MAX_SCROLL_RANGE]`；`_vPos`/`SetTotalLines` 的 int 封顶 int.MaxValue；`ClampVPos max=(int)Math.Min(_totalLines-FullyVisibleRowCount,int.MaxValue)`（超大文件按比例降级）。[LLV:36,129-144,283-288]
- D112.1 绘制二次截断：`text.Length>8*1024` → `Substring(0,8192)+"...更多"`（与 ReadLine 的 TruncateLineText 双保险，防 GDI DrawText 超长失败）。[LLV:256-258]
- D113.1 `EnsureVisible`：`visible=Math.Max(1, FullyVisibleRowCount-1)`（少算 1 行即留 1 行余量）；`idx<_vPos → _vPos=idx`；`idx>=_vPos+visible → _vPos=Math.Max(0, idx-visible+1)`；后 ClampVPos+UpdateVScroll+Invalidate。[LLV:192-205]
- D114.1 `SelectRow`：越界 return；清空选中、加 index、`_anchorIndex=index`、EnsureVisible、SelectedIndexChanged、Invalidate。[LLV:147-156]
- D114.2 `ClearSelection`：空则 return；清空、`_anchorIndex=-1`、事件、Invalidate。[LLV:158-165]
- D114.3 跳行 `OnGoto`：`long.TryParse` 失败或 `<1` → AlertForm「请输入有效行号」Information；`ln>TotalLines` → AlertForm「超出范围，共 {virtualSize:N0} 行」Information；成功 `SelectRow(ln-1)+Focus()`。[LFRC:2466-2474]

### G.4 搜索流水线（对应条目 116-123）
- D116.1 `SearchHistoryStore`（静态单例，跨文件全局）：持久化 `%Temp%\wxd_files_winforms\search_history.json`；`MaxHistory=50`；`Add` 先 `RemoveAll(同 Keyword+CaseSensitive+UseRegex)` 再 `Insert(0,...)`，超 50 删尾部（去重置顶、最新在前）；`GetHistory` 返回副本；写盘后台 Task 用 `AtomicFileWriter.TryWriteAllText`；`Clear` 删文件。[SHS:19-113]
- D116.2 搜索下拉：`ThemeComboBox{DropDownStyle=DropDown, FlatStyle=Flat, AutoCompleteMode=SuggestAppend, AutoCompleteSource=ListItems}`；Enter 键 `OnSearch()`；`SelectedIndexChanged→OnSearchHistorySelected`：恢复 Aa/.* 复选框状态并立即 OnSearch；构造时 `RefreshSearchHistory()`（临时解挂事件防递归，保当前输入与光标）。[LFRC:181-193,2742-2773]
- D117.1 开关：「Aa」=`_chkCaseSensitive`，「.*」=`_chkRegex`。[LFRC:195-196]
- D117.2 `BuildLineMatcher`：正则时 `caseSensitive ? RegexOptions.None : IgnoreCase`，`regex.IsMatch(line)`；否则 `StringComparison.Ordinal/OrdinalIgnoreCase` 的 `line.Contains(keyword, cmp)`。[LFRC:2567-2577]
- D118.1 cacheKey 格式：`$"{keyword}|{caseSensitive}|{useRegex}"`（keyword 为搜索框 Trim 后文本，布尔为 True/False 字符串）。[LFRC:2511-2514]
- D118.2 四级流水线判定顺序（`EnsureSearchReadyAsync`）：(a) 空关键词→`_lblSearchPos=""` return false；(b) `_lineOffsets==null`→`_lblSearchPos="请等待索引完成"`；(c) key==`_lastSearch`：有活跃 `_searchCts` 则返回 `TryGetRecentSearch(key)!=null && Count>0`（部分结果可导航），否则 true（0 匹配也算就绪）；(d) `_recentSearches` 命中且 `IsSealed`→用缓存：`_searchCts=null/_lastSearch=key/_searchCurrentIndex=-1/_lastNavigatedMatchLine=-1/_hasuserNavigated=false`，Count>0 则 `NavigateTo(IndexOfClosest(GetCurrentLine()))` 否则 `_lblSearchPos="搜索完成，0 个匹配（缓存）"`；(e) `await FileCacheStore.TryGetSearchResultAsync`（await 回来后 `CurrentSearchKey()!=key` 丢弃），命中同上且 `PutRecentSearch`；(f) 全未命中→后台搜索。[LFRC:2637-2739]
- D118.3 控件内 LRU：`MaxRecentSearchesBytes=800L*1024*1024`（800MB）、`MaxRecentSearchesCount=5`；`PutRecentSearch` 先移除同 key 旧条目（字节数扣减）、AddLast、超字节或超条数从头部（最旧）淘汰；字节估算=`results.EstimatedBytes`；`TryGetRecentSearch` 命中不移除不改 LRU 顺序。[LFRC:72-75,2520-2564]
- D118.4 后台搜索启动时序：`_searchCts?.Cancel()` 后新建；`_lastSearch=key`；`_lblSearchPos="搜索中..."`；重置 `_searchCurrentIndex=-1/_lastNavigatedMatchLine=-1/_hasuserNavigated=false/_autoJumpTried=0/_searchProgressQueued=0`；先 `PutRecentSearch(key, 空容器)` 再把同一引用交给后台任务（防链表并发）；`SearchHistoryStore.Add(keyword,caseSensitive,useRegex)+RefreshSearchHistory()`；`curLine=GetCurrentLine()`；`Task.Run(DoSearch)`。[LFRC:2718-2738]
- D118.5 定位锚点 `ResolveSearchAnchor(topLine,visibleRows,firstSelected)`：`firstSelected` 在 `[topLine, topLine+visibleRows)` 内用它，否则 `topLine+visibleRows/2`（视口中心）。[LFRC:2483-2504]
- D119.1 并行阈值 `ParallelSearchLineThreshold=50_000`：`total>5万` → 并行分块；否则 `ScanLinesSequential` 单线程顺序。[LFRC:117,2804-2867]
- D119.2 并行搜索：`ComputeLineBoundsForBlocks`（复用字节块边界，二分 `LowerBound(off,blockStart)` 得首行、`LowerBound(off,blockEnd)-1` 得末行；第 0 块强制从 0 行起、最后一块到最后一行）；`Parallel.For(0,totalBlocks, MaxDegreeOfParallelism=4)`；每块独立 FileStream(65536,RandomAccess,FileShare.ReadWrite) 逐行 `ReadLineWithStream`+matcher；取消的块不 Publish；`results.Publish(block, local.ToArray())`（块号即行号顺序，段天然有序）；`Interlocked.Increment(completedCount)` 后 `QueueSearchProgress(done,totalBlocks)`+`TryAutoJump`；全部完成 `results.Seal()`→回 UI `OnSearchComplete`。[LFRC:2819-2855,2964-2990]
- D119.3 顺序扫描 `ScanLinesSequential`：逐行 `ReadLine`（共享 `_readStream` 加锁）；命中攒 `local`，`local.Count>=SearchSegmentLines(65536)` → `results.AppendSegment(local.ToArray())` 并清空（65536 行/段发布）；每 1024 行（`(i&1023)==1023`）`QueueSearchProgress(1,1,i,total)` 且 autoJump 时 `TryAutoJump`；收尾剩余段 AppendSegment；取消返回 true（不 Seal）；否则 `Seal()` 返回 false。[LFRC:119,2881-2909]
- D119.4 进度单飞闸 `QueueSearchProgress`：`Interlocked.CompareExchange(ref _searchProgressQueued,1,0)!=0` 直接 return（最多一个委托排队）；回 UI 时 `_lastSearch!=currentKey` 忽略；多块文案「搜索中... {count:N0} 个匹配 ({done}/{total}块)」、单块「搜索中... {count:N0} 个 ({pct}%)」其中 `pct=(scannedLines+1L)*100/totalLines`。[LFRC:2580-2604]
- D120.1 `NavigateTo(results,index)`：`_searchCurrentIndex=index`；`SelectRow(results[index])+Focus()`；`_lastNavigatedMatchLine=line`；`_lblSearchPos=$"搜索：第{index+1:N0}/{results.Count:N0}个"`；`RefreshCurLineLabel()`。[LFRC:3005-3015]
- D120.2 自动跳转 `TryAutoJump`：`_hasuserNavigated || Count==0 || curLine<0` 直接 return；`idx=IndexOfClosest(curLine)`；`|match-anchor|>AutoJumpProximityLines(1000)` 不跳（并行先到的远处块不带走用户）；`CompareExchange(_autoJumpTried,1,0)` 只跳一次；回 UI 时 key 不符或已手动跳转忽略。[LFRC:125,2607-2622]
- D120.3 `OnSearchComplete`：key 不符忽略；`_ = FileCacheStore.PutSearchResultAsync(...)` 后台写盘（内存存引用）；Count>0 且未手动跳转 → `NavigateTo(IndexOfClosest(GetCurrentLine()))`，已手动跳转 → `_lblSearchPos=$"搜索完成，共 {results.Count:N0} 个匹配"`；Count==0 → `_lblSearchPos="搜索完成，0 个匹配"`。[LFRC:2936-2962]
- D120.4 `|<` 首条：`NavigateTo(results,0)`；`>|` 末条：`NavigateTo(results,Count-1)`；两者前置：EnsureSearchReadyAsync 不可用且搜索中 → `_lblSearchPos="搜索中，请稍候..."`；无结果 AlertForm「无匹配项」；均置 `_hasuserNavigated=true`。[LFRC:3132-3172]
- D120.5 `‹` 上一个：`userHasMovedAway()` 为真（`_lastNavigatedMatchLine<0`、或选中行≠上次命中行、或 `|TopIndex-命中行|>visibleRows`）→ 以当前行重定位：`idx2=IndexOfNearest(curLine)`，若 `results[idx2]>=curLine` 则 `idx2--`；`idx2<0` → AlertForm「已到顶部，没有更多匹配项」；否则 NavigateTo(idx2)。未走远：`_searchCurrentIndex<=0` → 同文案；否则 `NavigateTo(_searchCurrentIndex-1)`。`›` 下一个对称：`results[idx2]<=curLine` 则 `idx2++`；`idx2>=Count` → AlertForm「已到底部，没有更多匹配项」；否则 `_searchCurrentIndex+1`。均先置 `_hasuserNavigated=true`。[LFRC:3017-3130]
- D121.1 正向导出 `OnExport` 守卫顺序：无文件「请先打开文件」→空关键词「请先输入搜索关键词」→`_lineOffsets==null`「请等待索引完成」→`key!=_lastSearch` 则 `StartSearchForExport(keyword,false)`→缓存结果 `!IsSealed` 则「搜索尚未完成，请等待搜索完成后再导出」→null 或 0 匹配则 `StartSearchForExport(keyword,false)`→否则 `DoExport(results)`。[LFRC:3174-3223]
- D121.2 导出并发闸：`Interlocked.CompareExchange(ref _exportRunning,1,0)!=0` → AlertForm「当前有导出正在运行，请稍后重试」（不取消覆盖）；成功后 `ShowCancelExport()`（取消按钮 Enabled+Visible 并摆在进度文字前）。[LFRC:1239-1245,3528-3544]
- D121.3 上下文区间合并算法：匹配行号全局升序顺序遍历；`start=lineIdx>ctx?lineIdx-ctx:0`；`end=Math.Min(lastLine, lineIdx+ctx)`（lastLine=最后行号）；`start<=lastEnd+1`（相邻或重叠）就地 `lastEnd=max(lastEnd,end)`；否则先收上一区间再开新区间；结尾收最后一区间；总行数=`Σ(e-s+1)`。[LFRC:3550-3580]
- D121.4 正向导出命名：`filterPart=SanitizeFileName(_lastSearch.Split('|')[0], 50)`；`timestamp=DateTime.Now.ToString("yyyyMMddHHmmssfff")`；有过滤词 `{SanitizeFileName(fileName,200)}.{filterPart}.{timestamp}{sourceExt}`，无过滤词 `{SanitizeFileName(fileName,200)}.{timestamp}{sourceExt}`；输出到源文件同目录。[LFRC:3535-3590]
- D121.5 `SanitizeFileName`：`Path.GetInvalidFileNameChars()` 与控制字符替换 '_'；`TrimStart(' ','.').TrimEnd(' ','.')`；全空返回 "_"；超 maxLength 截断再 TrimEnd(' ','.')。[LFRC:3657-3688]
- D121.6 写盘与完成：FileStream(RandomAccess,FileShare.ReadWrite)+`StreamWriter(outPath,false,Encoding.UTF8)`；逐区间逐行 `ReadLineForExport`（返回 null 抛 `EndOfStreamException($"源文件第 {lineIdx+1} 行读取失败")`）；每 65536 行（`(exported&0xFFFF)==0`）`ReportExportProgress("导出中",...)`；成功 AlertForm「导出完成！\n\n文件: {outName}\n路径: {dir}\n行数: {totalLines:N0}\n匹配行: {results.Count:N0}\n上下行数: {contextLines}」标题「导出成功」+`FileExported`；失败 AlertForm「导出失败: {ex.Message}」Error+Status「导出失败」；finally `!done`（取消/失败）删 outPath；取消 Status「导出已取消」。[LFRC:3602-3655]
- D123.1 `ReportExportProgress` 节流：写盘循环每 65536 行看一次表；距上次上报 `<250ms` 跳过；文案 `$"{verb} {done:N0}/{total:N0} 行 ({pct}%)"`。[LFRC:1205-1216]
- D123.2 反向导出 `OnReverseExport` 守卫同正向；未封口文案「搜索尚未完成，请等待搜索完成后再反向导出」。[LFRC:3252-3300]
- D123.3 `DoReverseExport`：`exportCount=totalLines-excludedCount`；命名 `{SanitizeFileName(fileName,200)}.{filterPart}_排除.{timestamp}{sourceExt}`（无过滤词 `{...}_排除.{timestamp}{sourceExt}`）；双游标顺序推段数组（NextMatch）跳过匹配行、其余行 `sw.WriteLine`；进度同 65536 行/250ms 节流（verb「反向导出中」）；成功 AlertForm「反向导出完成！\n\n文件: {outName}\n路径: {dir}\n总行数: {totalLines:N0}\n排除行: {excludedCount:N0}\n导出行: {exported:N0}」标题「导出成功」+`FileExported`；取消 Status「反向导出已取消」；失败 AlertForm「反向导出失败: {ex.Message}」+Status「反向导出失败」；未 done 删产物。[LFRC:3344-3474]
- D123.4 `DoSearchAndExport/DoSearchAndReverseExport`：`ScanLinesSequential(curLine:-1, autoJump:false)`（导出扫描不做自动跳转）；成功 `PutSearchResultAsync` 后台写盘后 NavigateTo 最近匹配并 DoExport/DoReverseExport；0 匹配 `_lblSearchPos="未找到匹配，无法导出"/"未找到匹配，无法反向导出"`+Status「未找到匹配行」；finally `ReleaseSearchCts(token)`（凭 token 比对防误清新 CTS）。[LFRC:2921-2933,3303-3512]
- D123.5 取消导出：`OnCancelExport` 按钮 Enabled=false、`_exportCts?.Cancel()`（吞异常）；导出线程 finally 自删半截产物并 `ReleaseExport`（`Interlocked.Exchange(_exportRunning,0)`、token 比对清 CTS、UI 隐藏取消按钮时再确认 `_exportRunning==0`）。[LFRC:1218-1253]
- D123.6 `StartSearchForExport`：取消旧搜索、新建空容器进 LRU、`Status($"正在搜索 \"{keyword}\"...")`、后台跑搜索+导出；`_autoJumpTried=0`、`_searchProgressQueued=0`。[LFRC:3225-3249]

### G.5 格式化引擎（对应条目 124-127）
- D124.1 上下文行数：默认文本 "0"；KeyPress 只放行控制字符与数字；Up/Down 步进 ±1；MouseWheel ±1；值 `Math.Clamp(v,0,999)`；读取 `ContextLines` 解析失败按 0、成功 Clamp(0,999)。[LFRC:215-226,423-437]
- D125.1 双击详情弹窗 `OnDoubleClick`：先 `SelectRow(idx)`；缓存文本空则 return；`ReadLineFull` 读全文（不截断、64MB 上限带 truncated 标记）；窗体 `Text=$"行 {idx+1} — {FormatSize(UTF8 字节数)}"`、950x550、CenterParent、MinimizeBox/MaximizeBox=true、Icon=WindowIcons.Logs、ShowInTaskbar=false；isFullTruncated 时 MessageBox「该行内容超过 64MB，已截断显示前 64MB。{NewLine}行号：{idx+1}」标题「内容过大」Warning。[LFRC:1418-1448]
- D125.2 弹窗结构：顶部 `ThemeSegmented{Items=["格式化","原始"], ActiveIndex=0}`；RichTextBox 只读、Font=Theme.Code、初始 Text=「正在格式化...」；「原始」→ WordWrap=true+仅垂直滚动条+`rtb.Text=fullLine`；「格式化」→ Text=「正在构建 RTF...」、WordWrap=false+双滚动条、Deadline 5s 后台 `BuildRtfForLine(formattedText)`，失败/超时回退显示 fullLine；窗体 Show 后后台 `BuildFormattedText(fullLine)`（失败回退 fullLine），再 Deadline 5s `BuildRtfForLine` 自动显示。[LFRC:1450-1512]
- D125.3 `Deadline`：`FromSeconds(s)=UtcNow.Ticks+(long)(s*TicksPerSecond)`；`Default=2.0s`；`ThrowIfExpired` 抛 `InvalidOperationException("__DEADLINE_EXPIRED__")`；`BuildFormattedText` 捕获该异常与其它异常均回退返回原始行。[LFRC:1527-1557]
- D126.1 顶层分段 `ExtractTopLevelSegments`：`{...}` 记 JsonObject；`[...]` 仅当 `JsonDocument.Parse` 成功且 RootElement 为 Array 才记 JsonArray（否则普通文本）；`【...】` 记 BracketBlock（内部嵌套【只计数、遇】配对、内部跳过 {}/[]）；其余为 PlainText（`FlushPlainSegments` 跳过纯空白段）。[LFRC:1560-1716]
- D126.2 `AppendFormattedJson` 顺序：`TryBeautifyJson` 成功即用；失败且 `{` 开头 `TryConvertEqualsToJson`；失败且 `[` 开头 `TryConvertArrayToJson`；全失败原样保留（段前补空行）。[LFRC:1731-1769]
- D126.3 `TryBeautifyJson`：`JsonDocument.Parse` 成功 → `JsonSerializer.Serialize(WriteIndented=true, Encoder=JavaScriptEncoder.UnsafeRelaxedJsonEscaping)`；失败 → `FixUnquotedKeys` 有变化再 Parse/Serialize；仍失败返回 null。[LFRC:1959-1984]
- D126.4 `FixUnquotedKeys`：字符串内原样复制（`\` 转义、`'`/`"` 定界）；遇 `{`/`[`/`,` 后跳过空白，读字母数字/下划线起始的 key（字符集 字母数字 _ . # @ -），后跟空白+`:`或`=` → 补双引号并把 `=` 归一为 `:`。[LFRC:1987-2037]
- D126.5 `TryConvertEqualsToJson`：要求 `{...}` 包裹；inner 含 `":"` 直接 null（标准 JSON 交给 FixUnquotedKeys）；`SplitTopLevelEntries` 拆条目；`eqCount>=totalEntries/2.0`（过半是 = 格式）才转换；输出两空格缩进 `"key": AppendJsonValue(val)`，无 `=` 条目 AppendJsonValue 原样。[LFRC:2040-2085]
- D126.6 `AppendJsonValue`：空→`""`；true/false/null 原样；long/double 可解析原样（数字不加引号）；含 `{` 或 `[` 原样；否则加双引号（不转义，仅显示用）。[LFRC:2166-2179]
- D126.7 `TryConvertArrayToJson`：inner 以 `{` 开头跳过；每个顶层条目都含 `{` 才转；条目内先 `TryBeautifyJson` 再 `TryConvertEqualsToJson`；prefix 并到首行、其余行加两空格缩进。[LFRC:2087-2145]
- D126.8 `AppendFormattedBracketBlock`：去外层【】；内部空白则原样；扫第一个 `{` 或 `[`：找到则前缀截取标识符字符（字母数字/下划线）输出一行、JSON 美化（失败原样输出）、后缀输出「剩余: {suffix}」；找不到 JSON 按逗号 Split(RemoveEmptyEntries|TrimEntries) 每行一条。[LFRC:1771-1850]
- D126.9 `AppendFormattedPlainText` 判定顺序：`text=raw.Trim().TrimStart(',').TrimEnd(',')`；空 return；含 `<=` 或 `->` 视为 Java 堆栈 → 按 `<=` Split(None)、每段 `Trim().TrimEnd("<= ".ToCharArray()).Trim()`、非首段前加两空格缩进；含中文（0x4E00-0x9FFF）整行保留不拆；否则含 `=` 或 `：` 按逗号 Split(RemoveEmptyEntries|TrimEntries) 每行一条；否则整段保留。[LFRC:1852-1903]
- D127.1 `BuildRtfForLine`：`formattedText.Length>512*1024` 返回 null（改用纯文本）；RTF 头 `\rtf1\ansi\ansicpg{Encoding.Default.CodePage}`、字体 Consolas、色表 8 项（0 空、1 蓝(0,122,204)、2 绿(22,138,8)、3 紫(156,39,176)、4 灰(117,117,117)、5 橙(216,67,21)、6 蓝(0,121,203)、7 前景(30,30,30)）、`\f0\fs20`；每 256 行 `deadline.ThrowIfExpired()`。[LFRC:2189-2205]
- D127.2 行级着色：trimmed 以 `{`/`[` 开头进入 JSON 模式（整行 `\cf1` 蓝），该行以 `}`/`]` 结尾退出；非 JSON 行逐 token：JsonBlock `\cf1`（内部换行 `\par`）、KeyValuePair key `\cf5`+`=` `\cf7`+value `\cf6`（无 `=` 整体 `\cf5`）、QuotedString `\cf2`、Number `\cf3`、BooleanNull `\b\cf4...\b0`、PlainText `\cf7`。[LFRC:2206-2261]
- D127.3 `EscapeRtf`：按 `Encoding.Default` 逐字节 `\'HH` 十六进制编码；`\`→`\\`；`{`→`\{ `、`}`→`\} `（带尾空格）；LF→`\par `；CR 丢弃。[LFRC:2266-2284]
- D127.4 `TokenizeLine` 顺序：1) `{` FindJsonEnd 成功 → JsonBlock(BeautifyJson 失败原样)；2) `[` 同上；3) KV 正则 `^([\w.@\-]+)\s*=\s*([^,\s;\]\}\)]+)`；4) `"`/`'` 引号串（`\` 跳转义）；5) 数字（可选负号；字符集 0-9 . e E + - f d m；`+`/`-` 前非 e/E 终止；末尾回退非 数字/./f/d/m 字符）；6) true/false/null（false 长 5 其余 4）；7) PlainText 累积到 `{ [ " '`、`word=`、数字、关键词为止；每 256 字符 deadline 检查。[LFRC:2288-2420]
- D127.5 `FindJsonEnd`：深度计数嵌套、字符串内跳过（`\` 转义）、每 512 字符 `ThrowIfExpired`；depth 归 0 返回索引否则 -1。[LFRC:2425-2446]
- D127.6 渲染超时：初次自动渲染 Deadline 5s；分段切换再渲染 Deadline 5s；`BuildFormattedText` 格式化本体 Deadline 2s（Default）；所有超时/异常均回退纯文本显示。[LFRC:1483-1509,1527-1557]

### G.6 查看器外壳（对应条目 128-134）
- D128.1 `OpenFile` 页签复用：遍历 TabPages（跳过 Text=="欢迎"），`tab.Tag is string path && path.Equals(filePath, OrdinalIgnoreCase)` → 只 `SelectedTab` 并 return；否则新 TabPage `Text=Path.GetFileName(filePath)`、`Tag=filePath`、`ToolTipText=filePath`。[LFV:920-939]
- D128.2 打开时序：`File.Exists` 失败 AlertForm「文件不存在: {filePath}」Error 并 Dispose reader；`reader.Open(filePath)` 在挂载前同步执行（先同步加载前 50 行并启动索引）；欢迎页是唯一页签时先 `Clear()+Dispose()` 再挂新页签；`RedrawSuspended` 内 Add+SelectedTab+`tabPage.CreateControl()`+铺一遍皮肤底色+`AddCloseButtonToTab()`；`reader.FileClosed` → `CloseTab(_tabContent.SelectedIndex)`；`reader.FileExported` → 目录有效时 `LoadFilesAsync()`。[LFV:942-988]
- D128.3 页签关闭 X：左键命中区 `closeRect=(tabRect.Right-16, tabRect.Top+4, 12, 12)` → `CloseTab(i)`；右键 `tabRect.Contains(e.Location)` → 屏幕坐标弹菜单；绘制 X 在 `(tabRect.Right-18, tabRect.Top+6, 12, 12)`，1.5f 笔两斜线（命中区与绘制区错位 2px）；X 颜色选中 `Theme.Mix(Accent,White,0.5f)` 否则 Muted。[LFV:991-1015,1064-1070]
- D128.4 页签绘制（OwnerDrawFixed）：先按 `Theme.P.Window` 铺本格防系统灰；圆角矩形 `(tabRect.X+2, tabRect.Y+2, W-4, H-2+选中时2)`，半径 `Theme.P.Radius+2`，选中底色 Accent/边框 Accent/文字 AccentText，未选中 Selection/SelectionText；文字矩形 `(X+10, Y+4, W-32, H-8)` 用 EndEllipsis；选中时底部补 2px Accent 盖线。[LFV:1017-1081]
- D128.5 右键页签菜单：三项——「关闭当前页签」`CloseTab(tabIndex)`；「关闭其它页签」Enabled=`TabPages.Count>1`、倒序关非当前；「关闭全部页签」Enabled=`Count>0` → `CloseAllTabs()`；菜单 `ShowImageMargin=false`。[LFV:1140-1170]
- D128.6 ▼ 标签列表：每页签一项、Text=页签标题、当前页 Checked 且 ListBold 字体；点击 `SelectedIndex=idx`；`menu.Show(btn, (0, btn.Height))`；按钮定位 `(_tabPanel.Width-size-6, 4, size=Theme.P.ButtonHeight, size)`。[LFV:217-229,1109-1137]
- D128.7 `CloseTab`：越界 return；先遍历子控件找 `LargeFileReaderControl` 调 `Cleanup()`（先清资源再移除页签）；`RemoveAt`；`_lstFiles.SelectedItems.Clear()`；无页签时恢复 MakeWelcomePage（欢迎页文案「在左侧文件列表中选择文件打开\n或点击"打开文件"按钮」）。[LFV:294-310,1085-1107]
- D128.8 `CloseAllTabs`：先记 `count=TabPages.Count`，循环 `CloseTab(0)` count 次（防欢迎页无限循环）；`OnFormClosing` 先 Stop+Dispose 防抖计时器、Cancel+Dispose `_loadingCts`、再 `CloseAllTabs()`。[LFV:1172-1206]
- D129.1 `Cleanup`（关页签/换文件统一）顺序：`_cancel=true`→停 `_timer`/`_timerScroll`→`_indexCts?.Cancel()`→`_exportCts?.Cancel()`→记 oldPath→`_indexReady=false/_partialMaxLine=0/_indexBytesDone=0/_lastIndexPct=-1`→`_filePath=null/_lineOffsets=null/_blockResults.Clear()`→`_searchCts?.Cancel()`→`_searchCurrentIndex=-1/_lastNavigatedMatchLine=-1/_lastSearch=""`→`_recentSearches.Clear()+_recentSearchesBytes=0`→`FileCacheStore.UnloadFile(oldPath)`（只清内存、磁盘缓存保留）→`SetTotalLines(0)`→`_cache.Clear()+_cS=_cE=-1`→锁内 `_readStream.Dispose()=null`→句柄存活则同步清 `_lblSearchPos=""`/「缓存：0B」/「行：1」/`_txtDetail`/tooltip（不清修改日期/大小/行数三个元信息 Label）。[LFRC:3772-3824]
- D130.1 `FileExported` 触发点：正向导出成功 AlertForm 之后、反向导出成功 AlertForm 之后，均 try 包裹；外壳订阅后刷新文件列表。[LFRC:3444-3456,3629-3636, LFV:947-951]
- D131.1 换行处理：所有行读取路径 `Encoding.UTF8.GetString(...).TrimEnd(GlobalConst.CrChar, GlobalConst.LfChar)`（固定 UTF-8、逐行 TrimEnd CR/LF）；索引单线程与 ScanBlock 均按 LF 字节断行（行起始=LF 位置+1）；文件末尾无 LF 的最后一行计入；文件末尾 LF 产生的虚拟行在单线程（`off[^1]>=_fileLength` 移除）与 `MergeBlockLineStarts`（`merged[w-1]>=fileLength → w--`）两处都剔除。[LFRC:613-614,736-757,879-898,928-948,1118-1139]
- D132.1 三级截断常量：`DISPLAY_LINE_LIMIT=8*1024`（8KB 列表显示）；`DETAIL_LINE_LIMIT=256*1024`（256KB 详情框）；`FULL_LINE_LIMIT=64*1024*1024`（64MB 整行读取上限）。[LFRC:83-85]
- D132.2 列表显示截断：`TruncateLineText` 长度>8KB → 前 8KB+`"...更多"`；ReadLine/首屏/ReadLineWithStream 共用。[LFRC:1060-1066,1157-1159]
- D132.3 详情框 `UpdateDetail`：取最小选中行号（多选只显示首行）；`ReadLineFull` 读完整行（超 64MB 置 truncated）；`full.Length>256KB` 只显示前 256KB；tooltip `$"行 {idx+1:N0} — {FormatSize(lineBytes)}{note}"`，lineBytes 直接用偏移表 O(1) 计算；note 三态：over64「（超过 64MB，已截断）」、capped「（超大行，仅显示前 256KB，双击查看完整）」、多选「（已选 {selCount} 行，显示首行）」；无选中或越界清空文本框与 tooltip。[LFRC:1363-1403]
- D132.4 整行读取：`ReadLineFull` 与 `ReadLineForExport` 均 `lineLen=Math.Min(e-s, FULL_LINE_LIMIT)`（超长行实际截为前 64MB）；>64MB 双击弹窗警告文案「该行内容超过 64MB，已截断显示前 64MB。\n行号：{idx+1}」标题「内容过大」Warning。[LFRC:1255-1286,1444-1448]
- D133.1 窗体标题跟随：`OnTabSelectedChanged` 有选中页签 `Text=$"日志分析{dirText} - {Path.GetFileName(path)}"`（dirText=有目录时 `$" - {_currentDir}"`），无选中 `Text=$"日志分析{dirText}"`；换目录时 `UpdateTitle` 同步。[LFV:569-575,1180-1191]
- D134.1 系统图标：`SHGetFileInfo(扩展名小写, 0, out shfi, sizeof, SHGFI_ICON|SHGFI_SMALLICON|SHGFI_USEFILEATTRIBUTES)`（0x100|0x1|0x10，用扩展名+USEFILEATTRIBUTES 避免 Shell 缓存锁文件）；ImageList 16x16 Depth32Bit；默认项以 ".txt" 取图标存键 "file"；按扩展名键缓存，失败回 "file"。[LFV:34-52,168-175,872-893]

### G.7 提示文案全集（触发条件）
- 加载失败：「加载文件失败:{NewLine}{ex.Message}」Error——扫描目录异常。[LFV:697]
- 文件不存在：「文件不存在: {filePath}」Error——外壳打开前 [LFV:957] 与控件 Open [LFRC:547] 两处。
- 空目录列表：「未找到文本文件」单项 Muted 色、计数「共 0 个文件」。[LFV:793,825]
- 扫描中：「加载中...」。[LFV:676]
- 跳行非法：「请输入有效行号」Information——非数字或 <1。[LFRC:2469]
- 跳行越界：「超出范围，共 {virtualSize:N0} 行」Information——ln>TotalLines。[LFRC:2471]
- 索引未完成时搜索/导出：「请等待索引完成」——`_lblSearchPos` 文案（搜索）[LFRC:2647] 与 AlertForm（导出）[LFRC:3191,3268]。
- 索引过程消息：「前 {loaded} 行已加载，正在构建索引...」[LFRC:625]；「正在构建索引 {pct}%（{scanned}）」[LFRC:1024]；`_lblFileLines`「行数：索引中 {pct}%（{scanned}）」/「行数：已构建 {N:N0} 行（扫描 {pct}%）」[LFRC:1018-1020]。
- 索引失败：「行索引构建失败：{msg}」Error + Status「行索引构建失败」+ `_lblFileLines`「行数：索引失败」。[LFRC:709-712]
- 搜索状态：「搜索中...」[LFRC:2723,3235]；「搜索中... {N:N0} 个匹配 ({done}/{total}块)」[LFRC:2582]；「搜索中... {N:N0} 个 ({pct}%)」[LFRC:2584]；「搜索中，请稍候...」[LFRC:3056,3097,3139,3159]；「搜索完成，0 个匹配」[LFRC:2960]；「搜索完成，0 个匹配（缓存）」[LFRC:2685,2713]；「搜索完成，共 {N:N0} 个匹配」[LFRC:2953]；导航定位「搜索：第{index+1:N0}/{Count:N0}个」[LFRC:3013]。
- 导航无结果：「无匹配项」Information——|< ‹ › >| 无结果。[LFRC:3061,3103,3145,3165]
- 导航到顶/底：「已到顶部，没有更多匹配项」/「已到底部，没有更多匹配项」Information。[LFRC:3074,3083,3116,3125]
- 导出守卫：「请先打开文件」[LFRC:3179,3257]；「请先输入搜索关键词」[LFRC:3186,3263]；「搜索尚未完成，请等待搜索完成后再导出」[LFRC:3211]；「搜索尚未完成，请等待搜索完成后再反向导出」[LFRC:3288]；「当前有导出正在运行，请稍后重试」[LFRC:3357,3530]。
- 导出过程：「正在准备导出...」[LFRC:3543]；「正在准备反向导出...」[LFRC:3370]；「正在导出 {totalLines} 行到 {outName}...」[LFRC:3593]；「正在反向导出 {exportCount} 行到 {outName}...」[LFRC:3389]；节流「导出中 {done:N0}/{total:N0} 行 ({pct}%)」[LFRC:1215]。
- 导出结果：「导出完成！\n\n文件: {outName}\n路径: {dir}\n行数: {totalLines:N0}\n匹配行: {results.Count:N0}\n上下行数: {contextLines}」标题「导出成功」[LFRC:3632-3634]；「反向导出完成！\n\n文件: {outName}\n路径: {dir}\n总行数: {totalLines:N0}\n排除行: {excludedCount:N0}\n导出行: {exported:N0}」标题「导出成功」[LFRC:3447-3454]；「导出已取消」/「反向导出已取消」[LFRC:3624,3439]；「导出失败: {ex.Message}」/「反向导出失败: {ex.Message}」Error + Status「导出失败」/「反向导出失败」[LFRC:3642-3643,3462-3463]；搜索后 0 匹配「未找到匹配，无法导出」/「未找到匹配，无法反向导出」+ Status「未找到匹配行」[LFRC:3502,3331]。
- 清理缓存：「当前未打开文件」Information——无文件点清理 [LFRC:2780]；成功「已清理当前文件的搜索缓存」Information [LFRC:2793]（同时清 `_recentSearches`、重置 `_lastSearch`、`_lblSearchPos=""`）。
- 切割：「文件 {名} 总行数 {N:N0}，\n超过显示上限，将按照每 500,000,000 行一个文件进行切割。\n\n切割后文件示例：\n  {base}-0{ext}\n  {base}-1{ext}\n  ...\n\n共切割为 {fileCount} 个文件，是否继续？」标题「文件切割」Warning[LFRC:3701-3707]；表头确认「是否在每个分片文件顶部保留首行作为表头？\n\n选择"确定"保留（推荐），选择"取消"不保留。」[LFRC:3720-3721]；进行中「正在切割文件...」/「正在切割文件... ({current}/{total}, {percent}%)」[LFRC:3726,3740]；完成「切割完成，共生成 {N} 个文件」+ AlertForm「文件切割完成！\n\n原始文件：{名}\n总行数：{N:N0}\n切割文件数：{N}\n\n请分别打开切割后的文件进行查看。」[LFRC:3749-3757]；失败「文件切割失败：{ex.Message}」Error + Status「文件切割失败」+ `_lblFileLines`「行数：切割失败」[LFRC:3764-3766]。
- 超大行弹窗：「该行内容超过 64MB，已截断显示前 64MB。\n行号：{N}」标题「内容过大」Warning——双击行且行字节数>64MB。[LFRC:1447]
- 详情框 tooltip：「行 {idx+1:N0} — {size}{（超过 64MB，已截断）/（超大行，仅显示前 256KB，双击查看完整）/（已选 N 行，显示首行）/空}」。[LFRC:1398-1402]
- 状态栏元信息：「最后修改：{yyyy-MM-dd HH:mm:ss}」「大小：{FormatSize}」「行数：索引中.../行数：{N:N0}」「缓存：{FormatSize}」「行：第{N:N0}行」「行：1」初始。[LFRC:562-569,1409-1416]
- 入口异常 Toast：「无法打开日志分析：{ShortText(ex.Message)}」Error 5000ms。[FB:1996]

**WPF 对照（§G）**：**全部未移植**。wxd.files.wpf 下日志阅读器不存在：[MainWindow.xaml.cs:182](file:///D:/work/wxd.files.wpf/MainWindow.xaml.cs) 仅 `Toast.ShowToast("日志分析窗口（WPF 版）待接入", ToastKind.Info, 1600)` 占位。缺 LargeFileViewer 外壳（文件树+页签）+ LargeFileReaderControl（索引引擎/搜索/导出/切割/详情弹窗）+ LineListView 自绘虚拟滚动控件。逻辑层 FileCacheStore/SearchHistoryStore/FileSplitter 随 csproj 链接可用，但索引/搜索核心在 LFRC 控件内、未拆出，移植时需连同控件重写（WPF 无 LineListView 等价物，须用虚拟化 ItemsControl 或 DrawingContext 自绘）。

---

## H. 主题 / 壁纸 / 弹窗 / 设置 / 启动 / 更新 / 笔记 / 命令规则

> 证据路径基址 [wxd.files.winforms/](file:///D:/work/wxd.files.winforms/wxd.files.winforms/)。缩写：`Theme:`=[Theme.cs](file:///D:/work/wxd.files.winforms/wxd.files.winforms/Theme.cs)、`TR:`=[ThemeRefresh.cs](file:///D:/work/wxd.files.winforms/wxd.files.winforms/ThemeRefresh.cs)、`TC:`=[ThemeControls.cs](file:///D:/work/wxd.files.winforms/wxd.files.winforms/ThemeControls.cs)、`AB:`=[AppBackground.cs](file:///D:/work/wxd.files.winforms/wxd.files.winforms/AppBackground.cs)、`WF:`=[WallpaperForm.cs](file:///D:/work/wxd.files.winforms/wxd.files.winforms/WallpaperForm.cs)、`SF:`=[SettingsForm.cs](file:///D:/work/wxd.files.winforms/wxd.files.winforms/SettingsForm.cs)、`AL:`=[AlertForm.cs](file:///D:/work/wxd.files.winforms/wxd.files.winforms/AlertForm.cs)、`TF:`=[ToastForm.cs](file:///D:/work/wxd.files.winforms/wxd.files.winforms/ToastForm.cs)、`WI:`=[WindowIcons.cs](file:///D:/work/wxd.files.winforms/wxd.files.winforms/WindowIcons.cs)、`PG:`=[Program.cs](file:///D:/work/wxd.files.winforms/wxd.files.winforms/Program.cs)、`SIG:`=[SingleInstanceGuard.cs](file:///D:/work/wxd.files.winforms/wxd.files.winforms/SingleInstanceGuard.cs)、`UH:`=[UpdateHelper.cs](file:///D:/work/wxd.files.winforms/wxd.files.winforms/UpdateHelper.cs)、`UNF:`=[UpdateNotifyForm.cs](file:///D:/work/wxd.files.winforms/wxd.files.winforms/UpdateNotifyForm.cs)、`UF:`=[UpdateForm.cs](file:///D:/work/wxd.files.winforms/wxd.files.winforms/UpdateForm.cs)、`CLF:`=[ChangelogForm.cs](file:///D:/work/wxd.files.winforms/wxd.files.winforms/ChangelogForm.cs)、`HF:`=[HelpForm.cs](file:///D:/work/wxd.files.winforms/wxd.files.winforms/HelpForm.cs)、`NF:`=[NoteForm.cs](file:///D:/work/wxd.files.winforms/wxd.files.winforms/NoteForm.cs)、`NLIC:`=[NoteListItemControl.cs](file:///D:/work/wxd.files.winforms/wxd.files.winforms/NoteListItemControl.cs)、`CCM:`=[CustomCommandManagerForm.cs](file:///D:/work/wxd.files.winforms/wxd.files.winforms/CustomCommandManagerForm.cs)、`DLT:`=[DataGridLinkToolTip.cs](file:///D:/work/wxd.files.winforms/wxd.files.winforms/DataGridLinkToolTip.cs)。原报告 F 前缀已改为 H 前缀避让 §F。

### H.1 Theme（令牌 / 字体 / 广播）
- H1.1 皮肤枚举：UiSkin 0=Sky 1=Dense 2=Nord 3=Solarized 4=Gruvbox 5=Dracula 6=Mint 7=Rose。[Theme:6]
- H1.2 令牌集：每皮肤×明暗共 18 色——Window/Chrome/Surface/Border/Divider/Header/Text/Muted/Accent/AccentText/Selection/Hover/Zebra/GridLine/RowHead/Link/Mark/Danger；尺寸 RowHeight/ButtonHeight/Radius/CellPadX/FontSize；布尔 ShowGridLines/ZebraOn/LeftAccent/HeaderFill 全 true。[Theme:11-45]
- H1.3 SelectionText 派生：`IsDark(Selection) ? White : Mix(Text, Black, 0.2f)`；`IsDark=(R*299+G*587+B*114)/1000<145`；Mix 逐通道线性插值 t∈[0,1]。[Theme:29,505-515]
- H1.4 尺寸默认：非 Dense RowHeight=24/ButtonHeight=26/Radius=4/CellPadX=6/FontSize=9f(pt)；Dense=22/24/3/5/9f；用户字号 px→pt=`px*0.75`，缩放后 RowHeight≥20、ButtonHeight≥22。[Theme:37-41,160-169]
- H1.5 字体角色：基础 Body=YaHei UI 9、List=9.5、Head=Segoe UI Semibold 9、Mono=Consolas 8.5、Caption=YaHei UI 8、Title=11、TitleBold=11B、BodyBold=9B、ListBold=9.5B、Code=Consolas 10；缩放后 Body=P.FontSize、List=+0.5、Head=P.FontSize(Segoe UI Semibold)、Mono=max(8,P.FontSize-0.5)、Caption=max(7.5,P.FontSize-1)、Title=+2、TitleBold=+2B、BodyBold=同 Body、ListBold=+0.5B、Code=+1（全 Consolas）；字体族空→"Microsoft YaHei UI"；旧字体实例不 Dispose。[Theme:84-106,171-184]
- H1.6 皮肤色值（16 组×18 色，AccentText 恒 White）：Sky 深 161A20/1C222A/1F2630/2E3947/263041/232C38/E3EEF9/92A6BC/4E9BE8/23384F/2A3543/1D232C/28313C/1D232C/7FC0F5/F0A070/FF6B6B[Theme:477-486]；Sky 浅 F1F7FC/E7F2FA/FFFFFF/C3DCEF/DCEBF7/EAF4FC/143C64/5A82AA/2E8BE0/D8ECFB/E3EFF9/F7FBFE/E2EFF8/EFF6FC/1565C0/E07B39/C43C31[Theme:488-496]；Dense 深 1D1F22/23262A/212428/35393F/2B2F34/262A2F/DCE0E5/8B929B/5B8DD0/2C3F5A/2F343A/232629/2E3238/232629/7FB0E8/E08366/F0796B、Dense 浅 F2F3F5/E9EBEF/FFFFFF/D2D6DC/E4E7EB/EEF0F3/1B1D21/5F666E/3A6EA5/D9E6F5/DDE1E6/F8F9FB/E7E9ED/F2F3F5/2A5FA8/B4442B/B03A2E[Theme:297-317]；Nord 深 2E3440/3B4252/434C5E/4C566A/404859/505A6E/ECEFF4/929CAD/5E81AC/4A5B78/4A5364/3E4553/485162/404857/88C0D0/D08770/BF616A、Nord 浅 ECEFF4/E5E9F0/FFFFFF/C8D0DD/D8DEE9/DFE5EE/2E3440/616E82/5E81AC/CFDAE8/E0E6EF/F4F6FA/E0E5EE/EFF2F7/4C74A0/D08770/BF616A[Theme:324-343]；Solarized 深 002B36/073642/04313D/274C56/0A3E4A/0B4250/93A1A1/839496/268BD2/104F6D/0A4050/03303C/0D4452/053541/2AA198/B58900/DC322F、浅 FDF6E3/EEE8D5/FFFBF0/D8D0B8/E9E2CB/E7E0C8/586E75/657B83/268BD2/E4DCC2/EAE3CC/F7F0DC/E6DFC8/F5EED8/1E78BE/CB4B16/DC322F[Theme:350-369]；Gruvbox 深 282828/32302F/3C3836/504945/4A4440/45403D/EBDBB2/A89984/D65D0E/4E463C/423D3A/353230/44403C/383432/83A598/FABD2F/FB4934、浅 F9F5D7/F2E5BC/FBF1C7/D5C4A1/E8DAB0/EBDBB2/3C3836/7C6F64/AF3A03/E5D5A5/F0E2B6/F5EDC0/E6D9AE/F6EFC8/076678/B57614/9D0006[Theme:377-395]；Dracula 深 191A21/21222C/282A36/3E4152/353849/343746/F8F8F2/818EB6/8A63D2/44475A/3A3D4E/2C2E3B/383B4A/262834/8BE9FD/FFB86C/FF5555、浅 F7F2E0/F0EAD4/FFFBEB/D8D2BC/E5DFC9/ECE7D5/1F1F1F/635D97/644AC9/CFCFDE/EDE7D1/FAF6E6/E8E2CC/F8F4E2/036A96/A34D14/CB3A2A[Theme:402-421]；Mint 深 14201C/1A2924/1E302A/2E4A40/253C35/28423A/DFF2EA/8FB5A8/35A882/2C5245/264038/1B2C26/2A453D/1D2F28/6FDDB4/F0A868/FF7B6B、浅 EFF7F4/E2F0EA/FFFFFF/C2DED4/DCEEE7/E6F3EE/1E4D40/5E8A7C/2E9E7B/D5EEE4/E0F1EA/F4FAF7/DEEFE8/EDF7F3/1F7A5E/E08A3C/C44536[Theme:428-447]；Rose 深 201419/2A1B22/302028/4A333D/38252E/402B35/F5E3E9/B98E9D/CC6288/543247/3A2731/2B1C24/3E2A34/2D1E26/F0A0BC/F0A868/FF7B8E、浅 FBF2F4/F6E4E8/FFFFFF/E8C9D1/F2DDE2/F7E7EB/5C2A3A/A06B7C/C2557E/F5DCE3/F8E6EB/FCF5F7/F0DCE1/F9EEF1/A84466/D9822B/C43C50[Theme:455-473]。
- H1.7 切换流程：Set 幂等（同皮肤同明暗且 P!=null 直接返回）；Rebuild 顺序 PreviousDark=旧 Dark → Skin/Dark 赋值 → Previous=旧 P → Build → ApplyFontSize → ApplyNativeMode → ApplyCaptions → Broadcast。[Theme:114-154]
- H1.8 Theme.PreviousDark：记录上次切换前的 Dark，供 ThemeRefresh 判断是否 recreateNativeHandles（只有明暗变了才重建原生句柄）。[Theme:81-82]
- H1.9 DWM 深色：`DwmSetWindowAttribute` attr=20（失败退 19），遍历 OpenForms 且 IsHandleCreated，on=Dark?1:0。[Theme:244-267]
- H1.10 原生明暗：反射 `Application.SetColorMode`；枚举无 "Light" 成员时用 "Classic"；异常静默。[Theme:273-291]
- H1.11 广播：Changed 多播按 GetInvocationList 逐个 try/catch，单个订阅方抛异常不中断后续。[Theme:234-242]
- H1.12 SetFontSize：clamp 10..28px、写 CsvSettings.UiFontSizePx、Rebuild；SetFontFamily：空白归空串、记 _previousUiFontFamily、写 CsvSettings.UiFontFamily、Rebuild。[Theme:121-139]
- H1.13 FontMigrationMap：旧字号→新字号对照 {族:offset:min:style}，Body(0/0/Reg)、List(0.5/0/Reg)、Caption(-1/7.5/Reg)、Title(2/0/Reg)、TitleBold(2/0/Bold)、BodyBold(0/0/Bold)、ListBold(0.5/0/Bold)（族取 ResolvedUiFontFamily+_previousUiFontFamily+"Microsoft YaHei UI" 去重）；另 Head(Segoe UI Semibold,0,0/Reg)、Mono(Consolas,-0.5,8/Reg)、Code(Consolas,1,0/Reg)；新旧字号差<0.01 返回空表。[Theme:197-227]
- H1.14 ThemeRecolor：按「旧令牌色→新令牌色」整树平移 BackColor/ForeColor（只改恰好等于旧令牌值的），Previous==null 或与 P 同引用时跳过；硬编码色原样保留。[Theme:533-558]
- H1.15 辅助函数：CellTint（Dark 时 Mix(pastel,Surface,0.66)）、Signal（Dark 时 Mix(c,White,0.45)）、C(rgb) 十六进制解析。[Theme:499-524]

### H.2 ThemeRefresh（换肤遍历 / 菜单渲染器）
- H2.1 ApplyToOpenForms(recreateNativeHandles)：先算 FontMigrationMap，遍历 OpenForms——跳过 IsDisposed/无句柄；map 非空先 ApplyFontMap 整树换字体；recreateNativeHandles 才 Walk；最后 form.Invalidate(true)；单窗体异常不拖累其它。[TR:25-44]
- H2.2 recreateNativeHandles 时机：调用方传参；纯换肤不重建（保住滚动/选中），明暗变了才重建；实现反射 private RecreateHandle，找不到静默不重建。[TR:18-19,58-78]
- H2.3 ListView 恢复：重建前记 SelectedIndices/FocusedItem.Index/TopItem.Index；重建后 BeginUpdate 恢复选中→焦点→TopItem（仅 Details 且 try/catch），EndUpdate。[TR:80-108]
- H2.4 TreeView 恢复：记全部展开节点（递归）、TopNode、SelectedNode；重建后逐一 Expand 未展开的、恢复选中与 TopNode。[TR:110-144]
- H2.5 DataGridView 恢复：记 FirstDisplayedScrollingRow/ColumnIndex、CurrentCell、SelectedCells（>4096 个则不恢复）；重建后顺序 CurrentCell→逐格 Selected→滚动位置，异常放弃精确还原。[TR:146-187]
- H2.6 菜单渲染器 ThemeMenuRenderer:ToolStripProfessionalRenderer，RoundedEdges=false；文字/箭头 Enabled?P.Text:P.Muted；ColorTable：DropDownBackground/ImageMargin 三态=Surface、MenuBorder/ToolStripBorder=Border、MenuItemBorder/Selected(含渐变)=Selection、Pressed 渐变=Hover、SeparatorDark/Light=Divider、CheckBackground=Surface、CheckSelected=Selection、CheckPressed=Hover；安装到 ToolStripManager.Renderer 全局生效。[TR:194-233]

### H.3 ThemeControls（自绘控件族）
- H3.1 ThemeButton 通用：UserPaint+AllPaintingInWmPaint+OptimizedDoubleBuffer+ResizeRedraw；FlatStyle.Flat；Cursor=Hand；hover/down 状态缓存并 Invalidate；文本 TextRenderer 居中+EndEllipsis+NoPrefix；底色 FaceColor 优先 ThemeTopBar.SurfaceColorFor，否则向上找第一个 BackColor.A>0 的父级，无则 P.Window。[TC:42-52,134-136,197-217]
- H3.2 ThemeButton 判定：flat=Primary||FillOverride.HasValue；raised 仅 flat&&!Ghost 生效；fill=FillOverride??(Primary?Accent:face)；line=flat?fill:Border；文字色 flat→IsDark(fill)?White:(Primary?(Dark?Window:Text):Text)，Ghost→Muted，否则 Text。[TC:65-75]
- H3.3 ThemeButton 危险态：Danger&&Enabled&&!flat → fore=Signal(FromArgb(220,38,38))、line=Mix(danger,face,0.25)；hover 时 line 再 Mix White 0.18。[TC:78-102]
- H3.4 ThemeButton 禁用/按下/hover：禁用 fill=Mix(fill,face,0.55)、line 同 0.55、fore=Mix(fore,face,0.45)；按下(非浮雕) fill=Mix(fill,IsDark(fill)?White:Text,0.16)、line=fill；hover(非浮雕) fill=Mix(fill,flat?White:Text,flat?0.14:0.06)、非 Ghost 且非 flat 时 line=Mix(line,flat?White:Text,0.14)。[TC:86-102]
- H3.5 ThemeButton 几何：浮雕 rect=(2,1,W-4,H-4)、radius=min(H*0.36,11)；普通 rect=(0.5,0.5,W-1,H-1)、radius=min(P.Radius,H/2)；非 flat 画 1px 描边（Ghost 仅 hover 画）；普通实底无边框。[TC:105-131]
- H3.6 ThemeButton 浮雕绘制：投影 Enabled&&!down 画 alpha=Dark?70:42 黑色同半径路径下移 1.5px；渐变 top/bottom——禁用=fill/Mix(fill,face,0.3)、按下=黑0.12/白0.06、hover=白0.32/黑0.02、常态=白0.22/黑0.09（垂直）；高光上 55% 高度白 alpha=Dark?46:70→0；描边=Mix(fill,Black,down?0.34:0.26) 1px。[TC:140-191]
- H3.7 FitWidth：MeasureText(Theme.Body)+24，minWidth 默认 52。[TC:223-227]
- H3.8 RoundRect：radius 先 clamp min(W,H)/2；radius≤0 走 AddRectangle；否则四段 AddArc(180/270/0/90 各 90°) 后 CloseFigure。[TC:229-247]
- H3.9 ThemeTabControl：仅 DrawMode=OwnerDrawFixed 且 TabCount>0 时 WM_PAINT 后补铺页签条；_paintingBand 防 GetTabRect 嵌套 WM_PAINT 无限递归；RowTolerance=4 分排；每条页签四周 2px 系统描边铺回皮肤色（左/右/上三矩形）；选中页签上下各再补 2px；首行上方、行尾空白、行间缝隙、末行下沿 2px 全铺 P.Window；背景图启用时用 `AppBackground.FillGlass(this,g,r,P.Window,GutterAlphaFor(P.Window))`。[TC:255-361]
- H3.10 ThemeCheckBox：box=14 居中，勾框圆角 min(P.Radius,3)；fill=Checked?Accent:Surface、line=Checked?Accent:Border；禁用 Mix(fill/line,face,0.55)；勾号 3 点折线 Pen 1.8：IsDark(fill)?White:P.Text，坐标 (3.2,top+box/2)→(5.8,top+box-4)→(box-3.2,top+3.6)；文字起点 box+6=20px；GetPreferredSize 文字宽+24 兜底。[TC:368-429]
- H3.11 ThemeRadioButton：与 CheckBox 同参数；圆描边；选中圆心 (3.5,3.5,7,7) 实心 IsDark(fill)?White:P.Text；互斥交给同父容器 RadioButton。[TC:435-487]
- H3.12 ThemeGroupBox：空 Text 不画；pad=8；边框 RoundRect((pad+4.5, ts.Height/2-0.5, W-pad*2-9, H-ts.Height/2-1), P.Radius) 1px P.Border；标题先擦底再画于 (pad+4,0)，色 Enabled?P.Text:P.Muted。[TC:493-518]
- H3.13 ThemeComboBox：ButtonWidth=18；UserPaint 仅 DropDownStyle!=DropDown 时开启（setter 联动）；body=BackColor==SystemColors.Control?Surface:BackColor；边框 ContainsFocus?Accent:Border；文字区 (3,0,W-ButtonWidth-5,H)；右块分割线 P.Border；箭头 3 点三角 (cx±4,cy-2)(cx,cy+3) 填 P.Muted；Got/LostFocus Invalidate。[TC:524-591]
- H3.14 ThemeSegmented：PadX=13；尺寸=Σ(MeasureText(item)+PadX*2)+2 宽 ×(P.ButtonHeight+4) 高；段宽缓存（items 与 Font 引用均不变才复用）；段矩形从 BodyRect=(1,1,W-2,H-2) 逐段累加；胶囊 radius=min(P.Radius+1,H/2) 底 P.Surface、外框 P.Border；段底色 down>active>hover：down=Mix(Selection,Text,0.10)、active=Selection、hover=Hover；段间 i>0 画 P.Divider 竖线 (seg.Left,3)→(seg.Left,seg.Bottom-3)；文字色 active=SelectionText、hover=Text、其余 Muted；MouseUp 段内才触发 SegmentClicked(i)；MouseLeave 清 hover/down；RefreshTheme 重设 Font=Body 重算尺寸。[TC:597-785]
- H3.15 ThemeTopBar：BackColor=P.Chrome；ShelfBounds=内缩 ThemeMetrics.Gap 的矩形；ShelfTones fill=Mix(Chrome,Accent,Dark?0.24:0.20)、top=Mix(fill,White,Dark?0.06:0.10)、bottom=Mix(fill,Black,Dark?0.10:0.07)；SurfaceColorAt 按控件中心 Y 在 shelf 内 t 线性插值 top/bottom；PaintSurface 按控件 Y 区间取样 90° 渐变；radius=max(9,min(14,shelf.Height*0.32))；先画投影 alpha=Dark?70:30 下移 2px，再渐变填充+描边 Mix(fill,P.Text,Dark?0.18:0.22) 1px；TitleColor 循环最多 40 次每次 Mix 0.05 向白/黑提压，直到 Top/Bottom 在 0.94 alpha 遮罩下最坏对比≥4.6。[TC:791-927]
- H3.16 ThemeShelfFlowPanel：透明底流式布局，ApplyTheme 只刷透明+Invalidate。[TC:932-945]
- H3.17 GlassPanel/GlassFlowPanel：OnPaintBackground 先 `AppBackground.PaintSlice(this,g)` 失败退 base；成功再铺 Veil(BackColor,StripAlphaFor(BackColor)) 整矩形；DoubleBuffered=true。[TC:952-983]
- H3.18 ThemeField：内嵌无边框 TextBox（BorderStyle.None,Font=Body,BackColor=Surface,ForeColor=Text），Edit.Left=8、Width=max(20,W-16)、Top=max(2,(H-Edit.Height)/2)，高=ButtonHeight；占位符转 TextBox.PlaceholderText；OnPaint W/H≤Radius*2 跳过，focused 描边 2f Accent 否则 1f Border，填充 Surface；Enter/Leave 重画；ApplyTheme 重取令牌+高度+字体。[TC:989-1059]
- H3.19 ThemeBordered：Panel 本体 BackColor=Border、Padding=1，内容 Dock=Fill；构造订阅 Theme.Changed，Disposed 退订。[TC:1066-1084]
- H3.20 ThemeProgressBar：槽 RoundRect(0,0,W-1,H-1,min(P.Radius,H/2)) 填 Surface+1px Border；inner=Inflate(-2,-2)，fillRadius=max(1,radius-2)；确定态 bar 宽=inner.Width*value/100 填 Accent，value≤0 不画；Marquee span=0.28、起点=_marqueePos*(1-span)、Timer.Interval=40ms、每 tick +=0.012*dir、到 1 或 0 反向；Value clamp 0..100；Marquee 开/关启停 Timer；OnThemeChanged 跨线程 BeginInvoke 回创建线程。[TC:1090-1214]
- H3.21 ThemeMetrics：Margin=10、Gap=6、Group=14、RowPad=8；RowH=Theme.P.ButtonHeight；BarHeight=RowH+RowPad*2。[TC:1220-1239]
- H3.22 DialogButtonBar：Make ThemeButton 文字 FitWidth 量宽、高 RowH、BackColor=Chrome；Create Dock=Bottom 高 BarHeight 背 Chrome 的 Panel + Dock=Top 高 1 背 Divider 分隔线；LayoutRight 从右往左（x 起 W-Margin，每 w=FitWidth、Location(x-w,RowPad)、x-=w+Gap、Anchor=Top|Right）；LayoutLeft 对称靠左。[TC:1246-1314]
- H3.23 ThemeGrid.Apply：BackgroundColor=Surface、GridColor=GridLine；DefaultCellStyle Surface/Text/Theme.Body/Selection/SelectionText/Padding(4,0,4,0)；Alternating=Zebra；列头 Header/Text/Theme.Head；ColumnHeadersHeight=RowHeight+4；RowTemplate.Height=RowHeight；EnableHeadersVisualStyles=false。[TC:1321-1353]
- H3.24 SafeDrawString/SafeMeasureString：位于 DataGridLinkToolTip.CustomToolTipPanel——SafeDrawString 空文本/非法参数直接 return 的防御封装（try/catch 吞），SafeMeasureString 空串返回 Empty、非法字体 try/catch 兜底（该文件被 WPF csproj Exclude）。[DLT:333-410]

### H.4 AppBackground（壁纸合成 / 缓存 / 玻璃 alpha）
- H4.1 设置键：BackgroundImageEnabled/Layout/Opacity/Name 四键；缓存文件 `{AppContext.BaseDirectory}\.wxd-work\background.b64`；上限 MaxImageBytes=40L*1024*1024（40MB）。[AB:29-34]
- H4.2 Initialize：幂等 _initialized；Layout=clamp(0..4) 默认 0(Fill)、Opacity=clamp(0..100) 默认 70、Enabled 默认 false；仅 Enabled 时 TryLoadCache，失败则 Enabled=false；订阅 Theme.Changed。[AB:78-96]
- H4.3 TrySetImage：不存在→"文件不存在"；>40MB→"图片超过 40MB，请先压缩"；解码失败→"无法识别的图片格式"；成功后 SaveCached(原字节)（失败仅静默）、_sourceVersion++、Enabled=true、ImageName=文件名、写 Name/Enabled 两键、InvalidateComposite、Changed；其它异常返回 ex.Message。[AB:99-127]
- H4.4 SetEnabled：开时 _source==null 则 TryLoadCache 现场加载，缓存丢则拒绝（返回不置 Enabled）；写键、失效合成、广播。[AB:129-138]
- H4.5 Clear：释放 _source、Enabled=false、ImageName=""、写两键、File.Delete(CachePath) try/catch、失效、广播。[AB:171-183]
- H4.6 状态语义：IsActive=Enabled&&_source!=null&&Opacity>0；HasImage=ImageName.Length>0||_source!=null；StateStamp=`$"{Enabled}|{(int)Layout}|{Opacity}|{_sourceVersion}"`。[AB:69-75]
- H4.7 合成缓存：_composites 键=(窗体 ClientSize, stamp)，stamp=`$"{Layout}|{Opacity}|{Theme.P.Window.ToArgb()}|{_sourceVersion}"`；命中挪 _compositeOrder 队尾（LRU）；Miss 新建 Format32bppPArgb、Clear(Theme.P.Window)、alpha=Opacity/100 且>0.001 时 DrawScaled；超 MaxComposites=6 淘汰队首并 Dispose。[AB:52-57,341-371]
- H4.8 PaintSlice：未激活/无窗体句柄/composite 空返回 false；控件坐标 `form.PointToClient(control.PointToScreen)`（窗体本身 Point.Empty），`g.DrawImageUnscaled(composite,-x,-y)`；异常返回 false。[AB:186-208]
- H4.9 FillGlass：SetClip(rect,Intersect)→PaintSlice→Veil(tint,alpha) 整矩形→Restore；失败返回 false 由调用方退实色。[AB:218-235]
- H4.10 Veil：`Color.FromArgb(clamp(round(alpha*255),0,255), tint.R/G/B)`。[AB:211-212]
- H4.11 玻璃 alpha 反解：四档 CardAlphaMax 0.92/Min 0.74、Gutter 0.90/0.74、TopBar 0.90/0.80、StripAlphaMin 0.88/Max 0.97；GlassAlphaFor 按 (tint.ToArgb,P.Muted.ToArgb,min,max) 缓存；从 min 每步 +0.005 找第一个 WorstContrastOnTint(muted,tint,a)≥3.0 的 a，找不到取 max。[AB:40-50,268-295]
- H4.12 WorstContrastOnTint：own=round(alpha*255)、under=255-own；对壁纸像素 0 与 255 各算 bg=(tint*own+wall*under+127)/255（逐通道），取 ContrastRatio(text,bg) 的 min；ContrastRatio=WCAG 相对亮度（s≤0.03928?s/12.92:((s+0.055)/1.055)^2.4，权重 0.2126/0.7152/0.0722），`(max+0.05)/(min+0.05)`。[AB:298-325]
- H4.13 铺放坐标：Stretch DrawImage 全幅 (0,0,W,H)；Center (W-iw)/2,(H-ih)/2 原尺寸；Tile y 步进 ih、x 步进 iw 逐块原尺寸；Fit scale=min(W/iw,H/ih) 居中；Fill（默认）scale=max(W/iw,H/ih) 居中裁边；缩放在透明层用 HighQualityBicubic+HighQuality PixelOffsetMode+SmoothingMode.HighQuality，最后 ColorMatrix{Matrix33=alpha} 按 Opacity 一次性叠到已铺主题底色。[AB:373-430]
- H4.14 预览：RenderPreview(w,h)——EnsureImageLoaded 后 Clear(Theme.P.Window)+DrawLayout（不叠玻璃遮罩），无图返回 null。[AB:248-261]
- H4.15 失效/主题联动：OnThemeChanged 合成图带主题底色故失效并广播；LoadCached 读文本 Base64 解码（异常返回 null）；SaveCached 用 AtomicFileWriter.TryWriteAllText 原子写；Decode 从 MemoryStream 复制 Bitmap 脱离流生命周期。[AB:141-149,327-339,432-477]

### H.5 WallpaperForm（防闪三件套）
- H5.1 WS_EX_COMPOSITED：CreateParams 追加 ExStyle 0x02000000（子控件先合成再一次上屏）。[WF:18-28]
- H5.2 首帧透明：首次 SetVisibleCore(true) 且非 DesignMode——_firstShowHandled=true，Opacity=0→base.SetVisibleCore(true)→BeginInvoke(ArmRestoreOpacity)；异常 Opacity=1 兜底。[WF:30-51]
- H5.3 恢复时序：ArmRestoreOpacity 挂 Application.Idle（消息队列排空=首帧画完）触发 RestoreOpacity；同时 500ms 兜底 Timer（Idle 提前触发也恢复，恢复时反挂 Idle）；RestoreOpacity 先 RedrawWindow(RDW_INVALIDATE|ERASE|ALLCHILDREN|UPDATENOW) 强制同步画完整树，再 Opacity=1。[WF:53-97]
- H5.4 RedrawSuspended：WM_SETREDRAW=0 冻结→mutate()→RedrawWindow 同步画全部子控件→WM_SETREDRAW=1 解冻→再 RedrawWindow 一次性 present；无句柄或 DesignMode 直接 mutate。[WF:99-138]
- H5.5 壁纸接线：OnPaintBackground 走 AppBackground.PaintSlice(this)；OnHandleCreated 订阅 AppBackground.Changed、OnHandleDestroyed 退订；OnWallpaperChanged 跨线程 BeginInvoke 回 UI Invalidate(true)。[WF:140-167]

### H.6 SettingsForm（两页签 / 即时生效）
- H6.1 骨架：继承 WallpaperForm；Text="设置"；FixedDialog、无最大化/最小化、ShowInTaskbar=false、CenterParent；DialogWidth=520；Pad=16；只有「关闭」主按钮，无 OK/Cancel。[SF:78-89,265-278]
- H6.2 页签：两个 ThemeButton（"界面"/"背景图"）充当页签，SwitchTab——当前页 Primary=true 另一 false、两页 Visible 切换、LayoutCurrent；页签宽 max(88,FitWidth("背景图"))、高 RowH、y=12，间隔 8，页面从 tabsY+RowH+10 起。[SF:91-94,295-323,577-597]
- H6.3 字体族：下拉 DropDownList，首项「默认（微软雅黑）」+ InstalledFontCollection 全量枚举（异常只剩默认项）；SelectedIndex>0 时 Theme.SetFontFamily(名) 否则 SetFontFamily("")；_syncing 抑制回写。[SF:99-118]
- H6.4 字号：5 档「11 px（小）/12 px（标准）/13 px（大）/15 px（较大）/16 px（特大）」对应 px{11,12,13,15,16}；SelectedIndexChanged 调 Theme.SetFontSize；旁提示「立即生效，布局随之缩放」Caption 字体 AutoEllipsis；RefreshUi 回填找不到档位取索引 1。[SF:67-76,120-133,391-392]
- H6.5 托盘：CheckBox「启用托盘图标」；CheckedChanged（非 _syncing）写 CsvSettings.TrayIconEnabled、UpdateTrayHint、抛 TrayPreferenceChanged；文案开=「关闭窗口时收起到托盘，双击托盘图标可恢复」、关=「关闭窗口直接退出程序，不再收起到托盘」；回填 _chkTray.Checked=CsvSettings.TrayIconEnabled。[SF:137-153,407-421]
- H6.6 选图：OpenFileDialog Title「选择背景图」Filter「图片文件|*.png;*.jpg;*.jpeg;*.bmp;*.gif|所有文件|*.*」CheckFileExists；AppBackground.TrySetImage 失败 Toast「背景图设置失败：{error}」Error 4000ms。[SF:342-360]
- H6.7 铺放/不透明度：铺放 5 项「等比填满（裁边）/等比适应（留边）/拉伸铺满（变形）/居中/平铺」，SelectedIndex 直映射 WallpaperLayout 0-4；不透明度 TrackBar 0-100、TickFrequency=10、SmallChange=1、LargeChange=10，ValueChanged 改 label "{v}%" 并 SetOpacity（0 等同关闭，由 IsActive 判定）。[SF:58-65,200-229]
- H6.8 启用/移除：启用勾选「启用背景图（关闭后保留缓存，可随时再开）」；CheckedChanged 调 SetEnabled，若勾上后 Enabled 仍 false（缓存丢）Toast「背景图缓存已丢失，请重新选择图片」Error 4000；「移除背景图」Clear 后 RefreshUi。[SF:231-255]
- H6.9 预览与文件名：预览 Panel Paint——RenderPreview 有图 DrawImageUnscaled+1px P.Border 外框，无图居中画「未选择图片」Caption/P.Muted；文件名标签「{ImageName}（已缓存，原图可删除）」，无图「未选择图片」且色 Muted（有图 P.Text）。[SF:165-182,376-379]
- H6.10 _syncing 抑制：RefreshUi 内 _syncing=true 包住全部回填（_chkEnable/_cboLayout/_barOpacity/_cboFontSize/_cboFontFamily/_chkTray）finally 复位；AppBackground.Changed/Theme.Changed 均触发 RefreshUi。[SF:52,369-414]
- H6.11 可用性联动：_chkEnable.Checked=hasImage&&Enabled、_chkEnable.Enabled/_cboLayout.Enabled/_barOpacity.Enabled=hasImage、_btnRemove.Enabled=ImageName.Length>0（用 HasImage 而非 IsActive）。[SF:374-388]
- H6.12 布局常数：界面页 y=14 起 Header 高 max(22,Font.Height+4)，行高 RowH、行距 8/14/12，captionW=max(76,MeasureText("字号：")+4)；背景页预览高 150、btnPick 宽 112、滑杆高 max(42,rowH+12) 宽 min(280,fieldW-60)、移除按钮 120 宽；ClientSize=(520, pagesY+当前页高+BarHeight)。[SF:491-597]

### H.7 AlertForm（通用弹窗）
- H7.1 骨架：初始 ClientSize 500×260、Minimum 400×200、Maximum 800×600；CenterParent、FixedDialog、无最大最小化、ShowIcon=false、ShowInTaskbar=false。[AL:65-74]
- H7.2 页眉：高 58 Dock=Top——图标 Label（Segoe UI 20f,AutoSize）、标题 Label（高 30、TitleBold、MiddleLeft）位于 (58,16) 宽 max(40,分隔线宽-66)；底部 1px 分隔线 Dock=Bottom 在页眉内。[AL:83-97,172-173]
- H7.3 图标：Warning="\u26A0" 色 Signal(FromArgb(255,160,0))；Error="\u2716" 色 P.Danger；Information="\u2139" 色 P.Accent。[AL:183-194]
- H7.4 正文：RichTextBox 只读/无边框/WordWrap/DetectUrls=false/垂直滚动，BackColor=Surface、ForeColor=Text、Font=Theme.List；外包 Panel Padding(16,6,16,8)；Select(0,0) 不选中。[AL:99-118,200-202]
- H7.5 高度自适应：OnLoad `textHeight=GetPositionFromCharIndex(TextLength).Y+30`、`idealHeight=clamp(200,600,textHeight+130)`，不等才改 ClientSize；随后 _defaultButton.Focus()。[AL:215-224]
- H7.6 按钮条：DialogButtonBar.Create+LayoutRight；默认 [取消(No,非主), 确定(Yes,主)]（ShowConfirm）；主按钮=specs 里第一个 Primary，_defaultButton=primary??最后一个；AcceptButton=_defaultButton。[AL:120-146]
- H7.7 Esc 映射：CancelButton 取 specs 里第一个 Result∈{Cancel,No} 的按钮，没有放弃项时用 _defaultButton（单按钮 Esc=确定本身）；防止 Esc 落在最右主按钮误触发删除/重装。[AL:147-157]
- H7.8 ShowConfirmThreeButton：参数 yesText="确定"/noText="取消"/cancelText="继续编辑"；顺序 [cancelText(Cancel,非主), noText(No,非主), yesText(Yes,主)]，左到右排、主操作最右。[AL:277-290]
- H7.9 复制按钮：showCopy 时加「复制」按钮（非主）；点击 Clipboard.SetText(_message)、文案改「已复制」+Enabled=false，1500ms Timer 后还原「复制」+启用（剪贴板占用异常静默）。[AL:123-127,226-247]
- H7.10 异常附堆栈：exception!=null 追加 "\n\n"+[AlertForm] 格式块（标题/消息/类型/堆栈/内部异常各一行 + ═ 分隔 36 个），同时 Debug.Write；_message 覆盖为带堆栈版本（复制按钮复制含堆栈全文）。[AL:42-63]
- H7.11 静态 API：Show(owner,message,title,type=Information,showCopy=false,exception=null)；ShowConfirm 确定→Yes/取消→No（type 默认 Warning）；ShowError 自动 showCopy=true title「错误」；ShowException 拼 `ex.Message+"\n\n--- 详细信息 ---\n"+ex.ToString()` 且 showCopy=true title「异常」。[AL:256-307]

### H.8 ToastForm（右下角飘窗）
- H8.1 色条：左 Dock 宽 4——Error=FromArgb(196,43,43)、Warning=FromArgb(210,120,30)、Info=P.Accent。[TF:40-45,101-106]
- H8.2 生命周期：默认 2000ms（Interval=max(500,durationMs)）到点 BeginFade；淡出 Timer Interval=15ms、FadeDurationMs=260，Opacity=1-elapsed/260 线性，到 1 关闭。[TF:13,73-77,179-205]
- H8.3 堆叠：MaxVisible=6；超限关最旧（Active[0]）；RepositionAll 从 PrimaryScreen.WorkingArea（Screen.FromPoint(Cursor.Position) 兜底）——y=Bottom-16，从新到旧（i 倒序）y-=Height 定位 x=Right-Width-16，StackGap=8，y<area.Top 钳到 Top。[TF:14-18,124-135,156-177]
- H8.4 尺寸：文本 MeasureText(340 宽,WordBreak|NoPrefix)——width=min(400,max(260,测量宽+56))、height=max(52,测量高+28)；Label Padding(12,9,12,9) MiddleLeft。[TF:62-66]
- H8.5 不抢焦点：ShowWithoutActivation=true、CreateParams 加 WS_EX_NOACTIVATE(0x08000000)|WS_EX_TOOLWINDOW(0x00000080)；Show 前记 GetFocus/GetForegroundWindow，finally 里被抢走则 SetFocus/SetForegroundWindow 还回去。[TF:115-153,219-230]
- H8.6 点击关闭：窗体与 Label 的 Click 都 BeginFade（_closing 防重入）；FormClosed 退订 Theme.Changed、停两 Timer、Active.Remove、RepositionAll。[TF:68-69,79-86]
- H8.7 Shorten：取文本按 \r/\n 分割去空后第一行，>max(默认160) 截 max 加"…"。[TF:108-113]

### H.9 WindowIcons
- H9.1 资源映射：嵌入资源按名 `EndsWith("{name}.ico")`（忽略大小写）从 Assembly.GetManifestResourceNames 查找——app/reader/logs/notes/vcmp/cmdmgr/dup/colmgr/celledit/link/jump 共 11 个属性；结果缓存 Dictionary(OrdinalIgnoreCase) 加 lock。[WI:11-48]
- H9.2 尺寸：`new Icon(stream, 32, 32)` 固定取 32px 档（16px 标题栏由系统降采样）。[WI:40-41]

### H.10 Program / SingleInstanceGuard
- H10.1 三段异常：`SetUnhandledExceptionMode(CatchException)`；ThreadException——LogFatal("UI 线程异常")+_handlingFatal Interlocked 换 1 才 AlertForm.ShowException(null,ex,"UI 线程异常")（弹窗自身异常再 LogFatal），finally 回 0（递归保护）；UnhandledException——只 LogFatal("非 UI 线程未处理异常") 不建对话框不 Exit；UnobservedTaskException——LogFatal("Task 未处理异常")+SetObserved。[PG:27-71]
- H10.2 崩溃日志：文件名 `crash_{yyyyMMdd_HHmmss_fff}.log`；内容 `[{yyyy-MM-dd HH:mm:ss.fff}] {source} (v{ProductVersion}, GDI={GetGuiResources(process,0)})`+ex.ToString()；目录依次 `{BaseDirectory}\.wxd-work\logs` → `%Temp%\wxd.files.winforms-logs`，全失败静默。[PG:99-128]
- H10.3 启动顺序：TryAcquire 失败→SignalRunningInstance 失败则 MessageBox「同一目录已经有一个实例在运行，但没能唤起它的窗口。\n\n请从任务栏或右下角托盘手动打开；如需多开，请使用另一个目录的程序副本。」标题「多窗格文件夹管理器」OK/Information；成功后 `Theme.Set((UiSkin)CsvSettings.ThemeSkin, CsvSettings.ThemeMode==0)` 再 Run(new Form1())。[PG:79-96]
- H10.4 app.lock：`{BaseDirectory}\.wxd-work\app.lock`，FileMode.OpenOrCreate/ReadWrite/FileShare.None/bufferSize 1；IOException 取 HResult&0xFFFF，仅 32/33（共享/锁冲突）判为已有实例，其它码（磁盘满等）返回 true 放行；其它异常（权限）放行。[SIG:37-67]
- H10.5 唤起：事件名 `"wxd.files.winforms.activate."+Convert.ToHexString(SHA256(目录全路径大写 UTF8),0,8)`（取前 8 字节）；取不到目录退回 +ProcessId；EventWaitHandle(false,AutoReset)；TryAcquire 先 EnsureActivateEvent 再抢锁；SignalRunningInstance——AllowSetForegroundWindow(-1) 移交前台权后 _activateEvent.Set()。[SIG:29-35,69-88,126-153]
- H10.6 StartListener：UI 就绪后调用；后台线程 "wxd-activate-listener" IsBackground 循环 WaitOne→onActivate()（异常吞掉不崩线程），ObjectDisposedException 退出；_listener 非空或事件为空不重复建。[SIG:91-124]

### H.11 Update 体系
- H11.1 双源：Gitee 主 LatestApi=`https://gitee.com/api/v5/repos/wxd-gaming/wxd.files.winforms/releases/latest`、ListApi=`…/releases?page=1&per_page=50&direction=desc`；GitHub 备 LatestApi=`https://api.github.com/repos/wxd-gaming/wxd.files.winforms/releases/latest`、ListApi=`…/releases?per_page=50`；按数组顺序取首个成功源；HttpClient Timeout 8s、UserAgent "wxd.files.winforms"（GitHub 无 UA 必 403）。[UH:57-91]
- H11.2 设置键：UpdateLastCheckTime（yyyy-MM-dd HH:mm:ss）、UpdateSkippedVersions（JSON List<string>）、UpdateCurrentVersion。[UH:76-78,679-731]
- H11.3 判定逻辑：版本号相同→HasUpdate=false（MD5 不同也忽略，可能编译差异）；版本不同+MD5 相同→静默 SetCurrentVersion(remote) 不弹窗；版本不同+MD5 不同或不可比较→HasUpdate=true；currentVersion=config 优先否则 asmVersion；跳过列表含 RemoteVersion 返回 null 不弹窗。[UH:100-122,340-397]
- H11.4 CheckManualAsync：CheckUpdateAsync 返回 null 抛「无法获取远程版本信息，请检查网络连接。」；CheckSilentAsync——lastCheck.Date==今天直接返回（自然日）；先把 LastCheckTime 写成 Now 再 Fetch；有更新弹 UpdateNotifyForm.ShowDialog()，UserChoice==2 写 AddSkippedVersion；全程 try/catch 静默。[UH:125-167]
- H11.5 下载：exe 路径空/不存在→「无法定位当前程序文件。」；MD5 非 32 位十六进制→「更新包缺少有效的 MD5 校验值，已取消更新。」；DownloadUrl 空→「无法获取更新文件的下载地址。」；临时文件与目标 exe 同目录 `{exe名}.{Guid:N}.tmp`（同卷才能 move）；HttpCompletionOption.ResponseHeadersRead；有 ContentLength 时 8192 缓冲逐块 onProgress(readBytes*100/total)（每次读都回调不合并）；无长度 CopyToAsync 后 onProgress(100)；空文件→「下载的文件为空，已取消更新。」；MD5 比对失败→「下载文件校验失败，文件可能已损坏或与发布版本不一致。」（强制不可跳过）；成功后 SetCurrentVersion→ExecuteUpdate；异常删临时文件重抛；所有 await ConfigureAwait(false)。[UH:169-241]
- H11.6 MD5 提取：Regex `\*{0,2}MD5\*{0,2}\s*:?\s*[\`"']?([0-9a-fA-F]{32})` 从 Release body 提取（反引号可选兼容旧 Release）；tag_name 去 'v' 前缀；资产挑选——browser_download_url 中第一个 name 以 .exe 结尾（忽略大小写）的，无 exe 取第一个 URL。[UH:427-472]
- H11.7 批处理自替换：先备份 `copy "%TARGET%" "%BAK%"`(=exe+".bak")→:retry `del /f /q TARGET`，删除成功 goto replace，否则 RETRY+=1、≥30 goto rollback、每次间隔 `ping -n 2`；:replace `move /y NEWFILE TARGET`，成功且存在 goto restart；:rollback 有 BAK 就 copy 回 TARGET；:restart 存在 TARGET 就 `start "" TARGET`；最后 `del /f /q "%~f0"` 自删；脚本 % 转义 %%；chcp 65001；标题「正在更新 wxd.files.winforms...」；脚本写 `%Temp%\wxd_update_{Guid:N}.bat` UTF-8，Process.Start UseShellExecute+Hidden（失败删脚本重抛）后 Environment.Exit(0)。[UH:266-326]
- H11.8 ReleaseNotes：版本不同取 `currentVer<relVer<=targetVer` 累积日志，按版本降序，每条「━━━ {tag} ━━━」+notes；列表解析失败降级取最新 Release 单条，再失败返回 ""；版本相同取最近 3 条；ExtractReleaseNotes——遇 "---" 行停止、跳过 "## " 版本标题行、跳过 "**Release Time**" 行；GetRecentReleaseNotesAsync(5) 供记录窗。[UH:349-359,475-659]
- H11.9 UpdateNotifyForm：Text「发现更新」；有 notes 600×520 无则 600×200；CenterScreen、FixedDialog、TopMost=true；顶栏 BarHeight 高含标题「发现新版本」(Theme.Head)+1px 分隔；正文「当前版本：v{Cur}\n最新版本：v{Rem}」（两行 RowH*2）；有 notes 显示「更新内容：」标签(Muted/Head)+ThemeBordered 包 RichTextBox（只读/无边框/垂直滚动/DetectUrls=false/TabStop=false），无则「暂无更新记录」AutoSize 标签 Muted。[UNF:32-131]
- H11.10 三按钮：左到右 跳过版本/取消/立即更新(主)（LayoutRight 参数顺序即左到右）；AcceptButton=立即更新；UserChoice 0 未选/1 立即更新/2 跳过版本/3 取消。[UNF:13-14,109-126]
- H11.11 下载进度：OnUpdateClick——UserChoice=1、三按钮全禁用、「立即更新」改「下载中...」、进度行 Visible（高 RowH+Gap，右 44px 文本「{p}%」+左侧 ThemeProgressBar 高 max(10,RowH-8)）；Task.Run 内 DoUpdateAsync，回调在线程池线程经 BeginInvoke 回 UI（用 Action<int> 不用 Progress<T> 防回调合并跳值）；失败进度行隐藏、AlertForm.Show(null,$"更新失败：{ex.Message}","更新错误",Error,exception)、按钮改「关闭」+重挂 Click 关闭、AcceptButton 改之。[UNF:163-171,211-262]
- H11.12 UpdateForm（关于）：Text「关于 - wxd.files.winforms」700×720 CenterParent FixedDialog；版本串 config 优先否则 asm 版本「v{ver}」；页眉高 BarHeight+RowH 两行——标题「wxd.files.winforms  {verStr}」(Head) + 上次检测「上次检测: {yyyy-MM-dd HH:mm} （今日已检测）/（可手动检测更新）」，无记录时「尚未检测过更新（每天自动检测一次）」(Caption/Muted)；正文内嵌 HelpContent 全文（工具栏/更新检查/窗格文件管理/快捷键/布局/主题/目录级配置/状态记忆 8 节）；状态行左「就绪」右 200 宽进度条+44px 百分比。[UF:28-129,226-256]
- H11.13 检查更新：按钮禁用+「正在检查更新...」+Marquee=true；成功有更新→状态「发现新版本 v{ver}！」+弹 UpdateNotifyForm；UserChoice 2→AddSkippedVersion+「已跳过版本 v{ver}」；3→「已忽略版本 v{ver}，下次启动时再次提示」；无更新→「已是最新版本！」；异常→「检查更新失败」+Alert「检查更新失败：{ex.Message}」title「网络错误」Warning+exception；finally Marquee=false、Value=0、按钮启用。[UF:300-346]
- H11.14 强制重装：无 _lastCheckResult 先触发检查；否则 ShowConfirm「当前版本 v{cur}，确定要强制重装吗？\n将重新下载并覆盖当前程序文件。」title「强制重装」Information；Yes 才弹 UpdateNotifyForm（内部处理下载+退出）。[UF:348-367]
- H11.15 ChangelogForm：继承 HelpForm，标题「更新记录」初始「正在获取更新记录...」；OnLoad 异步 GetRecentReleaseNotesAsync(5)，空→「暂无更新记录。」，异常→「获取更新记录失败，请检查网络连接后重试。」；顶部滚动。[CLF:9-42]
- H11.16 HelpForm：700×560 CenterParent FixedDialog 无最大最小化 ShowIcon=false；顶栏 BarHeight 高标题(Theme.Head)+1px 分隔；正文 RichTextBox 只读/无边框/垂直滚动/DetectUrls=false/WordWrap，包 Padding(16,6,16,8) 容器；底栏单「关闭」主按钮；AcceptButton=CancelButton=关闭；OnLoad 滚动顶部+关闭按钮 Focus。[HF:21-128]

### H.12 NoteForm / NoteListItemControl
- H12.1 窗口：非模态单例；Text「笔记」900×580 Min 640×420 CenterScreen、KeyPreview、Icon=WindowIcons.Notes；SplitContainer 垂直 SplitterWidth=4 FixedPanel1，OnLoad SplitterDistance=280（不足时取 Panel1MinSize）。[NF:64-80,421-430]
- H12.2 列表项：高 44 Dock=Top、Padding(8,5,8,4)、Cursor=Hand、DoubleBuffered；标题 Label(8,5,W-16,20) Font=Theme.Head，空标题显示「(无标题)」；时间 Label(8,27,W-16,14) Font=Theme.Caption 格式 yyyy-MM-dd HH:mm:ss；三态底 selected=Selection/hover=Hover/默认=Surface；标题色 selected=SelectionText 否则 Text；时间色 selected=SelectionText 否则 Muted；子控件鼠标事件冒泡到本体；OnClick SetSelected(true)+Selected 事件。[NLIC:26-144]
- H12.3 搜索：ThemeField 占位「搜索标题或内容...」；Enter 或「搜索」按钮 ApplyFilter；关键词 Trim 后对 Title/PlainText OrdinalIgnoreCase Contains；空关键词全量；重建列表（逆序 Add 让第一条在顶）；保持 _currentId 选中并 ScrollIntoViewSafe；切前 FlushSave。[NF:118-134,359-398]
- H12.4 卡片：右侧 GlassPanel Padding(14,14,14,8)；卡片 Panel 自绘 Surface 填充+1px 描边，焦点在标题或正文时 2px Accent 描边（Enter/Leave 重画）；标题区高 38 内 Padding(0,4,0,6)、「标题：」Label(Dock=Left,Muted)+无边框 TextBox 占位「输入标题...」、Enter 跳正文；底边 1px Divider。[NF:172-294]
- H12.5 正文：RichTextBox 无边框 WordWrap DetectUrls=true 垂直滚动；加载有 RtfContent 先试 Rtf= 赋值（异常退 Text=PlainText）再 RecolorContentText（全选 SelectionColor=Theme.P.Text 再还原光标，因 RTF 钉着旧主题色）；换肤 _suppressContentEvents 包住 RecolorContentText 防标脏。[NF:273-287,297-341,444-452]
- H12.6 自动保存：1500ms Timer 防抖——Title/Content TextChanged 写 _pendingTitle/_pendingRtf/_pendingPlain 缓存（FlushSave 不读控件，防打断 IME）并 _dirty=true、状态「编辑中...」、标题实时同步列表项 ctrl.Note.Title+UpdateTitle；Tick 到点 FlushSave+「已自动保存 ✓」3s 后清空；Ctrl+S（KeyPreview）立即 FlushSave+「已保存 ✓」+SuppressKeyPress；FlushSave——NoteStore.Update+内存 UpdatedAt=Now+移到 _allNotes[0]（不刷列表 UI）；OnFormClosing 停 Timer+FlushSave。[NF:41-59,86-95,537-605,619-624]
- H12.7 状态栏：高 Theme.P.RowHeight 底栏（GlassPanel），左「共 {filtered} / {all} 条笔记」(Muted) 右「编辑中.../已自动保存 ✓/已保存 ✓/空」三态（宽 130 右对齐）；顶部 1px Divider。[NF:243-271,416-419,569-577]
- H12.8 新建/删除：新建——FlushSave→NoteStore.Add()→插 _allNotes[0]→清搜索框→ApplyFilter→选中→LoadNoteToEditor→焦点 _txtTitle 全选；删除——ShowConfirm「确定删除笔记「{title}」吗？此操作不可恢复。」（空标题用「(无标题)」）Yes 才 NoteStore.Delete+清编辑器+ApplyFilter+选中第一条。[NF:485-535]

### H.13 CustomCommandManagerForm
- H13.1 骨架：Text「自定义命令管理」Icon=WindowIcons.Cmdmgr，1250×650 FixedDialog CenterParent ShowInTaskbar=false 无最大最小化；DataGridView Dock=Fill、无新增行、允许 Delete 键删行、无行头、列 AutoSize Fill、FullRowSelect 单选、不可拖列序；BindingList<CustomCommandItem> 数据源。[CCM:26-48,321-322]
- H13.2 列：命令名(Name,FillWeight 25 可编辑)；执行的命令(Command,40,ReadOnly、双击或右键弹 CellEditDialog 编辑、换行 WrapMode)；工作目录(WorkDir,30,ReadOnly、双击 FolderBrowserDialog)；显示窗口(ShowWindow,10,CheckBoxColumn)；分组(GroupName,15,ComboBoxColumn DropDown 可输入新组名)；按钮颜色(ButtonColor,12,ReadOnly、单击弹 ColorDialog)。[CCM:50-113]
- H13.3 分组下拉：列 Items 先加 ""；编辑时 EditingControlShowing 动态收集 _binding 中非空 GroupName（排序）+首项 ""（空=独立按钮）；空 GroupName 单元格显示「(独立按钮)」（从 DataBoundItem 取真值防 DataError 回滚）；DataError——ThrowException=false，Commit 上下文且组名列时把 ComboBox.Text.Trim 加入列 Items、强制写单元格值、EndEdit 重验证；Combo Leave 时 SelectedItem==null 且文本非空则 CurrentCell.Value=Text.Trim。[CCM:84-95,130-147,185-242,466-476]
- H13.4 颜色列：CellFormatting 用 ColorTranslator.FromHtml 解析，BackColor/ForeColor/Selection 两态全设同色（隐藏文字显示纯色块，失败静默）；CellClick 弹 ColorDialog（解析失败默认 FromArgb(123,31,162)），确定后 ColorTranslator.ToHtml 写回+InvalidateCell；SelectionChanged 若当前格在颜色列则跳回第 0 列（避免全选文字白块）。[CCM:115-129,244-274]
- H13.5 行高：RowsAdded 全表 AutoSizeAllRows；命令列值变时 AutoSizeRow——空→52；否则 lines=Split('\n').Length、estimatedHeight=max(lines*16,60)+30、上限 230。[CCM:276-282,422-446]
- H13.6 按钮区：左侧组 新增/复制/删除（Gap 间隔）后加 Group-Gap 再上移/下移（全 Anchor Top|Left）；右侧 DialogButtonBar.LayoutRight(取消, 确定)，确定 Primary+DialogResult.OK、取消 DialogResult.Cancel；AcceptButton=确定、CancelButton=取消。[CCM:284-300,332-352]
- H13.7 行操作：新增 Name="新命令" Command/WorkDir 空、定位末行 BeginEdit；复制 Name+「 (副本)」全字段复制插原行后并编辑；删除直接 _binding.Remove；上移/下移边界外不动作，移动后定位该行第 0 列；Ctrl+C 拦截——编辑态且编辑控件有选中文本时只复制选中文本（不复制整行）。[CCM:370-419,478-491]
- H13.8 持久化：OnFormClosing 且 DialogResult==OK——EndEdit 后 CsvSettings.SetCustomCommands(new List(_binding))（键 CustomCommands）；构造时 GetCustomCommands 载入并把已有分组名补进列 Items。[CCM:310-319,493-504]

**WPF 对照（§H）**
- Theme 令牌/字体（H1）：**遵循（有偏差）** —— 令牌色值逐值一致，但 WPF 版 FontSizePx 基准改 12（非 9pt）、无 Previous/PreviousDark/FontMigrationMap/ThemeRecolor、字号缩放换算不同（BodySize=px、List=px+(px>=14?0.5:1)、Caption=max(10,px-1)、Mono=max(10,px-0.5)），无 Code/TitleBold/ListBold/BodyBold 对应发布键；Initialize 已按存档皮肤+明暗 Rebuild。[wpf/Theme/Theme.cs:39-49,135-167]
- ThemeControls 控件族（H3）：**部分遵循** —— TkButton/TkGhostButton/TkDangerButton/TkSegmentButton/TkInput/TkCombo/TkCheck/TkTabButton 存在；RadioButton/GroupBox/Field 占位聚焦 2px/GlassPanel/ThemeProgressBar(Marquee)/ThemeTopBar 渐变/DialogButtonBar/Metrics 未移植（Styles.xaml 无对应键）。[wpf/Theme/Styles.xaml:12-201]
- ThemeRefresh（H2）：**偏离** —— DynamicResource 架构等价，整树遍历与原生句柄重建删除（WPF 无 comctl32 白条问题）；菜单渲染器未移植（原生 ContextMenu）。[wpf/Theme/Theme.cs:52-57]
- AppBackground/壁纸（H4）：**未移植** —— csproj Exclude AppBackground.cs/WallpaperForm.cs，WPF 无 background.b64 缓存、无 LRU 合成、无玻璃 alpha 反解、无五铺放。[wpf/wxd.files.wpf.csproj:35]
- WallpaperForm 防闪（H5）：**未移植** —— WPF 无对应基类（合成与 WS_EX_COMPOSITED 语义不同，需按 WPF 重设计）。[wpf/wxd.files.wpf.csproj:35]
- SettingsForm（H6）：**未移植** —— 完全缺失。[wpf/wxd.files.wpf.csproj:35]
- Alert（H7）：**偏离** —— wpf/Shell/Alert.cs 只有 OK/YesNo 两态，无三按钮、无 58px 页眉与图标字形/配色、无 200-600 自适应、无复制后「已复制」1500ms 还原（复制按钮文案「复制详情」且不置灰）、Esc 语义待核。[wpf/Shell/Alert.cs:16-127]
- Toast（H8）：**遵循** —— 色条三色/2000+260ms/6 条堆叠/16px 边距 8px 间隙/NOACTIVATE+TOOLWINDOW/焦点归还/Shorten 一致；淡出用 DoubleAnimation 260ms 等价 Timer；差异：WinForms 记 GetFocus 也还焦点，WPF 只还 foreground；尺寸由 SizeToContent 而非 340px 测量。[wpf/Shell/Toast.cs:21-193]
- 临时目录兜底（H10 追加）：**WPF 侧新增** —— 进程被降到低完整性（exe 从带 `Mandatory Label\Low` 标签的目录继承，本仓库即是）时，`%TEMP%` 是中完整性且无 Low 写权限，`Cursor.LoadFromStream` → `FileHelper.CreateAndOpenTemporaryFile("WPF")` 抛 `UnauthorizedAccessException`，从 `GridViewColumnHeader.HookupGripperEvents` → `ApplyTemplate` → 首次 `Measure` 一路炸到 `Window.Show()`（表现为启动弹异常框 + 列头拖拽失效）。修法：`App.OnStartup` 第一行 `EnsureWritableTemp()`——先探系统 `%TEMP%` 是否真能写（能写就完全不动环境变量），不能写才把进程级 `TMP`/`TEMP` 指向 `<BaseDirectory>\.wxd-work\tmp`（再退 `<BaseDirectory>\wxd-tmp`）。只改本进程，不动系统环境变量、不改任何文件权限。验收：`wxd.files.wpf.TableTests/TempFallbackTests.cs`（把 TMP/TEMP 指到"文件当目录"的假路径后必须切走且切到可写目录；本来可写时必须保持原值）。
- WindowIcons（H9）：**未移植** —— 资源已 EmbeddedResource 但 WPF 无读取代码，窗口无图标。[wpf/wxd.files.wpf.csproj:35]
- Program/单实例（H10）：**部分遵循** —— 三段异常+_handlingFatal 递归保护+崩溃日志目录一致；差异：日志版本串写死「wpf v1.0.0」、无 GDI 计数（合理偏离）；SingleInstanceGuard 共用同一份源（TryAcquire/Signal 语义相同），但 App 未调 StartListener、唤起后无接收方；MessageBox 标题「wxd-gaming」偏离「多窗格文件夹管理器」。[wpf/App.xaml.cs:20-100]
- Update 体系（H11）：**未移植** —— UpdateHelper/UpdateForm/UpdateNotifyForm/ChangelogForm/HelpForm 全部 Exclude，UpdateLastCheckTime 等三键无读写方。[wpf/wxd.files.wpf.csproj:35]
- Note（H12）：**未移植** —— NoteForm/NoteListItemControl Exclude（NoteStore/NoteItem 逻辑层已链接编译）。[wpf/wxd.files.wpf.csproj:35]
- CustomCommandManagerForm（H13）：**未移植** —— 窗体 Exclude（CustomCommandItem/CsvSettings.Get/SetCustomCommands 逻辑层已链接）。[wpf/wxd.files.wpf.csproj:35]
- Styles 覆盖度：**待核** —— TkListItem/TkCard/TkWindow/TkScrollBar 等存在，但与 WinForms 具体绘制参数（列表项三态取色、卡片焦点 2px）的逐值一致性未逐条核对。
