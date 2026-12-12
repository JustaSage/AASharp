# 安装 AA# · Windows 0.3.0-preview.5（免编译指南 W3）

**第一步只按系统架构下载、校验并打开官方 EXE。** 桥接 DLL 已编译并打包，运行时随包提供。不要检查或安装 Git、Python、.NET SDK，不要克隆仓库、编译 DLL 或部署旧 Skill。缺少开发工具完全正常。下载受阻或校验失败就停下，报告具体原因，不回退到源码安装。

仅在玩家本机操作。豆包使用桌面版「工作任务 → 本地电脑」。非 Windows 系统不执行下列步骤。已有 AA# 任务时先等它完成并正常退出旧版。

## 1. 打开安装器

安装包为 [Intel / AMD x64](https://github.com/JustaSage/AASharp/releases/download/v0.3.0-preview.5/AASharp-Setup-win-x64.exe) 或 [Windows ARM64](https://github.com/JustaSage/AASharp/releases/download/v0.3.0-preview.5/AASharp-Setup-win-arm64.exe)。只选对应的一个。

在本机 Windows PowerShell 中直接运行下面这一段，无需保存脚本或更改执行策略。安装和首次配置都只需要当前用户权限，无需 Windows 管理员权限。安装会注册当前用户的应用、开始菜单、卸载入口和命令行，添加豆包技能并在准备时下载所需依赖（MAA）。不要重复执行或另开一套准备流程。

```powershell
& {
    $ErrorActionPreference = 'Stop'
    $ProgressPreference = 'SilentlyContinue'
    switch ([Environment]::GetEnvironmentVariable('PROCESSOR_ARCHITECTURE', 'Machine')) {
        'AMD64' {
            $arch = 'x64'
            $sha = '065c6643b7e6b7ba8f7a8ae76d771377bd45b606ac5207af2624aae6982ebb12'
        }
        'ARM64' {
            $arch = 'arm64'
            $sha = '58c62f3625ddaa238cd1009b58f883ee565b92d144a9c32629172ecce95da18c'
        }
        default { throw 'Unsupported Windows architecture' }
    }
    $dir = New-Item -ItemType Directory -Path (Join-Path $env:TEMP ("AASharp-" + [guid]::NewGuid()))
    $name = "AASharp-Setup-win-$arch.exe"
    $installer = Join-Path $dir.FullName $name
    $base = 'https://github.com/JustaSage/AASharp/releases/download/v0.3.0-preview.5'
    $url = "$base/$name"
    Invoke-WebRequest -UseBasicParsing -Uri $url -OutFile $installer
    if ((Get-FileHash -Algorithm SHA256 -LiteralPath $installer).Hash -ne $sha) { throw 'SHA-256 mismatch' }
    $info = & $installer --bundle-info | ConvertFrom-Json
    if ($LASTEXITCODE -ne 0 -or $info.ok -ne $true -or $info.fixture -ne $false -or
        $info.architecture -ne $arch -or $info.version -ne '0.3.0-preview.5+a95993b5744c6c36e3c3b86f3352fd1152a7ffd4') {
        throw 'Unexpected AA# bundle'
    }
    & $installer install --terminal --json
    if ($LASTEXITCODE -ne 0) { throw 'AA# install failed. Check the installation result.' }
}
```

手动安装也可从 [Release](https://github.com/JustaSage/AASharp/releases/tag/v0.3.0-preview.5) 选择对应的 EXE，按 [SHA256SUMS.txt](https://github.com/JustaSage/AASharp/releases/download/v0.3.0-preview.5/SHA256SUMS.txt) 和上面的固定值核对后双击。安装界面支持中文和英文。两种方式只选一种。已有版本时按照程序的升级提示操作。

## 2. 让 AA# 完成配置

安装器会向已有的豆包桌面技能目录添加或更新 AA# 指南，保留自定义文件。看到 `doubao_skill=conflict` 时不要覆盖用户内容。本机已有原生 MCP 连接时直接调用同名工具。没有连接器时，Windows 可以用安装后的单次 MCP 调用入口，不需要另建插件、手写 JSON-RPC 或重启聊天。不要把单次调用报告为已在宿主注册连接器。

在 Windows PowerShell 中使用下列模板。每次调用只替换最后一行的工具名和 JSON。不要运行 ADB、模拟器管理命令、探测进程或改动其他 MAA。安装和首次配置都需要在 `%LOCALAPPDATA%` 写入文件、下载依赖并启动桌面程序。宿主需要授权时，通过宿主的单次工具授权明确说明这次调用的用途。不要使用 `RunAs`、管理员终端或修改系统安全设置。

遇到 `PERMISSION_DENIED` 时报告被拒绝的步骤并停下。用户允许后，通过宿主授权重试该步骤。安装已返回 `installed` 就从本节继续，不要重新安装。若用户拒绝或宿主仍不允许，停止并说明原因。

```powershell
$ErrorActionPreference = 'Stop'
$OutputEncoding = [Text.UTF8Encoding]::new($false)
$root = Join-Path $env:LOCALAPPDATA 'Programs\AASharp'
$app = Get-Content -LiteralPath "$root\current.json" -Raw -Encoding UTF8 | ConvertFrom-Json
if ($app.sha256 -notmatch '^[a-f0-9]{64}$') { throw 'Invalid installation' }
$exe = Join-Path $root "versions\$($app.sha256)\aa#.exe"
if ($app.path -ne $exe -or (Get-FileHash -LiteralPath $exe).Hash -ne $app.sha256) { throw 'Unexpected installation' }
'{}' | & $exe call maa_setup -
```

1. 调用一次 `maa_setup`。AA# 会下载并验证所需依赖（MAA）、打开 MAA、连接模拟器、配置截图触控和设置向导。首次下载可能需要几分钟。返回 `preparing` 时每隔数秒用 `maa_desktop_status` 查看 `setup`，不要重复提交。
2. 出现 `review_maa_agreement` 时只问「你同意 MAA 用户协议，并授权我这次帮你接受吗？」协议可在 MAA 内查看。仅在用户明确同意本次代为接受后调用 `maa_confirm_agreement {"accept":true}`，然后继续查询进度。拒绝时传 false 并停止。安装请求本身不代表同意。
3. 标题页和账号管理页可以自动唤醒已有账号。需要选择时让用户指定完整脱敏登录名，再调用 `maa_setup {"resume":true,"account":"脱敏登录名"}`。只有真正遇到登录验证时才由用户在游戏中处理，之后用 `maa_setup {"resume":true}`。不索要密码、验证码或登录截图。
4. 用 `maa_desktop_status` 核实 `host=MAA`、`private_maa=true`、`tab_ready=true` 和授权状态，再用 `maa_verify` 核对 `state=verified`、`screen.source=MaaCore`、`screen.page=home`。核对向导和新手引导已完成。只有实际验收通过才报告安装成功。安装不提交日常、不刷关、不消耗理智。

## 3. 用户另行要求运行时

先用 `maa_settings` 和 `maa_plan` 核对任务。两个已保存账号的日常使用 `{"scope":"all"}`，加 `expected_accounts` 可限定完整脱敏名单。全账号模式按勾选执行作战、基建、公招、商店和领奖，排除集成战略和仓库。计划仅预览，`maa_start` 才会重新扫描、逐号唤醒并按队列执行。

指定关卡用 `stage`。用户要求保护仓库时用 `preserve_inventory:true`，公招只检查，商店不购物，跳过可能消耗库存交付订单的基建，不使用药剂、源石或抽卡。例如用户指定全账号刷 1-7 并保护仓库时，预览和启动都传 `{"scope":"all","stage":"1-7","preserve_inventory":true}`。不要自行指定关卡。单项用 `task`，临时排除用 `overrides`，如 `{"scope":"all","overrides":{"Fight.IsEnable":false}}`。可通过 `& $exe plan --help --json` 查看完整参数。

任务提交后用 `maa_status {}` 查询，不传任务 ID。对照返回的 `workflow.id`、`index`、`total` 和 `receipts`。`switch` 表示正在唤醒，`remaining` 表示正在运行该号的日常，`completed` 数组按执行顺序记录已完成的账号序号。`maa_wait_event` 用于查看异常或恢复。只有 `workflow.state=completed` 且所有目标的任务都有完成回执，才报告成功。结果未知时不要重复提交。没有用户明确授权时不得使用药剂、源石或抽卡。

[原生 MCP 接入](maa-arknights-assistant/references/native-mcp.md) · [组件许可](maa-arknights-assistant/references/licensing.md) · [macOS 说明](maa-arknights-assistant/references/setup.md#macos-原生版)
