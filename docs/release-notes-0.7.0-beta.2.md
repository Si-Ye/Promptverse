# Promptverse 0.7.0-beta.2 发布说明

[下载四种 Windows 程序包](https://github.com/Si-Ye/Promptverse/releases/tag/v0.7.0-beta.2) · [查看改动](https://github.com/Si-Ye/Promptverse/compare/v0.7.0-beta.1...v0.7.0-beta.2) · [本版验证范围](validation-0.7.0-beta.2.md)

**这是一版面向中文输入的预发布。** 核心改动集中在三个时刻。拼音上屏后能否尽快显示，建议增长时能否连续阅读，按采纳键后写进去的内容是否正好符合眼前所见。

![示例。按 Tab 收“，我”，其余文字继续以灰字显示。](images/ghost-text.svg)

## 升级后可以试的五件事

1. **把光标放到新的空行。** 在 Chrome 多行框的第一行后按回车，再用拼音输入“我们”。程序会核对网页实际值与光标，处理浏览器多报的最后一个换行。真正存在的空行不会被删掉。
2. **在同一框里开始下一条消息。** 页面清空编辑器但没有移走焦点时，程序会核对新的拼音和上屏结果。旧消息和控件标签不应混入下一条正文。
3. **等第一小段灰字。** 打开「外观 → 生成时显示建议」。第一段有效内容先出现，后续更新合并等待中的增量。模型确认前文时保持显示，改写或撤回时停用旧建议。
4. **试 Tab、反引号和撤销。** 采纳前再核实文档、输入框、选区、正文和光标。记事本中符合条件的单行短文本采用一次可撤销编辑，写入后再读回。修复了长句相邻字符错序、连按带入另一窗口和逗号后余文消失的问题。
5. **试四种建议长度。** 从「写作」或托盘切换。中文按完整汉字、英文按词计，四档上限为 4、7、12、20，标点和多行按同一套规则处理。

本地模型尚在载入时，程序会保留必要的核对信息。就绪后确认还是同一输入目标、正文未变且允许补全，才补发最后一次有效输入。暂停、切焦和新输入会让过期内容失效。

## 选择安装包

| 系统 | 安装程序 | 便携压缩包 |
| --- | --- | --- |
| x64 | [setup.exe](https://github.com/Si-Ye/Promptverse/releases/download/v0.7.0-beta.2/Promptverse-0.7.0-beta.2-win-x64-setup.exe) | [portable.zip](https://github.com/Si-Ye/Promptverse/releases/download/v0.7.0-beta.2/Promptverse-0.7.0-beta.2-win-x64-portable.zip) |
| ARM64 | [setup.exe](https://github.com/Si-Ye/Promptverse/releases/download/v0.7.0-beta.2/Promptverse-0.7.0-beta.2-win-arm64-setup.exe) | [portable.zip](https://github.com/Si-Ye/Promptverse/releases/download/v0.7.0-beta.2/Promptverse-0.7.0-beta.2-win-arm64-portable.zip) |

程序未签名。下载后先核对 [SHA256SUMS.txt](https://github.com/Si-Ye/Promptverse/releases/download/v0.7.0-beta.2/SHA256SUMS.txt)。退出旧版再更新，保留原来的配置和模型。便携版完整解压到新文件夹，启动 `Cotabby.exe`。[升级、回退与校验示例](getting-started.md#升级与校验)。

## 已知限制

- 真实输入路径覆盖 x64 记事本、Chrome、Codex 和 Edge 的指定控件。ARM64 的验证以该架构原生 CI 日志为准，没有同规模桌面交互测试。
- 另一组显卡高负载试验有 9/24 次生成超时。短时失焦、慢速辅助功能接口或宿主不提供准确光标时，程序可能撤下建议。
- 本地模型刚开始加载时立即退出，曾观察到资源释放超时日志。可等模型就绪再退出。
- 安装包和 ZIP 自带运行时，不含 GGUF 权重。场景模式与场景切换快捷键尚未加入。

[返回文档目录](README.md) · [隐私设置](privacy.md) · [问题排查](troubleshooting.md)
