
// Appended to MAAViewModel.swift so the selected rows reach the GUI's existing
// private startTasks implementation. This adapter never creates a MaaCore handle.
import AppKit
import Darwin

@MainActor
final class MaaGUIBridge {
    static let shared = MaaGUIBridge()
    typealias Object = [String: Any]
    private weak var model: MAAViewModel?
    private var poller: Task<Void, Never>?
    private var launching: Task<Void, Never>?
    private var run: Object = ["state": "idle"]
    private var expected = Set<UUID>()
    private var chains: [Int32: Bool] = [:]
    private var requestedAccount: String?
    private var observedAccount: String?
    private var processed = Set<String>()
    private var stopped = false
    private var directory: URL?
    private let fm = FileManager.default
    private let env = ProcessInfo.processInfo.environment
    private let clients = ["Official", "Bilibili", "txwy", "YoStarKR"]
    var active: Bool { launching != nil || run["state"] as? String == "running" }

    private struct Refusal: LocalizedError {
        let message: String
        init(_ text: String) { message = text }
        var errorDescription: String? { message }
    }

    func attach(_ current: MAAViewModel) {
        guard poller == nil else { return }
        model = current
        let root = env["MAA_BRIDGE_DIR"].map { URL(fileURLWithPath: $0, isDirectory: true) }
            ?? URL(fileURLWithPath: NSHomeDirectory()).appendingPathComponent(".maa-gui-bridge")
        do {
            try fm.createDirectory(at: root, withIntermediateDirectories: true,
                                   attributes: [.posixPermissions: 0o700])
            let attrs = try fm.attributesOfItem(atPath: root.path)
            guard attrs[.type] as? FileAttributeType == .typeDirectory,
                  (attrs[.ownerAccountID] as? NSNumber)?.uint32Value == geteuid(),
                  let perms = attrs[.posixPermissions] as? NSNumber,
                  perms.intValue & 0o077 == 0 else { throw Refusal("桥接目录须属于当前用户且权限为 0700") }
            directory = root
            poller = Task { [weak self] in
                while !Task.isCancelled {
                    await self?.poll()
                    try? await Task.sleep(for: .milliseconds(200))
                }
            }
        } catch {
            current.logError("MAA GUI Bridge: \(error.localizedDescription)")
        }
    }

    private func poll() async {
        guard let root = directory, let model,
              let names = try? fm.contentsOfDirectory(atPath: root.path) else { return }
        for name in names.filter({ $0.hasPrefix("request-") && $0.hasSuffix(".json") }).sorted().prefix(8) {
            let id = String(name.dropFirst(8).dropLast(5))
            guard id.utf8.count == 32, id.utf8.allSatisfy({ (48...57).contains($0) || (97...102).contains($0) }) else { continue }
            let file = root.appendingPathComponent(name)
            let claim = root.appendingPathComponent(".claimed-\(id)")
            let response = root.appendingPathComponent("response-\(id).json")
            do { try fm.moveItem(at: file, to: claim) } catch { continue }
            defer { try? fm.removeItem(at: claim) }
            let result: Object
            do {
                let attrs = try fm.attributesOfItem(atPath: claim.path)
                guard attrs[.type] as? FileAttributeType == .typeRegular,
                      (attrs[.ownerAccountID] as? NSNumber)?.uint32Value == geteuid(),
                      (attrs[.size] as? NSNumber)?.intValue ?? Int.max <= 1_048_576,
                      let req = try JSONSerialization.jsonObject(with: Data(contentsOf: claim)) as? Object,
                      req["id"] as? String == id, let until = req["expires"] as? Double, until.isFinite,
                      until > Date().timeIntervalSince1970, !processed.contains(id),
                      !fm.fileExists(atPath: response.path) else { throw Refusal("请求过期、重复或格式不正确") }
                if let pid = req["pid"] as? Int, pid != Int(getpid()) { throw Refusal("MAA 实例已变更") }
                if req["action"] as? String != "status" { processed.insert(id) }
                result = try await dispatch(req, id: id, model: model)
            } catch {
                result = ["ok": false, "error": error.localizedDescription]
            }
            do {
                let data = try JSONSerialization.data(withJSONObject: result)
                let tmp = root.appendingPathComponent(".reply-\(UUID().uuidString)")
                guard fm.createFile(atPath: tmp.path, contents: data, attributes: [.posixPermissions: 0o600])
                    else { throw Refusal("无法写入响应") }
                defer { try? fm.removeItem(at: tmp) }
                try fm.moveItem(at: tmp, to: response)
            } catch {
                model.logError("MAA GUI Bridge: \(error.localizedDescription)")
            }
        }
    }

