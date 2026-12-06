# 桌面版任务和设置示例

同一个请求先传给 plan 检查，再传给 start。正式执行由正在运行的 MAA 接管。plan 不启动模拟器，不查账号列表。没有传 task 时使用当前队列，传 task 时只执行一个指定类型的条目。如果 GUI 中有多个同名任务，先查实际配置，工具无法在有歧义时替玩家选一条。

## 当前日常和全部账号日常

当前号只用 `{"scope":"current"}`。全部已登录账号用 `{"scope":"all"}`，各号按当前 GUI 的同一套计划执行。若玩家要跑各自不同的官方配置，在 Windows 用 `{"scope":"profiles","profiles":["主号","小号"]}`，全名从 `profiles` 获取。两种轮换都会等待该号的“开始唤醒”成功后才提交其余日常。

如果任务中启用了不希望使用的补给或抽取，可加下方临时覆盖。只传本次实际要执行的任务已有的字段。以下示例按 Windows 桥接编写。macOS 没有独立的活动临期药开关，调用时去掉 `Fight.UseExpireMedicineForActivity`。

```json
{"scope":"all","overrides":{"Fight.UseMedicine":false,"Fight.UseExpiringMedicine":false,"Fight.UseExpireMedicineForActivity":false,"Fight.UseStone":false,"Award.FreeGacha":false}}
```

## 单独刷图

“1-7 最多刷三次，不吃药、不碎石。” 从能代理的游戏主界面开始。

```json
{"task":"Fight","overrides":{"Fight.StagePlan":["1-7"],"Fight.TimesLimit":3,"Fight.EnableTimesLimit":true,"Fight.Series":1,"Fight.UseMedicine":false,"Fight.UseExpiringMedicine":false,"Fight.UseExpireMedicineForActivity":false,"Fight.UseStone":false,"Fight.EnableTargetDrop":false}}
```

“这次最多用一瓶药。” 本次请求额外传 `"allow":["medicine"]`，同时把 Fight.UseMedicine 改为 true、Fight.MedicineCount 改为 1，并保持 Fight.UseExpiringMedicine 为 false。药和石头要分别授权，allow 只表达玩家本次意图，不会主动改动开关。macOS 设置正数可能同时打开数量限制或对应资源开关。全账号的上限会逐号应用。单个账号的预算不要复制到所有账号。

## 全账号单独作战

Windows 上两个已登录账号各刷 1-7 最多一次，只用现有理智。以下两个掩码是示例，替换成玩家授权的完整登录列表。先用 `plan` 核对 `sync=false`、`expected_count=2`、任务只有 Fight、`missing_allow` 为空，再用相同参数提交一次 `start`。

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

`expected_accounts` 只约束名单，不决定顺序，也不代替扫描。仅当玩家明确要跑设备上所有已登录账号且未限定名单时才省略。启动时扫描不完整、名单不一致或有歧义都不会提交切号或作战。每号先等 StartUp 切号成功，再单独运行 Fight。不创建或切换 Profile，不调用 sync，不运行已勾选的其他日常。macOS 的切号需要先同步，暂不支持这种模式。

要求一关一次时保留单个关卡、次数限制和一倍连战，关闭目标掉落、备选关卡及周计划。其他次数按玩家要求逐号设置。普通药、临期药、活动临期药相互独立，旧版 Windows 桥无法报告活动临期药时要更新并重新加载桥。用 `status` 核对每个序号的 switch 和 task 回执，实际通关次数另看结算记录，某号失败不要整批重跑。

## 修改 GUI

```json
{"changes":{"Infrast.DormThreshold":35,"Infrast.UsesOfDrones":"PureGold","Mall.Shopping":false}}
```

```json
{"changes":{"Recruit.MaxTimes":3,"Recruit.UseExpedited":false,"Award.IsEnable":true}}
```

以上是 configure 请求。可用 settings 查看实际支持的字段。IsEnable 控制勾选。macOS 的日常文件按原生方式保存，Windows 由 GUI 的 ConfigFactory 延迟写盘。工具回读运行中模型，不并行编辑文件。不要用此接口输入程序路径、命令或凭据。不同 GUI 的字段并非一一对应，不支持的键会拒绝。任务机制和例外见 [MAA 任务手册](manual/04-tasks.md)。

## 状态、停止、错误

- status 返回 gui 和 workflow，前者对应当前进程，后者记录这套工具最近一轮。queued / preparing / scanning / syncing / switch / remaining / daily / task 为进行中，completed 为收到完成信号。failed、needs_attention、stopped 按已完成序号和回执核对现场。
- 账号列表完整性无法确认时不会写入，若有安全截图可在本地查看 workflow.screenshot。确认缺失原因后，若还没提交任何任务可重新扫描。验证码或密码页不抓取用于交接的截图。
- repair 仅对指定模拟器重连、启动并检查 Android 引导状态。不会清除应用数据、重置全局 ADB、提交日常或替换游戏账号。不能把设备已启动等同于已登录。
- 工作流文件在当前 GUI 桥接目录中。若宿主强制终止后台进程，先核实 GUI 已空闲、已没有该轮工作进程、剩余账号不会被执行，再将遗留 workflow.json 改名保存。不要在状态未知时恢复整批。
