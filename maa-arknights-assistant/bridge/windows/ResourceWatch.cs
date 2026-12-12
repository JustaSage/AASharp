// SPDX-License-Identifier: CC0-1.0 OR AGPL-3.0-only
using System;
using System.Text.Json.Nodes;

namespace AASharp;

internal readonly record struct ResourceView(DateTimeOffset Version,string Source,bool Auto,bool Checking,bool Pending,
    bool VerifiedSource=false)
{
    // The free MirrorChyan check supplies a version, not a download URL.
    internal string DownloadSource => VerifiedSource ? Source : "GitHub";

    internal bool UseStartupFallback(bool checkOnStartup,bool noStoredCdk,bool firstBoot) =>
        Source=="MirrorChyan" && Auto && !Checking && !Pending && !VerifiedSource &&
        checkOnStartup && noStoredCdk && !firstBoot;
}

// All transitions run on the MAA dispatcher. A completed download is not an
// acknowledgement: ManualUpdateResource queues the actual reload asynchronously.
internal sealed class ResourceWatch
{
    ResourceView? last;
    DateTimeOffset readyAt;
    DateTimeOffset? before,finishedAt;
    int failures;
    bool applied,unverified;
    internal bool Running { get; private set; }
    internal bool Applying => State is "updating" or "loading";
    internal string? DownloadSource { get; private set; }
    internal string State { get; private set; }="watching";
    internal DateTimeOffset RetryAt { get; private set; }

    internal bool Observe(ResourceView view,DateTimeOffset now,bool idle,bool retry=false)
    {
        var previous=last;
        last=view;
        if (previous is { } old && view.Version>old.Version)
        {
            failures=0;
            RetryAt=default;
            applied=old.Version!=DateTimeOffset.MinValue;
            unverified=false;
            if (before==null) DownloadSource=null;
        }
        if (Running)
        {
            if (!view.Pending) State="loading";
            return false;
        }
        if (before is { } original)
        {
            if (view.Version<=original && !view.Pending && now-finishedAt<TimeSpan.FromMinutes(2))
            {
                State="loading";
                return false;
            }
            if (view.Version>original)
            {
                applied=true;
            }
            else if (view.Pending)
            {
                // Back off after an outage instead of retrying on every WPF refresh.
                RetryAt=now.AddMinutes(Math.Min(60,1<<Math.Min(failures++,6)));
            }
            else unverified=true;
            before=finishedAt=null;
        }
        if (!view.Pending || !view.Auto)
        {
            failures=0;
            RetryAt=readyAt=default;
            State=!view.Auto ? "disabled" : unverified ? "unverified" : applied ? "applied" : "watching";
            return false;
        }
        if (previous?.Pending!=true || previous?.Auto!=true || view.Checking || previous?.Checking==true ||
            previous?.Source!=view.Source || previous?.VerifiedSource!=view.VerifiedSource)
        {
            readyAt=now.AddSeconds(3);
            if (previous?.Source!=view.Source || previous?.VerifiedSource!=view.VerifiedSource)
            {
                RetryAt=default;
                failures=0;
                DownloadSource=null;
            }
        }
        if (view.Checking && view.VerifiedSource)
        {
            // MAA is already handling a credentialed update. Don't compete with it.
            State="updating";
            DownloadSource=null;
            return false;
        }
        if (retry) RetryAt=default;
        State=now<RetryAt ? "retry" : "pending";
        if (!idle || view.Checking || now<readyAt || now<RetryAt || view.Version==DateTimeOffset.MinValue)
            return false;
        Running=true;
        before=view.Version;
        DownloadSource=view.DownloadSource;
        State="updating";
        return true;
    }

    internal void Finished(DateTimeOffset now)
    {
        Running=false;
        finishedAt=now;
    }

    internal JsonObject? Report() => last is not { } view ? null : new JsonObject {
        ["state"]=State,["enabled"]=view.Auto,["source"]=view.Source,
        ["download_source"]=State is "disabled" or "watching" or "pending" ? null : DownloadSource,
        ["version_utc"]=view.Version==DateTimeOffset.MinValue ? null : view.Version.UtcDateTime.ToString("O"),
        ["retry_at"]=State=="retry" ? RetryAt.ToString("O") : null
    };
}
