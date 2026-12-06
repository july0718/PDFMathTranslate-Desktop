// Phase 0 host harness: launches pmt_bridge_poc.py the way the v2 app will
// (CREATE_NO_WINDOW, redirected pipes, Job Object with KILL_ON_JOB_CLOSE) and
// records protocol traffic, timings, leftover processes and console popups.
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

internal static class BridgeHarness
{
    static readonly Stopwatch Clock = Stopwatch.StartNew();
    static StreamWriter log;
    static readonly List<string> Popups = new List<string>();

    static void Log(string s)
    {
        string line = Clock.Elapsed.TotalSeconds.ToString("0000.00") + " " + s;
        lock (Clock) { Console.WriteLine(line); log.WriteLine(line); log.Flush(); }
    }

    static int Main(string[] a)
    {
        var o = new Dictionary<string, string>();
        for (int i = 0; i + 1 < a.Length; i += 2) o[a[i]] = a[i + 1];
        string engine = o["--engine-dir"], bridge = o["--bridge"], home = o["--home"], work = o["--work"];
        string scenario = o["--scenario"];
        int timeoutSec = o.ContainsKey("--timeout") ? int.Parse(o["--timeout"]) : 900;
        Directory.CreateDirectory(work);
        log = new StreamWriter(Path.Combine(work, "harness-" + scenario + ".log"), false, new UTF8Encoding(false));
        string outDir = Path.Combine(work, "out-" + scenario);
        Directory.CreateDirectory(outDir);

        var popupStop = new ManualResetEventSlim();
        var baseline = ConsoleWatch.Snapshot();
        var watcher = new Thread(() => { while (!popupStop.IsSet) { ConsoleWatch.Scan(baseline, Popups); Thread.Sleep(30); } }) { IsBackground = true };
        watcher.Start();

        IntPtr job = Native.CreateJobObject(IntPtr.Zero, null);
        var limits = new Native.JOBOBJECT_EXTENDED_LIMIT_INFORMATION();
        limits.BasicLimitInformation.LimitFlags = 0x2000; // JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE
        int size = Marshal.SizeOf(limits);
        IntPtr buf = Marshal.AllocHGlobal(size);
        Marshal.StructureToPtr(limits, buf, false);
        if (!Native.SetInformationJobObject(job, 9, buf, (uint)size)) throw new Win32Exception();

        string py = Path.Combine(engine, @"runtime\python.exe");
        string mode = scenario == "selftest" ? "selftest" : "serve";
        var psi = new ProcessStartInfo(py, "-I -X utf8 -B \"" + bridge + "\" --engine-dir \"" + engine + "\" --mode " + mode + " --out-dir \"" + outDir + "\"")
        {
            UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = work,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = new UTF8Encoding(false), StandardErrorEncoding = new UTF8Encoding(false)
        };
        foreach (var key in new List<string>(psi.EnvironmentVariables.Keys.Cast()))
            if (key.StartsWith("PDF2ZH_", StringComparison.OrdinalIgnoreCase)) psi.EnvironmentVariables.Remove(key);
        psi.EnvironmentVariables["USERPROFILE"] = home;   // isolates ~/.config/pdf2zh and ~/.cache
        psi.EnvironmentVariables["HOME"] = home;
        psi.EnvironmentVariables["PYTHONUTF8"] = "1";
        psi.EnvironmentVariables["PYTHONIOENCODING"] = "utf-8";
        psi.EnvironmentVariables["PYTHONDONTWRITEBYTECODE"] = "1";

        Log("scenario=" + scenario + " start python");
        var p = Process.Start(psi);
        if (!Native.AssignProcessToJobObject(job, p.Handle)) throw new Win32Exception();
        var stdin = new StreamWriter(p.StandardInput.BaseStream, new UTF8Encoding(false)) { AutoFlush = true, NewLine = "\n" };
        var stderrFile = new StreamWriter(Path.Combine(work, "bridge-stderr-" + scenario + ".log"), false, new UTF8Encoding(false));
        p.ErrorDataReceived += (s, e) => { if (e.Data != null) lock (stderrFile) stderrFile.WriteLine(e.Data); };
        p.BeginErrorReadLine();

        double firstProgressAt = -1, cancelSentAt = -1;
        int cancelAfter = o.ContainsKey("--cancel-after") ? int.Parse(o["--cancel-after"]) : 0;
        int crashAfter = o.ContainsKey("--crash-after") ? int.Parse(o["--crash-after"]) : 0;
        int lines = 0, progressCount = 0;
        string outcome = "timeout";
        var deadline = DateTime.UtcNow.AddSeconds(timeoutSec);
        var reader = new Thread(() => {
            string line;
            while ((line = p.StandardOutput.ReadLine()) != null)
            {
                Interlocked.Increment(ref lines);
                if (line.Contains("\"type\": \"progress\"")) { Interlocked.Increment(ref progressCount); if (firstProgressAt < 0) firstProgressAt = Clock.Elapsed.TotalSeconds; if (progressCount % 25 != 1) continue; }
                Log("<< " + (line.Length > 600 ? line.Substring(0, 600) + "…" : line));
                if (line.Contains("\"type\": \"ready\"") && scenario != "selftest")
                {
                    string start = "{\"v\":1,\"type\":\"start\",\"jobId\":\"phase0-" + scenario + "\",\"input\":" + Json(o["--input"]) +
                        ",\"outputDir\":" + Json(outDir) + ",\"options\":{\"langIn\":\"en\",\"langOut\":\"ko\"" +
                        (o.ContainsKey("--pages") ? ",\"pages\":" + Json(o["--pages"]) : "") +
                        "},\"provider\":{\"engineType\":\"SiliconFlowFree\",\"fields\":{}},\"secrets\":{}}";
                    stdin.WriteLine(start);
                    Log(">> start");
                }
            }
        }) { IsBackground = true };
        reader.Start();

        while (DateTime.UtcNow < deadline)
        {
            if (p.WaitForExit(200)) { outcome = "exited:" + p.ExitCode; break; }
            if (cancelAfter > 0 && firstProgressAt > 0 && cancelSentAt < 0 && Clock.Elapsed.TotalSeconds - firstProgressAt >= cancelAfter)
            {
                cancelSentAt = Clock.Elapsed.TotalSeconds;
                stdin.WriteLine("{\"v\":1,\"type\":\"cancel\"}");
                Log(">> cancel");
            }
            if (crashAfter > 0 && firstProgressAt > 0 && Clock.Elapsed.TotalSeconds - firstProgressAt >= crashAfter)
            {
                var pids = JobPids(job);
                File.WriteAllText(Path.Combine(work, "crash-pids.txt"), string.Join(",", pids));
                Log("host crash now; job pids=" + string.Join(",", pids));
                log.Flush();
                Environment.FailFast("phase0 simulated host crash");
            }
        }
        reader.Join(3000);
        if (cancelSentAt > 0) Log(string.Format("cancel-to-exit seconds={0:0.00}", Clock.Elapsed.TotalSeconds - cancelSentAt));
        var left = JobPids(job);
        Log("outcome=" + outcome + " protocolLines=" + lines + " progress=" + progressCount + " jobProcessesLeft=" + left.Count);
        Thread.Sleep(1500);
        popupStop.Set();
        Log("consolePopups=" + Popups.Count + (Popups.Count > 0 ? " " + string.Join(" ; ", Popups) : ""));
        foreach (var f in Directory.GetFiles(outDir)) Log("output " + Path.GetFileName(f) + " " + new FileInfo(f).Length);
        lock (stderrFile) stderrFile.Dispose();
        Native.CloseHandle(job);
        log.Dispose();
        return outcome.StartsWith("exited:0") ? 0 : 1;
    }

