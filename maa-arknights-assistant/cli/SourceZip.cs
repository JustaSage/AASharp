// SPDX-License-Identifier: CC0-1.0
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;

namespace AASharp;

/// <summary>Build a stable ZIP from a small, known set of UTF-8 text files.
/// No filesystem lookup, archive extraction or execution.</summary>
public static class SourceZip
{
    static readonly UTF8Encoding Utf8=new(false,true);

    public static byte[] Create(IReadOnlyDictionary<string,byte[]> files)
    {
        var paths=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using var output=new MemoryStream();
        using (var archive=new ZipArchive(output,ZipArchiveMode.Create,true))
        {
            foreach (var (name,source) in files.OrderBy(pair=>pair.Key,StringComparer.Ordinal))
            {
                if (name.Split('/').Any(p=>p is "" or "." or ".." || p.EndsWith(' ') || p.EndsWith('.')) ||
                    name.Any(c=>char.IsControl(c) || "\\:*?\"<>|".Contains(c)) || !paths.Add(name))
                    throw new ArgumentException("Use unique relative file names separated by '/'.",nameof(files));
                // No compression engine version, checkout line endings or local
                // timestamps influence these bytes. Names are already relative.
                var content=Utf8.GetBytes(Utf8.GetString(source).Replace("\r\n","\n",StringComparison.Ordinal));
                var entry=archive.CreateEntry(name,CompressionLevel.NoCompression);
                entry.LastWriteTime=new DateTimeOffset(1980,1,1,0,0,0,TimeSpan.Zero);
                entry.ExternalAttributes=0x20;
                using var file=entry.Open();
                file.Write(content);
            }
        }
        return output.ToArray();
    }

    /// <summary>Compare from the current position through EOF, reading at most
    /// the expected length plus one byte. Does not parse or close the input.</summary>
    public static bool Matches(Stream candidate,ReadOnlySpan<byte> expected)
    {
        Span<byte> buffer=stackalloc byte[4096];
        while (!expected.IsEmpty)
        {
            int length=candidate.Read(buffer[..Math.Min(buffer.Length,expected.Length)]);
            if (length==0 || !buffer[..length].SequenceEqual(expected[..length])) return false;
            expected=expected[length..];
        }
        return candidate.ReadByte()==-1;
    }
}
