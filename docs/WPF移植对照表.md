# WPF 移植功能对照表

> 目标：`wxd.files.wpf` 按**功能 1:1** 复刻 `wxd.files.winforms`。本表由 WinForms 源码逐文件清点生成，条目与顺序以 WinForms 为准，不由移植方挑选。
> 状态口径：**已有** = WPF 里能等价操作；**部分** = 有入口但能力缺项；**缺失** = WPF 里不存在。
> 每条带 `文件:行号` 证据，改完就在状态列打勾并附验收方式。
> **每条功能「精确怎么运转」（常量/公式/时序/顺序/默认值/边界/文案）在 [WPF移植规则清单.md](WPF移植规则清单.md)，移植前必须先查规则清单再写代码。**

## 底数

| 层 | 行数 | WPF 现状 |
| --- | --- | --- |
| 逻辑层（解析/缓存/设置/引擎） | 11,764 | 已 100% 共用：csproj 用 `Compile Include="../wxd.files.winforms/*.cs"` 直接编译 |
| 界面层（含全部交互功能） | 44,991 | 自写 4,141 行，约 9% |

界面层未移植的主要文件（行数）：TableBrowserControl 6418、FileBrowserPanel 4157、LargeFileReaderControl 3842、CsvReaderForm 3091、ConflictResolveControl 1995、VersionCompareForm 1795、DataGridLinkToolTip 1717、Form1 1712、ThemeControls 1354、LargeFileViewer 1209、HttpToolPanel 1192、CronBuilderControl 1163、ColumnLinkSetupDialog 1063 等。

编号说明：§1 用流水号 1–46，§5 用 47–93，§4 用 94–163（这三节按盘点先后连续编号）；§2 用 `R组.项`、§3 用 `M组.项`（同组内引用方便）。跨节引用一律写 `§2-R7.2` 这种形式，别只写「7.2」。

---

## 1. 工具箱（6 页签）

