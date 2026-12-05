using System;
using System.Collections;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using Microsoft.Win32.SafeHandles;

// The UI creates one Backend and calls EnsureReady on a worker thread.
public sealed class Backend : IDisposable
{
    public const int DefaultPort = 7860;
    public const string Url = "http://localhost:7860/";
    private const string ProductTitle = "PDFMathTranslate - PDF Translation with preserved formats";
    private readonly int port;
    private readonly string serverUrl;
    private readonly string exePath;
    private readonly string logDir;
    private readonly object gate = new object();
    private ServerJob job;
    private bool disposed;

    public Backend(string exePath, string logDir) : this(exePath, logDir, DefaultPort) { }

    public Backend(string exePath, string logDir, int port)
    {
        this.exePath = Path.GetFullPath(exePath);
        this.logDir = Path.GetFullPath(logDir);
        this.port = port;
        this.serverUrl = "http://localhost:" + port + "/";
    }

    public int ServerPort { get { return port; } }
    public string ServerUrl { get { return serverUrl; } }
    public string ExecutablePath { get { return exePath; } }

    public bool OwnsServer
    {
        get { lock (gate) { return job != null && job.IsRunning; } }
    }

    public bool IsTranslationBusy()
    {
        try
        {
            var request = (HttpWebRequest)WebRequest.Create(serverUrl + "gradio_api/queue/status");
            request.Proxy = null;
            request.Timeout = 1500;
            request.ReadWriteTimeout = 1500;
            using (var response = (HttpWebResponse)request.GetResponse())
            using (var stream = response.GetResponseStream())
            using (var reader = new StreamReader(stream, Encoding.UTF8))
            {
                if (response.StatusCode != HttpStatusCode.OK) return false;
                var dict = new JavaScriptSerializer().DeserializeObject(reader.ReadToEnd()) as Dictionary<string, object>;
                object q;
                if (dict != null && dict.TryGetValue("queue_size", out q) && q != null)
                {
                    return Convert.ToInt32(q) > 0;
                }
            }
        }
        catch { }
        return false;
    }

    public string LastServerLog { get; private set; }

    public void EnsureReady(Action<string> status, CancellationToken cancel)
    {
        using (var mutex = new Mutex(false, @"Local\PDFMathTranslateDesktop.ServerStart." + port))
        {
            int acquired;
            try { acquired = WaitHandle.WaitAny(new WaitHandle[] { mutex, cancel.WaitHandle }); }
            catch (AbandonedMutexException) { acquired = 0; }
            if (acquired != 0) throw new OperationCanceledException(cancel);
            try { WaitForServer(status, cancel); }
            finally { mutex.ReleaseMutex(); }
        }
    }

    private void WaitForServer(Action<string> status, CancellationToken cancel)
    {
        lock (gate)
        {
            if (disposed) throw new ObjectDisposedException("Backend");
        }
        var elapsed = Stopwatch.StartNew();
        bool launched = false;
        string previous = null;
        for (;;)
        {
            cancel.ThrowIfCancellationRequested();
            bool listening = PortInUse(port);
            string message;
            if (listening)
            {
                var identity = CheckIdentity(serverUrl);
                if (identity == Identity.Product)
                {
                    if (status != null) status("PDFMathTranslate 서버에 연결했습니다.");
                    return;
                }
                if (identity == Identity.Other)
                    throw new InvalidOperationException(port + " 포트에서 다른 응답을 받았습니다. 이 포트의 프로그램을 확인해 주세요.");
                // A server may listen before its HTTP handlers are ready. Give it
                // time, but never start a second server on an occupied port.
                if (!launched && elapsed.Elapsed.TotalSeconds > 12 && !PdfProcessExists())
                    throw new InvalidOperationException(port + " 포트가 사용 중이며 PDFMathTranslate 응답을 확인할 수 없습니다.");
                message = port + " 포트의 PDFMathTranslate 응답을 기다리고 있습니다.";
            }
            else if (!launched && (port != DefaultPort || !PdfProcessExists()))
            {
                cancel.ThrowIfCancellationRequested();
                if (status != null) status("번역 서버를 시작하고 있습니다.");
                StartOwned();
                launched = true;
                message = "번역 서버가 준비될 때까지 기다리고 있습니다.";
            }
            else
            {
                message = launched ? "번역 서버가 준비될 때까지 기다리고 있습니다." :
                    "실행 중인 pdf2zh가 " + port + " 포트를 열 때까지 기다리고 있습니다.";
            }
            if (launched && !OwnsServer)
                throw new InvalidOperationException("번역 서버가 시작 중 종료되었습니다. 로그 파일을 확인해 주세요.\n" + LastServerLog);
            if (elapsed.Elapsed.TotalMinutes >= 5)
                throw new TimeoutException("5분 동안 " + port + " 포트에서 번역 화면을 확인하지 못했습니다. 서버 상태와 로그를 확인해 주세요.\n" + LastServerLog);
            if (message != previous && status != null) status(message);
            previous = message;
            if (cancel.WaitHandle.WaitOne(550)) cancel.ThrowIfCancellationRequested();
        }
    }

