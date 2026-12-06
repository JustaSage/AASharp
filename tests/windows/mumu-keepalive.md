# Windows MuMu 12 保活实机回归

2026-12-07 在 Windows x64、MAA v6.23.3、MuMuManager 6.8.21.0 和国服《明日方舟》上完成。MuMu 管理器对目标实例返回 `app_keptlive=true`。测试全程保留保活设置。

| 场景 | 实际结果 |
| --- | --- |
| 已知可用的 MAA，游戏进程尚未启动 | GUI「截图测试」选中 `MumuExtras`，13 ms。预览为模拟器桌面，日志显示没有找到游戏显示屏并回退。 |
| 同一个 MAA、同一实例，启动游戏后重测 | GUI 预览显示游戏，MaaCore 选中 `MumuExtras`，12 ms。游戏包命中显示屏，增强触控就绪。 |
| 原先使用 General、MiniTouch 的副本，修复后单独启动 | `capture_test` 返回新图 1280 × 720、`method=MumuExtras`。预览可见游戏。单独运行当前账号的 StartUp 后返回 `StartUp:Completed`，核心记录 `TaskChainCompleted`。 |
| 游戏在独立显示屏，鹰角账号管理列表已展开 | `maa_screenshot` 通过本地 MCP 返回 MaaCore 的 1280 × 720 PNG。系统 OCR 读出的两行登录名和当前行均与已知记录匹配。没有将图片或登录名写入测试数据。 |
| 从上述列表执行 `accounts`，省略 `sync` | 在游戏所在的 Android 显示屏分别向上、向下各滑动两次并复读。返回 `complete=true`、两条互异记录和 `source=windows-ocr+maa`。官方配置清单与当前配置保持原样。此次未执行真实账号切换或日常。 |

在其他机器复测时，先执行 `maa_agent.py capture`，核实正在运行的 MAA、所选实例和两项增强。只打开一个 MAA。游戏已启动时直接测试，无需人为关闭游戏或禁用有效设置。用 GUI「截图测试」或符合条件的 `capture_test` 检查实际预览。已授权验证唤醒时，可单独提交 `{"task":"StartUp"}` 并等待对应回执。截图方法、触控就绪、游戏画面、任务完成各有独立证据。显示屏编号和截图耗时随实例与机器变化，不作为固定断言。
