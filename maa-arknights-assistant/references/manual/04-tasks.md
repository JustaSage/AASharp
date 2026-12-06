# 日常与专项任务的设置和参数边界

## 理智作战、刷图、吃药、碎石、次数和掉落

先看目标关卡及关卡计划，检查次数限制是否启用、次数值、连战倍率、材料目标、库存模式、周计划、药剂、临期药和源石。WPF 的 `EnableTimesLimit` 与 `TimesLimit` 要一起看。只改次数数值而未打开限制可能持续刷到理智不足。刷三次优先用单倍或自动倍率。固定五倍刷十二次可能只打十次。自动模式可根据剩余次数调低倍率。理智不足、某一材料达标或次数上限触发都可能提前结束。以实际结算为准。

说“不吃药”时关闭 `UseMedicine` 和 `UseExpiringMedicine`，Windows 还要关闭独立的活动临期药 `UseExpireMedicineForActivity`。检查其他战斗、库存保持任务。只限制普通药瓶数无法保证临期药计入同一预算。WPF 打开 `UseStone` 会把普通药剂数量锁到 999，可能先吃光药。“不吃药只碎石”或“最多一瓶再碎石”不能用这个开关保证。跨关卡、跨账号的总量不能复制到每项。玩家未授权资源消耗时不因排障擅自开药或开石头。

关卡和掉落目标相互独立。指定材料不会自动切换到对应关卡。当前或上次可能跳到终端上次作战。若指定了关卡，不得在导航失败后静默改用上次。备选关卡选当天第一个开放项，不负责失败换图。CE-6、LS-6 在第六关不能代理时可能进入第五关。复刻整套导航 SSReopen 与单关限次不同。周计划按该服游戏日计算，通常以当地凌晨四点为界。

## 剿灭与代理卡

当期剿灭的导航值是 `Annihilation`。检查关卡是否解锁全权委托、卡数及周上限。找不到入口有时会被视为本周已经完成，需再看实际周进度。卡在中途用尽可能退回普通代理。用户要求只扫荡时先核对委托券和期望次数，不能拿任务正常结束推断周奖励已满。

## 公开招募、公招识别、加急与保留词

只想识别标签时用公招识别工具。自动公招会处理已完成的槽位并可能消耗招聘许可。WPF `MaxTimes` 是本次上限，`UseExpedited` 控制加急；加急不能据旧参数独立限次数。分别检查三星和四星自动确认、刷新、强制刷新、保留词条、招募时间。看到高星或玩家保留的词条时观察该槽的实际处理结果，不能因没招满就反复刷新。

`Level3RecruitmentPermitReserveEnabled` 和 `Level3RecruitmentPermitReserve` 只对三星自动确认生效，四星及以上仍可消耗。若玩家要求绝对保留八张，应结合当前余额限制所有可消耗项。招募次数是上限，不代表招到的干员数。

## 基建换班、无人机、心情阈值与线索

常规模式下设施列表决定参与范围，算法决定换班顺序。心情阈值 35% 在 Windows WPF 的 `DormThreshold` 是整数 35，在 Core 的 `threshold` 是 0.35。自定义排班应核对排班文件和方案索引，队列轮换依赖游戏内预设。自定义模式与常规模式的无人机、心情逻辑不能直接互套。

`UsesOfDrones` 中 `_NotUse` 表示不用无人机，Money 加速龙门币，PureGold 加速赤金。分别核对 `SendClue` 赠送线索、`ReceptionClueExchange` 开交流、`OriginiumShardAutoReplenishment` 补货和 `ContinueTraining` 继续专精。不同版本和既有配置可能已经开启相关操作。

## 信用收支、访问好友、信用购物

只收信用时核对关闭 Shopping、CreditFight 和 VisitFriends。访问好友与购物是独立选项。借助战赚信用会尝试 OF-1。优先购买和黑名单按关键词匹配，优先购物之后仍可能购买其他物品。信用溢出时还可能按配置忽略黑名单。只买打折与保留 300 信用主要限制第二轮，不能保证优先购买阶段也执行这些限制。玩家要求严格白名单或余额下限时，无法保证就不要自动购物。

## 领奖、邮件与限时活动

日常和周常任务奖励由 Award 控制。Mail 可能一次收取全部邮件。FreeGacha 是额外的免费单抽，不能当作普通领奖。签到、幸运墙、开采等活动单独核对。仅领日周常时不要把其他选项一起打开。

## 库存保持、仓库识别、更新数据

目标为“再刷五个”时用本次刷取数量；“补到五个”时先获取这个账号的库存。WPF 的库存保持会先读缓存预检，再对缺口安排任务。旧缓存显示充足时可能在任务内刷新前被跳过。换账号或刚手动消耗过材料时，先独立更新仓库，再核对缺口。没有可靠库存时不能推断为零或已达标。更新数据中的干员识别与仓库识别可分别选择。

## 自动肉鸽、集成战略、主题和运行上限

先选主题、模式、难度和开局条件，检查投资、停止条件、开局数与运行时长。WPF `StartCount` 默认可非常大，Core 对应 `starts_count`。玩家说“两局”是最多开两局，不能写成理智作战的次数。刷分和刷投资不同，不擅自开启投资或放弃玩家已有探索。切换游戏首页主题 SwitchTheme 也不同于肉鸽主题。

[理智作战](https://docs.maa.plus/zh-cn/manual/introduction/combat.html) · [基建](https://docs.maa.plus/zh-cn/manual/introduction/infrastructure.html) · [公招](https://docs.maa.plus/zh-cn/manual/introduction/recruit.html) · [信用](https://docs.maa.plus/zh-cn/manual/introduction/credit.html) · [库存](https://docs.maa.plus/zh-cn/manual/introduction/depot-maintain.html) · [任务字段](https://docs.maa.plus/zh-cn/protocol/integration.html)
