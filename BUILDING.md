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

- 基础测试使用 `python3 -B -m unittest discover -s tests -v`。Mac 可设置 `MAA_TEST_VISION=1` 检查合成画面的离线 OCR。执行 `MAA_MAC_INTEGRATION=1 python3 tests/test_macos_bridge.py` 会下载固定版本的源码与运行库、构建隔离的 GUI 模型，使用模拟设备回调。Windows 的 .NET 测试步骤见[可选的 GitHub Actions 示例](tests/check.yml.example)。当前仓库未启用自动工作流。

## 历史安装维护

- [旧版 Python 部署与更新说明](https://github.com/JustaSage/AASharp/blob/2160fe3f88ed34e944dbb21a1faa9a4d34012605/README.md#skill-和-maa-的更新)仅供维护历史安装时参考。
