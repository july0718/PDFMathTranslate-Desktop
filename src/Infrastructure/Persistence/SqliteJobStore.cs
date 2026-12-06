using System.Text.Json;
using Microsoft.Data.Sqlite;
using PDFMathTranslate.Core.Abstractions;
using PDFMathTranslate.Core.Domain;
using PDFMathTranslate.Infrastructure.Logging;

namespace PDFMathTranslate.Infrastructure.Persistence;

/// <summary>
/// SQLite job and history persistence (09_DATA_AND_SETTINGS.md §4).
/// WAL mode, PRAGMA user_version = 1, transactional writes, redacted error details,
/// and corrupt-DB backup + rebuild.
/// </summary>
public sealed class SqliteJobStore : IJobStore
{
    private readonly string _dbPath;
    private readonly string _connectionString;
    private readonly LogRedactor _redactor;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public string DatabasePath => _dbPath;
    public bool LastInitRecoveredFromCorruption { get; private set; }
    public string? LastCorruptBackupPath { get; private set; }

    public SqliteJobStore(string userDataRoot, LogRedactor? redactor = null)
    {
        string dir = Path.GetFullPath(userDataRoot);
        Directory.CreateDirectory(dir);
        _dbPath = Path.Combine(dir, "jobs.db");
        _redactor = redactor ?? new LogRedactor();
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = _dbPath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Shared,
            Pooling = false
        }.ToString();
    }

    public async Task InitializeAsync(CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            LastInitRecoveredFromCorruption = false;
            LastCorruptBackupPath = null;

            try
            {
                await InitializeSchemaInternalAsync(ct).ConfigureAwait(false);
                string integrity = await CheckIntegrityInternalAsync(ct).ConfigureAwait(false);
                if (!string.Equals(integrity, "ok", StringComparison.OrdinalIgnoreCase))
                {
                    throw new SqliteException($"PRAGMA integrity_check failed: {integrity}", 11);
                }
            }
            catch (SqliteException)
            {
                BackupCorruptDatabase();
                await InitializeSchemaInternalAsync(ct).ConfigureAwait(false);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<string> CheckIntegrityAsync(CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await CheckIntegrityInternalAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task UpsertAsync(TranslationJobSnapshot job, string optionsJson, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await using var conn = new SqliteConnection(_connectionString);
            await conn.OpenAsync(ct).ConfigureAwait(false);
            await using var tx = (SqliteTransaction)await conn.BeginTransactionAsync(ct).ConfigureAwait(false);

            bool isNewJob;
            await using (var existsCmd = conn.CreateCommand())
            {
                existsCmd.Transaction = tx;
                existsCmd.CommandText = "SELECT 1 FROM jobs WHERE id = $id LIMIT 1;";
                existsCmd.Parameters.AddWithValue("$id", job.Id);
                isNewJob = await existsCmd.ExecuteScalarAsync(ct).ConfigureAwait(false) is null;
            }

            await using (var cmd = conn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = """
                    INSERT INTO jobs (
                        id, attempt, parent_id, state, priority,
                        input_path, input_size, input_mtime, input_page_count,
                        output_folder, engine_tag,
                        provider_profile_id, provider_engine_type, provider_display_name,
                        options_json, enqueued_at, started_at, finished_at,
                        progress_overall, progress_stage,
                        error_code, error_message, error_detail,
                        token_usage_json, total_seconds
                    ) VALUES (
                        $id, $attempt, $parent_id, $state, $priority,
                        $input_path, $input_size, $input_mtime, $input_page_count,
                        $output_folder, $engine_tag,
                        $provider_profile_id, $provider_engine_type, $provider_display_name,
                        $options_json, $enqueued_at, $started_at, $finished_at,
                        $progress_overall, $progress_stage,
                        $error_code, $error_message, $error_detail,
                        $token_usage_json, $total_seconds
                    )
                    ON CONFLICT(id) DO UPDATE SET
                        attempt = excluded.attempt,
                        state = excluded.state,
                        priority = excluded.priority,
                        started_at = excluded.started_at,
                        finished_at = excluded.finished_at,
                        progress_overall = excluded.progress_overall,
                        progress_stage = excluded.progress_stage,
                        error_code = excluded.error_code,
                        error_message = excluded.error_message,
                        error_detail = excluded.error_detail,
                        token_usage_json = excluded.token_usage_json,
                        total_seconds = excluded.total_seconds;
                    """;

                cmd.Parameters.AddWithValue("$id", job.Id);
                cmd.Parameters.AddWithValue("$attempt", job.Attempt);
                cmd.Parameters.AddWithValue("$parent_id", (object?)job.ParentId ?? DBNull.Value);
                cmd.Parameters.AddWithValue("$state", job.State.ToString());
                cmd.Parameters.AddWithValue("$priority", job.Priority);
                cmd.Parameters.AddWithValue("$input_path", job.InputPath);
                cmd.Parameters.AddWithValue("$input_size", (object?)job.InputSize ?? DBNull.Value);
                cmd.Parameters.AddWithValue("$input_mtime", (object?)job.InputModifiedUtc?.ToString("O") ?? DBNull.Value);
                cmd.Parameters.AddWithValue("$input_page_count", (object?)job.InputPageCount ?? DBNull.Value);
                cmd.Parameters.AddWithValue("$output_folder", job.OutputFolder);
                cmd.Parameters.AddWithValue("$engine_tag", job.EngineTag);
                cmd.Parameters.AddWithValue("$provider_profile_id", (object?)job.ProviderProfileId?.ToString() ?? DBNull.Value);
                cmd.Parameters.AddWithValue("$provider_engine_type", job.ProviderEngineType);
                cmd.Parameters.AddWithValue("$provider_display_name", job.ProviderDisplayName);
                cmd.Parameters.AddWithValue("$options_json", string.IsNullOrEmpty(optionsJson) ? "{}" : optionsJson);
                cmd.Parameters.AddWithValue("$enqueued_at", job.EnqueuedAt.ToString("O"));
                cmd.Parameters.AddWithValue("$started_at", (object?)job.StartedAt?.ToString("O") ?? DBNull.Value);
                cmd.Parameters.AddWithValue("$finished_at", (object?)job.FinishedAt?.ToString("O") ?? DBNull.Value);
                cmd.Parameters.AddWithValue("$progress_overall", (object?)job.ProgressOverall ?? DBNull.Value);
                cmd.Parameters.AddWithValue("$progress_stage", (object?)job.ProgressStage ?? DBNull.Value);
                cmd.Parameters.AddWithValue("$error_code", (object?)job.Error?.Code.ToString() ?? DBNull.Value);
                cmd.Parameters.AddWithValue("$error_message", (object?)job.Error?.MessageKey ?? DBNull.Value);
                string? safeErrorDetail = job.Error?.Detail is not null ? _redactor.Redact(job.Error.Detail) : null;
                cmd.Parameters.AddWithValue("$error_detail", (object?)safeErrorDetail ?? DBNull.Value);
                cmd.Parameters.AddWithValue("$token_usage_json",
                    job.Result?.TokenUsage is not null ? JsonSerializer.Serialize(job.Result.TokenUsage) : DBNull.Value);
                cmd.Parameters.AddWithValue("$total_seconds", (object?)job.Result?.TotalSeconds ?? DBNull.Value);

                await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }

            if (job.Result?.FinalPaths is { Count: > 0 } finalPaths)
            {
                await using var del = conn.CreateCommand();
                del.Transaction = tx;
                del.CommandText = "DELETE FROM job_outputs WHERE job_id = $id;";
                del.Parameters.AddWithValue("$id", job.Id);
                await del.ExecuteNonQueryAsync(ct).ConfigureAwait(false);

                int idx = 0;
                foreach (string path in finalPaths)
                {
                    idx++;
                    string kind = InferOutputKind(path, idx);
                    long? size = File.Exists(path) ? new FileInfo(path).Length : null;
                    await using var ins = conn.CreateCommand();
                    ins.Transaction = tx;
                    ins.CommandText = "INSERT OR REPLACE INTO job_outputs (job_id, kind, path, size) VALUES ($id, $kind, $path, $size);";
                    ins.Parameters.AddWithValue("$id", job.Id);
                    ins.Parameters.AddWithValue("$kind", kind);
                    ins.Parameters.AddWithValue("$path", path);
                    ins.Parameters.AddWithValue("$size", (object?)size ?? DBNull.Value);
                    await ins.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
                }
            }

            // Persist attached glossary paths into job_glossaries strictly ONCE on initial job registration
            // (never DELETE/INSERT on subsequent progress/state UpsertAsync calls).
            if (isNewJob)
            {
                IReadOnlyList<string> glossaryPaths = ExtractGlossaryPaths(optionsJson);
                foreach (string gp in glossaryPaths)
                {
                    await using var insG = conn.CreateCommand();
                    insG.Transaction = tx;
                    insG.CommandText = "INSERT INTO job_glossaries (job_id, glossary_path) VALUES ($id, $gp);";
                    insG.Parameters.AddWithValue("$id", job.Id);
                    insG.Parameters.AddWithValue("$gp", gp);
                    await insG.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
                }
            }

            await tx.CommitAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<TranslationJobSnapshot?> GetByIdAsync(string jobId, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await using var conn = new SqliteConnection(_connectionString);
            await conn.OpenAsync(ct).ConfigureAwait(false);
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT * FROM jobs WHERE id = $id;";
            cmd.Parameters.AddWithValue("$id", jobId);

            await using SqliteDataReader reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            if (!await reader.ReadAsync(ct).ConfigureAwait(false)) return null;
            TranslationJobSnapshot snap = ReadSnapshot(reader);
            await reader.CloseAsync().ConfigureAwait(false);

            List<string> outputs = await ReadOutputsAsync(conn, jobId, ct).ConfigureAwait(false);
            if (outputs.Count > 0)
            {
                snap = snap with
                {
                    Result = (snap.Result ?? new TranslationResult(null, null, null, null, null, 0, null, null)) with
                    {
                        FinalPaths = outputs
                    }
                };
            }
            return snap;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<IReadOnlyList<TranslationJobSnapshot>> ListAsync(JobState? stateFilter, int limit, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var results = new List<TranslationJobSnapshot>();
            await using var conn = new SqliteConnection(_connectionString);
            await conn.OpenAsync(ct).ConfigureAwait(false);

            await using var cmd = conn.CreateCommand();
            if (stateFilter.HasValue)
            {
                cmd.CommandText = "SELECT * FROM jobs WHERE state = $state ORDER BY enqueued_at DESC LIMIT $limit;";
                cmd.Parameters.AddWithValue("$state", stateFilter.Value.ToString());
            }
            else
            {
                cmd.CommandText = "SELECT * FROM jobs ORDER BY enqueued_at DESC LIMIT $limit;";
            }
            cmd.Parameters.AddWithValue("$limit", Math.Max(1, limit));

            await using SqliteDataReader reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                results.Add(ReadSnapshot(reader));
            }
            await reader.CloseAsync().ConfigureAwait(false);

            for (int i = 0; i < results.Count; i++)
            {
                List<string> outputs = await ReadOutputsAsync(conn, results[i].Id, ct).ConfigureAwait(false);
                if (outputs.Count > 0)
                {
                    results[i] = results[i] with
                    {
                        Result = (results[i].Result ?? new TranslationResult(null, null, null, null, null, 0, null, null)) with
                        {
                            FinalPaths = outputs
                        }
                    };
                }
            }

            return results;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<IReadOnlyList<string>> ListJobGlossariesAsync(string jobId, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var list = new List<string>();
            await using var conn = new SqliteConnection(_connectionString);
            await conn.OpenAsync(ct).ConfigureAwait(false);
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT glossary_path FROM job_glossaries WHERE job_id = $id;";
            cmd.Parameters.AddWithValue("$id", jobId);
            await using SqliteDataReader r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await r.ReadAsync(ct).ConfigureAwait(false))
            {
                list.Add(r.GetString(0));
            }
            return list;
        }
        finally
        {
            _gate.Release();
        }
    }

    private static IReadOnlyList<string> ExtractGlossaryPaths(string? optionsJson)
    {
        if (string.IsNullOrWhiteSpace(optionsJson) || optionsJson == "{}") return Array.Empty<string>();
        try
        {
            using JsonDocument doc = JsonDocument.Parse(optionsJson);
            JsonElement optsEl = doc.RootElement.TryGetProperty("Options", out JsonElement wrapped)
                ? wrapped
                : doc.RootElement;
            if (optsEl.ValueKind == JsonValueKind.Object &&
                optsEl.TryGetProperty("GlossaryPaths", out JsonElement arr) &&
                arr.ValueKind == JsonValueKind.Array)
            {
                return arr.EnumerateArray()
                    .Where(e => e.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(e.GetString()))
                    .Select(e => e.GetString()!)
                    .ToList();
            }
        }
        catch { }
        return Array.Empty<string>();
    }

    public async Task DeleteAsync(string jobId, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await using var conn = new SqliteConnection(_connectionString);
            await conn.OpenAsync(ct).ConfigureAwait(false);
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "PRAGMA foreign_keys = ON; DELETE FROM jobs WHERE id = $id;";
            cmd.Parameters.AddWithValue("$id", jobId);
            await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task InitializeSchemaInternalAsync(CancellationToken ct)
    {
        await using var conn = new SqliteConnection(_connectionString);
        await conn.OpenAsync(ct).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            PRAGMA journal_mode = WAL;
            PRAGMA synchronous = NORMAL;
            PRAGMA foreign_keys = ON;

            CREATE TABLE IF NOT EXISTS jobs (
                id TEXT PRIMARY KEY,
                attempt INTEGER NOT NULL DEFAULT 1,
                parent_id TEXT NULL,
                state TEXT NOT NULL,
                priority INTEGER NOT NULL DEFAULT 0,
                input_path TEXT NOT NULL,
                input_size INTEGER,
                input_mtime TEXT,
                input_page_count INTEGER NULL,
                output_folder TEXT NOT NULL,
                engine_tag TEXT NOT NULL,
                babeldoc_version TEXT,
                bridge_version TEXT,
                provider_profile_id TEXT,
                provider_engine_type TEXT,
                provider_display_name TEXT,
                options_json TEXT NOT NULL,
                enqueued_at TEXT NOT NULL,
                started_at TEXT,
                finished_at TEXT,
                progress_overall REAL,
                progress_stage TEXT,
                error_code TEXT,
                error_message TEXT,
                error_detail TEXT,
                token_usage_json TEXT,
                total_seconds REAL
            );
            CREATE INDEX IF NOT EXISTS ix_jobs_state ON jobs(state);
            CREATE INDEX IF NOT EXISTS ix_jobs_finished ON jobs(finished_at DESC);

            CREATE TABLE IF NOT EXISTS job_outputs (
                job_id TEXT NOT NULL REFERENCES jobs(id) ON DELETE CASCADE,
                kind TEXT NOT NULL,
                path TEXT NOT NULL,
                size INTEGER,
                sha256 TEXT NULL,
                PRIMARY KEY(job_id, kind)
            );

            CREATE TABLE IF NOT EXISTS job_glossaries (
                job_id TEXT NOT NULL,
                glossary_path TEXT NOT NULL
            );

            PRAGMA user_version = 1;
            """;
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private async Task<string> CheckIntegrityInternalAsync(CancellationToken ct)
    {
        await using var conn = new SqliteConnection(_connectionString);
        await conn.OpenAsync(ct).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "PRAGMA integrity_check;";
        object? scalar = await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
        return scalar?.ToString() ?? "unknown";
    }

    private void BackupCorruptDatabase()
    {
        SqliteConnection.ClearAllPools();
        if (!File.Exists(_dbPath)) return;
        string ts = DateTimeOffset.UtcNow.ToString("yyyyMMdd-HHmmssfff");
        string backup = Path.Combine(Path.GetDirectoryName(_dbPath)!, $"jobs.corrupt-{ts}.db");
        File.Move(_dbPath, backup, overwrite: true);
        TryDeleteIfExists(_dbPath + "-wal");
        TryDeleteIfExists(_dbPath + "-shm");
        LastInitRecoveredFromCorruption = true;
        LastCorruptBackupPath = backup;
    }

    private static void TryDeleteIfExists(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }

    private static async Task<List<string>> ReadOutputsAsync(SqliteConnection conn, string jobId, CancellationToken ct)
    {
        var list = new List<string>();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT path FROM job_outputs WHERE job_id = $id ORDER BY kind;";
        cmd.Parameters.AddWithValue("$id", jobId);
        await using SqliteDataReader r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false))
        {
            list.Add(r.GetString(0));
        }
        return list;
    }

    private static TranslationJobSnapshot ReadSnapshot(SqliteDataReader r)
    {
        string id = r.GetString(r.GetOrdinal("id"));
        int attempt = r.GetInt32(r.GetOrdinal("attempt"));
        string? parentId = GetNullableString(r, "parent_id");
        JobState state = Enum.TryParse<JobState>(r.GetString(r.GetOrdinal("state")), out JobState s) ? s : JobState.Failed;
        int priority = r.GetInt32(r.GetOrdinal("priority"));
        string inputPath = r.GetString(r.GetOrdinal("input_path"));
        long? inputSize = GetNullableLong(r, "input_size");
        DateTimeOffset? inputMtime = ParseNullableDate(GetNullableString(r, "input_mtime"));
        int? inputPages = GetNullableInt(r, "input_page_count");
        string outputFolder = r.GetString(r.GetOrdinal("output_folder"));
        string engineTag = r.GetString(r.GetOrdinal("engine_tag"));
        Guid? profileId = Guid.TryParse(GetNullableString(r, "provider_profile_id"), out Guid g) ? g : null;
        string providerType = GetNullableString(r, "provider_engine_type") ?? "SiliconFlowFree";
        string providerName = GetNullableString(r, "provider_display_name") ?? providerType;
        DateTimeOffset enqueuedAt = ParseNullableDate(r.GetString(r.GetOrdinal("enqueued_at"))) ?? DateTimeOffset.UtcNow;
        DateTimeOffset? startedAt = ParseNullableDate(GetNullableString(r, "started_at"));
        DateTimeOffset? finishedAt = ParseNullableDate(GetNullableString(r, "finished_at"));
        double? progressOverall = GetNullableDouble(r, "progress_overall");
        string? progressStage = GetNullableString(r, "progress_stage");

        TranslationError? error = null;
        string? errCodeStr = GetNullableString(r, "error_code");
        if (!string.IsNullOrWhiteSpace(errCodeStr) && Enum.TryParse<ErrorCode>(errCodeStr, out ErrorCode errCode))
        {
            error = new TranslationError(
                errCode,
                GetNullableString(r, "error_message") ?? $"Error.{errCode}",
                null,
                GetNullableString(r, "error_detail") ?? string.Empty,
                Retryable: true);
        }

        TranslationResult? result = null;
        double? totalSeconds = GetNullableDouble(r, "total_seconds");
        string? tokenJson = GetNullableString(r, "token_usage_json");
        if (totalSeconds.HasValue || !string.IsNullOrWhiteSpace(tokenJson))
        {
            TokenUsage? tokens = null;
            if (!string.IsNullOrWhiteSpace(tokenJson))
            {
                try { tokens = JsonSerializer.Deserialize<TokenUsage>(tokenJson); } catch { }
            }
            result = new TranslationResult(null, null, null, null, null, totalSeconds ?? 0, null, tokens);
        }

        string? optionsJson = GetNullableString(r, "options_json");

        return new TranslationJobSnapshot(
            id, attempt, parentId, state, priority, inputPath, inputSize, inputMtime, inputPages,
            outputFolder, engineTag, profileId, providerType, providerName,
            enqueuedAt, startedAt, finishedAt, progressOverall, progressStage, error, result, optionsJson);
    }

    private static string InferOutputKind(string path, int index)
    {
        string name = Path.GetFileName(path).ToLowerInvariant();
        if (name.Contains("mono")) return "Mono";
        if (name.Contains("dual")) return "Dual";
        if (name.EndsWith(".csv", StringComparison.Ordinal)) return "AutoGlossary";
        return $"Output{index}";
    }

    private static string? GetNullableString(SqliteDataReader r, string col)
    {
        int ord = r.GetOrdinal(col);
        return r.IsDBNull(ord) ? null : r.GetString(ord);
    }

    private static int? GetNullableInt(SqliteDataReader r, string col)
    {
        int ord = r.GetOrdinal(col);
        return r.IsDBNull(ord) ? null : r.GetInt32(ord);
    }

    private static long? GetNullableLong(SqliteDataReader r, string col)
    {
        int ord = r.GetOrdinal(col);
        return r.IsDBNull(ord) ? null : r.GetInt64(ord);
    }

    private static double? GetNullableDouble(SqliteDataReader r, string col)
    {
        int ord = r.GetOrdinal(col);
        return r.IsDBNull(ord) ? null : r.GetDouble(ord);
    }

    private static DateTimeOffset? ParseNullableDate(string? raw)
        => !string.IsNullOrWhiteSpace(raw) && DateTimeOffset.TryParse(raw, out DateTimeOffset dt) ? dt : null;
}
