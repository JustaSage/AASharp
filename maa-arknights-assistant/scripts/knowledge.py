"""Local MAA manual search and side-effect-free diagnosis for GUI snapshots."""
import collections
import functools
import math
import re
import unicodedata
from pathlib import Path

MANUAL = Path(__file__).resolve().parents[1] / "references" / "manual"
DOCS = "https://docs.maa.plus/zh-cn/"
ALIASES = {
    "切换账号": ("账号切换", "switch account", "account switch", "accountswitch", "account_name", "换号", "切账号", "切号", "切换帐号"),
    "账号列表": ("account list", "accountnames", "登录名", "录入账号", "添加账号"),
    "全部账号": ("所有号", "所有账号", "全部号", "每个号", "每个账号", "多账号", "多开账号", "all accounts", "multi-account", "multi account"),
    "清日常": ("daily", "日常", "一键长草", "长草", "清体力"),
    "开始唤醒": ("login", "startup", "wake up", "启动游戏"),
    "模拟器": ("emulator", "mumu", "bluestacks", "雷电", "蓝叠", "夜神"),
    "连接失败": ("connectfailed", "connection refused", "连接不上", "连不上", "连接错误"),
    "启动失败": ("崩溃", "闪退", "crash", "启动不了", "打不开", "启动报错"),
    "截图异常": ("screencapfailed", "screenshot", "黑屏", "截图失败"),
    "触控增强": ("mumuextrasinputstatus", "后台保活", "应用保活", "minitouch 保活"),
    "截图增强": ("mumuextras", "rawbync", "fastestwaytoscreencap"),
    "理智作战": ("fight", "combat", "刷图", "刷关", "代理倍率", "理智药", "碎石"),
    "公开招募": ("recruit", "公招", "招聘许可", "加急许可", "保留词"),
    "基建换班": ("infrast", "base rotation", "换班", "心情阈值", "无人机", "drones"),
    "信用收支": ("mall", "credit shop", "信用商店", "购物"),
    "领取奖励": ("award", "rewards", "领奖", "邮件"),
    "自动肉鸽": ("roguelike", "integrated strategy", "集成战略"),
    "库存保持": ("depot", "仓库识别", "材料库存"),
    "剿灭": ("annihilation", "全权委托"),
    "远程控制协议": ("remote control", "heartbeat", "linkstart", "远控"),
    "macos": ("mac版", "mac 版", "mac gui", "maamacgui", "苹果电脑", "macplaytools"),
    "gui 桥接": ("gui bridge", "桥接", "maa_bridge_dir"),
    "日志": ("logs", "asst.log", "gui.log", "排查错误", "故障排查"),
    "定时执行": ("定时任务", "闹钟", "scheduler", "timer"),
}


def _norm(text):
    return unicodedata.normalize("NFKC", text).casefold().replace("帐号", "账号")


def _terms(text):
    terms = set()
    for token in re.findall(r"[a-z][a-z0-9_]+|[\u3400-\u9fff]+", text):
        if token.isascii():
            terms.add(token)
        else:
            terms.update(token[i:i + 2] for i in range(len(token) - 1))
    return terms


@functools.lru_cache(maxsize=1)
def _index():
    rows = []
    freq = collections.Counter()
    for path in sorted(MANUAL.glob("*.md")):
        contents = path.read_text(encoding="utf-8")
        title = contents.splitlines()[0].lstrip("# ")
        sources = re.findall(r"\((https://[^\s)]+)\)", contents)
        for section in re.split(r"(?m)^## ", contents)[1:]:
            header, _, body = section.partition("\n")
            # Match human text rather than repeated URL components.
            plain = re.sub(r"\[([^\]]+)\]\([^)]+\)", r"\1", body).strip()
            head = _norm(header)
            content = _norm(plain)
            h, t, b = _terms(head), _terms(_norm(title)), _terms(content)
            freq.update(h | t | b)
            urls = re.findall(r"\((https://[^\s)]+)\)", section) or sources
            row = {"title": title, "file": path.name, "section": header,
                   "text": plain, "sources": list(dict.fromkeys(urls))}
            rows.append((row, head, content, h, t, b))
    return rows, freq


