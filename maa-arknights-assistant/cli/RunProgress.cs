// SPDX-License-Identifier: CC0-1.0
using System;
using System.Collections.Generic;

namespace AASharp;

/// <summary>Read-only reconciliation for ordered batches with one or more operations per item.</summary>
/// <remarks>Indices are one-based. Supply only acknowledged receipts. An unmatched submission,
/// a partially completed item or an invalid journal can never offer a clean restart position.</remarks>
public static class RunProgress
{
    public readonly record struct Receipt(int Index, string Operation, string Id, bool Confirmed);
    public enum ItemState { Completed, InProgress, Check, NotStarted }
    public enum Activity { Idle, Unavailable, Busy, BetweenSteps, Running, Stopping, Unverified }
    public enum Gap { SubmissionUnknown, ResultUnknown, BetweenOperations, NotFinalized }
    public readonly record struct StepReview(string? Operation,int Confirmed,Gap Reason);

    /// <summary>Separate an active batch from the last saved report and unrelated work.
    /// Pass a live receipt only while its operation is actually running on the same target.</summary>
    public static Activity Observe(bool? idle,bool active,bool stopping,string? expected,string? running)
    {
        if (!active) return idle switch { true=>Activity.Idle, false=>Activity.Busy, null=>Activity.Unavailable };
        if (stopping) return Activity.Stopping;
        if (idle==true) return Activity.BetweenSteps;
        if (idle==false && !string.IsNullOrWhiteSpace(expected) && expected==running) return Activity.Running;
        return Activity.Unverified;
    }

    public readonly record struct Report(int Total, int Completed, int Active, int Check, bool Running)
    {
        /// <summary>Evidence for the item at Check, never permission to repeat it.</summary>
        public StepReview? ReviewStep { get; init; }
        /// <summary>True when an item has an outstanding submission, received
        /// at least one step receipt or awaits its final completion record.
        /// Active alone may also mean preparation before the first step.</summary>
        public bool HasOpenStep { get; init; }
        public int FirstUnstarted => Math.Max(Completed, Math.Max(Active, Check)) + 1;
        public bool AtBoundary => !Running && Check == 0 && Completed > 0 && Completed < Total;

        public ItemState State(int index)
        {
            if (index < 1 || index > Total) throw new ArgumentOutOfRangeException(nameof(index));
            return index <= Completed ? ItemState.Completed : index == Active ? ItemState.InProgress :
                index == Check ? ItemState.Check : ItemState.NotStarted;
        }
    }

    /// <summary>Returns null for malformed or contradictory evidence. An empty tail does not
    /// establish whether any later cleanup, such as restoring a configuration, succeeded.</summary>
    public static Report? Assess(IReadOnlyList<string[]> plan, IReadOnlyList<int> done,
        IReadOnlyList<Receipt> receipts, int current, string? lastId,
        bool pending, bool running, bool finished)
    {
        int total = plan.Count, count = done.Count;
        if (total == 0 || count > total || current < count || current > total || current > count + 1 ||
            finished && (running || count != total) || pending && current <= count) return null;
        int at = 0, partialCount = 0;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 1; i <= total; i++)
        {
            var operations = plan[i - 1];
            if (operations is not { Length: > 0 } || Array.Exists(operations, string.IsNullOrWhiteSpace)) return null;
            if (i <= count && done[i - 1] != i) return null;
            foreach (string operation in operations)
            {
                if (i > count && (i != current || at == receipts.Count)) break;
                if (at == receipts.Count) return null;
                var entry = receipts[at++];
                if (entry.Index != i || entry.Operation != operation || !entry.Confirmed ||
                    string.IsNullOrWhiteSpace(entry.Id) || !seen.Add(entry.Id)) return null;
                if (i > count) partialCount++;
            }
        }
        if (at != receipts.Count) return null;
        bool outstanding = !string.IsNullOrEmpty(lastId) && (at == 0 || receipts[at - 1].Id != lastId);
        if (at > 0 && string.IsNullOrEmpty(lastId) || outstanding && (seen.Contains(lastId!) || pending)) return null;
        bool partial = pending || outstanding || partialCount > 0;
        if (partial && current <= count) return null;
        StepReview? step=null;
        if (partial)
        {
            var expected=plan[current-1];
            // A pending operation after the final one contradicts the plan.
            if (partialCount==expected.Length && (pending || outstanding)) return null;
            if (!running)
                step=partialCount==expected.Length ? new(null,partialCount,Gap.NotFinalized) :
                    new(expected[partialCount],partialCount,
                        pending ? Gap.SubmissionUnknown : outstanding ? Gap.ResultUnknown : Gap.BetweenOperations);
        }
        // Once the host accepts a submission it may consume resources even if
        // the caller never receives its ID. A clean boundary is stricter than idle.
        return new Report(total, count, running && current > count ? current : 0,
            !running && partial ? current : 0, running) { ReviewStep=step, HasOpenStep=partial };
    }
}
