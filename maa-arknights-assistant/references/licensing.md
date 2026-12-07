# AA# 的许可范围

AA# 的权利人对下表列为 **CC0-1.0** 的独立原创代码和文字采用 [CC0 1.0 Universal](notices/CC0-1.0.txt)。你可以复制、修改、商用和再分发这些内容。仓库根目录的 `LICENSE` 是这份 CC0 全文。第三方作品、商标和专利权不在这项声明之内。

## 按文件查找

下表中，`SKILL.md`、`agents/`、`scripts/`、`bridge/` 和 `references/` 均相对 `maa-arknights-assistant/`，也就是单独安装后的 Skill 目录。其余路径相对仓库根目录。具体文件的例外优先于同目录的通用条目。

| 路径 | 适用范围 |
| --- | --- |
| `aa#`、`aa#.cmd`、`README.md`、`INSTALL.md`、`.gitignore`、`.gitattributes` | AA# 原创部分采用 CC0-1.0。 |
| `scripts/*.py` | 命令行、MCP 服务、安装器和其他独立脚本采用 CC0-1.0，`accounts.py` 除外。 |
| `cli/`、`tests/native-accounts/`、`tests/native-diagnostics/` | 独立原创部分采用 CC0-1.0。`cli/Accounts*.cs`、`cli/AccountsVision.ps1` 和对应的 `tests/native-accounts/` 适配代码采用 [AGPL 第 3 版](notices/MAA-AGPL-3.0.txt)。 |
| `SKILL.md`、`agents/openai.yaml` 和该 Skill 的 `references/*.md`、`references/manual/*.md` | AA# 原创说明、操作示例和手册文字采用 CC0-1.0。链接指向的上游文档及引用的第三方材料保留其原有许可。 |
| `tests/*.py`、`tests/check.yml.example`、`tests/windows/mumu-keepalive.md` | AA# 原创测试和实机记录采用 CC0-1.0。`tests/test_accounts.py` 和 `tests/test_macos_bridge.py` 随对应适配代码保留原许可。 |
| `bridge/windows/`、`bridge/macos/`、`tests/windows/` 内的适配代码、构建脚本和测试 | AA# 对这些文件的贡献继续按 [AGPL 第 3 版](notices/MAA-AGPL-3.0.txt)提供。上游片段保留原权利声明。`tests/windows/mumu-keepalive.md` 和 `bridge/macos/Package.resolved` 除外。 |
| `scripts/accounts.py`、`tests/test_accounts.py`、`tests/test_macos_bridge.py` | 这些文件保留原有的 AGPL 第 3 版授权。`accounts.py` 使用了 [MAA 任务表](https://github.com/MaaAssistantArknights/MaaAssistantArknights/blob/v6.23.3/resource/tasks/tasks.json)及地区服配置中的模板名和坐标。Mac 测试含有用于定位上游 Swift 代码的片段。 |
| `bridge/macos/Package.resolved` | 此文件记录 Swift 包和确切版本。使用这些包时，各包的源码和二进制适用其自身许可。 |
| `LICENSE`、`references/notices/` | 许可原文和第三方声明按各自条款保留。 |

## 本机构建和再分发

**Windows 单文件 CLI** 内含桥接 DLL 和账号适配代码，合并程序按 AGPL 第 3 版分发。运行 `aa# --licenses` 可查看许可和随 .NET 运行时包提供的第三方声明。[对应源码](https://github.com/JustaSage/AASharp)采用 `aa# --version` 中的提交号定位，构建方法见仓库 README。自行再分发时请保留许可及对应源码。官方 MAA、模拟器和游戏单独安装。

旧版 Python 启动器包含来自本机 pip/distlib 的 [Simple Launcher（BSD-2-Clause）](notices/SimpleLauncher.txt)。单独分发旧版启动器时也须附上该声明。普通 shell 启动脚本和 C# 单文件版均不使用这个二进制组件。

**macOS** 在用户电脑上下载并校验固定版本的 [MaaMacGui 源码](https://github.com/MaaAssistantArknights/MaaMacGui/tree/55ebcaf0f32be2df64b28405eed1bb4f6218fa34)，应用补丁，再与官方预编译运行库一起构建。分发生成的应用时，仍须遵守 [MAA 的许可及其例外](https://github.com/MaaAssistantArknights/MaaAssistantArknights/blob/v6.23.3/README.md)和所含组件的许可。安装文档列出了[对应的源码和版本](setup.md#版本和源码)。Swift 依赖的声明见 [JBird](notices/JBird.txt)、[Sparkle](notices/Sparkle.txt)、[ZIPFoundation](notices/ZIPFoundation.txt) 和 [swift-syntax](https://github.com/swiftlang/swift-syntax/blob/050f1a346fbbac0ca2cfb15a95274f7bd1cf0ccf/LICENSE.txt)。

本次变更保留此前已授予的 AGPL 权利。[旧版发布包](https://github.com/JustaSage/AASharp/releases/tag/v0.1.0-preview.1)及其标签仍保留发布时的许可和第三方声明。