引擎侧已共用：`JsonToolEngine`、`HttpToolEngine`/`SavedHttpRequest`、`TimeToolEngine`/`TimeUnit`、`CronToolEngine`/`CronSchedule`/`CronDialect`、`EncodingToolEngine`/`TextToolResult`、`HashToolEngine`、`YamlToolEngine`，加支撑件 `TextFileReader`（BOM→严格 UTF-8→GB18030）、`AtomicFileWriter`。
行为规格已有现成文档：[skills/Toolbox.md](file:///D:/work/wxd.files.winforms/wxd.files.winforms/skills/Toolbox.md)（可直接当验收清单）。

| # | 功能条目 | WinForms 证据 | 状态 |
| --- | --- | --- | --- |
| 1 | 工具箱窗体：ClientSize 1320×820、最小 1000×620、6 页签固定顺序 JSON→YAML→时间戳→编码→HTTP→Cron、自绘页签（固定宽 160）、单例入口（工具栏按钮 + 托盘菜单）、关闭时拦截未保存 | [ToolboxForm.cs:33-63](file:///D:/work/wxd.files.winforms/wxd.files.winforms/ToolboxForm.cs#L33-L63), [:147-150](file:///D:/work/wxd.files.winforms/wxd.files.winforms/ToolboxForm.cs#L147-L150) | 缺失 |
| 2 | JSON 页签标题随脏标记联动 `JSON · 文件名 *` | [ToolboxForm.cs:81-86](file:///D:/work/wxd.files.winforms/wxd.files.winforms/ToolboxForm.cs#L81-L86) | 缺失 |
| 3 | 面板骨架：顶部 46px 玻璃工具条（可换行、编码页 84px）、底部 26px 状态栏（错误红）、按钮/输入框/复选工厂、只读编辑器工厂（等宽、不换行、AcceptsTab）、统一复制文案（空/成功 N 字符/失败） | [ToolPanelBase.cs:25-181](file:///D:/work/wxd.files.winforms/wxd.files.winforms/ToolPanelBase.cs#L25-L181) | 缺失 |
| 4 | JSON：打开文件（json/jsonc 过滤器）+ 拖放、400ms 防抖重解析 | [JsonToolPanel.cs:280-306](file:///D:/work/wxd.files.winforms/wxd.files.winforms/JsonToolPanel.cs#L280-L306), [:174-179](file:///D:/work/wxd.files.winforms/wxd.files.winforms/JsonToolPanel.cs#L174-L179) | 缺失 |
| 5 | JSON：保存/另存为（默认 untitled.json、新档 UTF-8 无 BOM、原子写、失败文案）、换文件未保存确认 | [JsonToolPanel.cs:345-395](file:///D:/work/wxd.files.winforms/wxd.files.winforms/JsonToolPanel.cs#L345-L395) | 缺失 |
| 6 | JSON：含注释（JSONC）保护——不自动格式化、破坏性操作前弹确认 | [JsonToolPanel.cs:311-319](file:///D:/work/wxd.files.winforms/wxd.files.winforms/JsonToolPanel.cs#L311-L319), [:553-556](file:///D:/work/wxd.files.winforms/wxd.files.winforms/JsonToolPanel.cs#L553-L556) | 缺失 |
| 7 | JSON：格式化（缩进 2、中文不转义）/ 压缩为一行 / key 递归排序（Ordinal、数组不动）、结果与原文相同不标脏 | [JsonToolEngine.cs:34-45](file:///D:/work/wxd.files.winforms/wxd.files.winforms/JsonToolEngine.cs#L34-L45), [:304-325](file:///D:/work/wxd.files.winforms/wxd.files.winforms/JsonToolEngine.cs#L304-L325) | 缺失 |
| 8 | JSON：宽松解析——允许尾逗号/注释，严格失败后给非字符串 key 补引号重试并在状态栏注明 | [JsonToolEngine.cs:28-86](file:///D:/work/wxd.files.winforms/wxd.files.winforms/JsonToolEngine.cs#L28-L86) | 缺失 |
| 9 | JSON：错误定位文案「JSON 语法错误（第 X 行，第 Y 列）：…」 | [JsonToolEngine.cs:77-86](file:///D:/work/wxd.files.winforms/wxd.files.winforms/JsonToolEngine.cs#L77-L86) | 缺失 |
| 10 | JSON：右侧树渲染（`$ { } (n)` 根、`"key": 预览`、`[i]: 预览`、>80 字符截断加 …）、默认只展开根、全部展开/折叠 | [JsonToolPanel.cs:466-611](file:///D:/work/wxd.files.winforms/wxd.files.winforms/JsonToolPanel.cs#L466-L611) | 缺失 |
| 11 | JSON：树内搜索（大小写不敏感、命中红色、Enter/Shift+Enter 上下个、自动展开祖先、第 n/m 计数） | [JsonToolPanel.cs:615-700](file:///D:/work/wxd.files.winforms/wxd.files.winforms/JsonToolPanel.cs#L615-L700) | 缺失 |
| 12 | JSON：快捷键 Ctrl+O / Ctrl+S / Ctrl+F / F3 / Shift+F3 | [JsonToolPanel.cs:704-728](file:///D:/work/wxd.files.winforms/wxd.files.winforms/JsonToolPanel.cs#L704-L728) | 缺失 |
| 13 | JSON：左右分栏可拖、最小宽度夹紧 | [JsonToolPanel.cs:155-222](file:///D:/work/wxd.files.winforms/wxd.files.winforms/JsonToolPanel.cs#L155-L222) | 缺失 |
| 14 | HTTP：顶部方法下拉 GET/POST/PUT/DELETE + URL + 次数 + 线程 + 发送/格式化响应/复制结果 | [HttpToolPanel.cs:108-155](file:///D:/work/wxd.files.winforms/wxd.files.winforms/HttpToolPanel.cs#L108-L155) | 缺失 |
| 15 | HTTP：五页签 参数/请求头/响应/请求/响应头，发送后不自动切页 | [HttpToolPanel.cs:165-294](file:///D:/work/wxd.files.winforms/wxd.files.winforms/HttpToolPanel.cs#L165-L294) | 缺失 |
| 16 | HTTP：方法分流——GET/DELETE 参数拼 URL 且隐藏 Body 行；POST/PUT 显示 Body 单选 none/json/x-www-form-urlencoded/multipart（默认 multipart） | [HttpToolPanel.cs:490-500](file:///D:/work/wxd.files.winforms/wxd.files.winforms/HttpToolPanel.cs#L490-L500), [:782-827](file:///D:/work/wxd.files.winforms/wxd.files.winforms/HttpToolPanel.cs#L782-L827) | 缺失 |
| 17 | HTTP：参数/请求头两列网格（键 35 / 值 65、行头 24px 选中整行、Del 删行） | [HttpToolPanel.cs:551-591](file:///D:/work/wxd.files.winforms/wxd.files.winforms/HttpToolPanel.cs#L551-L591) | 缺失 |
| 18 | HTTP：请求头键值下拉候选（17 个常用头 + 按键给值候选）、进编辑 200ms 自动展开、前缀联想 | [HttpToolPanel.cs:38-54](file:///D:/work/wxd.files.winforms/wxd.files.winforms/HttpToolPanel.cs#L38-L54), [:606-724](file:///D:/work/wxd.files.winforms/wxd.files.winforms/HttpToolPanel.cs#L606-L724) | 缺失 |
| 19 | HTTP：编码下拉 UTF-8/GBK/GB18030，影响请求体字节、form 转义、无 charset 时的响应兜底解码 | [HttpToolPanel.cs:150-151](file:///D:/work/wxd.files.winforms/wxd.files.winforms/HttpToolPanel.cs#L150-L151), [HttpToolEngine.cs:41-54](file:///D:/work/wxd.files.winforms/wxd.files.winforms/HttpToolEngine.cs#L41-L54) | 缺失 |
| 20 | HTTP：组装规则（手写 Content-Type 优先、none+手写 CT 原样组体、urlencoded 保留同名多份、json 保序值转字符串、multipart 固定边界预览与发送一致） | [HttpToolPanel.cs:784-823](file:///D:/work/wxd.files.winforms/wxd.files.winforms/HttpToolPanel.cs#L784-L823) | 缺失 |
| 21 | HTTP：发送与重入保护（超时固定 30s、无取消按钮、gzip/deflate 透明解压） | [HttpToolPanel.cs:858-859](file:///D:/work/wxd.files.winforms/wxd.files.winforms/HttpToolPanel.cs#L858-L859), [HttpToolEngine.cs:31-36](file:///D:/work/wxd.files.winforms/wxd.files.winforms/HttpToolEngine.cs#L31-L36) | 缺失 |
| 22 | HTTP：单次响应展示（`HTTP 码 原因 · ms · N 字节`、≥400 红、二进制提示、空 body） | [HttpToolPanel.cs:874-880](file:///D:/work/wxd.files.winforms/wxd.files.winforms/HttpToolPanel.cs#L874-L880) | 缺失 |
| 23 | HTTP：压测（次数 1-500、线程 1-64 越界夹紧、按线程认领、汇总 QPS/平均/最快/最慢/首个错误、全败标红） | [HttpToolPanel.cs:893-949](file:///D:/work/wxd.files.winforms/wxd.files.winforms/HttpToolPanel.cs#L893-L949) | 缺失 |
| 24 | HTTP：格式化响应（JSON 美化 / 非 JSON 保持原样） | [HttpToolPanel.cs:1166-1190](file:///D:/work/wxd.files.winforms/wxd.files.winforms/HttpToolPanel.cs#L1166-L1190) | 缺失 |
| 25 | HTTP：保存档 CRUD，落盘 `.wxd-work/http-requests.json`（tmp+move 原子替换、损坏备份 `.bad`、旧档字段兼容） | [HttpToolPanel.cs:973-1138](file:///D:/work/wxd.files.winforms/wxd.files.winforms/HttpToolPanel.cs#L973-L1138) | 缺失 |
| 26 | 时间：当前本地时间 + 秒/毫秒/纳秒三个只读实时框，每秒刷新且仅面板可见时计时；纳秒 100ns 精度、越界提示 | [TimeToolPanel.cs:79-123](file:///D:/work/wxd.files.winforms/wxd.files.winforms/TimeToolPanel.cs#L79-L123), [:398-417](file:///D:/work/wxd.files.winforms/wxd.files.winforms/TimeToolPanel.cs#L398-L417) | 缺失 |
| 27 | 时间：时间戳→时间三行独立（秒/毫秒/纳秒，按单位显式解析不猜位数）、按钮+回车、失败标红 | [TimeToolPanel.cs:128-164](file:///D:/work/wxd.files.winforms/wxd.files.winforms/TimeToolPanel.cs#L128-L164), [:441-459](file:///D:/work/wxd.files.winforms/wxd.files.winforms/TimeToolPanel.cs#L441-L459) | 缺失 |
| 28 | 时间：时间→时间戳（年 1900-2100、月、日随年月联动、时分秒、输出单位下拉、任一变化自动重算、缺项报错文案） | [TimeToolPanel.cs:166-263](file:///D:/work/wxd.files.winforms/wxd.files.winforms/TimeToolPanel.cs#L166-L263), [:495-509](file:///D:/work/wxd.files.winforms/wxd.files.winforms/TimeToolPanel.cs#L495-L509) | 缺失 |
| 29 | 时间：详细报告（UTC/本地/ISO/高精度/星期/相对时间）+ 复制详细结果 + 填入当前 | [TimeToolEngine.cs:284-322](file:///D:/work/wxd.files.winforms/wxd.files.winforms/TimeToolEngine.cs#L284-L322) | 缺失 |
| 30 | Cron：方言下拉 标准/Quartz/Spring（默认 Quartz）、占位与提示随方言切换 | [CronToolPanel.cs:69-74](file:///D:/work/wxd.files.winforms/wxd.files.winforms/CronToolPanel.cs#L69-L74), [:185-197](file:///D:/work/wxd.files.winforms/wxd.files.winforms/CronToolPanel.cs#L185-L197) | 缺失 |
| 31 | Cron：350ms 防抖解析 + 回车立即、解析报告（规范/宏展开/一句话说明/逐字段明细/接下来 10 次含星期）、无触发与失败文案 | [CronToolPanel.cs:81-121](file:///D:/work/wxd.files.winforms/wxd.files.winforms/CronToolPanel.cs#L81-L121), [:262-315](file:///D:/work/wxd.files.winforms/wxd.files.winforms/CronToolPanel.cs#L262-L315) | 缺失 |
| 32 | Cron：示例池（每方言 6-7 条、随机不重复、回填生成器）+ 语法参考（内置 80 行中文） | [CronToolPanel.cs:18-48](file:///D:/work/wxd.files.winforms/wxd.files.winforms/CronToolPanel.cs#L18-L48), [:231-247](file:///D:/work/wxd.files.winforms/wxd.files.winforms/CronToolPanel.cs#L231-L247) | 缺失 |
| 33 | Cron 生成器：字段页签按方言（标准 5 / Quartz 7 / Spring 6）、模式单选 指定/周期/间隔/特殊 | [CronBuilderControl.cs:425-432](file:///D:/work/wxd.files.winforms/wxd.files.winforms/CronBuilderControl.cs#L425-L432), [:180-186](file:///D:/work/wxd.files.winforms/wxd.files.winforms/CronBuilderControl.cs#L180-L186) | 缺失 |
| 34 | Cron 生成器：取值网格每行固定 10 个复选框 + 强制换行 + 等宽对齐、全选/取消全选、周字段周一在前显示中文 | [CronBuilderControl.cs:816-915](file:///D:/work/wxd.files.winforms/wxd.files.winforms/CronBuilderControl.cs#L816-L915) | 缺失 |
| 35 | Cron 生成器：周期「从/到」、间隔「从/每 N」、数字框失焦夹紧回写、空勾选等同 `*` | [CronBuilderControl.cs:505-541](file:///D:/work/wxd.files.winforms/wxd.files.winforms/CronBuilderControl.cs#L505-L541), [:673-680](file:///D:/work/wxd.files.winforms/wxd.files.winforms/CronBuilderControl.cs#L673-L680) | 缺失 |
| 36 | Cron 生成器：日特殊（L / L-n / LW / nW，n 按选项显隐）、周特殊（dL / d#n） | [CronBuilderControl.cs:567-637](file:///D:/work/wxd.files.winforms/wxd.files.winforms/CronBuilderControl.cs#L567-L637) | 缺失 |
| 37 | Cron 生成器：Quartz 下日/周自动互斥补 `?`、年不限省略第 7 段、切标准方言清空特殊、连续 ≥3 压缩为 `a-b`、预览行 | [CronBuilderControl.cs:932-1038](file:///D:/work/wxd.files.winforms/wxd.files.winforms/CronBuilderControl.cs#L932-L1038) | 缺失 |
| 38 | Cron：上下分栏（结果区默认高、用户拖过不再自动改） | [CronToolPanel.cs:95-158](file:///D:/work/wxd.files.winforms/wxd.files.winforms/CronToolPanel.cs#L95-L158) | 缺失 |
| 39 | 编码：工具条两行 16 项——Unicode 转义/还原（+仅转义非 ASCII）、UTF-8 Hex / Hex→文本、Base64 编解码、URL 编解码、HTML 编解码、MD5、SHA256（+大写输出）、文件 MD5、文件夹 MD5、复制结果 | [EncodingToolPanel.cs:31-63](file:///D:/work/wxd.files.winforms/wxd.files.winforms/EncodingToolPanel.cs#L31-L63) | 缺失 |
| 40 | 编码：左右双编辑器 + 分栏中央 ⇄ 交换按钮（30×30、悬于分割条中点、交换提示文案） | [EncodingToolPanel.cs:20-26](file:///D:/work/wxd.files.winforms/wxd.files.winforms/EncodingToolPanel.cs#L20-L26), [:121-127](file:///D:/work/wxd.files.winforms/wxd.files.winforms/EncodingToolPanel.cs#L121-L127) | 缺失 |
| 41 | 编码：各转换的错误口径（非法转义带字符位、Hex 分隔符与 `0x` 容忍、Base64 自动补 `=`、非严格 UTF-8 报错） | [EncodingToolEngine.cs:43-206](file:///D:/work/wxd.files.winforms/wxd.files.winforms/EncodingToolEngine.cs#L43-L206) | 缺失 |
| 42 | 编码：哈希只有 MD5/SHA256（默认小写）、空文本也计算并提示 | [HashToolEngine.cs:10-27](file:///D:/work/wxd.files.winforms/wxd.files.winforms/HashToolEngine.cs#L10-L27), [EncodingToolPanel.cs:163-174](file:///D:/work/wxd.files.winforms/wxd.files.winforms/EncodingToolPanel.cs#L163-L174) | 缺失 |
| 43 | 编码：文件 MD5（流式，输出 文件/MD5/大小）+ 文件夹 MD5（后台递归、无权限跳过计数、按相对路径排序、汇总、重入保护） | [EncodingToolPanel.cs:176-274](file:///D:/work/wxd.files.winforms/wxd.files.winforms/EncodingToolPanel.cs#L176-L274) | 缺失 |
| 44 | YAML：单编辑器就地转换（YAML→JSON / JSON→YAML / 校验 / 复制全部 / 清空）+ 初始引导文案 | [YamlToolPanel.cs:16-72](file:///D:/work/wxd.files.winforms/wxd.files.winforms/YamlToolPanel.cs#L16-L72) | 缺失 |
| 45 | YAML：标量推断规则、多文档 `---` 拒绝、锚点循环引用报错、校验=转 JSON 再解析 | [YamlToolEngine.cs:11-148](file:///D:/work/wxd.files.winforms/wxd.files.winforms/YamlToolEngine.cs#L11-L148) | 缺失 |
| 46 | 工具箱整体：窗口位置/尺寸、当前页签、各面板状态**均不持久化**（1:1 移植时保持同样行为，别自作主张加） | ToolboxForm.cs 全文无设置读写 | 缺失 |

小计：46 项，其中 45 项缺失、1 项为「保持不持久化」的口径约束。引擎 9 类已共用，无需移植。

---

## 2. 表格阅读器（CsvReaderForm + TableBrowserControl + 关联/编辑链）

> 证据缩写：`TBC` = [TableBrowserControl.cs](file:///D:/work/wxd.files.winforms/wxd.files.winforms/TableBrowserControl.cs)（6418 行）、`CRF` = [CsvReaderForm.cs](file:///D:/work/wxd.files.winforms/wxd.files.winforms/CsvReaderForm.cs)（3091 行）、`DLT` = [DataGridLinkToolTip.cs](file:///D:/work/wxd.files.winforms/wxd.files.winforms/DataGridLinkToolTip.cs)（1717 行）；其余为同名文件。行号即 `文件:行号`。
> 逻辑层（`FileDataCache`/`CsvSettings`/`ColumnLinkChecker`/`TableFilterExpression`/`ContentFilterMatcher`/`TableRow`）已共用，不算重写。
> 小计 **192 条：已有 25 · 部分 45 · 缺失 121 · 待确认 1**。

### 2.1 窗口 / 页签结构

| # | 功能 | WinForms 证据 | 状态 |
| --- | --- | --- | --- |
| R1.1 | 左右主拆分，左栏最小 300px、可拖 | CRF:502-510 | 已有（未确认最小宽度约束） |
| R1.2 | 左侧「目录树 / 文件列表」再拆分且可拖 | CRF:384-414 | 部分（WPF 固定 2*/3*，不可拖） |
| R1.3 | 目录树自绘：文件图标 + 备注名 + 大小列头 + 悬停/选中态 | CRF:438-448, 1009-1113, 1128-1143 | 部分（纯 DataTemplate，无图标无大小列） |
| R1.4 | 展开节点时懒加载子目录 | CRF:641-671, 683-769 | 部分（WPF 一次性建树） |
| R1.5 | `SHGetFileInfo` 图标缓存 + 显式 `DestroyIcon` 防 GDI 泄漏 | CRF:591-639 | 缺失 |
| R1.6 | 自动排除 `.git`/`.svn` 等 VCS 目录 | CRF:771-795 | 部分（只过滤 Hidden 属性） |
| R1.7 | 多页签宿主：自绘 Tab、页签内 × 关闭热区、备注名做标题 | CRF:456-469, 822-828, 2440-2558 | 缺失（裸 TabControl） |
| R1.8 | 右上「▼」→ 页签清单快速跳转 | CRF:472-499, 2593-2616 | 缺失 |
| R1.9 | 冻结行网格 + 内容网格同列容器（双网格） | TBC:812-822, 1205-1210 | 已有 |
| R1.10 | 加载遮罩「正在加载数据，请稍候…」+ 分批进度 | TBC:2038-2098, 2135-2174 | 缺失 |
| R1.11 | 状态栏 6 字段：保留所有行 / 锁 / 文件名 / 行列坐标 / 重复提示 / 标记区间 | TBC:1011-1113 | 部分（只有标记摘要 + 状态两段） |
| R1.12 | 窗口最小 800×800、默认最大化、标题带目录 | CRF:140-186, 822-828 | 部分 |
| R1.13 | 左栏底部「共 N 个文件」计数 | CRF:227-236, 1855-1875 | 缺失 |

### 2.2 顶部工具区

| # | 功能 | WinForms 证据 | 状态 |
| --- | --- | --- | --- |
| R2.1 | 「刷新目录」重扫当前目录 | CRF:219-223, 1353-1365 | 缺失 |
| R2.2 | 文件名过滤框：占位「文件名过滤，支持 \|\| 和 &&」、300ms 防抖、Esc 清空 | CRF:239-257, 1912-1983, 2069-2088 | 部分（无 Esc；ToolTip 文案不同） |
| R2.3 | 「使用说明」→ HelpForm 全文（约 120 行） | CRF:261-268, 1367-1491 | 缺失 |
| R2.4 | 「搜索文件内容…」+「搜索」，Enter 触发 / Esc 取消 | CRF:271-299, 2773-2942 | 缺失 |
| R2.5 | 「清除」（danger）中断搜索并还原树 | CRF:318-325, 2945-2962 | 缺失 |
| R2.6 | 「Git 拉取」/「SVN 更新」按 VCS 类型切文案 | CRF:331-337, 830-1007, 1496-1580 | 缺失 |
| R2.7 | 「仅显示冲突」复选 → 冲突列表页签 | CRF:339-348, 1584-1706 | 缺失 |
| R2.8 | 「冻结行:」下拉 0–10，改后写目录配置 + 重排网格 | TBC:424-456 | 缺失（WPF 只读配置） |
| R2.9 | 「表头行:」下拉 未设置/第 1–10 行 | TBC:458-484 | 缺失 |
| R2.10 | 「映射行:」下拉 未设置/第 1–min(冻结行,10) 行 | TBC:486-513 | 缺失 |
| R2.11 | 「唯一列:」下拉，按文件持久化，选后立即查重并弹窗 | TBC:515-537, 2286-2305 | 缺失 |
| R2.12 | 「列管理」按钮：文本变「列管理(x/y)」，有隐藏列时转 Danger 红 | TBC:539-549, 2769-2802 | 部分（只有「列」弹菜单，无计数/红字） |
| R2.13 | 「重新加载」（Primary）→ `ReloadContentAsync` | TBC:562-573, 2199-2283 | 缺失 |
| R2.14 | 「高亮匹配」按钮 + 输入框（占位「按回车搜索…」） | TBC:604-626 | 部分（只防抖自动过滤，无按钮） |
| R2.15 | 「高级过滤」按钮 + 输入框（占位「按回车过滤，支持 @line=128」） | TBC:628-650 | 部分（框在，按钮与分工待对齐） |
| R2.16 | 「?」图标按钮（`wenhao.jpg`，失败退化自绘）→ 30s 气泡内含完整过滤语法 | TBC:651-722 | 缺失 |
| R2.17 | 提示文案「如: id=123 or name like test」 | TBC:723-731 | 缺失 |
| R2.18 | 「Git 历史」/「SVN 历史」按钮（仅受控目录出现），透传冻结行/表头行/唯一列/映射行/列显隐/共享缓存 | TBC:5362-5401 | 缺失 |
| R2.19 | `ShowMinimalUI` 精简工具条模式（独立关联窗体用） | TBC:284-291, CsvReaderStandaloneForm.cs:38-39 | 缺失 |
| R2.20 | `DisableColumnManagement`：列管理按钮保留外观（灰不掉红色警示）、下拉全禁用、靠标志位拦 Click | TBC:2702, 5719-5733 | 缺失 |

### 2.3 列相关

| # | 功能 | WinForms 证据 | 状态 |
| --- | --- | --- | --- |
| R3.1 | 列管理对话框：ListView 5 列（选择/字段名(行N)/映射名(行N)/行N/关联）+ 全选 + 取消全选 +「搜索列...」+ 关联列文本 `📋模板`/`📋(模板已删除)`/`⚡N字段`/`📋格式` + 底部 5 按钮 | ColumnManagerDialog.cs:74-93, 134-149, 191-197, 227-233, 292-389 | 缺失 |
| R3.2 | 列显隐按「目录 + 相对路径」持久化并在加载时恢复 | TBC:1560, 2733 | 已有 |
| R3.3 | 双网格列宽双向同步（同步期屏蔽 Scroll 互写，防拖列宽跳回最左） | TBC:915-927, 1124-1153, 1146-1152 | 缺失 |
| R3.4 | 冻结列（最左 N 列）：「冻结到此列」/「取消冻结列」，最多到倒数第二列，按文件持久化，先解冻再冻结 | TBC:1157-1252 | 已有 |
| R3.5 | 冻结面板折叠时把列头交还给内容网格 | TBC:1205-1210, 5602-5606 | 部分 |
| R3.6 | 表头行做列标题；未设置时用 Excel 列名 A/B/C… | TBC:5354-5360, 5610-5622 | 部分 |
| R3.7 | 映射行：列头 Tooltip「映射名 (表头名) - 第N行」、单元格 Tooltip 标题变「映射名(表头名)」 | TBC:488-513, 1644-1652, 1688-1699 | 缺失 |
| R3.8 | 点列头 升/降/无 三态切换（程序化排序） | TBC:3917-4017, 5611 | 已有 |
| R3.9 | 唯一列查重：状态栏「⚠ 唯一列"x"有 N 个重复值(M 处冗余)…点击查看详情」+ 可点跳转 + 重复警告弹窗 | TBC:2510-2609, 2612-2640 | 缺失 |
| R3.10 | 重复值详情窗：汇总文本、按值/行号筛选、列（重复值/次数/所在行号取 `DisplayLineNumber`、上限 20）、双击跳行、复制 TSV（上限 50 行）+「已复制到剪贴板」 | DuplicateDetailForm.cs:57, 71, 150-156, 167-169, 213, 218-234 | 缺失 |
| R3.11 | 跨窗口高亮列 `SetHighlight(col,value,colName,linkConfig)`：命中淡黄底 + 自动回填高级过滤（多值 `or` 串联） | TBC:338-350, 5243-5266 | 缺失 |
| R3.12 | 第 0 列（行号列）强制可见、不参与隐藏 | TBC:2686-2698, 5639-5641 | 缺失（未找到守卫） |
| R3.13 | 隐藏列时 display ↔ original 列索引换算 | TBC:4404-4432, 4958-4964 | 部分（有 `_visibleCols`，换算链不完整） |

### 2.4 过滤与搜索

| # | 功能 | WinForms 证据 | 状态 |
| --- | --- | --- | --- |
| R4.1 | 内容过滤：`\|\|` / `&&` 多词、全列模糊 | TBC:604-626, 3291-3310 | 部分（入口分工待核） |
| R4.2 | 高级过滤 AST：`= != <> > >= < <= like`、引号值、and/or、括号平衡校验、数值优先、`*`/`%` 通配 | TBC:3362-3633, 5268-5351 | 部分（AST 复用；`@` 前缀入口、错误提示链未对齐） |
| R4.3 | `@line` 虚拟列（比行号区显示的行号，不对应数据列） | TBC:3379, 642-719 | 已有 |
| R4.4 | 「保留所有行」：过滤只标色不裁行 | TBC:1047-1059 | 缺失 |
| R4.5 | 命中格标色口径：`Theme.Signal(Red)` + 加粗（缓存 Font 防 GDI 泄漏），冻结区同样生效 | TBC:4551-4581, 4557-4565, 4663-4672 | 部分（冻结区命中色未确认） |
| R4.6 | 过滤后自动滚到首个命中行 | TBC:3226-3277 | 缺失 |
| R4.7 | 后台过滤 + `_filterVersion`/`_pendingFilterVersion` 丢弃过期结果 + 分批绑定 + 进度覆盖层 | TBC:2848-3064, 3647-3833 | 缺失（WPF 只有 300ms 防抖同步执行） |
| R4.8 | 未知列名报错口径 | TBC:2806-2846 | 部分（文案不同） |
| R4.9 | 状态栏「显示 N 列, M 行」/「高级过滤 "x" 未匹配到任何行」 | TBC:3067-3220 | 部分（口径不同） |
| R4.10 | 跨文件内容搜索：异步遍历 CSV/Excel、进度 `total/processing/completed/pct%`、可取消、UTF8/GBK/Default 回退、命中后替换文件树 | CRF:2773-2942, 2945-2962, 2973-3089 | 缺失 |
| R4.11 | 搜索关键字带入新页签（`InitialContentFilter`）并复用同一 `FileDataCache` | CRF:2363-2407 | 缺失 |
| R4.12 | 过滤后仍可跳行号，两种失败提示 | TBC:2660-2683 | 部分 |

### 2.5 行号体系

| # | 功能 | WinForms 证据 | 状态 |
| --- | --- | --- | --- |
| R5.1 | 行号唯一出口 `ResolveRowNumber`：优先 `DisplayLineNumber`，缺失退回「显示位置+1+冻结行」，绝不画空 | TBC:5083-5101 | 已有 |
| R5.2 | 两个网格各自 `RowPostPaint` 画行号（内容区/冻结区分别取号） | TBC:5094-5101, 5103-5117, 5234-5240 | 部分（WPF 是列绑定，冻结区口径待核） |
| R5.3 | 占位行/无源行行号画「—」 | TBC:5119-5120, 5136 | 缺失 |
| R5.4 | 跨行记录显示区间 `L12–L14`（`PhysicalEndLine` > start 才带区间） | TBC:5133-5139 | 缺失 |
| R5.5 | 行号列宽按最大位数自适应（≥50px）+ 禁止手动调整 | TBC:5211-5219 | 缺失 |
| R5.6 | 最大行号 = max(行数+冻结行, 所有行 `PhysicalEndLine`) | TBC:5198-5205 | 已有 |
| R5.7 | 跳转行号对话框：标题「跳转到行号」、提示「有效行号：1–N」、Enter 提交 | LineNumberJumpDialog.cs:32, 39-41 | 已有（文案略有差） |
| R5.8 | 跳转失败两种提示：被过滤隐藏 / 越界（分别给文案） | TBC:2660-2683 | 部分（只有一条通用 FailStatus） |
| R5.9 | 右键「只看该行号（@line=N）」→ 写入高级过滤并触发 | TBC:5155-5160 | 已有 |
| R5.10 | 右键「复制行号 L{N}」→ 剪贴板纯数字 | TBC:5151-5153 | 已有 |
| R5.11 | 状态栏标记摘要「已标记 N 行（源文件 L{min}–L{max}）」 | TBC:5221-5232 | 已有 |
| R5.12 | 无源行号的行（版本对比/冲突）右键显示禁用项「该行没有源文件行号」 | TBC:5163-5167 | 缺失 |
| R5.13 | 状态栏点击坐标文本「行号 {range} 列 {A-Z}(idx)」 | TBC:1088-1093, 4025-4048 | 缺失 |

### 2.6 行标记

| # | 功能 | WinForms 证据 | 状态 |
| --- | --- | --- | --- |
| R6.1 | 以源文件物理行号记账，过滤/排序/重绑后存活 | TBC:4051-4151 | 已有 |
| R6.2 | 点内容区任意单元格即标记整行 | TBC:4025-4048 | 部分（靠 SelectionChanged 折算） |
| R6.3 | Ctrl+点击追加/取消；普通点击整行替换（仅可见行） | TBC:4025-4048, 4051-4070 | 已有 |
| R6.4 | 点冻结行区 → 清空标记并把冻结区滚回顶 | TBC:845-847, 4100-4130 | 已有（清标记；滚回顶待核） |
| R6.5 | 点行号区（RowHeader）标记/取消 | TBC:4100-4130 | 部分 |
| R6.6 | 绘制优先级链：整行铺 `Selection` 底，放在语义色之前，让「改过/重复」覆盖标记；行号区只补 3px 左强调条 | TBC:4590-4597, 5105-5111 | 部分（强调条已有，无优先级链） |
| R6.7 | 清除入口 3 处：行号右键 / 单元格右键 / 换绑数据时 | TBC:4923-4929, 5178-5183, 5556-5557 | 部分（只有 1 处） |
| R6.8 | 标记后恢复滚动位置与当前单元格 | TBC:4100-4151 | 缺失 |
| R6.9 | 行增删（改动物理行号口径）后显式清标记 | TBC:6029-6035, 6109, 6186, 6265 | 缺失（随编辑链一起做） |

### 2.7 编辑与保存（整块缺失，1:1 硬指标）

| # | 功能 | WinForms 证据 | 状态 |
| --- | --- | --- | --- |
| R7.1 | 就地编辑：`EditOnKeystrokeOrF2`、默认 ReadOnly，非行编辑态敲键被拦下转为进入行编辑 | TBC:4272-4294, 5819, 5859 | 缺失 |
| R7.2 | 双击内容单元格 → 进入该行编辑并定位到该列（**WPF 现语义是复制整行，冲突**） | TBC:4254-4262 | 缺失 |
| R7.3 | 右键「编辑」/「编辑行」↔「退出行编辑」/「弹窗编辑」 | TBC:4729-4775 | 缺失 |
| R7.4 | 冻结区单元格也可编辑，`_editingFromFrozen` 分支换算列索引 | TBC:857-864, 4264-4270, 4404-4415 | 缺失 |
| R7.5 | 弹窗编辑器：RichTextBox、「默认格式/自动换行」分段、标题「单元格编辑 — 文件 — 列：X，第 N 行」、保存/关闭、`已保存/未保存 HH:mm:ss`（按 `onSave` 返回的 bool 定色，不再先斩后奏）、CRLF 归一、`customTitle`/`closeOnSave`、只读说明位 | CellEditDialog.cs:23-31, 59, 80, 101-120 | 缺失 |
| R7.6 | 编辑行浅黄底、改过的格浅红底（按原始行/列记录，网格重建后仍有效） | TBC:4362-4402, 4599-4614 | 缺失 |
| R7.7 | EndEdit 后自动滚到下一列并 BeginEdit；用户鼠标移开则不抢焦点 | TBC:4296-4347 | 缺失 |
| R7.8 | Enter 提交整行 / Esc 取消回滚快照 / 新增行 Esc 时删除该行 | TBC:941-957, 5797-6049 | 缺失 |
| R7.9 | 上方插入行 / 下方插入行（`InsertRowAt`，插后自动进行编辑，不即时落盘） | TBC:4875-4897, 6062-6139 | 缺失 |
| R7.10 | 复制当前行（Ctrl+D / 右键，`DuplicateRowAt`，插到源行下方并进编辑；复制行 Esc 不删） | TBC:964-969, 4899-4909, 6141-6208 | 缺失 |
| R7.11 | 删除当前行（Delete / 右键 + 确认框；冻结行拒绝；正在编辑的行拒绝；删后即时落盘） | TBC:970-975, 4911-4921, 6210-6278 | 缺失 |
| R7.12 | 排序态下行操作先确认取消排序 | TBC:6072-6081, 6153-6162, 6243-6248 | 缺失 |
| R7.13 | 每次行操作重建 `_fileData`、重建关联 lookup、保存滚动/当前单元格 | TBC:6101-6118, 6178-6195 | 缺失 |
| R7.14 | CSV 回写：按分隔符重转义（含分隔符/引号/换行才加引号并双写 `""`）、`FileShare.ReadWrite` 覆盖写 | TBC:4435-4483 | 缺失 |
| R7.15 | Excel 回写：带时间戳 `.bak` 备份 → 删原文件 → `MiniExcel.SaveAs(printHeader:false)` → 成功删备份/失败还原 | TBC:4486-5546 | 缺失 |
| R7.16 | 脏标记 + 3s 防抖重试（`SaveDebounceMs`），失败后 `TryFlushToDisk` 再排 | TBC:575-581, 6292-6326 | 缺失 |
| R7.17 | 未保存行视觉：淡黄底 + 单格淡红（按原始行号匹配） | TBC:4617-4638 | 缺失 |
| R7.18 | 状态栏脏提示「⚠ 文件被占用，N 行修改未保存（等待重试…）」（橙色 Signal），保存成功清空 | TBC:6344-6360 | 缺失 |
| R7.19 | 关页签前强制落盘；仍失败弹三按钮「关闭后修改将丢失，是否继续？」 | TBC:6328-6342, CRF:2561-2590 | 缺失 |
| R7.20 | 只读模式 `_isEmbeddedMode`（`SetDataTable` 自动置位）：行内编辑/右键编辑/插删全拦截并提示 | TBC:4275, 5551, 5712-5715, 6066-6070, 6144-6148, 6213-6217 | 缺失 |
| R7.21 | 锁定切换 `_lblLock`：状态栏「已锁定/可编辑」点击切换；Excel 默认锁定；解锁前弹公式/宏丢失警告 | TBC:1061-1074, 4153-4249, 5040-5079 | 缺失 |
| R7.22 | 只读三种文案：「当前状态不支持修改」/「当前模式不允许编辑（文件已锁定）」/「不支持此文件类型的修改」（后者仍开只读弹窗） | TBC:4153-4249 | 缺失 |
| R7.23 | 保存成功后：重查唯一列重复、让缓存失效、通知同缓存页签重算关联色 | TBC:4477-4482, 5440-5445 | 缺失 |
| R7.24 | 性能路径：单行 `_fileData` 原地补丁 + 单格原地刷新（避免 3 万行×52 列全量 ToString） | TBC:5927-5983 | 缺失 |
| R7.25 | 编辑冲突入口复用本控件（`ContextMenuMode.Conflict`） | TBC:4704-4708, 5682-5683, CRF:1584-1706, 2140-2353 | 缺失 |
| R7.26 | 行编辑中压制 Ctrl+D / Delete，避免误删 | TBC:958-961 | 缺失 |

### 2.8 列关联

| # | 功能 | WinForms 证据 | 状态 |
| --- | --- | --- | --- |
| R8.1 | 配置装载：目录级 `GetColumnLinksByDirectory`、`SourceFile` 支持通配（`LinkSourceMatcher`）、`SetDataTable` 路径也重载 | TBC:4717-4719, 5663-5676 | 部分 |
| R8.2 | 模板引用运行时刷新 `RefreshFromTemplate`；保存时引用模板的列只留 `TemplateUid` | TBC:5669-5672 | 缺失 |
| R8.3 | 快速计划 `BuildPlan`（每帧只剩一次 bool 数组判断）+ 后台 `BuildLinkLookupsAsync` | TBC:4946-4989 | 部分（是否走后台构建未确认） |
| R8.4 | 染色规则：`Missing` → 浅红底(255,180,180)/选中(255,150,150)；`Ok` → 显式还原默认底 | TBC:4640-4654 | 部分（只处理 Missing，无还原与色竞争） |
| R8.5 | 悬浮 Tips 三种内容：列头（映射名优先）/ 冻结行单元格（不走关联）/ 数据单元格（无关联时「列名 — 第N行」+ 原值） | TBC:1629-1764 | 部分 |
| R8.6 | 表模式 Tips：`ExtractRows` 展开为内嵌无框表格（无行号/列头/网格线、纯色底、禁滚动禁调整）、自定义表头作首行、警告行置顶、缺列补「-」 | TBC:1818-1893, 1929-1966, DLT:474-556, 673-773 | 缺失 |
| R8.7 | Tips 底部提示语：表模式「右键 → 查看关联表」、截断「更多内容 → 右键固定查看」、行模式按是否含 `→` 判定 | DLT:504, 538-541, 577, 597, 646-650 | 缺失 |
| R8.8 | Tips 富渲染：无边界 Renderer + 自绘 Panel、圆角 6px、主题色（Surface/Border/Link/Divider/Muted/Signal）、`SafeDraw/MeasureString` 兜底、宽 160–520、屏幕边界翻转 | DLT:28-38, 60-92, 178-236, 281-433, 910-955 | 部分（普通 StackPanel，无圆角/富表/翻转） |
| R8.9 | Tips 时序：400ms 悬停定时、切换先隐后延时、移空白停表、到期 HitTest 校验防残留、`MouseLeave`/按下即隐 | DLT:87-176, 116-117, 238-246 | 部分 |
| R8.10 | 固定 Tips（Pinned）：独立不自动关窗、最大可见高 min(450, 屏高 70%)、自带滚动条、边界翻转、Close/Dispose | DLT:249-258, 956-1012, 1478-1543 | 部分（WPF `PinTip` 策略不等价） |
| R8.11 | 已固定 Tips 跟随换肤重绘；宿主 Dispose 时一并关闭防孤儿窗口 | DLT:94-105, 260-275 | 缺失 |
| R8.12 | 「查看关联表」：取第一个有 `TargetFile` 的字段链接、目标不存在报错、用备注名做显示名、独立窗口复用同一缓存与冻结行/表头行/映射行、传 `HighlightColumn*`、`IsLinkedFromCell=true`（尺寸 1300×350 而非常规 1060×620） | TBC:4779-4820, CsvReaderStandaloneForm.cs:20-45 | 部分（WPF 只做 `OpenLinked`+内容过滤） |
| R8.13 | 「编辑关联表」：父窗体新页签打开目标文件（`EditLinkTableRequested`） | TBC:4822-4845, 5682, CRF:2410-2438 | 缺失 |
| R8.14 | 关联值有效性 `IsLinkValueValid` 决定菜单项可否点 | TBC:4783-4784 | 缺失 |
| R8.15 | 关联设置对话框三段式：启用切割 + 分隔符（占位 `# \| :`）+ 取段 -1..9 + 实时预览（样例 `"2#1\|3#1"`）；表头（占位 `道具#数量#权重`）；各段关联（目标文件/关联列/显示列/更新/清除设置）；标题「Tips 显示设置 - 列N」，模板态带 `[模板: x]`/`[模板已删除]` | ColumnLinkSetupDialog.cs:105-107, 158-159, 244-269, 300-398, 812-941 | 缺失 |
| R8.16 | 关联设置未保存守护：关闭/切段各三按钮确认 | ColumnLinkSetupDialog.cs:662-671, 702-706, 756-765 | 缺失 |
| R8.17 | 模板对话框：管理/选择双模式、列表摘要、名称输入、分节预览（【切割方案】【表头】【关联】）、新建/保存/删除（前列举引用文件+列并警告）/编辑配置/「引用此模板」 | LinkTemplateDialog.cs:75-120, 221-270, 302, 317, 323-346, 387, 416 | 缺失 |
| R8.18 | 目标列选择对话框（标题「选择目标列」、提示单选、「搜索列...」、列：选择/字段名(行N)/行N，返回索引+名称）；显示列选择标题「选择显示列 — 用于提示中显示中文名称」 | TargetColumnSelectDialog.cs, ColumnLinkSetupDialog.cs:568 | 缺失 |
| R8.19 | 关联文件选择对话框（标题「选择关联表」、占位「输入关键字筛选文件...」、条目 ToolTip 全路径） | LinkTableSelectorDialog.cs:46, 58-69 | 缺失 |
| R8.20 | Tips 内显示列映射：命中 `值(显示名)`，未命中 `值(未找到)` 并标警告 | TBC:1844-1867 | 缺失 |
| R8.21 | 关联标题拼接（备注名 + `[目标列名]`）：`关联: 文件[列], …` + 换行 `来自: 列名 — 第N行` | TBC:1799-1813 | 缺失 |
| R8.22 | 其他页签保存后本表自动重算关联色（订阅 `FileDataCache.FileSaved`，判断 own/target 命中） | TBC:4995-5028, 6400 | 缺失 |
| R8.23 | 字段级 lookup 前缀键 `rel\|col->fieldN->target:idx` | TBC:1844-1846 | 缺失 |

### 2.9 右键菜单（顺序 + 分隔线 + 禁用条件，逐项）

| # | 菜单 | WinForms 证据 | 状态 |
| --- | --- | --- | --- |
| R9.1 | 内容区单元格菜单：复制 → 编辑 → 编辑行/退出行编辑 → 弹窗编辑 → ─ → 查看关联表 → 编辑关联表 → ─ → 固定Tips → ─ → 上插行 → 下插行 → 复制当前行 → 删除当前行 →（有标记）清除标记（N 行） → ─ → 冻结到此列/取消冻结列 | TBC:4722-4936 | 缺失 |
| R9.2 | 各项禁用条件：编辑类在 `_isEmbeddedMode \|\| _isEditLocked` 禁用；查看/编辑关联表在无关联或值无效时禁用；四个行操作在编辑中/锁定时禁用；`_columnManagementDisabled` 或列数≤1 时冻结项不出现；`ContextMenuMode.None` 整菜单不弹；`Conflict` 转交外部处理器 | TBC:1172, 4701-4708, 4730, 4743, 4765, 4780-4827, 4873-4876 | 缺失 |
| R9.3 | 行号区（RowHeader）菜单：复制行号 → 只看该行号 → 跳转到行号… →（有标记）清除标记；**不受 `ContextMenuMode` 限制** | TBC:4694-4699, 5141-5186 | 部分（并入行菜单，无独立行号区菜单） |
| R9.4 | 冻结行列头菜单：「冻结到此列（前 N 列）」（当前值打勾，最后一列不出现）/「取消冻结列」（N>0 才可点） | TBC:837-844 | 已有 |
| R9.5 | 无冻结行时内容网格列头右键：同 R9.4，且跟随鼠标位置（列头已交还时也能弹） | TBC:4686-4691 | 部分 |
| R9.6 | 冻结区单元格菜单：复制 → 编辑 → 固定Tips → ─ → 冻结到此列/取消冻结列 | TBC:848-887 | 缺失 |
| R9.7 | 目录树右键：设置别名 → ─ → 打开表格、编辑表格 → ─ → 复制文件名、复制文件路径 → ─ → 打开所在文件夹、历史记录对比 → ─ → 编辑冲突（别名用 `NewItemDialog` + 校验，落 `SetFileRemark`） | CRF:2140-2353 | 缺失 |
| R9.8 | 页签右键：复制文件名、复制文件路径、编辑文件 → ─ → 关闭当前/其它/全部页签 | CRF:2619-2677 | 缺失 |

### 2.10 快捷键与鼠标

| # | 功能 | WinForms 证据 | 状态 |
| --- | --- | --- | --- |
| R10.1 | Ctrl+D / Delete / Esc / Enter：复制行 / 删除行 / 取消行编辑 / 提交行编辑 | TBC:929-976 | 缺失 |
| R10.2 | 编辑框方向键：`IsInputKey=true` + 吞四向键，左右模拟光标、上下原地（防跳格） | TBC:978-990, 6362-6394 | 缺失 |
| R10.3 | 过滤框 Enter 触发 / Esc 清空并触发（内容框与高级框各自） | TBC:622-626, 646-650 | 部分（只有防抖） |
| R10.4 | 文件过滤框 Esc 清空并还原完整目录树 | CRF:253-257 | 缺失 |
| R10.5 | 内容搜索框 Enter 搜索 / Esc 取消 | CRF:285-299 | 缺失 |
| R10.6 | 树节点单击/双击打开右侧页签 | CRF:2091-2136 | 部分（只双击） |
| R10.7 | **反向多出**：WPF 已实现 `Ctrl+C 复制选中行` 与 `Ctrl+G 跳行号`，但 WinForms 表格阅读器侧检索不到对应实现（只有 FileBrowserPanel / LineListView / LargeFileReaderControl 有 Ctrl+C） | TablePane.xaml.cs:1021-1045 | 待确认（1:1 口径下是否删除） |
| R10.8 | 内容网格 ↔ 冻结网格横向滚动双向同步（`_syncingScroll` 防回环 + `_preferredHorizontalOffset` 记录真实意图） | TBC:907-924, 1146-1152, 1223-1228 | 部分（band 用 TranslateTransform 横随，纵向双向未确认） |
| R10.9 | 点冻结区强制滚回首行，`CurrentCellChanged` 同样钳制 | TBC:846-847, 889-897 | 缺失 |
| R10.10 | 列头点击排序三态 | TBC:3917-4017 | 已有 |
| R10.11 | 内容单元格单击 = 整行标记 + 状态栏坐标 | TBC:4025-4048 | 已有（见 R6.2） |
| R10.12 | 右键弹出前主动隐藏 Tips 防遮挡 | TBC:885, 1164, 4935 | 缺失 |
| R10.13 | 固定 Tips 内滚轮驱动自绘滚动条 | DLT:1527-1543 | 缺失 |
| R10.14 | 双击冻结区单元格直接开弹窗编辑（`_editingFromFrozen=true`） | TBC:898, 4264-4270 | 缺失 |
| R10.15 | 树节点文本「备注名 (文件名)」+ 双击打开 | CRF:673-681, 2091-2136 | 部分 |
| R10.16 | `BufferedDataGridView` 开双缓冲（宽表滚动 91ms→12ms） | TBC:1255-1272 | N/A（WPF 天然合成；背景切片需另验） |

### 2.11 持久化（`CsvSettings` 键的读写方）

配置落地：目录下 `.wxd-work/config.json`（随目录走）— CRF:1484-1488, CsvSettings.cs:1073

| # | 键 / API | WinForms 证据 | 状态 |
| --- | --- | --- | --- |
| R11.1 | `Get/SetCsv/ExcelFrozenRowsByDirectory`（下拉读+写、冲突页签透传读） | TBC:238-240, 437-452；CRF:1604, 1611, 2302 | 部分（WPF 只读） |
| R11.2 | `Get/SetCsv/ExcelHeaderRowIndexByDirectory` | TBC:234-236, 478-480；CRF:1605, 1612 | 部分（只读） |
| R11.3 | `Get/SetCsv/ExcelMappingRowIndexByDirectory` | TBC:262-264, 507-509；CRF:1607, 1614 | 缺失 |
| R11.4 | `Get/SetFileUniqueColumn` + 目录级唯一列回退 | TBC:246-252, 533；CRF:1606, 1613 | 缺失 |
| R11.5 | `Get/SetColumnVisibility(dir, relPath, states)` | TBC:1560, 2733；CRF:2320 | 已有 |
| R11.6 | `Get/SetFileFrozenColumnCount(dir, relPath)` | TBC:270, 1201 | 已有 |
| R11.7 | `Get/SetColumnLinksByDirectory`（列管理确认写、`SetDataTable` 重载） | TBC:2723, 5667 | 部分（写入路径未确认） |
| R11.8 | `Get/SetLinkTemplates` | CsvSettings.cs:604-619 | 缺失 |
| R11.9 | `GetFileRemarksByDirectory` / `SetFileRemark`（树名、状态名、关联标题读；别名对话框写） | TBC:269, 2745, 4795；CRF:1742, 2207 | 部分（只读，写 UI 缺） |
| R11.10 | `CsvReaderLastDirectory` | CsvSettings.cs:864 | 已有 |
| R11.11 | `ShowHiddenFiles` | TBC:2749；CRF:688, 775, 804, 1787 | 已有 |
| R11.12 | `DefaultValue` 哨兵（无 `FrozenDir` 时冻结行兜底） | TBC:441 | 缺失 |
| R11.13 | 每个下拉改后立即 `CsvSettings.Save()` | TBC:454, 482, 511, 535, 2734 | 部分（依赖共享类自动保存，未确认） |

### 2.12 弹窗与提示（触发场景 + 文案）

| # | 场景 | WinForms 证据 | 状态 |
| --- | --- | --- | --- |
| R12.1 | CSV 保存失败 → `FileDataCache.DescribeWriteFailure`：「无法保存 {文件名}／原因：占用｜权限｜路径｜磁盘满／详情：{ex.Message}／位置：{完整路径}」+「请关闭占用该文件的程序后重试，或另存到其他位置…」标题「保存失败」 | TBC:4457-4470, FDC:DescribeWriteFailure | 缺失 |
| R12.2 | Excel 保存失败 → 同上 +「备份文件已保留在：{bak}」（仅备份仍存在时） | TBC:4521-4532 | 缺失 |
| R12.3 | 点锁解锁 Excel → 三按钮「Excel文件如果包含公式、宏定义等…确认要解锁编辑吗？」标题「解锁编辑确认」 | TBC:5055-5057 | 缺失 |
| R12.4 | 删除行确认「确认删除第 N 行？此操作不可撤销。」 | TBC:6238-6240 | 缺失 |
| R12.5 | 排序态插/复制行先取消排序确认 | TBC:6075-6077, 6156-6158 | 缺失 |
| R12.6 | 嵌入模式插/复制/删 →「当前状态不支持{插入行\|复制行\|删除行}」 | TBC:6068, 6146, 6215 | 缺失 |
| R12.7 | 删正在编辑的行 →「请先完成或取消当前行的编辑再删除。」 | TBC:6225-6226 | 缺失 |
| R12.8 | 删冻结行 →「冻结行不允许删除。请先调整冻结行设置。」 | TBC:6233-6234 | 缺失 |
| R12.9 | 唯一列重复警告弹窗 + 状态栏可点提示 | TBC:2510-2609 | 缺失 |
| R12.10 | 「重复值详情」独立窗 | DuplicateDetailForm.cs:57 | 缺失 |
| R12.11 | 关页签仍有脏数据 →「关闭后修改将丢失，是否继续？」 | TBC:6338-6340；CRF:2561-2590 | 缺失 |
| R12.12 | 查看/编辑关联表目标不存在 →「关联文件不存在: {file}」 | TBC:4792, 4835 | 缺失 |
| R12.13 | 文件加载/解析失败告警（多分支） | TBC:1424-1546 | 缺失 |
| R12.14 | 跳行号被过滤隐藏 / 越界 两条文案 | TBC:2660-2683 | 部分 |
| R12.15 | 列管理三个前置提示（未设目录 / 未选关联列 / 未选引用列） | ColumnManagerDialog.cs:296, 312, 354, 359 | 缺失 |
| R12.16 | 模板对话框系列：请输入模板名称 / 模板已保存 / 模板配置已更新 / 删除确认（带引用清单 + ⚠） | LinkTemplateDialog.cs:302, 317, 323-337, 416 | 缺失 |
| R12.17 | 关联设置未保存三按钮 ×2 | ColumnLinkSetupDialog.cs:662-671, 702-706 | 缺失 |
| R12.18 | 关联设置：请先选择一段 / 请先选择目标文件 / 目标文件不存在 | ColumnLinkSetupDialog.cs:461-559 | 缺失 |
| R12.19 | 跳转行号非数字/越界「请输入 1–N 之间的行号」 | LineNumberJumpDialog.cs:86 | 已有（措辞略异） |
| R12.20 | Toast「当前目录不受 SVN 或 Git 管控」 | CRF:1500 | 缺失 |
| R12.21 | VCS 拉取/更新、冲突操作结果的 Toast 系列 | CRF:1496-1580 | 缺失 |
| R12.22 | 大表加载/重算进度覆盖层 | TBC:2038-2098, 3647-3833 | 缺失 |
| R12.23 | 跨文件搜索进度文本 `{total} / {processing} / {completed} / {pct:F1}%` | CRF:2773-2942 | 缺失 |
| R12.24 | 「使用说明」帮助窗全文 | CRF:1367-1491 | 缺失 |
| R12.25 | 剪贴板反馈（重复详情复制、树/页签复制文件名与路径、「已复制到剪贴板」） | DuplicateDetailForm.cs:218-234；CRF:2691-2732 | 部分 |
| R12.26 | 基础设施 `Toast` / `Alert` 已具备 | wxd.files.wpf/Shell/Toast.cs, Shell/Alert.cs | 已有 |

### 2.13 缺口最大的三块

1. **编辑与保存（26 条全缺）**——WPF 现在是纯只读浏览器，双击语义还与 WinForms 冲突（WPF=复制整行，WinForms=进行编辑）。牵出防抖落盘、Excel 备份回滚、脏视觉、锁切换、关闭前 flush 全套。
2. **列关联配置链（23 条里 15 缺）**——`ColumnManagerDialog` → `ColumnLinkSetupDialog` → `LinkTemplateDialog` → `TargetColumnSelectDialog`/`LinkTableSelectorDialog` 整条链一个没有，只有只读染色与 hover tips。
3. **顶部工具区（20 条里 16 缺）**——冻结行/表头行/映射行/唯一列四个下拉 + 列管理 + 重新加载 + 历史按钮 + `?` 语法帮助，WinForms 的核心可配置面；WPF 只能被动读配置。

## 3. 主壳与文件操作（Form1 + FileBrowserPanel + 搜索/重命名/传输/笔记/命令/更新）

> 证据缩写：`F1` = [Form1.cs](file:///D:/work/wxd.files.winforms/wxd.files.winforms/Form1.cs)、`FB` = [FileBrowserPanel.cs](file:///D:/work/wxd.files.winforms/wxd.files.winforms/FileBrowserPanel.cs)、`TBP` = TabbedFileBrowserPanel.cs；`MW` = [MainWindow.xaml.cs](file:///D:/work/wxd.files.winforms/wxd.files.wpf/MainWindow.xaml.cs)、`FP` = [FilePane.xaml.cs](file:///D:/work/wxd.files.winforms/wxd.files.wpf/Controls/FilePane.xaml.cs)。
> 已共用、可直接调用的逻辑层：`AtomicFileWriter`、`FileOperationQueue`、`FileTransferEngine`、`BatchRenameEngine`、`FileSearchService`、`NoteStore`/`NoteItem`、`AppStateStore`、`CsvSettings`、`VcsStatusCache`、`VersionControlHelper`、`NaturalStringComparer`、`ContentFilterMatcher`、`ProcessIntegrity`、`SingleInstanceGuard`、`FileOperationGuard`。缺口只在 UI 层。
> 被 Exclude 且强依赖 Win32 消息泵、需在 WPF 重建的：`WindowsShellContextMenu`、`SimpleShellContextMenu`、`ConflictDialog`、`NewItemDialog`、`SettingsForm`、`UpdateHelper`/`UpdateForm`/`UpdateNotifyForm`/`ChangelogForm`/`HelpForm`。
> 小计 **256 条：已有 53 · 部分 36 · 缺失 133 · WinForms 本身没有 34**。

### 3.1 主窗体结构

| # | 功能 | WinForms 证据 | 状态 |
| --- | --- | --- | --- |
| M1.1 | 标题带版本号 | F1:63-70 | 已有 MW:33 |
| M1.2 | 低权限（SVN 右键不可用）后缀提示 | F1:71-75 | 已有 MW:34-38 |
| M1.3 | 顶栏标题「多窗格文件管理」 | F1:336 | 已有 |
| M1.4 | 顶栏分段控件「窗格/布局/主题」+ 段点击定位弹出菜单（`SegmentRect` 精确命中） | F1:28, 346-352, 770-778 | 部分（3 个 ghost 按钮；首段文案写成「查看」） |
| M1.5 | 「阅读器」按钮（先选目录） | F1:361, 540-567 | 已有 |
| M1.6 | 「日志分析」按钮（先选目录） | F1:373, 570-588 | 缺失（MW:182 只弹「待接入」） |
| M1.7 | 「文本比对」按钮（单例窗体） | F1:385, 591-604 | 缺失 |
| M1.8 | 「工具箱」按钮（单例窗体） | F1:397, 605-618 | 缺失 |
| M1.9 | 「笔记」按钮（单例窗体） | F1:409, 619-638 | 缺失 |
| M1.10 | 右区「关于」→ 更新/关于窗 | F1:437, 754-758 | 部分（只有静态文本，无版本检查） |
| M1.11 | 右区「设置」→ SettingsForm（含托盘开关联动） | F1:446, 760-765 | 缺失 |
| M1.12 | 右区「命令管理」 | F1:455 | 缺失（XAML 有按钮但未绑 Click） |
| M1.13 | 右区「保存状态」 | F1:464, 862-935 | 已有 |
| M1.14 | 主操作按钮统一宽度（按最长文案） | F1:498 | 缺失 |
| M1.15 | 窗格数菜单「1 个窗格」…「10 个窗格」直达 | F1:808-825 | 部分（只有增加/减少） |
| M1.16 | 窗格菜单内「显示隐藏文件」 | F1:826-830 | 已有（文案「显示隐藏文件夹」） |
| M1.17 | 布局菜单：横向 / 纵向 / 纵横交错流式 | F1:832-845 | 已有 |
| M1.18 | 主题菜单「深色」「浅色」两项 | F1:836-837 | 部分（只有一项切换） |
| M1.19 | 主题菜单内「界面设置…」（背景图/字体入口） | F1:839 | 缺失 |
| M1.20 | 8 套皮肤菜单（天蓝提质/密集工具/北欧蓝灰/暖沙护眼/复古暖棕/德古拉紫/薄荷绿/淑女粉） | F1:841-859 | 部分（名称带英文后缀，与原文案不一致） |
| M1.21 | 字号 +/−（8–12 钳制） | CsvSettings.cs:84-101 | 已有 |
| M1.22 | 横向等分布局 | F1:1149-1180 | 已有 |
| M1.23 | 纵向等分布局 | F1:1181-1210 | 已有 |
| M1.24 | 流式布局 3/5/7 特例（左侧流式 + 右侧 1/3 宽全高窗格） | F1:1212-1245 | 缺失 |
| M1.25 | 流式布局固定网格表 2→2x1, 4→2x2, 6→3x2, 8→4x2, 9→3x3, 10→5x2 | F1:1246-1269 | 部分（WPF 用 `Ceiling(Sqrt(n))` 近似，8/9/10 结果不同） |
| M1.26 | 窗格间距 gap=4 | F1:1240 | 缺失 |
| M1.27 | 容器化面板（GlassPanel 承载 + 主题重绘） | F1:528-540, 1015 | 部分 |
| M1.28 | 壁纸/背景图层（AppBackground 切片绘制） | F1:88-92 | 缺失 |
| M1.29 | 主题切换即时重绘全窗 | F1:88-98, 862-935 | 已有 |
| M1.30 | 每窗格页签栏（活动页 2px 强调下划线、圆角卡片、聚焦环） | TBP:132-166, 379-478 | 部分 |
| M1.31 | 页签上限 10 + tooltip「已达到页签上限（10个）」 | TBP:20, 640-647 | 缺失 |
| M1.32 | 页签宽度自适应 80–200，拥挤时窄化到 44 | TBP:22-27, 668-669 | 缺失 |
| M1.33 | 页签 tooltip「关闭页签」/「新增页签」；仅 >1 页时显示 × | TBP:256-286, 536-647 | 部分 |
| M1.34 | 启动加载窗（420×200 无边框 TopMost，进度条 + 3 点动画 + 弧形 spinner，16ms） | F1:116-156, 1536-1710 | 缺失 |
| M1.35 | 静默隐藏启动窗（TOPMOST→NOTOPMOST + DoEvents） | F1:159-206 | 缺失 |
| M1.36 | 窗格延迟异步初始化 +「正在加载窗格 i/n…」 | F1:209-273 | 缺失（FP Restore 在 UI 线程同步枚举） |
| M1.37 | 轻量建窗（Visible=false + RestoreTabs `skipAutoNavigate`）首帧提速 | F1:1080-1124 | 缺失 |
| M1.38 | 主窗 1300×750 / 最小 600×450 / 起始最大化 / 居中 | F1:275-290 | 部分 |
| M1.39 | 文件操作失败统一 Toast（截断 300 字，6000ms） | F1:1283-1303 | 缺失（未订阅 `FileOperationQueue.Shared.JobFailed`） |
| M1.40 | 关窗即托盘（×/Alt+F4 取消并隐藏） | F1:1305-1323 | 缺失 |

### 3.2 文件浏览面板

| # | 功能 | WinForms 证据 | 状态 |
| --- | --- | --- | --- |
| M2.1 | 列定义只有 3 列：名称 220 / 修改日期 130 / 大小 70(右) | FB:919-921 | 已有（宽度 420/150/90 不同） |
| M2.2 | 5 种视图模式（详细信息/列表/小图标/大图标/平铺，Tile 180×56） | FB:22-29, 971-1067, 2211-2304 | 缺失（只有 Details） |
| M2.3 | 排序字段 名称/大小/修改日期 + 方向 | FB:33-45, 2541-2704 | 部分（本地枚举三态） |
| M2.4 | 目录恒排在文件前并按自然名排序 | FB:2560-2600 | 部分（Sort 未接自然序比较器） |
| M2.5 | 列头点击切排序 +「 ▲/▼」箭头 | FB:2650-2704 | 部分（头写死「名称 ▲」） |
| M2.6 | 自然排序比较器（数字感知） | FB:376-420 | 缺失调用（`NaturalStringComparer` 已链接但 FP:Sort 未用） |
| M2.7 | Shell 真实图标（16/48px ImageList，`SHGetFileInfo`） | FB:1298-1326, 2438-2475 | 缺失（`ExtensionGlyph` 目前恒返回 ""） |
| M2.8 | 图片缩略图（`IShellItemImageFactory`，12 种扩展名） | FB:2480-2532 | 缺失 |
| M2.9 | 隐藏文件开关作用于枚举 | FB:1834-1918 | 已有 |
| M2.10 | 关键词过滤语义：`\|\|`=或、`&&`=与、`*`=前/后锚定、忽略大小写 | FB:2311-2353 | 部分（ToolTip 文案写成 `&` 而非 `&&`） |
| M2.11 | 过滤 300ms 防抖、状态 3000ms 防抖保存、Esc 清空 | FB:1157-1296 | 缺失（每次 TextChanged 全量重载） |
| M2.12 | 「正在加载...」提示 + CancellationToken 取消上一次枚举 | FB:1834-1918 | 缺失 |
| M2.13 | 多选（MultiSelect / FullRowSelect / ShowItemToolTips） | FB:809-918 | 部分 |
| M2.14 | 右键路由：列头→目录菜单 / 项上→按选择 / 空白→清空选择+目录菜单 | FB:2752-2794 | 缺失（OnMore 只 Toast 待接入） |
| M2.15 | 「更多动作」菜单顺序：打开目录 → 新建 → 粘贴 → ─ → 搜索 → 批量重命名 → 传输中心 → ─ → 视图 → ─ → 工具 | FB:971-1067 | 缺失 |
| M2.16 | 「新建」子菜单顺序与快捷键：文件夹(Ctrl+Shift+N)/文本文档/Excel 工作表/Word 文档/CSV 表格/JSON 文件/Markdown 文档/─/其他文件…(Ctrl+Alt+N) | FB:990-1030 | 缺失 |
| M2.17 | 「视图」子菜单（5 模式）/「排序方式」子菜单（3 字段 ─ 递增/递减） | FB:1030-1055 | 缺失 |
| M2.18 | 「工具」子菜单：SVN 更新/SVN 清理 ─ Git 更新/Git 清理 ─ 日志分析 | FB:1055-1067 | 缺失 |
| M2.19 | 多选项右键顺序：复制 / 剪切 / 粘贴（仅剪贴板有文件时可用）/ ─ / 删除 / ─ / 复制路径 / 新建文件夹 | FB:2894-2926 | 缺失 |
| M2.20 | 单项回退菜单：打开 /（目录）在资源管理器中打开 / ─ / 属性 / 复制路径 | FB:3378-3415 | 缺失 |
| M2.21 | 双击：目录进入；文件 `OpenWithShell("open")` | FB:2707-2717 | 部分（非表格文件「待接入」） |
| M2.22 | 进入/上级/后退/前进 + 历史栈 + 按钮态刷新 | FB:1382-1511 | 已有 |
| M2.23 | 复制/剪切写剪贴板（`SetFileDropList` + `Preferred DropEffect`） | FB:2929-2970 | 缺失 |
| M2.24 | 粘贴（解析 DropEffect 判定复制/移动；剪切后清空剪贴板） | FB:2971-2994 | 缺失 |
| M2.25 | 删除到回收站（`SHFileOperation` + ALLOWUNDO\|SIMPLEPROGRESS\|WANTNUKEWARNING，逐文件兜底） | FB:3310-3375 | 缺失 |
| M2.26 | 删除确认文案（单项/多项两种），标题「确认删除」 | FB:3310-3340 | 缺失 |
| M2.27 | 内联重命名（TextBox 覆盖层，F2） | FB:3688-3759 | 缺失 |
| M2.28 | 新建文件（默认名 / 类型化 `NewItemService.TryCreateTypedFile`） | FB:3227-3297 | 缺失 |
| M2.29 | 新建文件夹（「新建文件夹」→「新建文件夹 (2)」）后自动进入重命名 | FB:3280-3297 | 缺失 |
| M2.30 | 打开方式（Shell「open」动词；**WinForms 无「打开方式」选择对话框**） | FB:3421-3467 | 部分 |
| M2.31 | 在资源管理器中打开当前目录 | FB:1957-1970 | 缺失 |
| M2.32 | 定位/选中指定文件（120ms×40 轮询 Select+EnsureVisible+Focus） | FB:3155-3193 | 缺失 |
| M2.33 | 复制路径到剪贴板 | FB:2894-2926, 3378-3415 | 缺失 |
| M2.34 | 递归粘贴防护（不能粘贴到自身/子目录，含提示文案） | FB:3127-3224 | 缺失 |
| M2.35 | 冲突处理弹窗（覆盖/跳过/重命名/取消 +「对全部同类冲突应用此选择」） | ConflictDialog.cs:24, 42, 84-106 | 缺失 |
| M2.36 | 批量操作入队（复制/移动/删除 → 传输中心） | FB:3127-3224 | 缺失 |
| M2.37 | VCS 状态前缀 + 颜色叠加 | FB:2133-2193, 2356-2436 | 遵循（FP:PrepVcs 就地刷，口径见规则清单 D.10） |
| M2.38 | VCS 菜单可用性判定 + 更新/清理流程与 Toast 文案 | FB:2002-2129 | 缺失 |
| M2.39 | 目录变更后使 VCS 缓存失效、写最近路径、重绘面包屑、刷新状态 | FB:1382-1475 | 遵循（FP:Navigate 内 Invalidate+AddRecentPath+RefreshCrumbs） |
| M2.40 | 大小格式化 B/F1 KB/F1 MB/F2 GB | FB:2438-2475 | 部分 |
| M2.41 | 日期格式 `yyyy-MM-dd HH:mm` | FB:2356-2436 | 部分 |
| M2.42 | Tooltip = 完整路径（图片除外，图片走悬停大图预览） | FB:2356-2436, 3846-4157 | 缺失 |
| M2.43 | 列头自适应宽度（autofit） | FB:2211-2304 | 缺失 |
| M2.44 | 快捷键 Ctrl+C/X/V、Alt+←/→、Back、F5、F2、Delete、Ctrl+A、Ctrl+Shift+N、Ctrl+Alt+N、Ctrl+F | FB:3515-3600 | 缺失 |
| M2.45 | 文本编辑态抑制快捷键（`IsTextEditing`） | FB:3600-3633 | 缺失 |
| M2.46 | 页签级状态快照与恢复（目录/视图/排序/过滤/选中） | FB:451-502, 3763-3843 | 部分（只存目录与页签数） |
| M2.47 | 状态落盘去抖 + 事件退订防泄漏 | FB:3763-3843 | 缺失 |

（WinForms 文件面板**没有**目录树视图，也没有「备注」「类型」列——别照想象补。）

### 3.3 外壳集成

| # | 功能 | WinForms 证据 | 状态 |
| --- | --- | --- | --- |
| M3.1 | 原生 Shell 右键菜单全链路（DesktopFolder→ParseDisplayName→BindToObject→GetUIObjectOf→QueryContextMenu→TrackPopupMenuEx→InvokeCommand） | WindowsShellContextMenu.cs 全文 654 行 | 缺失 |
| M3.2 | `IContextMenu2/3` 消息转发（INITMENUPOPUP/DRAWITEM/MEASUREITEM/MENUCHAR） | 同上（`MenuHostWindow:NativeWindow`） | 缺失（WPF 需 HwndSource 子类化） |
| M3.3 | MTA/APT COM 初始化与释放 | 同上 | 缺失 |
| M3.4 | 回退简易菜单（`SHExecuteEX` "properties" 测试实现） | SimpleShellContextMenu.cs 全文 79 行 | 缺失 |
| M3.5 | 拖出：`ItemDrag` → `DoDragDrop(Copy\|Move)` | FB:3633-3660 | 缺失 |
| M3.6 | 拖入：DragEnter/DragOver/DragDrop，Shift=移动否则复制 | FB:3660-3685 | 缺失 |
| M3.7 | 拖到目录项上 → 以该目录为目标 | FB:3670-3685 | 缺失 |
| M3.8 | 回收站删除 + 用户取消码 1223 静默处理 | FB:2997-3123, 3310-3375 | 缺失 |
| M3.9 | 剪贴板 DropEffect 语义（4 字节流 Copy/Move，剪切后清板） | FB:2929-2994 | 缺失 |
| M3.10 | 低权限检测并降级提示 | F1:71-75 | 已有 |
| M3.11 | 驱动器列表进地址下拉 | FB:1330-1352 | 缺失 |
| M3.12 | 最近路径历史（上限 15）进下拉 | FB:1330-1352 | 缺失 |
| M3.13 | 图标资源（app.ico + icons\*.ico 内嵌） | WindowIcons.cs / csproj:39-40 | 已有 |
| M3.14 | 悬浮图片预览（`ImagePreviewToolTip`） | FB:3846-4157 | 缺失 |
| M3.15 | 文件操作引擎（复制/移动/删除 + 度量 + 进度回调 + 暂停令牌） | FileTransferEngine.cs:11-64, 141, 200-540 | 已有（缺 UI 调用） |
| M3.16 | 操作日志落盘 `OperationLog.Write` | FileOperationQueue.cs:71, 156, 186, 229, 257 | 已有 |

### 3.4 文件搜索（FileSearchForm 452 行）

| # | 功能 | WinForms 证据 | 状态 |
| --- | --- | --- | --- |
| M4.1 | 条件区：目录（+「浏览…」）、名称关键字、名称正则、内容关键字、内容正则 | FileSearchForm.cs:60-110 | 缺失 |
| M4.2 | 选项：包含子目录（默认勾选）、包含隐藏文件 | 同上 | 缺失 |
| M4.3 | 选项：大小下限/上限（字节，带复选启用） | 同上 | 缺失 |
| M4.4 | 选项：修改时间起/止（复选启用） | 同上 | 缺失 |
| M4.5 | 多根目录（`;` 分隔） | 同上 | 缺失 |
| M4.6 | 结果列：名称220 / 位置320 / 大小90右 / 修改时间140 / 行52右 / 预览320 | FileSearchForm.cs:150-265 | 缺失 |
| M4.7 | 按钮：搜索 / 取消 / 关闭 + 状态文案 | FileSearchForm.cs:270-380 | 缺失 |
| M4.8 | 双击结果 → 跳转并选中目标文件 | FileSearchForm.cs:400-452 | 缺失 |
| M4.9 | 结果上限 `MaxResults=5000` | FileSearchService.cs:36, 309 | 已有（逻辑层） |

搜索**没有**编码过滤、**没有**导出结果；`SearchHistoryStore` 只服务大文件阅读器，文件搜索窗不接历史。

### 3.5 批量重命名（BatchRenameForm 392 行）

| # | 功能 | WinForms 证据 | 状态 |
| --- | --- | --- | --- |
| M5.1 | 规则：查找/替换、正则模式、区分大小写、命名模板 | BatchRenameForm.cs:60-120 | 缺失 |
| M5.2 | 规则：大小写策略（保持原样/全大写/全小写/首字母大写） | 同上 | 缺失 |
| M5.3 | 规则：序号（起始值/步长/位数） | 同上 | 缺失 |
| M5.4 | 规则：扩展名是否参与查找替换 | 同上 | 缺失 |
| M5.5 | 预览列：原名称 / 新名称 / 状态 / 说明 | BatchRenameForm.cs:180-230 | 缺失 |
| M5.6 | 状态取值：待改 / 未变化 / 冲突 / 重名 / 无效 + 冲突阻断执行 | 同上 | 缺失 |
| M5.7 | 汇总文案「共 N 项，待改 M 项，冲突 C，重名 D，无效 E」 | BatchRenameForm.cs:230-260 | 缺失 |
| M5.8 | 三按钮：执行 / **撤销上次**（`RenameJournalEntry` 日志）/ 关闭 | BatchRenameForm.cs:260-392 | 缺失 |
| M5.9 | 入口：仅对选中文件；文件夹提示「请先选择要重命名的文件（暂不支持文件夹）」 | FB:3125-3155, 3560-3575 | 缺失 |
| M5.10 | 引擎 `BuildPlan/Apply/Undo` | BatchRenameEngine.cs | 已有逻辑层，缺 UI |

### 3.6 传输中心（TransferCenterForm 246 行）

| # | 功能 | WinForms 证据 | 状态 |
| --- | --- | --- | --- |
| M6.1 | 单例入口 `ShowCenter(owner)` | TransferCenterForm.cs:20-60 | 缺失 |
| M6.2 | 列：状态70 / 类型55 / 来源300 / 目标170 / 进度150 / 信息220 | TransferCenterForm.cs:60-120 | 缺失 |
| M6.3 | 进度显示「P% (字节数 或 N 项)」 | TransferCenterForm.cs:150-200 | 缺失 |
| M6.4 | 400ms 轮询刷新 + `JobChanged` 事件双驱动 | TransferCenterForm.cs:200-246 | 缺失 |
| M6.5 | 暂停 / 继续（同一按钮切换） | TransferCenterForm.cs:130-160 | 缺失（逻辑层已有） |
| M6.6 | 取消（含 Pending 直接判 Cancelled）、清除已完成、关闭 | FileOperationQueue.cs:103-124 | 缺失（逻辑层已有） |
| M6.7 | 失败原因展示 `OperationErrorPresenter.Build` 截断 300 字 | F1:1283-1303 | 缺失 |
| M6.8 | 任务类型 复制/移动/删除、并发上限（Shared=1）、`WhenIdleAsync`、`JobFailed` | FileOperationQueue.cs:16, 25-31, 129-143, 225-263 | 已有逻辑层 |

传输中心**没有**重试按钮，也**没有**独立日志面板（只有 `OperationLog.Write` 落盘）。

### 3.7 笔记（NoteForm 648 + NoteListItemControl 145）

| # | 功能 | WinForms 证据 | 状态 |
| --- | --- | --- | --- |
| M7.1 | 存储：程序目录 `\notes.json`（JSON 列表 + 原子写）、后台写盘、最新在前 | NoteStore.cs:19-20, 60-117 | 已有逻辑层 |
| M7.2 | 模型：Id(Guid N) / 标题 / **RTF 内容（图片内嵌）** / PlainText（搜索用）/ 创建时间 / 更新时间 | NoteItem.cs:1-24 | 已有逻辑层 |
| M7.3 | 左列表项渲染：高 44，标题（Theme.Head，空→「(无标题)」）+ 时间 `yyyy-MM-dd HH:mm:ss`（Theme.Caption），hover/selected 三态底 | NoteListItemControl.cs:1-145 | 缺失 |
| M7.4 | 新建 / 删除按钮 + 删除确认「确定删除笔记「X」吗？此操作不可恢复。」 | NoteForm.cs:80-160, 300-360 | 缺失 |
| M7.5 | 搜索框（占位「搜索标题或内容...」，对 Title/PlainText 忽略大小写包含） | NoteForm.cs:160-240 | 缺失 |
| M7.6 | 右侧圆角卡片 + 标题输入（占位「输入标题...」） | NoteForm.cs:240-320 | 缺失 |
| M7.7 | RTF 富文本编辑（支持内嵌图片）—— WPF 需 RichTextBox/FlowDocument 方案 | NoteForm.cs:320-420 | 缺失 |
| M7.8 | 1500ms 自动保存防抖 + Ctrl+S 立即落盘 | NoteForm.cs:430-520 | 缺失 |
| M7.9 | 状态栏「共 N / M 条笔记」+「编辑中...」/「已自动保存 ✓」/「已保存 ✓」 | NoteForm.cs:520-600 | 缺失 |
| M7.10 | 壁纸底（继承 `WallpaperForm`） | NoteForm.cs:20-30 | 缺失 |

笔记**没有**置顶、**没有**标签，与文件「备注」也不关联（两套独立键）。

### 3.8 自定义命令管理（CustomCommandManagerForm 505）

| # | 功能 | WinForms 证据 | 状态 |
| --- | --- | --- | --- |
| M8.1 | 六个字段：Name / Command / WorkDir（空=默认）/ ShowWindow（false=静默）/ ButtonColor（默认 `#7B1FA2`）/ GroupName（空=独立按钮） | CustomCommandItem.cs:8-30 | 已有逻辑层 |
| M8.2 | 表格列与编辑方式：命令名 / 执行的命令（只读→弹窗编辑）/ 工作目录（只读→双击弹目录选择）/ 显示窗口（复选）/ 分组（下拉，「(独立按钮)」）/ 按钮颜色（色块→ColorDialog） | CustomCommandManagerForm.cs:60-260 | 缺失 |
| M8.3 | 按钮：新增 / 复制 / 删除 / 上移 / 下移 / 确定 / 取消 | CustomCommandManagerForm.cs:260-400 | 缺失 |
| M8.4 | 行高自动、编辑态 Ctrl+C 复制文本 | CustomCommandManagerForm.cs:400-505 | 缺失 |
| M8.5 | 持久化 `Get/SetCustomCommands`（键 `CustomCommands`） | CsvSettings.cs:894-916 | 已有逻辑层 |
| M8.6 | 执行模式：多行合并为 `cmd.exe /d /s /c "行1 & 行2"`，`CreateNoWindow=!ShowWindow`，WorkingDirectory=WorkDir | F1:1479-1516 | 缺失 |
| M8.7 | 顶栏动态生成按钮（独立按钮带自定义底色、分组按钮「group ▾」下拉、tooltip「命令: …」「目录: …」） | F1:1346-1531 | 缺失 |

命令**没有**导入/导出，也**没有** `{path}` 类占位符替换。

### 3.9 更新与变更日志（18 条全缺）

| # | 功能 | WinForms 证据 | 状态 |
| --- | --- | --- | --- |
| M9.1 | 双发布源：Gitee 主 → GitHub 备 | UpdateHelper.cs:57-73 | 缺失 |
| M9.2 | 键：`UpdateLastCheckTime` / `UpdateSkippedVersions` / `UpdateCurrentVersion` | UpdateHelper.cs:76-78 | 缺失 |
| M9.3 | 手动检查 `CheckManualAsync` | UpdateHelper.cs:80-124 | 缺失 |
| M9.4 | 静默检查（每自然日最多一次）+ 启动 3000ms Timer 触发 | UpdateHelper.cs:125-157, F1:265-290 | 缺失 |
| M9.5 | 下载：同卷临时文件、MD5 强校验不可跳过、进度回调 | UpdateHelper.cs:170-241 | 缺失 |
| M9.6 | MD5 从 Release 正文正则提取 + `.exe` 资产挑选 | UpdateHelper.cs:241-268 | 缺失 |
| M9.7 | 安装：批处理自替换（备份 `.bak`、30 次重试删除、move、失败回滚、重启、自删脚本）+ `Environment.Exit(0)` | UpdateHelper.cs:269-326 | 缺失 |
| M9.8 | 更新提示窗：「当前版本：vX / 最新版本：vY」，600×520 或 600×200 | UpdateNotifyForm.cs:32-131 | 缺失 |
| M9.9 | 三态选择：1=立即更新 / 2=跳过版本 / 3=取消；跳过后不再提示该版本 | UpdateNotifyForm.cs:13-14, 110-117 | 缺失 |
| M9.10 | Release Notes 只读富文本区；无则「暂无更新记录」 | UpdateNotifyForm.cs:70-95 | 缺失 |
| M9.11 | 下载进度条 + 百分比文本（线程池回调 BeginInvoke 防跳变） | UpdateNotifyForm.cs:98-107, 211-243 | 缺失 |
| M9.12 | 失败提示 `更新失败：{msg}`（Error）+ 按钮降级为「关闭」 | UpdateNotifyForm.cs:247-261 | 缺失 |
| M9.13 | 关于/更新窗：按钮「检查更新」「更新记录」「强制重装」「关闭」+ 上次检查时间 + marquee 进度 + 「网络错误」 | UpdateForm.cs:198-209, 300-346 | 缺失 |
| M9.14 | 强制重装二次确认 | UpdateForm.cs:348-367 | 缺失 |
| M9.15 | 更新记录窗（最近 5 条 Release 累积，异步；失败「获取更新记录失败，请检查网络连接后重试。」） | ChangelogForm.cs:9-42 | 缺失 |
| M9.16 | 通用帮助窗（700×560、只读富文本、皮肤跟随、单「关闭」按钮） | HelpForm.cs:9-128 | 缺失 |
| M9.17 | 内嵌功能帮助全文 | UpdateForm.cs:28-129 | 缺失 |
| M9.18 | 进度条 Marquee 样式（`ThemeControls` 里唯一一处） | ThemeControls.cs | 缺失（WPF 无对应控件） |

### 3.10 启动与生命周期

| # | 功能 | WinForms 证据 | 状态 |
| --- | --- | --- | --- |
| M10.1 | 三类全局异常兜底（UI / 非 UI / Task 未观察） | Program.cs:27-71 | 已有 |
| M10.2 | 崩溃日志 `.wxd-work/logs/crash_*.log`，不可写退回 `%Temp%`，含版本与 GDI 计数 | Program.cs:99-128 | 部分（缺 GDI 计数；版本串写死「wpf v1.0.0」） |
| M10.3 | 递归保护 `_handlingFatal` | Program.cs:11, 34-49 | 已有 |
| M10.4 | 非 UI 线程异常不建对话框（避免覆盖原始堆栈） | Program.cs:58-63 | 已有 |
| M10.5 | 单实例：`.wxd-work/app.lock` 独占句柄，仅共享冲突(32/33)判定为已有实例 | SingleInstanceGuard.cs:167-197 | 已有 |
| M10.6 | 第二实例静默唤起已有实例（按目录哈希 Event + `AllowSetForegroundWindow`） | SingleInstanceGuard.cs:199-283 | 部分（提示标题为「wxd-gaming」，且**未调 `StartListener`，唤起后无接收方**） |
| M10.7 | 监听线程 `StartListener`（UI 就绪后启动，异常不崩线程） | SingleInstanceGuard.cs:220-254, F1:711-716 | 缺失 |
| M10.8 | 启动前按存档皮肤 + 明暗激活 Theme（含原生深色） | Program.cs:93-94 | 缺失（App 只 `Theme.Initialize()`，未恢复 `ThemeSkin/ThemeMode`） |
| M10.9 | 托盘图标（受 `TrayIconEnabled` 控制） | F1:642-692 | 缺失 |
| M10.10 | 托盘菜单：显示主界面 / ─ / 阅读器 / 日志分析 / 文本比对 / 工具箱 / 笔记 / ─ / 退出 | F1:660-685 | 缺失 |
| M10.11 | 托盘 tooltip「多窗格文件管理」+ 双击恢复主窗 | F1:686-692, 717-732 | 缺失 |
| M10.12 | 收起气泡「程序仍在运行 / 已收起到托盘：双击图标恢复窗口，右键菜单可退出。」 | F1:733-744 | 缺失 |
| M10.13 | 首次显示后才建窗格（`VisibleChanged += OnFirstVisible`） | F1:99-101 | 缺失 |
| M10.14 | 关窗转托盘（仅启用时），退出前保存状态 | F1:1305-1323 | 缺失 |
| M10.15 | 退出保存链：每窗格 `ForceSaveState` → `AppStateStore.Save()` → `FlushSettings()` + `FlushRecentPaths()` | F1:862-935 | 部分（MW 无 Flush 调用） |
| M10.16 | 右下角 Toast（叠加、2 秒淡出、不抢焦点、最多 6 个） | ToastForm.cs, F1:1283-1303 | 已有 |

### 3.11 设置键读写

存储介质：全局 `{exe}\.wxd-work\settings.json`（内存字典 + 300ms 防抖后台合并写）、最近路径 `recent-paths.json`（上限 15）、目录级 `{被浏览目录}\.wxd-work\config.json`（隐藏属性，最多 50 个目录）、页签状态存 settings 的 `TabStates`/`PaneMeta`（10 窗格 × 10 页签）、笔记 `{exe}\notes.json`、崩溃日志 `.wxd-work/logs/`。

| # | 键 | 证据 | 状态 |
| --- | --- | --- | --- |
| M11.1 | `ThemeMode`(0/1,默认1) / `ThemeSkin`(0–7,默认0) | CsvSettings.cs:16-35 | 部分（WPF 有自有 Theme，未确认回写同名键） |
| M11.2 | `PaneCount`(1–10,默认7) / `LayoutIndex`(0–2,默认2) / `ShowHiddenFiles` | CsvSettings.cs:42-77 | 已有 |
| M11.3 | `UiFontSize`(8–12) / `UiFontSizePx` / `UiFontFamily` | CsvSettings.cs:84-110 | 部分（字体族无 UI，SettingsForm.cs:391-398 会读） |
| M11.4 | `TrayIconEnabled`（默认 true） | CsvSettings.cs:113-121 | 缺失 |
| M11.5 | `TabStates` / `PaneMeta` | AppStateStore.cs:140-141 | 已有 |
| M11.6 | `RecentPaths` | CsvSettings.cs:922-1010 | 缺失（未调 `AddRecentPath`） |
| M11.7 | `CustomCommands` | CsvSettings.cs:894-916 | 缺失 |
| M11.8 | `CsvReaderLastDirectory` | CsvSettings.cs:858-867 | 已有 |
| M11.9 | `LargeFileViewerLastDirectory` / `TextCompareLastDirectory` | CsvSettings.cs:859-887 | 缺失 |
| M11.10 | `DirFrozenConfigs`（目录级冻结/表头行/唯一列/映射行/列显隐/文件备注/链接模板） | CsvSettings.cs:225-600 | 部分（TablePane 已接一部分） |
| M11.11 | `Update*` 三键 | UpdateHelper.cs:76-78 | 缺失 |
| M11.12 | 原子写保护 `AtomicFileWriter.TryWriteAllText` | CsvSettings.cs:71-72, 152, 180 | 已有 |
| M11.13 | 退出前强制 Flush（防防抖任务被进程带走） | CsvSettings.cs:124-128, 740-790 | 缺失 |

（**没有窗口位置记忆**：启动即 Maximized；**没有命令行参数处理**。）

**§3 底注（VCS 刷新口径）**：文件列表与阅读器树在状态回调时一律就地改条目（前缀 + 画刷），不做 `Clear()`+重加，也不每次新建 `SolidColorBrush`；理由与验收见规则清单 D.10 与 `wxd.files.wpf.TableTests/VcsRefreshTests.cs`。

## 4. 大文件日志阅读器 / 版本比对 / 文本比对 / 冲突解决

缺口就是 csproj 里被 Exclude 的 8 个 UI 类：`LargeFileViewer`(1209)、`LargeFileReaderControl`(3842)、`LineListView`、`LineNumberJumpDialog`、`VersionCompareForm`(1795)、`ConflictResolveControl`(1995)、`ConflictDialog`、`TextCompareForm`。WPF 侧现在只有占位按钮（[MainWindow.xaml.cs:182,185](file:///D:/work/wxd.files.winforms/wxd.files.wpf/MainWindow.xaml.cs#L182) 弹「待接入」Toast）。
**逻辑层已随 csproj 编译进来，不必重写**：`SearchResultSet`（分段升序/无锁快照/封口/二分定位）、`FileCacheStore`（WSCC v2 磁盘缓存、meta 校验、LRU）、`SearchHistoryStore`（50 条去重置顶）、`FileSplitter`（分片命名 + CSV/TSV 表头复制）、`ContentFilterMatcher`、`TextDiffEngine`/`TableDiffEngine`（Myers + 前后缀裁剪 + MaxEditDistance 1000）、`TextFileReader`（编码探测）、`SimpleTableReader`、`YamlKeySorter`、`VersionControlHelper`（svn/git 探测、log、cat/show、update、resolved）、`VcsStatusCache`、`FileDataCache`、`AtomicFileWriter`。

### 4.1 日志阅读器：入口与索引

| # | 功能条目 | WinForms 证据 | 状态 |
| --- | --- | --- | --- |
| 94 | 主窗工具栏「日志分析」→ 先选目录再开窗，记忆 `LargeFileViewerLastDirectory` | [Form1.cs:373-380](file:///D:/work/wxd.files.winforms/wxd.files.winforms/Form1.cs#L373-L380), [:570-588](file:///D:/work/wxd.files.winforms/wxd.files.winforms/Form1.cs#L570-L588) | 缺失 |
| 95 | 文件面板「工具 → 日志分析」（以当前目录打开）+ 托盘菜单入口 | [FileBrowserPanel.cs:1066](file:///D:/work/wxd.files.winforms/wxd.files.winforms/FileBrowserPanel.cs#L1066), [:1987-1998](file:///D:/work/wxd.files.winforms/wxd.files.winforms/FileBrowserPanel.cs#L1987-L1998) | 缺失 |
| 96 | 查看器内换目录 / 刷新 / 帮助说明页 | [LargeFileViewer.cs:550](file:///D:/work/wxd.files.winforms/wxd.files.winforms/LargeFileViewer.cs#L550), [:577](file:///D:/work/wxd.files.winforms/wxd.files.winforms/LargeFileViewer.cs#L577), [:585-665](file:///D:/work/wxd.files.winforms/wxd.files.winforms/LargeFileViewer.cs#L585-L665) | 缺失 |
| 97 | 文件列表扫描：递归 + 扩展名集合（txt/log/csv/json/xml/cs/cpp/h/py/js，≤5 字符扩展名也尝试）+ 隐藏文件跟随开关 | [LargeFileViewer.cs:701-718](file:///D:/work/wxd.files.winforms/wxd.files.winforms/LargeFileViewer.cs#L701-L718), [:737](file:///D:/work/wxd.files.winforms/wxd.files.winforms/LargeFileViewer.cs#L737), [LargeFileReaderControl.cs:539](file:///D:/work/wxd.files.winforms/wxd.files.winforms/LargeFileReaderControl.cs#L539) | 缺失（过滤逻辑可复用） |
| 98 | 打开文件：4MB 块常量、首屏仅 50 行、先 `CheckFileValid` 校验缓存 | [LargeFileReaderControl.cs:82](file:///D:/work/wxd.files.winforms/wxd.files.winforms/LargeFileReaderControl.cs#L82), [:558](file:///D:/work/wxd.files.winforms/wxd.files.winforms/LargeFileReaderControl.cs#L558), [:575-622](file:///D:/work/wxd.files.winforms/wxd.files.winforms/LargeFileReaderControl.cs#L575-L622) | 缺失 |
| 99 | 后台行索引：BLOCK_SIZE 100MB / MAX_BLOCK_COUNT 128 / 最多 4 线程；小文件单线程快路径 | [LargeFileReaderControl.cs:103-105](file:///D:/work/wxd.files.winforms/wxd.files.winforms/LargeFileReaderControl.cs#L103-L105), [:637](file:///D:/work/wxd.files.winforms/wxd.files.winforms/LargeFileReaderControl.cs#L637), [:719](file:///D:/work/wxd.files.winforms/wxd.files.winforms/LargeFileReaderControl.cs#L719) | 缺失（索引在控件内，非独立类，最难 1:1） |
| 100 | 块边界反向找 LF（步长 64KB）防重复 + 块内扫描记录行起始偏移 + 多块合并去重 | [LargeFileReaderControl.cs:107](file:///D:/work/wxd.files.winforms/wxd.files.winforms/LargeFileReaderControl.cs#L107), [:791](file:///D:/work/wxd.files.winforms/wxd.files.winforms/LargeFileReaderControl.cs#L791), [:858](file:///D:/work/wxd.files.winforms/wxd.files.winforms/LargeFileReaderControl.cs#L858), [:928](file:///D:/work/wxd.files.winforms/wxd.files.winforms/LargeFileReaderControl.cs#L928) | 缺失 |
| 101 | 索引增量发布：边建边可跳行/搜索 | [LargeFileReaderControl.cs:963](file:///D:/work/wxd.files.winforms/wxd.files.winforms/LargeFileReaderControl.cs#L963) | 缺失 |
| 102 | 字节级进度：状态栏「已索引字节 / 百分比 / 剩余」定时刷新 | [LargeFileReaderControl.cs:987-1027](file:///D:/work/wxd.files.winforms/wxd.files.winforms/LargeFileReaderControl.cs#L987-L1027) | 缺失 |
| 103 | 超大文件切割提示（>10 亿行触发，每 5 亿行一片） | [LargeFileReaderControl.cs:91-92](file:///D:/work/wxd.files.winforms/wxd.files.winforms/LargeFileReaderControl.cs#L91-L92), [:3691](file:///D:/work/wxd.files.winforms/wxd.files.winforms/LargeFileReaderControl.cs#L3691) | 缺失 |

### 4.2 行视图（LineListView 自绘虚拟列表）

| # | 功能条目 | WinForms 证据 | 状态 |
| --- | --- | --- | --- |
| 104 | OwnerDraw 虚拟滚动，只画可见行，文本走 `GetLineText` 回调 | [LineListView.cs:41](file:///D:/work/wxd.files.winforms/wxd.files.winforms/LineListView.cs#L41), [:215-271](file:///D:/work/wxd.files.winforms/wxd.files.winforms/LineListView.cs#L215-L271) | 缺失 |
| 105 | 行高 = 字体高 + 6（Dense 模式 3） | [LineListView.cs:95](file:///D:/work/wxd.files.winforms/wxd.files.winforms/LineListView.cs#L95), [:101](file:///D:/work/wxd.files.winforms/wxd.files.winforms/LineListView.cs#L101) | 缺失 |
| 106 | 选择模型：单击 / Ctrl 增删 / Shift 连选（HashSet） | [LineListView.cs:352-381](file:///D:/work/wxd.files.winforms/wxd.files.winforms/LineListView.cs#L352-L381) | 缺失 |
| 107 | Ctrl+C 复制所选行（按行号升序） | [LineListView.cs:419-430](file:///D:/work/wxd.files.winforms/wxd.files.winforms/LineListView.cs#L419-L430), [:176-189](file:///D:/work/wxd.files.winforms/wxd.files.winforms/LineListView.cs#L176-L189) | 缺失 |
| 108 | 键盘 Up/Down/PageUp/PageDown/Home/End/左右 | [LineListView.cs:417-490](file:///D:/work/wxd.files.winforms/wxd.files.winforms/LineListView.cs#L417-L490) | 缺失 |
| 109 | 滚轮 3 行/格；Shift+滚轮整页 | [LineListView.cs:391-407](file:///D:/work/wxd.files.winforms/wxd.files.winforms/LineListView.cs#L391-L407) | 缺失 |
| 110 | 自绘横竖滚动条配置 | [LineListView.cs:297-326](file:///D:/work/wxd.files.winforms/wxd.files.winforms/LineListView.cs#L297-L326) | 缺失 |
| 111 | 滚动范围钳制 `MAX_SCROLL_RANGE=10,485,760px`（超大文件按比例降级） | [LineListView.cs:36](file:///D:/work/wxd.files.winforms/wxd.files.winforms/LineListView.cs#L36), [LargeFileReaderControl.cs:88](file:///D:/work/wxd.files.winforms/wxd.files.winforms/LargeFileReaderControl.cs#L88), [:1069](file:///D:/work/wxd.files.winforms/wxd.files.winforms/LargeFileReaderControl.cs#L1069) | 缺失 |
| 112 | 绘制二次截断：单行 >8KB 显示前 8KB +「...更多」 | [LineListView.cs:257-258](file:///D:/work/wxd.files.winforms/wxd.files.winforms/LineListView.cs#L257-L258) | 缺失 |
| 113 | `EnsureVisible` 预留 1 行余量 | [LineListView.cs:192](file:///D:/work/wxd.files.winforms/wxd.files.winforms/LineListView.cs#L192) | 缺失 |
| 114 | 跳行：工具栏内嵌输入框 + 按钮，非法/越界分别给文案 | [LargeFileReaderControl.cs:169-173](file:///D:/work/wxd.files.winforms/wxd.files.winforms/LargeFileReaderControl.cs#L169-L173), [:2466-2471](file:///D:/work/wxd.files.winforms/wxd.files.winforms/LargeFileReaderControl.cs#L2466-L2471) | 缺失 |
| 115 | `LineNumberJumpDialog`（**表格浏览器**用：跳转到行号 / 复制行号 / `@line=` 只看该行） | [LineNumberJumpDialog.cs:1-89](file:///D:/work/wxd.files.winforms/wxd.files.winforms/LineNumberJumpDialog.cs#L1-L89), [TableBrowserControl.cs:5149-5176](file:///D:/work/wxd.files.winforms/wxd.files.winforms/TableBrowserControl.cs#L5149-L5176) | 缺失（勿与 4.2 跳行混淆） |

WinForms 的行视图**没有**行号列/级别着色/关键词高亮/hover/字号缩放，不做。

### 4.3 过滤与搜索

| # | 功能条目 | WinForms 证据 | 状态 |
| --- | --- | --- | --- |
| 116 | 搜索框 + 历史下拉（跨文件全局 50 条） | [LargeFileReaderControl.cs:181](file:///D:/work/wxd.files.winforms/wxd.files.winforms/LargeFileReaderControl.cs#L181) | 缺失（存储已复用） |
| 117 | `Aa` 大小写敏感、`.*` 正则两个开关 | [LargeFileReaderControl.cs:195-196](file:///D:/work/wxd.files.winforms/wxd.files.winforms/LargeFileReaderControl.cs#L195-L196) | 缺失 |
| 118 | 就绪四级流水线：内存结果 → 控制内 LRU(800MB/5 条) → 磁盘缓存 → 后台扫描 | [LargeFileReaderControl.cs:74-75](file:///D:/work/wxd.files.winforms/wxd.files.winforms/LargeFileReaderControl.cs#L74-L75), [:2637](file:///D:/work/wxd.files.winforms/wxd.files.winforms/LargeFileReaderControl.cs#L2637) | 缺失（缓存层已复用） |
| 119 | ≥5 万行并行分块搜索 / 顺序扫描按 65536 行分段发布 | [LargeFileReaderControl.cs:117-119](file:///D:/work/wxd.files.winforms/wxd.files.winforms/LargeFileReaderControl.cs#L117-L119), [:2796](file:///D:/work/wxd.files.winforms/wxd.files.winforms/LargeFileReaderControl.cs#L2796), [:2881](file:///D:/work/wxd.files.winforms/wxd.files.winforms/LargeFileReaderControl.cs#L2881) | 缺失 |
| 120 | 命中计数 + 结果导航 `|< ‹ › >|`（分段首/上/下/尾），邻近 1000 行自动落点 | [LargeFileReaderControl.cs:3048-3172](file:///D:/work/wxd.files.winforms/wxd.files.winforms/LargeFileReaderControl.cs#L3048-L3172), [:125](file:///D:/work/wxd.files.winforms/wxd.files.winforms/LargeFileReaderControl.cs#L125) | 缺失 |
| 121 | 导出匹配行：合并上下文区间，命名 `文件名.关键词.时间戳.后缀` | [LargeFileReaderControl.cs:3514](file:///D:/work/wxd.files.winforms/wxd.files.winforms/LargeFileReaderControl.cs#L3514) | 缺失 |
| 122 | 反向导出（未命中行，文件名加 `_排除`） | [LargeFileReaderControl.cs:3344](file:///D:/work/wxd.files.winforms/wxd.files.winforms/LargeFileReaderControl.cs#L3344) | 缺失 |
| 123 | 导出进度节流（250ms / 65536 行）+ 未封口禁止导出 | [LargeFileReaderControl.cs:1209](file:///D:/work/wxd.files.winforms/wxd.files.winforms/LargeFileReaderControl.cs#L1209), [:3211](file:///D:/work/wxd.files.winforms/wxd.files.winforms/LargeFileReaderControl.cs#L3211), [:3288](file:///D:/work/wxd.files.winforms/wxd.files.winforms/LargeFileReaderControl.cs#L3288) | 缺失 |

WinForms **没有**级别过滤、时间范围过滤、多关键词 AND/OR（`ContentFilterMatcher` 的 `||`/`&&` 只服务表格与文件名过滤），不做。

### 4.4 分析能力

| # | 功能条目 | WinForms 证据 | 状态 |
| --- | --- | --- | --- |
| 124 | 上下文行数 N（上下各 0–999 数值框，供跳转与导出共用） | [LargeFileReaderControl.cs:215-233](file:///D:/work/wxd.files.winforms/wxd.files.winforms/LargeFileReaderControl.cs#L215-L233) | 缺失 |
| 125 | 双击行详情弹窗：格式化 / 原始 分段显示 | [LargeFileReaderControl.cs:1418](file:///D:/work/wxd.files.winforms/wxd.files.winforms/LargeFileReaderControl.cs#L1418) | 缺失 |
| 126 | 格式化引擎：JSON 美化、无引号 key 修复、`key=value`→JSON、`【…】` 块、堆栈合并 | [LargeFileReaderControl.cs:1542-2464](file:///D:/work/wxd.files.winforms/wxd.files.winforms/LargeFileReaderControl.cs#L1542-L2464), [:2288](file:///D:/work/wxd.files.winforms/wxd.files.winforms/LargeFileReaderControl.cs#L2288) | 缺失（逻辑写在 UI 类内，须移植） |
| 127 | 语法着色 + 渲染超时保护（2s/5s Deadline）；WPF 侧 RTF → FlowDocument | [LargeFileReaderControl.cs:2189](file:///D:/work/wxd.files.winforms/wxd.files.winforms/LargeFileReaderControl.cs#L2189) | 缺失 |

WinForms **没有**级别统计、错误聚合、时间轴分析、跨文件合并索引（「日志分析」窗口只是多标签查看器），不做。

### 4.5 查看器外壳

| # | 功能条目 | WinForms 证据 | 状态 |
| --- | --- | --- | --- |
| 128 | 多标签：自绘关闭 X、按路径复用页签、▼ 标签列表、右键 关闭当前/其它/全部 | [LargeFileViewer.cs:991-1083](file:///D:/work/wxd.files.winforms/wxd.files.winforms/LargeFileViewer.cs#L991-L1083), [:920-932](file:///D:/work/wxd.files.winforms/wxd.files.winforms/LargeFileViewer.cs#L920-L932), [:1110](file:///D:/work/wxd.files.winforms/wxd.files.winforms/LargeFileViewer.cs#L1110), [:1140](file:///D:/work/wxd.files.winforms/wxd.files.winforms/LargeFileViewer.cs#L1140) | 缺失 |
| 129 | 关页签 → `UnloadFile`（只清内存，保留磁盘缓存） | [LargeFileViewer.cs:947](file:///D:/work/wxd.files.winforms/wxd.files.winforms/LargeFileViewer.cs#L947), [FileCacheStore.cs:313-320](file:///D:/work/wxd.files.winforms/wxd.files.winforms/FileCacheStore.cs#L313-L320) | 缺失 |
| 130 | `FileExported` 事件导出后刷新文件列表 | [LargeFileReaderControl.cs:3455](file:///D:/work/wxd.files.winforms/wxd.files.winforms/LargeFileReaderControl.cs#L3455), [:3635](file:///D:/work/wxd.files.winforms/wxd.files.winforms/LargeFileReaderControl.cs#L3635) | 缺失 |
| 131 | 换行处理：逐行 TrimEnd CR/LF，索引按 LF 断行 | [LargeFileReaderControl.cs:1118](file:///D:/work/wxd.files.winforms/wxd.files.winforms/LargeFileReaderControl.cs#L1118), [:791](file:///D:/work/wxd.files.winforms/wxd.files.winforms/LargeFileReaderControl.cs#L791) | 缺失 |
| 132 | **截断三级（保真重点）**：列表显示 8KB、详情框 256KB、整行读取 64MB；>64MB 弹窗明示 | [LargeFileReaderControl.cs:83-85](file:///D:/work/wxd.files.winforms/wxd.files.winforms/LargeFileReaderControl.cs#L83-L85), [:1061](file:///D:/work/wxd.files.winforms/wxd.files.winforms/LargeFileReaderControl.cs#L1061), [:1259](file:///D:/work/wxd.files.winforms/wxd.files.winforms/LargeFileReaderControl.cs#L1259), [:1447](file:///D:/work/wxd.files.winforms/wxd.files.winforms/LargeFileReaderControl.cs#L1447) | 缺失 |
| 133 | 文件标题跟随所选文件、目录后缀显示 | [LargeFileViewer.cs:572-574](file:///D:/work/wxd.files.winforms/wxd.files.winforms/LargeFileViewer.cs#L572-L574), [:1185-1189](file:///D:/work/wxd.files.winforms/wxd.files.winforms/LargeFileViewer.cs#L1185-L1189) | 缺失 |
| 134 | 系统文件图标（`SHGetFileInfo`） | [LargeFileViewer.cs:34-51](file:///D:/work/wxd.files.winforms/wxd.files.winforms/LargeFileViewer.cs#L34-L51), [:873](file:///D:/work/wxd.files.winforms/wxd.files.winforms/LargeFileViewer.cs#L873) | 缺失（WPF 需 SHGetFileInfo 互操作） |

WinForms **没有** tail 实时跟踪，不做。读取路径固定 UTF-8（编码探测只用于表格/比对），按原样移植。

### 4.6 版本比对（表格 CSV/Excel 专用）

| # | 功能条目 | WinForms 证据 | 状态 |
| --- | --- | --- | --- |
| 135 | 入口 A：CSV 阅读器右键「历史记录对比」，非 VCS 受控给提示 | [CsvReaderForm.cs:2284-2326](file:///D:/work/wxd.files.winforms/wxd.files.winforms/CsvReaderForm.cs#L2284-L2326) | 缺失 |
| 136 | 入口 B：表格浏览器顶栏「SVN 历史 / Git 历史」按钮，仅受控文件显示 | [TableBrowserControl.cs:5362-5401](file:///D:/work/wxd.files.winforms/wxd.files.winforms/TableBrowserControl.cs#L5362-L5401) | 缺失 |
| 137 | 历史表格四列：版本号 / 提交时间 / 提交人 / 信息截 80 字 | [VersionCompareForm.cs:356-389](file:///D:/work/wxd.files.winforms/wxd.files.winforms/VersionCompareForm.cs#L356-L389), [:657](file:///D:/work/wxd.files.winforms/wxd.files.winforms/VersionCompareForm.cs#L657) | 缺失 |
| 138 | 版本导出到临时目录（svn cat / git show，stdout 二进制直写、120s 超时、空文件合法） | [VersionControlHelper.cs:400-508](file:///D:/work/wxd.files.winforms/wxd.files.winforms/VersionControlHelper.cs#L400-L508), [VersionCompareForm.cs:1031](file:///D:/work/wxd.files.winforms/wxd.files.winforms/VersionCompareForm.cs#L1031) | 缺失 |
| 139 | 版本数据 LRU 缓存 10 份 | [VersionCompareForm.cs:56-60](file:///D:/work/wxd.files.winforms/wxd.files.winforms/VersionCompareForm.cs#L56-L60) | 缺失 |
| 140 | ID 对齐 diff：两侧有序 ID 双指针归并、数字/字典序比较、跳过行提示；回退为行号对齐补空行 | [VersionCompareForm.cs:1412](file:///D:/work/wxd.files.winforms/wxd.files.winforms/VersionCompareForm.cs#L1412), [:1440](file:///D:/work/wxd.files.winforms/wxd.files.winforms/VersionCompareForm.cs#L1440), [:1472](file:///D:/work/wxd.files.winforms/wxd.files.winforms/VersionCompareForm.cs#L1472), [:1328-1405](file:///D:/work/wxd.files.winforms/wxd.files.winforms/VersionCompareForm.cs#L1328-L1405) | 缺失 |
| 141 | 单元格级差异编码 `(long)row<<16 \| col` | [VersionCompareForm.cs:1466](file:///D:/work/wxd.files.winforms/wxd.files.winforms/VersionCompareForm.cs#L1466) | 缺失 |
| 142 | 三个复选：仅显示差异行 / 右侧永远最新 / ID 对齐匹配 | [VersionCompareForm.cs:227](file:///D:/work/wxd.files.winforms/wxd.files.winforms/VersionCompareForm.cs#L227), [:235](file:///D:/work/wxd.files.winforms/wxd.files.winforms/VersionCompareForm.cs#L235), [:244](file:///D:/work/wxd.files.winforms/wxd.files.winforms/VersionCompareForm.cs#L244), [:1539](file:///D:/work/wxd.files.winforms/wxd.files.winforms/VersionCompareForm.cs#L1539) | 缺失 |
| 143 | 左右双网格 + 单元格配色 + 同步滚动 + 外部列可见性传入 + Esc 关闭 + STA 加载动画 | [VersionCompareForm.cs:103-119](file:///D:/work/wxd.files.winforms/wxd.files.winforms/VersionCompareForm.cs#L103-L119), [:1640-1726](file:///D:/work/wxd.files.winforms/wxd.files.winforms/VersionCompareForm.cs#L1640-L1726), [:1729-1794](file:///D:/work/wxd.files.winforms/wxd.files.winforms/VersionCompareForm.cs#L1729-L1794) | 缺失 |
| 144 | 「🔄更新」按钮（svn update 936 编码 / git pull --no-edit，解析冲突行 C / CONFLICT / Automatic merge failed） | [CsvReaderForm.cs:1496-1552](file:///D:/work/wxd.files.winforms/wxd.files.winforms/CsvReaderForm.cs#L1496-L1552), [FileBrowserPanel.cs:2038-2106](file:///D:/work/wxd.files.winforms/wxd.files.winforms/FileBrowserPanel.cs#L2038-L2106) | 缺失（命令逻辑已复用） |

### 4.7 冲突解决（表格三向合并）

| # | 功能条目 | WinForms 证据 | 状态 |
| --- | --- | --- | --- |
| 145 | 数据加载编排：本地 + 远程版本（Git=MERGE_HEAD、SVN=BASE 导出），取不到用本地兜底 | [CsvReaderForm.cs:1619-1654](file:///D:/work/wxd.files.winforms/wxd.files.winforms/CsvReaderForm.cs#L1619-L1654) | 缺失 |
| 146 | 入口：右键「编辑冲突」（仅 Conflicted 可用）；「仅显示冲突」下单击/双击直开；页签去重 `__conflict__{path}`、标题「⚠️ 冲突: xx」 | [CsvReaderForm.cs:2329-2335](file:///D:/work/wxd.files.winforms/wxd.files.winforms/CsvReaderForm.cs#L2329-L2335), [:2099-2129](file:///D:/work/wxd.files.winforms/wxd.files.winforms/CsvReaderForm.cs#L2099-L2129), [:1584-1679](file:///D:/work/wxd.files.winforms/wxd.files.winforms/CsvReaderForm.cs#L1584-L1679) | 缺失 |
| 147 | 三栏布局 远程 \| 本地 \| 合并（合并侧可编辑） | [ConflictResolveControl.cs:181-376](file:///D:/work/wxd.files.winforms/wxd.files.winforms/ConflictResolveControl.cs#L181-L376) | 缺失 |
| 148 | 工具栏：使用远程/本地此行、全部使用远程/本地、全选远程/本地、保存、另存为 | [ConflictResolveControl.cs:208-236](file:///D:/work/wxd.files.winforms/wxd.files.winforms/ConflictResolveControl.cs#L208-L236) | 缺失 |
| 149 | 单元格级冲突计算（后台）+ 冲突格集合 + 行对齐 | [ConflictResolveControl.cs:489-631](file:///D:/work/wxd.files.winforms/wxd.files.winforms/ConflictResolveControl.cs#L489-L631), [:638-748](file:///D:/work/wxd.files.winforms/wxd.files.winforms/ConflictResolveControl.cs#L638-L748) | 缺失 |
| 150 | ID 列自动识别（id/编号/序号/key/code/编码） | [ConflictResolveControl.cs:853-892](file:///D:/work/wxd.files.winforms/wxd.files.winforms/ConflictResolveControl.cs#L853-L892) | 缺失 |
| 151 | 选择（Ctrl/Shift）与右键：使用此单元格 / 使用此行 / 删除此行；合并侧复制、编辑单元格、删除行；找不到对应行给提示 | [ConflictResolveControl.cs:1286-1404](file:///D:/work/wxd.files.winforms/wxd.files.winforms/ConflictResolveControl.cs#L1286-L1404), [:1043-1170](file:///D:/work/wxd.files.winforms/wxd.files.winforms/ConflictResolveControl.cs#L1043-L1170) | 缺失 |
| 152 | 初始合并策略：本地为基 + 追加远程独有 + 按 ID 排序；编辑完成即清该格冲突标记 | [ConflictResolveControl.cs:1675-1771](file:///D:/work/wxd.files.winforms/wxd.files.winforms/ConflictResolveControl.cs#L1675-L1771) | 缺失 |
| 153 | 保存链：Ctrl+S、空结果拒存、写临时→`SaveFileDirect`→`ReplaceFileSafely`、备份 `.wxd-work\backup\原名_时间戳.ext.bak`、成功后 `MarkConflictResolved` + 缓存通知 + 宿主刷 VCS | [ConflictResolveControl.cs:1821-1894](file:///D:/work/wxd.files.winforms/wxd.files.winforms/ConflictResolveControl.cs#L1821-L1894), [CsvReaderForm.cs:1682-1693](file:///D:/work/wxd.files.winforms/wxd.files.winforms/CsvReaderForm.cs#L1682-L1693) | 缺失 |
| 154 | 另存为：CSV（可选分隔符）/ xlsx，默认名 `原文件名_merged` | [ConflictResolveControl.cs:1947-1978](file:///D:/work/wxd.files.winforms/wxd.files.winforms/ConflictResolveControl.cs#L1947-L1978) | 缺失 |

**逐字节保真项**：CSV 写出 = UTF-8 无 BOM、CRLF、逐格按需转义（含分隔符/引号/CR/LF 才加引号）、同目录临时文件 + Move 覆盖、IOException 重试 3 次（[FileDataCache.cs:494-564](file:///D:/work/wxd.files.winforms/wxd.files.winforms/FileDataCache.cs#L494-L564)）；搜索缓存 = WSCC v2 二进制格式（[FileCacheStore.cs:16-66](file:///D:/work/wxd.files.winforms/wxd.files.winforms/FileCacheStore.cs#L16-L66)）。两者已复用，移植时**不得改格式**，否则缓存与配置库失配。
WinForms 冲突面板**没有**撤销（Undo），不做。

### 4.8 文本比对

| # | 功能条目 | WinForms 证据 | 状态 |
| --- | --- | --- | --- |
| 155 | 入口：主窗「文本比对」按钮（单例；主窗最小化到托盘时不设 Owner）+ 托盘菜单 | [Form1.cs:385-392](file:///D:/work/wxd.files.winforms/wxd.files.winforms/Form1.cs#L385-L392), [:591-605](file:///D:/work/wxd.files.winforms/wxd.files.winforms/Form1.cs#L591-L605) | 缺失 |
| 156 | 双侧路径框 + 浏览 + 拖放（2 个→两侧，1 个→空侧），两侧齐自动比对 | [TextCompareForm.cs:410-435](file:///D:/work/wxd.files.winforms/wxd.files.winforms/TextCompareForm.cs#L410-L435), [:916-943](file:///D:/work/wxd.files.winforms/wxd.files.winforms/TextCompareForm.cs#L916-L943) | 缺失 |
| 157 | 模式判定：两侧皆表格走 TableDiffEngine，否则 TextDiffEngine；类型不一致拒比 | [TextCompareForm.cs:542-550](file:///D:/work/wxd.files.winforms/wxd.files.winforms/TextCompareForm.cs#L542-L550) | 缺失（引擎已复用） |
| 158 | 选项：「只保留差异行」、「对比前按 key 排序」（仅 JSON/YAML，按钮按可排序性显隐） | [TextCompareForm.cs:453-502](file:///D:/work/wxd.files.winforms/wxd.files.winforms/TextCompareForm.cs#L453-L502), [:552](file:///D:/work/wxd.files.winforms/wxd.files.winforms/TextCompareForm.cs#L552) | 缺失 |
| 159 | 大文件确认：>20MB 弹「是否继续」 | [TextCompareForm.cs:627-636](file:///D:/work/wxd.files.winforms/wxd.files.winforms/TextCompareForm.cs#L627-L636) | 缺失 |
| 160 | 视图：文本=行号+内容；表格=行号+A/B/C… 列；改=黄、删=左红右灰、增=右绿左灰；同步滚动；状态栏两侧计数 + 耗时 | [TextCompareForm.cs:267-340](file:///D:/work/wxd.files.winforms/wxd.files.winforms/TextCompareForm.cs#L267-L340), [:728-892](file:///D:/work/wxd.files.winforms/wxd.files.winforms/TextCompareForm.cs#L728-L892) | 缺失 |
| 161 | 异步竞态防护：`_compareVersion` 版本闸 | [TextCompareForm.cs:554](file:///D:/work/wxd.files.winforms/wxd.files.winforms/TextCompareForm.cs#L554) | 缺失 |
| 162 | `TextCompareLastDirectory` 目录记忆接线 | [TextCompareForm.cs:444](file:///D:/work/wxd.files.winforms/wxd.files.winforms/TextCompareForm.cs#L444) | 缺失 |

WinForms **没有**忽略大小写/忽略空白选项、没有比对结果导出，不做。

### 4.9 文件操作重名冲突对话框

| # | 功能条目 | WinForms 证据 | 状态 |
| --- | --- | --- | --- |
| 163 | `ConflictDialog`：覆盖 / 跳过 / 重命名 / 取消 +「对全部应用」，600×330；窗口销毁时按跳过处理；由复制/移动队列在 UI 线程回调 | [ConflictDialog.cs:9-131](file:///D:/work/wxd.files.winforms/wxd.files.winforms/ConflictDialog.cs#L9-L131), [FileBrowserPanel.cs:3173-3201](file:///D:/work/wxd.files.winforms/wxd.files.winforms/FileBrowserPanel.cs#L3173-L3201) | 缺失（与 VCS 冲突无关，属文件操作板块） |

小计：70 条缺失（另有 29 项逻辑层已复用、9 项 WinForms 本身没有）。

---

## 5. 设置 / 主题 / 通用弹窗 / 列关联配置 / 启动集成

已共用（无需移植）：`CsvSettings`、`ColumnLinkConfig`/`ExtractStep`/`FieldLinkConfig`、`LinkTemplate`/`LinkTemplateManager`、`ColumnLinkTips`/`ColumnLinkChecker`/`LinkSourceMatcher`、`SingleInstanceGuard`。

### 5.1 设置窗口（SettingsForm，2 页签，改动即时生效即时落盘，只有「关闭」按钮）

| # | 功能条目 | WinForms 证据 | 状态 |
| --- | --- | --- | --- |
| 47 | 窗口骨架：继承壁纸底窗、固定对话框、居中父窗、不入任务栏、宽 520、无最大/最小化 | [SettingsForm.cs:81-85](file:///D:/work/wxd.files.winforms/wxd.files.winforms/SettingsForm.cs#L81-L85) | 缺失 |
| 48 | 界面页：字体族下拉（「默认（微软雅黑）」+ 系统已装字体全量枚举），选后全局即时重排 | [SettingsForm.cs:104-110](file:///D:/work/wxd.files.winforms/wxd.files.winforms/SettingsForm.cs#L104-L110) | 缺失 |
| 49 | 界面页：字号 5 档 11/12/13/15/16 px（默认 12），带「立即生效，布局随之缩放」提示 | [SettingsForm.cs:67-76](file:///D:/work/wxd.files.winforms/wxd.files.winforms/SettingsForm.cs#L67-L76), [:132](file:///D:/work/wxd.files.winforms/wxd.files.winforms/SettingsForm.cs#L132) | 部分（只有主窗 ± 按钮，无档位下拉与落盘） |
| 50 | 界面页：托盘开关 + 开/关两套说明文案 + 即时同步托盘存在性 | [SettingsForm.cs:137-150](file:///D:/work/wxd.files.winforms/wxd.files.winforms/SettingsForm.cs#L137-L150), [:419-420](file:///D:/work/wxd.files.winforms/wxd.files.winforms/SettingsForm.cs#L419-L420) | 缺失 |
| 51 | 背景页：选择图片（png/jpg/jpeg/bmp/gif） | [SettingsForm.cs:344-348](file:///D:/work/wxd.files.winforms/wxd.files.winforms/SettingsForm.cs#L344-L348) | 缺失 |
| 52 | 背景页：铺放方式 5 种（等比填满/等比适应/拉伸/居中/平铺） | [SettingsForm.cs:58-65](file:///D:/work/wxd.files.winforms/wxd.files.winforms/SettingsForm.cs#L58-L65) | 缺失 |
| 53 | 背景页：不透明度滑杆 0-100（默认 70，0 等同关闭） | [SettingsForm.cs:214-222](file:///D:/work/wxd.files.winforms/wxd.files.winforms/SettingsForm.cs#L214-L222) | 缺失 |
| 54 | 背景页：启用开关（关闭保留缓存可再开，缓存丢失报错）+ 移除背景图（清 b64 与三键） | [SettingsForm.cs:231-246](file:///D:/work/wxd.files.winforms/wxd.files.winforms/SettingsForm.cs#L231-L246) | 缺失 |
| 55 | 背景页：实时预览区 + 「图片：{名}（已缓存，原图可删除）」标签 | [SettingsForm.cs:165-170](file:///D:/work/wxd.files.winforms/wxd.files.winforms/SettingsForm.cs#L165-L170), [:376-378](file:///D:/work/wxd.files.winforms/wxd.files.winforms/SettingsForm.cs#L376-L378) | 缺失 |
| 56 | 程序化回填时用 `_syncing` 抑制事件回写（防抖） | [SettingsForm.cs:371-413](file:///D:/work/wxd.files.winforms/wxd.files.winforms/SettingsForm.cs#L371-L413) | 缺失 |
| 57 | 目录级/文件级设置项（冻结行、表头行、唯一列、映射行、备注、隐藏列、冻结列）**目前没有任何 UI 入口**，只靠阅读器内联操作 | [CsvSettings.cs:341-595](file:///D:/work/wxd.files.winforms/wxd.files.winforms/CsvSettings.cs#L341-L595) | 部分（键已共用，UI 随阅读器移植） |

### 5.2 主题体系

| # | 功能条目 | WinForms 证据 | 状态 |
| --- | --- | --- | --- |
| 58 | 8 套皮肤 × 深浅、18 个颜色令牌 + SelectionText 派生 + 尺寸令牌 | [Theme.cs:9-46](file:///D:/work/wxd.files.winforms/wxd.files.winforms/Theme.cs#L9-L46), [:293-497](file:///D:/work/wxd.files.winforms/wxd.files.winforms/Theme.cs#L293-L497) | 已有（wpf/Theme/Theme.cs 逐值一致，发成 `Tk.*`） |
| 59 | 字体角色 Body/List/Head/Mono/Caption/Title/TitleBold/BodyBold/ListBold/Code | [Theme.cs:84-106](file:///D:/work/wxd.files.winforms/wxd.files.winforms/Theme.cs#L84-L106) | 已有 |
| 60 | 标题栏 DWM 沉浸深色 | [Theme.cs:244-267](file:///D:/work/wxd.files.winforms/wxd.files.winforms/Theme.cs#L244-L267) | 已有（`Theme.ApplyCaption`） |
| 61 | 整树换肤刷新 | [ThemeRefresh.cs:25-75](file:///D:/work/wxd.files.winforms/wxd.files.winforms/ThemeRefresh.cs#L25-L75) | 已有（DynamicResource 架构等价，无需遍历） |
| 62 | 自绘控件族：Button（Primary/Ghost/FillOverride/Danger/Raised 浮雕）、TabControl、CheckBox、**RadioButton**、**GroupBox**、ComboBox、Segmented、**TopBar 渐变**、ShelfFlowPanel、**GlassPanel/GlassFlowPanel**、**Field（占位符+聚焦 2px 边）**、Bordered、**ProgressBar（Marquee）**、Metrics、**DialogButtonBar**、**Grid 统一取色** | [ThemeControls.cs:9-1354](file:///D:/work/wxd.files.winforms/wxd.files.winforms/ThemeControls.cs#L9-L1354) | 部分（约 8/15；加粗者为 WPF 缺失） |
| 63 | 菜单/托盘菜单全局主题渲染器 | [ThemeRefresh.cs:194-234](file:///D:/work/wxd.files.winforms/wxd.files.winforms/ThemeRefresh.cs#L194-L234) | 缺失（WPF 用原生 ContextMenu 样式，观感不同） |

### 5.3 背景 / 壁纸

| # | 功能条目 | WinForms 证据 | 状态 |
| --- | --- | --- | --- |
| 64 | 原图 base64 缓存到 `.wxd-work/background.b64`（上限 40MB，原图删后可恢复） | [AppBackground.cs:33-105](file:///D:/work/wxd.files.winforms/wxd.files.winforms/AppBackground.cs#L33-L105) | 缺失 |
| 65 | 按窗口尺寸预合成整窗位图 + 各玻璃面板取区域切片（保证跨面板连续）+ LRU≤6 缓存 | [AppBackground.cs:21-25](file:///D:/work/wxd.files.winforms/wxd.files.winforms/AppBackground.cs#L21-L25), [:186-218](file:///D:/work/wxd.files.winforms/wxd.files.winforms/AppBackground.cs#L186-L218), [:364](file:///D:/work/wxd.files.winforms/wxd.files.winforms/AppBackground.cs#L364) | 缺失 |
| 66 | 玻璃面片 alpha 按主题反解，保证次要文字压壁纸最坏像素仍 ≥3:1（Card/Gutter/TopBar/Strip 四档） | [AppBackground.cs:40-50](file:///D:/work/wxd.files.winforms/wxd.files.winforms/AppBackground.cs#L40-L50), [:268-315](file:///D:/work/wxd.files.winforms/wxd.files.winforms/AppBackground.cs#L268-L315) | 缺失 |
| 67 | 5 种铺放绘制 + 双三次插值 | [AppBackground.cs:381-430](file:///D:/work/wxd.files.winforms/wxd.files.winforms/AppBackground.cs#L381-L430) | 缺失 |
| 68 | 防闪三件套：`WS_EX_COMPOSITED`、首帧 layered 透明上屏 + Idle 恢复、`WM_SETREDRAW` 批量布局冻结 | [WallpaperForm.cs:18-138](file:///D:/work/wxd.files.winforms/wxd.files.winforms/WallpaperForm.cs#L18-L138) | 缺失 |

### 5.4 通用弹窗

| # | 功能条目 | WinForms 证据 | 状态 |
| --- | --- | --- | --- |
| 69 | Alert：Show / ShowConfirm / ShowError / ShowException | [AlertForm.cs:256-306](file:///D:/work/wxd.files.winforms/wxd.files.winforms/AlertForm.cs#L256-L306) | 已有（wpf/Shell/Alert.cs） |
| 70 | Alert：三按钮 `ShowConfirmThreeButton`（确定/取消/继续编辑） | [AlertForm.cs:277](file:///D:/work/wxd.files.winforms/wxd.files.winforms/AlertForm.cs#L277) | 缺失 |
| 71 | Alert：Info/Warning/Error 图标字形与配色、58px 页眉、正文 RichTextBox、按正文自适应 200-600 高 | [AlertForm.cs:183-224](file:///D:/work/wxd.files.winforms/wxd.files.winforms/AlertForm.cs#L183-L224) | 缺失 |
| 72 | Alert：复制按钮（复制后「已复制」置灰 1500ms 还原）、异常自动附堆栈 | [AlertForm.cs:226-247](file:///D:/work/wxd.files.winforms/wxd.files.winforms/AlertForm.cs#L226-L247), [:43-63](file:///D:/work/wxd.files.winforms/wxd.files.winforms/AlertForm.cs#L43-L63) | 缺失 |
| 73 | Alert：Esc 落「放弃」语义而非最右主按钮（防误触发删除/重装） | [AlertForm.cs:147-157](file:///D:/work/wxd.files.winforms/wxd.files.winforms/AlertForm.cs#L147-L157) | 缺失 |
| 74 | Toast：三种色条、2000ms + 260ms 淡出、最多 6 条堆叠、右下角、不抢焦点（NOACTIVATE/TOOLWINDOW + 焦点归还）、点击关闭、`Shorten` | [ToastForm.cs:8-230](file:///D:/work/wxd.files.winforms/wxd.files.winforms/ToastForm.cs#L8-L230) | 已有 |
| 75 | WindowIcons：从嵌入资源按名取 32px 图标（App/Reader/Logs/Notes/Vcmp/Cmdmgr/Dup/Colmgr/Celledit/Link/Jump）并赋给各窗口 | [WindowIcons.cs:13-41](file:///D:/work/wxd.files.winforms/wxd.files.winforms/WindowIcons.cs#L13-L41) | 缺失（资源已 `EmbeddedResource`，代码未写，WPF 窗口无图标） |

### 5.5 列关联配置界面（4 个对话框，模型层已共用）

| # | 功能条目 | WinForms 证据 | 状态 |
| --- | --- | --- | --- |
| 76 | 切割方案编辑：启用开关、步骤列表、增删改、分隔符输入、取段下拉（-1=保留全部…9）、切割描述、样例预览 | [ColumnLinkSetupDialog.cs:812-867](file:///D:/work/wxd.files.winforms/wxd.files.winforms/ColumnLinkSetupDialog.cs#L812-L867), [:147-270](file:///D:/work/wxd.files.winforms/wxd.files.winforms/ColumnLinkSetupDialog.cs#L147-L270) | 缺失 |
| 77 | 表头行编辑（占位「道具#数量#权重」） | [ColumnLinkSetupDialog.cs:886-893](file:///D:/work/wxd.files.winforms/wxd.files.winforms/ColumnLinkSetupDialog.cs#L886-L893) | 缺失 |
| 78 | 各段关联配置：段数由切割推导、段列表、添加/删除/更新、三段编辑暂存与「未保存，请点击[更新]」提示 | [ColumnLinkSetupDialog.cs:332-470](file:///D:/work/wxd.files.winforms/wxd.files.winforms/ColumnLinkSetupDialog.cs#L332-L470), [:896-956](file:///D:/work/wxd.files.winforms/wxd.files.winforms/ColumnLinkSetupDialog.cs#L896-L956) | 缺失 |
| 79 | 目标文件选择器（关键字筛选 + 整行选 ListView + 双击确定 + 清除） | [LinkTableSelectorDialog.cs:18-95](file:///D:/work/wxd.files.winforms/wxd.files.winforms/LinkTableSelectorDialog.cs#L18-L95) | 缺失 |
| 80 | 目标列/显示列选择器（读目标表表头，CSV 直读不缓存、Excel 走 ExcelDataReader，表头行回退） | [TargetColumnSelectDialog.cs](file:///D:/work/wxd.files.winforms/wxd.files.winforms/TargetColumnSelectDialog.cs), [ColumnLinkSetupDialog.cs:603-650](file:///D:/work/wxd.files.winforms/wxd.files.winforms/ColumnLinkSetupDialog.cs#L603-L650), [:1051](file:///D:/work/wxd.files.winforms/wxd.files.winforms/ColumnLinkSetupDialog.cs#L1051) | 缺失 |
| 81 | 未保存守卫：关闭/切段/OK 三处三按钮确认（保存并关闭/放弃并关闭/继续编辑） | [ColumnLinkSetupDialog.cs:652-782](file:///D:/work/wxd.files.winforms/wxd.files.winforms/ColumnLinkSetupDialog.cs#L652-L782) | 缺失 |
| 82 | 清除设置按钮（仅已有配置时可见）、相对路径与回退解析 | [ColumnLinkSetupDialog.cs:784-941](file:///D:/work/wxd.files.winforms/wxd.files.winforms/ColumnLinkSetupDialog.cs#L784-L941), [:587-601](file:///D:/work/wxd.files.winforms/wxd.files.winforms/ColumnLinkSetupDialog.cs#L587-L601) | 缺失 |
| 83 | 模板管理：新增/保存/删除/预览（列切割+表头+关联），管理模式与「引用此模板」选择模式双形态 | [LinkTemplateDialog.cs:44-127](file:///D:/work/wxd.files.winforms/wxd.files.winforms/LinkTemplateDialog.cs#L44-L127), [:238-419](file:///D:/work/wxd.files.winforms/wxd.files.winforms/LinkTemplateDialog.cs#L238-L419) | 缺失 |
| 84 | 删除模板前查引用并批量解除 | [LinkTemplateDialog.cs:320-352](file:///D:/work/wxd.files.winforms/wxd.files.winforms/LinkTemplateDialog.cs#L320-L352) | 缺失 |
| 85 | 模板「编辑配置」复用主对话框（临时 config + 回填模板） | [LinkTemplateDialog.cs:354-419](file:///D:/work/wxd.files.winforms/wxd.files.winforms/LinkTemplateDialog.cs#L354-L419) | 缺失 |
| 86 | 阅读器内的列关联编辑入口（菜单项接线） | Form1/TableBrowserControl 调用点 | 缺失 |
| — | 导入/导出：**WinForms 本身没有**，移植时不要凭空加 | 全仓检索确认 | N/A |

### 5.6 启动与系统集成

| # | 功能条目 | WinForms 证据 | 状态 |
| --- | --- | --- | --- |
| 87 | 三段全局异常兜底（UI 线程弹窗、非 UI 只写盘不弹框、Task 未观察）+ 崩溃日志（版本、GDI 计数） | [Program.cs:27-128](file:///D:/work/wxd.files.winforms/wxd.files.winforms/Program.cs#L27-L128) | 已有 |
| 88 | 单实例锁 + 跨进程唤起已有实例 | [SingleInstanceGuard.cs:31-153](file:///D:/work/wxd.files.winforms/wxd.files.winforms/SingleInstanceGuard.cs#L31-L153) | 已有（同一份源文件共用） |
| 89 | 启动恢复皮肤/明暗 | [Program.cs:94](file:///D:/work/wxd.files.winforms/wxd.files.winforms/Program.cs#L94) | 已有 |
| 90 | 托盘：按开关建/销、8 项菜单（显示主界面加粗/阅读器/日志分析/文本比对/工具箱/笔记/退出）、双击恢复、收起气泡 3s、退出放行 | [Form1.cs:640-751](file:///D:/work/wxd.files.winforms/wxd.files.winforms/Form1.cs#L640-L751) | 缺失（WPF 无 NotifyIcon，需引 WinForms 互操作或 H.NotifyIcon） |
| 91 | 关闭窗口时按托盘开关决定「隐藏」还是「退出」 | [Form1.cs:1305-1314](file:///D:/work/wxd.files.winforms/wxd.files.winforms/Form1.cs#L1305-L1314) | 缺失 |
| 92 | 皮肤/明暗分段菜单（CheckGroup 单选勾选态） | [Form1.cs:768-895](file:///D:/work/wxd.files.winforms/wxd.files.winforms/Form1.cs#L768-L895) | 部分（主窗有下拉，无勾选态与分组） |
| 93 | SafeSplitContainer 的 .NET 10 GDI+ 崩溃兜底 | [SafeSplitContainer.cs:15-51](file:///D:/work/wxd.files.winforms/wxd.files.winforms/SafeSplitContainer.cs#L15-L51) | N/A（WPF 无该缺陷） |
| 93b | 进程低完整性时 %TEMP% 不可写的启动兜底（WPF 列头调整光标要先落临时文件，否则首次 Measure 抛 UnauthorizedAccessException） | — | WPF 侧新增（App.OnStartup 到 EnsureWritableTemp，探测通过才把进程级 TMP/TEMP 指到 <BaseDirectory>\.wxd-work\tmp） |

小计：48 条 → 已有 9、部分 4、缺失 33、N/A 1、WPF 侧新增 1（含与前面重叠的主题项）。

**这块的 1:1 顺序建议**：① 设置窗口（缺了它，字号/字体/托盘/壁纸全不可调）→ ② 壁纸与玻璃面（WinForms 全局观感的地基）→ ③ WindowIcons + Alert 高级项 → ④ 列关联四个对话框 → ⑤ 托盘 → ⑥ 缺失的自绘控件（单选/分组框/进度条/占位输入框/顶栏渐变/对话框按钮条）。


---


## 6. 总量与移植顺序

| 板块 | WinForms 条目 | 本表行 | 已有 | 部分 | 缺失 | WinForms 亦无 |
| --- | --- | --- | --- | --- | --- | --- |
| §1 工具箱 | 46 | 46 | 1（口径项） | 0 | 45 | 0 |
| §2 表格阅读器 | 192 | 192 | 25 | 45 | 121 | 1 |
| §3 主壳与文件操作 | 256 | 194（同类项合并，如搜索条件 5 项合 1 行） | 53 | 36 | 133 | 34 |
| §4 日志 / 版本比对 / 冲突 / 文本比对 | 99 | 70 | 0（逻辑层另复用 29） | 0 | 70 | 9 |
| §5 设置 / 主题 / 弹窗 / 列关联 / 启动 | 47 | 47 | 9 | 4 | 33 | 1 |
| **合计** | **640** | **549** | **88** | **85** | **约 402** | **45** |

即：**WPF 目前功能覆盖 88/640 ≈ 14%**，需补 **402 缺失 + 85 部分 = 487 条**。

### 建议移植顺序（依赖驱动，非按条数）

1. **地基：设置窗口 + 壁纸/玻璃背景 + WindowIcons + Alert 高级 API**（§5）。理由：后面每个窗口都要壁纸底、图标、三按钮确认；缺了它，每移植一窗都要返工。
2. **主壳补齐**（§3.1/§3.2/§3.3 的缺失项）：托盘、动态命令按钮、流式布局特例、剪贴板/拖拽/回收站删除/内联重命名/右键四套菜单 + 13 个快捷键。理由：这是「1:1」的门面，且大量条目只是把已共用的引擎接上 UI。
3. **表格阅读器顶部工具区 + 行号体系细节**（§2.2、§2.5）。理由：只读浏览已基本可用，先补「能配置」再补「能编辑」。
4. **表格编辑与保存链**（§2.7 全 26 条）。理由：单块最大、风险最高（改源文件），且必须先纠正双击语义冲突。
5. **列关联整链**（§2.8 + §5.5 四个对话框）。理由：引擎已共用，纯 UI 工作量，策划日常高频。
6. **工具箱六页签**（§1 全 45 条）。理由：引擎全部共用，每页签独立、可并行、验收明确（已有 skills/Toolbox.md 当规格）。
7. **日志阅读器**（§4.1–§4.5）。理由：`LineListView` 自绘虚拟化 + 索引/搜索/格式化引擎约 2000 行内嵌逻辑，需要独立一轮，不能和别块混着做。
8. **版本比对 / 冲突解决 / 文本比对 / 搜索 / 重命名 / 传输中心 / 笔记 / 更新体系**（§4.6–§4.9、§3.4–§3.9）。理由：彼此独立，可按使用频率排。

### 需要用户确认的两处口径

- **§2 的 R10.7**：WPF 里已实现 `Ctrl+C 复制选中行`、`Ctrl+G 跳行号`，但 WinForms 表格阅读器侧检索不到对应实现。按「功能 1:1」是否保留？
- **§3 的 M1.20**：WPF 皮肤菜单名带英文后缀（「北欧蓝灰 Nord」），WinForms 是纯中文。是否统一回 WinForms 文案？
