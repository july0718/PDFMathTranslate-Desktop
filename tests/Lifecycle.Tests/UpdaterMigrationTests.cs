using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using Microsoft.Win32;
using Xunit;

namespace PDFMathTranslate.Lifecycle.Tests;

public sealed class UpdaterMigrationTests : IDisposable
{
    private const string ProdUninstallSubKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\PDFMathTranslate-Desktop";
    private readonly string _workDir;
    private readonly List<string> _createdTestRegKeys = new();

    public UpdaterMigrationTests()
    {
        _workDir = Path.Combine(Path.GetTempPath(), "pmt-updmig-" + Guid.NewGuid().ToString("N").Substring(0, 8));
        Directory.CreateDirectory(_workDir);
    }

    public void Dispose()
    {
        foreach (string subKey in _createdTestRegKeys)
        {
            try { Registry.CurrentUser.DeleteSubKeyTree(subKey, false); } catch { }
        }
        if (Directory.Exists(_workDir))
        {
            try { Directory.Delete(_workDir, true); } catch { }
        }
    }

    private static string SnapshotProdUninstallKey()
    {
        using var k = Registry.CurrentUser.OpenSubKey(ProdUninstallSubKey, false);
        if (k == null) return "<ABSENT>";
        return string.Join("|", new[]
        {
            Convert.ToString(k.GetValue("DisplayVersion")) ?? "",
            Convert.ToString(k.GetValue("InstallLocation")) ?? "",
            Convert.ToString(k.GetValue("UninstallString")) ?? ""
        });
    }

    private static string FindBuiltBinary(string relPathFromRepo)
    {
        string? cur = AppContext.BaseDirectory;
        for (int i = 0; i < 8 && !string.IsNullOrEmpty(cur); i++)
        {
            string candidate = Path.Combine(cur, relPathFromRepo);
            if (File.Exists(candidate)) return candidate;
            cur = Path.GetDirectoryName(cur);
        }
        throw new FileNotFoundException("Built binary not found: " + relPathFromRepo);
    }

    private static int GetFreePort()
    {
        var tcp = new TcpListener(IPAddress.Loopback, 0);
        tcp.Start();
        try { return ((IPEndPoint)tcp.LocalEndpoint).Port; }
        finally { tcp.Stop(); }
    }

    private static void SeedRuntimeMarkers(string installRoot)
    {
        string fxr = Path.Combine(installRoot, "dotnet", "host", "fxr", "10.0.15");
        string core = Path.Combine(installRoot, "dotnet", "shared", "Microsoft.NETCore.App", "10.0.15");
        string desktop = Path.Combine(installRoot, "dotnet", "shared", "Microsoft.WindowsDesktop.App", "10.0.15");
        Directory.CreateDirectory(fxr);
        Directory.CreateDirectory(core);
        Directory.CreateDirectory(desktop);
        File.WriteAllText(Path.Combine(fxr, "hostfxr.dll"), "marker");
        File.WriteAllText(Path.Combine(core, "coreclr.dll"), "marker");
        File.WriteAllText(Path.Combine(desktop, "PresentationFramework.dll"), "marker");
    }

