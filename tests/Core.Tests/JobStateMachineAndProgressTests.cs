using PDFMathTranslate.Core.Abstractions;
using PDFMathTranslate.Core.Domain;
using PDFMathTranslate.Core.Services;
using Xunit;

namespace PDFMathTranslate.Core.Tests;

public sealed class JobStateMachineAndProgressTests
{
    private sealed class FakeClock : IClock
    {
        public DateTimeOffset UtcNow { get; set; } = new(2026, 12, 6, 6, 0, 0, TimeSpan.Zero);
        public void Advance(TimeSpan delta) => UtcNow += delta;
    }

    // UT-SM-01: Exhaustive check of all (JobState, JobTrigger) combinations against 07 §2
    [Fact]
    public void UT_SM_01_AllStateTriggerCombinations_MatchSpecTable100Percent()
    {
        var expected = new Dictionary<(JobState, JobTrigger), JobState>
        {
            [(JobState.Queued, JobTrigger.SlotAcquired)] = JobState.Starting,
            [(JobState.Queued, JobTrigger.Cancel)] = JobState.Cancelled,

            [(JobState.Starting, JobTrigger.FirstProgress)] = JobState.Running,
            [(JobState.Starting, JobTrigger.ErrorOccurred)] = JobState.Failed,
            [(JobState.Starting, JobTrigger.Cancel)] = JobState.CancelRequested,
            [(JobState.Starting, JobTrigger.AppRestartDetected)] = JobState.Interrupted,

            [(JobState.Running, JobTrigger.ResultArrived)] = JobState.Finalizing,
            [(JobState.Running, JobTrigger.ErrorOccurred)] = JobState.Failed,
            [(JobState.Running, JobTrigger.Cancel)] = JobState.CancelRequested,
            [(JobState.Running, JobTrigger.AppRestartDetected)] = JobState.Interrupted,

            [(JobState.CancelRequested, JobTrigger.CancelledConfirmed)] = JobState.Cancelled,
            [(JobState.CancelRequested, JobTrigger.ResultArrived)] = JobState.Finalizing,
            [(JobState.CancelRequested, JobTrigger.AppRestartDetected)] = JobState.Interrupted,

            [(JobState.Finalizing, JobTrigger.FinalizeSucceeded)] = JobState.Completed,
            [(JobState.Finalizing, JobTrigger.FinalizeFailed)] = JobState.Failed,
            [(JobState.Finalizing, JobTrigger.AppRestartDetected)] = JobState.Interrupted,

            [(JobState.Failed, JobTrigger.Retry)] = JobState.Queued,
            [(JobState.Cancelled, JobTrigger.Retry)] = JobState.Queued,
            [(JobState.Interrupted, JobTrigger.Retry)] = JobState.Queued
        };

        foreach (JobState state in Enum.GetValues<JobState>())
        {
            foreach (JobTrigger trigger in Enum.GetValues<JobTrigger>())
            {
                bool ok = JobStateMachine.TryTransition(state, trigger, out JobState to, out _);
                if (expected.TryGetValue((state, trigger), out JobState expTo))
                {
                    Assert.True(ok, $"Expected transition ({state}, {trigger}) -> {expTo} to succeed.");
                    Assert.Equal(expTo, to);
                }
                else
                {
                    Assert.False(ok, $"Expected transition ({state}, {trigger}) to be disallowed.");
                    Assert.Equal(state, to);
                }
            }
        }
    }

    // UT-SM-02: Cancel race — result arrives while CancelRequested -> Finalizing -> Completed with flag
    [Fact]
    public void UT_SM_02_CancelRace_ResultDuringCancelRequested_PreservesResultWithFlag()
    {
        bool ok1 = JobStateMachine.TryTransition(
            JobState.CancelRequested,
            JobTrigger.ResultArrived,
            out JobState mid,
            out bool completedBeforeCancel);

        Assert.True(ok1);
        Assert.Equal(JobState.Finalizing, mid);
        Assert.True(completedBeforeCancel);

        bool ok2 = JobStateMachine.TryTransition(mid, JobTrigger.FinalizeSucceeded, out JobState end, out _);
        Assert.True(ok2);
        Assert.Equal(JobState.Completed, end);
    }

    // UT-PR-01: Deterministic monotonic progress + ETA + 3-minute stall -> "계산 중" using FakeClock
    [Fact]
    public void UT_PR_01_ProgressEstimator_IsMonotonic_ComputesEta_AndDetects3MinuteStall()
    {
        var clock = new FakeClock();
        var estimator = new ProgressEstimator(clock);

        ProgressEstimate e0 = estimator.Update(0.0);
        Assert.Equal(0.0, e0.DisplayOverall);
        Assert.Equal("계산 중", e0.EtaDisplay);

        clock.Advance(TimeSpan.FromSeconds(10));
        ProgressEstimate e1 = estimator.Update(20.0); // 2% per sec -> 80% left = 40s
        Assert.Equal(20.0, e1.DisplayOverall);
        Assert.NotNull(e1.EstimatedRemaining);
        Assert.InRange(e1.EstimatedRemaining!.Value.TotalSeconds, 39.0, 41.0);

        // Regressing raw overall must NOT reduce DisplayOverall
        clock.Advance(TimeSpan.FromSeconds(5));
        ProgressEstimate eRegress = estimator.Update(15.0);
        Assert.Equal(15.0, eRegress.RawOverall);
        Assert.Equal(20.0, eRegress.DisplayOverall);

        // Stalling for >= 3 minutes with no increase -> "계산 중"
        clock.Advance(TimeSpan.FromMinutes(3));
        ProgressEstimate eStall = estimator.Update(20.0);
        Assert.Null(eStall.EstimatedRemaining);
        Assert.Equal("계산 중", eStall.EtaDisplay);
    }
}
