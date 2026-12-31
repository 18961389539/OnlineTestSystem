using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Core.Services;


namespace OnlineTestSystem.Data.Services;

/// <summary>
/// 一次启动恢复的结果。所有字段都是「事实汇报」，界面据此提示，不做任何设备动作。
/// </summary>
public sealed record ResultRecoveryReport(
    int PendingSaved,
    int PendingRemaining,
    string? PendingError,
    int JournalRecordsRecovered,
    int JournalAlreadyPersisted,
    IReadOnlyList<TestRunJournalEntry> IncompleteTests,
    IReadOnlyList<TestRunJournalEntry> ResultPendingTests,
    string? Error)
{
    public bool HasIncompleteTests => IncompleteTests.Count > 0;

    public bool HasPendingResults => PendingRemaining > 0 || ResultPendingTests.Count > 0;
}

/// <summary>
/// 结果恢复服务：把「运行 Journal」与「文件待补存队列」对账后统一恢复。
///
/// 恢复顺序是刻意设计的：
/// 1. 先处理 ResultPending Journal：测量已完成但结果尚未确认落库的记录，优先重新入队；
/// 2. 再重放 PendingResultStore：数据库恢复后按 RecId 幂等写入；
/// 3. 最后只汇报仍处于 Running 的未完成测试——这类运行没有可信测量结果，
///    只能提示人工确认，绝不自动恢复设备动作，也绝不伪造一条测试记录。
/// </summary>
public sealed class ResultRecoveryService
{
    // 与 TestRunJournal 的序列化选项保持一致：枚举以字符串保存，日志可读且跨版本稳定。
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly IDbContextFactory<Db.AppDbContext> _factory;
    private readonly OnlineTestRepository _repo;
    private readonly PendingResultStore _pending;
    private readonly TestRunJournal _journal;
    private readonly TestRunArchiveStore _archive;
    private readonly RawDataSpoolStore? _rawSpool;

    public ResultRecoveryService(
        IDbContextFactory<Db.AppDbContext> factory,
        OnlineTestRepository repo,
        PendingResultStore pending,
        TestRunJournal journal,
        TestRunArchiveStore? archive = null,
        RawDataSpoolStore? rawSpool = null)
    {
        _factory = factory;
        _repo = repo;
        _pending = pending;
        _journal = journal;
        _archive = archive ?? new TestRunArchiveStore();
        _rawSpool = rawSpool;
    }

