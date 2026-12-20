# 架构（规划）

插件是 Editor-only UPM 包，以原生 Profiler 模块（`ProfilerModule`）集成到 Unity Profiler 窗口。数据来自 Editor Play Mode 或 Unity Profiler 连接的 Development Build，无需在 Player 中集成插件代码。

Profiler 录制期间自动检测并记录卡顿。录制流程独立于 AI 分析，用户在 Profiler 中选定帧并主动请求后，才对所选帧发起 AI 分析。

## 包内模块

按需建立目录，由上层模块依赖下层模块。主程序集为 `Tsui.ProfilerInsight.Editor`。

- Core 提供基础类型与公共服务
- Profiler 读取 Unity Profiler 帧数据
- Capture 管理录制与采集会话
- Detection 按规则检测卡顿
- Analysis 汇总所选帧的数据
- AI 接入按需分析
- MCP 提供协议接入层
- Storage 以二进制格式读写会话与卡顿快照，导出报告
- Settings 管理检测阈值等设置与本机凭据
- UI 提供 Profiler 模块与详情视图
- Resources 存放编辑器资源

后续如需独立 MCP 服务端，放在仓库根目录下的 `Tools/MCPServer/`。

## 数据存储

### 存放位置

- 所有录制产生的数据放在使用方工程目录内，默认 `<项目根>/ProfilerInsight/`，路径可在设置中修改。不写入用户目录。
- 不放 `Library/`（删除 `Library/` 重导会丢历史记录），不放 `Assets/`（会被 Unity 导入并生成 `.meta`）。
- 插件首次创建该目录时，自动在其中写入一个内容为 `*` 的 `.gitignore`，因为插件会安装到其他工程，不能依赖对方的忽略规则。

目录结构：

```text
<项目根>/ProfilerInsight/
├── .gitignore
└── Sessions/
    └── {SessionId}/
        ├── session.pinsight             会话信息与卡顿事件索引
        ├── {RecordId}.pinsight          单条记录的帧快照与分析结果
        └── {RecordId}.report.pinsight   单条记录的 AI 报告
```

### 会话与保留

- 编辑器启动、Profiler 清空缓冲或载入录制文件时开启新会话。会话 ID 使用本地时间 `yyyyMMdd-HHmmss`，同名时追加 `-2`、`-3`。空会话不创建目录。
- 域重载后续用当前会话、时间起点和下一个记录 ID。如果最新记录的峰值帧超过缓冲区尾帧，或该帧仍可读取但起始时间已变化，则开启新会话。
- `maxSessions` 默认保留 50 个有记录的会话，超出时删除最旧的会话目录。单个会话超过 `maxRecords`（默认 1000）时，依次移除最旧的自动记录及其快照和 AI 报告。手动记录保留。

### 文件格式

- 会话、快照和 AI 报告使用自定义二进制格式，用 `BinaryWriter` / `BinaryReader` 读写，不引入第三方序列化库。
- 文件头包含魔数、文件类型和格式版本号。写入使用版本 5，读取支持版本 1 至 5。版本 1 至 4 的报告将证据和推断合并为原因，将建议保留为解决步骤，省略总结及代码溯源。版本 3 的修改办法和替换代码为空，版本 1 和 2 的报告没有代码位置。版本 1 快照的 Marker GC 分配量显示为 0。不支持的版本或损坏的文件会记录警告并跳过。
- Marker 名称存为字符串表，调用树节点和排行项只存索引。
- 读取同步进行。启动时最多读取要续用的会话索引。取会话列表时才读取历史会话的记录索引，裁剪会话只需读取创建时间，查看或导出记录时读取对应快照。
- 在调用线程序列化，后台线程写入临时文件后替换目标文件。尚未落盘的文件可以直接从待写数据读回，域重载或退出前会等待写入结束。
- 扩展名统一为 `.pinsight`，避开 `.data`、`.raw`、`.snap`（已被忽略规则排除，且与 Unity 自有格式重名）。
- 在记录列表右键选择 `Export as JSON...`，将该记录和完整帧分析导出到指定文件。

### 快照内容

- 卡顿快照保存峰值帧主线程的完整调用树，而不是只保存排行前几项，这样原生 Profiler 缓冲被覆盖后历史记录仍可完整查看。
- 节点数过多（例如 Deep Profile）时允许裁剪，合并耗时极小的节点，并在数据和界面上标记为已裁剪。

### 不放在数据目录的内容

