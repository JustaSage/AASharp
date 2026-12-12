# AA# 开发与测试

这里只用于开发。Windows 用户请按[安装指南](INSTALL.md)运行发布包，无需检查开发工具或构建桥接。

## 从源码构建 Windows 单文件版

使用 .NET 10 SDK，首次发布需要还原对应架构的运行时包。

```powershell
dotnet publish ./maa-arknights-assistant/cli/AASharp.csproj -c Release -r win-x64 -o ./dist/win-x64
Copy-Item -LiteralPath './dist/win-x64/aa#.exe' -Destination './dist/win-x64/AASharp-Setup-win-x64.exe'
& './dist/win-x64/aa#.exe' help
```

## 测试

Windows x64 和 ARM64 共用这份源码。ARM64 请把构建命令中的 `win-x64` 换成 `win-arm64`。其余平台暂不发布。开发时可在 Windows 运行以下检查。

```powershell
python -B -m unittest discover -s tests -v
dotnet run --project tests/native-accounts -c Release
dotnet run --project tests/native-diagnostics -c Release
dotnet run --project tests/windows/install-native -c Release
python -B tests/windows/check_cli_flow.py (Get-Command dotnet).Source
python -B tests/windows/check_hosted_flow.py (Get-Command dotnet).Source
```

在隔离目录测试 GUI 时先用 `-p:AASharpFixture=true` 发布测试程序和桥接。测试程序只用于验证，用 `--bundle-info` 检查 `fixture`，切勿分发。对真实发布包运行 `tests/windows/check_cli_bundle.py`。可选的[持续集成示例](tests/check.yml.example)仅使用 Windows 运行器。真实 MAA 完整包测试可运行 `dotnet run --project tests/windows/install-native -c Release -- --official-maa <完整包绝对路径>`。

在可交互的 Windows 桌面，用 PowerShell 7 运行 `./tests/windows/check_managed_startup.ps1 -FixtureExe <测试版路径> -MaaZip <官方完整包路径>`，验证直接启动、唤醒参数、公告隐藏及恢复。测试需要联网读取 MAA 公告。它使用新的临时安装目录，结束后显示目录位置，便于查看日志。

选择资源版本早于当前线上版本的 MAA 官方完整包，加上 `-CheckResourceUpdate` 可做联网回归。测试会核对 MAA 只检查和下载一次、加载后的时间与磁盘一致、重启不重复下载。最后只在测试目录切换到 Mirror 酱，验证没有 CDK 时不创建启动警告，且原生的程序和资源检查各执行一次。启动条件、空闲判断、凭据状态变化和重试间隔可用 `dotnet run --project tests/native-diagnostics -c Release` 离线测试。

MAA 6.23.3 的加载顺序为 `libloader`、AA#、WPF 主窗口。只有选择了 Mirror 酱、未保存 CDK、开启启动检查和自动下载时，AA# 才在启动提示判断期间临时将视图模型中的更新源设为 GitHub。MAA 开始检查时同步恢复原值，不调用配置写入接口。升级 MAA 时要复核此事件顺序、更新源和完整性修复流程。

## 历史安装维护

- [旧版 Python 部署与更新说明](https://github.com/JustaSage/AASharp/blob/2160fe3f88ed34e944dbb21a1faa9a4d34012605/README.md#skill-和-maa-的更新)仅供维护历史安装时参考。
