# Windows 定时执行与 AA# 自动加载

## 定时唤醒、开机启动和直接打开 MAA.exe

从 AA# 安装目录打开 MAA.exe，AA# 随进程加载。可在「设置」右侧找到 AA#。开机自启、定时唤醒和 MAA 切换配置后重启使用同一个程序。另行安装的 MAA 保持独立。AA# 退出后不会在后台再运行另一套定时器。

- MAA 留在托盘时，原进程执行定时任务。需要提前在 MAA「设置 → 定时执行」启用时间。
- 完全退出后，要让 Windows 提前启动 MAA，需要另启用「定时唤醒」。MAA v6.23.3 会尝试登记每天提前 5 分钟唤醒的任务。例如 00:02 执行，唤醒时间是前一天 23:57。必须有用户登录，休眠时还取决于电源策略和硬件，关机后无法唤醒。
- 直接双击和开机自启遵循 MAA「启动后自动运行」选项。AA# 打开 MAA 和官方定时唤醒会跳过这次启动自动运行，原生定时仍然有效。定时触发的是 MAA 自身队列，未自动安排 AA# 多账号轮换。
- 用 `maa_schedule` 或 `aa# schedule` 只读核对本地时间、当前配置、下一项计划和 Windows 登记。只有 `wake_registration=verified` 表示查到匹配的启动程序、参数和唤醒时间。登记后仍需满足系统唤醒条件。计划时间不证明任务已执行。

