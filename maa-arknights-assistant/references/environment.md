# Windows 环境准备与恢复

仅适用于 Windows x64 和 ARM64。安装使用[一行 PowerShell 命令](../../INSTALL.md)。程序统一处理架构选择、校验、依赖准备和目标核对。助手使用 AA# MCP，不自行查找进程、选择端口、读写 MAA 配置、安装开发工具或取得管理员权限。

## 开始与继续

- 已安装时先用 `maa_desktop_status` 确认 AA# 就绪。`setup.state=preparing` 表示已有工作正在执行，只查进度。
- 需要准备环境时调用 `maa_setup {}`。接续当前版本的准备流程用 `maa_setup {"resume":true}`。AA# 保留目标实例和区服，原实例被替换时停止。没有可用接续记录时，重新核对目标再准备。
- 已有多个实例时，只有返回要求选择才询问用户。用 `maa_emulators` 列出候选，按确认结果提供 `index` 和 `client`。不试连其他实例。原来单独安装的 MAA 和设置不受影响。
- `BINDING_CONFLICT` 或 `TARGET_CHANGED` 表示现有绑定和目标不一致。保留现场，先核实。`BUSY` 时不要强行关闭 MAA。
- `MAA_AGREEMENT_REQUIRED` 时询问本人是否同意并授权本次代为接受。答复前不要执行。用户也可以在 MAA 查看和处理。任何登录、扫码或验证码都由玩家本人完成。不要收集凭据。

## 模拟器与游戏

AA# 通过 MuMu 的实例管理工具读取指定实例，按已有绑定、区服和游戏包选择目标。启用了应用保活时由 MaaCore 获取游戏显示屏并验证增强截图与触控。无需关闭保活。不要使用模拟器桌面图判断是否登录。模拟器安装向导、平台兼容性和系统确认可能需要本人操作。Windows ARM64 包不代表模拟器同样支持 ARM64。

官服、B 服和其他区服不能互换。`SELECTION_REQUIRED` 表示需要选择，`GAME_LOGIN_REQUIRED` 表示需完成游戏验证，`SCREEN_UNVERIFIED` 时检查游戏是否在首页。不要删除登录记录、清空缓存或复用其他 MAA 的配置。

## 验收

检查 `maa_desktop_status` 的版本、`host=MAA`、`private_maa=true`、`auto_load=true`、`tab_ready=true` 和 `authorized=true`。再用 `maa_verify` 确认 `code=VERIFIED`、`screen.source=MaaCore` 和 `screen.page=home`。安装成功、正在准备和游戏主页已经核实为不同状态。安装验收不消耗理智，不提交日常。宿主尚未导入 MCP 时如实说明。

[手动接入](native-mcp.md) · [定时执行](manual/06-schedule.md) · [连接排障](manual/02-emulator.md)
