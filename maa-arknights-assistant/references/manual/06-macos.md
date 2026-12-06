# macOS 原生 MAA.app、MaaMacGui 与 PlayCover

## 识别原生 Mac GUI

这里指官方 macOS 通用版 MAA.app，v6.23.3 对应 MaaMacGui 提交 55ebcaf0。核对活动窗口和 Bundle ID `com.hguandl.MeoAsstMac`。若实际运行的是 Windows 虚拟机里的 MAA.exe，改查 [WPF](01-gui.md)。原生 GUI 使用 SwiftUI 和自身的 MaaCore 实例，不依赖单独的 maa-cli。此版 Mac 源码中未见 WPF 的远程控制轮询服务，不能照搬 Windows 的 LinkStart 端点、注册表、gui.new.json 或配置切换参数。

任务列表里选择条目查看配置，可拖动调整顺序。工具栏在空闲时显示开始，准备或停止过渡时显示等待，运行时显示停止。“任务”菜单中“开始任务”为 Command-R，“停止任务”为 Command-句号。仅在确认 MAA 位于前台且处于正确状态时使用快捷键。开始前先检查已启用条目和定时器，不能靠“全部启用”代替日常选择。GUI 把勾选的任务按顺序加入自己的核心实例。运行中以状态和最新日志为准，不要重复发开始命令。

## Mac 账号列表、添加登录名与选中账号

在“设置 → 游戏设置”核对客户端。进入任务列表的“开始唤醒”，可设置自动启动客户端和账号切换。账号下拉的“不切换”对应空的 `account_name`。该版 Mac GUI 确实有可保存的登录名名单。用“添加…”展开输入框，填入在游戏已登录列表中唯一的登录名或可辨认片段，点击“添加”，回读下拉菜单。已存在的完全相同字符串不重复添加。每次添加会同时选中该值，录完后要核对第一个待执行目标；若仅录入，恢复之前的选择。

下拉候选来自应用偏好 `AccountNames`，每个唤醒任务的 `account_name` 单独指定本项目标。保存候选不会自动轮换。Mac 允许有多项唤醒任务，不能套用 WPF 的单项限制。检查现有队列中是否有第二个唤醒或重复日常，逐个账号单独验明身份，勿让余下任务越过尚未核验的切号步骤。这个候选列表也不证明游戏中的登录凭据仍有效。官服、B 服、繁中、韩服是此版本 Core 的切号支持范围，其他客户端不能仅凭菜单可见就承诺能切。识别和验收见[多账号流程](03-accounts-daily.md)。

## 安卓模拟器、MuMu Pro、BlueStacks Air 和 AVD

Mac GUI 在“设置 → 连接设置”选择触控模式和实际连接地址。安卓模拟器用 adb、maatouch 或受支持的 minitouch。MaaMacGui 使用应用包内的 adb，找不到系统 PATH 上的 adb 不能证明 GUI 缺少 ADB。MuMu Pro 和 BlueStacks Air 不用 MacPlayTools。先启动选定模拟器实例，核实安卓调试已开启和端口；不要把 Windows“连接失败后启动模拟器”的开关当成 Mac 已有能力。

连接不上时确认目标地址与模拟器实例匹配，等冷启动完成，再做一次定向复查。检查是否启用了实验性的 adb-lite，若怀疑不兼容，可在空闲时记录原值并切换后重连对照。旧 Android 触控方式失败时，先验证其他受支持输入方式。只处理目标实例，不全局重启系统的 ADB 服务。

## PlayCover、MacPlayTools、MaaTools、MacSCK 黑屏

PlayCover 路径使用游戏标题栏实际显示的主机和端口，连接设置选择 MacPlayTools。该地址是客户端工具服务地址，不是安卓 ADB 端口。核对游戏客户端已启用相应连接支持。支持的唤醒任务启用自动启动客户端时，Mac GUI 会先尝试启动对应游戏。启动失败先检查客户端路径、版本和标题栏地址；有窗口但没有正确端口时不要猜测已连接。

截图模式有默认兼容 RGBA、优化加速 BGR 和系统屏幕捕捉 MacSCK。MacSCK 必须允许 MAA 的系统录屏权限，Agent 读界面或点击的系统权限另行判断。保持游戏窗口可见，避免全屏、最小化、台前调度切走、跨桌面或跨显示器移动。黑屏时先恢复可见状态再抓新图，核对截图方向和缩放，必要时参考“实用工具 → 分辨率指南”或尝试 1080p。无权限时说明需要开启哪一个应用的哪类权限，不反复发送启动命令。

## Mac 设置单位、存储位置和日志

原生 GUI 设置分散在应用偏好与日常任务文件中。常见偏好键包括 `DailyTaskProfile`、`MAAConnectionAddress`、`MAATouchMode`、`MAAClientChannel`、`AccountNames`。日常文件在应用自身的 Application Support 下的 `DailyTasks/<配置名>.plist`，默认配置名 Default。它是属性列表，不能按 WPF JSON 解析。应用运行时会随任务变更写回，优先操作界面或同进程接口，不要直接写运行中的文件。

Mac 战斗字段包含 stage、medicine、medicine_expire_days、stone、times、series 和 drops。禁用普通药剂并不自动证明临期药也禁用。官方 Mac 原生任务文件里的基建心情阈值 threshold 为比例，35% 即 0.35。本项目跨平台桥接统一使用 Infrast.DormThreshold 整数 35，桥接负责转换。领奖项中 recruit 表示限定免费单抽，与自动公招任务不同。WPF 的周计划、库存保持、三星保留许可等功能未必在相同版本 Mac GUI 提供，先查实际界面和工具能力。

通过“文件 → 查找日志…”定位沙盒内 Application Support 的 `debug/asst.log`，同目录 `gui.log` 为界面日志。官方构建通常位于 `~/Library/Containers/com.hguandl.MeoAsstMac/Data/Library/Application Support/` 下，以菜单定位为准。StartTasksFailed 或 CheckSettings 需向前找失败原因，区分游戏无法自动启动、连接失败、资源加载失败和界面权限不足。同一轮按任务的 running、success、failure、cancel 状态和核心日志判断。停止之后核实已经空闲。

[官方 Mac 模拟器说明](https://docs.maa.plus/zh-cn/manual/device/macos.html) · [Mac 任务与连接源码](https://github.com/MaaAssistantArknights/MaaMacGui/blob/55ebcaf0f32be2df64b28405eed1bb4f6218fa34/MeoAsstMac/Model/MAAViewModel.swift) · [账号列表源码](https://github.com/MaaAssistantArknights/MaaMacGui/blob/55ebcaf0f32be2df64b28405eed1bb4f6218fa34/MeoAsstMac/Configuration%20Views/StartupSettingsView.swift) · [Mac 连接控件](https://github.com/MaaAssistantArknights/MaaMacGui/blob/55ebcaf0f32be2df64b28405eed1bb4f6218fa34/MeoAsstMac/Settings/ConnectionSettingsView.swift)