    private var emulator: String {
        if let path = env["MAA_EMULATOR"], path.hasPrefix("/"), path.hasSuffix(".app") { return path }
        let apps = ["MuMuPlayer", "MuMuPlayer Pro", "MuMu模拟器", "MuMu模拟器 Pro", "BlueStacks Air", "BlueStacks"]
            .map { "/Applications/\($0).app" }.filter { fm.fileExists(atPath: $0) }
        return apps.count == 1 ? apps[0] : ""
    }

    private var accounts: [String] { UserDefaults.standard.stringArray(forKey: "AccountNames") ?? [] }

    private func mergeAccounts(_ names: [String], model: MAAViewModel) throws {
        guard clients.contains(model.clientChannel.rawValue), !names.isEmpty, names.count <= 100,
              Set(names).count == names.count, names.allSatisfy(validName) else {
            throw Refusal("该客户端不支持切号，或账号列表含无效、重复项")
        }
        var all = accounts
        for name in names where !all.contains(name) { all.append(name) }
        UserDefaults.standard.set(all, forKey: "AccountNames")
        guard accounts == all else { throw Refusal("未能回读 MAA 原生账号列表") }
        model.objectWillChange.send()
    }

    private func validName(_ name: String) -> Bool {
        !name.isEmpty && name.count <= 128 && name.trimmingCharacters(in: .whitespacesAndNewlines) == name &&
            name.rangeOfCharacter(from: .controlCharacters) == nil
    }

    private func item(_ row: DailyTask) -> (String, Object) {
        switch row.task {
        case .startup(let c):
            return ("StartUp", ["AccountName": c.account_name, "AccountSwitchEnabled": !c.account_name.isEmpty,
                                 "StartGame": c.start_game_enabled])
        case .fight(let c):
            return ("Fight", ["StagePlan": [c.stage], "EnableTimesLimit": c.times != nil, "TimesLimit": c.times ?? 0,
                              "UseMedicine": c.medicine != nil, "MedicineCount": c.medicine ?? 0,
                              "UseStone": c.stone != nil, "StoneCount": c.stone ?? 0,
                              "UseExpiringMedicine": c.medicine_expire_days > 0, "MedicineExpireDays": c.medicine_expire_days,
                              "Series": c.series ?? -1, "EnableTargetDrop": !(c.drops ?? [:]).isEmpty])
        case .infrast(let c):
            return ("Infrast", ["DormThreshold": Int((100 * c.threshold).rounded()), "UsesOfDrones": c.drones.rawValue,
                                "DormTrustEnabled": c.dorm_trust_enabled, "OriginiumShardAutoReplenishment": c.replenish,
                                "ContinueTraining": c.continue_training, "Mode": c.mode.rawValue])
        case .recruit(let c):
            return ("Recruit", ["MaxTimes": c.times, "UseExpedited": c.expedite, "RefreshLevel3": c.refresh])
        case .mall(let c):
            return ("Mall", ["Shopping": c.shopping, "VisitFriends": c.visitFriends, "CreditFight": c.creditFight,
                             "OnlyBuyDiscount": c.only_buy_discount, "ReserveMaxCredit": c.reserve_max_credit])
        case .award(let c):
            return ("Award", ["Award": c.award, "Mail": c.mail, "FreeGacha": c.recruit,
                              "Orundum": c.orundum, "Mining": c.mining])
        case .roguelike(let c):
            return ("Roguelike", ["Theme": c.theme.rawValue, "StartCount": c.starts_count, "Investment": c.investment_enabled])
        case .closedown: return ("CloseDown", [:])
        case .switchTheme: return ("SwitchTheme", [:])
        case .reclamation: return ("Reclamation", [:])
        }
    }