    static IEnumerable<string> Cast(this System.Collections.ICollection c) { foreach (var x in c) yield return (string)x; }

    static string Json(string s) { return "\"" + s.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\""; }

    static List<int> JobPids(IntPtr job)
    {
        int cap = 256, size = 8 + cap * IntPtr.Size;
        IntPtr b = Marshal.AllocHGlobal(size);
        try
        {
            var res = new List<int>();
            if (!Native.QueryInformationJobObject(job, 3, b, size, IntPtr.Zero)) return res;
            int n = Marshal.ReadInt32(b, 4);
            for (int i = 0; i < n; i++) res.Add((int)Marshal.ReadIntPtr(b, 8 + i * IntPtr.Size));
            return res;
        }
        finally { Marshal.FreeHGlobal(b); }
    }
}

internal static class ConsoleWatch
{
    delegate bool EnumProc(IntPtr h, IntPtr l);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc f, IntPtr l);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr h, StringBuilder sb, int max);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    static bool IsConsole(IntPtr h)
    {
        var c = new StringBuilder(128); GetClassName(h, c, c.Capacity);
        string s = c.ToString();
        return s == "ConsoleWindowClass" || s == "PseudoConsoleWindow" || s == "CASCADIA_HOSTING_WINDOW_CLASS";
    }
    public static HashSet<IntPtr> Snapshot()
    {
        var set = new HashSet<IntPtr>();
        EnumWindows((h, l) => { if (IsWindowVisible(h) && IsConsole(h)) set.Add(h); return true; }, IntPtr.Zero);
        return set;
    }
    public static void Scan(HashSet<IntPtr> baseline, List<string> found)
    {
        EnumWindows((h, l) => {
            if (IsWindowVisible(h) && !baseline.Contains(h) && IsConsole(h))
            {
                uint pid; GetWindowThreadProcessId(h, out pid);
                string name = ""; try { name = Process.GetProcessById((int)pid).ProcessName; } catch { }
                string e = "pid=" + pid + "(" + name + ")";
                lock (found) if (!found.Contains(e)) found.Add(e);
            }
            return true;
        }, IntPtr.Zero);
    }
}

