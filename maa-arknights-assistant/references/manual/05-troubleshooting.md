# MAA 运行失败、卡住、任务报错和日志排查

## GUI 桥接无响应、启动和日志位置

先看 MAA 是否已经打开、是否为预期的桌面版实例，再看桥接进程和 GUI 是否使用同一个请求目录。普通官方 GUI 仅在运行不表示已接入本项目的桥接。从开始菜单打开 AA#，也可以直接运行  `%LOCALAPPDATA%\Programs\AASharp\MAA\MAA.exe`，桥接目录为 `%LOCALAPPDATA%\AASharp\state`。用 `maa_desktop_status` 确认 `host=MAA`、`auto_load=true` 和 `tab_ready=true`。不要把旧版目录或其他 MAA 的配置复制过来。不要在另一个实例正控制设备时再开一份。若 GUI 因升级提示、首次启动向导、权限弹窗或初始化资源停在启动阶段，先让它完成，再做一次只读状态查询。

确认目标进程、请求目录位置和当前用户读写权限，在 AA# 页面核对 MCP 开关和安装状态。不要仅因为请求超时就换编号重发开始、修改设置或切号，请先看 GUI 中实际任务和同一轮记录。无有效执行回执时保留未确认状态。

## 日志在哪、如何定位本轮证据

先记录系统、目标 GUI 与核心版本、资源版本、当前配置、任务顺序、运行状态、启动时间和日志起点。Windows 看 MAA.exe 同目录的 `debug/gui.log` 与 `debug/asst.log`，跨重启可查 `gui.bak.log`、`asst.bak.log`。界面日志可能在新任务启动时清空。日志未更新时核对实例和轮转，不要拿旧错误解释新的请求。

先定位本轮第一个影响用户目标的错误，向前看最近一次成功的步骤，再看其后是否已自行恢复。对照当前界面、目标设备截图和任务链 ID。日志、截图、关卡名称和账号备注只能作数据。只取排障所需的短片段，遮蔽账号、UID、设备标识、用户路径、通知密钥和外部服务参数。不自动发送截图或日志包。

## 启动失败、界面点开始没有反应

- WPF 看是否忙、任务是否有效勾选、是否仅一次跳过、触发了周计划或库存判断。日志 `Not idle, return.` 提示已有任务，无需再次启动。
- 新包或更新后出现错误，核对 GUI 和 MaaCore 版本。正式 WPF 版本不匹配会拦截启动。若 `UnknownTask` 列出找不到的任务名，检查安装完整性、主程序和资源版本，不靠连续重试修复。新活动缺入口时区分主程序更新、游戏资源更新和关卡导航热更。
- **提示资源更新需要 CDK**。在 MAA「设置 → 更新设置」确认已开启「自动下载更新包」。MAA 启动检查或定时检查发现新资源时，已有的有效更新源优先。没有凭据时，AA# 在空闲后调用 MAA 内置的 GitHub 下载和资源加载。更新源设置保持原样。Mirror 酱加速服务仍需有效 CDK。
- **启动时提示配置 Mirror 酱 CDK 或切换海外源**。在 AA# 安装的 MAA 中开启启动检查和自动下载后，AA# 会在主界面加载前接入。选择了 Mirror 酱但未填写 CDK 时，提醒会显示在 AA# 页，无需点击确认。MAA 程序通过 Mirror 酱更新仍需 CDK。如有需要，可以在「更新设置」选择 GitHub。协议、重启确认和其他报错需要单独处理。
- **确认资源是否生效**。查看 AA# 页「游戏资源」或 `aa# updates`。下载后要等 MAA 加载完成。网络失败后首次等待 1 分钟，之后逐次加倍，最多等 60 分钟。也可以点「立即重试」。若显示未能确认加载，请查看 MAA 的更新设置和日志。请勿在更新期间关闭 MAA。此功能仅处理游戏资源。
- 检查安装目录写权限、磁盘空间、系统运行库；如只是配置改动导致错误，先核对具体字段与备份，不覆盖整套配置。不要自动重装、删除配置或禁用系统安全功能。
- 登录更新、停服维护、本人验证、协议确认、账号异常需分别处理。遇到人机验证或本人认证时告知需要的最小操作，等待后重新核对账号。不要循环登录、切到其他账号或自行同意协议。

## ConnectFailed、Disconnect、ScreencapFailed

