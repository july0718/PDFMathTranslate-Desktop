using System.IO;
using PDFMathTranslate.App.ViewModels;
using PDFMathTranslate.Core.Abstractions;
using Xunit;

namespace PDFMathTranslate.App.Tests;

/// <summary>
/// UT-VIEW-03: ViewerViewModel sync scroll recursion prevention, 100 ms debounce (FakeClock, zero sleeps),
/// automatic disable on page count mismatch, and LoadFromTranslation quick-switch/compare mode.
/// </summary>
public sealed class ViewerViewModelTests
{
    private sealed class FakeClock : IClock
    {
        public DateTimeOffset UtcNow { get; set; } = new(2026, 12, 6, 7, 30, 0, TimeSpan.Zero);
    }

    [Fact]
    public void UT_VIEW_03_SyncScroll_PreventsRecursion_Debounces100ms_AndDisablesOnPageMismatch()
    {
        var clock = new FakeClock();
        var vm = new ViewerViewModel(clock)
        {
            IsCompareMode = true,
            IsSyncScrollEnabled = true
        };

        var syncedRight = new List<int>();
        var syncedLeft = new List<int>();
        vm.RightGoToPageRequested += p => syncedRight.Add(p);
        vm.LeftGoToPageRequested += p => syncedLeft.Add(p);

        vm.OnLeftDocumentLoaded(10);
        vm.OnRightDocumentLoaded(10);
        Assert.True(vm.CanSyncScroll);
        Assert.True(vm.IsSyncScrollEnabled);

        // Left scrolls to page 4 -> syncs Right to page 4
        int? rightTarget = vm.HandleLeftPageChanged(4, 10);
        Assert.Equal(4, rightTarget);
        Assert.Equal(new[] { 4 }, syncedRight);

        // Immediate echo from Right at page 4 (within 100 ms) -> suppressed (no recursion!)
        clock.UtcNow = clock.UtcNow.AddMilliseconds(30);
        int? echoLeft = vm.HandleRightPageChanged(4, 10);
        Assert.Null(echoLeft);
        Assert.Empty(syncedLeft);

        // After 100 ms debounce window, Right scrolling to page 7 syncs Left to page 7
        clock.UtcNow = clock.UtcNow.AddMilliseconds(120);
        int? leftTarget = vm.HandleRightPageChanged(7, 10);
        Assert.Equal(7, leftTarget);
        Assert.Equal(new[] { 7 }, syncedLeft);

        // Page count mismatch -> automatically disables sync scroll
        vm.OnRightDocumentLoaded(12);
        Assert.False(vm.CanSyncScroll);
        Assert.False(vm.IsSyncScrollEnabled);
        Assert.Contains("페이지 수 불일치", vm.SyncScrollNote);

        clock.UtcNow = clock.UtcNow.AddSeconds(1);
        Assert.Null(vm.HandleLeftPageChanged(9, 10));
        Assert.Single(syncedRight);
    }

    [Fact]
    public void UT_VIEW_03_LoadFromTranslation_OpensSideBySideWhenSourceAndMonoExist()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"pmt-utview03-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            string src = Path.Combine(tempDir, "paper.pdf");
            string mono = Path.Combine(tempDir, "paper.ko.mono.pdf");
            string dual = Path.Combine(tempDir, "paper.ko.dual.pdf");
            File.WriteAllText(src, "%PDF-1.4\n%%EOF\n");
            File.WriteAllText(mono, "%PDF-1.4\n%%EOF\n");
            File.WriteAllText(dual, "%PDF-1.4\n%%EOF\n");

            var vm = new ViewerViewModel(new FakeClock());
            string? openedLeft = null;
            string? openedRight = null;
            vm.LeftOpenRequested += p => openedLeft = p;
            vm.RightOpenRequested += p => openedRight = p;

            vm.LoadFromTranslation(src, mono, dual);

            Assert.True(vm.IsCompareMode);
            Assert.Equal(Path.GetFullPath(src), openedLeft);
            Assert.Equal(Path.GetFullPath(mono), openedRight);
            Assert.True(vm.HasSourceVariant);
            Assert.True(vm.HasMonoVariant);
            Assert.True(vm.HasDualVariant);

            vm.SwitchToDualCommand.Execute(null);
            Assert.Equal(Path.GetFullPath(dual), openedLeft);
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
        }
    }
}
