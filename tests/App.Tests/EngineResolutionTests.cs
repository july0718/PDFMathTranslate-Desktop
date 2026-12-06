using System.IO;
using PDFMathTranslate.App;
using PDFMathTranslate.Core.Domain;
using Xunit;

namespace PDFMathTranslate.App.Tests;

public sealed class EngineResolutionTests
{
    private static string CreateFakeEngineDir(string installRoot, string tag)
    {
        string engineDir = Path.Combine(installRoot, "runtime", "versions", tag, "pdf2zh");
        string runtimeDir = Path.Combine(engineDir, "runtime");
        Directory.CreateDirectory(runtimeDir);
        File.WriteAllText(Path.Combine(runtimeDir, "python.exe"), "stub");
        File.WriteAllText(Path.Combine(engineDir, "pdf2zh.exe"), "stub");
        return engineDir;
    }

    [Fact]
    public void ResolveIsolatedEngine_MultipleVersionsWithoutActiveState_SelectsHighestSemver()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), $"pmt-engres-semver-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);
        try
        {
            // String sort would put v2.9.0 ahead of v2.10.2; CompareSemver must select v2.10.2.
            CreateFakeEngineDir(tempRoot, "v2.9.0");
            CreateFakeEngineDir(tempRoot, "v2.10.2");
            CreateFakeEngineDir(tempRoot, "v2.8.5");

            EngineDescriptor? resolved = Bootstrapper.ResolveIsolatedEngine(tempRoot, envEngineOverride: string.Empty);
            Assert.NotNull(resolved);
            Assert.Equal("v2.10.2", resolved!.Tag);
        }
        finally
        {
            if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public void ResolveIsolatedEngine_PrefersEngineManagerActiveEngineOverHigherVersionFolder()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), $"pmt-engres-active-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);
        try
        {
            string v29Dir = CreateFakeEngineDir(tempRoot, "v2.9.0");
            CreateFakeEngineDir(tempRoot, "v2.10.2");

            var manager = new EngineManager(tempRoot);
            manager.WriteActiveEngineState("v2.9.0", "0.7.0", Path.Combine(v29Dir, "pdf2zh.exe"), null, null);

            EngineDescriptor? resolved = Bootstrapper.ResolveIsolatedEngine(tempRoot, envEngineOverride: string.Empty);
            Assert.NotNull(resolved);
            Assert.Equal("v2.9.0", resolved!.Tag);
            Assert.Equal(Path.Combine(v29Dir, "runtime", "python.exe"), resolved.PythonPath);
        }
        finally
        {
            if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public void ResolveIsolatedEngine_EmptyInstallRoot_ReturnsNullWithoutProductionFallback()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), $"pmt-engres-empty-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);
        try
        {
            EngineDescriptor? resolved = Bootstrapper.ResolveIsolatedEngine(tempRoot, envEngineOverride: string.Empty);
            Assert.Null(resolved);
        }
        finally
        {
            if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, recursive: true);
        }
    }
}