    private bool PdfProcessExists()
    {
        int session;
        using (var current = Process.GetCurrentProcess()) session = current.SessionId;
        bool found = false;
        foreach (var p in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(exePath)))
        {
            using (p)
            {
                try { if (p.SessionId == session && !p.HasExited) found = true; }
                catch (InvalidOperationException) { /* Exited during enumeration. */ }
                catch (Win32Exception) { found = true; }
            }
        }
        return found;
    }

    private static bool PortInUse(int targetPort)
    {
        try
        {
            foreach (var endpoint in IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners())
                if (endpoint.Port == targetPort) return true;
            return false;
        }
        catch (NetworkInformationException)
        {
            // Some restricted Windows accounts can connect locally but cannot
            // enumerate the system socket table. Distinguish refusal from timeout.
            return CanConnect(IPAddress.Loopback, targetPort) ||
                (Socket.OSSupportsIPv6 && CanConnect(IPAddress.IPv6Loopback, targetPort));
        }
    }

    private static bool CanConnect(IPAddress address, int targetPort)
    {
        using (var socket = new TcpClient(address.AddressFamily))
        {
            IAsyncResult pending = socket.BeginConnect(address, targetPort, null, null);
            using (pending.AsyncWaitHandle)
            {
                if (!pending.AsyncWaitHandle.WaitOne(1500)) return true;
                try { socket.EndConnect(pending); return true; }
                catch (SocketException ex)
                {
                    // Fail closed on unexpected errors (e.g. a firewall).
                    if (ex.SocketErrorCode == SocketError.ConnectionRefused ||
                        ex.SocketErrorCode == SocketError.AddressFamilyNotSupported) return false;
                    throw;
                }
            }
        }
    }

    private enum Identity { Waiting, Product, Other }

    private static Identity CheckIdentity(string baseUrl)
    {
        const int maxBytes = 8 * 1024 * 1024;
        var request = (HttpWebRequest)WebRequest.Create(baseUrl + "config");
        request.Proxy = null;
        request.AllowAutoRedirect = false;
        request.Timeout = 2500;
        request.ReadWriteTimeout = 2500;
        try
        {
            using (var response = (HttpWebResponse)request.GetResponse())
            using (var stream = response.GetResponseStream())
            using (var body = new MemoryStream())
            {
                if (response.StatusCode != HttpStatusCode.OK || response.ContentLength > maxBytes)
                    return Identity.Other;
                var buffer = new byte[16384];
                int count;
                var elapsed = Stopwatch.StartNew();
                while ((count = stream.Read(buffer, 0, buffer.Length)) != 0)
                {
                    if (body.Length + count > maxBytes || elapsed.Elapsed.TotalSeconds > 8) return Identity.Other;
                    body.Write(buffer, 0, count);
                }
                var serializer = new JavaScriptSerializer { MaxJsonLength = maxBytes };
                object decoded;
                try { decoded = serializer.DeserializeObject(Encoding.UTF8.GetString(body.ToArray())); }
                catch (ArgumentException) { return Identity.Other; }
                catch (InvalidOperationException) { return Identity.Other; }
                var config = decoded as Dictionary<string, object>;
                object title;
                if (config != null && config.TryGetValue("title", out title) &&
                    (title as string) == ProductTitle && config.ContainsKey("components") &&
                    config.ContainsKey("dependencies")) return Identity.Product;
                return Identity.Other;
            }
        }
        catch (WebException ex)
        {
            using (var response = ex.Response as HttpWebResponse)
            {
                if (response == null || (int)response.StatusCode >= 500) return Identity.Waiting;
                if (response.StatusCode == HttpStatusCode.Unauthorized || response.StatusCode == HttpStatusCode.Forbidden)
                    throw new InvalidOperationException("7860 포트의 서버가 인증을 요구하여 PDFMathTranslate인지 확인할 수 없습니다. 기존 브라우저에서 서버 상태와 인증 설정을 확인해 주세요.");
                return Identity.Other;
            }
        }
        catch (IOException) { return Identity.Waiting; }
    }

    private void StartOwned()
    {
        lock (gate)
        {
            if (disposed) throw new ObjectDisposedException("Backend");
            if (job != null && job.IsRunning) return;
            if (!File.Exists(exePath)) throw new FileNotFoundException("설치된 PDFMathTranslate 실행 파일을 찾을 수 없습니다.", exePath);
            Directory.CreateDirectory(logDir);
            LastServerLog = Path.Combine(logDir, "server-" + DateTime.Now.ToString("yyyyMMdd-HHmmss-fff") +
                "-" + Guid.NewGuid().ToString("N").Substring(0, 8) + ".log");
            if (job != null) { job.Dispose(); job = null; }
            job = ServerJob.Start(exePath, "--gui --server-port " + port, LastServerLog);
        }
    }

    public void StopOwned()
    {
        lock (gate)
        {
            if (job == null) return;
            job.Stop();
            job.Dispose();
            job = null;
        }
    }

    public void Dispose()
    {
        lock (gate)
        {
            disposed = true;
            if (job != null) { job.Dispose(); job = null; }
        }
    }

    // A private, unnamed Windows Job is populated before the backend's first
    // instruction runs. Closing the handle detaches; only explicit Stop kills
    // its members. No process is ever killed by PID, executable name, or port.
    private sealed class ServerJob : IDisposable
    {
        private const uint CreateSuspended = 0x00000004;
        private const uint CreateUnicodeEnvironment = 0x00000400;
        private const uint CreateNoWindow = 0x08000000;
        private const int UseShowWindowAndStdHandles = 0x00000101;
        private readonly SafeFileHandle handle;
        private ServerJob(SafeFileHandle handle) { this.handle = handle; }
        public bool IsRunning
        {
            get
            {
                JobAccounting data;
                if (!QueryInformationJobObject(handle, 1, out data, Marshal.SizeOf(typeof(JobAccounting)), IntPtr.Zero))
                    throw new Win32Exception();
                return data.ActiveProcesses != 0;
            }
        }
        public void Stop()
        {
            if (IsRunning && !TerminateJobObject(handle, 0)) throw new Win32Exception();
        }
        public void Dispose() { handle.Dispose(); }

        public static ServerJob Start(string exe, string args, string log)
        {
            string cwd = Path.GetDirectoryName(exe);
            var job = CreateJobObject(IntPtr.Zero, null);
            if (job.IsInvalid) { job.Dispose(); throw new Win32Exception(); }
            try
            {
                var sa = new SecurityAttributes { Length = Marshal.SizeOf(typeof(SecurityAttributes)), Inherit = 1 };
                using (var input = CreateFile("NUL", 0x80000000, 3, ref sa, 3, 0, IntPtr.Zero))
                using (var output = new FileStream(log, FileMode.CreateNew, FileAccess.Write, FileShare.Read | FileShare.Inheritable))
                {
                    if (input.IsInvalid) throw new Win32Exception();
                    var header = Encoding.UTF8.GetBytes(DateTime.Now.ToString("s") + " | " + exe + " " + args + Environment.NewLine);
                    output.Write(header, 0, header.Length);
                    output.Flush();
                    var info = new Startup { Size = Marshal.SizeOf(typeof(Startup)), Flags = UseShowWindowAndStdHandles,
                        Input = input.DangerousGetHandle(), Output = output.SafeFileHandle.DangerousGetHandle(),
                        Error = output.SafeFileHandle.DangerousGetHandle() };
                    NativeProcess child;
                    // Invoke the exact executable without cmd.exe. Gradio asks
                    // webbrowser.open() to launch a browser; its child-only BROWSER
                    // handler returns success without opening an extra tab.
                    IntPtr environment = EnvironmentBlock();
                    try
                    {
                        if (!CreateProcess(exe, new StringBuilder("\"" + exe + "\" " + args),
                            IntPtr.Zero, IntPtr.Zero, true, CreateNoWindow | CreateUnicodeEnvironment | CreateSuspended,
                            environment, cwd, ref info, out child))
                            throw new Win32Exception();
                    }
                    finally { Marshal.FreeHGlobal(environment); }
                    using (var process = new SafeFileHandle(child.Process, true))
                    using (var thread = new SafeFileHandle(child.Thread, true))
                    {
                        try
                        {
                            if (!AssignProcessToJobObject(job, process)) throw new Win32Exception();
                            if (ResumeThread(thread) == UInt32.MaxValue) throw new Win32Exception();
                        }
                        catch
                        {
                            // The primary thread is still suspended on this path.
                            TerminateProcess(process, 1);
                            throw;
                        }
                    }
                }
                return new ServerJob(job);
            }
            catch { job.Dispose(); throw; }
        }

        private static IntPtr EnvironmentBlock()
        {
            var vars = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (DictionaryEntry pair in Environment.GetEnvironmentVariables())
                vars[(string)pair.Key] = (string)pair.Value;
            vars["BROWSER"] = "\"./runtime/pythonw.exe\" -c pass %s";
            vars["PYTHONUNBUFFERED"] = "1";
            vars["PYTHONIOENCODING"] = "utf-8";
            var block = new StringBuilder();
            foreach (var pair in vars) block.Append(pair.Key).Append('=').Append(pair.Value).Append('\0');
            // StringToHGlobalUni adds the second terminating NUL.
            return Marshal.StringToHGlobalUni(block.ToString());
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct JobAccounting
        {
            public long UserTime, KernelTime, PeriodUserTime, PeriodKernelTime;
            public uint PageFaults, TotalProcesses, ActiveProcesses, TerminatedProcesses;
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
        private struct SecurityAttributes { public int Length; public IntPtr Descriptor; public int Inherit; }
        [StructLayout(LayoutKind.Sequential)]
        private struct NativeProcess { public IntPtr Process, Thread; public uint ProcessId, ThreadId; }
        [DllImport("kernel32", CharSet=CharSet.Unicode, SetLastError=true)]
        private static extern SafeFileHandle CreateJobObject(IntPtr attributes, string name);
        [DllImport("kernel32", SetLastError=true)]
        private static extern bool QueryInformationJobObject(SafeFileHandle job, int type, out JobAccounting data, int size, IntPtr returned);
        [DllImport("kernel32", SetLastError=true)]
        private static extern bool AssignProcessToJobObject(SafeFileHandle job, SafeFileHandle process);
        [DllImport("kernel32", SetLastError=true)]
        private static extern bool TerminateJobObject(SafeFileHandle job, uint code);
        [DllImport("kernel32", SetLastError=true)]
        private static extern uint ResumeThread(SafeFileHandle thread);
        [DllImport("kernel32", SetLastError=true)]
        private static extern bool TerminateProcess(SafeFileHandle process, uint code);
        [DllImport("kernel32", CharSet=CharSet.Unicode, SetLastError=true)]
        private static extern SafeFileHandle CreateFile(string path, uint access, uint share, ref SecurityAttributes sa,
            uint creation, uint flags, IntPtr template);
        [DllImport("kernel32", CharSet=CharSet.Unicode, SetLastError=true)]
        private static extern bool CreateProcess(string application, StringBuilder args, IntPtr processAttributes,
            IntPtr threadAttributes, bool inheritHandles, uint flags, IntPtr environment,
            string cwd, ref Startup startup, out NativeProcess process);
    }
}
