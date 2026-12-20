# 路线图

v0.1.0 的目标是打通“发现卡顿、查看帧证据、按需 AI 分析”的完整流程。设计细节见 [Architecture.md](Architecture.md)。

## 进度

| 阶段 | 内容 | 验收标准 | 状态 |
|---|---|---|---|
| 初始化 | Unity 工程、Editor 包骨架、测试场景、文档与许可 | Unity 2022.3 导入通过 | 已完成 |
| M0 | 界面预览：Insight 模块挂入 Profiler 窗口，用假数据驱动主界面 | 观感与原生 Profiler 一致并定稿 | 已完成 |
| M1 | Profiler 适配层：读取选中帧，手动分析使用真实数据 | Analyze Selected Frame 显示真实的调用树、帧耗时与基线 | 已完成 |
| M2 | 实时帧采集、卡顿检测与连续帧合并 | 录制时列表自动出现卡顿记录 | 已完成 |
| M3 | 界面全部切到真实数据 | Go to Frame 可用，假数据只留在测试中 | 已完成 |
| M4 | 多帧基线对比与二进制持久化 | 耗时排行的增量可信，重开 Unity 后记录仍在 | 已完成 |
| M5 | AI 分析：本机 CLI 订阅通道与 API 通道 | 选帧后生成报告，并根据 Git 或 SVN 历史溯源到问题引入者 | 进行中 |
| M6 | 真机与性能验收 | Editor、Android、iOS 验证通过，插件自身开销达标 | 未开始 |
| 发布 | 首个预发布版本 v0.1.0 | 包可通过 Git URL 安装 | 未开始 |

状态取值为“未开始”“进行中”“已完成”，每完成一个阶段更新此表。

## 待验证

- 真机连接下验证 Insight 图表的帧耗时与卡顿标记（M1，图表已接入帧数据）
- 真机 Development Build 连接下的帧读取与卡顿检测（M1–M2 仅在 Editor 下验证）
- 真实项目下卡顿快照的典型体积（单个快照的节点上限为 20000）
- DeepSeek 与 OpenAI 兼容通道的真实调用（模型名以 `/models` 接口为准，JSON 输出用 `response_format`，思考等级用 `reasoning_effort`，尚未用真实 Key 验证）
- Claude Code CLI 的真实分析调用与 `--effort`（已验证登录状态查询）
- 读取源码的真实调用：Claude Code 的目录访问限制、Codex 是否按提示词只读工程目录、DeepSeek 与 OpenAI 兼容通道的函数调用循环

## 已验证

- Codex CLI 的真实分析调用与思考等级参数（`gpt-6.2-sol`、`-c model_reasoning_effort=high`、中文报告）
- Codex CLI 在 Windows 只读沙箱中能执行读取命令，写入命令会被拦截（已验证 `elevated` 和 `unelevated` 两种沙箱实现）。
- Codex CLI 带源码访问的真实分析：未附源码摘录时能自行读取工程脚本，并在报告中给出代码位置

## v0.1.0 之后

- MCP Server
- 周期性卡顿分析
- 多版本性能回归对比
