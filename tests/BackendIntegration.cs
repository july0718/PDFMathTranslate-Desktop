using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Threading;

class Integration
{
    static readonly string Dir = AppDomain.CurrentDomain.BaseDirectory;
    static readonly string Exe = Path.Combine(Dir, "DeskTranslatorFixture.exe");
    static Backend NewBackend() { return new Backend(Exe, Path.Combine(Dir, "logs")); }
    static void Assert(bool result, string name) { if (!result) throw new Exception(name); Console.WriteLine("PASS " + name); }
    static void Ready(Backend b) { using (var c = new CancellationTokenSource(TimeSpan.FromSeconds(25))) b.EnsureReady(Console.WriteLine, c.Token); }
    static int[] Pids() { return Array.ConvertAll(File.ReadAllText(Path.Combine(Dir, "fixture-pids.txt")).Split(' '), int.Parse); }
    static string Get(string path)
    {
        using (var c = new WebClient { Proxy = null }) return c.DownloadString(Backend.Url + path);
    }
    static bool Exited(int pid)
    {
        try { using (var p = Process.GetProcessById(pid)) return p.WaitForExit(2000); }
        catch (ArgumentException) { return true; }
    }
    static void Main()
    {
        try { Run(); } catch (Exception e) { for (var x = e; x != null; x = x.InnerException) { Console.WriteLine(x.GetType().FullName); try { Console.WriteLine(x.Message); } catch {} } Environment.ExitCode = 1; }
    }
    static void Run()
    {
        using (var a = NewBackend())
        using (var b = NewBackend())
        {
            Ready(a);
            Assert(a.OwnsServer, "cold start owns job");
            Assert(a.IsTranslationBusy(), "active Gradio queue_size detected as busy");
            int[] pids = Pids();
            Ready(b);
            Assert(!b.OwnsServer && Pids()[0] == pids[0], "reattach same server without ownership");
            b.StopOwned();
            Assert(Get("dual.pdf").StartsWith("%PDF-1.7"), "fixture PDF transfer after attached stop");
            using (var f = new FileStream(a.LastServerLog, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            using (var r = new StreamReader(f)) { string log = r.ReadToEnd(); Assert(log.Contains("fixture stdout") && log.Contains("fixture stderr") && log.Contains("-c pass %s"), "combined log and browser handler"); }
            a.StopOwned();
            Assert(Exited(pids[0]) && Exited(pids[1]), "explicit stop removes owned root and child");
        }
        using (var c = NewBackend()) { Ready(c); }
        Assert(Get("config").Contains("PDFMathTranslate"), "dispose leaves server online");
        using (var d = NewBackend()) { Ready(d); Assert(!d.OwnsServer, "detached server remains external to new instance"); d.StopOwned(); }
        int[] old = Pids();
        Get("fixture-stop");
        Assert(Exited(old[0]) && Exited(old[1]), "detached test fixture cleanup");
        using (var foreign = Process.Start(new ProcessStartInfo(Exe, "--foreign") { UseShellExecute = false, WorkingDirectory = Dir, CreateNoWindow = true }))
        using (var e = NewBackend())
        {
            try
            {
                bool rejected = false;
                try { Ready(e); } catch (InvalidOperationException ex) { Console.WriteLine(ex.Message); rejected = true; }
                Assert(rejected && !e.OwnsServer && !foreign.HasExited, "occupied foreign port refused and left alive");
            }
            finally { Get("fixture-stop"); foreign.WaitForExit(3000); }
        }
    }
}
