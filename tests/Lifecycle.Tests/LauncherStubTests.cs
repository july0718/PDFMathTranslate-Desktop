using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using Xunit;

namespace PDFMathTranslate.Lifecycle.Tests;

public sealed class LauncherStubTests : IDisposable
{
    private readonly string _workDir;

    public LauncherStubTests()
    {
        _workDir = Path.Combine(Path.GetTempPath(), "pmt-launcher-test-" + Guid.NewGuid().ToString("N").Substring(0, 8));
        Directory.CreateDirectory(_workDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_workDir))
        {
            try { Directory.Delete(_workDir, true); } catch { }
        }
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

    private static void SeedMinimalRuntimeMarkers(string installRoot)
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

    private static void CompileMockApp(string outputExe, string csharpBody)
    {
        string csc = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), @"Microsoft.NET\Framework64\v4.0.30319\csc.exe");
        string srcFile = outputExe + ".cs";
        Directory.CreateDirectory(Path.GetDirectoryName(outputExe)!);
        File.WriteAllText(srcFile, csharpBody, new UTF8Encoding(false));
        try
        {
            var psi = new ProcessStartInfo(csc, "/nologo /target:winexe /platform:x64 \"/out:" + outputExe + "\" \"" + srcFile + "\"")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            using var p = Process.Start(psi)!;
            p.WaitForExit(30000);
            if (p.ExitCode != 0)
            {
                throw new InvalidOperationException("Mock app compile failed: " + p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd());
            }
        }
        finally
        {
            try { File.Delete(srcFile); } catch { }
        }
    }

    [Fact]
    public void LauncherStub_MissingRuntime_WritesFailRuntimeMissingWithoutBlocking()
    {
        string builtLauncher = FindBuiltBinary(Path.Combine("src", "Launcher", "bin", "Release", "net48", "PDFMathTranslate-Desktop.exe"));
        string installRoot = Path.Combine(_workDir, "no-runtime");
        Directory.CreateDirectory(installRoot);
        string installedLauncher = Path.Combine(installRoot, "PDFMathTranslate-Desktop.exe");
        File.Copy(builtLauncher, installedLauncher, true);

        string handshake = Path.Combine(installRoot, "handshake.txt");
        using var p = Process.Start(new ProcessStartInfo(installedLauncher, "--verify-update \"" + handshake + "\"")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = installRoot
        })!;

        Assert.True(p.WaitForExit(15000));
        Assert.NotEqual(0, p.ExitCode);
        Assert.True(File.Exists(handshake));
        Assert.Equal("FAIL|RuntimeMissing", File.ReadAllText(handshake, Encoding.UTF8).Trim());
    }

    [Fact]
    public void LauncherStub_ValidRuntimeMissingAppEntry_WritesFailAppEntryMissing()
    {
        string builtLauncher = FindBuiltBinary(Path.Combine("src", "Launcher", "bin", "Release", "net48", "PDFMathTranslate-Desktop.exe"));
        string installRoot = Path.Combine(_workDir, "no-app-entry");
        Directory.CreateDirectory(installRoot);
        SeedMinimalRuntimeMarkers(installRoot);
        string installedLauncher = Path.Combine(installRoot, "PDFMathTranslate-Desktop.exe");
        File.Copy(builtLauncher, installedLauncher, true);

        string handshake = Path.Combine(installRoot, "handshake.txt");
        using var p = Process.Start(new ProcessStartInfo(installedLauncher, "--verify-update \"" + handshake + "\"")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = installRoot
        })!;

        Assert.True(p.WaitForExit(15000));
        Assert.NotEqual(0, p.ExitCode);
        Assert.True(File.Exists(handshake));
        Assert.Equal("FAIL|AppEntryMissing", File.ReadAllText(handshake, Encoding.UTF8).Trim());
    }

    [Fact]
    public void LauncherStub_ValidRuntimeAndAppEntry_ForwardsVerifyUpdateHandshake()
    {
        string builtLauncher = FindBuiltBinary(Path.Combine("src", "Launcher", "bin", "Release", "net48", "PDFMathTranslate-Desktop.exe"));
        string installRoot = Path.Combine(_workDir, "valid-forward");
        Directory.CreateDirectory(installRoot);
        SeedMinimalRuntimeMarkers(installRoot);

        string installedLauncher = Path.Combine(installRoot, "PDFMathTranslate-Desktop.exe");
        File.Copy(builtLauncher, installedLauncher, true);
        File.WriteAllText(Path.Combine(installRoot, "desktop-install.json"),
            "{\"product\":\"PDFMathTranslate-Desktop\",\"format\":3,\"appVersion\":\"2.0.0\",\"activeAppDir\":\"app/2.0.0\"}",
            new UTF8Encoding(false));

        string mockAppExe = Path.Combine(installRoot, "app", "2.0.0", "PDFMathTranslate.App.exe");
        CompileMockApp(mockAppExe, @"
using System;
using System.IO;
using System.Text;
using System.Threading;
class MockApp {
    static int Main(string[] args) {
        string hf = null;
        for (int i = 0; i < args.Length - 1; i++)
            if (args[i] == ""--verify-update"") hf = args[i + 1];
        Thread.Sleep(250);
        if (hf != null) File.WriteAllText(hf, ""OK|2.0.0"", new UTF8Encoding(false));
        return 0;
    }
}");

        string handshake = Path.Combine(installRoot, "handshake.txt");
        using var p = Process.Start(new ProcessStartInfo(installedLauncher, "--verify-update \"" + handshake + "\"")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = installRoot
        })!;

        Assert.True(p.WaitForExit(15000));
        Assert.Equal(0, p.ExitCode);
        Assert.True(File.Exists(handshake));
        Assert.Equal("OK|2.0.0", File.ReadAllText(handshake, Encoding.UTF8).Trim());
    }

    [Fact]
    public void LauncherStub_InterruptedReplacingState_InvokesUpdaterRecoverAutomatically()
    {
        string builtLauncher = FindBuiltBinary(Path.Combine("src", "Launcher", "bin", "Release", "net48", "PDFMathTranslate-Desktop.exe"));
        string builtUpdater = FindBuiltBinary(Path.Combine("src", "Updater", "bin", "Release", "net48", "PDFMathTranslate-Updater.exe"));
        string installRoot = Path.Combine(_workDir, "recover-on-launch");
        Directory.CreateDirectory(installRoot);

        string installedLauncher = Path.Combine(installRoot, "PDFMathTranslate-Desktop.exe");
        string installedUpdater = Path.Combine(installRoot, "PDFMathTranslate-Updater.exe");
        File.Copy(builtLauncher, installedLauncher, true);
        File.Copy(builtUpdater, installedUpdater, true);

        // Seed corrupted manifest + valid v1.3.0 backup + interrupted Replacing state
        File.WriteAllText(Path.Combine(installRoot, "engine-manifest.json"), "CORRUPTED", new UTF8Encoding(false));
        File.WriteAllText(Path.Combine(installRoot, "desktop-install.json"),
            "{\"product\":\"PDFMathTranslate-Desktop\",\"format\":2,\"appVersion\":\"2.0.0\"}", new UTF8Encoding(false));

        string backupDir = Path.Combine(installRoot, "backups", "app", "v1.3.0");
        Directory.CreateDirectory(backupDir);
        File.WriteAllText(Path.Combine(backupDir, "PDFMathTranslate-Desktop.exe"), "restored-v1.3.0-exe", new UTF8Encoding(false));
        File.WriteAllText(Path.Combine(backupDir, "engine-manifest.json"), "{\"desktopAppVersion\":\"1.3.0\"}", new UTF8Encoding(false));
        File.WriteAllText(Path.Combine(backupDir, "desktop-install.json"),
            "{\"product\":\"PDFMathTranslate-Desktop\",\"format\":2,\"appVersion\":\"1.3.0\",\"activeTag\":\"v2.10.2\"}", new UTF8Encoding(false));

        UpdateCoordinator.WriteState(installRoot, new UpdateTransactionState
        {
            State = "Replacing",
            FromVersion = "1.3.0",
            ToVersion = "2.0.0",
            BackupDir = backupDir
        });

        string handshake = Path.Combine(installRoot, "handshake.txt");
        using var p = Process.Start(new ProcessStartInfo(installedLauncher, "--verify-update \"" + handshake + "\"")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = installRoot
        })!;
        Assert.True(p.WaitForExit(15000));

        // Wait for background Updater --recover to complete after Launcher exits
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < 15000)
        {
            var st = UpdateCoordinator.ReadState(installRoot);
            if (st != null && st.State == "RolledBack") break;
            System.Threading.Thread.Sleep(150);
        }

        // Updater --recover must have restored Desktop.exe, engine-manifest.json, and receipt from backup and marked RolledBack
        Assert.Equal("RolledBack", UpdateCoordinator.ReadState(installRoot).State);
        Assert.Equal("restored-v1.3.0-exe", File.ReadAllText(Path.Combine(installRoot, "PDFMathTranslate-Desktop.exe"), Encoding.UTF8));
        Assert.Contains("1.3.0", File.ReadAllText(Path.Combine(installRoot, "engine-manifest.json"), Encoding.UTF8), StringComparison.Ordinal);
    }
}
