# Profiler Insight

Profiler Insight 是面向 Unity Profiler 的 Editor-only 插件，目标是在录制时自动检测并记录卡顿，让用户选定帧后按需发起 AI 分析。

当前仅提供可导入的 Unity 工程与 UPM 包骨架，功能尚未实现，也尚未发布版本。

## 环境

使用 Unity 2022.3.76f1 打开仓库根目录。测试场景位于 `Assets/Scenes/ProfilerTest.unity`。

## 通过 UPM 引入

在 Unity Package Manager 中选择 “Add package from git URL...”，输入以下地址。

```
https://github.com/tsuixl/UnityProfilerInsight.git?path=/Packages/com.tsui.profiler-insight
```

## 文档

- [架构](Docs/Architecture.md)
- [路线图](Docs/Roadmap.md)

## 许可

[MIT](LICENSE) © 2026 tsuixl