    private func changed(_ changes: Object, rows: [DailyTask]) throws -> [DailyTask] {
        var result = rows
        // Counts first so paired enable switches have a deterministic meaning.
        let sorted = changes.keys.sorted { a, b in
            func priority(_ k: String) -> Int {
                ["UseMedicine", "UseStone", "UseExpiringMedicine", "EnableTimesLimit", "AccountSwitchEnabled"]
                    .contains(String(k.split(separator: ".").last ?? "")) ? 1 : 0
            }
            return (priority(a), a) < (priority(b), b)
        }
        for key in sorted {
            let parts = key.components(separatedBy: ".")
            guard parts.count == 2, let value = changes[key] else { throw Refusal("设置键无效") }
            let indices = result.indices.filter { item(result[$0]).0 == parts[0] }
            guard indices.count == 1, let idx = indices.first else {
                throw Refusal("\(parts[0]) 在当前 GUI 队列中不存在或有多个条目")
            }
            let row = result[idx]
            let field = parts[1]
            let bad = Refusal("\(key) 不受支持或数值无效")
            func boolean() throws -> Bool {
                guard let n = value as? NSNumber, CFGetTypeID(n) == CFBooleanGetTypeID() else { throw bad }
                return n.boolValue
            }
            func integer(_ range: ClosedRange<Int>) throws -> Int {
                guard let n = value as? NSNumber, CFGetTypeID(n) != CFBooleanGetTypeID(),
                      let int = Int(exactly: n.doubleValue), range.contains(int) else { throw bad }
                return int
            }
            if field == "IsEnable" {
                result[idx].enabled = try boolean()
                continue
            }
            let task: MAATask
            switch row.task {
            case .startup(var c):
                switch field {
                case "AccountName":
                    guard let text = value as? String, text.isEmpty || validName(text) else { throw bad }
                    c.account_name = text
                case "AccountSwitchEnabled":
                    if try !boolean() { c.account_name = "" }
                    else if c.account_name.isEmpty { throw Refusal("请同时指定 StartUp.AccountName") }
                case "StartGame": c.start_game_enabled = try boolean()
                default: throw bad
                }
                task = .startup(c)
            case .fight(var c):
                switch field {
                case "StagePlan":
                    guard let list = value as? [String], list.count == 1, let stage = list.first,
                          stage.range(of: #"^[A-Za-z0-9][A-Za-z0-9@-]{0,63}$"#, options: .regularExpression) != nil,
                          !stage.lowercased().hasPrefix("ssreopen-") else { throw bad }
                    c.stage = stage
                case "TimesLimit": c.times = try integer(1...10000)
                case "EnableTimesLimit": c.times = try boolean() ? (c.times ?? 1) : nil
                case "MedicineCount": c.medicine = try integer(0...10000)
                case "StoneCount": c.stone = try integer(0...10000)
                case "UseMedicine": c.medicine = try boolean() ? (c.medicine ?? 0) : nil
                case "UseStone": c.stone = try boolean() ? (c.stone ?? 0) : nil
                case "UseExpiringMedicine": c.medicine_expire_days = try boolean() ? max(1, c.medicine_expire_days) : 0
                case "MedicineExpireDays": c.medicine_expire_days = try integer(0...365)
                case "Series":
                    let series = try integer(-1...10)
                    c.series = series < 0 ? nil : series
                case "EnableTargetDrop":
                    if try !boolean() { c.drops = nil }
                    else if (c.drops ?? [:]).isEmpty { throw bad }
                default: throw bad
                }
                task = .fight(c)
            case .infrast(var c):
                switch field {
                case "DormThreshold": c.threshold = Double(try integer(0...100)) / 100
                case "UsesOfDrones":
                    guard let raw = value as? String, let drone = InfrastConfiguration.DroneUsage(rawValue: raw) else { throw bad }
                    c.drones = drone
                case "DormTrustEnabled": c.dorm_trust_enabled = try boolean()
                case "OriginiumShardAutoReplenishment": c.replenish = try boolean()
                case "ContinueTraining": c.continue_training = try boolean()
                default: throw bad
                }
                task = .infrast(c)
            case .recruit(var c):
                switch field {
                case "MaxTimes": c.times = try integer(1...10000)
                case "UseExpedited": c.expedite = try boolean()
                case "RefreshLevel3": c.refresh = try boolean()
                default: throw bad
                }
                task = .recruit(c)
            case .mall(var c):
                switch field {
                case "Shopping": c.shopping = try boolean()
                case "VisitFriends": c.visitFriends = try boolean()
                case "CreditFight": c.creditFight = try boolean()
                case "OnlyBuyDiscount": c.only_buy_discount = try boolean()
                case "ReserveMaxCredit": c.reserve_max_credit = try boolean()
                default: throw bad
                }
                task = .mall(c)
            case .award(var c):
                switch field {
                case "Award": c.award = try boolean()
                case "Mail": c.mail = try boolean()
                case "Orundum": c.orundum = try boolean()
                case "Mining": c.mining = try boolean()
                case "FreeGacha" where (try? boolean()) == false: c.recruit = false
                default: throw bad
                }
                task = .award(c)
            case .roguelike(var c):
                switch field {
                case "StartCount": c.starts_count = try integer(1...10000)
                case "Investment": c.investment_enabled = try boolean()
                case "Theme":
                    guard let raw = value as? String, let theme = RoguelikeConfiguration.Theme(rawValue: raw) else { throw bad }
                    c.theme = theme
                default: throw bad
                }
                task = .roguelike(c)
            default: throw bad
            }
            result[idx] = DailyTask(id: row.id, task: task, enabled: row.enabled)
        }
        return result
    }


    private func dispatch(_ req: Object, id: String, model: MAAViewModel) async throws -> Object {
        let action = req["action"] as? String
        if model.status == .idle, launching == nil, active {
            run["state"] = "unverified"
            run["error"] = "GUI 已空闲，但缺少本轮完成回调"
        }
        let idle = model.status == .idle && !active
        if action == "status" {
            let rows = model.tasks.map { row -> Object in
                let (name, settings) = item(row)
                return ["type": name, "enabled": row.enabled, "settings": settings,
                        "status": model.taskStatus[row.id].map { String(describing: $0) } ?? "idle"]
            }
            let logs = (model.logStore as? NewViewModel)?.logs.suffix(35).map { String($0.content.prefix(500)) } ?? []
            return ["ok": true, "platform": "macos", "pid": Int(getpid()), "idle": idle,
                    "client": model.clientChannel.rawValue, "adb": Bundle.main.url(forAuxiliaryExecutable: "adb")?.path ?? "",
                    "address": model.connectionAddress, "maa_dir": Bundle.main.resourceURL?.path ?? "",
                    "emulator": emulator, "connection": model.touchMode == .MacPlayTools ? "PlayCover" : "adb",
                    "profile": model.dailyTaskProfile, "accounts": accounts, "tasks": rows,
                    "run": run, "logs": logs, "hazards": [String]()]
        }
        if action == "stop" {
            if active || model.status == .busy {
                userStopped()
                if model.status == .busy { try await model.stop() }
            }
            return ["ok": true]
        }
        guard idle else { throw Refusal("MAA 正在运行，请先查询状态") }
        switch action {
        case "emulator":
            if model.touchMode == .MacPlayTools {
                guard await model.startGame(client: model.clientChannel) else { throw Refusal("PlayCover 启动失败") }
            } else {
                guard !emulator.isEmpty else { throw Refusal("未定位唯一模拟器，请为 MAA 设置 MAA_EMULATOR 的 .app 绝对路径") }
                let url = URL(fileURLWithPath: emulator)
                _ = try await NSWorkspace.shared.openApplication(at: url, configuration: .init())
            }
            return ["ok": true]
        case "configure":
            guard let changes = req["changes"] as? Object, !changes.isEmpty else { throw Refusal("缺少 changes") }
            let rows = try changed(changes, rows: model.tasks)
            if let name = changes["StartUp.AccountName"] as? String, !name.isEmpty {
                try mergeAccounts([name], model: model)
            }
            let old = model.tasks
            // MAA's $tasks subscriber performs native profile storage. Verify the actual file.
            model.tasks = rows
            guard let data = try? Data(contentsOf: model.tasksURL),
                  let restored = try? PropertyListDecoder().decode([DailyTask].self, from: data), restored == rows
            else {
                model.tasks = old
                throw Refusal("MAA 日常设置未能回读，已恢复队列")
            }
            return ["ok": true]
        case "sync":
            guard let names = req["accounts"] as? [String] else { throw Refusal("缺少账号列表") }
            try mergeAccounts(names, model: model)
            return ["ok": true, "count": names.count, "accounts": accounts]
        case "start":
            guard let mode = req["mode"] as? String else { throw Refusal("缺少 mode") }
            let overrides = req["overrides"] ?? Object()
            guard let changes = overrides as? Object else { throw Refusal("overrides 应为设置对象") }
            var rows = try changed(changes, rows: model.tasks)
            var selector: String?
            switch mode {
            case "daily":
                rows = rows.filter(\.enabled)
            case "remaining":
                rows = rows.filter { $0.enabled && item($0).0 != "StartUp" }
            case "task":
                guard let name = req["task"] as? String else { throw Refusal("缺少 task") }
                rows = rows.filter { item($0).0 == name }
                guard rows.count == 1 else { throw Refusal("该任务不存在或有多个同类型条目") }
                rows[0].enabled = true
            case "switch":
                guard let account = req["account"] as? String, validName(account), accounts.contains(account),
                      clients.contains(model.clientChannel.rawValue) else { throw Refusal("账号未同步或客户端不支持切换") }
                selector = account
                rows = rows.filter { item($0).0 == "StartUp" }
                if rows.isEmpty { rows = [DailyTask(config: StartupConfiguration())] }
                guard rows.count == 1 else { throw Refusal("有多个唤醒设置，无法唯一选择") }
                rows[0].enabled = true
            default: throw Refusal("不支持的运行模式")
            }
            guard !rows.isEmpty else { throw Refusal("没有可执行的 GUI 任务") }
            for i in rows.indices {
                let row = rows[i]
                if case .startup(var c) = row.task {
                    c.account_name = selector ?? ""
                    c.client_type = model.clientChannel
                    rows[i] = .init(id: row.id, task: .startup(c), enabled: true)
                }
            }
            expected = Set(rows.map(\.id))
            chains = [:]
            stopped = false
            requestedAccount = selector
            observedAccount = nil
            run = ["state": "running", "id": id, "mode": mode, "tasks": rows.map { item($0).0 }]
            let selection = rows
            launching = Task { [weak self] in
                guard let self else { return }
                defer { launching = nil }
                do {
                    try Task.checkCancellation()
                    guard model.status == .idle else { throw Refusal("GUI 已有其他任务") }
                    model.logStore?.setDailyTasksDetailMode(.log)
                    try await model.startTasks(bridgeSelection: selection)
                    if stopped, model.status == .busy { try await model.stop() }
                } catch {
                    run["state"] = stopped ? "stopped" : "failed"
                    run["error"] = error.localizedDescription
                    model.logError("MAA GUI Bridge: \(error.localizedDescription)")
                }
            }
            return ["ok": true, "id": id]
        default: throw Refusal("未知操作")
        }
    }

    func userStopped() {
        guard active else { return }
        stopped = true
        launching?.cancel()
        run["state"] = "stopped"
    }

    func chain(_ id: Int32, success: Bool) {
        guard active, let uuid = model?.taskIDMap[id], expected.contains(uuid) else { return }
        chains[id] = (chains[id] ?? true) && success
    }

    func switched(to account: String) {
        guard active, requestedAccount != nil else { return }
        observedAccount = account
    }

    func finished(_ ids: [Int32], model: MAAViewModel) {
        guard active, !stopped else { return }
        let mapped = model.taskIDMap.filter { expected.contains($0.value) }
        let complete = Set(mapped.values) == expected && Set(ids) == Set(mapped.keys)
            && Set(chains.keys) == Set(mapped.keys)
        if chains.values.contains(false) {
            run["state"] = "failed"
            run["error"] = "MaaCore 返回 TaskChainError"
        } else if !complete {
            run["state"] = "unverified"
            run["error"] = "缺少本轮任务的完成回调"
        } else if let target = requestedAccount, let actual = observedAccount, !actual.contains(target) {
            run["state"] = "failed"
            run["error"] = "切号回调与预期账号不符"
        } else {
            // When the login page already shows the requested account, MaaCore emits
            // no AccountSwitch event. A successful targeted StartUp is still required.
            run["state"] = "completed"
            if requestedAccount != nil {
                run["switch_evidence"] = observedAccount == nil ? "targeted_startup" : "account_switch_and_startup"
            }
        }
    }
}
