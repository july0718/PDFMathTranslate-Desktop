using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

/// <summary>
/// Cross-process fail-closed activity registry shared between net48 (Updater/Maintenance/Setup)
/// and net10.0-windows (WPF App) (12_SECURITY_AND_RECOVERY.md §1.1).
/// Acquires and releases the named Mutex strictly on a dedicated owner thread so async callers
/// never encounter cross-thread ReleaseMutex ApplicationException.
/// </summary>
public sealed class ActivityRegistry : IDisposable
{
    public sealed class ActiveJobEntry
    {
        public string Id { get; set; }
        public string State { get; set; }
        public string Since { get; set; }
    }

    private readonly string _installRoot;
    private readonly string _userDataRoot;
    private readonly string _mutexName;
    private readonly string _activityFilePath;
    private readonly object _queueLock = new object();
    private readonly Queue<Action> _queue = new Queue<Action>();
    private readonly AutoResetEvent _signal = new AutoResetEvent(false);
    private readonly Thread _ownerThread;
    private Mutex _mutex;
    private bool _holdingMutex;
    private bool _stopRequested;
    private bool _disposed;

    public string MutexName { get { return _mutexName; } }
    public string ActivityFilePath { get { return _activityFilePath; } }

    public ActivityRegistry(string installRoot, string userDataRoot)
    {
        if (string.IsNullOrWhiteSpace(installRoot)) throw new ArgumentException("installRoot is required.", "installRoot");
        if (string.IsNullOrWhiteSpace(userDataRoot)) throw new ArgumentException("userDataRoot is required.", "userDataRoot");

        _installRoot = Path.GetFullPath(installRoot);
        _userDataRoot = Path.GetFullPath(userDataRoot);
        _mutexName = ComputeMutexName(_installRoot);
        _activityFilePath = Path.Combine(_userDataRoot, "run", "activity.json");

        _ownerThread = new Thread(OwnerThreadLoop)
        {
            IsBackground = true,
            Name = "PmtActivityMutexOwner"
        };
        _ownerThread.Start();
    }

    public static string ComputeMutexName(string installRoot)
    {
        string normalized = Path.GetFullPath(installRoot).TrimEnd('\\', '/').ToUpperInvariant();
        byte[] bytes = Encoding.UTF8.GetBytes(normalized);
        byte[] hash;
        using (var sha = SHA256.Create())
        {
            hash = sha.ComputeHash(bytes);
        }
        var sb = new StringBuilder(16);
        for (int i = 0; i < 8; i++)
        {
            sb.Append(hash[i].ToString("x2"));
        }
        return "Local\\PDFMathTranslateDesktop.Activity." + sb.ToString();
    }

    public void UpdateActivity(IList<ActiveJobEntry> activeJobs, bool legacyWebUiActive)
    {
        bool isBusy = (activeJobs != null && activeJobs.Count > 0) || legacyWebUiActive;
        var jobsSnapshot = new List<Dictionary<string, object>>();
        if (activeJobs != null)
        {
            foreach (var j in activeJobs)
            {
                if (j == null) continue;
                jobsSnapshot.Add(new Dictionary<string, object>
                {
                    { "id", j.Id ?? "" },
                    { "state", j.State ?? "" },
                    { "since", j.Since ?? DateTime.UtcNow.ToString("O") }
                });
            }
        }

        RunOnOwnerThread(() =>
        {
            if (isBusy)
            {
                AcquireMutexOnOwnerThread();
                WriteActivityFile(jobsSnapshot, legacyWebUiActive);
            }
            else
            {
                TryDeleteActivityFile();
                ReleaseMutexOnOwnerThread();
            }
        });
    }

    public void ClearActivity()
    {
        UpdateActivity(null, false);
    }

    /// <summary>
    /// Checks whether any translation job or legacy WebUI is active for installRoot.
    /// - AbandonedMutexException -> owner died: releases mutex and returns true (idle).
    /// - Orphan activity.json without mutex holder -> returns true (idle).
    /// - Any other exception or undetermined state -> fail-closed (returns false).
    /// </summary>
    public static bool EnsureIdle(string installRoot, string userDataRoot, out string reason)
    {
        reason = null;
        if (string.IsNullOrWhiteSpace(installRoot))
        {
            reason = "설치 경로를 확인할 수 없어 안전을 위해 작업을 차단했습니다.";
            return false;
        }

        try
        {
            string fullRoot = Path.GetFullPath(installRoot);
            string mutexName = ComputeMutexName(fullRoot);
            bool createdNew;
            using (var mutex = new Mutex(false, mutexName, out createdNew))
            {
                bool acquired = false;
                try
                {
                    acquired = mutex.WaitOne(50, false);
                }
                catch (AbandonedMutexException)
                {
                    // Previous owner terminated abnormally; we now own the mutex -> release and treat as idle.
                    acquired = true;
                }

                if (acquired)
                {
                    try { mutex.ReleaseMutex(); } catch { }
                    return true;
                }
            }

            reason = ReadBusyReason(userDataRoot);
            return false;
        }
        catch (Exception ex)
        {
            // Fail-closed: if activity state cannot be determined, block destructive operations.
            reason = "활동 상태를 확인할 수 없어 안전을 위해 차단했습니다: " + ex.Message;
            return false;
        }
    }

