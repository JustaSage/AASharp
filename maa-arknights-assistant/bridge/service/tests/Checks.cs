// SPDX-License-Identifier: CC0-1.0 OR AGPL-3.0-only
global using System.Diagnostics;
using System.Diagnostics.Tracing;
using AASharp.Health;

namespace AASharp;

internal static partial class Cli
{
    sealed class Listener : EventListener
    {
        public List<int> Seen = new();
        protected override void OnEventSourceCreated(EventSource source)
        {
            if (source.Name == "AASharp-Health") EnableEvents(source, EventLevel.Informational);
        }

        protected override void OnEventWritten(EventWrittenEventArgs e)
        {
            if (e.Payload == null || e.Payload.Any(v=>v is not int)) throw new Exception("Unexpected ETW data");
            Seen.Add(e.EventId);
        }
    }

    static void Main()
    {
        using var process=Process.GetCurrentProcess();
        var id=process.Id;
        var session=process.SessionId;
        if (session==0) throw new Exception("Run tests in a normal user session");
        if (DesktopObservation.Present(session,id)!=false) throw new Exception("Unexpected fixture marker");
        using (var marker=DesktopHealthMarker())
        {
            if (marker == null || DesktopObservation.Present(session,id)!=true
                || DesktopObservation.Present(session+1,id)!=false) throw new Exception("Cross-session marker error");
        }
        if (DesktopObservation.Present(session,id)!=false) throw new Exception("Marker leaked after shutdown");
        using var observer = new Listener();
        HealthEvents.Log.Desktop(session,id);
        HealthEvents.Log.Sample(session,1,0);
        HealthEvents.Log.Session(session,3);
        HealthEvents.Log.Unavailable(-1);
        if (!observer.Seen.SequenceEqual(new[] {1,2,3,4})) throw new Exception("Invalid ETW events");
        Console.WriteLine("Private marker lifetime, session separation and numeric-only health events passed");
    }
}
