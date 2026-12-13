// SPDX-License-Identifier: CC0-1.0
using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

namespace AASharp;

/// <summary>Resume an immutable HTTPS artifact with a known length and SHA-256.
/// Callers own the writable scratch stream, the HTTP client and its redirect policy.
/// Only a successful return makes the contents usable. The stream is then rewound.</summary>
public static class VerifiedTransfer
{
    public enum Phase { Connecting, Downloading, Verifying, Verified }
    public readonly record struct Update(Phase Stage,long Bytes,long Length,long Reused);

    /// <summary>Limit inactivity rather than total transfer time. Connecting and
    /// successfully writing data renew the deadline. Local verification has no
    /// network deadline. Caller cancellation stays distinct from a stall.</summary>
    public static async Task FetchAsync(HttpClient client,Uri source,Stream scratch,long length,string sha256,
        TimeSpan idleTimeout,Action<Update>? report=null,TimeProvider? clock=null,
        CancellationToken cancellationToken=default)
    {
        if (idleTimeout<TimeSpan.FromMilliseconds(1)) throw new ArgumentOutOfRangeException(nameof(idleTimeout));
        using var idle=new CancellationTokenSource(idleTimeout,clock ?? TimeProvider.System);
        using var stop=CancellationTokenSource.CreateLinkedTokenSource(cancellationToken,idle.Token);
        try
        {
            await FetchAsync(client,source,scratch,length,sha256,update=>{
                idle.CancelAfter(update.Stage is Phase.Connecting or Phase.Downloading
                    ? idleTimeout : Timeout.InfiniteTimeSpan);
                report?.Invoke(update);
            },stop.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException e) when (idle.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException("The download stopped making progress.",e);
        }
    }

    /// <summary>Use an exclusively owned scratch stream. Cancellation or an interrupted
    /// body leaves the prefix available for another call. No request URI is persisted.</summary>
    public static async Task FetchAsync(HttpClient client,Uri source,Stream scratch,long length,string sha256,
        Action<Update>? report=null,CancellationToken cancellationToken=default)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(scratch);
        if (source is not { IsAbsoluteUri:true } || source.Scheme!=Uri.UriSchemeHttps)
            throw new ArgumentException("An HTTPS source is required.",nameof(source));
        if (!scratch.CanRead || !scratch.CanSeek || !scratch.CanWrite)
            throw new ArgumentException("A readable, writable, seekable stream is required.",nameof(scratch));
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(length);
        if (sha256 is not {Length:64}) throw new ArgumentException("Expected a SHA-256 digest.",nameof(sha256));
        byte[] expected=Convert.FromHexString(sha256);
        long reused=scratch.Length;
        if (reused>length) throw new InvalidDataException("The saved file is too large.");
        bool fullRequest=false;
        int requests=0;
        byte[] buffer=new byte[128*1024];
        void Notify(Phase stage,long bytes)=>report?.Invoke(new(stage,bytes,length,reused));

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (scratch.Length==length)
            {
                Notify(Phase.Verifying,length);
                await scratch.FlushAsync(cancellationToken).ConfigureAwait(false);
                scratch.Position=0;
                byte[] actual=await SHA256.HashDataAsync(scratch,cancellationToken).ConfigureAwait(false);
                scratch.Position=0;
                cancellationToken.ThrowIfCancellationRequested();
                if (actual.AsSpan().SequenceEqual(expected))
                {
                    Notify(Phase.Verified,length);
                    return;
                }
                // A stale or damaged prefix can only cause one clean restart.
                // Never preserve a known-bad complete file for a later attempt.
                scratch.SetLength(0);
                if (reused==0) throw new InvalidDataException("SHA-256 mismatch.");
                reused=0;
            }

            long start=fullRequest ? 0 : scratch.Length;
            if (++requests>128) throw new IOException("Too many partial responses.");
            Notify(Phase.Connecting,scratch.Length);
            cancellationToken.ThrowIfCancellationRequested();
            using var request=new HttpRequestMessage(HttpMethod.Get,source);
            request.Headers.AcceptEncoding.Add(new StringWithQualityHeaderValue("identity"));
            if (start>0) request.Headers.Range=new RangeHeaderValue(start,length-1);
            using var reply=await client.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,cancellationToken)
                .ConfigureAwait(false);
            if (reply.RequestMessage?.RequestUri is not {IsAbsoluteUri:true} final || final.Scheme!=Uri.UriSchemeHttps)
                throw new InvalidDataException("The final source must use HTTPS.");
            if (reply.StatusCode==HttpStatusCode.RequestedRangeNotSatisfiable && start>0 && !fullRequest)
            {
                fullRequest=true;
                continue;
            }
            reply.EnsureSuccessStatusCode();
            var headers=reply.Content.Headers;
            if (headers.NonValidated.TryGetValues("Content-Range",out var ranges) && ranges.Count!=1 ||
                headers.NonValidated.TryGetValues("Content-Length",out var sizes) &&
                    (sizes.Count!=1 || headers.ContentLength==null))
                throw new InvalidDataException("Invalid or repeated transfer header.");
            if (headers.ContentEncoding.Count!=0)
                foreach (string encoding in headers.ContentEncoding)
                    if (!encoding.Equals("identity",StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException("Unexpected content encoding.");
            long end;
            if (reply.StatusCode==HttpStatusCode.PartialContent && start>0 &&
                headers.ContentRange is { From:long from,To:long to,Length:long total } range &&
                range.Unit.Equals("bytes",StringComparison.OrdinalIgnoreCase) && from==start && total==length &&
                to>=from && to<length)
            {
                end=to+1;
            }
            else if (reply.StatusCode==HttpStatusCode.OK && !headers.Contains("Content-Range"))
            {
                // Servers may ignore Range. A full response starts at byte zero.
                start=0;
                end=length;
            }
            else throw new InvalidDataException("Unexpected response range.");
            if (headers.ContentLength is long available && available!=end-start)
                throw new InvalidDataException("Unexpected response length.");

            using var body=await reply.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            long offset=start;
            long saved=scratch.Length;
            scratch.Position=start;
            // When Range is ignored and the full response also breaks off,
            // keep the longer prefix if all overlapping bytes still matched.
            byte[]? compare=start==0 && saved>0 ? new byte[buffer.Length] : null;
            while (true)
            {
                int read=await body.ReadAsync(buffer.AsMemory(),cancellationToken).ConfigureAwait(false);
                if (read==0) break;
                if (read>end-offset)
                {
                    if (offset>start) scratch.SetLength(start);
                    throw new InvalidDataException("The response exceeded its declared range.");
                }
                if (offset==0) reused=0;
                int skip=0;
                if (compare!=null && offset<saved)
                {
                    int overlap=(int)Math.Min(read,saved-offset);
                    await scratch.ReadExactlyAsync(compare.AsMemory(0,overlap),cancellationToken).ConfigureAwait(false);
                    if (buffer.AsSpan(0,overlap).SequenceEqual(compare.AsSpan(0,overlap))) skip=overlap;
                    else
                    {
                        compare=null;
                        scratch.Position=offset;
                        scratch.SetLength(offset);
                    }
                }
                if (skip<read)
                    await scratch.WriteAsync(buffer.AsMemory(skip,read-skip),cancellationToken).ConfigureAwait(false);
                offset+=read;
                Notify(Phase.Downloading,offset);
            }
            if (offset!=end) throw new EndOfStreamException("The download was interrupted.");
        }
    }
}
