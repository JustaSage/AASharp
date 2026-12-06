"""Plan and verify runs of named official Windows GUI configurations."""
import hashlib
import json
import time
from pathlib import Path

from accounts import PACKAGES


def need(condition, message):
    if not condition:
        raise ValueError(message)


def inventory(rpc, gui):
    need(gui.get("platform") == "windows", "官方 Profile 轮换目前支持 Windows MAA")
    reply = rpc("profiles", pid=gui["pid"])
    need(reply.get("pid") == gui["pid"] and reply.get("current") == gui["profile"], "读取期间 MAA 实例或配置已改变")
    result = {}
    for row in reply["profiles"]:
        name, snap = row["name"], row["snapshot"]
        need(name not in result and name == snap["profile"] and snap["pid"] == gui["pid"] and snap["platform"] == "windows",
             "官方配置清单不一致")
        result[name] = snap
    need(gui["profile"] in result, "官方配置清单缺少当前配置")
    return result


def wake(s):
    rows = [r for r in s["tasks"] if r["type"] == "StartUp"]
    need(len(rows) == 1 and rows[0]["enabled"], "配置须启用唯一的开始唤醒任务")
    settings = rows[0]["settings"]
    account = settings.get("AccountName")
    need(settings.get("AccountSwitchEnabled") is True and isinstance(account, str)
         and 0 < len(account) <= 128 and account.strip() == account and account.isprintable(),
         "请在该配置的开始唤醒中开启账号切换并填写游戏登录名")
    return account


def listing(rpc, gui):
    rows = []
    for name, s in inventory(rpc, gui).items():
        start = [r for r in s["tasks"] if r["type"] == "StartUp"]
        rows.append({"name": name, "client": s["client"], "address": s.get("address"),
                     "account_configured": len(start) == 1 and bool(start[0]["enabled"]
                         and start[0]["settings"].get("AccountSwitchEnabled") and start[0]["settings"].get("AccountName")),
                     "tasks": [r["type"] for r in s["tasks"] if r["enabled"]]})
    return {"ok": True, "current": gui["profile"], "profiles": rows}


def spec(plan, s, p):
    need(s.get("client") in PACKAGES and s.get("connection") == "adb" and s.get("address")
         and not s.get("auto_detect") and not s.get("detect_once"), "配置需指向支持切号的固定模拟器和客户端")
    need(all(r["settings"].get("IsEnable", False) is not None for r in s["tasks"]), "配置包含单次勾选，无法稳定轮换")
    account = wake(s)
    need(not any(r["enabled"] and r["type"] == "Custom" for r in s["tasks"]),
         "配置含有需从 GUI 手动执行的自定义任务")
    request = {k: p[k] for k in ("allow", "overrides") if k in p}
    row = plan(s, request)
    # WPF only switches when StartUp is submitted with the saved login. Report
    # the actual two phases, and keep the selector out of plan responses.
    startup = next(item for item in row["tasks"] if item["type"] == "StartUp")
    row["tasks"].remove(startup)
    startup["settings"].update(AccountSwitchEnabled=True, AccountName="[已设置]")
    row["tasks"].insert(0, startup)
    row.update(scope="profiles", profile=s["profile"])
    pin = hashlib.sha256(json.dumps([row,account], ensure_ascii=False, sort_keys=True).encode()).hexdigest()
    return row, account, pin


def preview(rpc, plan, gui, p):
    need(not (set(p) - {"scope", "profiles", "allow", "overrides"}), "多配置计划含有未支持的字段")
    names = p.get("profiles")
    need(isinstance(names, list) and names and all(isinstance(n,str) and n for n in names)
         and len(set(names)) == len(names), "请按执行顺序提供不重复的官方配置全名")
    configs = inventory(rpc, gui)
    runs, pins, targets = [], {}, []
    for name in names:
        need(name in configs, "找不到指定的官方配置 " + name)
        try:
            row, account, pins[name] = spec(plan, configs[name], p)
        except ValueError as exc:
            raise ValueError(f"{name}：{exc}") from None
        group = (row["client"],row["address"])
        ident = account.casefold()
        need(not any(group == g and (ident in prev or prev in ident) for g,prev in targets),
             "同一客户端与设备的多个配置含有相同或互相包含的登录名")
        targets.append((group,ident))
        runs.append(row)
    return ({"ok":True, "scope":"profiles", "runs":runs,
             "hazards":sorted({x for r in runs for x in r["hazards"]}),
             "missing_allow":sorted({x for r in runs for x in r["missing_allow"]})}, pins)


def activate(rpc, old, name, cancel):
    """Wait for the official restart. Never launch a replacement on timeout."""
    cancel()
    if old.get("profile") == name:
        return old
    reply = rpc("switch_profile", pid=old["pid"], expected_profile=old["profile"],profile=name)
    need(reply.get("pid") == old["pid"] and reply.get("profile") == name and reply.get("state") == "restart_requested",
         "未确认 MAA 接受了本次配置切换")
    deadline = time.monotonic() + 60
    while time.monotonic() < deadline:
        cancel()
        try:
            new = rpc("status", timeout=2)
        except (TimeoutError,ValueError):  # Bridge mailbox is unavailable during WPF startup.
            time.sleep(.25)
            continue
        if new.get("pid") != old["pid"]:
            need(new.get("platform") == "windows" and new.get("profile") == name and new.get("idle")
                 and old.get("maa_dir") and new.get("maa_dir")
                 and Path(new["maa_dir"]).resolve() == Path(old["maa_dir"]).resolve(),
                 "重启后的 MAA、配置或空闲状态不符，已停止")
            cancel()
            return new
        time.sleep(.25)
    raise TimeoutError("等待官方 MAA 重启并加载指定配置超时，未提交任务")
