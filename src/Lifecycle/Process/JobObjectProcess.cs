using System;
using System.Collections;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

/// <summary>
/// Race-free Windows Job Object process launcher shared between net48 and net10.0-windows.
/// Always creates child processes with CREATE_NO_WINDOW | CREATE_UNICODE_ENVIRONMENT | CREATE_SUSPENDED,
/// assigns them to a private unnamed Job Object before ResumeThread (F-07), and optionally enables
/// JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE.
/// </summary>
public sealed class JobObjectProcess : IDisposable
{
    private const uint CreateSuspended = 0x00000004;
    private const uint CreateUnicodeEnvironment = 0x00000400;
    private const uint CreateNoWindow = 0x08000000;
    private const int UseShowWindowAndStdHandles = 0x00000101;
    private const uint JobObjectLimitKillOnJobClose = 0x00002000;
    private const int JobObjectBasicAccountingInformation = 1;
    private const int JobObjectExtendedLimitInformation = 9;
    private const uint HandleFlagInherit = 0x00000001;
    private const uint WaitObject0 = 0x00000000;
    private const uint StillActive = 259;

    private readonly SafeFileHandle _jobHandle;
    private readonly SafeFileHandle _processHandle;
    private bool _disposed;

    public int ProcessId { get; private set; }
    public SafeFileHandle StdinWriteHandle { get; private set; }
    public SafeFileHandle StdoutReadHandle { get; private set; }
    public SafeFileHandle StderrReadHandle { get; private set; }

    private JobObjectProcess(
        SafeFileHandle jobHandle,
        SafeFileHandle processHandle,
        int processId,
        SafeFileHandle stdinWrite,
        SafeFileHandle stdoutRead,
        SafeFileHandle stderrRead)
    {
        _jobHandle = jobHandle;
        _processHandle = processHandle;
        ProcessId = processId;
        StdinWriteHandle = stdinWrite;
        StdoutReadHandle = stdoutRead;
        StderrReadHandle = stderrRead;
    }

    public bool IsRunning
    {
        get
        {
            if (_disposed || _jobHandle.IsInvalid || _jobHandle.IsClosed) return false;
            JobAccounting data;
            if (!QueryInformationJobObject(_jobHandle, JobObjectBasicAccountingInformation, out data, Marshal.SizeOf(typeof(JobAccounting)), IntPtr.Zero))
                throw new Win32Exception();
            return data.ActiveProcesses != 0;
        }
    }

    public int ActiveProcessCount
    {
        get
        {
            if (_disposed || _jobHandle.IsInvalid || _jobHandle.IsClosed) return 0;
            JobAccounting data;
            if (!QueryInformationJobObject(_jobHandle, JobObjectBasicAccountingInformation, out data, Marshal.SizeOf(typeof(JobAccounting)), IntPtr.Zero))
                throw new Win32Exception();
            return (int)data.ActiveProcesses;
        }
    }

    public bool WaitForProcessExit(int millisecondsTimeout)
    {
        if (_processHandle == null || _processHandle.IsInvalid || _processHandle.IsClosed) return true;
        uint wait = WaitForSingleObject(_processHandle, millisecondsTimeout < 0 ? 0xFFFFFFFFu : (uint)millisecondsTimeout);
        return wait == WaitObject0;
    }

    public bool TryGetExitCode(out int exitCode)
    {
        exitCode = -1;
        if (_processHandle == null || _processHandle.IsInvalid || _processHandle.IsClosed) return false;
        uint code;
        if (!GetExitCodeProcess(_processHandle, out code) || code == StillActive) return false;
        exitCode = unchecked((int)code);
        return true;
    }

    public void Stop(uint exitCode = 0)
    {
        if (_disposed || _jobHandle.IsInvalid || _jobHandle.IsClosed) return;
        if (IsRunning && !TerminateJobObject(_jobHandle, exitCode))
            throw new Win32Exception();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (StdinWriteHandle != null) StdinWriteHandle.Dispose();
        if (StdoutReadHandle != null) StdoutReadHandle.Dispose();
        if (StderrReadHandle != null) StderrReadHandle.Dispose();
        if (_processHandle != null) _processHandle.Dispose();
        if (_jobHandle != null) _jobHandle.Dispose();
    }