| 内容 | 位置与原因 |
|---|---|
| 设置项（检测模式、阈值、基线窗口等） | 使用 Unity 标准文本格式，保存在工程的 `UserSettings/` 下，属于个人设置，不进版本库 |
| API Key | 直接填写的 Key 按通道保存在当前用户的本机 `EditorPrefs`。使用环境变量时，工程的 `UserSettings/` 只保存变量名 |
| 原生 Profiler 录制文件（`.data`） | 仅在用户主动保存时生成，位置由用户选择 |

## 界面规范

界面的视觉与交互须与 Unity 编辑器原生 Profiler 保持一致，不引入自有视觉风格。

| 方面 | 约定 |
|---|---|
| 控件 | 只使用 UI Toolkit 内置控件：`Toolbar`、`ToolbarButton`、`ToolbarToggle`、`ToolbarMenu`、`TwoPaneSplitView`、`MultiColumnListView`、`MultiColumnTreeView`、`HelpBox` |
| 颜色 | USS 不写死色值，全部引用 Unity 内置主题变量，深色与浅色主题自动跟随 |
| 字体 | 使用编辑器默认字体与字号，不使用大标题和大号数字 |
| 图标 | 使用编辑器内置图标，包内不自带图标资源 |
| 视图切换 | 用工具栏内的 `ToolbarToggle` 或下拉菜单切换，方式与 CPU 模块切换 Timeline / Hierarchy 一致（Unity 2022.3 的 UI Toolkit 没有 `TabView`） |
| 调用树 | 列名、单位和数字格式与原生 Hierarchy 一致：Total、Self、Calls、GC Alloc、Time ms、Self ms |
| 强调 | “AI 分析”为普通工具栏按钮；严重程度只用小图标或文字颜色表示 |
| 模块曲线 | 由 Unity 绘制带毫秒刻度的堆叠面积图 |

- `Insight.uss` 只负责布局（间距、宽高），不定义视觉风格。
- 界面文案默认英文，与原生 Profiler 一致，中文为可选语言；AI 报告的输出语言单独设置。

Insight 图表的 `CPU Time` 使用与卡顿检测相同的帧耗时，`Stutter` 条目显示当前会话自动检测到的卡顿段，手动抓取的帧不标记。Unity 缺少事后填充图表数据的公开接口，`InsightChartFeed` 集中通过反射写入图表内部数组。目前仅在 Unity 2022.3 验证过。反射失效时图表留空，Insight 详情面板和其他功能仍可使用。

### 设置

Insight 工具栏的齿轮打开 `Preferences/Profiler Insight`。页面分为 Detection、Storage 和 AI。

- Detection 修改立即生效，重建检测基线并清除尚未结束的卡顿段。
- Storage 修改在下次脚本重载或重开编辑器后生效。
- AI 通道、可执行文件路径、模型、Key、超时、报告语言和源码访问开关的修改在下次分析时生效。通道状态在后台查询，HTTP 通道的状态只检查配置。可手动刷新，关闭设置页时取消未完成的查询。

## 卡顿检测

- Fixed 模式在有效帧耗时达到固定阈值时判为卡顿，默认阈值为 50 ms。
- Dynamic 模式默认需要至少 30 个正常帧样本。有效帧耗时达到检测基线的 2.5 倍且严格超过目标帧预算时判为卡顿，默认目标帧率为 60，帧预算为 `1000 / 目标帧率` ms。
- Hybrid 为默认模式，满足 Fixed 或 Dynamic 的条件即判为卡顿。
- 检测基线取最近正常帧有效耗时的中位数，窗口默认最多 120 个正常帧。卡顿帧不进入该窗口。
- 连续卡顿帧合并为一条记录，取有效耗时最大的一帧分析。一段默认最多 300 帧，达到上限立即结束，后续卡顿帧另起一段。
- 监控由会话在编辑器加载时启动，独立于 Insight 面板。帧回调只读取帧耗时，调用树快照延后到编辑器更新中读取，每次更新最多处理一段。
- 在 Editor 的 Play Mode 下录制时，帧耗时、调用树和 GC Alloc 排除主线程顶层的 `EditorLoop`。Profiler 目标为 Edit Mode 时保留该采样。
- 帧分析的基线取目标帧之前最多 120 帧的有效耗时中位数，至少需要 5 帧。自动记录在样本不足时沿用该段检测基线。
- 选取有效耗时最接近中位数的最多 5 帧作为参考，距离相同时优先选择较新的帧。耗时排行以各 Marker 的 Self 时间相对参考基线的增量排序。参考基线取该 Marker 在各可读取参考帧中聚合 Self 时间的中位数，缺少的 Marker 按 0 计。

