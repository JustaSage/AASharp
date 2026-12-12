# AA# Health（可选）

这是单独安装的机器健康观测组件。AA# 的安装、模拟器操作、日常、CLI 和 MCP 均不依赖此服务。服务只观察当前机器上带有桌面标记的 AA# 进程，并通过本机 ETW 提供状态。它没有网络接口、命令入口或启动其他程序的能力，不读取用户配置、账户、截图或日志。观察数据不能用作身份或授权凭证。

## 安装和移除

只有机器管理员明确选择时才单独安装适用于 Windows x64 的 AA# Health MSI。核验发布来源和校验值后，双击安装包并阅读说明，Windows 会请求管理员授权。服务安装在系统 Program Files 的 AASharpHealth 目录，名称 AASharpHealth，以 LocalService 身份延迟自动启动。服务异常退出后最多依次重启两次，间隔为 30 秒、120 秒，一天无故障后计数复位。

通过 Windows「设置 → 应用 → 已安装的应用 → AA# Health (optional) → 卸载」移除。Windows Installer 会停止并删除服务，保留用户的 AA#、MAA、模拟器和游戏。单独移除用户版 AA# 不会删除机器级组件。

## 诊断范围

Windows ETW 提供程序为 AASharp-Health。服务每 30 秒及会话切换时记录一次状态。事件 1 代表当前观察到的桌面实例，仅包含会话号和进程号。事件 2 包含物理控制台会话号、桌面助手数量和无法核对的进程数量。会话号 -1 表示没有物理控制台。事件 3 记录会话号与 Windows 会话变化类型。事件 4 仅记录观测失败的 HRESULT。没有 ETW 订阅时不会生成独立日志文件。未观测到助手不等于游戏离线，仍需用 AA# 自身的验收结果判断。

## 构建与核验

开发者可用 .NET 10 SDK 及 WiX Toolset 3.11 运行本目录的 build.ps1。构建不安装、不启动、不控制任何服务。MSI 使用 Windows Installer 标准服务表。tests/check.ps1 只读打开 MSI 数据库，并运行隔离的桌面标记与事件测试。发布应同时附上校验值与对应源码。

## 许可

本目录的 [AA# Health 原创源码、构建脚本与测试](https://github.com/JustaSage/AASharp/tree/main/maa-arknights-assistant/bridge/service)可按 CC0-1.0 或 AGPL-3.0-only 使用。服务项目不编入 MAA、桥接或账号任务表，测试只在自己的进程中使用 AA# 的标记代码。两份许可全文都随 MSI 提供。

MSI 整体没有 CC0 声明。.NET 运行时及 ServiceController 和 EventLog 组件按各自许可提供，见随附的 LICENSE.TXT 与 THIRD-PARTY-NOTICES.TXT。WiX UI 和生成工具的条款见随附的 WiX-LICENSE.txt 和 [WiX 3.11.2 源代码](https://github.com/wixtoolset/wix3/tree/wix3112rtm)。
