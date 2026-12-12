// SPDX-License-Identifier: CC0-1.0 OR AGPL-3.0-only
using System.Security.Principal;
using System.ServiceProcess;

namespace AASharp.Health;

sealed class HealthService : ServiceBase
{
    readonly object gate = new();
    Timer? timer;
    HealthService()
    {
        ServiceName="AASharpHealth";
        AutoLog=false;
        CanHandleSessionChangeEvent=true;
        CanShutdown=true;
        CanStop=true;
    }

    static int Main()
    {
        using var user = WindowsIdentity.GetCurrent();
        if (Environment.UserInteractive || user.User?.IsWellKnown(WellKnownSidType.LocalServiceSid) != true)
            return 5;
        using var service = new HealthService();
        Run(service);
        return 0;
    }

    protected override void OnStart(string[] args)
    {
        lock (gate) timer = new Timer(Sample, null, 0, 30000);
    }

    void Sample(object? ignored)
    {
        lock (gate)
        {
            if (timer==null) return;
            try
            {
                var state = DesktopObservation.Sample(HealthEvents.Log.Desktop);
                HealthEvents.Log.Sample(state.Console, state.Count, state.Unknown);
            }
            catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception
                                       or UnauthorizedAccessException or System.Security.SecurityException)
            {
                HealthEvents.Log.Unavailable(e.HResult);
            }
        }
    }

    protected override void OnSessionChange(SessionChangeDescription change)
    {
        HealthEvents.Log.Session(change.SessionId, (int)change.Reason);
        lock (gate) timer?.Change(0,30000);
    }

    protected override void OnStop()
    {
        lock (gate)
        {
            timer?.Dispose();
            timer=null;
        }
    }

    protected override void OnShutdown() => OnStop();
}