## 记录列表

- 界面只有一个记录列表和一个帧详情。列表包含录制期间自动检测到的卡顿，以及用户通过工具栏 `Analyze Selected Frame` 按钮手动加入的选中帧。
- 工具栏会话下拉默认选中 `Current Session`，按创建时间从新到旧列出会话及记录数。列表只显示所选会话的记录，手动分析选中帧时会切回当前会话。
- 右键或按 Delete 键删除记录，同时删除其快照与 AI 报告；带 AI 报告的记录删除前确认。
- 两种来源的记录共用快照、帧详情、AI 分析和持久化方式，在列表中通过 `Source` 列区分。
- 不设独立的“选中帧”视图，因为选中帧的调用树与原生 CPU Usage 模块的 Hierarchy 重复。历史记录的调用树来自保存的快照，原帧被 Profiler 缓冲覆盖后仍可查看。
- `Go to Frame` 在峰值帧仍能从 Profiler 缓冲区读取且帧起始时间与记录一致时可用，历史会话也适用。快照缺失或损坏时，详情显示提示。

## 耗时排行与调用树

- 耗时排行默认按“相对正常帧基线的增量”排序，可点击任意列表头改按该列排序，默认显示 10 行，可展开查看全部，默认行数可在设置中修改。10 行只是默认显示数量，不是数据上限。
- 耗时排行同时显示各 Marker 在该帧的 GC 分配量，包含子节点，同名嵌套只计最外层。
- 调用树始终展示完整数据，每一列都可排序，不受排行行数限制。记录列表的每一列同样可排序。
- 发送给 AI 的上下文单独设置条数上限以控制请求大小，与界面显示行数无关。

## AI 分析通道

AI 层通过 `IAIProvider` 接口接入多种通道，分析只在用户点击后发起。

| 通道 | 调用方式 | 费用来源 |
|---|---|---|
| Claude Code CLI | 本机 `claude -p` | CLI 当前登录的账号，通常是 Claude 订阅 |
| Codex CLI | 本机 `codex exec` | CLI 当前登录的账号，通常是 ChatGPT 订阅 |
| DeepSeek API | HTTP，OpenAI 兼容协议，预置 Base URL | API Key 按量计费 |
| OpenAI Compatible API | HTTP，Base URL 由用户填写 | API Key 按量计费 |

### 通道与模型选择

点击 Analyze with AI 或 Re-analyze 后，先选择本次使用的通道、模型和推理档位，再确认发起分析。默认值取自设置，本次选择不写回设置。

- 默认通道为自动选择，按 Claude Code CLI、Codex CLI、DeepSeek API、OpenAI Compatible API 的顺序取第一个可用的。固定通道时只检查该通道。
- 设置页为每个通道分别保存 `Model` 与 `Reasoning Effort`。CLI 的模型选 `Default` 时使用 CLI 自身的默认模型。DeepSeek 的默认模型为 `deepseek-flash`。OpenAI Compatible 的模型初始为 `Not set`。HTTP 通道配置了 Key、有效的 Base URL 和模型后视为可用。
- Claude Code CLI 列出固定别名 `fable`、`opus`、`sonnet`、`haiku`。Codex CLI 通过 `codex debug models` 取得 `visibility` 为 `list` 且不带 Provider 前缀的模型。HTTP 通道通过 `GET {BaseUrl}/models` 读取 `data[].id`。各通道均可选 `Custom…` 手动填写模型。
- 思考等级选 `Default` 时省略该参数，模型目录提供默认等级时显示为 `Default (low)` 等形式。目录提供模型支持的等级时使用模型列表，否则使用通道级选项。
- Claude Code CLI 通过 `--effort` 传递等级，通道选项为 `low`、`medium`、`high`、`xhigh`、`max`。Codex CLI 通过 `-c model_reasoning_effort=` 传递等级，通道选项为 `low`、`medium`、`high`、`xhigh`。
- HTTP 将等级作为请求体的 `reasoning_effort`。DeepSeek 的选项为 `none`、`low`、`high`、`max`，OpenAI Compatible 的选项为 `low`、`medium`、`high`。

### 识别本机 CLI