    public async Task<ResultRecoveryReport> RecoverAsync(CancellationToken ct = default)
    {
        int recovered = 0;
        int alreadyPersisted = 0;
        string? error = null;

        var unfinished = _journal.GetUnfinished();
        foreach (var entry in unfinished.Where(x => x.State == TestRunJournalState.ResultPending))
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                string? entryDirectory = null;
                if (string.IsNullOrWhiteSpace(entry.ResultJson) || string.IsNullOrWhiteSpace(entry.RawRunDataJson))
                {
                    string candidate = _journal.GetEntryDirectory(entry.RecId);
                    if (Directory.Exists(candidate)) entryDirectory = candidate;
                }
                RecoveryEntryOutcome outcome = await RecoverPendingEntryAsync(
                    entry, entryDirectory, () => _journal.MarkCompletedAsync(entry.RecId, ct), ct);
                if (outcome == RecoveryEntryOutcome.Recovered) recovered++;
                else if (outcome == RecoveryEntryOutcome.AlreadyPersisted) alreadyPersisted++;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                // 数据库不可用不代表数据丢了：Journal 保留 ResultJson，下次启动继续尝试。
                // 数据层不依赖 Serilog；错误原文随报告返回，由界面层写日志。
                error ??= ex.Message;
            }
        }

        // Journal 写失败时原始数据落在独立 spool；同样在启动恢复里重放。
        if (_rawSpool != null)
        {
            var journalWithRaw = unfinished
                .Where(x => x.State == TestRunJournalState.ResultPending
                            && !string.IsNullOrWhiteSpace(x.RawRunDataJson))
                .Select(x => x.RecId)
                .ToHashSet(StringComparer.Ordinal);

            foreach (var (entryDirectory, spoolEntry) in _rawSpool.ReadRawEntries())
            {
                ct.ThrowIfCancellationRequested();
                if (string.IsNullOrWhiteSpace(spoolEntry.RecId) || journalWithRaw.Contains(spoolEntry.RecId))
                    continue;
                if (spoolEntry.State != TestRunJournalState.ResultPending)
                {
                    JournalFileStore.TryDeleteDirectory(entryDirectory);
                    continue;
                }

                try
                {
                    RecoveryEntryOutcome outcome = await RecoverPendingEntryAsync(
                        spoolEntry,
                        entryDirectory,
                        () =>
                        {
                            JournalFileStore.TryDeleteDirectory(entryDirectory);
                            return Task.CompletedTask;
                        },
                        ct);
                    if (outcome == RecoveryEntryOutcome.Recovered) recovered++;
                    else if (outcome == RecoveryEntryOutcome.AlreadyPersisted) alreadyPersisted++;
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    error ??= ex.Message;
                }
            }
        }

        // 重放文件队列。仓储方法本身按 RecId 幂等，重复执行不会多写正式记录。
        PendingReplayResult replay;
        try
        {
            replay = await _pending.ReplayAsync(
                record => _repo.RecordTestResultAndUpdateStatsAsync(record, ct),
                ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {

            replay = new PendingReplayResult(0, _pending.Count(), ex);
        }

        var remaining = _journal.GetUnfinished();
        return new ResultRecoveryReport(
            PendingSaved: replay.Saved,
            PendingRemaining: replay.Remaining,
            PendingError: replay.Error?.Message,
            JournalRecordsRecovered: recovered,
            JournalAlreadyPersisted: alreadyPersisted,
            IncompleteTests: remaining.Where(x => x.State == TestRunJournalState.Running).ToList(),
            ResultPendingTests: remaining.Where(x => x.State == TestRunJournalState.ResultPending).ToList(),
            Error: error ?? replay.Error?.Message);
    }

    private enum RecoveryEntryOutcome
    {
        Skipped,
        Recovered,
        AlreadyPersisted
    }

    private async Task<RecoveryEntryOutcome> RecoverPendingEntryAsync(
        TestRunJournalEntry entry,
        string? entryDirectory,
        Func<Task> complete,
        CancellationToken ct)
    {
        if (entryDirectory != null)
            JournalFileStore.VerifyIntegrityOrThrow(entryDirectory, entry);

        TestRecord? record;
        if (!string.IsNullOrWhiteSpace(entry.ResultJson))
        {
            record = JsonSerializer.Deserialize<TestRecord>(entry.ResultJson, JsonOptions);
        }
        else if (entryDirectory != null)
        {
            record = await JournalFileStore.ReadResultAsync(
                JournalFileStore.ResultPath(entryDirectory), ct);
        }
        else
        {
            return RecoveryEntryOutcome.Skipped; // 保留在 ResultPendingTests 中，交由人工判断
        }

        if (record == null || string.IsNullOrWhiteSpace(record.RecId))
            return RecoveryEntryOutcome.Skipped;

        // 原始运行数据（采样曲线/步骤/事件/快照）走后台队列持久化：Journal 目录或旧版快照保存了原始数据，
        // 后台未完成（或失败）就崩溃时在这里重放。必须先于主记录收口——收口会删除 Journal。
        bool hasLegacyRaw = !string.IsNullOrWhiteSpace(entry.RawRunDataJson);
        string? rawPath = entryDirectory != null ? JournalFileStore.RawPath(entryDirectory) : null;
        bool hasNewRaw = rawPath != null && File.Exists(rawPath);
        if (hasLegacyRaw || hasNewRaw)
        {
            bool rawPersisted;
            await using (var db = await _factory.CreateDbContextAsync(ct))
            {
                rawPersisted = await db.TestRuns.AsNoTracking()
                    .AnyAsync(x => x.RecId == record.RecId, ct);
            }

            if (!rawPersisted)
            {
                TestRunData? runData;
                if (hasLegacyRaw)
                {
                    runData = JsonSerializer.Deserialize<TestRunData>(
                        entry.RawRunDataJson!, TestRunArchiveStore.JsonOptions);
                    if (runData?.Run == null)
                        throw new InvalidDataException("Journal raw run data snapshot is invalid.");
                    if (string.IsNullOrWhiteSpace(runData.Run.RecId))
                        runData.Run.RecId = record.RecId;
                    // 归档先于入表：数据库行存在即代表归档文件与校验和已落盘。
                    await _archive.SaveJsonAsync(runData, entry.RawRunDataJson!, ct);
                }
                else
                {
                    runData = await JournalFileStore.ReadRawDataAsync(rawPath!, ct);
                    if (runData?.Run == null)
                        throw new InvalidDataException("Journal raw data file is invalid.");
                    if (string.IsNullOrWhiteSpace(runData.Run.RecId))
                        runData.Run.RecId = record.RecId;
                    await _archive.SaveRawFileAsync(runData, rawPath!, ct);
                }
                await _repo.SaveTestRunAsync(runData, ct);
            }
        }

        // 先查库：覆盖「数据库写入成功但进程在删除 Journal 之前崩溃」的场景。
        await using (var db = await _factory.CreateDbContextAsync(ct))
        {
            bool exists = await db.TestRecords.AsNoTracking()
                .AnyAsync(x => x.RecId == record.RecId, ct);
            if (exists)
            {
                await complete();
                return RecoveryEntryOutcome.AlreadyPersisted;
            }
        }

        // 库中没有：先把记录落到独立的待补存文件，确认文件存在后再删除 Journal。
        await _pending.EnqueueAsync(record, ct);
        await complete();
        return RecoveryEntryOutcome.Recovered;
    }
}