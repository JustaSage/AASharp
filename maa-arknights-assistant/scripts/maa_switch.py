"""Verify one Windows StartUp against new callbacks from the selected GUI only."""
import json
import re
import time

from accounts import PHONE
from maa_progress import _Tail, _logpath


class SwitchProof:
    def __init__(self, gui, account):
        self.path, self.tail = _logpath(gui), _Tail()
        self.account, self.client = account, gui["client"]
        self.prefix = re.compile(rb"^\[[^\]]+\]\[INF\]\[Px" + str(int(gui["pid"])).encode() + rb"\]\[Tx\d+\]\s+")
        # Attach before sending start. Never reuse an earlier run or a rotated backup.
        list(self.tail.read(self.path))
        self.submitted = self.active = self.login = self.listed = self.selected = self.home = False
        self.chain = self.result = self.completed = None

    def matches(self, text):
        if not isinstance(text, str):
            return False
        if self.client == "Official" and PHONE.fullmatch(self.account):
            return re.findall(r"(?<!\d)\d{3}\*{4}\d{4}(?!\d)", text) == [self.account]
        return self.account in text

    def verify(self, cancel):
        # The GUI can finish just before MaaCore flushes the terminal line.
        for attempt in range(6):
            cancel()
            if self.read():
                return self.completed
            if attempt < 5:
                time.sleep(.2)
        raise ValueError("MaaCore 未确认本次切号，请检查 debug/asst.log。未执行后续任务")

    def read(self):
        # v6.23.3 StartUp children carry taskid=0. Bracket them with the
        # matching outer task ID, rather than treating zero as a global ID.
        for _, _, line in self.tail.read(self.path):
            match = self.prefix.match(line)
            if not match:
                continue
            line = line[match.end():]
            if line.startswith(b"asst::Assistant::append_task StartUp "):
                params = self._object(line.split(b" ", 2)[2])
                if self.submitted or params.get("account_name") != self.account or params.get("client_type") != self.client:
                    self._fail()
                self.submitted = True
            elif self.submitted and line.startswith(b"asst::Assistant::set_task_params "):
                # This isolated request has exactly one task. A rewrite could
                # invalidate the account bound to the current-login OCR check.
                self._fail()
            elif line.startswith(b"Assistant::append_callback | "):
                event, _, raw = line[len(b"Assistant::append_callback | "):].partition(b" ")
                if event in (b"TaskChainStart", b"TaskChainCompleted", b"TaskChainStopped", b"TaskChainError",
                             b"SubTaskStart", b"SubTaskCompleted", b"SubTaskExtraInfo", b"SubTaskError"):
                    self._event(event, self._object(raw))
        return self.completed

    @staticmethod
    def _fail():
        raise ValueError("MaaCore 切号证据缺失或不一致，未执行后续任务")

    def _object(self, raw):
        try:
            data = json.loads(raw)
            if isinstance(data, dict):
                return data
        except (ValueError, RecursionError):
            pass
        self._fail()

    def _event(self, event, data):
        if data.get("taskchain") != "StartUp":
            return
        task = data.get("taskid")
        if event == b"TaskChainStart":
            if not self.submitted or self.chain is not None or type(task) is not int or task <= 0:
                self._fail()
            self.chain = task
            return
        if not self.chain or self.completed:
            self._fail()
        if event.startswith(b"TaskChain"):
            if event != b"TaskChainCompleted" or task != self.chain or self.active or not self.result or not self.home:
                self._fail()
            self.completed = self.result
            return
        if task not in (0, self.chain):
            self._fail()
        switch = data.get("subtask") == "AccountSwitchTask"
        if switch and event == b"SubTaskStart":
            if self.active:
                self._fail()
            self.active, self.result = True, None
            self.login = self.listed = self.selected = self.home = False
        elif switch and event == b"SubTaskError":
            self.active, self.result = False, None  # StartUp may restart the game and try again.
        elif event == b"SubTaskExtraInfo" and data.get("what") == "AccountSwitch":
            details = data.get("details")
            if not switch or not self.active or not isinstance(details, dict) or not self.matches(details.get("account_name")):
                self._fail()
            self.selected = True
        elif event == b"SubTaskCompleted":
            if switch and self.active:
                # AccountSwitchTask::_run emits AccountSwitch only when it
                # selected an OCR row. The equal_current_account branch instead
                # completes the login button directly, without opening the list.
                if not self.selected and (not self.login or self.listed):
                    self._fail()
                self.result = "selected_row" if self.selected else "current_ocr"
                self.active = False
            elif data.get("subtask") == "ProcessTask":
                details = data.get("details")
                node = details.get("task") if isinstance(details, dict) else None
                if self.active:
                    self.listed |= node in ("AccountManagerListAccount", "AccountManagerListAccountBili")
                    self.login |= node in ("AccountManagerLoginButton", "AccountManagerLoginButtonBili")
                elif self.result and node in ("StartUp", "Home"):
                    # Both match the home screen template in v6.23.3 resources.
                    self.home = True
