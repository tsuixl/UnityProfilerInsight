# 架构（规划）

当前仅有 Editor-only UPM 包骨架。插件计划以原生 Profiler 模块（`ProfilerModule`）集成到 Unity Profiler 窗口。数据来自 Editor Play Mode 或 Unity Profiler 连接的 Development Build，无需在 Player 中集成插件代码。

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
- Storage 保存结果与配置
- Settings 管理编辑器设置
- UI 提供 Profiler 模块与详情视图
- Resources 存放编辑器资源

后续如需独立 MCP 服务端，放在仓库根目录下的 `Tools/MCPServer/`。
