// SPDX-License-Identifier: CC0-1.0
namespace AASharp;

internal static partial class Cli
{
#if AASHARP_FIXTURE
    static string? ReceiptImage=>AppPath();
    static string? AppPath() => Environment.GetEnvironmentVariable("MAA_GUI_EXE") is {Length:>0} exe
        ? Path.GetFullPath(exe) : File.Exists(PrivateMaaExe) ? PrivateAppPath(Path.GetDirectoryName(PrivateMaaExe)!) :
            Path.Combine(Dir,"gui","MAA.exe");
#else
    // The per-user AA# directory is the only source of this binding, including
    // in the injected host. Never accept an inherited GUI path or HKCU override.
    static string? ReceiptImage=>PrivateMaaExe;
    static string? AppPath() => PrivateAppPath(Path.GetDirectoryName(PrivateMaaExe)!);
#endif
}
