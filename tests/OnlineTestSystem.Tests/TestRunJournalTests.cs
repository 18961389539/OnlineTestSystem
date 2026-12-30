using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Core.Services;

namespace OnlineTestSystem.Tests;

/// <summary>运行 Journal：强杀前的 Running、测量完成后的 ResultPending、收口后的删除。</summary>
public class TestRunJournalTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"ots_journal_{Guid.NewGuid():N}");

    [Fact]
    public async Task Journal_RoundTripsResultPendingAcrossRestart()
    {
        var journal = new TestRunJournal(_directory);
        string recId = TestRecordId.Create();

        await journal.BeginAsync(new TestRunJournalEntry
        {
            RecId = recId,
            ModelName = "C3003-B3",
            Sn = "SN-001",
            TotalSteps = 4
        });
        await journal.UpdateProgressAsync(recId, 2, 4, "Eta1");

        var record = new TestRecord
        {
            RecId = recId,
            Sn = "SN-001",
            ModelName = "C3003-B3",
            TestValue = "OK",
            TestQ = 42.5,
            AddTime = DateTime.Now
        };
        await journal.MarkResultPendingAsync(record, "{\"Run\":{\"RecId\":\"" + recId + "\"},\"Samples\":[]}");

        // 新实例模拟进程重启：必须能从磁盘读出 ResultPending 与完整结果快照。
        var afterRestart = new TestRunJournal(_directory);
        var unfinished = afterRestart.GetUnfinished();
        var entry = Assert.Single(unfinished);
        Assert.Equal(TestRunJournalState.ResultPending, entry.State);
        Assert.Equal(recId, entry.RecId);
        Assert.Contains("SN-001", entry.ResultJson);
        Assert.Contains("42.5", entry.ResultJson);
        // 原始数据快照也要跨重启保留：后台归档/入表未完成时靠它重放。
        Assert.Contains(recId, entry.RawRunDataJson ?? string.Empty);
        Assert.Contains("Samples", entry.RawRunDataJson ?? string.Empty);
    }

    [Fact]
    public async Task Journal_CompletedRunIsNoLongerUnfinished()
    {
        var journal = new TestRunJournal(_directory);
        string recId = TestRecordId.Create();

        await journal.BeginAsync(new TestRunJournalEntry { RecId = recId, ModelName = "M", Sn = "S" });
        await journal.MarkCompletedAsync(recId);

        var afterRestart = new TestRunJournal(_directory);
        Assert.Empty(afterRestart.GetUnfinished());
    }

    [Fact]
    public async Task Journal_AbortedRunIsNotReportedAsUnfinished()
    {
        var journal = new TestRunJournal(_directory);
        string recId = TestRecordId.Create();

        await journal.BeginAsync(new TestRunJournalEntry { RecId = recId, ModelName = "M", Sn = "S" });
        await journal.MarkAbortedAsync(recId, "cancelled");

        var afterRestart = new TestRunJournal(_directory);
        Assert.Empty(afterRestart.GetUnfinished());
    }

    [Fact]
    public void Journal_CorruptFileDoesNotBlockStartup()
    {
        Directory.CreateDirectory(_directory);
        File.WriteAllText(Path.Combine(_directory, "BROKEN.journal.json"), "{not-json");

        var journal = new TestRunJournal(_directory);
        Assert.Empty(journal.GetUnfinished());
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_directory)) Directory.Delete(_directory, recursive: true);
        }
        catch { }
    }
}