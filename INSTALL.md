# 安装 AA# · Windows 0.3.0-preview.8

**这是成品安装指南。** 只支持 Windows x64 和 ARM64。第一步直接运行下面的一行 PowerShell。不要检查或安装 Git、Python、.NET SDK、下载源码、编译 DLL、手工寻找模拟器或注册系统服务。其他系统请停止并说明暂不支持。

```powershell
& ([scriptblock]::Create((Invoke-RestMethod 'https://init.aasharp.io/windows/preview.8/install.ps1'))) -Json
```

需要本机 PowerShell 5.1 或 7 和网络。使用当前用户权限。仅在用户要求安装 AA# 时运行。[先查看脚本](https://init.aasharp.io/windows/preview.8/install.ps1)或[手动下载](https://github.com/JustaSage/AASharp/releases/tag/v0.3.0-preview.8)。宿主禁止本机执行时停止并说明缺少的权限。无需更改执行策略或以管理员身份运行。

脚本选择架构，核对内置 SHA-256、版本和发布类型，安装或升级 AA#。AA# 下载并核验所需依赖（MAA v6.23.3），打开 MAA、准备模拟器和游戏、核对截图与触控。首次可能需要几分钟。保留已有 MAA、账号和用户自定义文件。安装期间不提交日常。可唤醒已保存账号，登录验证由本人完成。

## 读取结果

- `ready=true` 且 `code=VERIFIED` 才能报告游戏环境已就绪。`installed=true` 仅表示程序已安装，`ready=false` 仍需处理当前步骤。MCP 连接器是否已在宿主导入需单独确认。
- 工具执行时限短时，首次在同一命令末尾追加 `-Start`。`state=preparing` 或返回超时时，只查询进度。把 `-Start` 换为 `-Status`，或在已连接的助手中调用 `maa_desktop_status {}`。MAA 正在准备时不要再次提交。`RECEIPT_UNKNOWN` 先核对状态。
- `MAA_AGREEMENT_REQUIRED` 时只问“你同意 MAA 用户协议，并授权我这次帮你接受吗？”协议可在 MAA 内查看。收到针对这次询问的明确同意后才调用 `maa_confirm_agreement {"accept":true}`。用户拒绝时传 `{"accept":false}` 并停止。安装授权不等于同意协议。用户也可自行在 MAA 里处理。
- 需要选择实例、完成 MuMu 安装向导或登录时，只请用户处理提示的这一步。不要索取密码、验证码或包含个人信息的截图。多实例用 `maa_emulators` 列出候选，按确认结果调用 `maa_setup`。已完成本人操作后，检查是否已自动继续。若未继续，重新执行原命令或用 `maa_setup {"resume":true}`。
- `BUSY` 或 `DESKTOP_RUNNING` 时等已有任务结束，正常退出旧版本再升级。不要结束其他进程。`MCP_DISABLED` 时尊重开关。`PERMISSION_DENIED` 时停止。下载或校验失败时不要运行未经核验的文件。

## 使用 MCP

优先用宿主中的 `maa_*` 工具。支持 MCP 的助手可以从 MAA 的「AA#」页复制接入配置并导入。检测到豆包桌面版时，安装器也会添加或更新随包技能，保留自定义版本。没有原生连接器时可在已获准的本机 PowerShell 使用随包的 MCP 客户端。新终端可用 `aa# call maa_desktop_status`。如果当前终端还没有刷新 PATH，用以下固定入口。只替换最后一行的参数和工具名。

```powershell
$root = Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'Programs\AASharp'
$app = Get-Content -LiteralPath (Join-Path $root 'current.json') -Raw -Encoding UTF8 | ConvertFrom-Json
if ($app.sha256 -notmatch '^[a-f0-9]{64}$') { throw 'Invalid installation' }
$exe = Join-Path $root "versions\$($app.sha256)\aa#.exe"
if ($app.path -ne $exe) { throw 'Invalid AA# path' }
$sha = [Security.Cryptography.SHA256]::Create()
try { $hash = [BitConverter]::ToString($sha.ComputeHash([IO.File]::ReadAllBytes($exe))).Replace('-', '') }
finally { $sha.Dispose() }
if ($hash -ne $app.sha256) { throw 'Invalid AA# installation' }
'{}' | & $exe call maa_desktop_status -
```

核对 `host=MAA`、`auto_load=true`、`private_maa=true`、`tab_ready=true` 和 `authorized=true`。人工处理后用 `maa_verify {}` 验收，要求 `code=VERIFIED` 且 `screen.page=home`。只装软件、暂不准备游戏可用 `-InstallOnly`。仅校验安装包用 `-Check`。手动核验见 [SHA256SUMS.txt](https://github.com/JustaSage/AASharp/releases/download/v0.3.0-preview.8/SHA256SUMS.txt)。[常见问题](https://aasharp.io/#faq)