[官方定时执行说明](https://docs.maa.plus/zh-cn/manual/introduction/others.html#定时执行) · [定时唤醒源码](https://github.com/MaaAssistantArknights/MaaAssistantArknights/blob/v6.23.3/src/MaaWpfGui/Utilities/ScheduledWakeUp.cs#L159-L244)

## 过去 24 小时

从 Windows AA# preview.10 起，在「AA# → MAA 定时执行」选择「过去 24 小时」，或运行 `aa# schedule --recent`。MAA 已退出时，终端可查看保存的记录，不会拉起 MAA。助手在已连接的宿主调用 `maa_schedule {"view":"recent"}`。时间以电脑当前时区为准，跨午夜显示两端的日期。

- `recent.runs` 显示从原生定时入口实际进入队列的记录。`completed` 需要本轮开始时选中的任务都回报完成。`failed` 表示有任务报错，`stopped` 表示观察到停止，`running` 只用于当前进程正在跟踪的执行。`unverified` 包括跳过部分任务、切换配置时丢失结果或进程意外退出。没有证据时不要自动补跑。
- `recent.triggers` 单独列出触发日志。`triggered` 表示 MAA 检查到定时时刻，`skipped` 表示记录了配置不符而跳过。触发后仍可能被取消或启动失败。编号从 1 开始，不把同一分钟内手动运行的任务归到某个定时。
- `tracking=available` 说明当前宿主接上了可用的观察入口。缺少调用链、旧版宿主、轮换日志、程序未运行或进程切换都可能造成缺口。`log_state`、`storage`、`truncated` 提示日志、存储或显示限制。没有记录不能证明没跑过。`runs` 只确认 MAA 队列状态，不证明已登录某个游戏号，也不提供实际消耗。

AA# 在本机 `state/timer-history-v1.json` 保存最多 32 条最近观察，写入时淘汰超出 24 小时范围的记录。每条只含随机编号、时间、状态、配置名的 SHA-256 摘要和已知任务类型。仅当摘要能与当前活动配置或当前定时配置匹配时才显示名称。另从 `gui.log` 和 `gui.bak.log` 分别读取末尾最多 512 KiB，展示最多 16 条触发或跳过信息，忽略未写完的行和夏令时无法确定的本地时间。

核对依据见 MAA 6.23.3 的[定时处理](https://github.com/MaaAssistantArknights/MaaAssistantArknights/blob/v6.23.3/src/MaaWpfGui/ViewModels/UI/TaskQueueViewModel.cs#L1167-L1249)、[进入队列](https://github.com/MaaAssistantArknights/MaaAssistantArknights/blob/v6.23.3/src/MaaWpfGui/ViewModels/UI/TaskQueueViewModel.cs#L2571-L2597)和[状态事件](https://github.com/MaaAssistantArknights/MaaAssistantArknights/blob/v6.23.3/src/MaaWpfGui/States/RunningState.cs#L460-L465)。

## 未来 24 小时

从 preview.10 开始，在 MAA 的「AA# → MAA 定时执行」点击「未来 24 小时」，也可运行 `aa# schedule`。助手只需调用一次 `maa_schedule`。显示每项计划的下一次发生时刻，按本机时间排列。只读取 MAA 和 Windows 已有设置，不创建计划，也不会触发登录或任务。

**原生定时按 MAA 保存的任务执行。** AA# 单次运行的保护仓库、临时关卡和 `allow` 不适用于 MAA 自行启动的队列。明细中的药剂、源石、免费寻访和结束动作是可能发生的操作。需要改变定时的实际行为时，请在 MAA 中核对相应配置。

例如，主号定在 00:05，小号定在 00:06。若开启定时切换配置，MAA 会在 00:04 检查是否切到小号。即使两个开始时间不同，00:05 也可能已经选中小号。普通定时可能运行小号队列，强制定时发现配置不符则可能跳过。本功能会标明两份配置，只显示切号状态，不回传唤醒登录名。

| MCP 字段 | 含义 |
| --- | --- |
| `order` 和 `slots` | `order` 按计划时刻列槽位号。`slots` 保留 MAA 槽位顺序。`next` 取时钟仍可能匹配的第一项，仍需核对配置与冲突。 |
| `first_action` | 最早可能发生的切换配置或开始动作。有时属于稍后开始的另一项定时。手动任务的[运行预览](../tasks.md#开始前核对原生定时)也会提示这一时刻。 |
| `queue` | 所设配置的勾选任务、关卡与上限、可能的消耗、脚本或结束动作。缺少快照时保留定时信息并告警。 |
| `projected_profile` 和 `projected_queue` | 预计活动配置。普通定时可能运行另一份配置时，额外列出那份队列。 |
| `projection` | `scheduled` 表示未发现时间冲突，`preempted` 表示同分钟有更早槽位，`check_profile` 表示可能用错配置，`skip` 表示强制模式下配置不符。`clock_blocked` 表示当前进程的时钟不再匹配该次开始时间。 |
| `start_clock`、`switch_clock`、`wake_clock` | 分别标注开始、切换配置和唤醒的特殊时刻。`visited` 表示本分钟已到，`behind` 表示时钟回拨后尚未超过上次记录，`missing` 表示本地时间不存在，`ambiguous` 表示本地时间重复。Windows 唤醒只检查后两项。 |
| `start_preempted_by` 和 `switch_preempted_by` | 分别表示哪个槽位可能占用了启动或切换时刻。 |

推演假设 MAA 在计划时刻可操作，切换成功，当前配置保留到下次切换。临时勾选、预计时长、登录状态、系统休眠或手动修改均可能改变实际结果。只读预览不等于已执行。实际情况以 MAA 的任务记录为准。

### 定时遇到游戏刷新

[MAA 手册](https://docs.maa.plus/zh-cn/manual/introduction/others.html)提示服务器通常在 04:00 至 04:10 闪断更新，推荐把开始时间安排在 04:10 之后。AA# 保守地把 04:10 这一分钟也算入提醒，按**开始时间**判断。即使提前唤醒或切换配置落在这个时段，只要实际计划开始时间更晚，就不会仅因此提醒。

例如电脑使用北京时间，韩服定时 03:05 开始，相当于服务器时间 04:05。AA# 会提示可能闪断，建议排在本机 03:10 之后。时间只供参考，实际维护以游戏为准。不会自动改动定时、切换配置或开启强制执行。

- 每个可推演的 `slots[]` 记录在 `game_day` 中标明 `reference_client`、`server_start`、`game_date` 和本机时区的刷新边界。按预计活动配置判断。出现 `check_profile` 时先核对 `projected_profile`，它可能不同于设定的目标。
- `warnings` 出现 `GAME_RESET_WINDOW` 时查看对应槽位的 `reset_window.after_local`，其中包含本机 UTC 偏移。若本地时间会重复，分别检查两种偏移，可能受影响时标明 `ambiguous=true`，不推定唯一的游戏日期。
- 参考服未知、时钟不匹配、同分钟被抢占或强制模式预计跳过时，不推断该次开始的游戏日。没有提示也不能保证不会断线。已启动的长任务如果跨越刷新时刻，仍需单独核对。

## 调时或唤醒后怎样看下一次

例如，02:00 直接跳到 03:00 时，03:00 的开始时间仍然存在，02:58 切换配置的机会却消失了。AA# 会保留这项定时并提示核对实际配置。重复出现的时间只列一项，不推断会跑两次。预览按本地时钟向前列一天，调时当天经过的实际时长可能不同。

[MAA 6.23.3 的计时回调](https://github.com/MaaAssistantArknights/MaaAssistantArknights/blob/v6.23.3/src/MaaWpfGui/ViewModels/UI/TaskQueueViewModel.cs#L893-L921)在处理任务之前记录本地分钟。`last_timer_minute` 仅限当前进程。当前时间回拨时，`clock_behind=true`，该进程要等到超过上次记录才会继续检查。新进程和读取不到该字段的版本按配置推演。休眠错过的时间不自动补跑。

`next=null` 时先看 `enabled_count`。大于零说明仍有定时启用，请核对 `warnings`。本分钟已到不说明执行成功，也不说明被跳过，实际进度请查看「过去 24 小时」。

## 定时冲突、跨日和强制执行

MAA 最多检查 8 个定时槽位。同一分钟有多个匹配时，按槽位顺序处理第一个。指定不同配置时，可能提前 2 分钟重启切换配置。如果另一个定时恰好在此时启动，也可能错过。需要为切换、登录和前一轮结束留出时间。半选项具有临时性，重启后应复核。强制定时可能终止当前任务。普通定时遇忙可能错过，不能假设稍后自动补跑。

出现 `DUPLICATE_TIME` 或 `PROFILE_TIME_COLLISION` 时先核对两个槽位。出现 `PROFILE_MISSING` 时检查配置是否被删除或改名。AA# 没有替用户改变定时、停止现有任务或重复下发日常。实际运行结果以 MAA 日志和队列为准。

[定时匹配和执行逻辑](https://github.com/MaaAssistantArknights/MaaAssistantArknights/blob/v6.23.3/src/MaaWpfGui/ViewModels/UI/TaskQueueViewModel.cs#L1079-L1249)
