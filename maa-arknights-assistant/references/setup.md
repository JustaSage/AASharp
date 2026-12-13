# MAA 桌面版和 Agent 共用队列

AA# 是非官方本地集成。preview.9 使用 MAA v6.23.3。开发版 preview.10 新安装使用 [MAA v6.23.4](https://github.com/MaaAssistantArknights/MaaAssistantArknights/releases/tag/v6.23.4)，仍识别由 AA# 安装的完整 v6.23.3。GUI 负责加载 MaaCore、管理连接、保存设置和运行任务。Agent 通过同一用户的本地文件请求和回执操作接入的 GUI。无需另装 maa-cli，不监听网络端口。一次只运行一个接入的 GUI。与普通 MAA 同时控制一个模拟器会冲突。首次启用前先让原来正在跑的任务结束。

## 安装回执

使用仓库里的 [Windows 安装脚本](../../packaging/install.ps1) 时，先看 `code` 和 `next_action`。`-Status -Json` 只检查这个版本，不会下载、安装或启动游戏。

- 开发版脚本使用 `-Start -Json` 时，若后台准备很快结束，直接报告本次结果。`PREPARING` 只表示仍在准备，不能据此判断游戏已经就绪。客户端退出后，稍后用 `-Status -Json` 查询即可。不要再次发起准备。
- 开发版脚本在安装器提供信息时，`skill_sync` 会列出本次升级同步的说明数量。旧版安装器可能只报告 `doubao`。这个字段不会改变依赖安装或游戏验收的结果。
- 在 preview.10 程序中，`-Status -Json`、`aa# bootstrap --status --json` 和 `maa_desktop_status` 还会重新读取已登记的说明，只返回 `guide_health` [数量与状态](native-mcp.md#查看安装进度)。它与本次安装记录分开，用户在安装后编辑说明也可以核对。状态 `review` 表示可检查助手说明，无需因此重复安装。
- `COMMAND_TIMEOUT` 表示这次读取超时。验证安装包时可再次运行 `-Check -Json`，查询进度时可稍后再查 `-Status -Json`。
- `RECEIPT_UNKNOWN` 表示没有拿到可靠的安装、升级或环境准备回执。原请求可能还在运行。先查看 Windows 提示，再用 `-Status -Json` 核对。不要自动重复提交。安装状态未知时 `installed` 为 `null`，只读查询也可能暂时看不到新版本。
- `PERMISSION_DENIED` 表示当前用户或宿主不允许操作。停止并告知用户。开发版安装脚本返回 `next_action=review_host_policy`、`requires_user=true` 和 `retryable=false`。不要切换通道或重复提交。只有用户处理完权限问题后，才用 `-Status -Json` 重新核对已装版本。

例如，`stage=setup`、`installed=true`、`ready=false` 和 `skill_sync.updated=1` 一起出现时，告诉用户「AA# 已安装，已更新一份助手说明。准备 MAA 时访问被拒绝，请检查当前用户和宿主权限。」此时无法断言 MAA 已就绪，也无需重新安装 AA#。

如果在核对文件、升级或读取安装记录时就被拒绝，`installed=null` 表示安装状态未知。`stage=upgrade` 表示升级阶段，`verify_installation` 表示复核安装记录，`status` 表示查询进度。`win32_error` 只在取得明确系统错误码时出现。`-Status` 不会触发下载。

支持 MCP 的助手可直接查询 `maa_desktop_status` 的[安装进度](native-mcp.md#查看安装进度)。普通用户在终端使用 `aa# desktop-status`。关闭 MAA 后请从开始菜单重新打开 AA#，不必因没有活动窗口而重装。

## 依赖下载中断

开发版 preview.10 在安装 MAA 时保留本次下载的部分内容。网络恢复后继续安装即可。下载仍有进展时不会因为总时长超过 10 分钟而中断。连续 90 秒没有进展会超时，整包本地校验不占用这段时间。安装脚本或助手自身的等待时限与下载进度分开，若只丢失了回复，请先查询状态。有完整缓存时先在本机校验。同一次安装中，如果部分文件拼接后校验失败，会从头重新下载一次。只有官方固定版本、架构、长度及 SHA-256 全部匹配时才可安装。

安装期间在终端执行 `aa# desktop-status`，也可以查询 `aa# bootstrap --status --json` 的 `transfer` 或 `maa_desktop_status` 的 [`readiness.transfer`](native-mcp.md#查看安装进度)。这几种查询都不会继续下载或启动 MAA。`can_resume=true` 表示有已保存的内容，用户决定继续时才能发起下一次安装。

在安装窗口中可以查看已下载的字节量、百分比和续传用到的内容。要离开时点 **暂停下载**，等保存结束后关闭提示。下次从开始菜单打开 **AA#**，点 **继续下载**。完整的本地缓存会显示 **校验并安装**。临时缓存无法确认归属时，本次下载不提供暂停。进入校验、解压和登记后请等待窗口完成操作。解压和逐文件核对各自显示已完成文件数和百分比，切换步骤时进度会重新从 0 开始。

**已有官方 ZIP 时**，选择 **选择本地 ZIP…**，选取窗口列出的完整包。开发版 preview.10 对应 `MAA-v6.23.4-win-x64.zip` 或 `MAA-v6.23.4-win-arm64.zip`。已发布的 preview.9 仍按安装窗口选择 v6.23.3。无需解压，选错时可以重选，取消选文件会回到安装确认窗口。AA# 核对包的长度与摘要，原 ZIP 不会被改动。选择本地包不会在失败时自行切换到联网下载。

已安装 AA# 时也可运行 `aa# bootstrap --install-only --maa-zip "D:\Downloads\MAA-v6.23.4-win-x64.zip"`，按当前架构换成实际的本地绝对路径。此操作安装依赖并打开 MAA，不验收游戏。MCP 不接收本地 ZIP 路径。

[下载源可以忽略范围请求](https://www.rfc-editor.org/rfc/rfc9110.html#section-14.2)。AA# 会将完整响应从头处理，只有[起点和总长相符的分段响应](https://www.rfc-editor.org/rfc/rfc9110.html#section-14.4)才会接在已有内容后面。旧版本、来源不明或被替换的缓存不会用于续传。安装成功和标准卸载时只清理可核对归属的缓存。此功能只用于 MAA 依赖，离线 ZIP 与 AA# 自身升级仍单独校验。

## Windows 桌面版

Windows AA# 使用独立的官方 MAA 安装。按[Windows 安装指南](../../INSTALL.md)核对本次版本，从开始菜单启动 **AA#**，再按[原生 MCP 接入说明](native-mcp.md)连接宿主。运行安装包、CLI 和 MCP 都不需要 Python，也无需手工构建或更换 DLL。

- MAA 安装在 `%LOCALAPPDATA%\Programs\AASharp\MAA\MAA.exe`。AA# 不启动已有的普通版或便携版 MAA，不复制原配置、定时任务和 Profile。旧版 `MAA_SKILL_APP_PATH`、`MAA_GUI_EXE` 和 `Start-MAA.cmd` 不用于此流程。
- 独立桥接目录为 `%LOCALAPPDATA%\AASharp\state`。里面可能有截图、任务及回执。只授权可信的本机助手，不把目录设为共享盘、网络盘或同步目录。
- 在「设置」右侧的 AA# 页复制接入配置，重连后用 `maa_desktop_status` 核对版本、`host=MAA`、`auto_load=true`、`private_maa=true`、`tab_ready=true` 和 `authorized=true`。旧版也可能显示 `MAA with AA#` 标题和 `with AA#` 托盘提示，不能用这些标识代替上述检查。
- 按[环境配置](environment.md)确认模拟器和游戏。多账号使用固定实例，按需在 MAA 中设置各自的官方 Profile 和「开始唤醒」。先核对勾选任务、脚本和结束动作。安装验收只用 `maa_doctor` 和 `maa_verify` 检查，不切号、不跑任务。

安装后，双击上述目录的 MAA.exe 和从开始菜单打开 AA# 都能载入第五个标签页。直接打开 MAA 会遵循它的启动设置。AA# 打开时跳过启动后自动运行，避免在环境准备期间提交日常。定时设置见[定时执行](manual/06-schedule.md)。

## 升级与回退

开发版 preview.10 可以识别 AA# 安装的 MAA 从 v6.23.3 自行更新到 v6.23.4。更新由 MAA 执行，AA# 核对原始安装记录、程序组件、启动配置和必要任务表。正常更新后无需重新安装或重新配置账号。若提示 `MAA_DESTINATION_OCCUPIED`，先等 MAA 更新结束并退出后重试。仍然提示时请保留目录和配置，避免强行覆盖混装或未知版本。

从 Windows preview.10 起，用新版安装包更新时，会检查 AA# 登记的助手目录，包括豆包、Codex 和 WorkBuddy。只更新能通过完整内容校验的官方 `SKILL.md`。已登记后自行删除的说明不会被重建，手动修改、路径无法核实的文件以及同目录下的其他内容都会保留。安装包也会按原有规则识别豆包。

重复打开同一份安装包时可直接打开已安装的 AA#。只有实际升级才需要退出 MAA。`install --upgrade` 遇到文件完全相同的安装会返回 `current`。遇到 `VERSION_CONFLICT` 时，先看 `version_relation` 和 `next_action`。下表以安装包相对已安装程序的版本为准。

| `version_relation` | 处理方式 |
| --- | --- |
| `newer` | 有可用的新版本。确认要升级后，等任务结束并退出 MAA，再用该安装包运行 `install --upgrade`。 |
| `same` | 版本号相同、文件不同。保留现有版本，从开始菜单打开 AA#。 |
| `older` | 已安装的版本更新。使用现有程序。 |
| `unknown` | 版本无法比较。核对安装记录和安装包来源，不要强制覆盖。 |

`+` 后的提交号不作为升级顺序。旧版安装包可能没有 `version_relation` 字段，一行安装脚本仍会交给原安装器核实。

- `install --upgrade --json` 返回 `skills.updated`、`matched`、`preserved` 和 `missing` 数量。`preserved` 表示有说明无法确认来自官方或已被修改。此时请保留自己的内容，对照当前版本的手册核对工具参数。
- 先用 `aa# self-update --check-rollback` 或 `maa_self_update {"view":"rollback"}` 在本机检查能否回退。检查不联网、不启动 MAA、不切换版本。`ROLLBACK_MAA_VERSION` 表示当前 MAA 与旧客户端的兼容性无法确认。`ROLLBACK_COMPONENT_UNAVAILABLE` 表示旧组件缺失或已改动。两种情况都应继续使用当前版本，保留 MAA 和配置。
- 退出 MAA 后，`aa# updates` 可从安装目录读取已保存的待更新状态。出现 `ROLLBACK_PENDING_UPDATE` 表示旧版 AA# 无法确认支持下次启动的目标版本，请保留当前 AA#。出现 `ROLLBACK_UPDATE_UNVERIFIED` 时请核对 MAA 更新设置，勿手工删除文件。回退预检和实际执行都检查一次。
- `can_rollback=true` 时，用户可在本机运行 `aa# self-update --rollback`，也兼容 `self-update '{"rollback":true}'`。执行前重新检查，条件变化就停止。回退只恢复 AA# 和本次本地升级替换且之后未被修改的官方说明，数量见 `skills.restored`。MAA 版本保持原样。安装记录中只为上一版保留核实过的官方说明，不保存用户自行修改的内容。
- 更新后在对应宿主刷新技能并重连 MCP。手动导入的 MCP 路径需按新版接入信息更新。通过签名清单切换版本时若看到 `check_after_restart`，请在重新打开 AA# 后核对宿主说明。自动更新 MAA 游戏资源不会写入助手说明。

## 版本和源码

运行 `aa# --version`，正式打包的版本号在 `+` 后带有 40 位 Git 提交号。`aa# --licenses` 显示当前程序随附的许可和第三方声明。可从对应的 [Release](https://github.com/JustaSage/AASharp/releases) 下载源码，核对提交号后按同一版本的构建文档操作。也可以把下列地址里的 `COMMIT` 换成该提交号。

- `https://github.com/JustaSage/AASharp/archive/COMMIT.zip`
- `https://github.com/JustaSage/AASharp/blob/COMMIT/BUILDING.md`

查看[当前许可说明](licensing.md)时请留意版本。例如 Windows [preview.9 的程序源码](https://github.com/JustaSage/AASharp/tree/f2375e9232aacd349a340dca0445bd9902dbb380)与后来更新的安装指南分属不同提交。自行修改或本地构建的版本请向提供者取得实际源码和修改记录。
