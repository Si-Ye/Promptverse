# 随包授权来源

| 文件 | 适用组件 | 可核验来源 |
| --- | --- | --- |
| [Gemoji-MIT.txt](Gemoji-MIT.txt) | 嵌入 Core 的 gemoji 表情数据 | 与源码 `src/Cotabby.Core/Resources/Emoji/Gemoji-MIT.txt` 字节一致 |
| [LLamaSharp-MIT.txt](LLamaSharp-MIT.txt) | LLamaSharp 0.27.0 | [固定标签许可证](https://github.com/SciSharp/LLamaSharp/blob/v0.27.0/LICENSE) |
| [llama.cpp-MIT.txt](llama.cpp-MIT.txt) | CPU/Vulkan 原生后端 0.27.0 | [公开 NuGet 包](https://www.nuget.org/packages/LLamaSharp.Backend.Cpu/0.27.0) 的 MIT 声明与 nuspec 中的 llama.cpp Authors 版权通知；MIT 正文保持一致 |
| [H.NotifyIcon-MIT.txt](H.NotifyIcon-MIT.txt) | H.NotifyIcon 与 H.NotifyIcon.Wpf 2.2.0 | [NuGet 对应源码提交](https://github.com/HavenDV/H.NotifyIcon/blob/8773b98709886dbd766c3baac2dfa086a7b835ee/LICENSE.md) |
| [Microsoft-VC-Runtime.txt](Microsoft-VC-Runtime.txt) | 应用目录内的 VC 运行库 | Visual Studio 的可再发行目录及 Microsoft 部署文档 |

构建时还会从**实际使用的** .NET 与 Windows Desktop runtime NuGet 包复制 LICENSE 和可用的 THIRD-PARTY-NOTICES，文件名带包 ID 与补丁版本；从实际 NSIS 安装目录复制 `NSIS-COPYING.txt`。这些文件在分发包的 `licenses` 目录可直接打开。字典原始通知为 `licenses/Spelling-NOTICE.md`，该目录还包含逐语言通知和 AGPL 文本；源码位置保留在原通知中。

模型不装入安装包或便携包。下载模型时，其原仓库许可证继续适用。测试使用固定版本公开 Nano 模型，模型文件不进入 Git 或发布资产。