- 依次查找可执行文件：用户填写的路径、`PATH`、常见安装目录。macOS 上从 Unity Hub 启动的编辑器不继承终端的 `PATH`，因此必须检查常见安装目录。
- 设置页的 CLI 卡片可在 `Advanced` 中填写可执行文件路径。留空时，输入框显示自动找到的路径。填写的路径不可用时，插件回退到自动查找，并在设置页提示实际使用的路径或未找到的结果。
- 用 `claude auth status --json` 和 `codex login status` 判断登录状态。通道状态分为未安装、未登录、可用。
- 插件不读取、不保存、不转发 CLI 的登录凭据。未登录时提示用户在终端执行登录命令，首版不做插件内登录。

### 调用约束

- 同一时间只运行一项分析。CLI 查询与分析请求在后台执行，CLI 的提示词经标准输入传入。分析请求默认超时 300 秒。界面按记录显示进行中或失败状态。取消、域重载和退出会终止正在运行的进程树或中止 HTTP 请求。
- 性能上下文包括峰值帧耗时、基线、卡顿段帧数、GC Alloc、排除的 EditorLoop 耗时、采集截断标记、最多 30 个按 Self 增量排序且包含 GC 分配量的 Marker，以及裁剪后的调用树。
- 调用树最多保留 16 层和 150 个节点。节点 Total 耗时须达到帧耗时的 2% 和 0.5 ms 两者中的较大值。提示词的说明和性能数据共用 20 000 字符预算，超出时减少排行和调用树条目并标记裁剪，源码摘录使用独立预算。
- 提示词说明如何解读 Total、Self、基线差值、等待、GC 分配、调用次数、首次开销与 Editor 采集数据。模型先判断卡顿类型，再沿调用树定位高 Self 或高 Delta 的节点，对照典型帧解释触发原因。结论须引用 Marker 名称和实测值，并标出无法验证的判断。开启源码访问时可结合摘录和只读工具排查工程文件。
- 模型按 JSON Schema 返回 `title`、`severity`、`confidence`、`summary`、`cause`、`solution`、`verification`，开启源码访问时还返回 `codeReferences`。`solution` 包含 1 至 8 项按优先级排列的步骤，验证方法指定复测的 Marker 和预期值。报告经 `JsonUtility` 解析并校验。Claude 经 `.cmd` 或 `.bat` 启动时，Schema 只写进提示词。Codex 通过临时 Schema 文件约束输出。解析或校验失败时显示错误。
- 报告内容默认使用英语，可切换为简体中文。JSON 字段名和枚举值保持英文。
- 报告保存在对应记录的 `{RecordId}.report.pinsight`，与会话索引和快照同目录。重新分析成功后覆盖旧报告。内存模式下报告随记录保留到会话关闭。
- 界面和 Markdown 导出按 Summary、Cause、Code、Solution 排列。总结为空时省略 Summary，使用源码分析时才显示 Code。Code 包含位置、问题及可用的溯源信息。作者、提交、日期和溯源备注由插件存储。Solution 依次列出编号步骤、各位置的修改办法与替换代码，末尾为 Verify。界面可从 Code 和 Solution 跳转到工程文件及对应行。

### 工程源码访问

