using System.Collections.Concurrent;
using System.Text.Json;
using PDFMathTranslate.Core.Abstractions;
using PDFMathTranslate.Core.Domain;

namespace PDFMathTranslate.Core.Services;

public sealed record EnqueueJobCommand(
    string InputPath,
    long? InputSize,
    DateTimeOffset? InputModifiedUtc,
    int? InputPageCount,
    string OutputFolder,
    TranslationOptions Options,
    TranslationProviderConfig Provider,
    string ProviderDisplayName,
    int Priority = 0,
    string? ParentId = null,
    TranslationProviderConfig? TermProvider = null);

public delegate IReadOnlyList<string> FinalizeOutputsDelegate(
    TranslationResult result,
    string outputFolder,
    OutputConflictPolicy conflictPolicy);

/// <summary>
/// Coordinates translation job scheduling, concurrency limiting (default 1, max 2),
/// state transitions via JobStateMachine, cancellation, retry, persistence, and job logging.
/// </summary>
public sealed class JobCoordinator : IAsyncDisposable
{
    private sealed class ManagedJob
    {
        public required TranslationJobSnapshot Snapshot;
        public required TranslationOptions Options;
        public required TranslationProviderConfig Provider;
        public TranslationProviderConfig? TermProvider;
        public required string OptionsJson;
        public ProgressEstimator? Estimator;
        public string EtaDisplay = "계산 중";
        public bool CompletedBeforeCancel;
        public ITranslationSession? ActiveSession;
        public DateTimeOffset LastProgressPersistUtc;
    }

    private readonly IJobStore _jobStore;
    private readonly ISecretStore _secretStore;
    private readonly ITranslationBackend? _backend;
    private readonly IClock _clock;
    private readonly IJobEventLog _eventLog;
    private readonly FinalizeOutputsDelegate _finalizeOutputs;
    private readonly string _jobsWorkRoot;
    private readonly Action<IReadOnlyList<TranslationJobSnapshot>>? _activityCallback;
    private readonly Func<Guid, ProviderProfile?>? _providerProfileResolver;
    private readonly Action<string>? _diagnosticLog;
    private readonly Func<string?, string>? _errorRedactor;

    private readonly object _stateGate = new();
    private readonly Dictionary<string, ManagedJob> _jobs = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, Task> _runningTasks = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _dispatchSignal = new(0, int.MaxValue);
    private readonly CancellationTokenSource _cts = new();
    private readonly Task _schedulerTask;

    private int _maxConcurrentJobs;
    private volatile bool _isPaused;
    private int _activeCount;
    private bool _disposed;

    public bool IsPaused => _isPaused;
    public int MaxConcurrentJobs
    {
        get => _maxConcurrentJobs;
        set => _maxConcurrentJobs = Math.Clamp(value, 1, 2);
    }

    public event Action<TranslationJobSnapshot>? JobChanged;

    public JobCoordinator(
        IJobStore jobStore,
        ISecretStore secretStore,
        ITranslationBackend? backend,
        IClock clock,
        IJobEventLog eventLog,
        FinalizeOutputsDelegate finalizeOutputs,
        string jobsWorkRoot,
        int maxConcurrentJobs = 1,
        Action<IReadOnlyList<TranslationJobSnapshot>>? activityCallback = null,
        bool startPaused = false,
        Func<Guid, ProviderProfile?>? providerProfileResolver = null,
        Action<string>? diagnosticLog = null,
        Func<string?, string>? errorRedactor = null)
    {
        _jobStore = jobStore;
        _secretStore = secretStore;
        _backend = backend;
        _clock = clock;
        _eventLog = eventLog;
        _finalizeOutputs = finalizeOutputs;
        _jobsWorkRoot = jobsWorkRoot;
        _maxConcurrentJobs = Math.Clamp(maxConcurrentJobs, 1, 2);
        _activityCallback = activityCallback;
        _isPaused = startPaused;
        _providerProfileResolver = providerProfileResolver;
        _diagnosticLog = diagnosticLog;
        _errorRedactor = errorRedactor;

        _schedulerTask = Task.Run(SchedulerLoopAsync);
    }

