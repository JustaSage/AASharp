// SPDX-License-Identifier: CC0-1.0 OR AGPL-3.0-only
namespace AASharp;

internal static partial class Cli
{
    // One fixture process per official restart. The controller gates the first
    // status call until its private mock knows this process's actual PID.
    internal static int TestHost()
    {
        InMaaHost = true;
        var token = Environment.GetEnvironmentVariable("AASHARP_PROFILE_HANDOFF");
        Environment.SetEnvironmentVariable("AASHARP_PROFILE_HANDOFF", null);
        var command = JsonNode.Parse(Console.ReadLine()!)!.AsObject();
        // Simulate the in-process bridge consuming an opaque mailbox ticket.
        // Neither the ticket key nor a production fixture control is persisted.
        using var switched = new ManualResetEventSlim();
        _ = Task.Run(() =>
        {
            if (Console.ReadLine() is not { } line) return;
            var request = JsonNode.Parse(line);
            string Take() => ConsumeHostedTicket(Str(request, "handoff_id"), Str(request, "expected_profile"),
                Str(request, "profile"));
            var key = Take();
            try { Take(); throw new Exception("ticket accepted twice"); }
            catch (InvalidOperationException) { }
            Console.WriteLine(key);
            switched.Set();
        });
        if (command["request"] is Obj plan)
        {
            var submitted = Submit(plan);
            Require(Flag(submitted, "ok"), Json(submitted));
            while (Active() && !switched.Wait(50)) { }
        }
        else ResumeHostedWorkflow(token);
        return 0;
    }
}
