using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Windows.Data;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Data.Services;

namespace OnlineTestSystem.Wpf.ViewModels;

public partial class HistoryQueryViewModel : ObservableObject
{
    private readonly OnlineTestRepository _repo;
    private readonly ExcelReportExporter _exporter;

    public ObservableCollection<TestRecord> Records { get; } = new();

    /// <summary>记录列表的过滤视图，DataGrid 绑定它而非原始集合。</summary>
    public ICollectionView RecordView { get; }

    [ObservableProperty] private string _recordFilter = string.Empty;

    partial void OnRecordFilterChanged(string value) => RecordView.Refresh();

    // 查询条件：字段下拉 + 单一关键词 + 独立时间范围开关（不再用互斥单选）
    [ObservableProperty] private int _queryFieldIndex;
    [ObservableProperty] private string _keyword = string.Empty;
    [ObservableProperty] private bool _useTimeRange;
    [ObservableProperty] private DateTime _fromDate = DateTime.Today;
    [ObservableProperty] private DateTime _toDate = DateTime.Today.AddDays(1);
    [ObservableProperty] private string _statusText = string.Empty;

    private HistoryQueryType _lastQueryType = HistoryQueryType.All;
    private string? _lastKeyword;
    private DateTime? _lastFromDate;
    private DateTime? _lastToDate;
    private int _lastTotalCount;

    public HistoryQueryViewModel(OnlineTestRepository repo, ExcelReportExporter exporter)
    {
        _repo = repo;
        _exporter = exporter;

        RecordView = CollectionViewSource.GetDefaultView(Records);
        RecordView.Filter = obj =>
        {
            if (obj is not TestRecord r || string.IsNullOrWhiteSpace(RecordFilter)) return true;
            return r.RecId.Contains(RecordFilter, StringComparison.OrdinalIgnoreCase)
                || r.Sn.Contains(RecordFilter, StringComparison.OrdinalIgnoreCase)
                || r.ModelName.Contains(RecordFilter, StringComparison.OrdinalIgnoreCase);
        };
    }

    [RelayCommand]
    public async Task QueryAsync()
    {
        var type = QueryFieldIndex switch
        {
            1 => HistoryQueryType.ByRecId,
            2 => HistoryQueryType.BySn,
            3 => HistoryQueryType.ByModelName,
            _ => HistoryQueryType.All
        };
        string? kw = string.IsNullOrWhiteSpace(Keyword) ? null : Keyword.Trim();
        DateTime? from = UseTimeRange ? FromDate : null;
        DateTime? to = UseTimeRange ? ToDate : null;

        // 空关键词且未勾选时间范围时，明确提示而不是静默查全部。
        if (kw == null && !UseTimeRange)
        {
            StatusText = Loc.T("MsgQueryNeedCondition", "Enter a keyword or enable the time range.");
            Records.Clear();
            return;
        }

        _lastQueryType = type;
        _lastKeyword = kw;
        _lastFromDate = from;
        _lastToDate = to;

        var (list, total) = await _repo.QueryRecordsPagedAsync(type, kw, from, to, maxRows: 1000);
        _lastTotalCount = total;
        Records.Clear();
        foreach (var item in list) Records.Add(item);
        StatusText = total > Records.Count
            ? Loc.F("MsgHistoryPaged", "Showing latest {0} of {1} record(s). Export will include all {1} record(s).", Records.Count, total)
            : Loc.F("MsgHistoryFound", "Found {0} record(s).", Records.Count);
    }

    public async Task<string?> ExportToExcelAsync(string? customSavePath = null)
    {
        if (Records.Count == 0)
        {
            StatusText = Loc.T("MsgNoRecords", "No records to export.");
            return null;
        }

        var exportList = _lastTotalCount > Records.Count
            ? await _repo.QueryRecordsAsync(_lastQueryType, _lastKeyword, _lastFromDate, _lastToDate)
            : Records.ToList();

        string template = Path.Combine(AppContext.BaseDirectory, "Report", "IEC.xlsx");
        // 默认导出到可写目录（App 启动时解析）；单测等未启动 App 的场景回退到安装目录下的 Exports。
        string exportDir = string.IsNullOrWhiteSpace(App.ExportDirectory)
            ? Path.Combine(AppContext.BaseDirectory, "Exports")
            : App.ExportDirectory;
        Directory.CreateDirectory(exportDir);
        string target = customSavePath ?? Path.Combine(exportDir, $"{DateTime.Now:yyyyMMddHHmmss}.xlsx");

        _exporter.ExportRecords(exportList, template, target);
        StatusText = Loc.F("MsgExported", "Exported {0} record(s) to {1}", exportList.Count, target);
        return target;
    }
}