    public IReadOnlyList<TranslationJobSnapshot> GetSnapshots()
    {
        lock (_stateGate)
        {
            return _jobs.Values
                .Select(j => j.Snapshot)
                .OrderByDescending(s => JobStateMachine.IsActiveState(s.State))
                .ThenByDescending(s => s.State == JobState.Queued)
                .ThenByDescending(s => s.Priority)
                .ThenBy(s => s.EnqueuedAt)
                .ToList();
        }
    }

    public string GetEtaDisplay(string jobId)
    {
        lock (_stateGate)
        {
            return _jobs.TryGetValue(jobId, out ManagedJob? j) ? j.EtaDisplay : "계산 중";
        }
    }

    public void LoadRecoveredJobs(IEnumerable<TranslationJobSnapshot> recovered, bool pauseQueueIfQueuedPresent)
    {
        bool hasQueued = false;
        lock (_stateGate)
        {
            foreach (TranslationJobSnapshot snap in recovered)
            {
                if (snap.State == JobState.Queued) hasQueued = true;

                string rawJson = string.IsNullOrWhiteSpace(snap.OptionsJson) ? "{}" : snap.OptionsJson;
                PersistedJobPayload payload = ParsePersistedPayload(rawJson);
                TranslationProviderConfig provider = ResolveProviderForRecoveredJob(snap, payload, out _);

                _jobs[snap.Id] = new ManagedJob
                {
                    Snapshot = snap,
                    Options = payload.Options,
                    Provider = provider,
                    TermProvider = payload.TermProvider,
                    OptionsJson = rawJson
                };
            }
        }
        if (pauseQueueIfQueuedPresent && hasQueued)
        {
            _isPaused = true;
            _diagnosticLog?.Invoke("Queue paused (reason=recovery)");
        }
    }

    public async Task<TranslationJobSnapshot> EnqueueAsync(EnqueueJobCommand cmd, CancellationToken ct)
    {
        string jobId = $"{_clock.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid().ToString("N")[..6]}";
        var payload = new PersistedJobPayload(
            cmd.Options,
            cmd.Provider.Fields,
            cmd.Provider.SecretRefs,
            cmd.TermProvider);
        string optionsJson = JsonSerializer.Serialize(payload);
        var snapshot = new TranslationJobSnapshot(
            Id: jobId,
            Attempt: 1,
            ParentId: cmd.ParentId,
            State: JobState.Queued,
            Priority: cmd.Priority,
            InputPath: cmd.InputPath,
            InputSize: cmd.InputSize,
            InputModifiedUtc: cmd.InputModifiedUtc,
            InputPageCount: cmd.InputPageCount,
            OutputFolder: cmd.OutputFolder,
            EngineTag: _backend?.Engine.Tag ?? "none",
            ProviderProfileId: cmd.Provider.ProfileId,
            ProviderEngineType: cmd.Provider.EngineType,
            ProviderDisplayName: cmd.ProviderDisplayName,
            EnqueuedAt: _clock.UtcNow,
            StartedAt: null,
            FinishedAt: null,
            ProgressOverall: 0.0,
            ProgressStage: null,
            Error: null,
            Result: null,
            OptionsJson: optionsJson);

        var managed = new ManagedJob
        {
            Snapshot = snapshot,
            Options = cmd.Options,
            Provider = cmd.Provider,
            TermProvider = cmd.TermProvider,
            OptionsJson = optionsJson
        };

        await _jobStore.UpsertAsync(snapshot, optionsJson, ct).ConfigureAwait(false);
        lock (_stateGate)
        {
            _jobs[jobId] = managed;
        }

        _eventLog.LogJobEvent(jobId, Path.Combine(_jobsWorkRoot, jobId), "Information",
            $"Job enqueued: input={Path.GetFileName(cmd.InputPath)}, provider={cmd.Provider.EngineType}, priority={cmd.Priority}");

        NotifyChanged(snapshot);
        SignalScheduler();
        return snapshot;
    }

    public void PauseQueue(string reason = "user")
    {
        _isPaused = true;
        _diagnosticLog?.Invoke($"Queue paused (reason={reason})");
    }

    public void ResumeQueue()
    {
        _isPaused = false;
        _diagnosticLog?.Invoke("Queue resumed");
        SignalScheduler();
    }

