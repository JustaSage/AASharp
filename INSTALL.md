# 安装 AA#

适用于 **Windows AA# 0.3.0-preview.3**。请在玩家的 Windows 电脑上完成安装、接入本机助手并验证。豆包请选择桌面版「工作任务 → 本地电脑」。不在云端代装。macOS 请参阅[原生版接入说明](maa-arknights-assistant/references/setup.md#macos-原生版)。

## 1. 下载并核对官方发布包

按 Windows 系统架构下载一个安装包及校验文件，保留原文件名。无需玩家另行提供附件，也无需安装 Python、Git 或 .NET SDK。

- [Windows x64 安装包](https://github.com/JustaSage/AASharp/releases/download/v0.3.0-preview.3/AASharp-Setup-win-x64.exe) 适用于 Intel 和 AMD 64 位电脑。
- [Windows ARM64 安装包](https://github.com/JustaSage/AASharp/releases/download/v0.3.0-preview.3/AASharp-Setup-win-arm64.exe) 适用于 ARM64 电脑。
- [SHA256SUMS.txt](https://github.com/JustaSage/AASharp/releases/download/v0.3.0-preview.3/SHA256SUMS.txt) 包含两个文件的 SHA-256。

用 PowerShell 的 `Get-FileHash -Algorithm SHA256 -LiteralPath $installer` 计算哈希，其中 `$installer` 为下载文件的绝对路径。与校验文件中同名条目逐字核对，忽略字母大小写。下载失败、缺少条目或校验不符就停止并说明原因，不能用旧版、未核实的镜像或已有的同名命令替代。

核对成功后运行 `& $installer --bundle-info`，确认 `version` 是 `0.3.0-preview.3+提交号`、`fixture` 为 `false`、架构正确，提交号对应 [v0.3.0-preview.3](https://github.com/JustaSage/AASharp/releases/tag/v0.3.0-preview.3)。组件许可见[许可范围](maa-arknights-assistant/references/licensing.md)。

## 2. 安装专用 MAA

旧 AA# 如有任务，先等任务结束并正常退出旧助手。无参数运行已核对的安装包，由玩家确认安装并允许下载专用 MAA。安装程序会打开 AA#，等待启动完成，切勿重复启动。以后可从开始菜单打开 **AA#**。安装器退出不代表安装成功。不要强行终止其他 MAA。若旧实例仍占用目标模拟器或妨碍启动，保留现场，等它空闲并正常退出。

| 用途 | Windows 路径 |
| --- | --- |
| AA# 专用 MAA | `%LOCALAPPDATA%\Programs\AASharp\MAA\MAA.exe` |
| AA# 桥接、任务和回执 | `%LOCALAPPDATA%\AASharp\state` |

首次启动时让 AA# 安装自己的官方 MAA。MAA 若显示首次使用协议或 MuMu 增强提示，由本人阅读并确认，等待当前准备流程继续。即使电脑上已有同版本的 MAA，也不指向它、不加载它的桥接、不复制原配置、Profile 或定时任务。专用目录出现来源不明的文件或安装冲突时保留原件并报告。不要手工移动 MAA、建立目录链接、改写旧登记或清空状态目录。

## 3. 把原生 MCP 接到豆包或其他助手

在专用 MAA 的「设置」右侧打开第五个标签 **AA#**，检查本机 MCP 已启用，点「复制接入配置」。也可在安装后运行 `& $installer mcp --config` 获取同一配置。按宿主格式合并 `maa-gui` 条目，保留其余服务。已有同名旧条目时，先保留配置备份，再替换这一项并重连。新条目应指向本次安装的 `aa#.exe` 绝对路径，参数为 `["mcp"]`。确认该文件位于 `%LOCALAPPDATA%\Programs\AASharp\versions` 下，哈希与安装包一致。若指向下载的安装器或其他版本，先核对安装情况，切勿直接把安装器作为 MCP 服务。详见[原生 MCP 接入](maa-arknights-assistant/references/native-mcp.md)。

Windows preview.3 不使用 `maa_skill_update.py`、`verify_install.py --doubao`、Python MCP 或旧版启动脚本。无需覆盖 `~/Doubao/skills`，也不要把 Skill 或 DLL 复制进豆包 CLI 的临时工作区。若宿主无法接入本机 MCP，说明哪一环尚未完成，不把单独运行 CLI 当作豆包已接通。

## 4. 准备模拟器和游戏

先调用 `maa_desktop_status`。确认 `version` 属于本次 preview.3 构建，`host` 为 `MAA`，`private_maa`、`tab_ready`、`authorized` 均为 `true`。缺少专用版标志时停止接入，检查是否仍连接旧命令。若页面仍在加载，等它就绪后复查。

先调用 `maa_inventory`。首次安装或环境不完整时调用 `maa_setup`，也可由玩家在 AA# 页点「准备环境」，两种入口只用一个。环境已就绪时直接用 `maa_verify`。返回 `preparing` 表示正在准备，用 `maa_desktop_status` 查看 `setup` 进度。若 `next_action=check_maa_dialog`，让玩家阅读并确认 MAA 中的提示后等待自动继续。可沿用确认过的模拟器实例、游戏包和登录记录。多个目标无法区分时才请玩家选择。需要登录时请玩家在游戏内完成登录或验证，收到 `next_action=resume` 后再用 `maa_setup {"resume":true}` 或「继续准备」。不要索要验证码或发送登录画面。详见[环境配置](maa-arknights-assistant/references/environment.md)。

## 5. 在实际宿主验收

- 重连后核对 `maa_desktop_status` 的版本、专用 MAA 标志及授权，调用 `maa_doctor` 确认桥接连通。标题 `MAA with AA#` 也可能出现在旧版，不能单凭标题判定成功。
- 用 `maa_verify` 验证设备、客户端、游戏包和 MaaCore 画面。只有 `state` 为 `verified`，并确认 `screen.source` 为 `MaaCore`、`screen.page` 为 `home`，才报告已进入游戏主界面。MuMu 保活时还须核对增强截图和触控就绪。停在登录页或画面未核实时，说明实际结果。
- 分别报告安装版本、MCP 接入、专用 MAA、设备和游戏验证结果。命令行排障可以用已核验的绝对路径执行 `aa# doctor --json`。遇到权限拒绝，说明受阻的操作和未验证项，保留安全设置。
- 安装验收不运行 `accounts`、`sync` 或 `start`，不切号、不修改任务、不消耗游戏资源。
