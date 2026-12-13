# Windows 发行核对表

本页用于准备新版本，不修改现有标签或已经发布的附件。运行 AA# 无需安装下列开发工具。

## 对应源码与许可

1. 在待发布的提交上按 [BUILDING.md](../BUILDING.md) 运行许可检查、单元测试和宿主回归。确认文件清单与来源记录覆盖本次新增内容。检查两个项目的版本一致，选用尚未发布的版本号。
2. 从同一提交生成 AA# 的 Windows x64 与 ARM64 安装包和完整源码 ZIP。使用 [Publish-Windows.ps1](Publish-Windows.ps1) 时，脚本只从 Git 的 HEAD 构建。它为已有更新签名流程准备本地文件，不会上传。使用其他发布方式也要保留下面的材料。
3. 在每份安装包旁提供对应源码 ZIP、AGPL 和 CC0 全文、`SOURCE.txt` 与校验值。源码包须含完整可修改源码、两份项目、任务表、脚本、构建说明、`REUSE.toml` 和所有声明。仅提供 CC0 示例或指向可变分支无法定位这份程序。修改版要保留通知，标明改动及日期，并提供修改后的源码和构建说明。按 [AGPL 第 1、5、6、13 节](https://spdx.org/licenses/AGPL-3.0-only.html)核对实际提供方式。
4. 核对程序的 `--version`、源码 ZIP 的提交、更新清单和标签。对两个架构分别运行 [check_distribution.ps1](../tests/windows/check_distribution.ps1)，在可运行的对应系统上核对 [check_cli_bundle.py](../tests/windows/check_cli_bundle.py) 和 `--licenses`。测试版的 `--bundle-info` 返回 `fixture=true`，不得用于发布。
5. 计算全部附件的 SHA-256。签名脚本的校验清单名为 `SHA256SUMS`，官方网页约定的下载名是 `SHA256SUMS.txt`。发布前核对实际文件名、源地址和指引中的哈希。只有通过验收的正式安装包才能写入一行安装脚本。

## 离线源码示例

从 preview.10 起，两个架构的安装包也可单独运行 `examples --export`。发布前从运行平台匹配的候选安装包导出 `AA-CC0-sample-<短提交号>.zip`。用对应提交的 `tools/check_licenses.py --export-sample` 独立导出第二份 ZIP。两份文件的 SHA-256 应一致，候选安装包的 `examples --verify 文件名.zip --json` 应返回 `EXAMPLES_VERIFIED`。核对后运行[独立测试](../tests/standalone/README.md)。如附上这份便于复用的小包，将其加入校验清单，保留完整版源码 ZIP。

## 一行安装脚本

运行[进程回执测试](../tests/windows/check_bootstrap_process.ps1)和[短时宿主测试](../tests/windows/check_bootstrap_eof.py)，确认超时后不会再次提交安装，调用者能按时读到输出结束，已发出的本地测试操作只完成一次。再用 `-Check -Json` 核对已固定的版本和校验值，用 `-Status -Json` 只读查询同一版本的安装。未安装时后者应返回 `NOT_INSTALLED`，无需下载。详见[超时处理](../maa-arknights-assistant/references/setup.md#安装回执)。

新版 .NET 使用 [ProcessStartInfo.InheritedHandles](https://learn.microsoft.com/en-us/dotnet/api/system.diagnostics.processstartinfo.inheritedhandles) 限定继承的句柄。旧运行时捕获输出时，使用 PowerShell 自带的 `Add-Type` 调用 [Windows 句柄接口](https://learn.microsoft.com/en-us/windows/win32/api/handleapi/nf-handleapi-sethandleinformation)，仅在创建子进程时暂时取消当前调用者输出和错误管道的继承，随后恢复。无需安装 SDK，不修改系统策略。宿主本身仍能限制或结束任务，收不到结果时不要假定安装成功。

## 从已有程序和源码提取许可

如果已按同一提交生成了两份安装包和根目录直接包含项目文件的 `AASharp-source-<提交号>.zip`，可单独运行 `./packaging/Write-ReleaseNotices.ps1 -Destination <附件目录> -Revision <完整提交号>`。脚本核对两份程序的产品名称和版本、源码包的必要文件，从归档提取两份许可，写入 `SOURCE.txt`。它不会覆盖现有声明。版本检查不能代替从对应提交构建和核对校验值。

## 可放入 Release 的许可说明

以下文字适用于按上述清单发布的 AA# 官方 Windows 版本。发布前将 `COMMIT` 替换为完整提交号，并确认链接和附件均可访问。其他发行者请换成自己的源码位置。

> Windows 单文件程序、安装包和 MaaGuiBridge.dll 整体按 AGPL-3.0-only 分发。完整对应源码见同一发布页的 `AASharp-source-COMMIT.zip`，亦可从[此提交下载](https://github.com/JustaSage/AASharp/archive/COMMIT.zip)。[构建说明](https://github.com/JustaSage/AASharp/blob/COMMIT/BUILDING.md)和[逐文件许可](https://github.com/JustaSage/AASharp/blob/COMMIT/REUSE.toml)与该程序对应。AA# 权利人可单独授权的原创部分可按 CC0-1.0 复用，第三方材料保留各自条款。运行 `aa# --licenses` 查看随包声明。另行安装的 MAA、模拟器和游戏各有许可。
