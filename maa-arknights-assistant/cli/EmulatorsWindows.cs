// SPDX-License-Identifier: CC0-1.0
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;
using Microsoft.Win32;

namespace AASharp;

internal static partial class Cli
{
    // Auto-detection must never execute an arbitrary PATH hit, registry command or
    // binary found under a junction. Verify the signed file, not just the certificate.
    static class EmulatorWindows
    {
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct FileInfoNative
        {
            public uint Size;
            [MarshalAs(UnmanagedType.LPWStr)] public string Path;
            public IntPtr Handle, Subject;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct TrustData
        {
            public uint Size;
            public IntPtr Policy, Sip;
            public uint Ui, Revocation, Choice;
            public IntPtr File;
            public uint Action;
            public IntPtr State, Url;
            public uint Flags, Context;
            public IntPtr Signature;
        }

        [DllImport("wintrust.dll", ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        static extern int WinVerifyTrust(IntPtr window, ref Guid action, ref TrustData data);

        internal static bool LocalFile(string path)
        {
            if (!Path.IsPathFullyQualified(path) || !Regex.IsMatch(path, @"\A[A-Za-z]:[\\/][^:]*\z") ||
                !StringComparer.OrdinalIgnoreCase.Equals(path, Path.GetFullPath(path)) ||
                new DriveInfo(path[..3]).DriveType != DriveType.Fixed || !File.Exists(path)) return false;
            var file = new FileInfo(path);
            if (file.Attributes.HasFlag(FileAttributes.ReparsePoint)) return false;
            for (var dir = file.Directory; dir != null; dir = dir.Parent)
                if (dir.Attributes.HasFlag(FileAttributes.ReparsePoint)) return false;
            return true;
        }

        internal static bool Trusted(string path, bool adb)
        {
            if (!LocalFile(path)) return false;
            var file = new FileInfoNative { Size = (uint)Marshal.SizeOf<FileInfoNative>(), Path = path };
            var data = new TrustData { Size = (uint)Marshal.SizeOf<TrustData>(), Ui = 2, Choice = 1,
                File = Marshal.AllocHGlobal((int)file.Size), Flags = 0x1000 }; // cache-only, no dialogs
            var policy = new Guid("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");
            Marshal.StructureToPtr(file, data.File, false);
            try
            {
                if (WinVerifyTrust(new IntPtr(-1), ref policy, ref data) != 0) return false;
#pragma warning disable SYSLIB0057
                using var signed = X509Certificate.CreateFromSignedFile(path);
                using var signer = new X509Certificate2(signed);
#pragma warning restore SYSLIB0057
                var publisher = signer.GetNameInfo(X509NameType.SimpleName, false).TrimEnd('.');
                return publisher.Equals("NetEase (Hangzhou) Network Co., Ltd", StringComparison.OrdinalIgnoreCase)
                    || (adb && publisher is "Google LLC" or "Google Inc");
            }
            finally
            {
                Marshal.DestroyStructure<FileInfoNative>(data.File);
                Marshal.FreeHGlobal(data.File);
            }
        }

        static IEnumerable<string> Roots()
        {
            foreach (var name in new[] { "MuMuNxMain", "MuMuNxLauncher", "MuMuPlayer", "MuMuNxService" })
                foreach (var proc in Process.GetProcessesByName(name))
                {
                    using var process = proc;
                    string? path;
                    try { path = proc.MainModule?.FileName; }
                    catch (Exception e) when (e is Win32Exception or InvalidOperationException) { continue; }
                    if (!string.IsNullOrEmpty(path)) yield return Path.GetDirectoryName(path)!;
                }
            foreach (var hive in new[] { Registry.LocalMachine, Registry.CurrentUser })
                foreach (var prefix in new[] { @"SOFTWARE\", @"SOFTWARE\WOW6432Node\" })
                {
                    using var uninstall = hive.OpenSubKey(prefix + @"Microsoft\Windows\CurrentVersion\Uninstall");
                    if (uninstall == null) continue;
                    foreach (var child in uninstall.GetSubKeyNames())
                    {
                        using var key = uninstall.OpenSubKey(child);
                        if (key?.GetValue("DisplayName") is not string title ||
                            !title.Contains("MuMu", StringComparison.OrdinalIgnoreCase)) continue;
                        if (key.GetValue("InstallLocation") is string dir) yield return dir.Trim('"');
                        if (key.GetValue("DisplayIcon") is string icon)
                        {
                            var location = Path.GetDirectoryName(Regex.Replace(icon, @",\s*-?\d+\s*$", "").Trim('"'));
                            if (location != null) yield return location;
                        }
                    }
                }
            foreach (var special in new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86,
                                            Environment.SpecialFolder.LocalApplicationData })
                foreach (var name in new[] { "MuMu", "MuMuPlayer-12.0", "MuMuPlayerGlobal-12.0" })
                    yield return Path.Combine(Environment.GetFolderPath(special), "Netease", name);
        }

        internal static string? AdjacentManager(string folder)
        {
            foreach (var file in new[] { "MuMuManager.exe", "mumu-cli.exe" })
            {
                var path = Path.Combine(folder, file);
                if (File.Exists(path)) return path;
            }
            return null;
        }

        internal static string[] Managers() => Roots()
            .Where(root => !string.IsNullOrEmpty(root) && Path.IsPathFullyQualified(root)
                && Regex.IsMatch(root, @"\A[A-Za-z]:[\\/][^:]*\z") && new DriveInfo(root[..3]).DriveType == DriveType.Fixed)
            .SelectMany(root => new[] { root, Path.Combine(root, "nx_main"), Path.Combine(root, "shell") })
            .Select(AdjacentManager).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.OrdinalIgnoreCase).ToArray();

        internal static string Decode(byte[] data)
        {
            try { return new UTF8Encoding(false, true).GetString(data).TrimStart('\uFEFF'); }
            catch (DecoderFallbackException)
            {
                Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
                return Encoding.GetEncoding("GB18030", EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback)
                    .GetString(data);
            }
        }

        // Use argv throughout. No shell, script, driver, service or arbitrary adb cmd interface.
        internal static string Execute(string program, string[] args, int seconds = 12)
        {
            var psi = new ProcessStartInfo(program) { WorkingDirectory = Path.GetDirectoryName(program)!,
                CreateNoWindow = true, UseShellExecute = false, RedirectStandardInput = true,
                RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var arg in args) psi.ArgumentList.Add(arg);
            using var child = Process.Start(psi) ?? throw new EmulatorError("PROCESS_FAILED", "无法启动实例管理命令");
            child.StandardInput.Close();
            using var buffer = new MemoryStream();
            using var timer = new CancellationTokenSource(TimeSpan.FromSeconds(seconds));
            var token = timer.Token;
            async Task Drain(Stream stream, bool save)
            {
                byte[] block = new byte[8192];
                int size = 0, n;
                while ((n = await stream.ReadAsync(block, token)) != 0)
                {
                    if ((size += n) > 1024 * 1024) { timer.Cancel(); throw new InvalidDataException(); }
                    if (save) buffer.Write(block, 0, n);
                }
            }
            try
            {
                Task.WhenAll(Drain(child.StandardOutput.BaseStream, true), Drain(child.StandardError.BaseStream, false),
                    child.WaitForExitAsync(token)).WaitAsync(token).GetAwaiter().GetResult();
            }
            catch (OperationCanceledException)
            {
                // Only stop our own CLI query, never terminate the emulator or its process tree.
                if (!child.HasExited) try { child.Kill(); } catch (InvalidOperationException) { }
                throw new EmulatorError("COMMAND_TIMEOUT", "实例管理命令未返回，请先核实原操作状态");
            }
            // MuMuManager 6.8.21 returns -1 for successful help text. Never
            // generalize that exception to a control operation or a JSON query.
            if (child.ExitCode != 0 && !(child.ExitCode == -1 && args is ["control","--help"]))
                throw new EmulatorError("COMMAND_FAILED", "实例管理命令失败，未尝试其他模拟器");
            return Decode(buffer.ToArray()).Trim();
        }
    }
}
