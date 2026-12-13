# Windows 单文件 MCP 接入

Windows 版只连接 `%LOCALAPPDATA%\Programs\AASharp\MAA\MAA.exe`，使用独立的 `%LOCALAPPDATA%\AASharp\state` 目录。不复用原 MAA，不复制其配置或 Profile。安装、CLI 和 MCP 均不依赖 Python。

从开始菜单打开 AA# 或双击上述 MAA.exe。在 MAA「设置」右侧的 **AA#** 页检查「允许本机助手通过 MCP 控制 MAA」，关闭后重启 MAA 也会保留选择。点击「复制接入配置」，按宿主格式导入。模型通过 MCP 使用工具，无需查找程序路径、指定安装包或运行 shell 命令。

宿主没有完整显示工具参数时，开发版 preview.10 可直接用 `maa_catalog {}` 读 `mcp_tools`，再传 `{"tool":"maa_plan"}` 查询本版定义。`tool.inputSchema` 与 `tools/list` 一致，`examples` 是参数示例，查询不执行示例或打开 MAA。`maa_start`、`maa_stop` 返回 `arguments_from`，需使用指定来源的真实回执。未知名称返回 `UNKNOWN_TOOL` 和可选工具列表。

安装器会为已检测到的豆包添加技能。宿主缺少原生连接器且已获准运行本机 PowerShell 时，按[技能里的完整调用模板](../SKILL.md#没有原生-mcp-连接器时)操作。模板默认查询 `maa_desktop_status`，预览全部账号时只将末行替换为 `} 'maa_plan' '{"scope":"all"}'`。`aa# call` 使用同一套 MCP 工具，输出 JSON，不向宿主注册服务。遇到权限拒绝时停止。

开发版模板为本机进程的启动预留 30 秒，启动完成后才向标准输入写入 JSON。这段时间不包括工具执行或游戏任务。失败时按阶段给玩家说明情况。

| 回执 | 含义与处理 |
| --- | --- |
| `stage=verify_installation`，`MCP_ENTRY_INVALID` | 安装记录或程序未能核实，参数未发出。请先检查安装状态。仅凭这个错误无法判断程序是否已经卸载。 |
| `stage=launch`，`submitted=false` | 客户端没有及时启动或未能启动，本次未发送参数。先检查本机启动情况。 |
| `stage=tool`，`RECEIPT_UNKNOWN` | 写入已经开始，未收到可信回执。请先核对状态，不要重复提交。 |
| 任何阶段的 `PERMISSION_DENIED` | 停止操作，请玩家检查本机与助手权限。`submitted=false` 表示尚未发送，`submitted=null` 表示送达情况未知。权限恢复后先只读核对，勿改用其他通道重发。 |

`maa_plan` 不会扫描账号。双号日常在 `maa_start` 后扫描并逐号唤醒，可用 `expected_accounts` 限定名单。`preserve_inventory=true` 会跳过可能消耗库存交付订单的基建任务。提交后用 `maa_status {}` 核对 `workflow.id` 和每个序号的 `receipts`，不要向 `maa_status` 传入 ID。

多配置预览优先看 [`review.game_day` 与各项 `game_day.sources`](tasks.md#今天有同类任务吗)，每份按各自参考服对照。`review.today` 和各项 `today` 保留本机日历日口径，两个范围不可相加。参考服缺失时标明已知范围，勿借用另一配置的时区或据此删改任务。

当 `review.game_day.reset_during_review=true` 时提醒玩家，`next_reset_at` 是所选配置中最早的下次刷新时刻。到点重新预览，之前的 `plan_id` 不能用于新游戏日。`PLAN_CHANGED` 且 `reason=game_day_changed` 时复查回执并重新确认。原请求若已提交，以 `PLAN_SUBMITTED` 返回的记录为准，不重试。

开发版 preview.10 的 `maa_start` 要求提供本次预览的编号。确认后直接把 `maa_plan` 返回的 `start_request` 作为参数，另加本次明确获准的 `allow`。两次调用可以来自不同客户端，需连接同一 MAA 宿主。缺少编号、设置变化、重复提交及回执不明的处理见[按确认过的计划启动](tasks.md#按确认过的计划启动)。

`maa_schedule` 的 `slots[].game_day` 说明原生定时预计属于哪个游戏日。`reset_window` 出现时解释[游戏闪断风险](manual/06-schedule.md#定时遇到游戏刷新)，给出带时区的 `after_local`。若 `maa_plan` 的 `review.native_timers.first.reset_window` 有值，风险对应 `start_at`，不要将提前切换配置的 `at` 当作实际开始。

## 接入自检

开发版 preview.10 可以直接在 MAA 的「AA#」页检查连接。

1. 点 **检查连接**。页面核对本机入口、工具清单、MAA 状态和控制开关。
2. 本机连通后点 **复制验证提示**，将复制的那句话发给助手。请保留当前标签页。提示中没有窗口标记，助手只需调用一次 `maa_desktop_status`，无需参数。
3. 对照助手返回的 `connection_label` 和窗口上的标记。若不同或缺失，先检查时间和接入配置。重新复制会更换标记。两分钟后、切走 AA# 标签页、再次检查或更改控制开关时，旧标记失效。

标记仅在当前 MAA 的内存中短暂保存。它用于人工核对一次状态回复，不能识别助手身份或证明采用了哪种接入方式，也不能授权、启用控制或执行任务。不要把它作为参数发回。如果助手没有这个工具，验证到此结束。

### 终端检查

开发版 preview.10 可在本机终端运行 `aa# mcp --check`，脚本加 `--json`。它启动与当前版本相符的 `maa-gui` 入口，分别核对逐请求协议信息和初始化会话的工具清单。只调用一次 `maa_desktop_status`，不会启动 MAA、写入连接器设置、重新截图或提交任务。整个检查最多等待 15 秒，失败时不重试。

| 结果 | 含义和下一步 |
| --- | --- |
| `LOCAL_MCP_OK` | 本机 MCP 与 MAA 已连通，允许控制。到实际使用的助手里调用 `maa_desktop_status`，确认该助手能访问工具。 |
| `DESKTOP_REQUIRED` | 本机工具能回应，MAA 尚未回应。若 `next_action=check_status` 先核对安装进度。否则可在确认 MAA 已关闭后打开 AA#。 |
| `MCP_DISABLED` | MAA 已打开，本机控制处于关闭状态。用户可在「AA#」页查看授权。 |
| `BRIDGE_INCOMPLETE` 或 `BRIDGE_UPDATE_REQUIRED` | 前者等 AA# 标签页加载，后者等任务空闲后退出 MAA 再从 AA# 打开。 |
| `MCP_CLIENT_CHANGED` 或 `MCP_ENTRY_INVALID` | 前者需使用当前版本并更新助手配置。后者需核对安装记录。不会从旧入口转交操作。 |
| `PERMISSION_DENIED` | 停止，查看宿主权限。不要切换通道。 |
| `MCP_CHECK_FAILED` 或 `MCP_CHECK_TIMEOUT` | 按 `stage` 定位启动、握手、工具清单、状态查询或退出阶段。未确认连通。 |

只有 `LOCAL_MCP_OK` 返回退出码 0。`transport_verified` 表示本机两种协议均已核对，`desktop_online` 和 `mcp_allowed` 分别表示桌面响应和控制开关，`null` 表示未知。`last_game_check_verified` 只反映上次游戏验收。无法从本机自检推断第三方助手是否导入配置，`external_client_checked` 始终为 `false`。

## 手动接入

以下步骤供手动接入的用户和开发者使用。将 `$exe` 设为已核验的 AA# Windows 可执行文件的完整路径。以下命令仅打印本机 MCP 配置，不修改宿主。从开发版 preview.10 起，终端与「AA#」页复制配置时都会核对当前版本的路径和完整文件哈希。即使从保留的旧版 preview.10 入口运行 `mcp --config`，也能得到当前安装的命令。安装记录损坏时不会输出可导入配置。

```powershell
& $exe mcp --config
```

将结果中的 `maa-gui` 项按宿主格式合并到现有配置。以下示例假设已核实的程序位于 `C:\Tools\AA#\aa#.exe`，实际路径以本机输出为准。

```json
{
  "mcpServers": {
    "maa-gui": {
      "command": "C:\\Tools\\AA#\\aa#.exe",
      "args": ["mcp"]
    }
  }
}
```

重新连接后，用 `tools/list` 核对 `maa_inventory`、`maa_emulators`、`maa_setup`、`maa_verify` 和现有的 `maa_wait_event`、`maa_stop`。先用 `maa_desktop_status` 核对本次版本、`host=MAA`、`private_maa=true`、`tab_ready=true` 和 `authorized=true`，再用 `maa_inventory` 盘点。缺少安装标志时停止操作，检查是否仍连着旧版。只在用户请求安装时使用 `maa_setup`。遇到需要本人操作的结果，待完成后用 `{"resume":true}` 继续。宿主拒绝访问时停止该操作并报告，不切换执行通道重试。

`maa_setup` 和 `maa_connect` 只在需要区分实例或客户端时指定 `index` 和 `client`。`maa_self_update` 仅检查更新，安装升级和回滚由用户在本机处理。`maa_desktop_status` 用于确认控制授权及准备进度。使用内嵌版时，`host` 为 `MAA`，`pid` 是当前 MAA 的进程号，`tab_ready` 表示第五页已加载。CLI 的 stdio 适配进程可以在任务提交后退出。`maa_screenshot` 成功时返回一个 PNG 图片块，文本和结构化结果中只保留图片元数据。升级或回滚导致可执行文件路径变化时，从新的文件再生成一次配置并重连。

`maa_updates` 只读查询 MAA 程序和游戏资源。支持实时状态的宿主会返回 `resource_update`。其中 `version_utc` 是 MAA 已加载的版本时间，`source` 是配置的更新源，`download_source` 是 AA# 本次调用的下载渠道，未知时为空。

`checking` 表示程序升级后首次启动正在补查游戏资源，`pending` 等待空闲，`updating` 和 `loading` 分别表示更新与加载。检查、更新或加载期间请勿关闭 MAA 或切换配置。`applied` 表示已加载新版本，`retry` 给出下次尝试时间 `retry_at`，`unverified` 表示暂未确认更新成功。MAA 自行处理检测与加载，助手无需持续运行。

当 `program_notice=mirror_requires_cdk` 时，MAA 提醒该更新源需要 CDK 才能更新程序。请单独查看游戏资源的 `state`。此提示不要求助手更改设置、索取凭据或点击对话框。

开发版在线时，`maa_updates.program_update.running_version` 来自运行中的 MAA。`state=restart_pending` 表示 MAA 已登记较新版本且本机有对应名称的非空文件。`target_version` 是下次启动拟应用的版本，`known_version` 仅说明 AA# 是否已适配这个版本号，未证明文件完整或更新成功。`no_package` 表示未登记包，`unverified` 表示无法核对。没有这个字段时不要猜测。查询不会下载或重启。

切换 Profile 可能重启 MAA。预览含 `review.program_update` 时先告诉用户。若 `maa_start` 返回 `PLAN_CHANGED` 且 `reason=pending_update_changed`，说明预览后待更新状态发生变化，未提交任务。先检查更新状态，再重新预览，不要复用旧的 `start_request`。

MAA 已退出时，用 `maa_inventory` 的 `maa.program_update` 查看安装目录中保存的状态。`source=saved` 使用 `installed_version`，不代表当前有 MAA 进程在运行。已核对待更新记录时也有 `target_version`。`maa_self_update {"view":"rollback"}` 返回的 `pending_maa_version` 指下次启动可能应用的版本，若上一版 AA# 不支持，`ROLLBACK_PENDING_UPDATE` 会提示保留当前版本。

普通 CLI 命令默认输出英文摘要，重定向和管道也保持该格式。脚本需要机器可读结果时显式传 `--json`。原生 `mcp` 始终使用标准输入输出传递 JSON-RPC，`mcp --config` 始终打印 JSON 配置，二者均不需要 `--json` 或 Python。

从 Python 版 `mcp_server.py` 或旧版命令迁移时，先备份宿主配置，再替换同一个 `maa-gui` 条目，只保留一套同名工具。保留其他 MCP 服务和原有 MAA 文件。

`maa_schedule {}` 读取原生定时，不会更改计划。检查自动加载时，用 `maa_desktop_status {}` 确认 `host=MAA`、`private_maa=true`、`auto_load=true`、`tab_ready=true` 和 `authorized=true`。

## 升级后仍连接旧版

更新或回退后，旧的 MCP 进程可能还在运行，第三方宿主也可能保留原命令。支持检查的客户端会在调用时返回 `MCP_CLIENT_CHANGED` 和 `refresh_mcp`。从当前 MAA 的「AA#」页复制配置，替换宿主中的 `maa-gui` 项并重新连接。AA# 不会替你改写其他应用的设置。尚在使用 preview.9 或更早的入口时，旧客户端没有这项提示，升级后请主动重新导入。

若 `maa_desktop_status.readiness.code` 为 `BRIDGE_UPDATE_REQUIRED`，请等待任务完成，退出 MAA 并从 AA# 重开。恢复连接后先查 `maa_status`，确认上一条任务是否提交过。

`maa_self_update {"view":"rollback"}` 只读检查本地上一版。`can_rollback`、`installed_version`、`candidate_version` 和已登记时的 `maa_version` 可用于解释结果。`next_action=keep_current` 时保留当前版本。`local_rollback` 表示用户可自行决定是否在本机回退。这个工具不接受 `apply` 或 `rollback` 操作参数。无参请求仍走原有的 AA# 更新检查。

## 只检查参数格式

接入新宿主时，可用 `maa_catalog` 检查一份准备发送的参数，无需启动 MAA。向它传入下面的对象即可。

```json
{"tool":"maa_status","arguments":{"view":"brief"}}
```

返回 `checked=inputSchema`、`valid=true` 和 `submitted=false` 时，表示格式符合工具定义。AA# 没有执行 `maa_status`。若只要看定义和示例，省略 `arguments`。无需在每次调用前检查。

如果把 `brief` 写成不支持的值，`argument_error.path` 会指出 `$.view`，`rule=enum` 表示要从 `expected` 给出的范围中选择。`$.profiles[1]` 表示第二个配置名，数组下标从 0 开始。无法识别的字段只列允许的名称。`INVALID_ARGUMENT` 和 `submitted=false` 表示本次请求未交给目标工具，按 `lookup` 查询定义即可。

这里只检查类型、必填字段、数组、枚举、编号格式和数值范围等已声明的限制。它不检查实际配置、参数间的业务约束、资源权限、预览有效期或用户同意。`valid=true` 不能代替授权或运行前的预览。若此前已经提交过任务，仍须核对那次提交的状态。

## 只查任务进度

Windows preview.10 支持 `maa_status {"view":"brief"}`。适合回答「两个号跑完了吗」或在助手重新连接后核对上一轮。只读一次当前状态，不拉起 MAA，也不要求原客户端持续在线。

- `live=true` 表示可核对当前 MAA 宿主。先看 `activity.state`，再看 `workflow.progress` 和各项的 `confirmed_at`。停止本轮仍使用 `activity.stop_request`。此查询不验证游戏画面。
- 接续后，`workflow.progress.confirmed` 和 `total` 只统计本轮。`progress.rotation.state=tracked` 时，用 `rotation.confirmed` 和 `rotation.total` 回答整次轮换的进度，已包含本轮。`unavailable` 时只报本轮，不能按同名配置拼接其他任务。
- `LIVE_STATUS_UNVERIFIED` 时，工具返回 `ok=false`、`live=false`。即使 `structuredContent.workflow` 保留已核实的旧回执，也不能据此推断当前游戏状态或直接接续。
- `workflow.progress.handoff` 表示有一条[切换配置的记录](tasks.md#切换配置时-maa-暂时离线)。`source=saved_checkpoint` 只说明已请求切换。`state=waiting` 或 `stopping` 时可稍后再查，保留原工作流编号，勿重新启动或提交。`phase=restore_profile` 时，队列完成和配置还原须分别报告。若 `live=false`，仍须说明实时状态未核实。
- `progress.profile_return.state=confirmed` 表示结束时回到了本轮起始配置。`unconfirmed` 表示队列已完成，需要另核对 MAA 的配置，勿重跑。`maa_wait_event` 中对应的提醒为 `kind=needs_attention`、`code=profile_return_unconfirmed`，不关联最后一份成功回执。
- 某份队列显示 `check` 时看[`review_step`](tasks.md#中断后该核对哪一步)。按 `next_action` 提醒玩家核对账号或任务结果。即使 `switch_confirmed=true`，也不能将后续队列报告为成功。
- 精简结果不含设备地址、任务设置、截图信息、日志、原始回执或安装进度。需要查看接续前的队列或完整诊断时用 `maa_status {}`。将 `progress.rotation.earlier` 与 `progress.items` 按 `rotation_index` 合看。[配置名缺失时按原序号报告](tasks.md#查看各账号的完成清单)。终端对应 `aa# status --brief` 和 `aa# status`，加 `--json` 可保留结构化的逐号记录。

要回答「今天先后跑了哪些」，使用 `maa_status {"view":"today"}`。`date` 和 `as_of` 表示本地日期和查询时刻。`runs` 是有回执的轮数，`confirmed` 是已核对完成的队列数。`items` 里的 `run` 只用于本次结果分组，`index` 只在该轮有效。不要把两者当作停止编号或游戏账号。

按 `confirmed_at`、`profile`（如有）和 `completed_tasks`（如有）说明[今日回执](tasks.md#今天跑过哪些任务)。`limited=true` 表示存在缺失、异常或超出保留上限。`check_latest=true` 时先核对最近一轮。这里的 `ok=true` 仅表示查询成功，不代表已连上 MAA、所有账号都执行过或可以自动接续。查原生定时另用 `maa_schedule {"view":"recent"}`。

问「从游戏刷新到现在」时，调用 [`maa_status {"view":"game_day"}`](tasks.md#游戏刷新后完成了什么)。默认读取当前配置的参考服，`client_source=active_profile`。离线或指定参考服时可用 `{"view":"game_day","client":"Official"}`，此时 `client_source=explicit`。遇到 `GAME_CLOCK_REQUIRED` 时按返回的 `clients` 列表确认参考服，使用规范名称，勿自行猜测。

- 说明 `reference_client`、`server_offset` 和 `game_date`。`since` 是本次刷新，`as_of` 是查询时刻，`next_reset_at` 是下次刷新，三者含各自的本地 UTC 偏移。查询包含从 `since` 到 `as_of` 的已确认回执，两端均计入。参考服只定义时间范围，其他服也可能出现。
- 游戏日与近 24 小时的计数和来源字段相同。按证据回答，勿自行推断每个账号的游戏内完成状态。

`timer_reset_crossings` 是游戏日完成清单里跨过参考服刷新点的 MAA 定时数量，已经包含在 `timer_confirmed` 中。`crossed_reset=true` 的行另有 `started_at`。预览时，`game_day.sources` 中定时来源的 `reset_crossings` 和 `crossing_tasks` 仅指匹配到的跨刷新定时及任务类型。不要把跨刷新队列的每个动作都算到完成回执所在的游戏日。没有标记也不能推断 AA# 队列的开始时间。

询问「昨晚到现在，自动和定时加起来跑了什么」时，调用 [`maa_status {"view":"recent"}`](tasks.md#合看近-24-小时)。按 `since` 到 `as_of` 的连续 24 小时回答，两个时间都含本地 UTC 偏移。只问今天时按本地日期筛选，不把昨晚的记录计入。

- `items` 按 `confirmed_at` 倒序。`source` 为 `aa_workflow` 或 `maa_native_timer`。`profile`、`completed_tasks` 缺失时保留未知。定时行没有 AA# 的 `run`、`index` 或 `scope`。
- `confirmed` 等于 `aa_confirmed` 加 `timer_confirmed`。`runs` 只统计 AA# 轮次。`other_timer_runs` 是另有记录、尚未核对为完成的定时数量。要查运行中、停止、失败或跳过的原因，用 `maa_schedule {"view":"recent"}`。
- 三种回执查询都不启动 MAA，不更改工作流。`limited`、`check_latest` 的处理与今日回执相同。未看到回执不能证明没执行过。

## 查看安装进度

Windows preview.10 的 `maa_desktop_status` 可附带 `guide_health`。AA# 每次只读核对已登记的助手说明。`matched` 统计当前版本，`outdated` 统计已识别的旧版，`preserved` 统计有修改或无法核实的文件，`missing` 统计已删除的说明。没有登记技能时，`not_registered` 不影响直接使用 MCP。请依照当前 `tools/list` 返回的定义使用工具，保留用户手动修改的内容。

开发版 preview.10 在 `maa_desktop_status` 中增加 `readiness`，直接运行 `aa# desktop-status` 会显示对应的英文摘要。查询不会启动 MAA、触发环境准备或运行日常。若调用宿主尚未就绪，旧接口仍可能返回 `ok=false`，请同时检查 `readiness.next_action`。

| 结果 | 下一步 |
| --- | --- |
| `PREPARING` | 只查进度。首次安装期间，MAA 还没有打开也可能处于这个阶段。 |
| `RECEIPT_UNKNOWN` | 上次请求可能已被接受，先看 MAA。不要重复提交。 |
| `DESKTOP_REQUIRED` | 打开已安装的 AA#。关闭 MAA 后不沿用上次的成功结果。 |
| `MAA_DOWNLOAD_SAVED` | 下载已保存。请等用户选择继续安装。 |
| `MAA_DOWNLOAD_FAILED` 或 `MAA_DOWNLOAD_TIMEOUT` | 告知网络错误。`transfer.can_resume=true` 时已保存进度。 |
| `INSTALLED` | AA# 已加载，尚未验收游戏环境。按需使用 `maa_setup`。 |
| `MCP_DISABLED` | 请用户在 AA# 页检查本机控制授权。 |
| `VERIFIED` 且 `ready=true` | 当前宿主上次验收通过。`verified_at` 是 UTC Unix 毫秒时间戳。要确认现在的游戏画面，另行使用 `maa_verify`。 |

同一条 stdio 连接上，即使 `maa_setup` 还没有返回，也可以发送 `ping`、`maa_desktop_status` 和 `maa_status`。根据各自的 JSON-RPC 请求 ID 接收响应，返回顺序可能与发出顺序不同。第二次准备、关闭 MAA、切换账号或启动任务等冲突操作会收到 `BUSY`，不会排队执行。`maa_stop` 仍可停止已有的任务队列。

关闭标准输入时，AA# 会继续处理已受理的那一次准备，直到交接完成或失败。此处指正常 EOF，宿主强制结束进程可能中断下载。要明确取消正在等待的准备请求，使用同一请求 ID 的 [MCP 取消通知](https://modelcontextprotocol.io/specification/2025-11-25/basic/utilities/cancellation)。下载期间可以保留可核对的部分。已开始的解压会安全收尾，已经交给 MAA 的动作无法撤回。再次连接后先用 `maa_desktop_status` 核对，不要重提。

需要实时显示的客户端可以按 [MCP 进度规范](https://modelcontextprotocol.io/specification/2025-11-25/basic/utilities/progress)在 `tools/call` 的 `params._meta.progressToken` 传入本连接中唯一的字符串或整数。[逐请求协商](https://modelcontextprotocol.io/specification/2026-07-28/basic/patterns/progress)时保留原协议元数据。令牌属于传输层，无须模型填写，不要放进 `arguments`。

AA# 只在客户端请求时为 `maa_setup` 发送 `notifications/progress`。`progressToken` 原样对应本次请求。`progress` 是已发送更新的递增序号，未设置 `total`。请直接显示 `message` 中的步骤与实际百分比。通知可能跳过中间数值，收到最终回执后结束。客户端未请求通知时仍可查 `maa_desktop_status`。不要根据进度消息推断环境已经通过验收。

**安装 MAA 时**，即使顶层为 `DESKTOP_REQUIRED`，也先看 `readiness`。如果 `next_action=check_status`，等待后再查即可。`readiness.transfer` 只在有可核对的下载或安装进度时出现。它与游戏任务的 `workflow.progress` 分开。

| 字段 | 含义 |
| --- | --- |
| `phase` | `connecting` 连接下载源，`downloading` 下载，`copying` 读取并校验离线 ZIP，`verifying` 校验下载包，`extracting` 解压，`installing` 完成安装，`saved` 已保存 |
| `bytes`、`total_bytes`、`percent` | 安装包的字节数与向下取整百分比。100% 只说明包的字节数已齐。接收完整响应时可能从零开始。 |
| `files_done`、`total_files`、`file_percent` | 仅逐个解压或核对文件时返回。这时展示此阶段的文件进度。解压和核对分别从 0 开始，目录不计入总数。 |
| `reused_bytes` | 本次下载沿用的前缀长度。已暂停且未继续时为零。 |
| `can_resume` | 仅 `saved` 为真。用户要求继续时，用 `maa_setup {"resume":true}` 并带回已明确选择的实例与客户端。用户也可以直接打开 AA# 继续。 |

用户只要求看进度时不要触发安装。收到 `PERMISSION_DENIED` 时先处理权限问题。即使有下载缓存，也不要凭缓存重试回执不明的任务。

顶层 `ok` 描述能否联系宿主。`readiness` 汇总该版本安装脚本的回执和当前宿主的进度。若单独进行的最后一次验收失败，该失败优先于同一请求早先的成功。收到新请求的结果后会更新显示。状态查询不会替玩家接受协议。
