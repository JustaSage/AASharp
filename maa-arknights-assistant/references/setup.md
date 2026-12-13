# MAA 桌面版和 Agent 共用队列

这是基于 MAA v6.23.3 的非官方本地集成。GUI 负责加载 MaaCore、管理连接、保存设置和运行任务。Agent 通过同一用户的本地文件请求和回执操作接入的 GUI。无需另装 maa-cli，不监听网络端口。一次只运行一个接入的 GUI。与普通 MAA 同时控制一个模拟器会冲突。首次启用前先让原来正在跑的任务结束。

## 安装回执

使用仓库里的 [Windows 安装脚本](../../packaging/install.ps1) 时，先看 `code` 和 `next_action`。`-Status -Json` 只检查这个版本，不会下载、安装或启动游戏。

- `COMMAND_TIMEOUT` 表示这次读取超时。验证安装包时可再次运行 `-Check -Json`，查询进度时可稍后再查 `-Status -Json`。
- `RECEIPT_UNKNOWN` 表示没有拿到可靠的安装、升级或环境准备回执。原请求可能还在运行。先查看 Windows 提示，再用 `-Status -Json` 核对。不要自动重复提交。安装状态未知时 `installed` 为 `null`，只读查询也可能暂时看不到新版本。
- `PERMISSION_DENIED` 表示当前用户或宿主不允许操作。停止并告知用户。

支持 MCP 的助手可直接查询 `maa_desktop_status` 的[安装进度](native-mcp.md#查看安装进度)。普通用户在终端使用 `aa# desktop-status`。关闭 MAA 后请从开始菜单重新打开 AA#，不必因没有活动窗口而重装。

## Windows 桌面版

Windows AA# 使用独立的官方 MAA 安装。按[Windows 安装指南](../../INSTALL.md)核对本次版本，从开始菜单启动 **AA#**，再按[原生 MCP 接入说明](native-mcp.md)连接宿主。运行安装包、CLI 和 MCP 都不需要 Python，也无需手工构建或更换 DLL。

- MAA 安装在 `%LOCALAPPDATA%\Programs\AASharp\MAA\MAA.exe`。AA# 不启动已有的普通版或便携版 MAA，不复制原配置、定时任务和 Profile。旧版 `MAA_SKILL_APP_PATH`、`MAA_GUI_EXE` 和 `Start-MAA.cmd` 不用于此流程。
- 独立桥接目录为 `%LOCALAPPDATA%\AASharp\state`。里面可能有截图、任务及回执。只授权可信的本机助手，不把目录设为共享盘、网络盘或同步目录。
- 在「设置」右侧的 AA# 页复制接入配置，重连后用 `maa_desktop_status` 核对版本、`host=MAA`、`auto_load=true`、`private_maa=true`、`tab_ready=true` 和 `authorized=true`。旧版也可能显示 `MAA with AA#` 标题和 `with AA#` 托盘提示，不能用这些标识代替上述检查。
- 按[环境配置](environment.md)确认模拟器和游戏。多账号使用固定实例，按需在 MAA 中设置各自的官方 Profile 和「开始唤醒」。先核对勾选任务、脚本和结束动作。安装验收只用 `maa_doctor` 和 `maa_verify` 检查，不切号、不跑任务。

安装后，双击上述目录的 MAA.exe 和从开始菜单打开 AA# 都能载入第五个标签页。直接打开 MAA 会遵循它的启动设置。AA# 打开时跳过启动后自动运行，避免在环境准备期间提交日常。定时设置见[定时执行](manual/06-schedule.md)。

## 版本和源码

运行 `aa# --version`，正式打包的版本号在 `+` 后带有 40 位 Git 提交号。`aa# --licenses` 显示当前程序随附的许可和第三方声明。可从对应的 [Release](https://github.com/JustaSage/AASharp/releases) 下载源码，核对提交号后按同一版本的构建文档操作。也可以把下列地址里的 `COMMIT` 换成该提交号。

- `https://github.com/JustaSage/AASharp/archive/COMMIT.zip`
- `https://github.com/JustaSage/AASharp/blob/COMMIT/BUILDING.md`

查看[当前许可说明](licensing.md)时请留意版本。例如 Windows [preview.9 的程序源码](https://github.com/JustaSage/AASharp/tree/f2375e9232aacd349a340dca0445bd9902dbb380)与后来更新的安装指南分属不同提交。自行修改或本地构建的版本请向提供者取得实际源码和修改记录。
