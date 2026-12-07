// SPDX-License-Identifier: CC0-1.0
using Microsoft.Win32.SafeHandles;
using System.Runtime.InteropServices;

namespace AASharp;

internal static partial class Cli
{
    // A read-only availability hint for the optional LocalService observer. The object
    // disappears when the desktop exits. No request, path, token or account is shared.
    static IDisposable? DesktopHealthMarker()
    {
        using var process = Process.GetCurrentProcess();
        string name = $@"Global\AASharp.Desktop.v1.{process.SessionId}.{process.Id}";
        if (!MarkerApi.ConvertStringSecurityDescriptorToSecurityDescriptorW(
                "D:P(A;;GA;;;OW)(A;;0x00100000;;;LS)", 1, out var descriptor, out _)) return null;
        try
        {
            var security = new MarkerApi.Security {
                Size=Marshal.SizeOf<MarkerApi.Security>(), Descriptor=descriptor, Inherit=0
            };
            var marker = MarkerApi.CreateEventW(ref security, true, true, name);
            if (!marker.IsInvalid && Marshal.GetLastPInvokeError()!=183) return marker;
            marker.Dispose();
            return null;
        }
        finally { MarkerApi.LocalFree(descriptor); }
    }

    static class MarkerApi
    {
        [StructLayout(LayoutKind.Sequential)]
        internal struct Security { public int Size; public nint Descriptor; public int Inherit; }

        [DllImport("advapi32.dll", ExactSpelling=true, CharSet=CharSet.Unicode)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static extern bool ConvertStringSecurityDescriptorToSecurityDescriptorW(
            string value, uint revision, out nint descriptor, out uint size);
        [DllImport("kernel32.dll", ExactSpelling=true, CharSet=CharSet.Unicode, SetLastError=true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static extern SafeWaitHandle CreateEventW(ref Security security, bool manual, bool initial, string name);
        [DllImport("kernel32.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static extern nint LocalFree(nint descriptor);
    }
}
