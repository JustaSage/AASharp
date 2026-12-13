# AA# 许可审计记录

审计基线为 [ece3923](https://github.com/JustaSage/AASharp/tree/ece3923bb4c9fa0ece8fcf82fd0afa66c2dfc6d4)，覆盖当时版本库的 197 个文件以及本次新增的文件。当前路径和许可以同一提交的 [REUSE.toml](../REUSE.toml)、[许可说明](../maa-arknights-assistant/references/licensing.md)及文件内声明为准。历史附件、外部下载和本地生成物另行核对，不能从其所在目录推断授权。

## 贡献和历史

1. 以 `git rev-list ece3923` 对照 GitHub 提交记录。可达的 42 个提交的作者和提交者均对应 JustaSage，未发现其他署名贡献者。检查了文件历史、已有文件头、第三方声明、模板来源与资源生成记录。提交身份只能说明来源线索，不能单独证明版权归属。
2. [最初版本](https://github.com/JustaSage/AASharp/tree/6f9b670)含 AGPL 正文。[b69da0e](https://github.com/JustaSage/AASharp/commit/b69da0e) 将独立原创部分按 CC0 提供，保留了桥接、账号适配及第三方材料的原授权。核对了 [C# 版本](https://github.com/JustaSage/AASharp/commit/fe059e3)、[桌面端和 Health](https://github.com/JustaSage/AASharp/commit/a9db74e)、[MAA 宿主](https://github.com/JustaSage/AASharp/commit/0162acc)、[官网资源](https://github.com/JustaSage/AASharp/commit/fd6b952)以及 [preview.9 启动改动](https://github.com/JustaSage/AASharp/commit/f2375e9)。
3. 本次按项目权利人的决定，将可单独授权的原创部分提供给 CC0 使用者。对原先明确按 AGPL 提供的独立源码，清单保留 `CC0-1.0 OR AGPL-3.0-only` 选项。以往版本和已获授权不被撤回。未来新增贡献需要单独核实来源及授权范围。
4. 以 [MAA v6.23.3](https://github.com/MaaAssistantArknights/MaaAssistantArknights/tree/2ad2c02e12e58f0aa9e6204f0f79e9763339b6a5) 为对照，核对 [LICENSE](https://github.com/MaaAssistantArknights/MaaAssistantArknights/blob/v6.23.3/LICENSE)、[LICENSE.spdx](https://github.com/MaaAssistantArknights/MaaAssistantArknights/blob/v6.23.3/LICENSE.spdx) 和 [README 中的第三方说明](https://github.com/MaaAssistantArknights/MaaAssistantArknights/blob/v6.23.3/README.md)。去除空白后查找具有一定长度的相同行，人工复核命中、接口、字段、任务表和资源。行匹配会漏掉改写和结构性依赖，所以仍按来源和组合关系判断。上游仓库中的素材、商标、数据和其他单独声明的材料保留原条款。

## 复用边界

| 内容 | 核对结果 |
| --- | --- |
| CLI、MCP、安装、脚本、文档和测试 | 本仓库维护的实现、接口测试、模拟对象、合成数据、配置、手册文字与脚本可选 CC0。产品名、接口名、外部文档链接及版本号用于说明兼容性。外部文件和关联权利没有随这些文字转授。 |
| MAA 升级核对 | [本地比较工具](../tools/check_maa_packages.py)和[摘要表](../maa-arknights-assistant/cli/MaaUpgrade.json)采用 CC0。表中仅记录两个官方版本的版本号、架构、相对路径和文件摘要。生成方式见[构建说明](../BUILDING.md)。官方程序、资源和许可证原文未收入表内，继续适用各自的条款。 |
| 账号实现 | 将上游任务数据从 C# 和 Python 分离到 [MaaAccountLayout.json](../maa-arknights-assistant/cli/MaaAccountLayout.json)。Windows OCR、候选行处理、重名拦截、显示名规范化及相应测试可选 CC0。完整账号流程依赖该数据文件和另行安装的 MAA 模板。 |
| Windows 桥接 | 独立分出了显示文字、WPF 视图、页面操作、向导调度和资源状态机。启动与通信代码也可选 CC0。九个直接操作 MAA 内部结构的完整文件保留 AGPL，逐个原因见[例外表](../maa-arknights-assistant/references/licensing.md#完整文件仍按-agpl-30-only-分发)。这是本项目对具体版本的保守分发选择，不表示所有调用同类接口的独立代码都必须使用相同许可。 |
| 测试产物 | [独立项目](../tests/standalone/Standalone.csproj)直接编译可选 CC0 的独立源码，关闭默认源文件收集。账号测试和 CLI 流程测试会嵌入受限任务表，模拟编译的输出须按实际组成处理。 |
| 可选 Health | 服务只编译 `Observation.cs` 和 `HealthService.cs`。构建和测试源码可选 CC0。服务的自包含运行时与 MSI 里的 WiX 界面保留各自条款，见[组件声明](../maa-arknights-assistant/bridge/service/README.md#许可)。 |

### 账号任务数据

下表路径相对上游 [resource/](https://github.com/MaaAssistantArknights/MaaAssistantArknights/tree/v6.23.3/resource)。本次整理保留原识别顺序、区域服优先级、缺失模板回退、官服别名、韩服候选按钮搜索范围调整以及仅由 Windows C# 读取的三个条目。文件没有包含模板图片、玩家截图或账号记录。

| 上游路径 | 核对内容 |
| --- | --- |
| [tasks/tasks.json](https://github.com/MaaAssistantArknights/MaaAssistantArknights/blob/v6.23.3/resource/tasks/tasks.json) | 账号管理、登录、设置和返回确认相关的模板与搜索区域 |
| [tasks/UiTheme/QuickSwitch.json](https://github.com/MaaAssistantArknights/MaaAssistantArknights/blob/v6.23.3/resource/tasks/UiTheme/QuickSwitch.json) | 快捷菜单及返回主页 |
| [tasks/UiTheme/SwitchTheme.json](https://github.com/MaaAssistantArknights/MaaAssistantArknights/blob/v6.23.3/resource/tasks/UiTheme/SwitchTheme.json) | 主题和设置菜单入口 |
| [global/txwy/resource/tasks/tasks.json](https://github.com/MaaAssistantArknights/MaaAssistantArknights/blob/v6.23.3/resource/global/txwy/resource/tasks/tasks.json) | 繁中服覆盖 |
| [global/YoStarKR/resource/tasks/tasks.json](https://github.com/MaaAssistantArknights/MaaAssistantArknights/blob/v6.23.3/resource/global/YoStarKR/resource/tasks/tasks.json) | 韩服覆盖及 AA# 调整的依据 |

针对四个客户端、两种模板根目录、五种文件分布，用拆分前的行为建立回归基准。[C# 测试](../tests/native-accounts/Program.cs)与 [Python 测试](../tests/test_accounts.py)分别验证模板路径、顺序和搜索区域。修改数据时请重新核对上游版本与基准，不能仅替换测试摘要。

### 官网与图形

- [site/keycap.webp](../site/keycap.webp) 首次进入仓库的提交为 [fd6b952](https://github.com/JustaSage/AASharp/commit/fd6b952)。核对了 2026-12-07 项目制作记录和原图。图像由 OpenAI 图像生成工具按文字描述生成，没有输入参考图。使用 Sharp 0.35.6 以 WebP 质量 83、effort 5 重新编码，结果逐字节一致。原 PNG 的 SHA-256 是 `09f0eb43d49e74f99558012f6b6426d889d634f2c9574d18ab7b3150ffd90d7a`。仓库 WebP 的 SHA-256 是 `33a791585e6e8a20b1222656a573ff6943962acf706f6a1c4b6a544fd61ca766`。CC0 仅涉及项目能授权的权利，不断言生成图像必然受到版权保护或具有独占性。
- [site/favicon.svg](../site/favicon.svg)、页面原创代码、样式和发布脚本单列为 CC0。三个内联品牌形状在 [site/index.html](../site/index.html) 内，未核实这些特定路径绘制的独立来源与转授权限。[图形例外](../LICENSES/LicenseRef-ThirdPartyMarks.txt)同样适用于合入站点 Worker 的 HTML。项目没有将任何第三方品牌权利置于 CC0。

## 二进制核验

两份项目文件都嵌入账号数据和手册。初次审计时 MSBuild 枚举到 45 份 CLI C# 源文件，桥接另行编译其中 43 份及自身源码。当前 preview.10 的 CLI 工程编译 75 份 CLI 源码。桥接编译其中 70 份，排除 `DesktopUi.cs`、`Mcp.cs`、`McpProgress.cs`、`Examples.cs` 和 `SourceZip.cs`，也不嵌入示例源码副本。`McpCheck.cs` 和 `JsonLineRpc.cs` 同时编入 CLI 与桥接，用于检查相同的本机 MCP 入口。处理外部请求的 `Mcp.cs` 仅在 CLI 中编译。单文件程序嵌入 19 个可选用 CC0 的独立模块及示例项目，导出的 ZIP 不含桥接二进制或上游账号数据。CLI 又嵌入编好的桥接 DLL。Windows 主程序及桥接 DLL 因此继续按 AGPL-3.0-only 分发。另行下载的官方 MAA 完整包没有打入 AA# 安装包。

[核验脚本](../tests/windows/check_distribution.ps1)用 MSBuild 读取实际编译项，读取 PE 资源表比对嵌入的桥接、模板表、视图、许可及其他静态资源。另用[单文件测试](../tests/windows/check_cli_bundle.py)在只提供 EXE 的环境核对 `--licenses`、版本、命令和手册。运行时许可取自实际还原的 .NET 包。具体命令见 [BUILDING.md](../BUILDING.md)。

[REUSE 3.3](https://reuse.software/spec-3.3/) 的常规统计不含根目录的 `LICENSE`、`REUSE.toml` 和 `LICENSES/` 下的许可正文及范围说明。[清单检查器](../tools/check_licenses.py)也会检查这些路径、许可副本和边界。清单只列已审核的路径。检查器能发现遗漏、与文件头的冲突和部分边界变化，不能替代权利人对新增内容的确认。
