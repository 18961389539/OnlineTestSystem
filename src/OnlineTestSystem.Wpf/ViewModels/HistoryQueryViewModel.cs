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
    private CancellationTokenSource? _detailLoadCts;

    public HistoryDetailViewModel Detail { get; }

    public ObservableCollection<TestRecord> Records { get; } = new();

    /// <summary>记录列表的过滤视图，DataGrid 绑定它而非原始集合。</summary>
    public ICollectionView RecordView { get; }

    [ObservableProperty] private string _recordFilter = string.Empty;

    /// <summary>当前选中行：报告与标签打印的作用对象。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelectedRecord))]
    private TestRecord? _selectedRecord;

    public bool HasSelectedRecord => SelectedRecord != null;

    /// <summary>右侧详情抽屉是否展开。切换选中行时抽屉内容同步刷新。</summary>
    [ObservableProperty] private bool _isDetailOpen;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ExportVisibleScopeText))]
    private int _visibleRecordCount;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ExportAllScopeText))]
    private int _totalRecordCount;
    [ObservableProperty] private int _visibleOkCount;
    [ObservableProperty] private int _visibleNgCount;
    [ObservableProperty] private bool _filterNgOnly;
    [ObservableProperty] private string _resultCountText = string.Empty;
    [ObservableProperty] private bool _hasQueried;
    [ObservableProperty] private bool _exportAllMatching;

    public bool ShowEmptyState => !HasQueried || VisibleRecordCount == 0;
    public string EmptyStateTitle => HasQueried
        ? Loc.T("MsgHistoryNoResultTitle", "No matching records")
        : Loc.T("MsgHistoryInitialTitle", "No query results yet");
    public string EmptyStateHint => HasQueried
        ? Loc.T("MsgHistoryNoMatches", "No matching records. Adjust the query conditions or search text.")
        : Loc.T("MsgHistoryInitialHint", "Set a query field or time range, then click Query.");
    /// <summary>空状态提供一个立刻可用的动作，避免用户对着空表无从下手。</summary>
    public string EmptyStateActionText => Loc.T("MsgHistoryEmptyAction", "查询近 7 天");
    public System.Windows.Input.ICommand EmptyStateActionCommand => QuickLast7DaysCommand;
    public bool ExportVisibleOnly
    {
        get => !ExportAllMatching;
        set
        {
            if (value) ExportAllMatching = false;
        }
    }

    public string ExportVisibleScopeText => Loc.F("OptExportVisible", "Visible rows ({0})", VisibleRecordCount);
    public string ExportAllScopeText => Loc.F("OptExportAllMatching", "All query results ({0} at query time; ignores table filter)", TotalRecordCount);

    /// <summary>没有可见记录时导出无意义，按钮直接禁用，避免导出一张空表。</summary>
    public bool CanExport => VisibleRecordCount > 0;

    private bool _isUpdatingRecords;

    partial void OnRecordFilterChanged(string value)
    {
        ExportAllMatching = false;
        RecordView.Refresh();
        UpdateVisibleRecordCount();
    }

    partial void OnFilterNgOnlyChanged(bool value)
    {
        ExportAllMatching = false;
        RecordView.Refresh();
        UpdateVisibleRecordCount();
    }

    partial void OnSelectedRecordChanged(TestRecord? value)
    {
        if (value == null)
        {
            CancelDetailLoad();
            IsDetailOpen = false;
            return;
        }

        if (IsDetailOpen) _ = LoadDetailAsync(value, debounce: true);
    }

    private async Task LoadDetailAsync(TestRecord record, bool debounce)
    {
        CancelDetailLoad();
        var cts = new CancellationTokenSource();
        _detailLoadCts = cts;

        try
        {
            if (debounce) await Task.Delay(180, cts.Token);
            cts.Token.ThrowIfCancellationRequested();
            await Detail.LoadAsync(record, cts.Token);
        }
        catch (OperationCanceledException)
        {
            // 用户快速切换行或关闭抽屉，取消上一次加载即可。
        }
        finally
        {
            cts.Dispose();
            if (ReferenceEquals(_detailLoadCts, cts)) _detailLoadCts = null;
        }
    }

    private void CancelDetailLoad()
    {
        var cts = _detailLoadCts;
        _detailLoadCts = null;
        cts?.Cancel();
    }

    partial void OnExportAllMatchingChanged(bool value) => OnPropertyChanged(nameof(ExportVisibleOnly));

    partial void OnVisibleRecordCountChanged(int value)
    {
        ResultCountText = Loc.F("MsgHistoryVisibleCount", "Visible rows: {0}", value);
        OnPropertyChanged(nameof(ShowEmptyState));
        OnPropertyChanged(nameof(CanExport));
    }

    partial void OnHasQueriedChanged(bool value)
    {
        OnPropertyChanged(nameof(ShowEmptyState));
        OnPropertyChanged(nameof(EmptyStateTitle));
        OnPropertyChanged(nameof(EmptyStateHint));
    }

    // 查询条件：字段下拉 + 单一关键词 + 独立时间范围开关（不再用互斥单选）
    [ObservableProperty] private int _queryFieldIndex;
    [ObservableProperty] private string _keyword = string.Empty;
    [ObservableProperty] private bool _useTimeRange;
    // 默认给出近 7 天范围：首次勾选时间筛选时不会突然落到"今天"而把历史数据全部过滤掉
    [ObservableProperty] private DateTime _fromDate = DateTime.Today.AddDays(-7);
    [ObservableProperty] private DateTime _toDate = DateTime.Today;
    [ObservableProperty] private string _statusText = string.Empty;
    [ObservableProperty] private bool _hasStatusError;

    // 列显示分组：关键列（编号/条码/机型/判定）始终冻结，次要列按需显示
    [ObservableProperty] private bool _showMainMeasurements = true;
    [ObservableProperty] private bool _showSubMeasurements = true;
    [ObservableProperty] private bool _showExtraColumns = true;

    private HistoryQueryType _lastQueryType = HistoryQueryType.All;
    private string? _lastKeyword;
    private DateTime? _lastFromDate;
    private DateTime? _lastToDate;

    public HistoryQueryViewModel(
        OnlineTestRepository repo,
        ExcelReportExporter exporter,
        TestReportDataBuilder? reportBuilder = null)
    {
        _repo = repo;
        _exporter = exporter;
        Detail = new HistoryDetailViewModel(repo, reportBuilder);

        RecordView = CollectionViewSource.GetDefaultView(Records);
        RecordView.Filter = obj =>
        {
            if (obj is not TestRecord r) return false;
            if (FilterNgOnly && !string.Equals(r.TestValue, "NG", StringComparison.OrdinalIgnoreCase))
                return false;
            if (string.IsNullOrWhiteSpace(RecordFilter)) return true;
            return r.RecId.Contains(RecordFilter, StringComparison.OrdinalIgnoreCase)
                || r.Sn.Contains(RecordFilter, StringComparison.OrdinalIgnoreCase)
                || r.ModelName.Contains(RecordFilter, StringComparison.OrdinalIgnoreCase);
        };
        RecordView.CollectionChanged += (_, _) =>
        {
            if (!_isUpdatingRecords) UpdateVisibleRecordCount();
        };
        ResultCountText = Loc.F("MsgHistoryVisibleCount", "Visible rows: {0}", 0);
    }

    [RelayCommand]
    private async Task OpenDetailAsync()
    {
        if (SelectedRecord == null) return;

        IsDetailOpen = true;
        await LoadDetailAsync(SelectedRecord, debounce: false);
    }

    [RelayCommand]
    private void CloseDetail()
    {
        CancelDetailLoad();
        IsDetailOpen = false;
    }

    /// <summary>一键清空查询条件与结果，回到初始空状态。</summary>
    [RelayCommand]
    private void ResetConditions()
    {
        CancelDetailLoad();
        IsDetailOpen = false;
        QueryFieldIndex = 0;
        Keyword = string.Empty;
        UseTimeRange = false;
        FromDate = DateTime.Today.AddDays(-7);
        ToDate = DateTime.Today;
        FilterNgOnly = false;
        RecordFilter = string.Empty;
        ExportAllMatching = false;
        Records.Clear();
        HasQueried = false;
        TotalRecordCount = 0;
        UpdateVisibleRecordCount();
        SetStatus(string.Empty);
    }

    [RelayCommand]
    public async Task QueryAsync()
    {
        ExportAllMatching = false;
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
            SetStatus(Loc.T("MsgQueryNeedCondition", "Enter a keyword or enable the time range."), isError: true);
            HasQueried = false;
            TotalRecordCount = 0;
            Records.Clear();
            UpdateVisibleRecordCount();
            return;
        }

        if (UseTimeRange && FromDate.Date > ToDate.Date)
        {
            SetStatus(Loc.T("MsgHistoryInvalidDateRange", "The start date must be on or before the end date."), isError: true);
            HasQueried = false;
            TotalRecordCount = 0;
            Records.Clear();
            UpdateVisibleRecordCount();
            return;
        }

        var (list, total) = await _repo.QueryRecordsPagedAsync(type, kw, from, to, maxRows: 1000);
        _lastQueryType = type;
        _lastKeyword = kw;
        _lastFromDate = from;
        _lastToDate = to;
        TotalRecordCount = total;
        _isUpdatingRecords = true;
        try
        {
            Records.Clear();
            foreach (var item in list) Records.Add(item);
        }
        finally
        {
            _isUpdatingRecords = false;
        }
        RecordView.Refresh();
        HasQueried = true;
        UpdateVisibleRecordCount();
        SetStatus(total > Records.Count
            ? Loc.F("MsgHistoryPaged", "Showing latest {0} of {1} record(s). Table search only filters loaded records.", Records.Count, total)
            : Loc.F("MsgHistoryFound", "Found {0} record(s).", Records.Count));
    }

    private void SetStatus(string message, bool isError = false)
    {
        StatusText = message;
        HasStatusError = isError;
    }

    private void UpdateVisibleRecordCount()
    {
        int total = 0, ok = 0, ng = 0;
        foreach (var item in RecordView)
        {
            total++;
            if (item is TestRecord r && string.Equals(r.TestValue, "OK", StringComparison.OrdinalIgnoreCase))
                ok++;
            else
                ng++;
        }
        VisibleRecordCount = total;
        VisibleOkCount = ok;
        VisibleNgCount = ng;
    }

    [RelayCommand]
    private Task QuickTodayAsync()
    {
        UseTimeRange = true;
        FromDate = DateTime.Today;
        ToDate = DateTime.Today;
        return QueryAsync();
    }

    [RelayCommand]
    private Task QuickLast7DaysAsync()
    {
        UseTimeRange = true;
        FromDate = DateTime.Today.AddDays(-6);
        ToDate = DateTime.Today;
        return QueryAsync();
    }

    [RelayCommand]
    private Task QuickThisMonthAsync()
    {
        UseTimeRange = true;
        FromDate = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1);
        ToDate = DateTime.Today;
        return QueryAsync();
    }

    /// <summary>
    /// 生成报告数据：限值优先取记录内的规格快照；旧记录没有快照时回退到同名机型。
    /// </summary>
    public async Task<TestReportData> BuildReportAsync(TestRecord record, ReportTexts texts, string softwareVersion)
    {
        var model = await _repo.GetModelByNameAsync(record.ModelName);
        return new TestReportDataBuilder().Build(record, model, texts, softwareVersion);
    }

    public Task<AppRuntimeSettings> GetRuntimeSettingsAsync() => _repo.GetRuntimeSettingsAsync();

    public string? GetExportUnavailableReason()    {
        if (!HasQueried)
            return Loc.T("MsgExportNoRecords", "No records to export. Please click Query first.");
        if (TotalRecordCount == 0)
            return Loc.T("MsgNoQueryResults", "The last query returned no records. Adjust the query conditions.");
        if (!ExportAllMatching && VisibleRecordCount == 0)
            return Loc.T("MsgNoVisibleRecords", "No visible records to export. Change the table filter or choose all query results.");
        return null;
    }

    public async Task<string?> ExportToExcelAsync(string? customSavePath = null)
    {
        var unavailableReason = GetExportUnavailableReason();
        if (unavailableReason != null)
        {
            SetStatus(unavailableReason, isError: true);
            return null;
        }

        var exportList = ExportAllMatching
            ? TotalRecordCount > Records.Count
                ? await _repo.QueryRecordsAsync(_lastQueryType, _lastKeyword, _lastFromDate, _lastToDate)
                : Records.ToList()
            : RecordView.Cast<TestRecord>().ToList();

        if (exportList.Count == 0)
        {
            SetStatus(Loc.T("MsgExportQueryResultsChanged", "No matching records remain to export. Please query again."), isError: true);
            return null;
        }

        string template = Path.Combine(AppContext.BaseDirectory, "Report", "IEC.xlsx");
        // 默认导出到可写目录（App 启动时解析）；单测等未启动 App 的场景回退到安装目录下的 Exports。
        string exportDir = string.IsNullOrWhiteSpace(App.ExportDirectory)
            ? Path.Combine(AppContext.BaseDirectory, "Exports")
            : App.ExportDirectory;
        Directory.CreateDirectory(exportDir);
        string target = customSavePath ?? Path.Combine(exportDir, $"{DateTime.Now:yyyyMMddHHmmss}.xlsx");

        _exporter.ExportRecords(exportList, template, target,
            Loc.T("XlsxSheetRawRecords", "Raw Records"));
        SetStatus(Loc.F("MsgExported", "Exported {0} record(s) to {1}", exportList.Count, target));
        return target;
    }
}
