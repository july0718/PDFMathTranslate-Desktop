using System;
using System.IO;
using System.Text;
using Xunit;

namespace PDFMathTranslate.Lifecycle.Tests;

public sealed class PackageManifestTests : IDisposable
{
    private readonly string _tempDir;

    public PackageManifestTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "pmt-pkgmanifest-" + Guid.NewGuid().ToString("N").Substring(0, 8));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            try { Directory.Delete(_tempDir, true); } catch { }
        }
    }

    private void SeedSamplePackage()
    {
        Directory.CreateDirectory(Path.Combine(_tempDir, "app", "2.0.0", "web"));
        File.WriteAllText(Path.Combine(_tempDir, "PDFMathTranslate-Desktop.exe"), "stub-binary", new UTF8Encoding(false));
        File.WriteAllText(Path.Combine(_tempDir, "engine-manifest.json"), "{\"desktopAppVersion\":\"2.0.0\"}", new UTF8Encoding(false));
        File.WriteAllText(Path.Combine(_tempDir, "app", "2.0.0", "PDFMathTranslate.App.exe"), "app-binary", new UTF8Encoding(false));
        File.WriteAllText(Path.Combine(_tempDir, "app", "2.0.0", "web", "viewer.html"), "<html></html>", new UTF8Encoding(false));
    }

    [Fact]
    public void UT_PKG_01_GenerateAndVerifyValidDirectoryPasses()
    {
        SeedSamplePackage();

        string manifestPath = PackageManifest.WriteToDirectory(_tempDir, "2.0.0");
        Assert.True(File.Exists(manifestPath));

        bool ok = PackageManifest.VerifyDirectory(_tempDir, out string? error);
        Assert.True(ok, error ?? "Expected valid manifest to pass");

        PackageManifest loaded = PackageManifest.Load(manifestPath);
        Assert.Equal(PackageManifest.CurrentFormat, loaded.Format);
        Assert.Equal("2.0.0", loaded.AppVersion);
        Assert.Equal(4, loaded.Files.Count);
    }

    [Fact]
    public void UT_PKG_01_TamperedFileSha256MismatchIsRejected()
    {
        SeedSamplePackage();
        PackageManifest.WriteToDirectory(_tempDir, "2.0.0");

        // Same byte length ("stub-binary" -> "stub-binarX"), different SHA-256
        File.WriteAllText(Path.Combine(_tempDir, "PDFMathTranslate-Desktop.exe"), "stub-binarX", new UTF8Encoding(false));

        bool ok = PackageManifest.VerifyDirectory(_tempDir, out string? error);
        Assert.False(ok);
        Assert.Contains("SHA-256", error ?? "", StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void UT_PKG_01_MissingListedFileIsRejected()
    {
        SeedSamplePackage();
        PackageManifest.WriteToDirectory(_tempDir, "2.0.0");

        File.Delete(Path.Combine(_tempDir, "app", "2.0.0", "web", "viewer.html"));

        bool ok = PackageManifest.VerifyDirectory(_tempDir, out string? error);
        Assert.False(ok);
        Assert.Contains("누락", error ?? "", StringComparison.Ordinal);
    }

    [Fact]
    public void UT_PKG_01_UnexpectedExtraFileIsRejected()
    {
        SeedSamplePackage();
        PackageManifest.WriteToDirectory(_tempDir, "2.0.0");

        File.WriteAllText(Path.Combine(_tempDir, "app", "2.0.0", "injected.dll"), "evil", new UTF8Encoding(false));

        bool ok = PackageManifest.VerifyDirectory(_tempDir, out string? error);
        Assert.False(ok);
        Assert.Contains("injected.dll", error ?? "", StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void UT_PKG_01_PathTraversalEntryInManifestIsRejected()
    {
        SeedSamplePackage();
        string fakeHash = new string('a', 64);
        string badJson = "{\"format\":1,\"appVersion\":\"2.0.0\",\"files\":[{\"path\":\"../escape.txt\",\"size\":4,\"sha256\":\"" + fakeHash + "\"}]}";
        File.WriteAllText(Path.Combine(_tempDir, PackageManifest.ManifestFileName), badJson, new UTF8Encoding(false));

        bool ok = PackageManifest.VerifyDirectory(_tempDir, out string? error);
        Assert.False(ok);
        Assert.NotNull(error);
    }
}