    public bool MoveToTop(string jobId)
    {
        TranslationJobSnapshot? updated = null;
        string optionsJson = "{}";
        lock (_stateGate)
        {
            if (!_jobs.TryGetValue(jobId, out ManagedJob? target) || target.Snapshot.State != JobState.Queued)
                return false;
            int maxPrio = _jobs.Values.Where(j => j.Snapshot.State == JobState.Queued).Select(j => j.Snapshot.Priority).DefaultIfEmpty(0).Max();
            target.Snapshot = target.Snapshot with { Priority = maxPrio + 1 };
            updated = target.Snapshot;
            optionsJson = target.OptionsJson;
        }
        if (updated is not null)
        {
            _ = _jobStore.UpsertAsync(updated, optionsJson, CancellationToken.None);
            NotifyChanged(updated);
            return true;
        }
        return false;
    }

    public async Task<bool> CancelAsync(string jobId, CancellationToken ct)
    {
        ITranslationSession? sessionToCancel = null;
        TranslationJobSnapshot? updated = null;
        string optionsJson = "{}";

        lock (_stateGate)
        {
            if (!_jobs.TryGetValue(jobId, out ManagedJob? job)) return false;
            if (!JobStateMachine.TryTransition(job.Snapshot.State, JobTrigger.Cancel, out JobState next, out _))
                return false;

            job.Snapshot = job.Snapshot with
            {
                State = next,
                FinishedAt = next == JobState.Cancelled ? _clock.UtcNow : job.Snapshot.FinishedAt
            };
            updated = job.Snapshot;
            optionsJson = job.OptionsJson;
            sessionToCancel = job.ActiveSession;
        }

        if (updated is not null)
        {
            await _jobStore.UpsertAsync(updated, optionsJson, ct).ConfigureAwait(false);
            _eventLog.LogJobEvent(jobId, Path.Combine(_jobsWorkRoot, jobId), "Information",
                $"Cancel requested: state -> {updated.State}");
            NotifyChanged(updated);
            NotifyActivity();
        }

        if (sessionToCancel is not null)
        {
            await sessionToCancel.RequestCancelAsync(TimeSpan.FromSeconds(10), ct).ConfigureAwait(false);
        }
        return true;
    }

    public async Task<bool> RetryAsync(string jobId, CancellationToken ct)
    {
        TranslationJobSnapshot? updated = null;
        TranslationJobSnapshot? missingProfileErrorSnap = null;
        string optionsJson = "{}";

        lock (_stateGate)
        {
            if (!_jobs.TryGetValue(jobId, out ManagedJob? job)) return false;
            if (!JobStateMachine.TryTransition(job.Snapshot.State, JobTrigger.Retry, out JobState next, out _))
                return false;

            if (_providerProfileResolver is not null && job.Snapshot.ProviderProfileId is Guid pid)
            {
                PersistedJobPayload payload = ParsePersistedPayload(job.OptionsJson);
                TranslationProviderConfig resolvedProvider = ResolveProviderForRecoveredJob(job.Snapshot, payload, out bool profileMissing);
                if (profileMissing)
                {
                    job.Snapshot = job.Snapshot with
                    {
                        Error = new TranslationError(
                            ErrorCode.ProviderInvalid,
                            "Error.ProviderProfileNotFound",
                            null,
                            "번역 서비스 설정을 찾을 수 없음",
                            Retryable: false)
                    };
                    missingProfileErrorSnap = job.Snapshot;
                    optionsJson = job.OptionsJson;
                }
                else
                {
                    job.Provider = resolvedProvider;
                }
            }

            if (missingProfileErrorSnap is null)
            {
                job.CompletedBeforeCancel = false;
                job.Estimator = null;
                job.EtaDisplay = "계산 중";
                job.Snapshot = job.Snapshot with
                {
                    Attempt = job.Snapshot.Attempt + 1,
                    State = next,
                    StartedAt = null,
                    FinishedAt = null,
                    ProgressOverall = 0.0,
                    ProgressStage = null,
                    Error = null,
                    Result = null
                };
                updated = job.Snapshot;
                optionsJson = job.OptionsJson;
            }
        }

        if (missingProfileErrorSnap is not null)
        {
            await _jobStore.UpsertAsync(missingProfileErrorSnap, optionsJson, ct).ConfigureAwait(false);
            _eventLog.LogJobEvent(jobId, Path.Combine(_jobsWorkRoot, jobId), "Warning",
                "Retry blocked: 번역 서비스 설정을 찾을 수 없음");
            NotifyChanged(missingProfileErrorSnap);
            return false;
        }

        if (updated is not null)
        {
            await _jobStore.UpsertAsync(updated, optionsJson, ct).ConfigureAwait(false);
            _eventLog.LogJobEvent(jobId, Path.Combine(_jobsWorkRoot, jobId), "Information",
                $"Job retried from beginning (attempt={updated.Attempt})");
            NotifyChanged(updated);
            SignalScheduler();
            return true;
        }
        return false;
    }

