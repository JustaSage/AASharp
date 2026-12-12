# MAA 桌面版和 Agent 共用队列

这是基于 MAA v6.23.3 的非官方本地集成。GUI 负责加载 MaaCore、管理连接、保存设置和运行任务。Agent 通过同一用户的本地文件请求和回执操作接入的 GUI。无需另装 maa-cli，不监听网络端口。一次只运行一个接入的 GUI。与普通 MAA 同时控制一个模拟器会冲突。首次启用前先让原来正在跑的任务结束。

## Windows 桌面版

Windows AA# 使用独立的官方 MAA 安装。按[Windows 安装指南](../../INSTALL.md)核对本次版本，从开始菜单启动 **AA#**，再按[原生 MCP 接入说明](native-mcp.md)连接宿主。运行安装包、CLI 和 MCP 都不需要 Python，也无需手工构建或更换 DLL。

- MAA 安装在 `%LOCALAPPDATA%\Programs\AASharp\MAA\MAA.exe`。AA# 不启动已有的普通版或便携版 MAA，不复制原配置、定时任务和 Profile。旧版 `MAA_SKILL_APP_PATH`、`MAA_GUI_EXE` 和 `Start-MAA.cmd` 不用于此流程。
- 独立桥接目录为 `%LOCALAPPDATA%\AASharp\state`。里面可能有截图、任务及回执。只授权可信的本机助手，不把目录设为共享盘、网络盘或同步目录。
- 在「设置」右侧的 AA# 页复制接入配置，重连后用 `maa_desktop_status` 核对版本、`host=MAA`、`auto_load=true`、`private_maa=true`、`tab_ready=true` 和 `authorized=true`。旧版也可能显示 `MAA with AA#` 标题和 `with AA#` 托盘提示，不能用这些标识代替上述检查。
- 按[环境配置](environment.md)确认模拟器和游戏。多账号使用固定实例，按需在 MAA 中设置各自的官方 Profile 和「开始唤醒」。先核对勾选任务、脚本和结束动作。安装验收只用 `maa_doctor` 和 `maa_verify` 检查，不切号、不跑任务。

安装后，双击上述目录的 MAA.exe 和从开始菜单打开 AA# 都能载入第五个标签页。直接打开 MAA 会遵循它的启动设置。AA# 打开时跳过启动后自动运行，避免在环境准备期间提交日常。定时设置见[定时执行](manual/06-schedule.md)。
