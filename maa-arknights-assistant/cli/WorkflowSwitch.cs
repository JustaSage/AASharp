// SPDX-License-Identifier: CC0-1.0
namespace AASharp;

internal static partial class Cli
{
    /// <summary>
    /// Match just the current process's newly appended StartUp callbacks. A
    /// successful GUI receipt alone is insufficient to select the next queue.
    /// </summary>
    private sealed class SwitchProof
    {
        private const string Submission = "asst::Assistant::append_task StartUp ";
        private const string Callback = "Assistant::append_callback | ";
        private const string Missing = "MaaCore 切号证据缺失或不一致，未执行后续任务";
        private readonly ProgressTail tail = new();
        private readonly string path, client, account;
        private readonly Regex prefix;
        private bool submitted, active, login, listed, selected, home;
        private int chain;
        private string? result, completed;

        public SwitchProof(Obj gui, string account)
        {
            var dir = Str(gui, "maa_dir");
            Require(Path.IsPathFullyQualified(dir) && Int(gui, "pid") > 0, Missing);
            path = Path.Combine(dir, "debug", "asst.log");
            prefix = new Regex(@"^\[[^\]]+\]\[INF\]\[Px" + Int(gui, "pid") + @"\]\[Tx\d+\]\s+");
            this.account = account;
            client = Str(gui, "client");
            // Establish the EOF boundary before sending the one StartUp request.
            foreach (var _ in tail.Read(path)) { }
        }

        private bool Matches(string text)
        {
            if (client == "Official" && Regex.IsMatch(account, @"\A[0-9]{3}\*{4}[0-9]{4}\z"))
            {
                var phones = Regex.Matches(text, @"(?<!\d)\d{3}\*{4}\d{4}(?!\d)");
                return phones.Count == 1 && phones[0].Value == account;
            }
            return text.Contains(account, StringComparison.Ordinal);
        }

        public string Verify(Action cancel)
        {
            // The GUI may acknowledge success just before the final log flush.
            for (int attempt = 0; attempt < 6; ++attempt)
            {
                cancel();
                foreach (var (_, _, line) in tail.Read(path)) Consume(line);
                if (completed != null) return completed;
                if (attempt < 5) Thread.Sleep(200);
            }
            throw new InvalidOperationException("MaaCore 未确认本次切号，请检查 debug/asst.log。未执行后续任务");
        }

        private static Obj ParseProof(string raw)
        {
            try { return JsonNode.Parse(raw) as Obj ?? throw new InvalidOperationException(Missing); }
            catch (JsonException) { throw new InvalidOperationException(Missing); }
        }

        private void Consume(string text)
        {
            var match = prefix.Match(text);
            if (!match.Success) return;
            string line = text[match.Length..];
            if (line.StartsWith(Submission, StringComparison.Ordinal))
            {
                var args = ParseProof(line[Submission.Length..]);
                Require(!submitted && Str(args, "account_name") == account && Str(args, "client_type") == client, Missing);
                submitted = true;
            }
            else if (submitted && line.StartsWith("asst::Assistant::set_task_params ", StringComparison.Ordinal))
            {
                // Rewriting an isolated StartUp invalidates its requested login.
                throw new InvalidOperationException(Missing);
            }
            else if (line.StartsWith(Callback, StringComparison.Ordinal))
            {
                var firstSpace = line.IndexOf(' ', Callback.Length);
                if (firstSpace < 0) return;
                var name = line[Callback.Length..firstSpace];
                if (name is "TaskChainStart" or "TaskChainCompleted" or "TaskChainStopped" or "TaskChainError"
                    or "SubTaskStart" or "SubTaskCompleted" or "SubTaskExtraInfo" or "SubTaskError")
                    ObserveCallback(name, ParseProof(line[(firstSpace + 1)..]));
            }
        }

        private void ObserveCallback(string name, Obj data)
        {
            if (Str(data, "taskchain") != "StartUp") return;
            var id = Int(data, "taskid", -1);
            if (name == "TaskChainStart")
            {
                Require(submitted && chain == 0 && id > 0, Missing);
                chain = id;
                return;
            }
            Require(chain > 0 && completed == null, Missing);
            if (name.StartsWith("TaskChain", StringComparison.Ordinal))
            {
                Require(name == "TaskChainCompleted" && id == chain && !active && result != null && home, Missing);
                completed = result;
                return;
            }
            // v6.23.3 nested events can carry taskid 0 inside the matched chain.
            Require(id == 0 || id == chain, Missing);
            bool switching = Str(data, "subtask") == "AccountSwitchTask";
            if (switching && name == "SubTaskStart")
            {
                Require(!active, Missing);
                active = true;
                result = null;
                login = listed = selected = home = false;
            }
            else if (switching && name == "SubTaskError")
            {
                active = false;
                result = null;
            }
            else if (name == "SubTaskExtraInfo" && Str(data, "what") == "AccountSwitch")
            {
                Require(switching && active && Matches(Str(data["details"], "account_name")), Missing);
                selected = true;
            }
            else if (name == "SubTaskCompleted")
            {
                if (switching && active)
                {
                    Require(selected || (login && !listed), Missing);
                    result = selected ? "selected_row" : "current_ocr";
                    active = false;
                }
                else if (Str(data, "subtask") == "ProcessTask")
                {
                    var node = Str(data["details"], "task");
                    if (active)
                    {
                        listed |= node is "AccountManagerListAccount" or "AccountManagerListAccountBili";
                        login |= node is "AccountManagerLoginButton" or "AccountManagerLoginButtonBili";
                    }
                    else if (result != null && node is "StartUp" or "Home") home = true;
                }
            }
        }
    }
}
