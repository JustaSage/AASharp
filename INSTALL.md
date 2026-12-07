# 安装 AA# · Windows 0.3.0-preview.3（免编译指南 W1）

**第一步只按系统架构下载、校验并打开官方 EXE。** 桥接 DLL 已编译并打包，运行时随包提供。不要检查或安装 Git、Python、.NET SDK，不要克隆仓库、编译 DLL 或部署旧 Skill。缺少开发工具完全正常。下载受阻或校验失败就停下，报告具体原因，不回退到源码安装。

仅在玩家本机操作。豆包使用桌面版「工作任务 → 本地电脑」。非 Windows 系统不执行下列步骤。已有 AA# 任务时先等它完成并正常退出旧版。

## 1. 打开安装器

安装包为 [Intel / AMD x64](https://github.com/JustaSage/AASharp/releases/download/v0.3.0-preview.3/AASharp-Setup-win-x64.exe) 或 [Windows ARM64](https://github.com/JustaSage/AASharp/releases/download/v0.3.0-preview.3/AASharp-Setup-win-arm64.exe)。只选对应的一个。

在本机 Windows PowerShell 中直接运行下面这一段，无需保存脚本或更改执行策略。它只下载对应架构的正式安装包，用本页固定的 SHA-256 校验并自检，通过后打开安装界面，由玩家确认。不要重复执行或另开一套准备流程。

```powershell
& {
    $ErrorActionPreference = 'Stop'
    $ProgressPreference = 'SilentlyContinue'
    switch ([Environment]::GetEnvironmentVariable('PROCESSOR_ARCHITECTURE', 'Machine')) {
        'AMD64' {
            $arch = 'x64'
            $sha = '98c766696354aa8d57a11a6f28954699f1a5b23ade89ee2cd51e7fe8dbad7cfa'
        }
        'ARM64' {
            $arch = 'arm64'
            $sha = '772817adb70b74411cf6aff144fb7c5f306c3f37315cebfce24ddeda8df8a7a5'
        }
        default { throw 'Unsupported Windows architecture' }
    }
    $dir = New-Item -ItemType Directory -Path (Join-Path $env:TEMP ("AASharp-" + [guid]::NewGuid()))
    $name = "AASharp-Setup-win-$arch.exe"
    $installer = Join-Path $dir.FullName $name
    $base = 'https://github.com/JustaSage/AASharp/releases/download/v0.3.0-preview.3'
    $url = "$base/$name"
    Invoke-WebRequest -UseBasicParsing -Uri $url -OutFile $installer
    if ((Get-FileHash -Algorithm SHA256 -LiteralPath $installer).Hash -ne $sha) { throw 'SHA-256 mismatch' }
    $info = & $installer --bundle-info | ConvertFrom-Json
    if ($LASTEXITCODE -ne 0 -or $info.ok -ne $true -or $info.fixture -ne $false -or
        $info.architecture -ne $arch -or $info.version -ne '0.3.0-preview.3+2160fe3f88ed34e944dbb21a1faa9a4d34012605') {
        throw 'Unexpected AA# bundle'
    }
    Start-Process -FilePath $installer
}
```

手动安装也可从 [Release](https://github.com/JustaSage/AASharp/releases/tag/v0.3.0-preview.3) 选择对应的 EXE，按 [SHA256SUMS.txt](https://github.com/JustaSage/AASharp/releases/download/v0.3.0-preview.3/SHA256SUMS.txt) 和上面的固定值核对后双击。两种方式只选一种。

## 2. 安装专用 MAA

在安装界面确认安装并允许下载专用 MAA。等待 AA# 打开 MAA，安装器退出不代表安装成功。以后从开始菜单打开 **AA#**。若其他 MAA 占用模拟器或妨碍启动，等它空闲并正常退出，不强行终止。

| 用途 | Windows 路径 |
| --- | --- |
| AA# 专用 MAA | `%LOCALAPPDATA%\Programs\AASharp\MAA\MAA.exe` |
| AA# 桥接、任务和回执 | `%LOCALAPPDATA%\AASharp\state` |

首次启动时让 AA# 安装自己的官方 MAA。MAA 若显示首次使用协议或 MuMu 增强提示，由本人阅读并确认，等待当前准备流程继续。即使电脑上已有同版本的 MAA，也不指向它、不加载它的桥接、不复制原配置、Profile 或定时任务。专用目录出现来源不明的文件或安装冲突时保留原件并报告。不要手工移动 MAA、建立目录链接、改写旧登记或清空状态目录。

## 3. 把原生 MCP 接到豆包或其他助手

在专用 MAA 的「设置」右侧打开第五个标签 **AA#**，检查本机 MCP 已启用，点「复制接入配置」。按宿主格式合并 `maa-gui` 条目，保留其余服务。已有同名旧条目时，先保留配置备份，再替换这一项并重连。新条目应指向本次安装的 `aa#.exe` 绝对路径，参数为 `["mcp"]`。确认该文件位于 `%LOCALAPPDATA%\Programs\AASharp\versions` 下，哈希与安装包一致。若指向下载的安装器或其他版本，先核对安装情况，切勿直接把安装器作为 MCP 服务。详见[原生 MCP 接入](maa-arknights-assistant/references/native-mcp.md)。

若宿主无法接入本机 MCP，说明哪一环尚未完成，不把单独运行 CLI 当作豆包已接通。

## 4. 准备模拟器和游戏

先调用 `maa_desktop_status`。确认 `version` 属于本次 preview.3 构建，`host` 为 `MAA`，`private_maa`、`tab_ready`、`authorized` 均为 `true`。缺少专用版标志时停止接入，检查是否仍连接旧命令。若页面仍在加载，等它就绪后复查。

先调用 `maa_inventory`。首次安装或环境不完整时调用 `maa_setup`，也可由玩家在 AA# 页点「准备环境」，两种入口只用一个。环境已就绪时直接用 `maa_verify`。返回 `preparing` 表示正在准备，用 `maa_desktop_status` 查看 `setup` 进度。若 `next_action=check_maa_dialog`，让玩家阅读并确认 MAA 中的提示后等待自动继续。可沿用确认过的模拟器实例、游戏包和登录记录。多个目标无法区分时才请玩家选择。需要登录时请玩家在游戏内完成登录或验证，收到 `next_action=resume` 后再用 `maa_setup {"resume":true}` 或「继续准备」。不要索要验证码或发送登录画面。

## 5. 在实际宿主验收

- 重连后核对 `maa_desktop_status` 的版本、专用 MAA 标志及授权，调用 `maa_doctor` 确认桥接连通。标题 `MAA with AA#` 也可能出现在旧版，不能单凭标题判定成功。
- 用 `maa_verify` 验证设备、客户端、游戏包和 MaaCore 画面。只有 `state` 为 `verified`，并确认 `screen.source` 为 `MaaCore`、`screen.page` 为 `home`，才报告已进入游戏主界面。MuMu 保活时还须核对增强截图和触控就绪。停在登录页或画面未核实时，说明实际结果。
- 分别报告安装版本、MCP 接入、专用 MAA、设备和游戏验证结果。命令行排障可以用已核验的绝对路径执行 `aa# doctor --json`。遇到权限拒绝，说明受阻的操作和未验证项，保留安全设置。
- 安装验收不运行 `accounts`、`sync` 或 `start`，不切号、不修改任务、不消耗游戏资源。

[组件许可](maa-arknights-assistant/references/licensing.md) · [macOS 说明](maa-arknights-assistant/references/setup.md#macos-原生版)
