# AA# 开发与测试

这里只用于开发。Windows 用户请按[安装指南](INSTALL.md)运行发布包，无需检查开发工具或构建桥接。

## 从源码构建 Windows 单文件版

使用 .NET 10 SDK，首次发布需要还原对应架构的运行时包。

```powershell
dotnet publish ./maa-arknights-assistant/cli/AASharp.csproj -c Release -r win-x64 -o ./dist/win-x64
Copy-Item -LiteralPath './dist/win-x64/aa#.exe' -Destination './dist/win-x64/AASharp-Setup-win-x64.exe'
& './dist/win-x64/aa#.exe' help
```

## 许可与独立复用

从源码树运行下列命令。审核工具使用 Python 3.11 或更高版本的标准库。它只读检查显式路径、文件头、许可副本、键帽图来源和 MAA 适配边界。新增文件需先核对来源与权利，再填入 [REUSE.toml](REUSE.toml)。不按目录或文件类型自动授予许可。

```powershell
python -B tools/check_licenses.py
python -B tools/check_licenses.py --json
python -B tools/check_licenses.py --list-cc0
python -B tools/check_licenses.py --export-sample AA-reuse.zip
dotnet run --project tests/standalone -c Release
```

`--json` 包含每个路径及对应表达式，包括许可文件本身。`--list-cc0` 只列能整体选择 CC0 的文件。列表说明许可范围，单个文件仍可能依赖项目中的其他代码。示例 ZIP 只导出经过独立编译验证的源码、测试项目、说明与许可，拒绝覆盖已有文件。解压到新目录后可直接执行上面的 `dotnet run`。另可用 [REUSE 工具](https://reuse.software/)运行 `reuse lint`。在无 Git 的源码压缩包中，先执行许可检查再生成产物。

### 测试依赖安装中断

`dotnet run --project tests/windows/install-native -c Release` 在临时目录中模拟两次中断、错误响应和缓存被替换。独立示例也包含纯内存的 HTTP 测试。二者默认都不访问下载源。

可用 `--official-maa` 测试本地 ZIP，包含切换来源、清理中断缓存和原文件未改动的断言。

可选的 `dotnet run --project tests/windows/install-native -c Release -- --resume-official-maa <当前架构官方完整包的绝对路径>` 需要联网。它先核对本机已有 ZIP，将除末尾 64 KiB 外的内容复制到临时缓存，再向固定的官方地址请求末段，按整包 SHA-256 验证、解压、检查登记和卸载。它不会启动游戏或使用真实安装目录。此测试要求下载源支持该范围请求。

`dotnet run --project tests/windows/cli-flow -c Release -- --test-setup-archive <当前架构官方完整包的绝对路径>` 用已校验的本地 ZIP 填充完整缓存，在同一条 MCP 连接上测试安装进度通知、状态查询与明确取消。它使用新建的测试目录，在交给 MAA 前停止，不需要联网、模拟器或游戏账号。

### 新功能怎样提供独立源码

本项目有权自行授权的新实现、文档、样例和测试默认选用 `CC0-1.0`。新增文件时先查贡献和引用来源，再按完整路径写入 `REUSE.toml`。已授出的许可继续有效。涉及上游内部实现或任务数据的部分保留原许可。给通用逻辑传入普通值或快照，避免在可复用文件里引入 MAA 程序集、游戏资源或用户数据。

确认可以独立编译后，在 `tests/standalone/Standalone.csproj`、`tests/standalone/Export.toml` 和 `tools/check_licenses.py` 的 `SAMPLE` 中列出文件，添加合成数据测试和使用示例。同步更新 `cli/AASharp.csproj` 的 `examples/` 资源和 `cli/Examples.cs` 的模块清单。主仓许可检查会比对示例元数据，发行检查会核对嵌入内容和独立项目的源文件。

使用开发版 preview.10 的 `aa# examples --export .\AA-examples.zip` 也可离线导出。相同源码的 Windows 版 CLI 与开发工具应生成逐字节相同的 ZIP。文件使用固定时间、相同的 DOS 属性和无压缩存储，UTF-8 源文件的 CRLF 统一为 LF。`tests/windows/check_cli_bundle.py` 以独立进程检查两条导出路径，单文件程序运行时无需 Python、SDK 或游戏环境。

运行 `aa# examples --verify .\AA-examples.zip --json` 核对给定的示例包，成功时返回 `EXAMPLES_VERIFIED` 和 SHA-256。`EXAMPLES_DIFFER` 表示内容与当前构建不完全相同，`EXAMPLES_UNREADABLE` 表示无法读取。不会解压文件，也不会写入目标。需要复测定时推演时，从已核对并解压的示例根目录运行 `dotnet run --project tests/standalone -c Release -- --check-clocks`。

请在 [ROADMAP.md](ROADMAP.md) 记录本轮问题、修复前后的验收、复用入口及剩余限制。合并发行物继续按[许可说明](maa-arknights-assistant/references/licensing.md)处理。

## 核对发行物

在发布每个架构后、下一次构建之前运行以下检查。PowerShell 7.2 以上可直接检查两个架构的托管程序集，无需启动 MAA。单文件功能测试须在能执行该架构程序的系统运行。

```powershell
pwsh -NoProfile -File ./tests/windows/check_distribution.ps1 -Architecture x64
python -B tests/windows/check_cli_bundle.py './dist/win-x64/aa#.exe'
& './dist/win-x64/aa#.exe' --licenses
```

从 Git 归档构建时，在发布命令中传入 `-p:SourceRevisionId=<40 位提交号>`，使安装包指向正确的源码。带更新签名的本地打包脚本 [Publish-Windows.ps1](packaging/Publish-Windows.ps1) 会从指定仓库的 HEAD 生成两个安装包、签名清单、完整源码、两份许可正文、`SOURCE.txt` 和校验值。构建普通安装包无需签名密钥。[发行核对表](packaging/RELEASE.md)说明了附件、版本与源码的对应关系。[许可说明](maa-arknights-assistant/references/licensing.md)区分了单个源文件与合并程序。

## 测试

Windows x64 和 ARM64 共用这份源码。ARM64 请把构建命令中的 `win-x64` 换成 `win-arm64`。其余平台暂不发布。开发时可在 Windows 运行以下检查。

```powershell
python -B -m unittest discover -s tests -v
dotnet run --project tests/native-accounts -c Release
dotnet run --project tests/native-diagnostics -c Release
dotnet run --project tests/windows/install-native -c Release
pwsh -NoProfile -File ./tests/windows/check_skill_client.ps1
pwsh -NoProfile -File ./tests/windows/check_bootstrap_process.ps1
python -B tests/windows/check_bootstrap_eof.py
pwsh -NoProfile -STA -File ./tests/windows/check_host_page.ps1
python -B tests/windows/check_plan.py (Get-Command dotnet).Source
python -B tests/windows/check_cli_flow.py (Get-Command dotnet).Source
python -B tests/windows/check_hosted_flow.py (Get-Command dotnet).Source
```

在隔离目录测试 GUI 时先用 `-p:AASharpFixture=true` 发布测试程序和桥接。测试程序只用于验证，用 `--bundle-info` 检查 `fixture`，切勿分发。对真实发布包运行 `tests/windows/check_cli_bundle.py`。可选的[持续集成示例](tests/check.yml.example)仅使用 Windows 运行器。真实 MAA 完整包测试可运行 `dotnet run --project tests/windows/install-native -c Release -- --official-maa <完整包绝对路径>`。

`check_skill_client.ps1` 默认解析 README、安装说明、技能和 MCP 手册里的每个完整 PowerShell 代码块，检查技能换成 CRLF 后仍在 16 KiB 以内。跨版本测试还会用 PowerShell 7 执行与仓库原文一致的技能模板，将安装根目录指向临时副本，核对中文搜索、离线回执和参数错误。用缺失、超长、损坏、被占用或路径不符的安装记录检查启动前的错误。用测试替身模拟启动延迟、读取被拒绝和发送后的回执丢失，检查写入字节、启动次数、资源释放、错误脱敏与 `submitted` 的取值。测试不读取用户的技能脚本，也不更改系统权限。

在准备新版本时，用上一版安装脚本锁定的源码和待发布源码分别执行 `dotnet publish maa-arknights-assistant/cli -c Release -r win-x64 -p:AASharpFixture=true -o <独立目录>`，再运行 `python -B tests/windows/check_skill_upgrade.py <旧测试程序> <新测试程序>`。该测试先核对两个程序均为测试版，在临时用户目录里检查三种宿主、回退、本地修改和删除文件。确认 `Installation.cs` 认识上一版的官方说明，并更新 [Windows 手动验收流程](tests/check.yml.example)中的上一版源码提交。测试构建禁止发行。

运行 `./tests/windows/check_installer_receipt.ps1 -PreviousFixture <旧测试程序> -FixtureExe <新测试程序>` 可核对完整安装脚本。在临时目录内，测试副本使用离线包、独立用户目录及测试构建的哈希，正式脚本仍拒绝测试构建。默认用损坏的离线依赖检查升级成功但依赖失败时的回执。给 `check_managed_startup.ps1` 增加 `-PreviousFixture <旧测试程序>` 则用同一流程升级并启动官方 MAA。需要两个不同版本的单文件测试构建，测试程序不能发布给用户。

`check_bootstrap_eof.py` 计时到短时 PowerShell 客户端退出、父进程读到输出结束。先用不启动程序的测试对象模拟 `Start()` 阻塞和权限拒绝，再让本地模拟程序延迟完成，检查普通调用、后台准备都只执行一次。PowerShell 7 分别运行默认和旧运行时兼容分支，Windows PowerShell 5.1 仍需单独验收。

要独立复用 [安装脚本](packaging/install.ps1) 中的 `Invoke-AASharpProcess`，只提取该函数。提供已经核实的 Windows 程序路径、参数数组和以毫秒计的等待时限。返回 `$null` 时命令是否已执行可能未知，请先核对状态。`-Queue` 的参数和快速回执约定属于 AA#。函数不下载文件，不修改执行策略。旧运行时会在需要处理重定向管道时使用自带的 `Add-Type`。

`check_host_page.ps1` 可独立检查 WPF 控件在不同宽度下的布局。给它加上 `-FixtureBridge <测试版 MaaGuiBridge.dll>` 会校验勾选、取消、变更范围和离开页面时撤销确认。`check_plan.py` 用模拟账号检查受保护的页面请求与 MCP 预览分离、过期提交拒绝、双号各执行一次。真实 MAA 只测试按钮状态，绝不点击运行。用 `-p:AASharpFixture=true` 和单独的 `--artifacts-path` 构建该测试版，详见 [Windows 测试流程](tests/check.yml.example)。它不需要网络，也不启动 MAA。

在可交互的 Windows 桌面，用 PowerShell 7 运行 `./tests/windows/check_managed_startup.ps1 -FixtureExe <测试版路径> -MaaZip <官方完整包路径>`，验证直接启动、唤醒参数、公告隐藏与恢复、运行预览及定时明细。测试使用一条 MCP 连接跨宿主重启查询，需要联网读取 MAA 公告。它使用新的临时安装目录，结束后显示目录位置，便于查看日志。

`aa# mcp --check --json` 的验收分三部分。`check_skill_upgrade.py` 验证离线、回退与损坏入口，`check_managed_startup.ps1` 在隔离安装中核对在线和控制关闭的结果，`tests/native-diagnostics` 核对拒绝、准备中、回执未知和脱敏。测试版把剪贴板写入留在进程内。页面验证会比对两次生成的标记和独立 MCP 客户端的状态，用 `-CheckLabelExpiry` 还可等待实际两分钟，复验过期和重新生成。自检通过不代表外部助手已导入配置。验收具体助手时，从该助手直接调用 `maa_desktop_status`。

开发版 preview.10 的新安装校验 `MAA-v6.23.4-win-x64.zip` 或 `MAA-v6.23.4-win-arm64.zip`。使用 [官方完整包](https://github.com/MaaAssistantArknights/MaaAssistantArknights/releases/tag/v6.23.4)。仍识别原先由 AA# 登记且组件匹配的 v6.23.3 安装。

验证 MAA 自行升级时，将 [v6.23.3](https://github.com/MaaAssistantArknights/MaaAssistantArknights/releases/tag/v6.23.3) 与 [v6.23.4](https://github.com/MaaAssistantArknights/MaaAssistantArknights/releases/tag/v6.23.4) 的 x64 和 ARM64 官方完整 ZIP 放入同一目录。保留下载时的文件名。

```powershell
python -B tools/check_maa_packages.py D:\Downloads\MAA
dotnet run --project tests/windows/install-native -c Release -- --maa-upgrade D:\Downloads\MAA
```

第一条离线核对四个 ZIP 的长度与 SHA-256，逐项比较内容并检查 [MaaUpgrade.json](maa-arknights-assistant/cli/MaaUpgrade.json)。维护者审阅版本变化后可加 `--write` 重新生成表。若上游删除文件、更改启动配置、变动程序清单或不同架构的资源有差异，需要先评估迁移方式。第二条只读取当前架构的两个完整包，临时解压旧版并用新版文件模拟增量更新。它检查原始和 AA# 管理的启动配置、混装、缺件、个人文件与卸载，整个过程不启动 MAA。

当完整包的资源与线上版本一致时，运行上述 WPF 测试并添加 `-CheckCurrentResources`。它核对首次启动和重启各有一次成功的原生检查、没有资源下载、内存和磁盘上的版本均未变动。它也检查未保存 CDK 时的启动提示。此选项与 `-CheckResourceUpdate` 互斥。

选择资源版本早于当前线上版本的 MAA 官方完整包，加上 `-CheckResourceUpdate` 可做联网回归。测试会核对 MAA 只检查和下载一次、加载后的时间与磁盘一致、重启不重复下载。最后只在测试目录切换到 Mirror 酱，验证没有 CDK 时不创建启动警告，且原生的程序和资源检查各执行一次。启动条件、空闲判断、凭据状态变化和重试间隔可用 `dotnet run --project tests/native-diagnostics -c Release` 离线测试。

MAA 6.23.3 和 6.23.4 的加载顺序为 `libloader`、AA#、WPF 主窗口。只有选择了 Mirror 酱、未保存 CDK、开启启动检查和自动下载时，AA# 才在启动提示判断期间临时将视图模型中的更新源设为 GitHub。MAA 开始检查时同步恢复原值，不调用配置写入接口。升级 MAA 时要复核此事件顺序、更新源和完整性修复流程。

在 Windows x64 上可运行[原生更新测试](tests/windows/check_maa_ota.ps1)。分别从 preview.9 和当前源码发布 `AASharpFixture=true` 测试程序。需要联网、可交互桌面、上游仍向 v6.23.3 提供已核对的 v6.23.4 增量包和新版游戏资源。

```powershell
./tests/windows/check_maa_ota.ps1 -PreviousFixture '.\old\aa#.exe' -FixtureExe '.\new\aa#.exe' -MaaZip 'D:\Downloads\MAA\MAA-v6.23.3-win-x64.zip'
```

测试使用全新目录。第一次由旧版启动，随后把旧测试进程留下的下载和说明移出测试 MAA 目录。升级 AA# 后，MAA 自行下载程序包、重载资源、保存待更新记录。测试核对增量包及其中 7 个程序文件与 39 个资源文件的 SHA-256 后正常重开 MAA。由 MAA 启动其更新器并重启，测试不直接调用更新器。最后检查组件摘要、说明原文、头像缓存、回退条件和本机 MCP。若上游包已变化，先重新核对版本与文件摘要。

MAA 在[升级后的首次启动](https://github.com/MaaAssistantArknights/MaaAssistantArknights/blob/v6.23.4/src/MaaWpfGui/ViewModels/Dialogs/VersionUpdateDialogViewModel.cs#L561-L595)跳过常规更新检查。AA# 等 MAA 处理完首次启动标记且空闲后补一次原生资源检查，沿用启动检查和自动下载开关。测试要求看到本次启动的成功响应，已加载版本与磁盘一致，且均不早于程序包和升级前的版本。资源已是最新时不得重复下载。

真实升级结束后，测试在同一份空白配置上模拟三次首次启动，隐藏版本说明并选择未配置 CDK 的 Mirror 酱。分别关闭启动检查或自动下载时，都不应请求资源。两项都开启时，应检查一次，保留更新源和显示偏好，不发起程序检查。

`tests/windows/check_maa_host.py` 还会关闭测试宿主，留下真实产生的 `windows.lock`。离线运行 `schedule --recent`、`status --recent`、带参考服和不带参考服的 `status --game-day` 时检查不会向已退出的 MAA 投递请求。重新启动后再验证在线参考服、可核对的配置名和定时状态。验收依据是实际请求与回执，不依赖机器的启动耗时。

验证[按游戏日看](maa-arknights-assistant/references/tasks.md#游戏刷新后完成了什么)时，独立示例检查固定偏移、闰日和边界。`tests/native-diagnostics` 在北京时间 03:10 对照官服和韩服，确保同一组 02:59 定时回执只在官服当前游戏日计入，原有本地日期结果保持两份。`check_host_page.ps1` 模拟跨过刷新点、同一分钟换服、参考服未知和旧查询晚返回。官方 MAA 隔离验收中，用开始于刷新前 5 分钟的模拟定时，对照面板、终端和 `maa_status` 的参考服、刷新时间、两类回执数量与跨日标记。核对两个同服测试配置的预览只显示一次刷新时间。

验证[今日回执](maa-arknights-assistant/references/tasks.md#今天跑过哪些任务)和[近 24 小时](maa-arknights-assistant/references/tasks.md#合看近-24-小时)时，先运行 `tests/standalone` 的本地日期与去重测试，再运行 `tests/native-diagnostics` 检查摘要完整性、保留上限、毫秒边界和两种来源的同号记录。`check_plan.py` 在中断和接续之间启动两轮，`check_maa_host.py` 通过单文件 MCP 客户端核对多次模拟宿主切换与原生定时记录。`check_host_page.ps1` 用模拟时刻验证跨午夜、时区变化和回执到期。`check_managed_startup.ps1` 在隔离的官方 MAA 中各写入一份虚构的已结束队列和定时记录，对照页面与 MCP 结果，切回「只看今日 AA#」后应只剩一条。核对两份原文未变化再移除。整个过程不提交游戏任务。

验证[按顺序选配置](maa-arknights-assistant/references/tasks.md#按顺序选配置)时，`check_host_page.ps1` 用 WPF 控件检查编号、重排和预览失效。`check_managed_startup.ps1` 在测试专用的官方 MAA 里先试原始配置，再临时加入两份虚构配置。它只勾选确认并检查按钮，随后调整顺序撤销确认，不点击运行。停止测试宿主后按原字节恢复配置。实际提交路径由 `check_plan.py` 使用模拟宿主验证，包含首次切换时日志轮转且缺少初始文件的情况。

## 历史安装维护

- [旧版 Python 部署与更新说明](https://github.com/JustaSage/AASharp/blob/2160fe3f88ed34e944dbb21a1faa9a4d34012605/README.md#skill-和-maa-的更新)仅供维护历史安装时参考。
