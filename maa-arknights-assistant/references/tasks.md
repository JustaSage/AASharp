# 桌面版任务和设置示例

先调用 `maa_plan` 核对计划。明确范围并确认授权后再调用 `maa_start`。正式执行由正在运行的 MAA 接管。plan 不启动模拟器，不查账号列表。没有传 task 时使用当前队列，传 task 时只执行一个指定类型的条目。如果 GUI 中有多个同名任务，先查实际配置，工具无法在有歧义时替玩家选一条。

## 运行预览

Windows AA# preview.10 起，在 MAA 的「AA# → 运行预览」中可选择当前账号、全部已登录账号、所有官方配置，或[按顺序选配置](#按顺序选配置)。点「查看预览」。勾选「保护仓库」会列出本次准备跳过的任务和临时设置。更改配置后需要重新预览。预览不写配置、不扫描登录页、不创建工作流。打开 AA# 后也可以在终端使用以下命令。

| 要核对的内容 | 终端 | MCP 的 `maa_plan` 参数 |
| --- | --- | --- |
| 当前号，临时关闭切号 | `aa# plan` | `{}` |
| 同一队列轮流执行，按每号显示消耗 | `aa# plan --all` | `{"scope":"all"}` |
| 检查所有官方配置，包含尚未设置好的配置 | `aa# plan --profiles` | `{"scope":"profiles"}` |
| 只检查两份指定配置，按指定顺序开启仓库保护 | `aa# plan --profiles "主号" "小号" --protect` | `{"scope":"profiles","profiles":["主号","小号"],"preserve_inventory":true}` |

`--protect` 也能用于 `aa# plan` 和 `aa# plan --all`。以上选项只用于预览。`maa_start` 使用 `profiles` 范围时必须显式提供玩家选定的配置全名和顺序。禁止把全部配置的检查结果直接当作启动授权。

切换到其他配置可能触发 MAA 重启。若 `review.program_update` 提示程序包待安装或无法核对，先用 `aa# updates` 或 `maa_updates` 查看正在运行和待生效的版本。预览后待更新状态因下载完成或包被替换而改变时，原预览失效，返回 `pending_update_changed`。确认新计划前不会提交任务。检查仅对比状态和版本号，不判断同名文件的内容是否改变。

先读 `review.state`，再逐项看 `review.items`。每项会给出任务顺序、跳过的任务、作战次数上限、连战、需授权项目、其他可能的消耗和干扰运行的脚本或结束动作。`uses` 包含已授权的项目，`missing_allow` 只列仍需授权的项目。`issues` 和 `conflicts_with` 按配置说明问题，不返回唤醒登录名。某个配置无效时整批返回 `PROFILE_CONFLICT`，不会提供一份悄悄删减过的执行清单。

| 状态 | 如何处理 |
| --- | --- |
| `blocked` | 先处理冲突，或等待当前任务完成。不要代为关闭脚本、改配置或删除登录记录。 |
| `needs_approval` | 核对逐号消耗。有明确授权时才可添加相应 `allow`。 |
| `scan_pending` | 尚未扫描账号。`expected_count` 只代表用户预期，开始后才核实名单。 |
| `ready` | 配置检查通过。启动时仍要核对实际设备、队列和资源状态，预览不保证任务成功。 |

