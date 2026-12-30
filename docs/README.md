# 提示万物 · 文档导航

**开发暂停**　Beta.3 第二阶段候选 b4 仍未通过独立验收。下面的下载、用户指南和发布验证保留 Beta.2 的口径。

**迁移或接手源码**　先看[迁移与恢复](https://github.com/Si-Ye/Promptverse/blob/Si-Ye/Promptverse%E6%8F%90%E7%A4%BA%E4%B8%87%E7%89%A9/docs/migration.md)，确认开发分支和代码快照，再看[开发状态与未通过项](https://github.com/Si-Ye/Promptverse/blob/Si-Ye/Promptverse%E6%8F%90%E7%A4%BA%E4%B8%87%E7%89%A9/docs/development-status.md)。源码中也可以双击 `docs/handbook.html` 阅读开发手册，包含文件地图及 VS Code、Cline 练习。

**第一次使用**　[选版本、下载和安装](../README.md) → [第一次中文补全](getting-started.md) → [按需要调整上下文](privacy.md)。

| 我现在想做什么 | 入口 |
| --- | --- |
| 在空白记事本里试一次，了解 Tab、反引号和 Esc | [图解入门](getting-started.md#第一次中文补全) |
| 调整灰字位置、字体、颜色和长短 | [外观和写作](getting-started.md#外观和写作) |
| 添加本地模型或设置端点 | [模型和计算方式](getting-started.md#模型和计算方式) |
| 查设置文件、记录和剪贴板的用途 | [隐私与本地数据](privacy.md) |
| 不影响日常配置，单独试用新版本 | [独立配置与退出](isolated-profile.md) |
| 安装失败、中文不触发、滚动残留、采纳异常 | [按现象排查](troubleshooting.md) |
| 查看本版变化、升级和回退 | [Beta.2 发布说明](release-notes-0.7.0-beta.2.md) |
| 判断某个应用、架构或负载是否测过 | [实测方法和结果](validation-0.7.0-beta.2.md) |
| 从源代码构建、验证、打包 | [开发与发布](build-and-test.md) |

### 名称对照

Promptverse 是项目名，中文名为“提示万物”。当前程序文件、默认数据目录、欢迎向导及部分模型仍沿用 Cotabby 名称。排查问题时任务管理器里显示的进程名是 `Cotabby.exe`。

### 历史资料

[Beta.1 发布说明](https://github.com/Si-Ye/Promptverse/blob/v0.7.0-beta.1/docs/release-notes-0.7.0-beta.1.md)和[早期 Codex 中文输入调查](https://github.com/Si-Ye/Promptverse/blob/v0.7.0-beta.1/docs/codex-chinese-completion-findings.md)保留了旧版行为。当前结果以本版实测页为准。

本文档中的设置图使用独立配置离屏渲染，目的是展示操作位置。示例启用了中英文写作和流式显示，关闭了额外上下文。你原有的选择可能不同。
