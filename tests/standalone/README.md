# AA# 独立源码示例

AA# preview.10 起可直接运行 `aa# examples --export` 获得本示例，也可指定一个新的本地 ZIP 路径。运行 `aa# examples --verify .\examples.zip` 可离线核对此文件是否与当前版本内嵌的示例完全相同。导出和核对均无需 SDK。

编译运行需要 .NET 10 SDK。从仓库根目录或示例压缩包解压后的根目录运行 `dotnet run --project tests/standalone -c Release`。示例不需要 Windows 桌面、模拟器、游戏、MAA、桥接 DLL 或账号任务表。

要复测定时冲突，可加 `-- --check-clocks`。这会用固定种子生成 5,000 个本地日的计划，再按分钟模拟，核对下一动作、开始时的配置和同分钟优先顺序。测试使用自定义时区，不更改系统时间。

- `maa-arknights-assistant/cli/VerifiedTransfer.cs` 用于有固定长度和 SHA-256 的 HTTPS 文件。调用 `await VerifiedTransfer.FetchAsync(client, uri, scratch, length, sha256, report, token)`，由调用方选择可信地址和重定向策略，提供独占、可读写且可定位的临时流。请关闭 HTTP 自动解压。网络中断或取消后保留流内容，下次用同一份文件和相同校验值继续。`report` 可能在后台线程执行，`Reused` 表示本次沿用的前缀长度。直到正常返回才可使用从零开始的流。如需限制没有进展的时间，可在 `sha256` 后传入 `TimeSpan.FromSeconds(90)`，再按名指定 `report` 和 `cancellationToken`。该重载在连接与写入进度时重置计时，校验阶段停表。停滞抛出 `TimeoutException`，主动取消仍是 `OperationCanceledException`。调用方还可设置自己的总时限。见 `CheckTransfer`，示例只生成模拟响应。

- `maa-arknights-assistant/cli/McpProgress.cs` 为一项 MCP 请求发送进度。仅在调用方提供字符串或整数令牌时使用 `await using var progress = new McpProgress(token, send)`，再调用 `progress.Report("copy", "Copied 5 of 10 files")`。发送回调在后台运行，调用方负责序列化同一条连接上的写入，且须在返回最终回复前完成 `DisposeAsync`。一秒内同一阶段最多接受一条变更，慢接收端可跳过旧样本，最多保留八条待发消息。只传可公开的文字。见 `CheckMcpProgress`。
- `maa-arknights-assistant/cli/JsonLineRpc.cs` 只依赖 .NET 基础库。向 `new JsonLineRpc(读取回复的流, 写入请求的流)` 提供两个流，顺序调用 `CallAsync` 或 `NotifyAsync`。每条回复必须是单行 UTF-8，默认上限 1 MiB，结果必须是与请求编号匹配的对象。默认拒绝主动推送。可将 `ignoreNotification` 设为允许略过的方法名，每次等待最多略过 32 条同名且不含编号的通知。调用者负责超时、关闭流和结束进程。失败后不再使用原通道。
- `maa-arknights-assistant/cli/SourceZip.cs` 用 `SourceZip.Create` 将相对路径和 UTF-8 文件内容组成 ZIP。文件名按序排列，CRLF 统一为 LF，使用固定时间、文件属性和无压缩存储。`SourceZip.Matches(stream, expected)` 从流的当前位置比到末尾，最多读预期长度加一字节，不解压。用于比对已知内容，不验证签名。