    /// <summary>
    /// Starts a process attached to a Job Object with stdout/stderr routed to a log file and stdin to NUL.
    /// Used by the legacy Gradio WebUI host (killOnJobClose = false preserves detach-on-close behavior).
    /// </summary>
    public static JobObjectProcess StartToLogFile(
        string exe,
        string args,
        string cwd,
        string logFile,
        IDictionary<string, string> envOverrides,
        bool killOnJobClose = false)
    {
        var job = CreateConfiguredJob(killOnJobClose);
        try
        {
            var sa = new SecurityAttributes { Length = Marshal.SizeOf(typeof(SecurityAttributes)), Inherit = 1 };
            using (var input = CreateFile("NUL", 0x80000000, 3, ref sa, 3, 0, IntPtr.Zero))
            using (var output = new FileStream(logFile, FileMode.CreateNew, FileAccess.Write, FileShare.Read | FileShare.Inheritable))
            {
                if (input.IsInvalid) throw new Win32Exception();
                var header = Encoding.UTF8.GetBytes(DateTime.Now.ToString("s") + " | " + exe + " " + args + Environment.NewLine);
                output.Write(header, 0, header.Length);
                output.Flush();

                var startup = new Startup
                {
                    Size = Marshal.SizeOf(typeof(Startup)),
                    Flags = UseShowWindowAndStdHandles,
                    Input = input.DangerousGetHandle(),
                    Output = output.SafeFileHandle.DangerousGetHandle(),
                    Error = output.SafeFileHandle.DangerousGetHandle()
                };

                var proc = SpawnIntoJob(job, exe, args, cwd, envOverrides, null, ref startup);
                return new JobObjectProcess(job, proc.ProcessHandle, proc.ProcessId, null, null, null);
            }
        }
        catch
        {
            job.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Starts a process attached to a Job Object with anonymous pipes for stdin, stdout, and stderr.
    /// Used by the v2 Python bridge (killOnJobClose = true ensures zero orphan children on host crash).
    /// </summary>
    public static JobObjectProcess StartWithPipes(
        string exe,
        string args,
        string cwd,
        IDictionary<string, string> envOverrides,
        IEnumerable<string> envRemovals,
        bool killOnJobClose = true)
    {
        var job = CreateConfiguredJob(killOnJobClose);
        SafeFileHandle stdinRead = null, stdinWrite = null;
        SafeFileHandle stdoutRead = null, stdoutWrite = null;
        SafeFileHandle stderrRead = null, stderrWrite = null;

        try
        {
            CreateAnonymousPipe(out stdinRead, out stdinWrite, parentIsReadEnd: false);
            CreateAnonymousPipe(out stdoutRead, out stdoutWrite, parentIsReadEnd: true);
            CreateAnonymousPipe(out stderrRead, out stderrWrite, parentIsReadEnd: true);

            var startup = new Startup
            {
                Size = Marshal.SizeOf(typeof(Startup)),
                Flags = UseShowWindowAndStdHandles,
                Input = stdinRead.DangerousGetHandle(),
                Output = stdoutWrite.DangerousGetHandle(),
                Error = stderrWrite.DangerousGetHandle()
            };

            var proc = SpawnIntoJob(job, exe, args, cwd, envOverrides, envRemovals, ref startup);

            // Close child-side pipe handles in the parent so EOF is observed when the child exits.
            stdinRead.Dispose(); stdinRead = null;
            stdoutWrite.Dispose(); stdoutWrite = null;
            stderrWrite.Dispose(); stderrWrite = null;

            return new JobObjectProcess(job, proc.ProcessHandle, proc.ProcessId, stdinWrite, stdoutRead, stderrRead);
        }
        catch
        {
            if (stdinRead != null) stdinRead.Dispose();
            if (stdinWrite != null) stdinWrite.Dispose();
            if (stdoutRead != null) stdoutRead.Dispose();
            if (stdoutWrite != null) stdoutWrite.Dispose();
            if (stderrRead != null) stderrRead.Dispose();
            if (stderrWrite != null) stderrWrite.Dispose();
            job.Dispose();
            throw;
        }
    }

    private static SafeFileHandle CreateConfiguredJob(bool killOnJobClose)
    {
        var job = CreateJobObject(IntPtr.Zero, null);
        if (job.IsInvalid)
        {
            job.Dispose();
            throw new Win32Exception();
        }
        if (killOnJobClose)
        {
            var info = new JobExtendedLimitInfo();
            info.BasicLimitInformation.LimitFlags = JobObjectLimitKillOnJobClose;
            int length = Marshal.SizeOf(typeof(JobExtendedLimitInfo));
            IntPtr ptr = Marshal.AllocHGlobal(length);
            try
            {
                Marshal.StructureToPtr(info, ptr, false);
                if (!SetInformationJobObject(job, JobObjectExtendedLimitInformation, ptr, (uint)length))
                    throw new Win32Exception();
            }
            catch
            {
                job.Dispose();
                throw;
            }
            finally
            {
                Marshal.FreeHGlobal(ptr);
            }
        }
        return job;
    }

    private static void CreateAnonymousPipe(out SafeFileHandle readHandle, out SafeFileHandle writeHandle, bool parentIsReadEnd)
    {
        var sa = new SecurityAttributes { Length = Marshal.SizeOf(typeof(SecurityAttributes)), Inherit = 1 };
        if (!CreatePipe(out readHandle, out writeHandle, ref sa, 0))
            throw new Win32Exception();
        var parentHandle = parentIsReadEnd ? readHandle : writeHandle;
        if (!SetHandleInformation(parentHandle, HandleFlagInherit, 0))
        {
            readHandle.Dispose();
            writeHandle.Dispose();
            throw new Win32Exception();
        }
    }

    private struct SpawnedProcess
    {
        public SafeFileHandle ProcessHandle;
        public int ProcessId;
    }

    private static SpawnedProcess SpawnIntoJob(
        SafeFileHandle job,
        string exe,
        string args,
        string cwd,
        IDictionary<string, string> envOverrides,
        IEnumerable<string> envRemovals,
        ref Startup startup)
    {
        NativeProcess child;
        IntPtr environment = BuildEnvironmentBlock(envOverrides, envRemovals);
        try
        {
            string cmdLine = string.IsNullOrEmpty(args) ? "\"" + exe + "\"" : "\"" + exe + "\" " + args;
            if (!CreateProcess(
                exe,
                new StringBuilder(cmdLine),
                IntPtr.Zero,
                IntPtr.Zero,
                true,
                CreateNoWindow | CreateUnicodeEnvironment | CreateSuspended,
                environment,
                cwd,
                ref startup,
                out child))
            {
                throw new Win32Exception();
            }
        }
        finally
        {
            Marshal.FreeHGlobal(environment);
        }

        var process = new SafeFileHandle(child.Process, true);
        using (var thread = new SafeFileHandle(child.Thread, true))
        {
            try
            {
                if (!AssignProcessToJobObject(job, process)) throw new Win32Exception();
                if (ResumeThread(thread) == uint.MaxValue) throw new Win32Exception();
            }
            catch
            {
                TerminateProcess(process, 1);
                process.Dispose();
                throw;
            }
        }

        return new SpawnedProcess { ProcessHandle = process, ProcessId = unchecked((int)child.ProcessId) };
    }

    private static IntPtr BuildEnvironmentBlock(IDictionary<string, string> overrides, IEnumerable<string> removals)
    {
        var vars = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (DictionaryEntry pair in Environment.GetEnvironmentVariables())
        {
            string key = pair.Key as string;
            if (!string.IsNullOrEmpty(key))
            {
                vars[key] = pair.Value as string ?? string.Empty;
            }
        }

        if (removals != null)
        {
            var keysToRemove = new List<string>();
            foreach (string pattern in removals)
            {
                if (string.IsNullOrEmpty(pattern)) continue;
                if (pattern.EndsWith("*", StringComparison.Ordinal))
                {
                    string prefix = pattern.Substring(0, pattern.Length - 1);
                    foreach (string k in vars.Keys)
                    {
                        if (k.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                            keysToRemove.Add(k);
                    }
                }
                else
                {
                    keysToRemove.Add(pattern);
                }
            }
            foreach (string k in keysToRemove) vars.Remove(k);
        }

        if (overrides != null)
        {
            foreach (var pair in overrides)
            {
                if (pair.Value == null) vars.Remove(pair.Key);
                else vars[pair.Key] = pair.Value;
            }
        }

        var block = new StringBuilder();
        foreach (var pair in vars)
        {
            block.Append(pair.Key).Append('=').Append(pair.Value).Append('\0');
        }
        // StringToHGlobalUni appends the second terminating NUL.
        return Marshal.StringToHGlobalUni(block.ToString());
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JobAccounting
    {
        public long UserTime, KernelTime, PeriodUserTime, PeriodKernelTime;
        public uint PageFaults, TotalProcesses, ActiveProcesses, TerminatedProcesses;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JobBasicLimitInfo
    {
        public long PerProcessUserTimeLimit;
        public long PerJobUserTimeLimit;
        public uint LimitFlags;
        public UIntPtr MinimumWorkingSetSize;
        public UIntPtr MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public UIntPtr Affinity;
        public uint PriorityClass;
        public uint SchedulingClass;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IoCounters
    {
        public ulong ReadOperationCount;
        public ulong WriteOperationCount;
        public ulong OtherOperationCount;
        public ulong ReadTransferCount;
        public ulong WriteTransferCount;
        public ulong OtherTransferCount;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JobExtendedLimitInfo
    {
        public JobBasicLimitInfo BasicLimitInformation;
        public IoCounters IoInfo;
        public UIntPtr ProcessMemoryLimit;
        public UIntPtr JobMemoryLimit;
        public UIntPtr PeakProcessMemoryUsed;
        public UIntPtr PeakJobMemoryUsed;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct Startup
    {
        public int Size;
        public IntPtr Reserved, Desktop, Title;
        public int X, Y, Width, Height, XChars, YChars, Fill, Flags;
        public short ShowWindow, ReservedSize;
        public IntPtr ReservedBytes, Input, Output, Error;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SecurityAttributes
    {
        public int Length;
        public IntPtr Descriptor;
        public int Inherit;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeProcess
    {
        public IntPtr Process, Thread;
        public uint ProcessId, ThreadId;
    }

    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateJobObject(IntPtr attributes, string name);

    [DllImport("kernel32", SetLastError = true)]
    private static extern bool QueryInformationJobObject(SafeFileHandle job, int type, out JobAccounting data, int size, IntPtr returned);

    [DllImport("kernel32", SetLastError = true)]
    private static extern bool SetInformationJobObject(SafeFileHandle job, int infoType, IntPtr info, uint infoLength);

    [DllImport("kernel32", SetLastError = true)]
    private static extern bool AssignProcessToJobObject(SafeFileHandle job, SafeFileHandle process);

    [DllImport("kernel32", SetLastError = true)]
    private static extern bool TerminateJobObject(SafeFileHandle job, uint code);

    [DllImport("kernel32", SetLastError = true)]
    private static extern uint ResumeThread(SafeFileHandle thread);

    [DllImport("kernel32", SetLastError = true)]
    private static extern bool TerminateProcess(SafeFileHandle process, uint code);

    [DllImport("kernel32", SetLastError = true)]
    private static extern uint WaitForSingleObject(SafeFileHandle handle, uint milliseconds);

    [DllImport("kernel32", SetLastError = true)]
    private static extern bool GetExitCodeProcess(SafeFileHandle process, out uint exitCode);

    [DllImport("kernel32", SetLastError = true)]
    private static extern bool CreatePipe(out SafeFileHandle readPipe, out SafeFileHandle writePipe, ref SecurityAttributes sa, uint size);

    [DllImport("kernel32", SetLastError = true)]
    private static extern bool SetHandleInformation(SafeFileHandle obj, uint mask, uint flags);

    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(string path, uint access, uint share, ref SecurityAttributes sa, uint creation, uint flags, IntPtr template);

    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CreateProcess(
        string application,
        StringBuilder args,
        IntPtr processAttributes,
        IntPtr threadAttributes,
        bool inheritHandles,
        uint flags,
        IntPtr environment,
        string cwd,
        ref Startup startup,
        out NativeProcess process);
}
