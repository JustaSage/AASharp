// SPDX-License-Identifier: CC0-1.0
using System;
using System.Collections.Generic;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;

namespace AASharp;

/// <summary>Optional MCP progress for one request. Only report public status
/// text. Dispose asynchronously before replying. The progress number counts
/// distinct updates sent, not a percentage or an estimate of time remaining.</summary>
public sealed class McpProgress : IAsyncDisposable
{
    const int Capacity=8;
    readonly Channel<string> messages=Channel.CreateBounded<string>(new BoundedChannelOptions(Capacity) {
        SingleReader=true, FullMode=BoundedChannelFullMode.DropOldest, AllowSynchronousContinuations=false
    });
    readonly HashSet<string> stages=new(StringComparer.Ordinal);
    readonly TimeProvider clock;
    readonly CancellationToken cancellation;
    readonly Task output;
    long since;
    string? last;
    bool complete;

    public static bool IsToken(JsonNode? token)=>token is JsonValue value &&
        (value.TryGetValue<string>(out _) || value.TryGetValue<long>(out _) || value.TryGetValue<int>(out _));

    /// <summary>Send runs on a background reader. A slow writer can skip
    /// intermediate samples without blocking the producer or growing a queue.</summary>
    public McpProgress(JsonNode token,Action<JsonObject> send,TimeProvider? clock=null,
        CancellationToken cancellationToken=default)
    {
        ArgumentNullException.ThrowIfNull(send);
        if (!IsToken(token)) throw new ArgumentException("Expected a string or integer progress token.",nameof(token));
        this.clock=clock ?? TimeProvider.System;
        cancellation=cancellationToken;
        since=this.clock.GetTimestamp();
        var copy=token.DeepClone();
        output=Task.Run(async ()=>{
            long sequence=0;
            try
            {
                await foreach (string text in messages.Reader.ReadAllAsync(cancellation).ConfigureAwait(false))
                {
                    if (cancellation.IsCancellationRequested) break;
                    send(new JsonObject {
                        ["jsonrpc"]="2.0",["method"]="notifications/progress",
                        ["params"]=new JsonObject {
                            ["progressToken"]=copy.DeepClone(),["progress"]=++sequence,["message"]=text
                        }
                    });
                }
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
            finally { messages.Writer.TryComplete(); }
        });
    }

    /// <summary>Accept at most one changed message per stage per one-second
    /// window, across at most eight stages. An accepted sample may be coalesced.</summary>
    public bool Report(string stage,string message)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(stage);
        ArgumentException.ThrowIfNullOrWhiteSpace(message);
        lock (stages)
        {
            if (complete || cancellation.IsCancellationRequested || message==last) return false;
            long now=clock.GetTimestamp();
            if (clock.GetElapsedTime(since,now)>=TimeSpan.FromSeconds(1))
            {
                stages.Clear();
                since=now;
            }
            if (stages.Count>=Capacity || !stages.Add(stage)) return false;
            last=message;
            return messages.Writer.TryWrite(message);
        }
    }

    public ValueTask DisposeAsync()
    {
        lock (stages)
        {
            complete=true;
            messages.Writer.TryComplete();
        }
        return new ValueTask(output);
    }
}