- `maa-arknights-assistant/cli/AccountsNames.cs` 校验显示名、拒绝重复或相互包含的名字、为掩码邮箱选择可区分的片段。调用 `AccountNames.Validate` 或 `AccountNames.Selectors` 时只传入界面已经显示的名字。示例使用合成数据。
- `maa-arknights-assistant/bridge/windows/ResourceWatch.cs` 接收版本、是否有更新、空闲状态和时间。使用 `OnStartup` 记录程序升级后的首次启动。等 `TryBeginUpgradeCheck` 返回成功后，调用方执行一次检查，在 `finally` 中调用 `EndUpgradeCheck`。`Observe` 负责判断何时可以下载，调用方负责下载、加载和报告结束。把文件作为源码加入你的项目即可使用内部类型。
- `maa-arknights-assistant/bridge/windows/WindowLabels.cs` 格式化窗口和托盘的文字，保留自定义前缀，重复调用不会重复加标记。
- `maa-arknights-assistant/cli/QueueReview.cs` 只接收内存数据。`Conflicts` 对同一客户端、同一设备的匹配串做规范化，只返回冲突位置。`Permissions` 核对作战、领奖和库存保持的授权，`Combat` 读取次数上限和连战倍率，`Effects` 列出可能的额外消耗。用法见 `Program.cs` 中的合成示例。
- `maa-arknights-assistant/cli/DailyTimeline.cs` 推演本地时间的每日计划。输入时段、优先顺序、配置名、当前时刻和提前分钟数，返回下一次发生时刻、预计的活动配置和抢占关系。还可传入定时器上次检查的本地分钟 `lastVisited` 和 `TimeZoneInfo` 时区，用 `StartClock`、`PrepareClock` 区分已检查、回拨、缺失或重复的分钟。只对按本地分钟递增检查的调度器传入 `lastVisited`。带 `out` 参数的重载还会返回最早生效的切换或开始动作，供手动任务开始前提醒。示例包含自定义夏令时规则，无需修改系统时间。
- `maa-arknights-assistant/cli/ToolArguments.cs` 检查受信任工具定义中的参数。`ToolArguments.Check(schema, input)` 返回第一处错误的字段路径、约束名和预期值，成功返回 `null`。支持对象、字符串数组、字符串、布尔及 64 位整数。字符串模式须由调用方提供匹配函数。只使用示例覆盖的约束，未知关键字不参与检查。路径只使用定义中的字段名和从 0 起算的下标。不会执行工具，也不校验业务规则、资源授权或实际状态。
- `maa-arknights-assistant/cli/BatchSequence.cs` 核对只接续未开始部分的分批任务。`Join` 接受当前批次和直接上一个批次的编号、当前清单、按先后排列的历次 `Segment`、可乱序的 `Receipt<T>` 及历史条数上限。批内序号从 1 起，项目键跨批唯一。每次接续必须恰好保留上次未开始的部分。调用方先核对来源和清单顺序，并限制输入规模。返回的 `Earlier` 按原任务顺序排好，证据不足时返回 `null`。示例见 `joined`。
- `maa-arknights-assistant/cli/RunProgress.cs` 核对任意顺序批处理。输入每项预期操作、完成序号、已确认回执及最后提交状态，`Assess` 返回逐项状态和可核对的中断位置。序号从 1 起，缺少证据或顺序矛盾时返回 `null`。`AtBoundary` 只说明完成进度，不代表授权。`Observe` 用当前忙碌状态与运行回执区分外部操作、执行中、步骤之间和无法核对的情况。传入运行回执前应先核对目标。 `Report.HasOpenStep` 区分正在准备与已有步骤待核对。即使 `Active` 指向下一项，仍应检查是否已有未完成的提交或回执。此标记不能授权重试。
- `maa-arknights-assistant/cli/RunTimeline.cs` 将提交、更新和回执时间投影到指定时区。`RunTimeline.Project(first, last, checkpoints, now, zone)` 接收 `DateTimeOffset`，按实际先后校验，再返回本地时间和相对今天的天数。空缺的时间保留为空，顺序矛盾时返回 `null`。`RunTimeline.CompareActivity` 可判断另一段活动与指定时刻的先后或交叠关系。即使本地时间回拨，也按实际时间比较。示例覆盖跨年、夏令时和没有结束时间的记录。
- `maa-arknights-assistant/cli/ServiceDay.cs` 计算固定 UTC 偏移下的一天。例如 `var day = ServiceDay.At(now, TimeSpan.FromHours(8), new TimeOnly(4, 0));`。`day.Date` 是上次刷新所在的服务日期。`day.Contains(at)` 包含 `Start`，不包含 `Next`，可用于预约或历史筛选。查询回执时再排除 `at > now`。服务端本身实行夏令时时请改用具名时区规则。`day.CompletedAcrossReset(started, finished)` 判断在日界线前已经开始、于本时段内完成的操作。对多个服务调用 `ServiceDay.CommonWindow([first, second])` 可得日期同时有效的区间 `[Start, End)`。空集合或无交集时返回 `null`。测试见 `beforeReset` 和 `sharedDate`。
- `maa-arknights-assistant/cli/ReceiptBook.cs` 按批次和序号合并已确认的回执。给 `Entry<T>` 传入批次标识、从 1 开始的序号、确认时刻和可按值比较的明细。`Today` 按指定时区的日历日选取，`Recent` 按实际时长保留。完全重复的记录只算一次，同一位置有冲突时双方均不计入。`Rejected` 标记异常，`TruncatedAt` 给出受容量限制而省略的最新时刻。调用方先限制输入规模，并自行核对来源和成功条件。
  `ReceiptBook.ConsistentBy` 也能单独使用。给它一批记录、分组键和相等条件。例如手动任务与定时任务都能产生编号 7，按 `(来源, 编号)` 分组可分别保留。相同编号出现矛盾结果时整组不计入，并用 `out bool rejected` 提醒调用方。见 `Program.cs` 中的 `observations`。