def search(query: str) -> dict:
    """Return the best matching complete sections, without sending queries anywhere."""
    if not isinstance(query, str) or not 1 <= len(query.strip()) <= 512:
        raise ValueError("请输入 1 至 512 个字符的文档查询")
    q = _norm(query.strip())
    words = _terms(q)
    aliases = {key for key, synonyms in ALIASES.items() if key in q or any(x in q for x in synonyms)}
    if "全部账号" in q:
        aliases.add("全部账号")
    for term in aliases:
        words.update(_terms(term))
    rows, freq = _index()
    scores = []
    for item, head, content, h, t, b in rows:
        matches = words & (h | t | b)
        if not matches:
            continue
        weight = sum((1 + math.log((len(rows) + 1) / (freq[w] + 1))) *
                     (4 if w in h else 1.5 if w in t else 1) for w in matches)
        weight += 28 if q in head else 10 if q in content else 0
        weight += sum(13 if a in head else 4 if a in content else 0 for a in aliases)
        if item["file"] == "00-index.md":
            weight *= 0.18 if not re.search(r"文档|链接|索引|官网|官方|source|docs", q) else 1.4
        if ("macos" in aliases or any(w in q for w in ("mac", "playcover"))) and item["file"] == "06-macos.md":
            weight *= 2.3
        if "全部账号" in aliases and head.startswith("所有账号"):
            weight += 60
        if "清日常" in aliases and "全部账号" not in aliases and head.startswith("单号清日常"):
            weight += 75
        if "触控增强" in aliases and "保活" in head and "触控增强" in head:
            weight += 65
        if "windows" in q and item["file"] == "06-macos.md":
            weight *= 0.4
        scores.append(dict(item, score=round(weight, 2)))
    scores.sort(key=lambda x: -x["score"])
    hits = [x for x in scores[:4] if x["score"] >= scores[0]["score"] * .25]
    return {"ok": True, "hits": hits, "version": "v6.23.3",
            "index": "references/manual/00-index.md", "official": DOCS + "manual/newbie.html"}


# Never echo source lines, usernames, secrets, device serials, paths or OCR text.
# A result carries a fixed diagnosis and a count, never an executable action.
_RULES = [
    ("bridge", r"桥接无响应|gui 未连接|未收到.*回执|实例已变更|gui bridge.{0,20}(?:timeout|refused)|请求过期",
     "GUI 桥接未确认请求", "查看目标桌面版是否已通过正确的桥接入口启动，核对实例和请求目录，先查状态而非重复派单。", "manual/newbie"),
    ("authorization", r"unauthori[sz]ed|未授权|调试授权|授权弹窗|设备未允许",
     "设备未完成 ADB 授权", "在目标设备确认调试授权后复查在线状态，不换设备或删密钥。", "manual/device/android"),
    ("verification", r"验证码|人机验证|身份验证|扫码登录|登录过期|需要验证|captcha|verification required|login expired",
     "登录或验证受阻", "等待必要的本人验证，完成后重新确认当前账号，勿重复登录或刷图。", "manual/introduction/startup"),
    ("account", r"账号列表.{0,12}(?:无法|为空|重复|不完整|未识别)|登录名.{0,12}(?:重复|歧义|不唯一)|account\s*switch.{0,32}(?:error|failed|mismatch)|(?:切号|账号切换|切换账号|登录|账号核验).{0,12}(?:失败|不符|错误|异常)|账号不匹配|身份不符|account mismatch|startup:(?:error|failed|failure)",
     "唤醒或切换账号异常", "核对登录名的唯一性、已登录列表、客户端及首页身份。在核实前暂停这个账号的后续执行。", "manual/introduction/startup"),
    ("permission", r"屏幕录制权限未开启|未开启屏幕录制权限|录屏权限|screen capture permission|accessibility permission|辅助功能权限",
     "系统界面访问受限", "核对缺少权限的是 GUI 还是控制它的应用。按系统要求完成授权后复查截图。", "manual/device/macos"),
    ("version", r"unknown[ _]?task|versionmismatch|version mismatch|版本不匹配|版本不一致|资源.{0,9}(?:加载失败|缺失)|failed to load resource",
     "程序与资源可能不匹配", "核对 GUI、MaaCore 和活动资源是否属于同一套完整安装，查看首个缺失的任务或文件。", "manual/faq"),
    ("resolution", r"unsupportedresolution|resolution(?:error|changed)|分辨率.{0,15}(?:错误|不支持|改变|变化)|不支持.{0,8}分辨率",
     "分辨率异常或运行中变化", "待 GUI 空闲后核对横屏尺寸与缩放，重新抓取目标窗口画面。", "manual/newbie"),
    ("screenshot", r"screencapfailed|截图失败|黑屏|无法截图|failed to (?:take screenshot|capture)",
     "截图通道异常", "核对窗口是否可见、画面是否稳定和截图模式。MacSCK 检查录屏权限，恢复后先单独截图。", "manual/faq"),
    ("touch", r"touchmodenotavailable|触控模式.{0,10}(?:不可用|不支持)|不支持.{0,8}触控|(?:maa|mini)touch.{0,12}fail",
     "触控模式不可用", "核对模拟器和 Android 版本，空闲后仅切换到该环境支持的触控模式并验证。", "manual/connection"),
    ("stage", r"关卡.{0,15}(?:未开放|未解锁|不开放|无法代理|导航失败|不存在)|(?:代理指挥|全权委托).{0,6}(?:不可用|未解锁)|stage(?:notfound|navigationfailed)|fight:(?:error|failed|failure)",
     "作战或关卡导航异常", "检查实际关卡、游戏日、代理解锁、活动资源和已结算次数。不要擅自改刷其他关卡。", "manual/introduction/combat"),
    ("sanity", r"理智不足|没有理智|insufficient sanity|not enough sanity",
     "可用理智不足", "先核对实际次数和倍率，可能已经正常提前结束。不要自动吃药、碎石或重跑。", "manual/introduction/combat"),
    ("maintenance", r"服务器维护|维护中|停服维护|server maintenance|客户端需要更新",
     "客户端更新或服务器维护", "确认游戏可进入后重新核实账号与未完成项，维护期间不要重复尝试。", "manual/faq"),
    ("config", r"adb 路径不可用|选择明确的模拟器地址|无效的 adb 路径|模拟器路径.{0,8}(?:不正确|未配置|不存在)",
     "模拟器路径或连接配置不全", "核实当前配置中模拟器实例、ADB 文件和地址。不要自行遍历其他端口或连接未选中的设备。", "manual/connection"),
    ("connection", r"连接超时|adb connection failed|connect failed|connectfailed|failed to connect|cannot connect|could not connect|connection refused|device offline|\boffline\b|device not found|no devices? (?:found|attached)|\bdisconnect(?:ed)?\b|连接失败|连接模拟器失败|无法连接|连接已断开|断开连接|设备离线|未找到设备|未连接模拟器|adb 调用失败|未检测到设备|模拟器.{0,9}(?:启动超时|尚未就绪|未就绪)",
     "连接目标不可达", "检查当前实例是否启动、端口是否和 GUI 一致。仅对已指定且空闲的目标重连一次，再复查设备和截图。", "manual/connection"),
]
_RECOVERED = re.compile(r"\b(?:reconnected|connected|uuidgot|resolutiongot)\b|重连成功|连接成功|已成功连接|已连接至", re.I)