    private static void CompileMockExe(string outputExe, string version, string csharpBody, string extraCscArgs = "")
    {
        string csc = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), @"Microsoft.NET\Framework64\v4.0.30319\csc.exe");
        string srcFile = outputExe + ".cs";
        Directory.CreateDirectory(Path.GetDirectoryName(outputExe)!);
        string fullSrc = "using System;\nusing System.Diagnostics;\nusing System.IO;\nusing System.Reflection;\nusing System.Text;\n[assembly: AssemblyVersion(\"" + version + ".0\")]\n[assembly: AssemblyFileVersion(\"" + version + ".0\")]\n" + csharpBody;
        File.WriteAllText(srcFile, fullSrc, new UTF8Encoding(false));
        try
        {
            var psi = new ProcessStartInfo(csc, "/nologo /target:winexe /platform:x64 " + extraCscArgs + " \"/out:" + outputExe + "\" \"" + srcFile + "\"")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            using var p = Process.Start(psi)!;
            p.WaitForExit(30000);
            if (p.ExitCode != 0)
                throw new InvalidOperationException("Mock compile failed: " + p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd());
        }
        finally
        {
            try { File.Delete(srcFile); } catch { }
        }
    }

    private static string BuildMockAppCode(string reportedVersion, bool succeed)
    {
        if (succeed)
        {
            return @"
class MockApp {
    static int Main(string[] args) {
        for (int i = 0; i < args.Length - 1; i++)
            if (args[i] == ""--verify-update"")
                File.WriteAllText(args[i + 1], ""OK|" + reportedVersion + @""", new UTF8Encoding(false));
        return 0;
    }
}";
        }
        return @"
class BrokenApp {
    static int Main(string[] args) { return 99; }
}";
    }

    private static void WriteMinimalRequiredRootFiles(string dir, string version, string builtLauncher, string builtUpdater)
    {
        Directory.CreateDirectory(dir);
        File.Copy(builtLauncher, Path.Combine(dir, "PDFMathTranslate-Desktop.exe"), true);
        File.Copy(builtUpdater, Path.Combine(dir, "PDFMathTranslate-Updater.exe"), true);
        foreach (string dll in new[] { "Microsoft.Web.WebView2.Core.dll", "Microsoft.Web.WebView2.WinForms.dll", "WebView2Loader.dll", "WebView2-LICENSE.txt", "LICENSE" })
        {
            File.WriteAllText(Path.Combine(dir, dll), "v" + version + "-" + dll, new UTF8Encoding(false));
        }
    }

    private (string LocalDir, DotNetRuntimeSpec Spec) CreateSyntheticRuntimeZips(string subFolder, string baseUrl)
    {
        string dir = Path.Combine(_workDir, subFolder);
        Directory.CreateDirectory(dir);
        string deskZip = Path.Combine(dir, "windowsdesktop-runtime-10.0.15-win-x64.zip");
        string coreZip = Path.Combine(dir, "dotnet-runtime-10.0.15-win-x64.zip");

        using (var z = ZipFile.Open(deskZip, ZipArchiveMode.Create))
        {
            var e = z.CreateEntry("shared/Microsoft.WindowsDesktop.App/10.0.15/PresentationFramework.dll");
            using var s = e.Open();
            byte[] b = Encoding.UTF8.GetBytes("wpf");
            s.Write(b, 0, b.Length);
        }
        using (var z = ZipFile.Open(coreZip, ZipArchiveMode.Create))
        {
            var e1 = z.CreateEntry("host/fxr/10.0.15/hostfxr.dll");
            using (var s = e1.Open()) { byte[] b = Encoding.UTF8.GetBytes("fxr"); s.Write(b, 0, b.Length); }
            var e2 = z.CreateEntry("shared/Microsoft.NETCore.App/10.0.15/coreclr.dll");
            using (var s = e2.Open()) { byte[] b = Encoding.UTF8.GetBytes("clr"); s.Write(b, 0, b.Length); }
        }

        var spec = new DotNetRuntimeSpec
        {
            Channel = "10.0",
            Version = "10.0.15",
            Packages = new List<RuntimePackageSpec>
            {
                new RuntimePackageSpec { Name = "windowsdesktop-runtime-10.0.15-win-x64.zip", Url = baseUrl + "/desk.zip", Sha512 = RuntimeManager.ComputeSha512Lower(deskZip), SizeBytes = new FileInfo(deskZip).Length },
                new RuntimePackageSpec { Name = "dotnet-runtime-10.0.15-win-x64.zip", Url = baseUrl + "/core.zip", Sha512 = RuntimeManager.ComputeSha512Lower(coreZip), SizeBytes = new FileInfo(coreZip).Length }
            }
        };
        return (dir, spec);
    }

    private static string BuildManifestJson(string version, DotNetRuntimeSpec? rtSpec)
    {
        var pkgs = new List<Dictionary<string, object>>();
        if (rtSpec != null)
        {
            foreach (var p in rtSpec.Packages)
            {
                pkgs.Add(new Dictionary<string, object>
                {
                    { "name", p.Name },
                    { "url", p.Url },
                    { "sha512", p.Sha512 },
                    { "sizeBytes", p.SizeBytes }
                });
            }
        }
        var root = new Dictionary<string, object>
        {
            { "manifestVersion", 2 },
            { "desktopAppVersion", version },
            { "desktopRepo", "july0718/PDFMathTranslate-Desktop" },
            { "engineRepo", "PDFMathTranslate-next/PDFMathTranslate-next" },
            { "appPackage", new Dictionary<string, object> { { "appDir", "app/" + version }, { "entry", "PDFMathTranslate.App.exe" } } }
        };
        if (rtSpec != null)
        {
            root["dotnetRuntime"] = new Dictionary<string, object>
            {
                { "channel", rtSpec.Channel },
                { "version", rtSpec.Version },
                { "packages", pkgs.ToArray() }
            };
        }
        return JsonCompat.Serialize(root);
    }

    [Fact]
    public void IT_LC_02_V200ToV201_UpdateAndManualRollback_IsolatedRegistryPreservesHostKey()
    {
        string prodBefore = SnapshotProdUninstallKey();
        string testRegKey = @"Software\PDFMathTranslate-Desktop-MigTest-" + Guid.NewGuid().ToString("N").Substring(0, 8);
        _createdTestRegKeys.Add(testRegKey);

        string builtLauncher = FindBuiltBinary(Path.Combine("src", "Launcher", "bin", "Release", "net48", "PDFMathTranslate-Desktop.exe"));
        string builtUpdater = FindBuiltBinary(Path.Combine("src", "Updater", "bin", "Release", "net48", "PDFMathTranslate-Updater.exe"));

        // 1. Seed installed v2.0.0
        string installRoot = Path.Combine(_workDir, "v200-inst");
        WriteMinimalRequiredRootFiles(installRoot, "2.0.0", builtLauncher, builtUpdater);
        SeedRuntimeMarkers(installRoot);
        File.WriteAllText(Path.Combine(installRoot, "engine-manifest.json"), BuildManifestJson("2.0.0", null), new UTF8Encoding(false));
        CompileMockExe(Path.Combine(installRoot, "app", "2.0.0", "PDFMathTranslate.App.exe"), "2.0.0", BuildMockAppCode("2.0.0", true));
        Directory.CreateDirectory(Path.Combine(installRoot, "userdata"));
        string settingsFile = Path.Combine(installRoot, "userdata", "settings.json");
        string secretsFile = Path.Combine(installRoot, "userdata", "secrets.dat");
        string jobsDbFile = Path.Combine(installRoot, "userdata", "jobs.db");
        File.WriteAllText(settingsFile, "{\"theme\":\"dark\"}", new UTF8Encoding(false));
        File.WriteAllBytes(secretsFile, new byte[] { 0x01, 0x02, 0x03, 0x04, 0xAA, 0xBB, 0xCC, 0xDD });
        File.WriteAllText(jobsDbFile, "SQLite format 3\0mock-jobs-db-payload", new UTF8Encoding(false));
        string settingsShaBefore = EngineManager.ComputeSha256(settingsFile);
        string secretsShaBefore = EngineManager.ComputeSha256(secretsFile);
        string jobsDbShaBefore = EngineManager.ComputeSha256(jobsDbFile);
        Directory.CreateDirectory(Path.Combine(installRoot, "runtime", "versions", "v2.10.2", "pdf2zh", "pdf2zh_files"));
        File.WriteAllText(Path.Combine(installRoot, "runtime", "versions", "v2.10.2", "pdf2zh", "pdf2zh_files", "doc.dual.pdf"), "pdf-bytes", new UTF8Encoding(false));
        File.WriteAllText(Path.Combine(installRoot, "desktop-install.json"),
            "{\"product\":\"PDFMathTranslate-Desktop\",\"format\":3,\"appVersion\":\"2.0.0\",\"activeAppDir\":\"app/2.0.0\",\"activeTag\":\"v2.10.2\"}",
            new UTF8Encoding(false));
        InstallRegistry.Register(installRoot, "2.0.0", testRegKey);

        // 2. Build staged v2.0.1 package ZIP (with app\2.0.1\PDFMathTranslate.App.exe + app-files.json)
        string stageBuild = Path.Combine(_workDir, "v201-stage-src");
        WriteMinimalRequiredRootFiles(stageBuild, "2.0.1", builtLauncher, builtUpdater);
        // Compile launcher stub versioned 2.0.1? Keep real Launcher binary (its FileVersion is 2.0.0.0) ->
        // For AppUpdateManager.ValidateStagedAppDirectory we match manifest/exe version; create a thin 2.0.1 mock stub that forwards to app\2.0.1\PDFMathTranslate.App.exe!
        CompileMockExe(Path.Combine(stageBuild, "PDFMathTranslate-Desktop.exe"), "2.0.1", @"
class Launcher201 {
    static int Main(string[] args) {
        string root = AppDomain.CurrentDomain.BaseDirectory;
        string app = Path.Combine(root, ""app\\2.0.1\\PDFMathTranslate.App.exe"");
        string joined = string.Join("" "", Array.ConvertAll(args, a => a.Contains("" "") ? ""\"""" + a + ""\"""" : a));
        using (var p = Process.Start(new ProcessStartInfo(app, joined) { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = root })) {
            p.WaitForExit(15000);
            return p.ExitCode;
        }
    }
}");
        CompileMockExe(Path.Combine(stageBuild, "app", "2.0.1", "PDFMathTranslate.App.exe"), "2.0.1", BuildMockAppCode("2.0.1", true));
        File.WriteAllText(Path.Combine(stageBuild, "engine-manifest.json"), BuildManifestJson("2.0.1", null), new UTF8Encoding(false));
        PackageManifest.WriteToDirectory(stageBuild, "2.0.1");

        string zip201 = Path.Combine(_workDir, "PDFMathTranslate-Desktop-v2.0.1-win64.zip");
        ZipFile.CreateFromDirectory(stageBuild, zip201);
        string sha201 = EngineManager.ComputeSha256(zip201);
        long size201 = new FileInfo(zip201).Length;

        int port = GetFreePort();
        string baseUrl = "http://127.0.0.1:" + port;
        using var listener = new HttpListener();
        listener.Prefixes.Add(baseUrl + "/");
        listener.Start();
        using var stopCts = new CancellationTokenSource();
        var serverThread = new Thread(() =>
        {
            while (!stopCts.IsCancellationRequested)
            {
                HttpListenerContext ctx;
                try { ctx = listener.GetContext(); } catch { break; }
                try
                {
                    byte[] bytes = File.ReadAllBytes(zip201);
                    ctx.Response.StatusCode = 200;
                    ctx.Response.ContentLength64 = bytes.Length;
                    ctx.Response.OutputStream.Write(bytes, 0, bytes.Length);
                }
                finally { try { ctx.Response.OutputStream.Close(); } catch { } }
            }
        });
        serverThread.IsBackground = true;
        serverThread.Start();

        try
        {
            var mgr = new AppUpdateManager(installRoot, "2.0.0", "july0718/PDFMathTranslate-Desktop", baseUrl, allowLocalHttp: true);
            var rel201 = new AppUpdateRelease
            {
                InstalledVersion = "v2.0.0",
                LatestVersion = "v2.0.1",
                AssetName = "PDFMathTranslate-Desktop-v2.0.1-win64.zip",
                DownloadUrl = baseUrl + "/v201.zip",
                Sha256 = sha201,
                SizeBytes = size201,
                HasUpdate = true
            };

            StagedAppUpdate staged = mgr.DownloadAndStageUpdate(rel201, null, null, CancellationToken.None);
            using var updProc = mgr.LaunchUpdaterForStagedUpdate(staged, 0, "--handshake-timeout 15 --reg-subkey \"" + testRegKey + "\"");
            Assert.True(updProc.WaitForExit(30000));
            Assert.Equal(0, updProc.ExitCode);

            // Verify v2.0.1 committed with format 3 receipt, activeAppDir switch, preserved userdata/PDF, isolated HKCU updated
            var receipt201 = JsonCompat.DeserializeDictionary(File.ReadAllText(Path.Combine(installRoot, "desktop-install.json"), Encoding.UTF8));
            Assert.Equal("3", Convert.ToString(receipt201["format"]));
            Assert.Equal("2.0.1", Convert.ToString(receipt201["appVersion"]));
            Assert.Equal("app/2.0.1", Convert.ToString(receipt201["activeAppDir"]));
            Assert.Equal("app/2.0.0", Convert.ToString(receipt201["previousAppDir"]));
            Assert.Equal("v2.10.2", Convert.ToString(receipt201["activeTag"]));
            Assert.Equal("2.0.1", InstallRegistry.ReadDisplayVersion(testRegKey));
            Assert.Equal("{\"theme\":\"dark\"}", File.ReadAllText(settingsFile, Encoding.UTF8));
            Assert.Equal(settingsShaBefore, EngineManager.ComputeSha256(settingsFile));
            Assert.Equal(secretsShaBefore, EngineManager.ComputeSha256(secretsFile));
            Assert.Equal(jobsDbShaBefore, EngineManager.ComputeSha256(jobsDbFile));
            Assert.Equal("pdf-bytes", File.ReadAllText(Path.Combine(installRoot, "runtime", "versions", "v2.10.2", "pdf2zh", "pdf2zh_files", "doc.dual.pdf"), Encoding.UTF8));
            Assert.Equal("Committed", UpdateCoordinator.ReadState(installRoot).State);

            // Manual rollback v2.0.1 -> v2.0.0
            var mgr201 = new AppUpdateManager(installRoot, "2.0.1", "july0718/PDFMathTranslate-Desktop", baseUrl, allowLocalHttp: true);
            string prevVer;
            string prevDir = mgr201.GetPreviousBackupDir(out prevVer);
            Assert.NotNull(prevDir);
            using var rbProc = mgr201.LaunchUpdaterForRollback(prevDir, prevVer, 0, "--handshake-timeout 15 --reg-subkey \"" + testRegKey + "\"");
            Assert.True(rbProc.WaitForExit(30000));
            Assert.Equal(0, rbProc.ExitCode);

            var receiptRb = JsonCompat.DeserializeDictionary(File.ReadAllText(Path.Combine(installRoot, "desktop-install.json"), Encoding.UTF8));
            Assert.Equal("2.0.0", Convert.ToString(receiptRb["appVersion"]));
            Assert.Equal("app/2.0.0", Convert.ToString(receiptRb["activeAppDir"]));
            Assert.Equal("2.0.0", InstallRegistry.ReadDisplayVersion(testRegKey));
            Assert.Equal("RolledBack", UpdateCoordinator.ReadState(installRoot).State);
            // RE-05: settings.json, secrets.dat, jobs.db must be byte-for-byte identical after both update and rollback
            Assert.Equal(settingsShaBefore, EngineManager.ComputeSha256(settingsFile));
            Assert.Equal(secretsShaBefore, EngineManager.ComputeSha256(secretsFile));
            Assert.Equal(jobsDbShaBefore, EngineManager.ComputeSha256(jobsDbFile));
        }
        finally
        {
            stopCts.Cancel();
            try { listener.Stop(); } catch { }
        }

        // Production HKCU Uninstall key MUST be 100% unchanged!
        Assert.Equal(prodBefore, SnapshotProdUninstallKey());
    }

    [Fact]
    public void MIG_04_SelfBuilt_V130ToV200_BrokenHandshake_AutoRollbacksAndKeepsRuntime()
    {
        string prodBefore = SnapshotProdUninstallKey();
        string builtLauncher = FindBuiltBinary(Path.Combine("src", "Launcher", "bin", "Release", "net48", "PDFMathTranslate-Desktop.exe"));
        string builtUpdater = FindBuiltBinary(Path.Combine("src", "Updater", "bin", "Release", "net48", "PDFMathTranslate-Updater.exe"));

        // Seed simulated v1.3.0 install
        string installRoot = Path.Combine(_workDir, "mig04-v130");
        Directory.CreateDirectory(installRoot);
        CompileMockExe(Path.Combine(installRoot, "PDFMathTranslate-Desktop.exe"), "1.3.0", BuildMockAppCode("1.3.0", true));
        File.Copy(builtUpdater, Path.Combine(installRoot, "PDFMathTranslate-Updater.exe"), true);
        File.WriteAllText(Path.Combine(installRoot, "engine-manifest.json"), "{\"desktopAppVersion\":\"1.3.0\"}", new UTF8Encoding(false));
        File.WriteAllText(Path.Combine(installRoot, "desktop-install.json"),
            "{\"product\":\"PDFMathTranslate-Desktop\",\"format\":2,\"appVersion\":\"1.3.0\",\"activeTag\":\"v2.10.2\"}", new UTF8Encoding(false));

        // Build staged v2.0.0 with BROKEN PDFMathTranslate.App.exe (exits 99 without handshake)
        var (rtLocalDir, rtSpec) = CreateSyntheticRuntimeZips("mig04-rt", "https://builds.dotnet.microsoft.com");
        string stagingDir = Path.Combine(installRoot, "updates", "app", "staging", "v2.0.0", "extracted");
        WriteMinimalRequiredRootFiles(stagingDir, "2.0.0", builtLauncher, builtUpdater);
        CompileMockExe(Path.Combine(stagingDir, "app", "2.0.0", "PDFMathTranslate.App.exe"), "2.0.0", BuildMockAppCode("2.0.0", false));
        File.WriteAllText(Path.Combine(stagingDir, "engine-manifest.json"), BuildManifestJson("2.0.0", rtSpec), new UTF8Encoding(false));
        PackageManifest.WriteToDirectory(stagingDir, "2.0.0");

        // Run Updater from outside installRoot (like AppUpdateManager runner copy)
        string runnerExe = Path.Combine(_workDir, "runner-mig04.exe");
        File.Copy(builtUpdater, runnerExe, true);
        string args = "--install-root \"" + installRoot + "\" --staging-dir \"" + stagingDir + "\" --target-version 2.0.0 --from-version 1.3.0 --parent-pid 0 --handshake-timeout 8 --no-relaunch-on-rollback --skip-registry --local-runtime-dir \"" + rtLocalDir + "\"";
        using var p = Process.Start(new ProcessStartInfo(runnerExe, args) { UseShellExecute = false, CreateNoWindow = true })!;
        Assert.True(p.WaitForExit(30000));
        Assert.NotEqual(0, p.ExitCode);

        // Verify v1.3.0 restored + dotnet\ and app\2.0.0\ retained for fast retry
        Assert.Equal("1.3.0.0", FileVersionInfo.GetVersionInfo(Path.Combine(installRoot, "PDFMathTranslate-Desktop.exe")).FileVersion);
        var receipt = JsonCompat.DeserializeDictionary(File.ReadAllText(Path.Combine(installRoot, "desktop-install.json"), Encoding.UTF8));
        Assert.Equal("2", Convert.ToString(receipt["format"]));
        Assert.Equal("1.3.0", Convert.ToString(receipt["appVersion"]));
        Assert.Equal("RolledBack", UpdateCoordinator.ReadState(installRoot).State);
        Assert.True(RuntimeManager.IsRuntimeInstalled(installRoot, "10.0.15"));
        Assert.True(File.Exists(Path.Combine(installRoot, "app", "2.0.0", "PDFMathTranslate.App.exe")));
        Assert.Equal(prodBefore, SnapshotProdUninstallKey());
    }

    [Fact]
    public void MIG_03_SelfBuilt_PreparingRuntimeDownloadFailure_LeavesV130Untouched()
    {
        string prodBefore = SnapshotProdUninstallKey();
        string builtLauncher = FindBuiltBinary(Path.Combine("src", "Launcher", "bin", "Release", "net48", "PDFMathTranslate-Desktop.exe"));
        string builtUpdater = FindBuiltBinary(Path.Combine("src", "Updater", "bin", "Release", "net48", "PDFMathTranslate-Updater.exe"));

        string installRoot = Path.Combine(_workDir, "mig03-v130");
        Directory.CreateDirectory(installRoot);
        string origExePath = Path.Combine(installRoot, "PDFMathTranslate-Desktop.exe");
        CompileMockExe(origExePath, "1.3.0", BuildMockAppCode("1.3.0", true));
        string origExeHash = EngineManager.ComputeSha256(origExePath);
        File.Copy(builtUpdater, Path.Combine(installRoot, "PDFMathTranslate-Updater.exe"), true);
        File.WriteAllText(Path.Combine(installRoot, "engine-manifest.json"), "{\"desktopAppVersion\":\"1.3.0\"}", new UTF8Encoding(false));
        string origReceipt = "{\"product\":\"PDFMathTranslate-Desktop\",\"format\":2,\"appVersion\":\"1.3.0\",\"activeTag\":\"v2.10.2\"}";
        File.WriteAllText(Path.Combine(installRoot, "desktop-install.json"), origReceipt, new UTF8Encoding(false));

        // Unreachable closed port -> runtime download fails in Preparing phase
        var unreachableRt = new DotNetRuntimeSpec
        {
            Channel = "10.0",
            Version = "10.0.15",
            Packages = new List<RuntimePackageSpec>
            {
                new RuntimePackageSpec
                {
                    Name = "windowsdesktop-runtime-10.0.15-win-x64.zip",
                    Url = "http://127.0.0.1:1/unreachable.zip",
                    Sha512 = new string('a', 128),
                    SizeBytes = 100
                }
            }
        };
        string stagingDir = Path.Combine(installRoot, "updates", "app", "staging", "v2.0.0", "extracted");
        WriteMinimalRequiredRootFiles(stagingDir, "2.0.0", builtLauncher, builtUpdater);
        CompileMockExe(Path.Combine(stagingDir, "app", "2.0.0", "PDFMathTranslate.App.exe"), "2.0.0", BuildMockAppCode("2.0.0", true));
        File.WriteAllText(Path.Combine(stagingDir, "engine-manifest.json"), BuildManifestJson("2.0.0", unreachableRt), new UTF8Encoding(false));
        PackageManifest.WriteToDirectory(stagingDir, "2.0.0");

        string runnerExe = Path.Combine(_workDir, "runner-mig03.exe");
        File.Copy(builtUpdater, runnerExe, true);
        string args = "--install-root \"" + installRoot + "\" --staging-dir \"" + stagingDir + "\" --target-version 2.0.0 --from-version 1.3.0 --parent-pid 0 --no-relaunch-on-rollback --skip-registry --allow-local-http";
        using var p = Process.Start(new ProcessStartInfo(runnerExe, args) { UseShellExecute = false, CreateNoWindow = true })!;
        Assert.True(p.WaitForExit(30000));
        Assert.NotEqual(0, p.ExitCode);

        // Verify v1.3.0 root files were NEVER touched and state is Failed (PreparingFailed)
        Assert.Equal(origExeHash, EngineManager.ComputeSha256(origExePath));
        Assert.Equal(origReceipt, File.ReadAllText(Path.Combine(installRoot, "desktop-install.json"), Encoding.UTF8));
        Assert.False(Directory.Exists(Path.Combine(installRoot, "dotnet")));
        var st = UpdateCoordinator.ReadState(installRoot);
        Assert.Equal("Failed", st.State);
        Assert.Equal("PreparingFailed", st.Phase);
        Assert.Equal(prodBefore, SnapshotProdUninstallKey());
    }

    [Fact]
    public void MIG_06_SelfBuilt_ReplacingInterrupted_IndependentRecoverRestoresV130()
    {
        string prodBefore = SnapshotProdUninstallKey();
        string builtUpdater = FindBuiltBinary(Path.Combine("src", "Updater", "bin", "Release", "net48", "PDFMathTranslate-Updater.exe"));

        string installRoot = Path.Combine(_workDir, "mig06-recover");
        Directory.CreateDirectory(installRoot);
        File.Copy(builtUpdater, Path.Combine(installRoot, "PDFMathTranslate-Updater.exe"), true);
        File.WriteAllText(Path.Combine(installRoot, "desktop-install.json"),
            "{\"product\":\"PDFMathTranslate-Desktop\",\"format\":3,\"appVersion\":\"2.0.0\"}", new UTF8Encoding(false));
        File.WriteAllText(Path.Combine(installRoot, "engine-manifest.json"), "CORRUPTED", new UTF8Encoding(false));

        string backupDir = Path.Combine(installRoot, "backups", "app", "v1.3.0");
        Directory.CreateDirectory(backupDir);
        File.WriteAllText(Path.Combine(backupDir, "PDFMathTranslate-Desktop.exe"), "v130-original-exe", new UTF8Encoding(false));
        File.WriteAllText(Path.Combine(backupDir, "engine-manifest.json"), "{\"desktopAppVersion\":\"1.3.0\"}", new UTF8Encoding(false));
        File.WriteAllText(Path.Combine(backupDir, "desktop-install.json"),
            "{\"product\":\"PDFMathTranslate-Desktop\",\"format\":2,\"appVersion\":\"1.3.0\",\"activeTag\":\"v2.10.2\"}", new UTF8Encoding(false));

        UpdateCoordinator.WriteState(installRoot, new UpdateTransactionState
        {
            State = "Replacing",
            Phase = "CopyingAppFiles",
            FromVersion = "1.3.0",
            ToVersion = "2.0.0",
            BackupDir = backupDir
        });

        using var p = Process.Start(new ProcessStartInfo(Path.Combine(installRoot, "PDFMathTranslate-Updater.exe"),
            "--recover --install-root \"" + installRoot + "\" --parent-pid 0")
        { UseShellExecute = false, CreateNoWindow = true })!;
        Assert.True(p.WaitForExit(15000));
        Assert.Equal(0, p.ExitCode);

        Assert.Equal("v130-original-exe", File.ReadAllText(Path.Combine(installRoot, "PDFMathTranslate-Desktop.exe"), Encoding.UTF8));
        Assert.Contains("1.3.0", File.ReadAllText(Path.Combine(installRoot, "engine-manifest.json"), Encoding.UTF8), StringComparison.Ordinal);
        var receipt = JsonCompat.DeserializeDictionary(File.ReadAllText(Path.Combine(installRoot, "desktop-install.json"), Encoding.UTF8));
        Assert.Equal("2", Convert.ToString(receipt["format"]));
        Assert.Equal("1.3.0", Convert.ToString(receipt["appVersion"]));
        Assert.Equal("v2.10.2", Convert.ToString(receipt["activeTag"]));
        Assert.Equal("RolledBack", UpdateCoordinator.ReadState(installRoot).State);
        Assert.Equal(prodBefore, SnapshotProdUninstallKey());
    }

    [Fact]
    public void MIG_01_SelfBuilt_SuffixedTargetVersion_200Migtest1_BehaviorPinned()
    {
        string prodBefore = SnapshotProdUninstallKey();
        string testRegKey = @"Software\PDFMathTranslate-Desktop-MigSuffix-" + Guid.NewGuid().ToString("N").Substring(0, 8);
        _createdTestRegKeys.Add(testRegKey);

        string builtLauncher = FindBuiltBinary(Path.Combine("src", "Launcher", "bin", "Release", "net48", "PDFMathTranslate-Desktop.exe"));
        string builtUpdater = FindBuiltBinary(Path.Combine("src", "Updater", "bin", "Release", "net48", "PDFMathTranslate-Updater.exe"));

        // 1. Seed simulated v1.3.0 install
        string installRoot = Path.Combine(_workDir, "mig01-suffix");
        Directory.CreateDirectory(installRoot);
        CompileMockExe(Path.Combine(installRoot, "PDFMathTranslate-Desktop.exe"), "1.3.0", BuildMockAppCode("1.3.0", true));
        File.Copy(builtUpdater, Path.Combine(installRoot, "PDFMathTranslate-Updater.exe"), true);
        File.WriteAllText(Path.Combine(installRoot, "engine-manifest.json"), "{\"desktopAppVersion\":\"1.3.0\"}", new UTF8Encoding(false));
        File.WriteAllText(Path.Combine(installRoot, "desktop-install.json"),
            "{\"product\":\"PDFMathTranslate-Desktop\",\"format\":2,\"appVersion\":\"1.3.0\",\"activeTag\":\"v2.10.2\"}", new UTF8Encoding(false));

        // 2. Stage v2.0.0 package (engine-manifest desktopAppVersion=2.0.0, app\2.0.0\PDFMathTranslate.App.exe reporting OK|2.0.0)
        var (rtLocalDir, rtSpec) = CreateSyntheticRuntimeZips("mig01-suffix-rt", "https://builds.dotnet.microsoft.com");
        string stagingDir = Path.Combine(installRoot, "updates", "app", "staging", "v2.0.0-migtest.1", "extracted");
        WriteMinimalRequiredRootFiles(stagingDir, "2.0.0", builtLauncher, builtUpdater);
        CompileMockExe(Path.Combine(stagingDir, "app", "2.0.0", "PDFMathTranslate.App.exe"), "2.0.0", BuildMockAppCode("2.0.0", true));
        File.WriteAllText(Path.Combine(stagingDir, "engine-manifest.json"), BuildManifestJson("2.0.0", rtSpec), new UTF8Encoding(false));
        PackageManifest.WriteToDirectory(stagingDir, "2.0.0");

        // 3. Reproduce exact v1.3.0 handoff: --target-version "2.0.0-migtest.1" (NO suffix stripping, NO --verify-update-exit)
        string runnerExe = Path.Combine(_workDir, "runner-mig01-suffix.exe");
        File.Copy(builtUpdater, runnerExe, true);
        string args = "--install-root \"" + installRoot + "\" --staging-dir \"" + stagingDir + "\" --target-version \"2.0.0-migtest.1\" --from-version \"1.3.0\" --parent-pid 0 --handshake-timeout 30 --reg-subkey \"" + testRegKey + "\" --local-runtime-dir \"" + rtLocalDir + "\"";
        using var p = Process.Start(new ProcessStartInfo(runnerExe, args) { UseShellExecute = false, CreateNoWindow = true })!;
        Assert.True(p.WaitForExit(30000));
        Assert.Equal(0, p.ExitCode);

        // 4. Pin exact Updater behavior for suffixed --target-version:
        //    - Receipt preserves full target-version ("2.0.0-migtest.1") in appVersion while activeAppDir resolves to "app/2.0.0"
        //    - HKCU DisplayVersion records full target-version ("2.0.0-migtest.1")
        //    - Major migration backup marker (.migration-keep) protects backups\app\v1.3.0
        var receipt = JsonCompat.DeserializeDictionary(File.ReadAllText(Path.Combine(installRoot, "desktop-install.json"), Encoding.UTF8));
        Assert.Equal("3", Convert.ToString(receipt["format"]));
        Assert.Equal("2.0.0-migtest.1", Convert.ToString(receipt["appVersion"]));
        Assert.Equal("1.3.0", Convert.ToString(receipt["previousAppVersion"]));
        Assert.Equal("app/2.0.0", Convert.ToString(receipt["activeAppDir"]));
        Assert.Equal("v2.10.2", Convert.ToString(receipt["activeTag"]));
        Assert.Equal("2.0.0-migtest.1", InstallRegistry.ReadDisplayVersion(testRegKey));
        Assert.True(File.Exists(Path.Combine(installRoot, "backups", "app", "v1.3.0", ".migration-keep")));
        Assert.Equal("Committed", UpdateCoordinator.ReadState(installRoot).State);
        Assert.Equal(prodBefore, SnapshotProdUninstallKey());
    }

    [Fact]
    public void MIG_01_V130TrailingBackslashArgs_ParsedAndCommittedCleanly()
    {
        string prodBefore = SnapshotProdUninstallKey();
        string testRegKey = @"Software\PDFMathTranslate-Desktop-MigSlash-" + Guid.NewGuid().ToString("N").Substring(0, 8);
        _createdTestRegKeys.Add(testRegKey);

        string builtLauncher = FindBuiltBinary(Path.Combine("src", "Launcher", "bin", "Release", "net48", "PDFMathTranslate-Desktop.exe"));
        string builtUpdater = FindBuiltBinary(Path.Combine("src", "Updater", "bin", "Release", "net48", "PDFMathTranslate-Updater.exe"));

        string installRoot = Path.Combine(_workDir, "mig01-slash");
        Directory.CreateDirectory(installRoot);
        CompileMockExe(Path.Combine(installRoot, "PDFMathTranslate-Desktop.exe"), "1.3.0", BuildMockAppCode("1.3.0", true));
        File.Copy(builtUpdater, Path.Combine(installRoot, "PDFMathTranslate-Updater.exe"), true);
        File.WriteAllText(Path.Combine(installRoot, "engine-manifest.json"), "{\"desktopAppVersion\":\"1.3.0\"}", new UTF8Encoding(false));
        File.WriteAllText(Path.Combine(installRoot, "desktop-install.json"),
            "{\"product\":\"PDFMathTranslate-Desktop\",\"format\":2,\"appVersion\":\"1.3.0\",\"activeTag\":\"v2.10.2\"}", new UTF8Encoding(false));

        var (rtLocalDir, rtSpec) = CreateSyntheticRuntimeZips("mig01-slash-rt", "https://builds.dotnet.microsoft.com");
        string stagingDir = Path.Combine(installRoot, "updates", "app", "staging", "v-slash", "extracted");
        WriteMinimalRequiredRootFiles(stagingDir, "2.0.0", builtLauncher, builtUpdater);
        CompileMockExe(Path.Combine(stagingDir, "app", "2.0.0", "PDFMathTranslate.App.exe"), "2.0.0", BuildMockAppCode("2.0.0", true));
        File.WriteAllText(Path.Combine(stagingDir, "engine-manifest.json"), BuildManifestJson("2.0.0", rtSpec), new UTF8Encoding(false));
        PackageManifest.WriteToDirectory(stagingDir, "2.0.0");

        // Reproduce v1.3.0's EXACT trailing-backslash quoting bug: --install-root "<root>\"
        string runnerExe = Path.Combine(_workDir, "runner-mig01-slash.exe");
        File.Copy(builtUpdater, runnerExe, true);
        string rootWithTrailingSlash = installRoot.TrimEnd('\\') + "\\";
        string args = "--install-root \"" + rootWithTrailingSlash + "\" --staging-dir \"" + stagingDir + "\" --target-version \"2.0.0-migtest.1\" --from-version \"1.3.0\" --parent-pid 0 --handshake-timeout 30 --reg-subkey \"" + testRegKey + "\" --local-runtime-dir \"" + rtLocalDir + "\"";
        using var p = Process.Start(new ProcessStartInfo(runnerExe, args) { UseShellExecute = false, CreateNoWindow = true })!;
        Assert.True(p.WaitForExit(30000));
        Assert.Equal(0, p.ExitCode);

        string appUpdateLog = File.ReadAllText(Path.Combine(installRoot, "logs", "app-updates.log"), Encoding.UTF8);
        Assert.Contains("Updater 진입:", appUpdateLog, StringComparison.Ordinal);
        Assert.Contains("recoveredTrailingSlash=True", appUpdateLog, StringComparison.Ordinal);
        Assert.Equal("Committed", UpdateCoordinator.ReadState(installRoot).State);
        Assert.Equal("2.0.0-migtest.1", InstallRegistry.ReadDisplayVersion(testRegKey));
        Assert.Equal(prodBefore, SnapshotProdUninstallKey());
    }

    [Fact]
    public void MIG_01_LiveParentProcess_WaitsThenFailsSafelyOrSucceedsOnExit()
    {
        string prodBefore = SnapshotProdUninstallKey();
        string builtLauncher = FindBuiltBinary(Path.Combine("src", "Launcher", "bin", "Release", "net48", "PDFMathTranslate-Desktop.exe"));
        string builtUpdater = FindBuiltBinary(Path.Combine("src", "Updater", "bin", "Release", "net48", "PDFMathTranslate-Updater.exe"));

        // Compile a tiny sleeper helper simulating a live v1.3.0 process (e.g., stuck on modal NRE dialog)
        string sleeperExe = Path.Combine(_workDir, "MockLiveParent.exe");
        CompileMockExe(sleeperExe, "1.3.0", @"
class LiveParent {
    static int Main(string[] args) {
        int ms = args.Length > 0 ? int.Parse(args[0]) : 15000;
        System.Threading.Thread.Sleep(ms);
        return 0;
    }
}");

        // --- Sub-case A: parent stays alive past --wait-parent-timeout 3 -> fails safely with explicit logs & untouched root ---
        string installRootA = Path.Combine(_workDir, "live-parent-timeout");
        Directory.CreateDirectory(installRootA);
        string origExeA = Path.Combine(installRootA, "PDFMathTranslate-Desktop.exe");
        CompileMockExe(origExeA, "1.3.0", BuildMockAppCode("1.3.0", true));
        string origHashA = EngineManager.ComputeSha256(origExeA);
        File.Copy(builtUpdater, Path.Combine(installRootA, "PDFMathTranslate-Updater.exe"), true);
        File.WriteAllText(Path.Combine(installRootA, "engine-manifest.json"), "{\"desktopAppVersion\":\"1.3.0\"}", new UTF8Encoding(false));
        string origReceiptA = "{\"product\":\"PDFMathTranslate-Desktop\",\"format\":2,\"appVersion\":\"1.3.0\",\"activeTag\":\"v2.10.2\"}";
        File.WriteAllText(Path.Combine(installRootA, "desktop-install.json"), origReceiptA, new UTF8Encoding(false));

        var (rtLocalDir, rtSpec) = CreateSyntheticRuntimeZips("live-parent-rt", "https://builds.dotnet.microsoft.com");
        string stagingA = Path.Combine(installRootA, "updates", "app", "staging", "v-liveA", "extracted");
        WriteMinimalRequiredRootFiles(stagingA, "2.0.0", builtLauncher, builtUpdater);
        CompileMockExe(Path.Combine(stagingA, "app", "2.0.0", "PDFMathTranslate.App.exe"), "2.0.0", BuildMockAppCode("2.0.0", true));
        File.WriteAllText(Path.Combine(stagingA, "engine-manifest.json"), BuildManifestJson("2.0.0", rtSpec), new UTF8Encoding(false));
        PackageManifest.WriteToDirectory(stagingA, "2.0.0");

        string runnerExe = Path.Combine(_workDir, "runner-liveparent.exe");
        File.Copy(builtUpdater, runnerExe, true);

        using (var liveParent = Process.Start(new ProcessStartInfo(sleeperExe, "20000") { UseShellExecute = false, CreateNoWindow = true })!)
        {
            try
            {
                var sw = Stopwatch.StartNew();
                string argsA = "--install-root \"" + installRootA + "\" --staging-dir \"" + stagingA + "\" --target-version \"2.0.0-migtest.1\" --from-version \"1.3.0\" --parent-pid " + liveParent.Id + " --wait-parent-timeout 3 --no-relaunch-on-rollback --skip-registry --local-runtime-dir \"" + rtLocalDir + "\"";
                using var pA = Process.Start(new ProcessStartInfo(runnerExe, argsA) { UseShellExecute = false, CreateNoWindow = true })!;
                Assert.True(pA.WaitForExit(20000));
                sw.Stop();

                Assert.NotEqual(0, pA.ExitCode);
                Assert.True(sw.ElapsedMilliseconds >= 2500, "Updater must wait for parent timeout rather than vanishing immediately");
                Assert.Equal(origHashA, EngineManager.ComputeSha256(origExeA));
                Assert.Equal(origReceiptA, File.ReadAllText(Path.Combine(installRootA, "desktop-install.json"), Encoding.UTF8));

                var stateA = UpdateCoordinator.ReadState(installRootA);
                Assert.Equal("Failed", stateA.State);
                Assert.Equal("ParentExitTimeout", stateA.Phase);

                string logA = File.ReadAllText(Path.Combine(installRootA, "logs", "app-updates.log"), Encoding.UTF8);
                Assert.Contains("Updater 진입:", logA, StringComparison.Ordinal);
                Assert.Contains("parentPid=" + liveParent.Id, logA, StringComparison.Ordinal);
                Assert.Contains("Updater 오류:", logA, StringComparison.Ordinal);
            }
            finally
            {
                try { if (!liveParent.HasExited) liveParent.Kill(); } catch { }
            }
        }

        // --- Sub-case B: parent stays alive briefly (1.5s) then exits -> Updater waits and commits cleanly ---
        using (var shortParent = Process.Start(new ProcessStartInfo(sleeperExe, "1500") { UseShellExecute = false, CreateNoWindow = true })!)
        {
            string argsB = "--install-root \"" + installRootA + "\" --staging-dir \"" + stagingA + "\" --target-version \"2.0.0-migtest.1\" --from-version \"1.3.0\" --parent-pid " + shortParent.Id + " --wait-parent-timeout 15 --skip-registry --local-runtime-dir \"" + rtLocalDir + "\"";
            using var pB = Process.Start(new ProcessStartInfo(runnerExe, argsB) { UseShellExecute = false, CreateNoWindow = true })!;
            Assert.True(pB.WaitForExit(30000));
            Assert.Equal(0, pB.ExitCode);
            Assert.Equal("Committed", UpdateCoordinator.ReadState(installRootA).State);
        }

        Assert.Equal(prodBefore, SnapshotProdUninstallKey());
    }

    [Fact]
    public void Updater_InvalidInstallRoot_WritesDiagnosticFallbackLogInTemp()
    {
        string builtUpdater = FindBuiltBinary(Path.Combine("src", "Updater", "bin", "Release", "net48", "PDFMathTranslate-Updater.exe"));
        string fakeRoot = Path.Combine(_workDir, "nonexistent-install-root");

        using var p = Process.Start(new ProcessStartInfo(builtUpdater, "--install-root \"" + fakeRoot + "\" --parent-pid 0")
        {
            UseShellExecute = false,
            CreateNoWindow = true
        })!;
        int pid = p.Id;
        Assert.True(p.WaitForExit(15000));
        Assert.Equal(2, p.ExitCode);

        string fallbackLog = Path.Combine(Path.GetTempPath(), "pmt-updater-" + pid + ".log");
        try
        {
            Assert.True(File.Exists(fallbackLog), "Expected fallback temp log: " + fallbackLog);
            string text = File.ReadAllText(fallbackLog, Encoding.UTF8);
            Assert.Contains("Updater 진입:", text, StringComparison.Ordinal);
            Assert.Contains("설치 경로 검증 실패", text, StringComparison.Ordinal);
        }
        finally
        {
            try { if (File.Exists(fallbackLog)) File.Delete(fallbackLog); } catch { }
        }
    }

    [Fact]
    public void MIG_01_DesktopLaunchedDuringPreparing_PreReplacingGateWaitsOrFailsSafely()
    {
        string prodBefore = SnapshotProdUninstallKey();
        string builtLauncher = FindBuiltBinary(Path.Combine("src", "Launcher", "bin", "Release", "net48", "PDFMathTranslate-Desktop.exe"));
        string builtUpdater = FindBuiltBinary(Path.Combine("src", "Updater", "bin", "Release", "net48", "PDFMathTranslate-Updater.exe"));

        // Mock installed Desktop EXE that holds a read-only FileShare.Read lock on Microsoft.Web.WebView2.Core.dll
        // for the specified duration (reproducing PID 11236 starting during Preparing runtime download).
        const string lockingDesktopSrc = @"
class LockingDesktop {
    static int Main(string[] args) {
        int holdMs = args.Length > 0 ? int.Parse(args[0]) : 1500;
        string dll = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, ""Microsoft.Web.WebView2.Core.dll"");
        using (var fs = new FileStream(dll, FileMode.Open, FileAccess.Read, FileShare.Read)) {
            System.Threading.Thread.Sleep(holdMs);
        }
        return 0;
    }
}";

        void RunScenario(string name, int holdMs, int waitTimeoutSec, bool expectSuccess)
        {
            string installRoot = Path.Combine(_workDir, name);
            Directory.CreateDirectory(installRoot);
            string origExe = Path.Combine(installRoot, "PDFMathTranslate-Desktop.exe");
            CompileMockExe(origExe, "1.3.0", lockingDesktopSrc);
            string origExeHash = EngineManager.ComputeSha256(origExe);
            File.Copy(builtUpdater, Path.Combine(installRoot, "PDFMathTranslate-Updater.exe"), true);
            File.WriteAllText(Path.Combine(installRoot, "Microsoft.Web.WebView2.Core.dll"), "v130-webview2-core", new UTF8Encoding(false));
            File.WriteAllText(Path.Combine(installRoot, "engine-manifest.json"), "{\"desktopAppVersion\":\"1.3.0\"}", new UTF8Encoding(false));
            string origReceipt = "{\"product\":\"PDFMathTranslate-Desktop\",\"format\":2,\"appVersion\":\"1.3.0\",\"activeTag\":\"v2.10.2\"}";
            File.WriteAllText(Path.Combine(installRoot, "desktop-install.json"), origReceipt, new UTF8Encoding(false));

            int port = GetFreePort();
            string baseUrl = "http://127.0.0.1:" + port;
            var (rtDir, rtSpec) = CreateSyntheticRuntimeZips(name + "-rt", baseUrl);

            string stagingDir = Path.Combine(installRoot, "updates", "app", "staging", "v-" + name, "extracted");
            WriteMinimalRequiredRootFiles(stagingDir, "2.0.0", builtLauncher, builtUpdater);
            // Make staged WebView2 DLL DIFFERENT from v1.3.0 so overwrite actually runs if gate did not protect it!
            File.WriteAllText(Path.Combine(stagingDir, "Microsoft.Web.WebView2.Core.dll"), "v200-webview2-core-new", new UTF8Encoding(false));
            CompileMockExe(Path.Combine(stagingDir, "app", "2.0.0", "PDFMathTranslate.App.exe"), "2.0.0", BuildMockAppCode("2.0.0", true));
            File.WriteAllText(Path.Combine(stagingDir, "engine-manifest.json"), BuildManifestJson("2.0.0", rtSpec), new UTF8Encoding(false));
            PackageManifest.WriteToDirectory(stagingDir, "2.0.0");

            string runnerExe = Path.Combine(_workDir, "runner-" + name + ".exe");
            File.Copy(builtUpdater, runnerExe, true);

            Process? spawnedDuringPreparing = null;
            int spawnedFlag = 0;

            using var listener = new HttpListener();
            listener.Prefixes.Add(baseUrl + "/");
            listener.Start();
            var serverThread = new Thread(() =>
            {
                while (listener.IsListening)
                {
                    HttpListenerContext ctx;
                    try { ctx = listener.GetContext(); }
                    catch { break; }

                    string path = ctx.Request.Url!.AbsolutePath;
                    string file = path.EndsWith("desk.zip", StringComparison.OrdinalIgnoreCase)
                        ? Path.Combine(rtDir, "windowsdesktop-runtime-10.0.15-win-x64.zip")
                        : Path.Combine(rtDir, "dotnet-runtime-10.0.15-win-x64.zip");

                    // Spawn installed Desktop process mid-Preparing right before serving core.zip
                    if (path.EndsWith("core.zip", StringComparison.OrdinalIgnoreCase) && Interlocked.Exchange(ref spawnedFlag, 1) == 0)
                    {
                        spawnedDuringPreparing = Process.Start(new ProcessStartInfo(origExe, holdMs.ToString())
                        {
                            UseShellExecute = false,
                            CreateNoWindow = true,
                            WorkingDirectory = installRoot
                        });
                        Thread.Sleep(250); // Ensure child opened Microsoft.Web.WebView2.Core.dll
                    }

                    byte[] bytes = File.ReadAllBytes(file);
                    ctx.Response.ContentLength64 = bytes.Length;
                    ctx.Response.OutputStream.Write(bytes, 0, bytes.Length);
                    ctx.Response.Close();
                }
            }) { IsBackground = true };
            serverThread.Start();

            try
            {
                string args = "--install-root \"" + installRoot + "\" --staging-dir \"" + stagingDir + "\" --target-version \"2.0.0-migtest.3\" --from-version \"1.3.0\" --parent-pid 0 --wait-parent-timeout " + waitTimeoutSec + " --no-relaunch-on-rollback --skip-registry --allow-local-http";
                using var p = Process.Start(new ProcessStartInfo(runnerExe, args) { UseShellExecute = false, CreateNoWindow = true })!;
                Assert.True(p.WaitForExit(45000));

                string log = File.ReadAllText(Path.Combine(installRoot, "logs", "app-updates.log"), Encoding.UTF8);
                Assert.Contains("파일 교체 직전", log, StringComparison.Ordinal);
                Assert.NotNull(spawnedDuringPreparing);
                Assert.Contains("PID=" + spawnedDuringPreparing!.Id, log, StringComparison.Ordinal);

                if (expectSuccess)
                {
                    Assert.Equal(0, p.ExitCode);
                    Assert.Equal("Committed", UpdateCoordinator.ReadState(installRoot).State);
                    Assert.Equal("v200-webview2-core-new", File.ReadAllText(Path.Combine(installRoot, "Microsoft.Web.WebView2.Core.dll"), Encoding.UTF8));
                }
                else
                {
                    Assert.NotEqual(0, p.ExitCode);
                    var st = UpdateCoordinator.ReadState(installRoot);
                    Assert.Equal("Failed", st.State);
                    Assert.Equal("ParentExitTimeout", st.Phase);
                    Assert.Equal(origExeHash, EngineManager.ComputeSha256(origExe));
                    Assert.Equal(origReceipt, File.ReadAllText(Path.Combine(installRoot, "desktop-install.json"), Encoding.UTF8));
                }
            }
            finally
            {
                try { listener.Stop(); } catch { }
                try { if (spawnedDuringPreparing != null && !spawnedDuringPreparing.HasExited) spawnedDuringPreparing.Kill(); } catch { }
                spawnedDuringPreparing?.Dispose();
            }
        }

        // Sub-case A: Desktop starts during Preparing and exits in 1.5s -> pre-Replacing gate waits & commits cleanly
        RunScenario("prep-race-wait-ok", holdMs: 1500, waitTimeoutSec: 15, expectSuccess: true);
        // Sub-case B: Desktop starts during Preparing and stays alive past timeout -> fails safely BEFORE Replacing
        RunScenario("prep-race-timeout", holdMs: 20000, waitTimeoutSec: 3, expectSuccess: false);

        Assert.Equal(prodBefore, SnapshotProdUninstallKey());
    }

    [Fact]
    public void MIG_01_IdenticalWebView2DllLockedReadOnly_SkippedSafelyWhenSha256Matches()
    {
        string prodBefore = SnapshotProdUninstallKey();
        string builtLauncher = FindBuiltBinary(Path.Combine("src", "Launcher", "bin", "Release", "net48", "PDFMathTranslate-Desktop.exe"));
        string builtUpdater = FindBuiltBinary(Path.Combine("src", "Updater", "bin", "Release", "net48", "PDFMathTranslate-Updater.exe"));

        string installRoot = Path.Combine(_workDir, "identical-dll-lock");
        Directory.CreateDirectory(installRoot);
        CompileMockExe(Path.Combine(installRoot, "PDFMathTranslate-Desktop.exe"), "1.3.0", BuildMockAppCode("1.3.0", true));
        File.Copy(builtUpdater, Path.Combine(installRoot, "PDFMathTranslate-Updater.exe"), true);
        const string sharedDllPayload = "identical-webview2-core-binary-content";
        string destDll = Path.Combine(installRoot, "Microsoft.Web.WebView2.Core.dll");
        File.WriteAllText(destDll, sharedDllPayload, new UTF8Encoding(false));
        File.WriteAllText(Path.Combine(installRoot, "engine-manifest.json"), "{\"desktopAppVersion\":\"1.3.0\"}", new UTF8Encoding(false));
        File.WriteAllText(Path.Combine(installRoot, "desktop-install.json"),
            "{\"product\":\"PDFMathTranslate-Desktop\",\"format\":2,\"appVersion\":\"1.3.0\",\"activeTag\":\"v2.10.2\"}", new UTF8Encoding(false));

        var (rtLocalDir, rtSpec) = CreateSyntheticRuntimeZips("identical-dll-rt", "https://builds.dotnet.microsoft.com");
        string stagingDir = Path.Combine(installRoot, "updates", "app", "staging", "v-identical", "extracted");
        WriteMinimalRequiredRootFiles(stagingDir, "2.0.0", builtLauncher, builtUpdater);
        File.WriteAllText(Path.Combine(stagingDir, "Microsoft.Web.WebView2.Core.dll"), sharedDllPayload, new UTF8Encoding(false));
        CompileMockExe(Path.Combine(stagingDir, "app", "2.0.0", "PDFMathTranslate.App.exe"), "2.0.0", BuildMockAppCode("2.0.0", true));
        File.WriteAllText(Path.Combine(stagingDir, "engine-manifest.json"), BuildManifestJson("2.0.0", rtSpec), new UTF8Encoding(false));
        PackageManifest.WriteToDirectory(stagingDir, "2.0.0");

        string runnerExe = Path.Combine(_workDir, "runner-identical-dll.exe");
        File.Copy(builtUpdater, runnerExe, true);

        // Hold an external read-only handle (FileShare.Read) on Microsoft.Web.WebView2.Core.dll during the entire update
        using (var readLock = new FileStream(destDll, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            string args = "--install-root \"" + installRoot + "\" --staging-dir \"" + stagingDir + "\" --target-version \"2.0.0-migtest.3\" --from-version \"1.3.0\" --parent-pid 0 --handshake-timeout 30 --skip-registry --local-runtime-dir \"" + rtLocalDir + "\"";
            using var p = Process.Start(new ProcessStartInfo(runnerExe, args) { UseShellExecute = false, CreateNoWindow = true })!;
            Assert.True(p.WaitForExit(30000));
            Assert.Equal(0, p.ExitCode);
        }

        string log = File.ReadAllText(Path.Combine(installRoot, "logs", "app-updates.log"), Encoding.UTF8);
        Assert.Contains("동일 루트 파일 유지(SHA-256 일치): Microsoft.Web.WebView2.Core.dll", log, StringComparison.Ordinal);
        Assert.Equal("Committed", UpdateCoordinator.ReadState(installRoot).State);
        Assert.Equal(prodBefore, SnapshotProdUninstallKey());
    }

    [Fact]
    public void MIG_01_V130DisposeNullRefDialog_DismissedCleanlyAndOtherDialogsPreserved()
    {
        string prodBefore = SnapshotProdUninstallKey();
        string builtLauncher = FindBuiltBinary(Path.Combine("src", "Launcher", "bin", "Release", "net48", "PDFMathTranslate-Desktop.exe"));
        string builtUpdater = FindBuiltBinary(Path.Combine("src", "Updater", "bin", "Release", "net48", "PDFMathTranslate-Updater.exe"));

        // Mock v1.3.0 parent stuck in Desktop.cs:64 catch block MessageBox AFTER DesktopWindow already closed.
        // Includes a 15-second hard self-exit safety guard so CI can never hang.
        const string mockMsgBoxSrc = @"
class MockV130ExitDialog {
    [STAThread]
    static int Main(string[] args) {
        string text = args.Length > 0 ? args[0] : ""Object reference not set to an instance of an object."";
        var watchdog = new System.Threading.Thread(() => { System.Threading.Thread.Sleep(15000); Environment.Exit(0); }) { IsBackground = true };
        watchdog.Start();
        System.Windows.Forms.MessageBox.Show(text, ""PDFMathTranslate Desktop"", System.Windows.Forms.MessageBoxButtons.OK, System.Windows.Forms.MessageBoxIcon.Error);
        return 0;
    }
}";

        string SetupRoot(string folder, out string stagingDir, out string rtLocalDir)
        {
            string root = Path.Combine(_workDir, folder);
            Directory.CreateDirectory(root);
            CompileMockExe(Path.Combine(root, "PDFMathTranslate-Desktop.exe"), "1.3.0", mockMsgBoxSrc, "/r:System.Windows.Forms.dll");
            File.Copy(builtUpdater, Path.Combine(root, "PDFMathTranslate-Updater.exe"), true);
            File.WriteAllText(Path.Combine(root, "engine-manifest.json"), "{\"desktopAppVersion\":\"1.3.0\"}", new UTF8Encoding(false));
            File.WriteAllText(Path.Combine(root, "desktop-install.json"),
                "{\"product\":\"PDFMathTranslate-Desktop\",\"format\":2,\"appVersion\":\"1.3.0\",\"activeTag\":\"v2.10.2\"}", new UTF8Encoding(false));

            DotNetRuntimeSpec rtSpec;
            (rtLocalDir, rtSpec) = CreateSyntheticRuntimeZips(folder + "-rt", "https://builds.dotnet.microsoft.com");
            stagingDir = Path.Combine(root, "updates", "app", "staging", "v-" + folder, "extracted");
            WriteMinimalRequiredRootFiles(stagingDir, "2.0.0", builtLauncher, builtUpdater);
            CompileMockExe(Path.Combine(stagingDir, "app", "2.0.0", "PDFMathTranslate.App.exe"), "2.0.0", BuildMockAppCode("2.0.0", true));
            File.WriteAllText(Path.Combine(stagingDir, "engine-manifest.json"), BuildManifestJson("2.0.0", rtSpec), new UTF8Encoding(false));
            PackageManifest.WriteToDirectory(stagingDir, "2.0.0");
            return root;
        }

        string runnerExe = Path.Combine(_workDir, "runner-v130-nre.exe");
        File.Copy(builtUpdater, runnerExe, true);

        // Sub-case A: Exact known v1.3.0 Desktop.cs:506 NullReferenceException dialog -> Updater dismisses via IDOK and commits!
        string rootA = SetupRoot("v130-nre-dismiss", out string stagingA, out string rtA);
        using (var parentA = Process.Start(new ProcessStartInfo(
            Path.Combine(rootA, "PDFMathTranslate-Desktop.exe"),
            "\"Object reference not set to an instance of an object.\"")
        { UseShellExecute = false, WorkingDirectory = rootA })!)
        {
            try
            {
                Thread.Sleep(400);
                var sw = Stopwatch.StartNew();
                string argsA = "--install-root \"" + rootA + "\" --staging-dir \"" + stagingA + "\" --target-version \"2.0.0-migtest.3\" --from-version \"1.3.0\" --parent-pid " + parentA.Id + " --wait-parent-timeout 12 --skip-registry --local-runtime-dir \"" + rtA + "\"";
                using var uA = Process.Start(new ProcessStartInfo(runnerExe, argsA) { UseShellExecute = false, CreateNoWindow = true })!;
                Assert.True(uA.WaitForExit(30000));
                sw.Stop();

                Assert.Equal(0, uA.ExitCode);
                Assert.True(parentA.HasExited, "v1.3.0 parent should have exited cleanly after IDOK dismissal");
                Assert.True(sw.ElapsedMilliseconds < 11000, "Dialog should be dismissed cleanly by Updater well before watchdog");
                Assert.Equal("Committed", UpdateCoordinator.ReadState(rootA).State);
                string logA = File.ReadAllText(Path.Combine(rootA, "logs", "app-updates.log"), Encoding.UTF8);
                Assert.Contains("v1.3.0 종료 중 알려진 Dispose(NullReferenceException) 오류 대화상자 감지", logA, StringComparison.Ordinal);
            }
            finally
            {
                try { if (!parentA.HasExited) parentA.Kill(); } catch { }
            }
        }

        // Sub-case B: Unrelated dialog text -> Updater MUST NOT dismiss it and must fail safely with ParentExitTimeout
        string rootB = SetupRoot("v130-other-dialog", out string stagingB, out string rtB);
        using (var parentB = Process.Start(new ProcessStartInfo(
            Path.Combine(rootB, "PDFMathTranslate-Desktop.exe"),
            "\"Unrelated user confirmation prompt\"")
        { UseShellExecute = false, WorkingDirectory = rootB })!)
        {
            try
            {
                Thread.Sleep(400);
                string argsB = "--install-root \"" + rootB + "\" --staging-dir \"" + stagingB + "\" --target-version \"2.0.0-migtest.3\" --from-version \"1.3.0\" --parent-pid " + parentB.Id + " --wait-parent-timeout 3 --no-relaunch-on-rollback --skip-registry --local-runtime-dir \"" + rtB + "\"";
                using var uB = Process.Start(new ProcessStartInfo(runnerExe, argsB) { UseShellExecute = false, CreateNoWindow = true })!;
                Assert.True(uB.WaitForExit(20000));

                Assert.NotEqual(0, uB.ExitCode);
                var stB = UpdateCoordinator.ReadState(rootB);
                Assert.Equal("Failed", stB.State);
                Assert.Equal("ParentExitTimeout", stB.Phase);
                string logB = File.ReadAllText(Path.Combine(rootB, "logs", "app-updates.log"), Encoding.UTF8);
                Assert.DoesNotContain("알려진 Dispose(NullReferenceException) 오류 대화상자 감지", logB, StringComparison.Ordinal);
            }
            finally
            {
                try { if (!parentB.HasExited) parentB.Kill(); } catch { }
            }
        }

        Assert.Equal(prodBefore, SnapshotProdUninstallKey());
    }
}