- `maa-arknights-assistant/bridge/windows/KeyReservation.cs` 在共享的 `HashSet<T>` 中临时加入缺少的键。可用于合并同批次的重复加载请求。`Count` 是本次新增数量，`Dispose()` 只归还自己新增的键。调用者共用同一把集合锁，各自只释放自己的键。已经存在的键会跳过，其他调用者不会为它延长占用时间。输入应为有界的独立快照。
- `maa-arknights-assistant/bridge/windows/RemainingReview.cs` 用基础类库检查剩余配置清单。按 `Program.cs` 中的 JSON 示例构造预览，`FromPlan` 保存一份副本，`Take` 最多取出一次。它不调用任何任务接口。调用方仍需在提交时复核真实目标。

- `maa-arknights-assistant/cli/ReviewWindow.cs` 在进程内临时保存预览。`Add` 返回随机编号，`Read` 可重复核对，`Take` 最多成功一次。示例使用可控时钟检查过期、容量和并发提交。调用方应只存不可变的摘要，并在取出前自行验证权限与当前数据。

- `maa-arknights-assistant/cli/SelectionOrder.cs` 将勾选顺序与显示顺序分开。构造时传入互不重复的名称。在同一线程上修改 `Options[i].Selected`，通过 `Position` 或 `Caption` 显示编号。`Snapshot()` 返回一份独立的名称数组，`Matches` 按顺序比较。监听 `Changed` 可在选择变化时撤销先前确认。没有桌面框架依赖，示例见 `Program.cs` 的 `CheckSelectionOrder`。

- `maa-arknights-assistant/cli/LatestSnapshot.cs` 适用于只能显示最新结果的视图。用 `Offer(key, input)` 登记版本和输入，只启动它返回的请求。已有读取在进行时只保留最新一个等待项。无论读取成功或失败，在同一调度线程上调用 `Finish(request, out next)`。只有返回 `true` 时才显示结果，`next` 有值时继续处理它。`Reset()` 让旧结果失效，读取本身的取消和超时由调用方负责。见 `CheckLatestSnapshot`。

`RunProgress.Report.ReviewStep` 只在有待核对项目时提供。`Confirmed` 是该项已核对的操作数。`Operation` 是还要核对的操作，所有步骤已有回执但整项未登记时为空。`Reason` 区分提交未知、结果未知、步骤之间和整项未登记。调用方可据此显示下一步核对提示。不要把它当作重试指令。

`ReceiptBook.Compare` 可把计划同已核对的回执比较。先由调用方筛选同一对象和来源，再传入计划顺序、每份回执的时间和操作列表。返回交集、匹配的回执数、最近一次匹配的时刻和缺少明细的数量。重复操作在同一份回执内只算一次。传 `null` 表示明细不明，空列表表示明细已知且为空。示例见 `Program.cs` 的 `receiptMatch`。

全部示例可按 CC0-1.0 复用。`ReviewWindow.cs`、`KeyReservation.cs`、`RemainingReview.cs`、`RunProgress.cs`、`BatchSequence.cs`、`ToolArguments.cs`、`RunTimeline.cs`、`ReceiptBook.cs`、`ServiceDay.cs`、`SelectionOrder.cs`、`LatestSnapshot.cs`、`VerifiedTransfer.cs`、`McpProgress.cs`、`DailyTimeline.cs`、`QueueReview.cs`、`JsonLineRpc.cs`、`SourceZip.cs`、示例项目和测试采用 CC0-1.0。其他三个源文件还可选择 AGPL-3.0-only。压缩包中的 AGPL 全文供选择该许可的使用者查阅。完整 AA# 安装包有独立的发行许可。

在完整源码仓库中可用 Python 3.11 以上运行 `python tools/check_licenses.py --export-sample AA-reuse.zip`，目标文件须尚不存在。