关卡可能受周计划、备选关卡和剿灭设置影响。次数上限与连战倍率不整除时会提示。达到掉落目标或理智不足也可能提前结束。普通药的数量不含临期药。另见 MAA 的[理智作战说明](https://github.com/MaaAssistantArknights/MaaAssistantArknights/blob/v6.23.3/docs/zh-cn/manual/introduction/combat.md)。

### 按顺序选配置

1. 在 MAA 为每个账号准备好[官方配置](manual/03-accounts-daily.md#按官方-profile-轮换)。进入「AA# → 运行预览」，选「按顺序选配置」。初始为空，未勾选时不能预览或运行。这里列出 MAA 配置名，不读取游戏登录列表。
2. 按想要的顺序勾选。例如先选「晚班」，再选「早班」，晚班旁是 1，早班旁是 2。取消勾选后再选会排到末尾。点「重新读取」可更新名单并清空选择。离开标签页也会清空。
3. 点「查看预览」，核对顺序、任务、授权、定时和今日回执。某份配置有冲突时，整批保持停止。若要排除它，取消勾选并重新预览。
4. 想直接在页面运行，先勾选「保护仓库」再预览。检查通过后，勾选确认，点击「运行所选 … 份配置」。每份都可能消耗现有理智。切换配置时 MAA 会重启并接续，全部完成后恢复起始配置。

更改名单、顺序或保护设置会立即取消旧确认。未开启保护时只供预览。选「所有官方配置」也只检查，不会自动全选。需要执行其他任务或额外资源授权时，可按[确认过的计划](#按确认过的计划启动)交给助手。

### 今天有同类任务吗

预览官方配置时，AA# 只对照本次名单里的同名配置。比如「早班」上午通过 AA# 领过奖励，中午又由 MAA 定时完成过作战。晚上的计划仍含两项时，预览会在「早班」下面分两行提示来源、任务类型、匹配的回执数量和最近确认时间。只唤醒过、只有定时触发日志或任务失败都不会算作完成。

预览按每份配置自己的[游戏日](#游戏刷新后完成了什么)对照。比如北京时间 03:10，官服尚未刷新，韩服刚刷新。若两份配置均在北京时间 02:59 完成过同类任务，当前游戏日只计入官服那份。预览会标明另一份回执在刷新前。当前打开的配置不会替其他服决定日期。

助手用 `maa_plan` 的下列字段。

- `review.game_day` 汇总各自游戏日，`as_of` 是共同查询时刻。`matching_profiles` 统计有同类任务的配置数，每份只算一次。`unknown_profiles` 表示有回执缺少任务明细，可能与前者重叠。`unavailable_profiles` 是无法确定参考服的配置数量。
- `review.items[].game_day` 给出 `reference_client`、`game_date`、上次刷新 `since` 和下次刷新 `next_reset_at`。`sources` 只列有同类任务或缺少明细的来源。无可靠参考服时不生成该项，界面会标明仅能核对本机今天。
- `review.today` 和每项 `today` 仍按 Windows 日历日汇总。两个视图可能包含同一份回执，切勿相加。原生定时仅对照可见的过去 24 小时。预览剩余配置时，两个范围均标明 `includes_native_timers=false`，原生定时单独按[中断时刻](#中断后只继续剩余配置)核对。
- 两个范围共用相同的来源格式。`source` 为 `aa_workflow` 或 `maa_native_timer`，`matching_tasks` 按本次计划排序且不含唤醒，`count` 按匹配回执计数，`last_match_at` 是最近一次匹配时间。`unknown` 表示缺少明细的回执数，`limited` 提示记录可能不完整。

`current` 和 `all` 无法从配置名推断这次登录的是谁，不提供该对照。没有匹配时也不能推断某项没做过。同名配置可能更换账号。同类任务也可能更改关卡或消耗上限。预览不会据此跳过、补跑、沿用授权或改动 MAA 设置。

### 开始前核对原生定时

例如，现在是 23:55。上次已完成主号，打算用 `aa# plan --remaining` 接续小号。若 MAA 定在 00:05 执行另一份配置，最早可能在 00:03 就切换。AA# 在同一次预览中提醒这两个动作里哪个先到。它不推算日常需要多久，也不会替你暂停或重排定时。

助手直接读取 `maa_plan` 的 `review.native_timers`。预览只取当前宿主的定时设置，不另查账号、日志或 Windows 计划任务。需要完整时间表时再看[未来 24 小时](manual/06-schedule.md#未来-24-小时)。

- `state=upcoming` 时，`first.at` 是本地时间，`first.action` 区分 `switch_profile` 与 `start`。`first.start_at` 是对应的计划开始时间。`first.ambiguous=true` 表示本地时钟会重复这个分钟。
- `first.profile_relation=in_review` 表示定时配置也在本次预览中，同名配置不能证明同一游戏账号。`other_profile` 表示另一份配置，回执省略其名称。`active` 表示届时的活动配置，可能随轮换变化。
- `forced=true` 时，原生定时可能中断手动任务。普通定时在忙碌时可能跳过。本轮的仓库保护和临时设置不改变 MAA 原生定时。提醒不授予权限，也不会阻止确认本轮计划。
- `off` 表示确认没有启用的定时。`unavailable` 表示无法可靠读取设置。`check_schedule` 表示有定时，但当前没有可预告的动作。配置、时间和进程都可能改变，启动前可重新预览。

### 按确认过的计划启动

从 Windows preview.10 起，原生 MCP 和 `aa# call` 的 `maa_start` 都需要本次预览的 `plan_id`。手动使用 `aa# start` 仍按当时的 MAA 队列执行。旧版 preview.9 没有这一项保护。

1. 调用 `maa_plan`，例如 `{"scope":"profiles","profiles":["主号","小号"],"preserve_inventory":true}`。只检查全部配置或存在阻塞项时不会返回 `start_request`。
2. 核对任务、关卡、次数和消耗。确认玩家要执行后，把返回的 `start_request` 整体作为 `maa_start` 的参数。只可另外传本次明确获准的 `allow`。预览的授权不会带到启动请求中。预览指定的 `expected_accounts` 只保留校验值，无需重传名单。
3. AA# 在入队前复核工作流、设备、有效队列和配置中的登录名。变更后会返回 `PLAN_CHANGED`，重新预览并说明变化后再确认。`PLAN_REQUIRED` 表示缺少预览编号，`PLAN_ARGUMENTS` 表示提交参数与预览不一致。不要删掉编号重试。

同一个 MAA 宿主内可跨 MCP 客户端提交。AA# 在内存中保留最近 64 份可提交的预览，每份最长 15 分钟，关闭 MCP 控制或重启 MAA 后失效。`PLAN_SUBMITTED` 会给出最近一次对应任务的编号和状态。`PLAN_EXPIRED` 也可能表示此前已经提交。两者和任何不确定回执都要先用 `maa_status` 核对，避免重跑。

多配置和剩余配置预览用 `review.game_day.latest_reset_at` 与 `next_reset_at` 标明当前各服游戏日重叠的时间段，前者是最晚的上次刷新，后者是最早的下次刷新。它们只表示这份对照适用的时间，不改变各配置自己的回执起点。若 `reset_during_review=true`，界面会提前标出 15 分钟内的刷新点。

例如官服和韩服一起预览，北京时间 02:59 到 03:00 时韩服先换日。旧预览不能继续确认。页面会清掉旧回执和确认，助手会收到 `PLAN_CHANGED` 与 `reason=game_day_changed`。系统时钟回拨到这个时间段之前也需重新预览。此检查限于尚未提交、带游戏日对照的预览。已开始的队列不受影响。重复提交已登记的同一份预览仍优先返回 `PLAN_SUBMITTED`。

当 `review.native_run_tracking=true` 时，AA# 还会核对预览以来是否开始过另一轮 MAA 任务。即使该任务已执行完、队列设置也没有变化，旧预览仍会失效。若 `PLAN_CHANGED` 同时提示 `check_run`，先核对执行结果和消耗，再决定是否重做预览。普通连接检查不计为一次队列执行。

这项检查只覆盖 AA# 能从 MAA 读取的设置和运行状态。`current` 无法据此确认玩家是否在游戏里手动换号，`all` 仍要在启动时扫描实际登录列表。

### 保护仓库

**直接在 AA# 页运行**　选「当前账号」或「全部已登录账号」，勾选「保护仓库」，点「查看预览」。核对任务和理智消耗后，再勾选确认，点击「运行当前账号」或「运行全部已登录账号」。仅勾选不会启动。使用全部账号会在启动后核对游戏内的登录列表，按原有全账号规则同步名单并逐号运行。

切换范围、取消保护、收起预览或离开 AA# 页面都会取消确认。预览最长保留 15 分钟。提交前会复核队列和配置，发生变化时请重新预览。执行指定配置时可[按顺序选配置](#按顺序选配置)，也可以给助手提供全名和顺序。页面上的保护只适用于从这次预览发起的任务。MAA 主页的「开始」和原生定时任务仍使用各自设置。

三个范围均支持 `preserve_inventory=true`。按各自队列保留唤醒、作战、公招检查、访问好友及领奖，排除基建交单、库存保持和非常规任务。关闭用药、碎石、免费寻访、信用购物等开关。**已有理智仍可能消耗。** 保护选项不能同时请求使用资源。保护后没有可执行日常的配置不会只切号后返回成功。`stage` 快捷设置仍仅用于 `scope=all`。

未启用保护时，[库存保持](https://github.com/MaaAssistantArknights/MaaAssistantArknights/blob/v6.23.3/docs/zh-cn/manual/introduction/depot-maintain.md)独立于理智作战检查用药和碎石。普通补给需要同时打开总开关和具体计划的开关，并指定正数。临期药单独核对。AA# 不能核对时会阻止该任务，也可按玩家要求临时排除 `{"overrides":{"DepotMaintain.IsEnable":false}}`。

## 当前日常和全部账号日常

当前号只用 `{"scope":"current"}`。全部已登录账号用 `{"scope":"all"}`，各号按当前 GUI 的同一套计划执行。若玩家要跑各自不同的官方配置，在 Windows 用 `{"scope":"profiles","profiles":["主号","小号"]}`，全名从 `profiles` 获取。两种轮换都会等待该号的“开始唤醒”成功后才提交其余日常。

如果任务中启用了不希望使用的补给或抽取，可加下方临时覆盖。只传本次实际要执行的任务已有的字段。以下示例按 Windows 桥接编写。

```json
{"scope":"all","overrides":{"Fight.UseMedicine":false,"Fight.UseExpiringMedicine":false,"Fight.UseExpireMedicineForActivity":false,"Fight.UseStone":false,"Award.FreeGacha":false}}
```

## 单独刷图

“1-7 最多刷三次，不吃药、不碎石。” 从能代理的游戏主界面开始。

```json
{"task":"Fight","overrides":{"Fight.StagePlan":["1-7"],"Fight.TimesLimit":3,"Fight.EnableTimesLimit":true,"Fight.Series":1,"Fight.UseMedicine":false,"Fight.UseExpiringMedicine":false,"Fight.UseExpireMedicineForActivity":false,"Fight.UseStone":false,"Fight.EnableTargetDrop":false}}
```

“这次最多用一瓶药。” 本次请求额外传 `"allow":["medicine"]`，同时把 Fight.UseMedicine 改为 true、Fight.MedicineCount 改为 1，并保持 Fight.UseExpiringMedicine 为 false。药和石头要分别授权，allow 只表达玩家本次意图，不会主动改动开关。全账号的上限会逐号应用。单个账号的预算不要复制到所有账号。

## 全账号单独作战

Windows 上两个已登录账号各刷 1-7 最多一次，只用现有理智。以下两个掩码是示例，替换成玩家授权的完整登录列表。先用 `maa_plan` 核对 `sync=false`、`expected_count=2`、任务只有 Fight、`missing_allow` 为空，获准后用返回的 `start_request` 提交一次 `maa_start`。

```json
{
  "scope": "all",
  "task": "Fight",
  "expected_accounts": ["123****1001", "123****1002"],
  "overrides": {
    "Fight.StagePlan": ["1-7"],
    "Fight.EnableTimesLimit": true,
    "Fight.TimesLimit": 1,
    "Fight.Series": 1,
    "Fight.UseMedicine": false,
    "Fight.UseExpiringMedicine": false,
    "Fight.UseExpireMedicineForActivity": false,
    "Fight.UseStone": false,
    "Fight.EnableTargetDrop": false,
    "Fight.UseWeeklySchedule": false,
    "Fight.UseOptionalStage": false,
    "Fight.UseCustomAnnihilation": false
  }
}
```

`expected_accounts` 只约束名单，不决定顺序，也不代替扫描。仅当玩家明确要跑设备上所有已登录账号且未限定名单时才省略。启动时扫描不完整、名单不一致或有歧义都不会提交切号或作战。每号先等 StartUp 切号成功，再单独运行 Fight。不创建或切换 Profile，不调用 sync，不运行已勾选的其他日常。

要求一关一次时保留单个关卡、次数限制和一倍连战，关闭目标掉落、备选关卡及周计划。其他次数按玩家要求逐号设置。普通药、临期药、活动临期药相互独立，旧版 Windows 桥无法报告活动临期药时要更新并重新加载桥。用 `status` 核对每个序号的 switch 和 task 回执，实际通关次数另看结算记录，某号失败不要整批重跑。

## 修改 GUI

```json
{"changes":{"Infrast.DormThreshold":35,"Infrast.UsesOfDrones":"PureGold","Mall.Shopping":false}}
```

```json
{"changes":{"Recruit.MaxTimes":3,"Recruit.UseExpedited":false,"Award.IsEnable":true}}
```

以上是 configure 请求。可用 settings 查看实际支持的字段。IsEnable 控制勾选。日常文件由 GUI 的 ConfigFactory 延迟写盘。工具回读运行中模型，不并行编辑文件。不要用此接口输入程序路径、命令或凭据。不同 GUI 的字段并非一一对应，不支持的键会拒绝。任务机制和例外见 [MAA 任务手册](manual/04-tasks.md)。

## 查看各账号的完成清单

从 Windows AA# preview.10 起，`maa_status.workflow.progress.items` 按执行顺序列出每份配置或账号的结果。`scope=all` 按本轮序号区分账号，`scope=profiles` 显示配置名。先核对 `workflow.id`，避免把上一轮记录认成 MAA 正在执行的另一轮。

接续后，`progress.confirmed`、`total` 和 `items[].index` 仍以本轮为准。假设最初选了五份，完成两份后接续一次，又完成一份后再次接续，最后一轮完成两份时可以这样读。

| 范围 | 已核对的队列 | 从哪里看 |
| --- | --- | --- |
| 本次接续 | 2 / 2 | `progress.confirmed`、`progress.total` |
| 之前两轮 | 3 | `progress.rotation.earlier_confirmed` |
| 整次轮换 | 5 / 5 | `progress.rotation.confirmed`、`progress.rotation.total`，已含本轮 |

只有明确提交「继续剩余配置」才会关联前后两轮。`rotation.state=tracked` 时，`rotation.runs` 是提交轮数，`items[].rotation_index` 是最初选择时的顺序。MAA 切换配置引起的重启不另计一轮。独立开始的同名配置和原生定时不参与统计。旧版记录、留存范围以外或无法核对的回执会显示 `rotation.state=unavailable`，不推算总数。能否继续仍只看当前状态和 `can_preview_remaining`。

看完整清单用 `maa_status {}`。`progress.rotation.earlier` 列出接续前确认的任务和时间，`run` 从第一次提交起编号，`index` 是该轮的序号。把这些行与 `progress.items` 按 `rotation_index` 排序，就能还原最初的轮换顺序。历史名称只在当前 MAA 的配置名单中核对。配置已改名或无法读取时，保留原序号，不猜测账号。`view=brief` 省略 `earlier` 明细。

AA# 页和终端的文本摘要最多列 12 份，优先保留正在处理或需要核对的那一份。需要逐项查看更长的清单时，用 `aa# status --json` 或完整 MCP 查询。

`workflow.progress.timeline` 标明 AA# 提交和最后更新的本地时间，`source=aa_workflow`。完成项的 `confirmed_at` 来自该项最后一张已核对的回执，格式含 UTC 偏移。`confirmed_day_offset` 为 0 表示今天，−1 表示昨天。按 Windows 本地日历计算，与游戏每日刷新时间无关。缺少时间、时钟回拨导致顺序矛盾或旧记录没有分项时间时，不从整轮更新时间推算各号完成日期。队列核对和接续规则不受影响。

例如某个账号的回执包含 `"completed_tasks":["StartUp","Award","Fight"]`，可报告已完成唤醒、领奖和作战。只有完整队列通过核对、提交的任务顺序与 MAA 的完成结果一致时才列明细。同类任务只列一次。未执行完、回执不匹配或旧记录证据不足时省略这个字段。字段缺失表示没有可核对的明细，不能据此断言某项任务没有执行。

`completed_tasks` 不提供作战次数、实际消耗、物品变化或掉落。不要用预览上限、当前配置或后来修改的任务勾选推算，也不要为补明细重跑队列。

## 今天跑过哪些任务

Windows 开发版 preview.10 可在「AA# → 当前任务」点「今日回执」，或运行 `aa# status --today`。列表按确认时间倒序。展开时，开始新一轮、收到新的完成回执、任务结束或本地日期变化都会刷新。需要重新核对配置名称时可手动点「刷新」。收起或离开页面后停止更新。助手可调用 [`maa_status {"view":"today"}`](native-mcp.md#只查任务进度) 获取查询时刻的记录。这个查询不会启动 MAA、提交队列或改变接续位置。

例如早班完成后中断，晚班由另一轮接续完成。如果两份都在今天确认，今日回执会列出两行。若早班昨天就已完成，今日回执只列晚班，整次轮换仍可显示两份都已完成。

```text
21:39 · 晚班 · 唤醒、领奖
09:17 · 早班 · 唤醒、作战、领奖
```

- 以每份队列最后一张已确认回执的 Windows 本地日期为准。23:59 提交、00:02 才收到回执会计入新的一天。游戏每日刷新时刻和过去 24 小时是另外两种范围。
- 一份队列可能只含一项任务。同名配置重复运行会分别展示。配置可能换过登录名，全账号列表的序号也可能改变。不同轮次不能靠名字或序号认定是同一玩家。
- 这里只统计 AA# 发起的任务。手动从 MAA 主页启动的队列不在这里，原生定时另查 `aa# schedule --recent`。没有记录时先查最近一轮进度和 MAA 日志，勿据此补跑。

**本机记录**　每次提交新任务时，AA# 将过去 48 小时内至多 128 份回执摘要随下一轮写入本机 `workflow.json`。停止使用时没有定时清理，升级前已被覆盖的结果无法找回。今日查询也最多显示 128 份。历史摘要使用配置名哈希，另存轮次标识、范围、序号、时间、任务类型和完整性校验信息。不会再复制登录名、设备地址、请求、截图或资源授权。能与本轮清单或运行中的 MAA 配置名称对应时才显示原名。当前任务自身仍保留接续所需的信息。

如果本次查询能确定对应的 MAA 已退出，AA# 会直接读本机记录。无法核对名称时显示序号或「配置名待核对」，不从其他 MAA 副本取名。重开 MAA 后重新查询即可核对名称。应用启动或切换配置时，若暂时没有宿主，先保留未知状态。

### 游戏刷新后完成了什么

在「AA# → 当前任务 → 今日回执」点「按游戏日看」，或使用 `aa# status --game-day` 合看 AA# 和 MAA 原生定时的完成回执。比如按官服计时，凌晨 00:10 查询还能看到昨晚 23:58 的回执。到 04:00 就进入新游戏日。队列在 03:59 启动、04:01 确认完成，会列入新的游戏日。回执无法说明队列中每个动作发生在哪一侧。

- 默认按正在运行的 MAA 配置确定参考服。退出 MAA 后仍可指定，例如 `aa# status --game-day Official`。终端的客户端名不区分大小写，`official` 与 `Official` 等效。MCP 按列出的规范名称传参。读不到客户端或终端名称拼写有误时会提示选择。查询不会启动 MAA、切换配置或重复执行任务。
- 若 MAA 定时 03:55 开始、04:05 完成，面板会标「跨刷新」，同时列出起止时间。只按选定参考服判断。预览只提示其中与本次计划相同的任务类型。每份队列只计一次。需要知道作战发生在哪一天时请核对 MAA 日志。AA# 已保存的旧摘要只有确认时间，不补猜开始时间。
- 面板展开后会跟随服务器刷新、当前配置的客户端以及完成回执变化。无法读到参考服时会清除之前的结果。点「只看今日 AA#」可回到本机日期，收起再打开也会恢复默认范围。
- 依据 [MAA v6.23.3 的游戏时间定义](https://github.com/MaaAssistantArknights/MaaAssistantArknights/blob/v6.23.3/src/MaaWpfGui/Extensions/DateTimeExtension.cs#L26-L42)，服务时间每日 04:00 换日。`Official`、`Bilibili`、`txwy` 用 UTC+08:00，`YoStarJP`、`YoStarKR` 用 UTC+09:00，`YoStarEN` 用 UTC−07:00。本机时区只影响显示，夏令时切换不会移动服务器的刷新点。
- 结果标出游戏日期、上次和下次刷新对应的本机时间。只按确认时间筛选，可能包含其他服务器的回执。配置名无法确认当时登录的玩家。缺少回执时先核对进度和日志，勿据此补跑。
- 来源、保留上限和未确认的定时记录与下方的 24 小时视图相同。未结束的定时按开始时间统计，结束的定时按结束时间统计。直接从 MAA 主页手动启动的任务不在这两类记录中。

### 合看近 24 小时

凌晨想看昨晚的任务，在「AA# → 当前任务 → 今日回执」点「合看近 24 小时」。命令行用 `aa# status --recent`，助手用 [`maa_status {"view":"recent"}`](native-mcp.md#只查任务进度)。例如下列两份队列都已完成。

```text
近 24 小时 · 截至 12-13 08:00 · 已确认 2 份队列（AA# 1，MAA 定时 1）
12-13 06:30 · MAA 定时 · 早班 · 作战
12-12 23:59 · AA# · 晚班 · 领奖
```

- 按确认时刻倒序，含查询时刻往前整 24 小时的边界。即使跨午夜或本地时钟回拨，也按实际经过的时长计算。面板展开时，AA# 进度或 MAA 定时结果变化会刷新，时间范围按分钟向前移动。点「只看今日 AA#」或收起再打开可回到本地日历日。
- 两类回执分别核对。同一份记录的副本只计一次。来源不同，即使配置、任务和完成时间相同也保留两行。MAA 里手动点击开始的任务不在这两个来源中。
- AA# 最多列出 128 份，MAA 定时最多保留 32 条记录，包含没有确认完成的定时。定时未确认完成时另计数量，不加入完成清单。要查触发、跳过或失败，另用 `aa# schedule --recent`。
- 只读取已有记录和可核对的配置名称。MAA 关闭时仍可查已保存的回执。旧版本、跟踪不可用、写入失败或记录过期都可能造成缺失。勿根据空列表直接补跑。

## 中断后该核对哪一步

例如晚班切号时中断，先看游戏当前登录的是谁。若切号已确认，作战队列没有可靠结果，就要看 MAA 日志和游戏里的实际消耗。在「AA# → 当前任务」和 `aa# status --brief` 都能看到提示。即使是同一个配置，这两种情况也不能直接重跑。

助手通过 `maa_status {"view":"brief"}` 读取 `workflow.progress.items`。对 `state=check` 的项目，查看 `review_step`。`operation` 区分切号、单项、日常、切号后的队列和最后登记。多账号或多配置轮换另有 `switch_confirmed`，表示 AA# 是否已核对该次切号的回执。

| `review_step.state` | 已知情况 |
| --- | --- |
| `submission_unknown` | 记录停在准备提交，不能判断 MAA 是否收到请求。 |
| `result_unknown` | 已收到任务编号，缺少可确认成功的结果。被停止的任务也可能已部分执行。 |
| `between_operations` | 已核对前一步，未见下一步的提交记录。 |
| `not_finalized` | 有各步骤回执，但这一项尚未登记完成，不计入完成数。 |

`next_action=check_account` 时先核对游戏账号。`check_queue` 时先核对队列和实际消耗。记录缺损或互相矛盾时，AA# 可能无法标出具体步骤。核对提示不代表可以接续，不自动使用之前的授权。

## 切换配置时 MAA 暂时离线

轮换时 MAA 会重启。遇到「等待切换配置」或「等待恢复初始配置」，可稍后再查 `aa# status --brief`，不需要再开一次 MAA，也不需要让助手一直在线。只有这次切换被新宿主接受后，AA# 才会接着执行。

助手读取 `workflow.progress.handoff`。这是一条已保存的请求，不能证明新宿主已上线、已登录某个账号或已执行游戏任务。

- `phase=switch_profile` 时，`index` 是本轮的目标序号。已有 `rotation_index` 时按最初顺序说明。`phase=restore_profile` 时，所有队列都有完成回执，正在等待恢复**本轮开始时**的 MAA 配置，游戏账号不会因此切回。
- `state=waiting` 表示仍在等待期。`expires_at` 是带 UTC 偏移的本地截止时间。`stopping` 表示已请求停止，须再查停止结果。`expired` 或 `unverified` 时，先核对 MAA 当前配置与任务记录，勿自动重试。
- `live=false` 时，当前进程状态仍无法确认。离线、忙碌或仍在切换时都不能据此开始新的接续。旧版没有该字段时，仅按已知记录汇报。

**任务结束后**，`workflow.progress.profile_return` 单独回答本轮是否恢复起始配置。`state=confirmed` 表示结束时记录的 MAA 配置、客户端与设备和本轮开始时一致。此后玩家可以手动切换配置。该记录不能证明现在的配置或游戏账号。

`state=unconfirmed` 表示队列均已确认完成，起始配置还需要核对。检查 MAA 当前配置即可，不需要重跑队列。若收到 `maa_wait_event` 的 `profile_return_unconfirmed` 提醒，用工作流编号核对同一轮的状态。旧记录缺少起始配置时不会补报恢复成功。

## 中断后只继续剩余配置

Windows AA# preview.10 起，先看 AA# 页的「当前任务」、`aa# status` 或 `maa_status` 的 `workflow.progress`。每份配置单独列出，`confirmed` 只统计有完整回执的队列。配置管理里的名字可能与游戏里的登录名不同。

| `items[].state` | 含义 |
| --- | --- |
| `completed` | 本项预期的每个步骤均有回执。多号切换还要核对登录结果。 |
| `active` | 仍在准备或执行，保持等待。 |
| `check` | 可能已消耗资源。先核对 MAA 日志和游戏现场，禁止自动重试。 |
| `not_started` | 尚未提交该项的任务。 |

例如主号完成，小号尚未开始时，可点击「预览剩余配置」或运行 `aa# plan --remaining`，不会切换账号。若小号只完成切号，或运行中断且回执不全，AA# 会要求先核对结果。全部队列完成后即使还原原配置失败，也不会建议重跑。

预览先列出「1. 主号」已完成，本次不再执行，再列出「2. 小号」接下来要运行的任务。接续多次时，序号仍按最初选择的顺序。

- `review.rotation.state=tracked` 时，`completed_items` 列出整次轮换中已核对完成的配置，`confirmed` 是已完成数，`remaining` 是本次待执行数。文本最多展开前四份已完成配置，完整清单可用 `aa# plan --remaining --json` 查看。
- 只核对 `review.items` 里的本次任务和消耗，按返回的 `start_request` 提交。已完成行只用于说明，不含旧授权，也不加入请求。
- 更早的记录无法核对时，`state=unavailable`，`last_run_confirmed` 只统计最近一轮。待执行清单仍须独立通过配置、顺序和完整回执检查。

「尚未开始」仅指上次 AA# 轮换。中断期间，MAA 可能通过原生定时运行过同名配置。接续预览会用上次工作流的最后更新时间对照[已观察的原生队列](manual/06-schedule.md#过去-24-小时)，不把单独的触发日志或手动任务归为定时。

- `review.timer_history.state=review` 时，查看 `review.items[].timer_activity`。`count` 是同名配置匹配的记录数，`state`、`started_at` 和 `timing` 描述最近一次。`after` 表示在中断后开始，`overlap` 表示执行时段与中断时刻交叠或时间相同。
- `matching_tasks` 只列已回报完成且与待接续任务同类型的项目。例如「领奖」出现过，不说明两次使用同一游戏号或所有奖励已领完。请先核对现场再决定。AA# 保留待接续范围和原始回执，不自动跳过或补做。
- `no_match` 表示现有记录中未找到对应活动。`unknown_time` 表示无法确定中断时刻，`unavailable` 表示记录不可用。`limited=true` 提醒留存、读取或时间范围受限。只有最近 24 小时内最多 32 条已观察记录可用于核对。缺少证据时请勿断言没有执行。

**直接操作 AA#**　点「预览剩余配置」，看清任务顺序、消耗和保护仓库状态。这一页沿用上次的临时设置。勾选「我已核对剩余配置、任务和消耗」，再点「继续」。收起预览、离开页面或任务变化时确认失效。缺少资源授权时不显示继续按钮。如果需要改变计划，先重新规划。

**通过助手继续**

1. 仅当 `workflow.progress.can_preview_remaining=true` 时，向 `maa_plan` 单独传 `{"remaining_from":"<workflow.id>"}`。读取 `review.items`、`missing_allow` 和 `start_request`。
2. 确认玩家要继续，核对每份配置和消耗。向 `maa_start` 原样传入 `start_request`，仅在本次明确授权时另外传 `allow`。保护仓库和临时设置须与上次一致。仅传旧工作流 ID 无法启动。
3. 本次提交有新的 `id`，`continued_from` 记录前一轮 ID。重复使用旧 ID 会被拒绝。开始前会再次核对整批配置、目标设备、切号标识、任务及参数。

只支持最近一次 `scope=profiles` 在两份配置之间的明确中断。`all` 的账号顺序可能改变，`current` 没有多份配置，均不提供接续。遇到 `roster_unknown`、`unverified`、无法核对的旧版本记录或 `REMAINING_*` 错误，先查看现场，不要改成从头启动。

## 只停止指定的一轮

从 Windows preview.10 起，`maa_start` 返回 `stop_request`。需要取消该轮时，原样把这部分传给 `maa_stop`。如果聊天已断开，先确认 `maa_status.activity.workflow_id` 与要停止的编号一致，再使用 `activity.stop_request`。终端可运行 `aa# stop --run <工作流编号>`。AA# 页的「停止任务」也会带上页面显示的任务编号。

`stopping` 表示取消请求已发出。请再用 `maa_status` 核对结果。若收到 `WORKFLOW_CHANGED`，说明该轮已结束或已被接替，禁止删掉编号重试。只有玩家明确希望停止当前任意任务时才用无参数的 `maa_stop` 或 `aa# stop`，它可能停止 MAA 原生任务。

### 分清正在运行的任务与历史记录

只需数量时，运行 `aa# status --brief`。要看各号或配置的任务名称，用 `aa# status`。助手可以用 [`maa_status {"view":"brief"}`](native-mcp.md#只查任务进度) 获取逐项进度。实时状态不可用时只展示保存的记录，暂不建议接续。

`maa_status.activity` 表示实时状态。`workflow` 记录最近一轮 AA# 的回执，可能早已结束。

| `activity.state` | 含义 |
| --- | --- |
| `running` | 本轮记录与 MAA 当前目标、运行回执一致。 |
| `workflow` | AA# 工作流仍在进行，查询时 MAA 空闲。 |
| `stopping` | 正在等待执行端确认取消。 |
| `maa_busy` | MAA 正忙，AA# 当前没有活动工作流。可能是用户或定时任务启动的操作，不能只凭忙碌判断来源。 |
| `idle` | 当前 AA# 与 MAA 均空闲。 |
| `unverified`、`unavailable` | 当前任务归属或连接未核实。先核对现场，不要重跑。 |

## 状态、停止、错误

- status 返回 gui 和 workflow，前者对应当前进程，后者记录这套工具最近一轮。queued / preparing / scanning / syncing / switch / remaining / daily / task 为进行中，completed 为收到完成信号。failed、needs_attention、stopped 按已完成序号和回执核对现场。
- 账号列表完整性无法确认时不会写入，若有安全截图可在本地查看 workflow.screenshot。确认缺失原因后，若还没提交任何任务可重新扫描。验证码或密码页不抓取用于交接的截图。
- repair 仅对指定模拟器重连、启动并检查 Android 引导状态。不会清除应用数据、重置全局 ADB、提交日常或替换游戏账号。不能把设备已启动等同于已登录。
- 工作流文件在当前 GUI 桥接目录中。若宿主强制终止后台进程，先核实 GUI 已空闲、已没有该轮工作进程、剩余账号不会被执行，再将遗留 workflow.json 改名保存。不要在状态未知时恢复整批。