internal static class Native
{
    [StructLayout(LayoutKind.Sequential)]
    public struct JOBOBJECT_BASIC_LIMIT_INFORMATION
    {
        public long PerProcessUserTimeLimit, PerJobUserTimeLimit;
        public uint LimitFlags;
        public UIntPtr MinimumWorkingSetSize, MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public UIntPtr Affinity;
        public uint PriorityClass, SchedulingClass;
    }
    [StructLayout(LayoutKind.Sequential)]
    public struct IO_COUNTERS { public ulong a, b, c, d, e, f; }
    [StructLayout(LayoutKind.Sequential)]
    public struct JOBOBJECT_EXTENDED_LIMIT_INFORMATION
    {
        public JOBOBJECT_BASIC_LIMIT_INFORMATION BasicLimitInformation;
        public IO_COUNTERS IoInfo;
        public UIntPtr ProcessMemoryLimit, JobMemoryLimit, PeakProcessMemoryUsed, PeakJobMemoryUsed;
    }
    [DllImport("kernel32", SetLastError = true, CharSet = CharSet.Unicode)] public static extern IntPtr CreateJobObject(IntPtr a, string n);
    [DllImport("kernel32", SetLastError = true)] public static extern bool SetInformationJobObject(IntPtr j, int c, IntPtr i, uint l);
    [DllImport("kernel32", SetLastError = true)] public static extern bool AssignProcessToJobObject(IntPtr j, IntPtr p);
    [DllImport("kernel32", SetLastError = true)] public static extern bool QueryInformationJobObject(IntPtr j, int c, IntPtr i, int l, IntPtr r);
    [DllImport("kernel32", SetLastError = true)] public static extern bool CloseHandle(IntPtr h);
}
