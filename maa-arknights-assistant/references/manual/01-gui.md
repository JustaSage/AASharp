# Windows MAA 桌面版、共享后端与设置

## 先认准正在运行的 GUI

本文核对版本为 Windows WPF v6.23.3。先看 MAA.exe 路径、窗口、界面与核心版本、当前配置名、连接目标、运行中任务。区分同一机器上的多份 MAA。Windows 原生 PC 连接与 Windows 上的安卓模拟器是两种连接方式。

Agent 和玩家操作同一个 GUI 实例，由这个实例调用自己的 MaaCore。不要并行起 maa-cli、第二个 MaaCore 或另一套模拟器点击脚本抢控制。玩家已手动开始时先跟踪现有队列。切换目标、重试或停止前再次核对实例、配置和这一轮任务，防止误操作新任务。

## 查看与修改配置

主界面左侧是可排序任务队列，齿轮打开单项参数。任务可重名，同一类型如理智作战可有多条。按配置名、条目位置和原值定位，修改前重新读取，若玩家改变目标则重新判断。优先使用当前界面的控件或同进程设置接口。写入后回读界面，长期偏好还需核对已保存值。仅预览时不修改或启动。

WPF 在安装目录下的 `config/gui.new.json` 保存配置。根字段 `Current` 选中 `Configurations` 内的一套配置。该配置的 `TaskQueue` 是任务列表，`Gui.ConnectSettings` 管连接，`Gui.StartUpSettings` 管模拟器启动，`Gui.RuntimeSettings` 管客户端与运行，`Gui.PostActions` 管结束动作。字段有版本差异，遇到不一致先查实际结构。GUI 会自动保存，运行时直接改文件可能被覆盖。确需离线处理时应先让目标 GUI 正常退出，备份，最小化修改，重开并核对；不要把整份含隐私的配置发给外部服务。

## 仅一次、半选和永久生效

`IsEnable=true` 通常表示勾选，false 表示未勾选。主任务半选对应 null，受“反转主任务右键单击效果”影响，默认本次执行，反转后本次跳过。不能把 null 一律当未选。带星号、标记“仅一次”或右键半选的选项可能在重启后重置。药剂、源石等开关的实际语义需单独查看。

玩家说“这一次”时，记下原值并优先用临时能力。若需借用长期设置，任务结束后只撤销本次改动。恢复前检查玩家是否已改过该值。玩家说“以后”时，保存对应配置，勿把一次性设置误当永久设置。配置切换和启动参数 `--config` 选择的是已有配置名，不会自动发现游戏账号。

## 定时执行、运行超时与结束动作

“清一下日常”只执行一轮。“每天几点清”才涉及定时。WPF 在设置的定时执行页面可配最多八组时间和对应配置。指定配置的定时项可能提前两分钟重启切换配置。强制定时可中断正在运行的任务。用 `maa_schedule` 查询即将触发的定时项，避免与批量处理冲突。详见[定时执行与自动加载](06-schedule.md)。

运行前检查 `PreRunScript`、`PostRunScript`、手动停止是否执行脚本、运行时长上限以及关游戏、退模拟器、退出 MAA、锁屏、睡眠和关机等动作。多账号执行时，首个账号的结束动作可能打断剩余账号。不要自行运行脚本文件，也不要在玩家仅要求清日常时额外安排关机或新增定时。

## 官方远程控制协议的能力边界

标准 WPF 客户端主动以 HTTP POST 轮询获取任务端点，向汇报端点回传结果。默认轮询间隔 1000 毫秒。客户端设置包含 user 和 device 标识。它们用于区分实例，不能当成强认证。只使用玩家认可的连接。使用本机桥接时将监听限制到回环地址，避免把游戏截图、标识或控制服务暴露到公网。

`LinkStart` 启动当前配置的一键长草。单项任务有 `LinkStart-WakeUp`、`LinkStart-Base`、`LinkStart-Recruiting`、`LinkStart-Combat`、`LinkStart-Mall`、`LinkStart-Mission`、`LinkStart-AutoRoguelike`。单项可忽略主界面勾选，WPF 版本可能只取该类型首项。队列有多条同类任务时，先查目标能否被准确选中。

官方设置接口仅有 `Settings-ConnectAddress` 和 `Settings-Stage1`。后者在关卡计划不止一项时会清空再建单项。不要拿它临时覆盖多项计划。账号切换开关、招募次数、换班阈值等需要 GUI 的其他可用能力，不能编造 `Settings-AccountName`。正式调用前确认当前工具支持哪种入口。

`CaptureImageNow` 可立即截图，`CaptureImage` 排队。截图失败先查连接，勿把空白图当成没有账号。`HeartBeat` 反馈当前远程序列任务 ID，空值不能排除玩家手动操作。`StopTask` 只发起停止，已排队的下一项可能继续。先取消自己尚未下发的工作，再核实 GUI 和当前账号实际停止。远程 SUCCESS 只说明远程动作返回，任务是否成功另查最新界面和本轮回调。

[官方界面入门](https://docs.maa.plus/zh-cn/manual/newbie.html) · [定时、半选和更新](https://docs.maa.plus/zh-cn/manual/introduction/others.html) · [远程协议](https://docs.maa.plus/zh-cn/protocol/remote-control-schema.html) · [v6.23.3 远程执行源码](https://github.com/MaaAssistantArknights/MaaAssistantArknights/blob/v6.23.3/src/MaaWpfGui/Services/RemoteControl/RemoteControlService.cs)
