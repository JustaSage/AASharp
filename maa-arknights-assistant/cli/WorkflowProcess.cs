// SPDX-License-Identifier: CC0-1.0
using System.ComponentModel;
using System.Runtime.InteropServices;

namespace AASharp;

internal static partial class Cli
{
    // Process.Start with redirected streams can still duplicate the caller's
    // inheritable pipe handles into the worker. That keeps an agent's read-to-EOF
    // open for an entire battle. Create a detached process with no inherited
    // handles instead. Never pass arbitrary request data on the command line.
    [StructLayout(LayoutKind.Sequential)]
    private struct WorkerStartup
    {
        public int Size;
        public IntPtr Reserved, Desktop, Title;
        public uint X, Y, XSize, YSize, XChars, YChars, Fill, Flags;
        public ushort Show, ReservedSize;
        public IntPtr ReservedPtr, Stdin, Stdout, Stderr;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WorkerHandles
    {
        public IntPtr Process, Thread;
        public uint Pid, Tid;
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateProcessW", SetLastError = true, CharSet = CharSet.Unicode, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern bool CreateWorker(string app, StringBuilder command, IntPtr processAttributes,
        IntPtr threadAttributes, bool inheritHandles, uint flags, IntPtr environment, string directory,
        ref WorkerStartup startup, out WorkerHandles handles);

    [DllImport("kernel32.dll", EntryPoint = "CloseHandle", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern bool CloseWorkerHandle(IntPtr handle);

    private static void StartWorker(string id)
    {
        const uint detached = 0x00000008, newGroup = 0x00000200;
        var command = new StringBuilder().Append('"').Append(Self).Append('"');
        if (Path.GetFileNameWithoutExtension(Self).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            command.Append(" \"").Append(Path.GetFullPath(Environment.GetCommandLineArgs()[0])).Append('"');
        command.Append(" _work ").Append(id);
        var startup = new WorkerStartup { Size = Marshal.SizeOf<WorkerStartup>() };
        if (!CreateWorker(Self, command, IntPtr.Zero, IntPtr.Zero, false, detached | newGroup, IntPtr.Zero,
                Environment.CurrentDirectory, ref startup, out var handles))
            throw new Win32Exception(Marshal.GetLastWin32Error(), "未启动任务工作进程");
        CloseWorkerHandle(handles.Thread);
        CloseWorkerHandle(handles.Process);
    }
}
