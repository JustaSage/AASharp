// SPDX-License-Identifier: CC0-1.0 OR AGPL-3.0-only
using Microsoft.Win32.SafeHandles;
using System.Diagnostics;
using System.Diagnostics.Tracing;
using System.Runtime.InteropServices;

namespace AASharp.Health;

// The event is a non-authoritative health hint, never an authorization check.
// The observer can only wait for it. No control channel or desktop launch exists.
internal static class DesktopObservation
{
    [DllImport("kernel32.dll", ExactSpelling=true, CharSet=CharSet.Unicode, SetLastError=true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    static extern SafeWaitHandle OpenEventW(uint access, bool inherit, string name);
    [DllImport("kernel32.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    static extern uint WaitForSingleObject(SafeWaitHandle handle, uint timeout);
    [DllImport("kernel32.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    static extern uint WTSGetActiveConsoleSessionId();

    internal static bool? Present(int session, int pid)
    {
        if (session <= 0 || pid <= 0) return false;
        using var marker = OpenEventW(0x00100000, false, $@"Global\AASharp.Desktop.v1.{session}.{pid}");
        if (marker.IsInvalid) return Marshal.GetLastPInvokeError()==2 ? false : null;
        return WaitForSingleObject(marker,0) == 0;
    }

    internal static (int Console, int Count, int Unknown) Sample(Action<int,int> report)
    {
        int console = unchecked((int)WTSGetActiveConsoleSessionId());
        int count=0, unknown=0;
        foreach (var candidate in Process.GetProcessesByName("aa#"))
        {
            using (candidate)
            {
                try
                {
                    int session=candidate.SessionId;
                    switch (Present(session,candidate.Id))
                    {
                        case true: report(session,candidate.Id); count++; break;
                        case null: unknown++; break;
                    }
                }
                catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception)
                {
                    unknown++;
                }
            }
        }
        return (console,count,unknown);
    }
}

[EventSource(Name="AASharp-Health")]
internal sealed class HealthEvents : EventSource
{
    internal static readonly HealthEvents Log = new();
    private HealthEvents() : base(EventSourceSettings.EtwSelfDescribingEventFormat) { }
    [Event(1,Level=EventLevel.Informational)]
    public void Desktop(int session, int pid) => WriteEvent(1,session,pid);
    [Event(2,Level=EventLevel.Informational)]
    public void Sample(int consoleSession, int desktopCount, int unknownCount) =>
        WriteEvent(2,consoleSession,desktopCount,unknownCount);
    [Event(3,Level=EventLevel.Informational)]
    public void Session(int session,int transition) => WriteEvent(3,session,transition);
    [Event(4,Level=EventLevel.Warning)]
    public void Unavailable(int error) => WriteEvent(4,error);
}