    private static string ReadBusyReason(string userDataRoot)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(userDataRoot))
            {
                string path = Path.Combine(Path.GetFullPath(userDataRoot), "run", "activity.json");
                if (File.Exists(path))
                {
                    var dict = JsonCompat.DeserializeDictionary(File.ReadAllText(path, Encoding.UTF8));
                    if (dict != null)
                    {
                        object legacyObj;
                        if (dict.TryGetValue("legacyWebUi", out legacyObj) && legacyObj is bool && (bool)legacyObj)
                        {
                            return "레거시 WebUI 서버가 실행 중입니다.";
                        }
                        object jobsObj;
                        if (dict.TryGetValue("jobs", out jobsObj))
                        {
                            var arr = jobsObj as object[];
                            if (arr != null && arr.Length > 0)
                            {
                                return "번역 작업 " + arr.Length + "건이 진행 중입니다.";
                            }
                        }
                    }
                }
            }
        }
        catch
        {
            // Fall through to generic busy message.
        }
        return "번역 작업이 진행 중입니다.";
    }

    private void RunOnOwnerThread(Action work)
    {
        if (_disposed) return;
        Exception caught = null;
        using (var done = new ManualResetEventSlim(false))
        {
            lock (_queueLock)
            {
                if (_stopRequested) return;
                _queue.Enqueue(() =>
                {
                    try { work(); }
                    catch (Exception ex) { caught = ex; }
                    finally { done.Set(); }
                });
            }
            _signal.Set();
            done.Wait();
        }
        if (caught != null) throw caught;
    }

    private void OwnerThreadLoop()
    {
        try
        {
            while (true)
            {
                Action next = null;
                lock (_queueLock)
                {
                    if (_queue.Count > 0)
                    {
                        next = _queue.Dequeue();
                    }
                    else if (_stopRequested)
                    {
                        break;
                    }
                }

                if (next != null)
                {
                    next();
                }
                else
                {
                    _signal.WaitOne(250);
                }
            }
        }
        finally
        {
            TryDeleteActivityFile();
            ReleaseMutexOnOwnerThread();
            if (_mutex != null)
            {
                try { _mutex.Dispose(); } catch { }
                _mutex = null;
            }
        }
    }

    private void AcquireMutexOnOwnerThread()
    {
        if (_holdingMutex) return;
        if (_mutex == null)
        {
            bool createdNew;
            _mutex = new Mutex(false, _mutexName, out createdNew);
        }
        try
        {
            if (_mutex.WaitOne(TimeSpan.FromSeconds(5), false))
            {
                _holdingMutex = true;
            }
        }
        catch (AbandonedMutexException)
        {
            _holdingMutex = true;
        }
    }

    private void ReleaseMutexOnOwnerThread()
    {
        if (!_holdingMutex || _mutex == null) return;
        try { _mutex.ReleaseMutex(); } catch { }
        _holdingMutex = false;
    }

    private void WriteActivityFile(List<Dictionary<string, object>> jobs, bool legacyWebUi)
    {
        try
        {
            string dir = Path.GetDirectoryName(_activityFilePath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            var payload = new Dictionary<string, object>
            {
                { "pid", Process.GetCurrentProcess().Id },
                { "jobs", jobs.ToArray() },
                { "legacyWebUi", legacyWebUi },
                { "updatedAt", DateTime.UtcNow.ToString("O") }
            };
            string tmp = _activityFilePath + ".tmp";
            File.WriteAllText(tmp, JsonCompat.Serialize(payload), new UTF8Encoding(false));
            if (File.Exists(_activityFilePath))
            {
                File.Replace(tmp, _activityFilePath, null);
            }
            else
            {
                File.Move(tmp, _activityFilePath);
            }
        }
        catch
        {
            // Activity file is advisory; mutex is the authoritative lock.
        }
    }

    private void TryDeleteActivityFile()
    {
        try
        {
            if (File.Exists(_activityFilePath)) File.Delete(_activityFilePath);
        }
        catch { }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        lock (_queueLock)
        {
            _stopRequested = true;
        }
        _signal.Set();
        try { _ownerThread.Join(3000); } catch { }
        _signal.Dispose();
    }
}