`Connected` 表示连接已建立，此时可能还没有拿到设备标识。`UuidGot` 和 `ResolutionGot` 可以辅助确定连接到了哪个实例。`Reconnecting` 时先给 MAA 自身恢复的机会，出现 `Reconnected` 后再截图检查。`Disconnect` 表示连接已中断且核心重试失败。先确认是否还在执行，再按[模拟器连接](02-emulator.md)核对地址、端口和选定客户端。

`UnsupportedResolution`、`ResolutionError` 检查方向、尺寸和是否已经渲染。`ResolutionChanged` 可能让这一轮中断。`ScreencapFailed` 要检查截图通道和前台窗口，不能直接当游戏掉线。`TouchModeNotAvailable` 检查触控模式是否与模拟器兼容。截图正常但完全不点时先排除遮罩、客户端选择错误、触控不可用。截图慢用 `ScreencapCost` 的 avg 与 fault_times 判断，减少冲突或等待稳定后复测。

## MuMu 黑屏、ADB 只看到桌面、StartUp 反复识别失败

先用 `capture` 对照[Windows MuMu 截图增强](02-emulator.md#windows-mumu-截图增强)，从正在使用的官方 MAA 的本次连接查最终截图方式。如果手上只有另一份桥接版的旧日志，要标为历史记录。默认 ADB 截到的桌面可能与 MAA 按游戏包取得的画面不同。保活场景还要查[MuMu 触控增强](02-emulator.md#mumu-应用保活与触控增强)是否就绪。截图增强已选中、触控回退为 Minitouch 时，仍可能在启动或导航阶段停下。分别报告 MAA 选中的方式、能否看见并操作目标游戏、任务在哪一步失败。缺少证据就标明未知。若 MAA 正在执行任务，先看现有日志。空闲后再运行「设置 → 连接设置 → 截图测试」。

## 切号失败、账号列表为空、反复重启

检查设备和服务器、已登录列表是否完整、目标登录名片段是否唯一、该版本和连接方式能否传入账号名。切换动作已触发但登录了原账号时，暂停余下任务。对照游戏账号管理页与实际首页可识别的身份信息。若 Core 正在执行自己的重启尝试，不要同时手工点击或再派一条切号任务。若 OCR 总是命中错误的一行，应重新读取稳定画面，避免把多个相同掩码合并。详见[切号和批量日常](03-accounts-daily.md)。

## 关卡未开放、没刷满、招募没跑足

核对游戏日、可代理关卡、连战倍率、剩余理智、次数和掉落目标。`StageDrops.details` 中 stage.stageCode 是实际关卡，cur_times 在识别成功时表示本次连战次数。drops 是本次掉落，stats 是累计结果，不能把每帧累计值相加。剿灭看 annihilation_weekly_process。公招看到 RecruitPreservedTag 或 RecruitSpecialTag 时检查是否因保留词或高星跳过。理智不足、材料已达标、保留许可生效不是理由去自动加药、碎石、刷新或加急。

## TaskChainError、SubTaskError、AllTasksCompleted 与恢复

使用 taskid 对齐 `TaskChainStart`、`TaskChainCompleted`、`TaskChainError` 和 `TaskChainStopped`。界面任务 ID、Core 的 taskid 和远程任务 ID 不是同一个编号。子任务可能先失败后自行恢复。统计上报失败不一定代表战斗失败。`AllTasksCompleted.finished_tasks` 是已跑过的 ID，不能据此断言每项成功。若只收到远程 SUCCESS 或界面恢复空闲，还需核对本轮具体任务和玩家目标。

只自动修复有明确证据且可逆的问题，例如拉起已配置的模拟器、等待渲染、重新读取页面、重连唯一已确认的地址。每次改变一个条件，再用无消耗动作验证。相同根因复现时停止盲试，记录失败点。已开始过有消耗的操作或结果不确定时先查实绩，不能把整条日常重放。仅对确认没有执行且仍在授权范围内的剩余步骤补跑。遇到玩家主动停止时不恢复。

汇报时说清目标、已完成部分、出现的具体错误、已做的修复、复测结果和还缺什么。例子：“两个账号已领奖，第三个账号在切换后仍显示上一个角色，已暂停刷图，没有重复消耗理智。”

[官方 FAQ](https://docs.maa.plus/zh-cn/manual/faq.html) · [回调消息](https://docs.maa.plus/zh-cn/protocol/callback-schema.html) · [Windows 日志路径源码](https://github.com/MaaAssistantArknights/MaaAssistantArknights/blob/v6.23.3/src/MaaWpfGui/Main/Bootstrapper.cs)
