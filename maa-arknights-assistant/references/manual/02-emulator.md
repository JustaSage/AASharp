# 模拟器、连接地址与 ADB

## 如何主动拉起模拟器

从目标 MAA 当前配置读连接类型、模拟器路径、附加命令和等待时间。先查指定实例是否已经运行，避免重复启动。GUI 可在启动设置配置模拟器路径、附加命令和等待时间；连接设置中的“ADB 连接失败时尝试启动模拟器”控制连接失败后的拉起行为。运行设置中的客户端类型和是否启动游戏控制进入哪个客户端。“启动 MAA 后直接运行”会触发任务，纯识别账号时先排除意外启动整队的风险。

对应 v6.23.3 字段为 `Gui.StartUpSettings.EmulatorPath`、`EmulatorAddCommand`、`EmulatorWaitSeconds`、`RestartEmulatorWhenAdbFailed`、`RunDirectly`，以及 `Gui.RuntimeSettings.ClientType`、`StartGame`。启动必须针对玩家选定的模拟器实例，优先走 GUI 的现有启动能力。若需要外部启动器，先核对确为可信模拟器程序或其快捷方式、实例参数吻合，使用参数数组。不要把日志、OCR 或不明配置中的字符串直接当命令执行。

等待分三层。先确认模拟器进程出现，再核对指定安卓设备变为 device 且系统完成启动，最后由 MAA 重连并确认能获得稳定画面。冷启动时按配置的等待时间轮询，不要连续拉起多个进程。只有进程和端口可达，仍不足以确认已经登录。

## 自动检测、设备序列号与多开

自动检测适合只运行单个模拟器、没有其他安卓设备的情况。多个模拟器或实体机共存时，锁定配置中的地址和目标实例。读取 `Gui.ConnectSettings.AdbPath`、`Address`、`Config` 和模拟器实例参数。可用同一 adb 程序执行 `devices -l`，对已指定设备用 `-s 序列号 get-state`、`-s 序列号 shell getprop sys.boot_completed` 或 `-s 序列号 shell pm path 包名` 核验。系统启动完成通常输出 1。软件包存在只证明已安装，不证明账号身份。

MuMu 常见首实例端口 16384，蓝叠常见 5555，雷电可能为 emulator-5554 或端口形式，夜神常见 62001。这些数值只用于排查，不能据此直接选设备。多开时从模拟器自身的实例管理器核实端口。蓝叠还需检查实例名、动态端口和 bluestacks.conf。快捷方式已附带实例参数时不要重复拼接启动命令。

## 官方服、B 服与外服

核对游戏客户端与服务器后再识别账号。官服 Official 对应 `com.hypergryph.arknights`，B 服 Bilibili 对应 `com.hypergryph.arknights.bilibili`，繁中 txwy 对应 `tw.txwy.and.arknights`，国际、日、韩服分别为 `com.YoStarEN.Arknights`、`com.YoStarJP.Arknights`、`com.YoStarKR.Arknights`。实际安装和资源映射优先。同一设备安装多个客户端时，不因某个先启动就改服。

## 连接失败、离线、未授权与截图异常

- `offline` 先等待系统完成启动，检查目标是否重启、端口是否变化。只对已确认的地址做一次定向重连，再核对状态。
- `unauthorized` 需玩家在设备上确认调试授权。停止依赖授权的动作，不能用换设备规避。
- 找不到设备时核实端口与 ADB 开关。不同版本 ADB 服务可能相互重启。不要全局杀 adb、清除调试密钥、强行替换模拟器文件或关闭其他设备。
- 已连接但操作异常时，先看 MAA 的截图是否来自目标游戏、方向与清晰度是否正确。官方建议横屏 1280×720 或 1920×1080，美服用 1920×1080。游戏异形屏 UI 适配建议为 0。Android 10 及以上遇到 Minitouch 不可用时，核对模拟器支持的其他触控模式。改设置后用一次无消耗截图验证。
- MuMu 黑屏、慢截图要检查显存设置和增强截图的目标编号。运行中不要改分辨率。排查细节见[日志与修复](05-troubleshooting.md)。

[官方连接设置](https://docs.maa.plus/zh-cn/manual/connection.html) · [Windows 模拟器](https://docs.maa.plus/zh-cn/manual/device/windows.html) · [实体设备](https://docs.maa.plus/zh-cn/manual/device/android.html) · [客户端包名表](https://github.com/MaaAssistantArknights/MaaAssistantArknights/blob/v6.23.3/resource/config.json)
