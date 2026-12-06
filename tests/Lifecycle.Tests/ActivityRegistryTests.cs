using System.Text;
using Xunit;

namespace PDFMathTranslate.Lifecycle.Tests;

/// <summary>
/// UT-ACT-01: ActivityRegistry busy/idle detection, async cross-thread owner safety,
/// orphan activity.json handling, AbandonedMutexException recovery, and fail-closed behavior.
/// Runs on both net48 and net10.0-windows.
/// </summary>
public sealed class ActivityRegistryTests
{
    [Fact]
    public async Task UT_ACT_01_HoldAndReleaseAcrossAsyncThreads_AndOrphanFileIgnored()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), $"pmt-utact01-{Guid.NewGuid():N}");
        string userData = Path.Combine(tempRoot, "userdata");
        Directory.CreateDirectory(userData);
        try
        {
            // Initially idle
            Assert.True(ActivityRegistry.EnsureIdle(tempRoot, userData, out string? reason0));
            Assert.Null(reason0);

            using (var reg = new ActivityRegistry(tempRoot, userData))
            {
                // Acquire from thread-pool async context (must use dedicated owner thread internally)
                await Task.Run(() => reg.UpdateActivity(
                    new List<ActivityRegistry.ActiveJobEntry>
                    {
                        new ActivityRegistry.ActiveJobEntry { Id = "job-1", State = "Running", Since = DateTime.UtcNow.ToString("O") }
                    },
                    legacyWebUiActive: false));

                Assert.False(ActivityRegistry.EnsureIdle(tempRoot, userData, out string? busyReason));
                Assert.False(string.IsNullOrWhiteSpace(busyReason));
                Assert.True(File.Exists(reg.ActivityFilePath));

                // Release from a different thread-pool continuation (must NOT throw ApplicationException)
                await Task.Run(() => reg.ClearActivity());

                Assert.True(ActivityRegistry.EnsureIdle(tempRoot, userData, out string? idleReason));
                Assert.Null(idleReason);
            }

            // Orphan activity.json without mutex holder -> treated as idle
            string runDir = Path.Combine(userData, "run");
            Directory.CreateDirectory(runDir);
            File.WriteAllText(
                Path.Combine(runDir, "activity.json"),
                "{\"pid\":999999,\"jobs\":[{\"id\":\"orphan\",\"state\":\"Running\"}],\"legacyWebUi\":false}",
                new UTF8Encoding(false));

            Assert.True(ActivityRegistry.EnsureIdle(tempRoot, userData, out _));
        }
        finally
        {
            if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public void UT_ACT_01_AbandonedMutex_TreatedAsIdleAndReleased()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), $"pmt-utact01-abandoned-{Guid.NewGuid():N}");
        string userData = Path.Combine(tempRoot, "userdata");
        Directory.CreateDirectory(userData);
        try
        {
            string mutexName = ActivityRegistry.ComputeMutexName(tempRoot);
            using var keepKernelHandle = new Mutex(false, mutexName);
            using var acquiredEvent = new ManualResetEventSlim(false);
            var abandoner = new Thread(() =>
            {
                keepKernelHandle.WaitOne();
                acquiredEvent.Set();
                // Intentionally exit thread without calling ReleaseMutex() -> OS marks mutex abandoned.
            });
            abandoner.Start();
            Assert.True(acquiredEvent.Wait(5000));
            Assert.True(abandoner.Join(5000));

            // EnsureIdle must catch AbandonedMutexException, release it, and report idle
            Assert.True(ActivityRegistry.EnsureIdle(tempRoot, userData, out string? r1));
            Assert.Null(r1);
            // Subsequent call must also see clean idle mutex
            Assert.True(ActivityRegistry.EnsureIdle(tempRoot, userData, out string? r2));
            Assert.Null(r2);
        }
        finally
        {
            if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public void UT_ACT_01_InvalidInstallRoot_FailsClosed()
    {
        Assert.False(ActivityRegistry.EnsureIdle("", "", out string? reason));
        Assert.False(string.IsNullOrWhiteSpace(reason));
    }
}
