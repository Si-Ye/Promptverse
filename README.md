<p align="center">
  <img src="docs/images/logo.png" width="86" height="86" alt="Promptverse 猫咪图标">
</p>
<h1 align="center">Promptverse · 提示万物</h1>
<p align="center">在 Windows 输入框里，让下一句话出现在光标旁边。</p>
<p align="center">
  <a href="https://github.com/Si-Ye/Promptverse/releases/tag/v0.7.0-beta.2"><strong>下载 Beta.2</strong></a> ·
  <a href="docs/getting-started.md">图解入门</a> ·
  <a href="docs/privacy.md">隐私与本地数据</a> ·
  <a href="docs/troubleshooting.md">排查问题</a> ·
  <a href="docs/README.md">全部文档</a>
</p>

在记事本、网页表单或 Codex 草稿里停一下，Promptverse 会尝试用灰字续写。按 <kbd>Tab</kbd> 收一部分，按反引号键收下可见余文，按 <kbd>Esc</kbd> 放弃。继续输入时，建议会跟着正文更新。

> **开发暂停 · 2026-12-30**　当前分支保存 Beta.3 第二阶段候选 b4（[代码快照 0a5f2cf](https://github.com/Si-Ye/Promptverse/commit/0a5f2cfe13d8f87be6a6bba7a3c0bb2a4fd9e6cf)）。独立验收未通过，仍有敏感字段漏判和按键错投风险。请勿用开发版处理账号、验证码或私人资料。下方下载和实测数据属于已公开的 Beta.2。
>
> **换电脑或接手开发**　请使用 `Si-Ye/Promptverse提示万物` 分支。先看[迁移与恢复](https://github.com/Si-Ye/Promptverse/blob/Si-Ye/Promptverse%E6%8F%90%E7%A4%BA%E4%B8%87%E7%89%A9/docs/migration.md)，再读[开发进度、证据和未通过项](https://github.com/Si-Ye/Promptverse/blob/Si-Ye/Promptverse%E6%8F%90%E7%A4%BA%E4%B8%87%E7%89%A9/docs/development-status.md)。默认分支与此快照不同。
>
> **第一次接手项目？** 在源码目录双击 `docs/handbook.html`，从一次 Tab 跟到实际代码。网页内含 VS Code 和 Cline 操作步骤、可搜索的文件地图与练习。[在 GitHub 查看手册文件](https://github.com/Si-Ye/Promptverse/blob/Si-Ye/Promptverse%E6%8F%90%E7%A4%BA%E4%B8%87%E7%89%A9/docs/handbook.html) 后点 Download raw file，再用浏览器打开。手册无需启动程序或配置模型。

![灰字采纳示意。输入“周末天气不错”后，首次 Tab 将“，我”写成正文，余下“打算去公园。”仍是灰字。](docs/images/ghost-text.svg)

*图为逐词采纳示意。后面的设置图来自本版 WPF 界面和示例配置。实际建议由输入内容和模型共同决定。*

## 下载 Windows 版

**0.7.0-beta.2 是测试版。** 已装旧版的用户请先从托盘正常退出。只下载符合电脑架构的一种包。可在 Windows「设置 → 系统 → 系统信息 → 系统类型」查看架构。

| 电脑类型 | 安装版，适合日常使用 | 便携版，适合先试一试 |
| --- | --- | --- |
| 64 位 Intel / AMD | [下载 x64 安装程序](https://github.com/Si-Ye/Promptverse/releases/download/v0.7.0-beta.2/Promptverse-0.7.0-beta.2-win-x64-setup.exe) | [下载 x64 ZIP](https://github.com/Si-Ye/Promptverse/releases/download/v0.7.0-beta.2/Promptverse-0.7.0-beta.2-win-x64-portable.zip) |
| Windows on ARM，例如骁龙电脑 | [下载 ARM64 安装程序](https://github.com/Si-Ye/Promptverse/releases/download/v0.7.0-beta.2/Promptverse-0.7.0-beta.2-win-arm64-setup.exe) | [下载 ARM64 ZIP](https://github.com/Si-Ye/Promptverse/releases/download/v0.7.0-beta.2/Promptverse-0.7.0-beta.2-win-arm64-portable.zip) |

- 两种包均含 .NET 10 桌面运行时和对应架构的 VC 运行库。建议使用 Windows 11。目标 API 从 Windows 10 2004 起，具体兼容范围见 [.NET 10 支持列表](https://github.com/dotnet/core/blob/main/release-notes/10.0/supported-os.md)。
- 程序名仍是 **`Cotabby.exe`**。安装版按当前用户安装。便携版需要完整解压，移动程序目录不会自动迁移模型和设置。
- 包内没有模型。可选本地 GGUF 模型，下载一次后离线补全。小模型 Nano 约 0.63 GB，Mini 约 1.27 GB。也可以自行配置兼容 OpenAI 的服务。
- 本版未做代码签名。[发布页](https://github.com/Si-Ye/Promptverse/releases/tag/v0.7.0-beta.2)提供源码与 [SHA256SUMS.txt](https://github.com/Si-Ye/Promptverse/releases/download/v0.7.0-beta.2/SHA256SUMS.txt)。[如何校验文件与升级](docs/getting-started.md#升级与校验)。

## 第一次用，怎样看到中文灰字

1. **启动并加载模型。** 打开开始菜单里的 Promptverse，或运行解压目录中的 `Cotabby.exe`。向导显示“欢迎使用 Cotabby”属正常现象。可在「引擎与模型」下载或选择本地模型，等待状态就绪。
2. **选择写作语言。** 在「写作 → 个人资料 → 写作语言」加入 `Simplified Chinese`。需要中英混写时保留 `English`。「外观 → 界面语言」只决定菜单和设置页的语言。
3. **确认开关。** 在首页打开 Promptverse。用微软拼音在空白记事本里输入「明天早上我们一起」，选词上屏后停一下。拼音仍在组词时，程序会等待。
4. **先试一次 Tab。** 如果剩余内容也合适，再按反引号键。建议偏长时，在「写作 → 长度」选「短」。想边生成边看，在「外观 → 显示」打开「生成时显示建议」。

> 如果处理的是工作资料，建议在输入前先看[隐私设置](docs/privacy.md)。默认引擎在本机运行。应用上下文和屏幕上下文默认开启，剪贴板上下文和输入历史默认关闭。改用远程端点时，已启用的上下文可能随正文发出。

| 选模型 | 调长短和采纳方式 |
| --- | --- |
| [![引擎与模型。可下载 Mini、Nano、Base、Pro，也可添加已有 GGUF。](docs/images/settings-engine.png)](docs/images/settings-engine.png) | [![写作。四档长度、自定义范围、逐词和短语模式。](docs/images/settings-writing.png)](docs/images/settings-writing.png) |

## 灰字怎么用

| 你想做什么 | 默认操作 | 会发生什么 |
| --- | --- | --- |
| 只收前面一部分 | <kbd>Tab</kbd> | 按词或短语写入，留下能继续采纳的部分 |
| 收下眼前整段 | <kbd>&#96;</kbd>，一般在数字 1 左边 | 写入当前确实可见的内容，隐藏尾文不随之写入 |
| 这次不用 | <kbd>Esc</kbd> | 灰字消失，已输入正文保留 |
| 自己接着写 | 继续输入 | 匹配的部分随输入前移，不匹配时撤下旧建议 |
| 暂时停用 | 右击托盘图标 | 暂停或关闭补全。全局开关快捷键默认未绑定 |
| 避开某个应用 | 「应用」或「快捷键 → 应用专属快捷键」 | 可禁用整款应用，也可只改按键，避免和缩进或导航冲突 |

**中文长度**按完整汉字计，英文按词计，中英混写时相加。四档分别是极短 2–4、短 4–7、中等 7–12、长 12–20 字/词。多行共用一个上限。受窗口宽度、标点和模型停句影响，有时会更短。

**显示位置**推荐先用「自动」。行内空间不足时，可能只显示一段，也可能改到下方卡片。输入框滚出视野、光标位置不可信或目标发生变化时，程序会撤下建议。没有可采纳内容时，Tab 交给原应用。

还支持 `:wave` 表情搜索、行内计算与换算、拼写纠正、按供电状态切换本地模型。详见[用法与设置](docs/getting-started.md)。

## Beta.2 改了什么

- **中文上屏**　改进网页自动清空、多行文本区末尾空行、拼音隔音符、退格重选和 Codex 空草稿的识别。模型还在加载时，原输入依然有效才会补发一次。
- **流式显示**　第一次显示后合并等待中的增量。最终结果确认同一段文字时平滑接续，结果撤回或冲突时停止采纳。
- **按键与写入**　切换页面或编辑框后重新确认目标。修复记事本长句相邻字符换序、部分采纳时余文过早消失等问题。
- **长度和标点**　连同标点一起采纳时，中文前导逗号可和第一个词一起写入。行尾未显示的换行留在建议之外。

![记事本上屏至首条有效文字的中位数，短建议 478.5 降至 277.5 毫秒，长流式 273 降至 234.5 毫秒。](docs/images/latency.svg)

这是同一台 x64 电脑、微软拼音和本地 Nano 模型的实测。每档预热后测 6 句，12 句都有有效显示。不同设备和负载会影响速度。**另一次 Vulkan 压力对照有 9/24 次超时**，显卡繁忙时仍可能很慢或没有建议。[查看原始数值和兼容边界](docs/validation-0.7.0-beta.2.md)。

## 兼容性与反馈

Beta.2 已在 Windows 记事本、Chrome、Edge 和 Codex 桌面版的指定输入框实测。该版的验证范围不含 Word、VS Code、多屏跨 DPI 和部分自绘编辑器。程序会避开已识别的密码框、只读框、有选区的字段和无法定位的输入框。普通文本框也可能要求输入秘密，自动识别不保证完整。处理敏感信息前，请暂停补全或禁用相应应用。

- [没有灰字、位置偏移、Tab 不生效](docs/troubleshooting.md)
- [模型、日志、输入记录存在哪里](docs/privacy.md)
- [隔离配置与命令行](docs/isolated-profile.md)
- [发布说明](docs/release-notes-0.7.0-beta.2.md) · [反馈问题](https://github.com/Si-Ye/Promptverse/issues/new)

反馈时请提供版本、架构、应用、输入法、缩放比例和能复现的**虚构例句**。不要上传凭据、真实聊天、完整配置或私人文档。

## 开发与来源

解决方案为 `Cotabby.sln`。使用匹配的 .NET 10 SDK。先按[构建与测试指南](docs/build-and-test.md)跑一条不操作桌面的测试，再考虑修改。源码中的 `Cotabby` 沿用原项目标识，当前开发方向由分支和提交确定，版本号仍为 `0.7.0-beta.2`。

本项目沿用 [Cotabby Windows](https://github.com/Msde-7/cotabby-windows) 和 [Cotabby macOS](https://github.com/FuJacob/cotabby) 的代码和设计。感谢 FuJacob、jam-cai、akramj13、Windows 移植版和社区贡献者，以及 llama.cpp、LLamaSharp、H.NotifyIcon、SymSpell、gemoji、Windows 拼写检查和 .NET/WPF 生态。

代码使用 [AGPL-3.0](LICENSE)。[第三方声明](THIRD_PARTY_LICENSES.md)和[来源清单](licenses/SOURCES.md)随包提供。模型权重不随软件分发，使用前请查看对应模型的授权。