    private static PersistedJobPayload ParsePersistedPayload(string rawJson)
    {
        if (string.IsNullOrWhiteSpace(rawJson) || rawJson == "{}")
        {
            return new PersistedJobPayload(new TranslationOptions());
        }

        try
        {
            using JsonDocument doc = JsonDocument.Parse(rawJson);
            if (doc.RootElement.ValueKind == JsonValueKind.Object &&
                doc.RootElement.TryGetProperty("Options", out _))
            {
                PersistedJobPayload? payload = JsonSerializer.Deserialize<PersistedJobPayload>(rawJson);
                if (payload is not null)
                {
                    return payload with { Options = payload.Options ?? new TranslationOptions() };
                }
            }

            TranslationOptions? legacyOpts = JsonSerializer.Deserialize<TranslationOptions>(rawJson);
            return new PersistedJobPayload(legacyOpts ?? new TranslationOptions());
        }
        catch
        {
            return new PersistedJobPayload(new TranslationOptions());
        }
    }

    private TranslationProviderConfig ResolveProviderForRecoveredJob(
        TranslationJobSnapshot snap,
        PersistedJobPayload payload,
        out bool profileMissing)
    {
        profileMissing = false;
        Guid profileId = snap.ProviderProfileId ?? SettingsService.DefaultSiliconFlowProfileId;

        if (_providerProfileResolver is not null && snap.ProviderProfileId is Guid pid)
        {
            ProviderProfile? profile = _providerProfileResolver(pid);
            if (profile is null)
            {
                profileMissing = true;
            }
            else
            {
                // Use current profile settings (Fields + SecretRefs); if Phase 4 quick-provider stored
                // extra SecretRefs while sharing the default profile ID, preserve those key references.
                IReadOnlyDictionary<string, JsonElement> fields = profile.Fields is { Count: > 0 }
                    ? profile.Fields
                    : (payload.ProviderFields ?? new Dictionary<string, JsonElement>());

                IReadOnlyDictionary<string, string>? secretRefs = profile.SecretRefs is { Count: > 0 }
                    ? profile.SecretRefs
                    : payload.ProviderSecretRefs;

                return new TranslationProviderConfig(
                    profile.Id,
                    string.Equals(profile.EngineType, snap.ProviderEngineType, StringComparison.OrdinalIgnoreCase)
                        ? profile.EngineType
                        : snap.ProviderEngineType,
                    fields,
                    secretRefs);
            }
        }

        return new TranslationProviderConfig(
            profileId,
            snap.ProviderEngineType,
            payload.ProviderFields ?? new Dictionary<string, JsonElement>(),
            payload.ProviderSecretRefs);
    }

    public int ClearTerminalFromMemory()
    {
        int removed = 0;
        lock (_stateGate)
        {
            var keys = _jobs.Where(kv => JobStateMachine.IsTerminalState(kv.Value.Snapshot.State)).Select(kv => kv.Key).ToList();
            foreach (string k in keys)
            {
                if (_jobs.Remove(k)) removed++;
            }
        }
        return removed;
    }

    private void SignalScheduler()
    {
        if (!_disposed)
        {
            try { _dispatchSignal.Release(); } catch { }
        }
    }

