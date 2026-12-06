using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using Xunit;

namespace PDFMathTranslate.Lifecycle.Tests;

public sealed class RuntimeManagerTests : IDisposable
{
    private readonly string _workDir;

    public RuntimeManagerTests()
    {
        _workDir = Path.Combine(Path.GetTempPath(), "pmt-rt-test-" + Guid.NewGuid().ToString("N").Substring(0, 8));
        Directory.CreateDirectory(_workDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_workDir))
        {
            try { Directory.Delete(_workDir, true); } catch { }
        }
    }

    private static int GetFreePort()
    {
        var tcp = new TcpListener(IPAddress.Loopback, 0);
        tcp.Start();
        try
        {
            return ((IPEndPoint)tcp.LocalEndpoint).Port;
        }
        finally
        {
            tcp.Stop();
        }
    }

    private static string? TryFindDevDownloadsDir()
    {
        string? cur = AppContext.BaseDirectory;
        for (int i = 0; i < 8 && !string.IsNullOrEmpty(cur); i++)
        {
            string candidate = Path.Combine(cur, ".devenv", "downloads");
            if (File.Exists(Path.Combine(candidate, "windowsdesktop-runtime-10.0.15-win-x64.zip")) &&
                File.Exists(Path.Combine(candidate, "dotnet-runtime-10.0.15-win-x64.zip")))
            {
                return candidate;
            }
            cur = Path.GetDirectoryName(cur);
        }
        return null;
    }

    private (string DesktopZip, string CoreZip, DotNetRuntimeSpec Spec) PrepareRuntimeZips(string baseUrl)
    {
        string? devDownloads = TryFindDevDownloadsDir();
        if (devDownloads != null)
        {
            string deskZip = Path.Combine(devDownloads, "windowsdesktop-runtime-10.0.15-win-x64.zip");
            string coreZip = Path.Combine(devDownloads, "dotnet-runtime-10.0.15-win-x64.zip");
            DotNetRuntimeSpec defaultSpec = RuntimeManager.CreateDefaultSpec();
            var spec = new DotNetRuntimeSpec
            {
                Channel = defaultSpec.Channel,
                Version = defaultSpec.Version,
                Packages = new List<RuntimePackageSpec>
                {
                    new RuntimePackageSpec
                    {
                        Name = defaultSpec.Packages[0].Name,
                        Url = baseUrl + "/desktop.zip",
                        Sha512 = defaultSpec.Packages[0].Sha512,
                        SizeBytes = defaultSpec.Packages[0].SizeBytes
                    },
                    new RuntimePackageSpec
                    {
                        Name = defaultSpec.Packages[1].Name,
                        Url = baseUrl + "/core.zip",
                        Sha512 = defaultSpec.Packages[1].Sha512,
                        SizeBytes = defaultSpec.Packages[1].SizeBytes
                    }
                }
            };
            return (deskZip, coreZip, spec);
        }

        // CI / clean checkout fallback: synthesize valid minimal runtime ZIPs with real SHA-512 hashes
        string synthDir = Path.Combine(_workDir, "synth-zips");
        Directory.CreateDirectory(synthDir);
        string synthDesk = Path.Combine(synthDir, "windowsdesktop-runtime-10.0.15-win-x64.zip");
        string synthCore = Path.Combine(synthDir, "dotnet-runtime-10.0.15-win-x64.zip");

        using (var z = ZipFile.Open(synthDesk, ZipArchiveMode.Create))
        {
            WriteZipEntry(z, "shared/Microsoft.WindowsDesktop.App/10.0.15/PresentationFramework.dll", "mock-wpf");
            WriteZipEntry(z, "LICENSE.txt", "MIT");
        }
        using (var z = ZipFile.Open(synthCore, ZipArchiveMode.Create))
        {
            WriteZipEntry(z, "host/fxr/10.0.15/hostfxr.dll", "mock-hostfxr");
            WriteZipEntry(z, "shared/Microsoft.NETCore.App/10.0.15/coreclr.dll", "mock-coreclr");
            WriteZipEntry(z, "LICENSE.txt", "MIT");
        }

        var synthSpec = new DotNetRuntimeSpec
        {
            Channel = "10.0",
            Version = "10.0.15",
            Packages = new List<RuntimePackageSpec>
            {
                new RuntimePackageSpec
                {
                    Name = "windowsdesktop-runtime-10.0.15-win-x64.zip",
                    Url = baseUrl + "/desktop.zip",
                    Sha512 = RuntimeManager.ComputeSha512Lower(synthDesk),
                    SizeBytes = new FileInfo(synthDesk).Length
                },
                new RuntimePackageSpec
                {
                    Name = "dotnet-runtime-10.0.15-win-x64.zip",
                    Url = baseUrl + "/core.zip",
                    Sha512 = RuntimeManager.ComputeSha512Lower(synthCore),
                    SizeBytes = new FileInfo(synthCore).Length
                }
            }
        };
        return (synthDesk, synthCore, synthSpec);
    }

    private static void WriteZipEntry(ZipArchive archive, string entryPath, string text)
    {
        ZipArchiveEntry entry = archive.CreateEntry(entryPath);
        using Stream s = entry.Open();
        byte[] bytes = Encoding.UTF8.GetBytes(text);
        s.Write(bytes, 0, bytes.Length);
    }

    [Fact]
    public void IT_RT_01_AllowedDomainPolicy_EnforcesOfficialMicrosoftHosts()
    {
        Assert.True(RuntimeManager.IsAllowedRuntimeUrl("https://builds.dotnet.microsoft.com/dotnet/Runtime/10.0.15/dotnet-runtime-10.0.15-win-x64.zip", false));
        Assert.False(RuntimeManager.IsAllowedRuntimeUrl("https://dotnetcli.azureedge.net/dotnet/Runtime/10.0.15/dotnet-runtime-10.0.15-win-x64.zip", false));
        Assert.False(RuntimeManager.IsAllowedRuntimeUrl("http://builds.dotnet.microsoft.com/dotnet/Runtime/10.0.15/dotnet-runtime-10.0.15-win-x64.zip", false));
        Assert.False(RuntimeManager.IsAllowedRuntimeUrl("https://evil.example.com/dotnet.zip", false));
        Assert.False(RuntimeManager.IsAllowedRuntimeUrl("http://127.0.0.1:8080/desktop.zip", false));
        Assert.True(RuntimeManager.IsAllowedRuntimeUrl("http://127.0.0.1:8080/desktop.zip", true));

        var badSpec = new DotNetRuntimeSpec
        {
            Channel = "10.0",
            Version = "10.0.15",
            Packages = new List<RuntimePackageSpec>
            {
                new RuntimePackageSpec
                {
                    Name = "evil.zip",
                    Url = "https://evil.example.com/evil.zip",
                    Sha512 = new string('a', 128),
                    SizeBytes = 10
                }
            }
        };
        string installRoot = Path.Combine(_workDir, "disallowed-domain");
        var ex = Assert.Throws<InvalidOperationException>(() =>
            RuntimeManager.ProvisionRuntime(installRoot, badSpec, null, null, null, CancellationToken.None, false));
        Assert.Contains("허용되지 않은", ex.Message, StringComparison.Ordinal);
        Assert.False(Directory.Exists(RuntimeManager.GetRuntimeRoot(installRoot)));
    }

    [Fact]
    public void IT_RT_01_LocalHttpProvisioning_Sha512Verified_AtomicAndReusable()
    {
        int port = GetFreePort();
        string baseUrl = "http://127.0.0.1:" + port;
        var (deskZip, coreZip, spec) = PrepareRuntimeZips(baseUrl);

        int requestCount = 0;
        using var listener = new HttpListener();
        listener.Prefixes.Add(baseUrl + "/");
        listener.Start();
        using var stopCts = new CancellationTokenSource();

        var serverThread = new Thread(() =>
        {
            while (!stopCts.IsCancellationRequested)
            {
                HttpListenerContext ctx;
                try { ctx = listener.GetContext(); }
                catch { break; }

                try
                {
                    Interlocked.Increment(ref requestCount);
                    string path = ctx.Request.Url?.AbsolutePath ?? "";
                    string? fileToServe = path == "/desktop.zip" ? deskZip : (path == "/core.zip" ? coreZip : null);
                    if (fileToServe != null)
                    {
                        ctx.Response.StatusCode = 200;
                        ctx.Response.ContentLength64 = new FileInfo(fileToServe).Length;
                        using var fs = File.OpenRead(fileToServe);
                        fs.CopyTo(ctx.Response.OutputStream);
                    }
                    else
                    {
                        ctx.Response.StatusCode = 404;
                    }
                }
                finally
                {
                    try { ctx.Response.OutputStream.Close(); } catch { }
                }
            }
        });
        serverThread.IsBackground = true;
        serverThread.Start();

        try
        {
            string installRoot = Path.Combine(_workDir, "http-install");
            Assert.False(RuntimeManager.IsRuntimeInstalled(installRoot, "10.0.15"));

            // 1. Provision over local HTTP with strict SHA-512 verification
            RuntimeProvisionResult res1 = RuntimeManager.ProvisionRuntime(
                installRoot, spec, null, null, null, CancellationToken.None, allowLocalHttp: true);

            Assert.False(res1.ReusedExisting);
            Assert.Equal(2, res1.DownloadedPackages);
            Assert.Equal("10.0.15", res1.InstalledVersion);
            Assert.True(RuntimeManager.IsRuntimeInstalled(installRoot, "10.0.15"));
            Assert.Equal(2, requestCount);

            // Ensure no leftover staging directories remain
            Assert.Empty(Directory.GetDirectories(installRoot, "dotnet.staging-*"));

            // 2. Second invocation reuses existing valid runtime without any HTTP download
            RuntimeProvisionResult res2 = RuntimeManager.ProvisionRuntime(
                installRoot, spec, null, null, null, CancellationToken.None, allowLocalHttp: true);

            Assert.True(res2.ReusedExisting);
            Assert.Equal(0, res2.DownloadedPackages);
            Assert.Equal(2, requestCount);
        }
        finally
        {
            stopCts.Cancel();
            try { listener.Stop(); } catch { }
        }
    }

    [Fact]
    public void IT_RT_01_CorruptZipSha512Mismatch_IsRejectedWithoutTouchingInstallRoot()
    {
        int port = GetFreePort();
        string baseUrl = "http://127.0.0.1:" + port;
        string corruptZip = Path.Combine(_workDir, "corrupt.zip");
        File.WriteAllBytes(corruptZip, Encoding.UTF8.GetBytes("not-a-valid-runtime-archive-corrupted-payload"));

        using var listener = new HttpListener();
        listener.Prefixes.Add(baseUrl + "/");
        listener.Start();
        using var stopCts = new CancellationTokenSource();

        var serverThread = new Thread(() =>
        {
            while (!stopCts.IsCancellationRequested)
            {
                HttpListenerContext ctx;
                try { ctx = listener.GetContext(); }
                catch { break; }
                try
                {
                    byte[] bytes = File.ReadAllBytes(corruptZip);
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
            string installRoot = Path.Combine(_workDir, "corrupt-install");
            var badSpec = new DotNetRuntimeSpec
            {
                Channel = "10.0",
                Version = "10.0.15",
                Packages = new List<RuntimePackageSpec>
                {
                    new RuntimePackageSpec
                    {
                        Name = "windowsdesktop-runtime-10.0.15-win-x64.zip",
                        Url = baseUrl + "/corrupt.zip",
                        Sha512 = new string('f', 128),
                        SizeBytes = 100
                    }
                }
            };

            var ex = Assert.Throws<InvalidOperationException>(() =>
                RuntimeManager.ProvisionRuntime(installRoot, badSpec, null, null, null, CancellationToken.None, allowLocalHttp: true));
            Assert.Contains("SHA-512", ex.Message, StringComparison.OrdinalIgnoreCase);
            Assert.False(Directory.Exists(RuntimeManager.GetRuntimeRoot(installRoot)));
            Assert.Empty(Directory.GetDirectories(installRoot, "dotnet.staging-*"));
        }
        finally
        {
            stopCts.Cancel();
            try { listener.Stop(); } catch { }
        }
    }

    [Fact]
    public void IT_RT_01_OfflineLocalFolderProvisioning_SucceedsWithoutNetwork()
    {
        var (deskZip, coreZip, spec) = PrepareRuntimeZips("https://builds.dotnet.microsoft.com");
        string localDir = Path.GetDirectoryName(deskZip)!;
        string installRoot = Path.Combine(_workDir, "offline-install");

        RuntimeProvisionResult res = RuntimeManager.ProvisionRuntime(
            installRoot, spec, localDir, null, null, CancellationToken.None, allowLocalHttp: false);

        Assert.False(res.ReusedExisting);
        Assert.Equal(0, res.DownloadedPackages);
        Assert.Equal(2, res.OfflinePackages);
        Assert.True(RuntimeManager.IsRuntimeInstalled(installRoot, "10.0.15"));
    }

    [Fact]
    public void ActivityRegistry_BlocksEngineRollbackAndUninstall_WhenTranslationActive()
    {
        string installRoot = Path.Combine(_workDir, "active-guard");
        string userDataRoot = Path.Combine(installRoot, "userdata");
        Directory.CreateDirectory(installRoot);
        Directory.CreateDirectory(userDataRoot);
        File.WriteAllText(Path.Combine(installRoot, "desktop-install.json"),
            "{\"product\":\"PDFMathTranslate-Desktop\",\"format\":2,\"appVersion\":\"2.0.0\"}", new UTF8Encoding(false));

        using var activity = new ActivityRegistry(installRoot, userDataRoot);
        activity.UpdateActivity(
            new List<ActivityRegistry.ActiveJobEntry>
            {
                new ActivityRegistry.ActiveJobEntry { Id = "job-1", State = "Running", Since = DateTime.UtcNow.ToString("O") }
            },
            legacyWebUiActive: false);

        var em = new EngineManager(installRoot);
        var emEx = Assert.Throws<InvalidOperationException>(() => em.RollbackToPrevious(null, null, null));
        Assert.Contains("번역 작업", emEx.Message, StringComparison.Ordinal);

        var unEx = Assert.Throws<InvalidOperationException>(() =>
            UninstallManager.Execute(installRoot, new UninstallOptions { SkipRegistry = true }));
        Assert.Contains("번역 작업", unEx.Message, StringComparison.Ordinal);

        activity.ClearActivity();
    }
}
