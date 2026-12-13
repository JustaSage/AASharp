// SPDX-License-Identifier: CC0-1.0
using System;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace AASharp;

/// <summary>Serial JSON-RPC checks on caller-owned UTF-8 streams. One object
/// reply per request. An optional notification name can be discarded. No
/// batches or concurrent calls.
/// Dispose the streams after a failed exchange. Never replay a request here.</summary>
internal sealed class JsonLineRpc
{
    readonly Stream input, output;
    readonly byte[] buffer = new byte[8192];
    readonly int limit;
    readonly string? ignoreNotification;
    int offset, end, state;
    long sequence;
    static readonly UTF8Encoding Strict = new(false,true);

    public JsonLineRpc(Stream input,Stream output,int maxLineBytes=1024*1024,string? ignoreNotification=null)
    {
        if (maxLineBytes<=0) throw new ArgumentOutOfRangeException(nameof(maxLineBytes));
        this.input=input;
        this.output=output;
        this.ignoreNotification=ignoreNotification;
        limit=maxLineBytes;
    }

    public async Task<JsonObject> CallAsync(string method,JsonObject parameters,CancellationToken stop)
    {
        Enter();
        long id=checked(++sequence);
        await SendAsync(method,parameters,id,stop).ConfigureAwait(false);
        var reply=await ReadAsync(stop).ConfigureAwait(false);
        if (reply==null) throw new EndOfStreamException("Expected JSON-RPC response.");
        if (reply["id"] is not JsonValue key || !key.TryGetValue<long>(out var keyId) || keyId!=id ||
            reply.ContainsKey("error") || reply.ContainsKey("method") || reply["result"] is not JsonObject result)
            throw new InvalidDataException("Unexpected JSON-RPC reply.");
        Volatile.Write(ref state,0);
        return result;
    }

    public async Task NotifyAsync(string method,JsonObject parameters,CancellationToken stop)
    {
        Enter();
        await SendAsync(method,parameters,null,stop).ConfigureAwait(false);
        Volatile.Write(ref state,0);
    }

    // Call once after closing the request stream, for a peer that exits on EOF.
    public async Task ExpectEofAsync(CancellationToken stop)
    {
        Enter();
        if (await ReadAsync(stop).ConfigureAwait(false)!=null)
            throw new InvalidDataException("Unexpected output after the last response.");
    }

    void Enter()
    {
        // A failed or cancelled exchange can leave a partial record on the wire.
        if (Interlocked.CompareExchange(ref state,1,0)!=0)
            throw new InvalidOperationException("JSON-RPC channel is busy or finished.");
    }

    async Task SendAsync(string method,JsonObject parameters,long? id,CancellationToken stop)
    {
        stop.ThrowIfCancellationRequested();
        var message=new JsonObject { ["jsonrpc"]="2.0", ["method"]=method, ["params"]=parameters.DeepClone() };
        if (id.HasValue) message["id"]=id.Value;
        byte[] bytes=JsonSerializer.SerializeToUtf8Bytes(message);
        if (bytes.Length>limit) throw new InvalidDataException("Request exceeds the byte limit.");
        await output.WriteAsync(bytes,stop).ConfigureAwait(false);
        await output.WriteAsync("\n"u8.ToArray(),stop).ConfigureAwait(false);
        await output.FlushAsync(stop).ConfigureAwait(false);
    }

    async Task<JsonObject?> ReadAsync(CancellationToken stop)
    {
        for (int n=0; n<=32; n++)
        {
            var message=await ReadLineAsync(stop).ConfigureAwait(false);
            if (message==null) return null;
            if (message["jsonrpc"] is not JsonValue protocol || !protocol.TryGetValue<string>(out var v) || v!="2.0")
                throw new InvalidDataException("Invalid JSON-RPC version.");
            if (string.IsNullOrEmpty(ignoreNotification) || message["method"] is not JsonValue name ||
                !name.TryGetValue<string>(out var method) || method!=ignoreNotification ||
                message.ContainsKey("id") || message.ContainsKey("result") || message.ContainsKey("error") ||
                message["params"] is not JsonObject) return message;
        }
        throw new InvalidDataException("Too many notifications before a reply.");
    }

    async Task<JsonObject?> ReadLineAsync(CancellationToken stop)
    {
        using var line=new MemoryStream();
        while (true)
        {
            stop.ThrowIfCancellationRequested();
            if (offset==end)
            {
                end=await input.ReadAsync(buffer,stop).ConfigureAwait(false);
                if (end==0 && line.Length==0) return null;
                if (end==0) throw new EndOfStreamException("Missing JSON-RPC response terminator.");
                offset=0;
            }
            int lf=Array.IndexOf(buffer,(byte)'\n',offset,end-offset);
            int count=(lf<0 ? end : lf)-offset;
            if (line.Length+count>limit) throw new InvalidDataException("Reply exceeds the byte limit.");
            line.Write(buffer,offset,count);
            offset+=count;
            if (lf<0) continue;
            offset++;
            var bytes=line.GetBuffer().AsSpan(0,(int)line.Length);
            try
            {
                _=Strict.GetCharCount(bytes);
                if (JsonNode.Parse(bytes,documentOptions:new() { AllowDuplicateProperties=false }) is JsonObject reply)
                    return reply;
            }
            catch (Exception e) when (e is JsonException or DecoderFallbackException) { }
            throw new InvalidDataException("Invalid JSON-RPC response.");
        }
    }
}