    private async Task SchedulerLoopAsync()
    {
        try
        {
            while (!_cts.IsCancellationRequested)
            {
                await _dispatchSignal.WaitAsync(_cts.Token).ConfigureAwait(false);

                while (!_isPaused && !_cts.IsCancellationRequested)
                {
                    ManagedJob? nextJob = TryDequeueNext();
                    if (nextJob is null) break;

                    string id = nextJob.Snapshot.Id;
                    Task runTask = Task.Run(() => ExecuteJobAsync(nextJob));
                    _runningTasks[id] = runTask;
                    _ = runTask.ContinueWith(_ =>
                    {
                        _runningTasks.TryRemove(id, out Task? _);
                        SignalScheduler();
                    }, TaskScheduler.Default);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Normal shutdown.
        }
    }

    private ManagedJob? TryDequeueNext()
    {
        lock (_stateGate)
        {
            if (_isPaused || _backend is null || _activeCount >= _maxConcurrentJobs)
                return null;

            ManagedJob? candidate = _jobs.Values
                .Where(j => j.Snapshot.State == JobState.Queued)
                .OrderByDescending(j => j.Snapshot.Priority)
                .ThenBy(j => j.Snapshot.EnqueuedAt)
                .FirstOrDefault();

            if (candidate is null) return null;
            if (!JobStateMachine.TryTransition(candidate.Snapshot.State, JobTrigger.SlotAcquired, out JobState next, out _))
                return null;

            _activeCount++;
            candidate.Estimator = new ProgressEstimator(_clock);
            candidate.EtaDisplay = "계산 중";
            candidate.Snapshot = candidate.Snapshot with
            {
                State = next,
                StartedAt = _clock.UtcNow,
                Error = null
            };
            return candidate;
        }
    }

    private async Task ExecuteJobAsync(ManagedJob job)
    {
        string jobId = job.Snapshot.Id;
        string jobRoot = Path.Combine(_jobsWorkRoot, jobId);
        string workOut = Path.Combine(jobRoot, "out");
        if (job.Snapshot.Attempt > 1 && Directory.Exists(workOut))
        {
            // Clean only the out\ scratch folder on retry; preserve job.log (attempt 1 + Recovered entries) in jobRoot.
            try { Directory.Delete(workOut, recursive: true); } catch { }
        }
        Directory.CreateDirectory(workOut);

        try
        {
            await _jobStore.UpsertAsync(job.Snapshot, job.OptionsJson, CancellationToken.None).ConfigureAwait(false);
            NotifyChanged(job.Snapshot);
            NotifyActivity();

            _eventLog.LogJobEvent(jobId, jobRoot, "Information",
                $"Job started (attempt={job.Snapshot.Attempt}, input={Path.GetFileName(job.Snapshot.InputPath)}, output={job.Snapshot.OutputFolder})");

            // Validate attached glossary files exist before starting engine
            string? glossaryMissingError = GlossaryService.ValidateAttachedPathsExist(job.Options.GlossaryPaths);
            if (!string.IsNullOrEmpty(glossaryMissingError))
            {
                TransitionState(job, JobTrigger.ErrorOccurred, out _);
                lock (_stateGate)
                {
                    job.Snapshot = job.Snapshot with
                    {
                        FinishedAt = _clock.UtcNow,
                        Error = new TranslationError(ErrorCode.InputNotFound, "Error.GlossaryNotFound", null, glossaryMissingError, Retryable: false)
                    };
                }
                await _jobStore.UpsertAsync(job.Snapshot, job.OptionsJson, CancellationToken.None).ConfigureAwait(false);
                _eventLog.LogJobEvent(jobId, jobRoot, "Error", glossaryMissingError);
                NotifyChanged(job.Snapshot);
                return;
            }

            // Resolve secrets in memory only
            var secrets = new Dictionary<string, string>(StringComparer.Ordinal);
            if (job.Provider.SecretRefs is not null)
            {
                foreach (var kv in job.Provider.SecretRefs)
                {
                    string? val = await _secretStore.GetAsync(kv.Value, CancellationToken.None).ConfigureAwait(false);
                    if (!string.IsNullOrEmpty(val)) secrets[kv.Key] = val;
                }
            }
            if (job.TermProvider?.SecretRefs is not null)
            {
                foreach (var kv in job.TermProvider.SecretRefs)
                {
                    string? val = await _secretStore.GetAsync(kv.Value, CancellationToken.None).ConfigureAwait(false);
                    if (!string.IsNullOrEmpty(val)) secrets["term__" + kv.Key] = val;
                }
            }

            var req = new TranslationRequest(
                JobId: jobId,
                InputPath: job.Snapshot.InputPath,
                WorkDir: workOut,
                Options: job.Options,
                Provider: job.Provider,
                TermProvider: job.TermProvider,
                Secrets: secrets);

            await using ITranslationSession session = await _backend!.StartTranslationAsync(req, CancellationToken.None).ConfigureAwait(false);
            lock (_stateGate) { job.ActiveSession = session; }

            string? lastLoggedStage = null;
            TranslationResult? rawResult = null;
            TranslationError? error = null;
            bool cancelled = false;

            await foreach (BackendEvent ev in session.ReadEventsAsync(CancellationToken.None).ConfigureAwait(false))
            {
                switch (ev)
                {
                    case ProgressEvent p:
                        await HandleProgressAsync(job, p.Progress, jobRoot, lastLoggedStage).ConfigureAwait(false);
                        lastLoggedStage = p.Progress.Stage;
                        break;

                    case ResultEvent r:
                        rawResult = r.Result;
                        break;

                    case CancelledEvent:
                        cancelled = true;
                        break;

                    case ErrorEvent e:
                        error = e.Error;
                        break;
                }
            }

            await session.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
            lock (_stateGate) { job.ActiveSession = null; }

            if (rawResult is not null)
            {
                bool movedToFinalizing = TransitionState(job, JobTrigger.ResultArrived, out bool completedBeforeCancel);
                if (movedToFinalizing)
                {
                    job.CompletedBeforeCancel = completedBeforeCancel;
                    await _jobStore.UpsertAsync(job.Snapshot, job.OptionsJson, CancellationToken.None).ConfigureAwait(false);
                    NotifyChanged(job.Snapshot);
                    NotifyActivity();
                }

                try
                {
                    IReadOnlyList<string> finalPaths = _finalizeOutputs(rawResult, job.Snapshot.OutputFolder, OutputConflictPolicy.Rename);
                    if (finalPaths.Count == 0)
                    {
                        throw new InvalidOperationException("No output files were produced.");
                    }

                    TranslationResult finalResult = rawResult with { FinalPaths = finalPaths };
                    TransitionState(job, JobTrigger.FinalizeSucceeded, out _);
                    lock (_stateGate)
                    {
                        job.Snapshot = job.Snapshot with
                        {
                            ProgressOverall = 100.0,
                            ProgressStage = "완료",
                            FinishedAt = _clock.UtcNow,
                            Result = finalResult
                        };
                    }
                    await _jobStore.UpsertAsync(job.Snapshot, job.OptionsJson, CancellationToken.None).ConfigureAwait(false);
                    _eventLog.LogJobEvent(jobId, jobRoot, "Information",
                        $"Job completed (completedBeforeCancel={job.CompletedBeforeCancel}): outputs=[{string.Join(", ", finalPaths)}]");
                    NotifyChanged(job.Snapshot);
                }
                catch (Exception ex)
                {
                    TransitionState(job, JobTrigger.FinalizeFailed, out _);
                    string safeDetail = RedactErrorDetail(ex.Message);
                    lock (_stateGate)
                    {
                        job.Snapshot = job.Snapshot with
                        {
                            FinishedAt = _clock.UtcNow,
                            Error = new TranslationError(ErrorCode.OutputMoveFailed, "Error.OutputMoveFailed", ex.GetType().Name, safeDetail, true)
                        };
                    }
                    await _jobStore.UpsertAsync(job.Snapshot, job.OptionsJson, CancellationToken.None).ConfigureAwait(false);
                    _eventLog.LogJobEvent(jobId, jobRoot, "Error", $"Finalizing failed: {safeDetail}");
                    NotifyChanged(job.Snapshot);
                }
            }
            else if (cancelled || job.Snapshot.State == JobState.CancelRequested)
            {
                TransitionState(job, JobTrigger.CancelledConfirmed, out _);
                lock (_stateGate)
                {
                    job.Snapshot = job.Snapshot with { FinishedAt = _clock.UtcNow };
                }
                await _jobStore.UpsertAsync(job.Snapshot, job.OptionsJson, CancellationToken.None).ConfigureAwait(false);
                _eventLog.LogJobEvent(jobId, jobRoot, "Information", "Job cancelled.");
                NotifyChanged(job.Snapshot);
            }
            else
            {
                TransitionState(job, JobTrigger.ErrorOccurred, out _);
                TranslationError rawErr = error ?? new TranslationError(ErrorCode.BridgeCrashed, "Error.BridgeCrashed", null, "Bridge exited without result.", true);
                TranslationError finalErr = rawErr with { Detail = RedactErrorDetail(rawErr.Detail) };
                lock (_stateGate)
                {
                    job.Snapshot = job.Snapshot with
                    {
                        FinishedAt = _clock.UtcNow,
                        Error = finalErr
                    };
                }
                await _jobStore.UpsertAsync(job.Snapshot, job.OptionsJson, CancellationToken.None).ConfigureAwait(false);
                _eventLog.LogJobEvent(jobId, jobRoot, "Error", $"Job failed ({finalErr.Code}): {finalErr.Detail}");
                NotifyChanged(job.Snapshot);
            }
        }
        catch (Exception ex)
        {
            TransitionState(job, JobTrigger.ErrorOccurred, out _);
            string safeExMsg = RedactErrorDetail(ex.Message);
            lock (_stateGate)
            {
                job.ActiveSession = null;
                job.Snapshot = job.Snapshot with
                {
                    FinishedAt = _clock.UtcNow,
                    Error = new TranslationError(ErrorCode.Unexpected, "Error.Unexpected", ex.GetType().Name, safeExMsg, true)
                };
            }
            await _jobStore.UpsertAsync(job.Snapshot, job.OptionsJson, CancellationToken.None).ConfigureAwait(false);
            _eventLog.LogJobEvent(jobId, jobRoot, "Error", $"Unhandled job exception: {safeExMsg}");
            NotifyChanged(job.Snapshot);
        }
        finally
        {
            lock (_stateGate)
            {
                _activeCount = Math.Max(0, _activeCount - 1);
            }
            NotifyActivity();
            SignalScheduler();
        }
    }

    private async Task HandleProgressAsync(ManagedJob job, TranslationProgress progress, string jobRoot, string? lastStage)
    {
        bool shouldPersist = false;
        bool stateChanged = false;
        TranslationJobSnapshot snap;

        lock (_stateGate)
        {
            if (job.Snapshot.State == JobState.Starting)
            {
                if (JobStateMachine.TryTransition(job.Snapshot.State, JobTrigger.FirstProgress, out JobState running, out _))
                {
                    job.Snapshot = job.Snapshot with { State = running };
                    shouldPersist = true;
                    stateChanged = true;
                }
            }

            ProgressEstimate est = (job.Estimator ??= new ProgressEstimator(_clock)).Update(progress.Overall);
            job.EtaDisplay = est.EtaDisplay;
            job.Snapshot = job.Snapshot with
            {
                ProgressOverall = est.DisplayOverall,
                ProgressStage = progress.Stage
            };
            snap = job.Snapshot;

            if (!shouldPersist && _clock.UtcNow - job.LastProgressPersistUtc >= TimeSpan.FromSeconds(2))
            {
                shouldPersist = true;
            }
            if (shouldPersist)
            {
                job.LastProgressPersistUtc = _clock.UtcNow;
            }
        }

        if (!string.Equals(lastStage, progress.Stage, StringComparison.Ordinal))
        {
            _eventLog.LogJobEvent(snap.Id, jobRoot, "Information",
                $"Stage changed: {progress.Stage} ({snap.ProgressOverall:F1}%)");
        }

        if (shouldPersist)
        {
            await _jobStore.UpsertAsync(snap, job.OptionsJson, CancellationToken.None).ConfigureAwait(false);
        }

        NotifyChanged(snap);
        if (stateChanged)
        {
            NotifyActivity();
        }
    }

    private bool TransitionState(ManagedJob job, JobTrigger trigger, out bool completedBeforeCancel)
    {
        lock (_stateGate)
        {
            if (JobStateMachine.TryTransition(job.Snapshot.State, trigger, out JobState next, out completedBeforeCancel))
            {
                job.Snapshot = job.Snapshot with { State = next };
                return true;
            }
            completedBeforeCancel = false;
            return false;
        }
    }

    private string RedactErrorDetail(string? detail)
        => _errorRedactor is not null ? _errorRedactor(detail) : (detail ?? string.Empty);

    private void NotifyChanged(TranslationJobSnapshot snapshot) => JobChanged?.Invoke(snapshot);

    private void NotifyActivity()
    {
        if (_activityCallback is null) return;
        List<TranslationJobSnapshot> active;
        lock (_stateGate)
        {
            active = _jobs.Values.Select(j => j.Snapshot).Where(s => JobStateMachine.IsActiveState(s.State)).ToList();
        }
        _activityCallback(active);
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        _cts.Cancel();
        try { await _schedulerTask.WaitAsync(TimeSpan.FromSeconds(3)).ConfigureAwait(false); } catch { }
        _dispatchSignal.Dispose();
        _cts.Dispose();
    }
}
