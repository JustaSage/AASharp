# AA# 许可与复用

**独立取用源码时看文件，下载 Windows 安装包时看合并程序。** AA# 的权利人对自己有权处分的原创部分采用 [CC0 1.0 Universal](notices/CC0-1.0.txt)。Windows 单文件程序和 MaaGuiBridge.dll 整体继续按 [GNU AGPL 第 3 版](notices/MAA-AGPL-3.0.txt)分发。第三方组件保留各自的条款。

## 如何选择

单文件 CLI 从 preview.10 起可用 `aa# examples --export` 离线提取独立示例。ZIP 内的 `REUSE.toml` 仅覆盖这份示例的源码、项目、文档和测试。三份历史双授权源文件仍可选择 AGPL，随附许可正文保留各自条款。完整程序的对应源码仍需另取。

- 在[逐文件清单](../../REUSE.toml)里查路径。标为 `CC0-1.0` 的文件可按 CC0 复制、修改、商用和再分发。标为 `CC0-1.0 OR AGPL-3.0-only` 的文件可任选一项。此前已授予的许可继续有效。
- AA# 对下述混合文件中可单独识别、由 AA# 权利人创作且有权单独授权的贡献也适用 CC0。这个声明不扩大上游授权。整份文件仍按清单所列条款处理。需要可直接提取的文件时，运行 `python tools/check_licenses.py --list-cc0`。
- [独立示例](../../tests/standalone/README.md)包含账号显示名校验、批量预览检查、每日时间线推演、分批执行的回执核对、单次确认、资源更新判断和窗口文字格式化。它只用 .NET 基础类库，不需要 MAA、游戏数据或 Windows 桌面。
- [CC0 正文第 2 至 4 节](https://creativecommons.org/publicdomain/zero/1.0/legalcode.en)规定了权利放弃、无法放弃时的许可和例外。声明只及于权利人拥有且可处分的权利，不授予商标或专利权，也不保证第三方权利状况。链接指向的材料各有许可。

## 文件范围

下文的 `cli/`、`scripts/`、`bridge/`、`references/` 相对 `maa-arknights-assistant/`。其他路径相对仓库根目录。[审计记录](../../docs/licensing-audit.md)说明了来源、拆分依据和核验方法。

| 可以按 CC0 取用的部分 | 范围 |
| --- | --- |
| 文档、安装与发布 | README、安装和构建说明、开发计划、Skill、Agent 配置、手册、入口脚本、打包脚本、检查工具、原创建议和示例 |
| CLI、MCP 和历史 Python 工具 | 命令、模拟器管理、安装、任务、诊断和账号识别实现，另列的 MAA 任务数据除外 |
| Windows 宿主 | `StartupHook.cs`、`MaaHost.cs`、`HostPage.xaml`、`PageController.cs`、`GuideFlow.cs`、`ResourcePanel.cs`、`ResourceWatch.cs`、`WindowLabels.cs`、项目文件和启动脚本 |
| 独立观测组件与测试 | `bridge/service/` 的原创代码、安装描述与测试，`tests/` 中的测试源码、模拟宿主、实机记录和构建配置 |
| 官网 | AA# 原创文字、标记、样式、脚本、图标、键帽图中可授权的权利、历史安装说明与脚本。下列三枚品牌图形除外 |

### 完整文件仍按 AGPL-3.0-only 分发

[MAA v6.23.3 的包声明](https://github.com/MaaAssistantArknights/MaaAssistantArknights/blob/v6.23.3/LICENSE.spdx)为 `AGPL-3.0-only`。其中 `DataLicense` 针对 SPDX 文档数据。下列文件含上游适配数据，或直接依赖该版本的内部实现。对这些紧密适配的完整文件，项目保留原 AGPL 授权。

| 路径 | 范围和原因 |
| --- | --- |
| [cli/MaaAccountLayout.json](../cli/MaaAccountLayout.json) | MAA 登录、界面切换与地区服任务表的模板名、搜索区域和覆盖规则，经 AA# 选择、调整及补充。C# 和 Python 共用。模板图片随 MAA 提供。 |
| [bridge/windows/Announcements.cs](../bridge/windows/Announcements.cs) | 公告视图模型、原生对话框的控件层级及双向绑定 |
| [bridge/windows/Connection.cs](../bridge/windows/Connection.cs) | 连接设置、MuMu 增强模型及其属性写入和通知次序 |
| [bridge/windows/HostPage.cs](../bridge/windows/HostPage.cs) | 主窗口页面列表、设置页位置及 Stylet 视图挂接 |
| [bridge/windows/MaaGuiAdapter.cs](../bridge/windows/MaaGuiAdapter.cs) | MAA 窗口和托盘绑定、内部任务队列、[运行状态事件](https://github.com/MaaAssistantArknights/MaaAssistantArknights/blob/v6.23.3/src/MaaWpfGui/States/RunningState.cs#L460-L465)、配置字段、MaaCore 取图与回调 |
| [bridge/windows/Onboarding.cs](../bridge/windows/Onboarding.cs) | MAA 协议、设置向导及完成状态的读写 |
| [bridge/windows/Profiles.cs](../bridge/windows/Profiles.cs) | 官方 Profile、队列快照及切换后的重启交接 |
| [bridge/windows/ResourceUpdates.cs](../bridge/windows/ResourceUpdates.cs) | 原生更新设置、资源下载和重载调用 |
| [bridge/windows/Schedule.cs](../bridge/windows/Schedule.cs) | MAA 的定时槽位、配置与计划唤醒字段，以及[定时入口](https://github.com/MaaAssistantArknights/MaaAssistantArknights/blob/v6.23.3/src/MaaWpfGui/ViewModels/UI/TaskQueueViewModel.cs#L1167-L1249)和队列状态的直接绑定。观察结果的保存与展示见可独立按 CC0 使用的 [ScheduleHistory.cs](../cli/ScheduleHistory.cs)。 |
| [bridge/windows/StartupUpdates.cs](../bridge/windows/StartupUpdates.cs) | 启动检查时序、窗口事件、更新源内部状态与启动时的贡献者头像请求合并 |

### 其余例外

| 路径 | 应保留的权利与声明 |
| --- | --- |
| [site/index.html](../../site/index.html) | `CC0-1.0 AND LicenseRef-ThirdPartyMarks`。AA# 原创页面部分可用 CC0。内联 SVG 符号 `git`、`win`、`mac` 涉及 GitHub、Windows 和 Apple 标志，图形来源和再许可权限未核实。复用页面时请去掉、替换或另行确认授权。[范围说明](../../LICENSES/LicenseRef-ThirdPartyMarks.txt) |
| [references/notices/SimpleLauncher.txt](notices/SimpleLauncher.txt)、[BSD-2-Clause.txt](../../LICENSES/BSD-2-Clause.txt) | 保留 Vinay Sajip 的版权与 BSD 两条款。历史 Python 启动器使用 pip/distlib 的 Simple Launcher。C# 单文件版不含该启动器代码，随附声明用于历史版本。 |
| [references/notices/MAA-AGPL-3.0.txt](notices/MAA-AGPL-3.0.txt)、[AGPL-3.0-only.txt](../../LICENSES/AGPL-3.0-only.txt) | FSF 许可正文按原文复制。其文档复制条款见 [LicenseRef-FSF-Verbatim](../../LICENSES/LicenseRef-FSF-Verbatim.txt)。 |
| [LICENSE](../../LICENSE)、[CC0-1.0.txt](../../LICENSES/CC0-1.0.txt)、[references/notices/CC0-1.0.txt](notices/CC0-1.0.txt) | 保留 Creative Commons 的 [CC0 法律文本](https://creativecommons.org/policies/)。根目录的文本只用于上述 CC0 范围。 |

## 发行物与对应源码

[桥接项目](../bridge/windows/MaaGuiBridge.csproj)同时编译 Windows 适配层和除 `DesktopUi.cs`、`Mcp.cs`、`McpProgress.cs`、`Examples.cs`、`SourceZip.cs` 外的 CLI 源码，并嵌入账号任务数据。[单文件项目](../cli/AASharp.csproj)编译 CLI，还把桥接 DLL、任务数据、OCR 脚本、手册和声明嵌入程序。项目引用中的 `ReferenceOutputAssembly="false"` 不会取消显式资源嵌入。启动钩子、反射调用或进程边界本身都不能证明许可独立。

- `aa#.exe`、同一程序的安装包及 `MaaGuiBridge.dll` 的合并作品按 AGPL-3.0-only 分发。组合了受限适配层或任务表的测试程序也要保留相应许可。单个项目文件的许可只描述其源码。
- 运行 `aa# --version` 获取版本和提交号，`aa# --licenses` 查看随包声明。发布时向接收者同时提供该提交的完整[对应源码与构建说明](../../BUILDING.md)、许可及修改记录。修改后通过网络提供远程交互时还需核对 [AGPL 第 13 节](https://spdx.org/licenses/AGPL-3.0-only.html)。[发行核对表](../../packaging/RELEASE.md)
- 随包的 [.NET 运行时](https://github.com/dotnet/core/blob/main/license-information.md)、Windows Desktop 及其第三方组件保留各自的许可。可选 [AA# Health MSI](../bridge/service/README.md#许可) 单独构建，保留 .NET、ServiceController、EventLog 和 WiX 的声明，MSI 整体不作 CC0 声明。
- 安装时另行取得的 [MAA](https://github.com/MaaAssistantArknights/MaaAssistantArknights/tree/v6.23.3)、MAA 资源和依赖、模拟器及游戏受各自的许可和使用条款约束。历史标签和已发布的二进制文件以各自版本的源码、许可及声明为准。
