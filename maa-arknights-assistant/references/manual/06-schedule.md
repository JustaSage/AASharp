# Windows 定时执行与 AA# 自动加载

## 定时唤醒、开机启动和直接打开 MAA.exe

从 AA# 安装目录打开 MAA.exe，AA# 随进程加载。可在「设置」右侧找到 AA#。开机自启、定时唤醒和 MAA 切换配置后重启使用同一个程序。另行安装的 MAA 保持独立。AA# 退出后不会在后台再运行另一套定时器。

- MAA 留在托盘时，原进程执行定时任务。需要提前在 MAA「设置 → 定时执行」启用时间。
- 完全退出后，要让 Windows 提前启动 MAA，需要另启用「定时唤醒」。MAA v6.23.3 会尝试登记每天提前 5 分钟唤醒的任务。例如 00:02 执行，唤醒时间是前一天 23:57。必须有用户登录，休眠时还取决于电源策略和硬件，关机后无法唤醒。
- 直接双击和开机自启遵循 MAA「启动后自动运行」选项。AA# 打开 MAA 和官方定时唤醒会跳过这次启动自动运行，原生定时仍然有效。定时触发的是 MAA 自身队列，未自动安排 AA# 多账号轮换。
- 用 `maa_schedule` 或 `aa# schedule` 只读核对本地时间、当前配置、下一项计划和 Windows 登记。只有 `wake_registration=verified` 表示查到匹配的启动程序、参数和唤醒时间。登记后仍需满足系统唤醒条件。计划时间不证明任务已执行。

[官方定时执行说明](https://docs.maa.plus/zh-cn/manual/introduction/others.html#定时执行) · [定时唤醒源码](https://github.com/MaaAssistantArknights/MaaAssistantArknights/blob/v6.23.3/src/MaaWpfGui/Utilities/ScheduledWakeUp.cs#L159-L244)

## 未来 24 小时

从 preview.10 开始，在 MAA 的「AA# → MAA 定时执行」点击「未来 24 小时」，也可运行 `aa# schedule`。助手只需调用一次 `maa_schedule`。显示每项计划的下一次发生时刻，按本机时间排列。只读取 MAA 和 Windows 已有设置，不创建计划，也不会触发登录或任务。

**原生定时按 MAA 保存的任务执行。** AA# 单次运行的保护仓库、临时关卡和 `allow` 不适用于 MAA 自行启动的队列。明细中的药剂、源石、免费寻访和结束动作是可能发生的操作。需要改变定时的实际行为时，请在 MAA 中核对相应配置。

例如，主号定在 00:05，小号定在 00:06。若开启定时切换配置，MAA 会在 00:04 检查是否切到小号。即使两个开始时间不同，00:05 也可能已经选中小号。普通定时可能运行小号队列，强制定时发现配置不符则可能跳过。本功能会标明两份配置，只显示切号状态，不回传唤醒登录名。

| MCP 字段 | 含义 |
| --- | --- |
| `order` 和 `slots` | `order` 按发生顺序列槽位号。`slots` 保留 MAA 槽位顺序，`next` 为名义上最早的一项。 |
| `queue` | 所设配置的勾选任务、关卡与上限、可能的消耗、脚本或结束动作。缺少快照时保留定时信息并告警。 |
| `projected_profile` 和 `projected_queue` | 预计活动配置。普通定时可能运行另一份配置时，额外列出那份队列。 |
| `projection` | `scheduled` 表示未发现时间冲突，`preempted` 表示同分钟有更早槽位，`check_profile` 表示可能用错配置，`skip` 表示强制模式下配置不符。 |
| `start_preempted_by` 和 `switch_preempted_by` | 分别表示哪个槽位可能占用了启动或切换时刻。 |

推演假设 MAA 在计划时刻可操作，切换成功，当前配置保留到下次切换。临时勾选、预计时长、登录状态、系统休眠或手动修改均可能改变实际结果。只读预览不等于已执行。实际情况以 MAA 的任务记录为准。

## 定时冲突、跨日和强制执行

MAA 最多检查 8 个定时槽位。同一分钟有多个匹配时，按槽位顺序处理第一个。指定不同配置时，可能提前 2 分钟重启切换配置。如果另一个定时恰好在此时启动，也可能错过。需要为切换、登录和前一轮结束留出时间。半选项具有临时性，重启后应复核。强制定时可能终止当前任务。普通定时遇忙可能错过，不能假设稍后自动补跑。

出现 `DUPLICATE_TIME` 或 `PROFILE_TIME_COLLISION` 时先核对两个槽位。出现 `PROFILE_MISSING` 时检查配置是否被删除或改名。AA# 没有替用户改变定时、停止现有任务或重复下发日常。实际运行结果以 MAA 日志和队列为准。

[定时匹配和执行逻辑](https://github.com/MaaAssistantArknights/MaaAssistantArknights/blob/v6.23.3/src/MaaWpfGui/ViewModels/UI/TaskQueueViewModel.cs#L1079-L1249)
