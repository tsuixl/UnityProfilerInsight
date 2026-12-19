# 开发约定

- 沟通与文档使用中文，代码标识符使用英文。
- 目标环境为 Unity 2022.3.76f1。插件仅在 Editor 中运行，主程序集为 `Tsui.ProfilerInsight.Editor`，不得引入运行时依赖。
- 包代码放在 `Packages/com.tsui.profiler-insight/`，`Assets/` 仅用于测试场景与示例。
- `Assets/` 和包内由 Unity 导入的文件及目录须保留有效的 `.meta`，GUID 须唯一。`Documentation~/` 除外。
- 文本文件统一使用 UTF-8 无 BOM 和 LF。
- 不提交录制文件（`.raw`、`.data`、`.snap`）、凭据、本地 AI 配置与个人路径。