- 工程源码访问范围是工程根目录内的文本文件。插件的只读源码访问层位于 `Editor/AI/Source/`，不依赖 Unity API。重解析点（如符号链接和 Junction）不可见，以 `.` 开头的文件和目录也不可见，因为可能含有凭据。文本按宽松 UTF-8 解码，文件开头最多 8192 字节用于检查 NUL。默认按 `Assets/`、`Packages/`、`ProjectSettings/`、`Library/PackageCache/` 的顺序搜索，遍历时跳过已知二进制文件。
- 源码访问不设文件大小、操作次数或累计字符上限。模型自行决定调查范围，由请求总超时收尾。单次读取默认返回 500 行，最多返回 2000 行，可从提示的行号继续。每行最多显示 2000 个字符。单次搜索最多返回 100 条，每条最多显示 200 个字符，可缩小路径或细化查询。单次列目录最多返回 1000 项。
- 分析开始时，插件根据耗时排行中形如 `类型.方法()` 的脚本 Marker 查找对应脚本。按文件名依次查找 `Assets/`、`Packages/`、`Library/PackageCache/`，按类型声明查找时只扫描 `Assets/` 和 `Packages/`。文件不超过 400 行且能放入剩余额度时，附上整个文件，每个文件只附一次。其他情况附上最多 150 行方法源码，找不到方法时取前 80 行。摘录合计不超过 40 000 字符，四种通道均可收到这些摘录。
- HTTP 通道（DeepSeek、OpenAI Compatible）通过函数调用请求 `search_code`、`read_file`、`list_directory`。插件执行工具并回传结果。HTTP 请求和工具执行共用总超时，剩余时间不足时要求模型直接写报告。服务端不支持函数调用时退回单次请求，保留自动附上的源码摘录。
- 本机 CLI 仍在临时空目录中运行，结束后清理，且不加载工程内的 `CLAUDE.md` 或 `AGENTS.md`。Claude Code 的 `--add-dir` 指向工程根目录，使用只读工具 `Read`、`Grep`、`Glob`，禁用 Hooks、MCP 和会话保存。Claude 经 `.cmd` 或 `.bat` 启动时不传目录，只使用提示词中的源码摘录。Codex 在临时会话的只读沙箱中用 shell 查看源码，禁用 Hooks、插件和 Web Search。`--ignore-user-config` 会跳过用户配置，默认批准策略会拒绝非交互会话中的命令，因此启用源码访问时追加 `-c approval_policy=never`，并在 Windows 上用 `-c windows.sandbox=<mode>` 沿用用户 Codex 配置中的沙箱实现，读不到有效值时使用 `unelevated`。沙箱禁止写入与联网，Codex 的读取范围由提示词约束。关闭源码访问时，Claude Code 工具和 Codex shell 工具均禁用。
- `Read Project Source` 默认开启，读取到的工程文件内容会发送给所选的 AI 服务商。关闭后，分析只发送性能统计和 Marker 名称。

### 代码溯源

- 报告包含代码位置且开启 `Read Project Source` 和 `Trace Authors` 时，插件从文件目录向上查找最近的 Git 或 SVN 仓库，读取历史后由原通道、模型和推理档位发起一次无工具的 AI 请求。历史由插件读取，以便直接使用本机命令和 SVN 服务器连接。模型根据差异判断谁引入了问题，会跳过只改格式、重命名、移动、合并或批量导入等变更，并结合提交说明识别代提交。
- Git 读取目标行及前后各两行的 blame，从目标行的历史路径和行号向前取最多八次修改的作者、提交人、日期、说明和按行差异。目标行有未提交改动时跳过。SVN 读取相同范围的 blame、文件最多八次修订的作者、日期和说明，以及目标修订和之前最多两次修订的差异。SVN 文件存在本地修改时，证据会注明行号可能有偏差。
- 溯源证据每处最多 16 000 字符，合计最多 60 000 字符，优先缩减差异以保留作者、修订、日期和说明。只接受证据中出现过的修订，修订号和日期取自证据，模型未给作者时回退到该修订的作者。无法判断时只记录原因。
- 历史命令和第二次 AI 请求共用一次独立的分析超时。无证据时跳过第二次请求。无历史、失败或超时时照常保存分析报告，并在相应位置显示原因。取消会取消整次分析。
- `Trace Authors` 默认开启，关闭 `Read Project Source` 后置灰。溯源会将报告中的问题位置、问题描述、附近代码及对应的修订号、作者、Git 提交人、日期、完整提交说明和差异发送给所选 AI 服务商。

### HTTP 请求与凭据

- DeepSeek 的 Base URL 固定为 `https://api.deepseek.com`。OpenAI Compatible 使用填写的 Base URL，只移除末尾的 `/`，不会自动补 `/v1`。
- 分析调用 `POST {BaseUrl}/chat/completions`，请求包含模型、system 和 user 消息、`stream: false` 和 `response_format: {"type":"json_object"}`。HTTP 400 的响应文字提及 `response_format` 时移除该字段重试一次，两次调用共用请求超时。HTTP 400 的响应文字提及 `reasoning_effort` 时直接提示将思考等级改回 `Default`。
- 报告取自 `choices[0].message.content`。`finish_reason` 为 `length` 时提示输出被截断。
- 在设置页的 `Advanced` 折叠中填写环境变量名后，Key 取自该变量。变量未设置或为空时提示缺少配置。未填写变量名时读取本机 `EditorPrefs`，可在设置页清除保存的 Key。
- Key 通过 `Authorization: Bearer` 发送，避免进入提示词、工程文件、日志和导出报告。HTTP 错误只显示状态码及本地提示。

### 首版不做

- 插件内登录。
- 流式输出。
