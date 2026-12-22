# 开发交接与验证边界

2026-12-22 · [回到项目说明](../README.md) · [构建与测试](build-and-test.md) · [离线开发手册](handbook.html)

接手时请在当前分支新建自己的开发分支。第一次练习只跑 Core 测试即可。手册在本地双击打开，GitHub 文件页可先用 Download raw file 下载。当前分支存在敏感输入漏判，不能用作日常生产版本。

## 哪一份是最新进度

| 对象 | 标识与含义 |
| --- | --- |
| 公开预发布版 | [v0.7.0-beta.2](https://github.com/Si-Ye/Promptverse/releases/tag/v0.7.0-beta.2) 对应 `f79baa095105cd45bfc6cce8d1e14601a0dd5896`，现有安装包和 Beta.2 图解基于这个版本 |
| 交接分支 | `Si-Ye/Promptverse提示万物`。开发目标为 Beta.3，项目文件仍写 Beta.2，不能只靠程序版本号辨别 |
| 代码快照 | [e549d12](https://github.com/Si-Ye/Promptverse/commit/e549d121016cd624a35c82d5ee40c53120fa125d) 保留候选 Q 的 62 项修改和 14 个新增文件，后续文档提交不改产品行为 |
| 独立验收 | 第一阶段 J 已通过。第二阶段 Q 第五次独立验收仍失败，四轮返修已用尽。第三阶段至第七阶段未启动。未创建 Beta.3 标签或发行包 |

```powershell
git status --short --branch
git log -3 --oneline --decorate
git diff --stat v0.7.0-beta.2 e549d12 -- src tests
```

## 从现象定位代码

| 现象或变更 | 先读实现 | 再读测试 |
| --- | --- | --- |
| 灰字偏高、字号不合适 | [微调范围](../src/Cotabby.App/Settings/GhostAlignment.cs)、[设置控件](../src/Cotabby.App/UI/Settings/Panes/AlignmentCard.cs)、[实际窗口](../src/Cotabby.App/Overlay/GhostOverlayWindow.xaml.cs) | [主机缩放](../tests/Cotabby.Core.Tests/Overlay/Font/HostZoomLadderTests.cs)、[设置迁移](../tests/Cotabby.Inference.Tests/SettingsStoreTests.cs) |
| 不显示、读到错误控件 | [焦点捕获](../src/Cotabby.Win32/Focus/UiaFocusTracker.cs)、[能力判断](../src/Cotabby.Core/Focus/EditorCapabilities.cs)、[分类计数](../src/Cotabby.Core/Focus/InputDiagnostics.cs) | [可编辑性](../tests/Cotabby.Inference.Tests/UiaEditableFieldTests.cs)、[诊断链路](../tests/Cotabby.Core.Tests/Suggestions/InputDiagnosticTests.cs) |
| 切换窗口、焦点离开又返回 | [按键与焦点](../src/Cotabby.Core/Suggestions/SuggestionCoordinator.Input.cs)、[采纳时重读](../src/Cotabby.Core/Suggestions/SuggestionCoordinator.Acceptance.cs)、[前台目标](../src/Cotabby.Win32/Insertion/ForegroundTarget.cs) | [窗口绑定](../tests/Cotabby.Core.Tests/Suggestions/SuggestionCoordinatorWindowBindingTests.cs)、[切换边界](../tests/Cotabby.Core.Tests/Suggestions/SuggestionCoordinatorHandoffTests.cs) |
| 长文本、剪贴板和多行 | [写入器](../src/Cotabby.Win32/Insertion/SendInputTextInserter.cs)、[设置](../src/Cotabby.App/UI/Settings/Panes/AdvancedPane.cs) | [剪贴板写入策略](../tests/Cotabby.Inference.Tests/ClipboardInsertionPolicyTests.cs) |
| 机密输入漏判或误拦 | [早期保护](../src/Cotabby.Core/Focus/SecureFieldDetector.cs)、[单行凭据](../src/Cotabby.Core/Focus/CredentialFieldDetector.cs)、[可用性](../src/Cotabby.Core/Suggestions/SuggestionAvailability.cs)、[引擎路由](../src/Cotabby.Core/Suggestions/SuggestionEngineRouter.cs) | [安全回归](../tests/Cotabby.Core.Tests/Suggestions/SuggestionCoordinatorSafetyTests.cs)、[模拟宿主](../tests/Cotabby.Core.Tests/Suggestions/CoordinatorHarness.cs) |

## 为什么不能发布

第一阶段在指定 x64 单屏 125% 环境下，有 44/44 个基线观测在 ±1 物理像素内。浏览器缩放不同于更换系统 DPI，不能外推到多屏。开发版增加全局和按应用的行内对齐微调。第二阶段覆盖焦点、遮挡、读写目标、键的归属、诊断和剪贴板策略。切换目标、PID 等分项的通过不能代替整个阶段的安全验收。

Q 在设备验证、身份核验、分栏凭据三个合成反例上，分别组合两类宿主快照和两类引擎设置，12/12 次出现了不该发生的请求、显示与模拟写入。测试使用内存引擎，未访问真实端点，不能据此声称发生了真实外发。也不能据此断言其他版本没有同类风险。**验证时必须分别记录是否读取正文、是否请求、是否显示、是否写入、原键是否被退回。** 仅在显示前藏起灰字不足以证明前面的读取和请求安全。

收尾复核使用 .NET SDK 10.0.404 和 Windows x64，单独输出到仓库外。Release 解决方案构建 0 警告、0 错误。Core 3,317 项通过，Inference 与 Windows 组 583 项通过，包含 4 项真实本地模型测试。真实剪贴板测试按条件跳过，另有 1 项会显示 WPF 窗口的界面语言测试未运行。此处是收尾检查，不替代原独立验收。详细原始记录由维护者在仓库外保留。

## 后续从哪里起步

1. **先读清楚两道判断。** 捕获阶段的保护检查发生在取正文前。后续可用性检查使用已构造的快照。优先用合成字段构造反例和普通易混对照，不采集真实输入。
2. **先证明信号有用。** 标签关联、角色和明确分组可能补充用途信息。缺失、错误、过期和冲突单列。标签或说明也可能带有用户内容，不能扫描整窗文字。保留密码、受保护、只读、禁用、无可信进程等限制。
3. **研究与产品分开。** 字符分类和两个量化语义编码器只做过隔离研究。降低漏判伴随普通误拦或拒判增加，尚无方案达到接入条件。仓库无需安装这些研究依赖。
4. **继续前重新确定边界。** 先设计新的独立验收与普通可用性对照，保留旧反例和原安全标准。完成全阶段验收前不推进后续质量、引擎、稳定性、性能和发布工作。没有授权时，勿让自动化工具操作真实键盘、焦点或剪贴板。
