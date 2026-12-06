using System;
using System.IO;
using System.Text;
using Microsoft.Win32;
using Xunit;

namespace PDFMathTranslate.Lifecycle.Tests;

public sealed class MaintenanceV2Tests : IDisposable
{
    private const string ProdUninstallSubKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\PDFMathTranslate-Desktop";
    private readonly string _workDir;

    public MaintenanceV2Tests()
    {
        _workDir = Path.Combine(Path.GetTempPath(), "pmt-maintv2-" + Guid.NewGuid().ToString("N").Substring(0, 8));
        Directory.CreateDirectory(_workDir);
    }

    public void Dispose()
    {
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

    private static void SeedEngineVersion(string installRoot, string ver, string pdfName, string pdfContent)
    {
        string engDir = Path.Combine(installRoot, "runtime", "versions", ver, "pdf2zh");
        Directory.CreateDirectory(Path.Combine(engDir, "runtime"));
        Directory.CreateDirectory(Path.Combine(engDir, "site-packages", "pdf2zh_next-2.10.2.dist-info"));
        Directory.CreateDirectory(Path.Combine(engDir, "site-packages", "babeldoc-0.7.1.dist-info"));
        Directory.CreateDirectory(Path.Combine(engDir, "pdf2zh_files"));
        File.WriteAllText(Path.Combine(engDir, "pdf2zh.exe"), "exe");
        File.WriteAllText(Path.Combine(engDir, "_pystand_static.int"), "int");
        File.WriteAllText(Path.Combine(engDir, "offline_assets_test.zip"), "zip");
        File.WriteAllText(Path.Combine(engDir, "runtime", "python313.dll"), "py");
        File.WriteAllText(Path.Combine(engDir, "pdf2zh_files", pdfName), pdfContent, new UTF8Encoding(false));
    }

    [Fact]
    public void D02_CleanupOldVersions_PreservesPdf2zhFilesIntoLegacyResultsBeforeDelete()
    {
        string installRoot = Path.Combine(_workDir, "d02-preserve");
        SeedEngineVersion(installRoot, "v2.10.2", "active.dual.pdf", "active-data");
        SeedEngineVersion(installRoot, "v2.9.0", "prev.dual.pdf", "prev-data");
        SeedEngineVersion(installRoot, "v2.8.0", "old-paper.dual.pdf", "precious-old-pdf");

        var em = new EngineManager(installRoot);
        em.WriteActiveEngineState(
            "v2.10.2",
            "v0.7.1",
            Path.Combine(installRoot, @"runtime\versions\v2.10.2\pdf2zh\pdf2zh.exe"),
            "v2.9.0",
            Path.Combine(installRoot, @"runtime\versions\v2.9.0\pdf2zh\pdf2zh.exe"));

        int removed = em.CleanupOldVersions();
        Assert.Equal(1, removed);
        Assert.False(Directory.Exists(Path.Combine(installRoot, "runtime", "versions", "v2.8.0")));
        Assert.True(Directory.Exists(Path.Combine(installRoot, "runtime", "versions", "v2.10.2")));
        Assert.True(Directory.Exists(Path.Combine(installRoot, "runtime", "versions", "v2.9.0")));

        // D-02: v2.8.0 output MUST be preserved under userdata\legacy-results\v2.8.0\
        string preserved = Path.Combine(installRoot, "userdata", "legacy-results", "v2.8.0", "old-paper.dual.pdf");
        Assert.True(File.Exists(preserved));
        Assert.Equal("precious-old-pdf", File.ReadAllText(preserved, Encoding.UTF8));
    }

    [Fact]
    public void V2Uninstall_AppOnly_RemovesAppAndDotnet_PreservesUserDataAndEngine()
    {
        string prodBefore = SnapshotProdUninstallKey();
        string installRoot = Path.Combine(_workDir, "v2-uninstall");
        string desk = Path.Combine(_workDir, "Desktop");
        string menu = Path.Combine(_workDir, "Programs");
        Directory.CreateDirectory(installRoot);
        Directory.CreateDirectory(desk);
        Directory.CreateDirectory(menu);

        File.WriteAllText(Path.Combine(installRoot, "PDFMathTranslate-Desktop.exe"), "stub");
        File.WriteAllText(Path.Combine(installRoot, "desktop-install.json"),
            "{\"product\":\"PDFMathTranslate-Desktop\",\"format\":3,\"appVersion\":\"2.0.0\",\"activeAppDir\":\"app/2.0.0\"}",
            new UTF8Encoding(false));
        Directory.CreateDirectory(Path.Combine(installRoot, "app", "2.0.0"));
        File.WriteAllText(Path.Combine(installRoot, "app", "2.0.0", "PDFMathTranslate.App.exe"), "wpf-app");
        Directory.CreateDirectory(Path.Combine(installRoot, "dotnet", "host", "fxr", "10.0.15"));
        File.WriteAllText(Path.Combine(installRoot, "dotnet", "host", "fxr", "10.0.15", "hostfxr.dll"), "fxr");
        Directory.CreateDirectory(Path.Combine(installRoot, "userdata"));
        File.WriteAllText(Path.Combine(installRoot, "userdata", "settings.json"), "{\"keep\":true}", new UTF8Encoding(false));
        SeedEngineVersion(installRoot, "v2.10.2", "my.dual.pdf", "keep-pdf");

        StorageBreakdown sb = StorageManager.Analyze(installRoot);
        Assert.True(sb.AppRuntimeBytes > 0);
        Assert.True(sb.UserDataBytes > 0);

        var res = UninstallManager.Execute(installRoot, new UninstallOptions
        {
            Mode = UninstallMode.AppOnly,
            DesktopDirectory = desk,
            StartMenuDirectory = menu,
            SkipRegistry = true
        });

        Assert.True(res.Success, res.Message);
        Assert.False(Directory.Exists(Path.Combine(installRoot, "app")));
        Assert.False(Directory.Exists(Path.Combine(installRoot, "dotnet")));
        Assert.False(File.Exists(Path.Combine(installRoot, "PDFMathTranslate-Desktop.exe")));
        Assert.True(File.Exists(Path.Combine(installRoot, "userdata", "settings.json")));
        Assert.True(File.Exists(Path.Combine(installRoot, "runtime", "versions", "v2.10.2", "pdf2zh", "pdf2zh_files", "my.dual.pdf")));
        Assert.Equal(prodBefore, SnapshotProdUninstallKey());
    }
}