def diagnose(snapshot: dict) -> dict:
    """Classify trusted status fields locally. Only the caller can reconnect a device."""
    if not isinstance(snapshot, dict):
        raise ValueError("需要 GUI 状态对象")
    run = snapshot.get("run") or {}
    logs = snapshot.get("logs") or []
    hazards = snapshot.get("hazards") or []
    if not isinstance(run, dict) or not isinstance(logs, list) or not isinstance(hazards, list):
        raise ValueError("无法解析 GUI 状态")
    state = str(run.get("state", "idle")).lower()
    evidence = run.get("evidence", [])
    if not isinstance(evidence, list):
        evidence = [evidence]
    lines = [line[:1500] for line in [*logs[-64:], run.get("reason"), run.get("error"), *evidence[-32:]] if isinstance(line, str)]
    diagnoses = []
    def add(code, problem, advice, source):
        diagnoses.append({"code": code, "problem": problem, "advice": advice,
                          "sources": [DOCS + source + ".html"]})
    if hazards:
        add("hazards", "GUI 配有脚本或结束动作", "核对启动和结束脚本、关机、退出模拟器等操作，避免中断多账号日常。", "manual/introduction/others")
    active = snapshot.get("idle") is False or state in ("running", "busy", "stopping", "pending", "starting")
    if active:
        add("active", "GUI 正在运行或切换状态", "观察当前任务进度和重连结果，不要重复启动或并行控制设备。", "protocol/callback-schema")
    recent_connection = -1
    recovered = max((i for i, line in enumerate(lines) if _RECOVERED.search(line)), default=-1)
    for code, pattern, problem, advice, source in _RULES:
        matches = [i for i, line in enumerate(lines) if re.search(pattern, line, re.I)]
        if not matches:
            continue
        if code == "connection":
            if matches[-1] <= recovered or state in ("completed", "success"):
                continue
            recent_connection = matches[-1]
        add(code, problem, advice, source)
    if all(d["code"] in ("active", "hazards") for d in diagnoses) and (state in ("failed", "error", "unverified", "unknown", "timeout", "stopped") or
                          any(re.search("TaskChainError|TaskChainStopped|SubTaskError|任务失败|任务错误|任务出错|:Error|:failure", s, re.I) for s in lines)):
        add("incomplete", "本轮未能确认全部完成", "按当前任务 ID 查首个错误、跳过或手动停止的原因，核实已完成部分，不重放整队。", "protocol/callback-schema")
    address = snapshot.get("address")
    tcp = re.fullmatch(r"(?:127\.0\.0\.1|localhost):([0-9]{1,5})", address, re.I) if isinstance(address, str) else None
    can_repair = (recent_connection >= 0 and len(diagnoses) == 1 and state in ("idle", "failed", "error")
                  and snapshot.get("idle") is True and snapshot.get("connection") == "adb"
                  and bool(snapshot.get("adb")) and tcp and 0 < int(tcp.group(1)) <= 65535)
    if recent_connection >= 0 and snapshot.get("connection") == "PlayCover":
        add("playcover", "请核对 PlayCover 连接", "使用游戏标题栏的实际工具地址及 MacPlayTools，保持窗口可见，不要执行 ADB 重连。", "manual/device/macos")
    return {"ok": True, "diagnoses": diagnoses, "repair": "reconnect" if can_repair else None,
            "summary": "。".join(d["problem"] for d in diagnoses) or "当前信息未显示已知故障，不能据此确认日常已完成。"}
