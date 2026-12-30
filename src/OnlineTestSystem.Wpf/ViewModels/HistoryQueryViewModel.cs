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
    private const int PageSize = 1000;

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
    [NotifyPropertyChangedFor(nameof(CanExportNow))]
    private int _visibleRecordCount;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ExportAllScopeText))]
    [NotifyPropertyChangedFor(nameof(CanLoadMore))]
    [NotifyPropertyChangedFor(nameof(CanExportNow))]
    private int _totalRecordCount;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ResultCountText))]
    private int _queryOkCount;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ResultCountText))]
    private int _queryNgCount;
    [ObservableProperty] private int _visibleOkCount;
    [ObservableProperty] private int _visibleNgCount;
    [ObservableProperty] private bool _filterNgOnly;

    /// <summary>标准筛选下拉索引：0 = 全部，1 = CN，2 = EU，3 = US。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StandardFilterCode))]
    private int _standardFilterIndex;

    public string? StandardFilterCode => StandardFilterIndex switch
    {
        1 => "CN",
        2 => "EU",
        3 => "US",
        _ => null
    };
    [ObservableProperty] private bool _hasQualityDrilldown;
    [ObservableProperty] private string _qualityDrilldownText = string.Empty;
    [ObservableProperty] private bool _isNgOnlyLocked;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanLoadMore))]
    private bool _isLoadingMore;

    public bool CanLoadMore => HasQueried && Records.Count < TotalRecordCount && !IsLoadingMore && !QueryCommand.IsRunning;
    [ObservableProperty] private string _resultCountText = string.Empty;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanLoadMore))]
    private bool _hasQueried;
    [ObservableProperty] private bool _exportAllMatching;

    // 导出全部匹配时的后台执行状态：进度、取消与按钮可用性
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanExportNow))]
    private bool _isExporting;
    [ObservableProperty] private int _exportProgress;
    [ObservableProperty] private string _exportProgressText = string.Empty;

    private CancellationTokenSource? _exportCts;

    /// <summary>导出阈值：导出全部匹配超过该条数时在 UI 层二次确认。</summary>
    public const int ExportConfirmThreshold = 5000;

    public bool CanExportNow => CanExport && !IsExporting;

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
    private bool _isResetting;
    private bool _isApplyingQualityDrilldown;
    private QualityDrilldownRequest? _qualityDrilldown;
    private HistoryRecordQuery? _lastHistoryQuery;

    partial void OnRecordFilterChanged(string value)
    {
        ExportAllMatching = false;
        RecordView.Refresh();
        UpdateVisibleRecordCount();
    }

    /// <summary>清空数据库查询关键词（上方）。</summary>
    [RelayCommand]
    private void ClearKeyword() => Keyword = string.Empty;

    /// <summary>清空表内二次筛选关键词（下方，仅影响已加载行）。</summary>
    [RelayCommand]
    private void ClearRecordFilter() => RecordFilter = string.Empty;

    partial void OnFilterNgOnlyChanged(bool value)
    {
        if (_isResetting || _isApplyingQualityDrilldown) return;
        ExportAllMatching = false;
        RecordView.Refresh();
        UpdateVisibleRecordCount();
        // NG 现在是数据库层条件：已有查询结果时立即重查，避免和分页口径不一致。
        if (!HasQueried || QueryCommand.IsRunning) return;
        if (HasQualityDrilldown && _lastHistoryQuery != null)
        {
            _lastHistoryQuery = _lastHistoryQuery with { Result = value ? "NG" : null };
            if (_qualityDrilldown != null)
            {
                _qualityDrilldown = _qualityDrilldown with { Result = value ? "NG" : null };
                QualityDrilldownText = BuildQualityDrilldownText(_qualityDrilldown);
            }
            _ = RefreshAsync();
        }
        else
        {
            _ = QueryAsync();
        }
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
        ResultCountText = Loc.F(
            "MsgHistoryResultScope",
            "可见 {0} · 已加载 {1} · 查询命中 {2}（OK {3} / NG {4}）",
            value, Records.Count, TotalRecordCount, QueryOkCount, QueryNgCount);
        OnPropertyChanged(nameof(ShowEmptyState));
        OnPropertyChanged(nameof(CanExport));
    }

    partial void OnTotalRecordCountChanged(int value)
    {
        OnPropertyChanged(nameof(ResultCountText));
        OnPropertyChanged(nameof(CanLoadMore));
    }

    partial void OnHasQueriedChanged(bool value)
    {
        OnPropertyChanged(nameof(ShowEmptyState));
        OnPropertyChanged(nameof(EmptyStateTitle));
        OnPropertyChanged(nameof(EmptyStateHint));
        OnPropertyChanged(nameof(CanLoadMore));
        OnPropertyChanged(nameof(CanRefresh));
        RefreshCommand?.NotifyCanExecuteChanged();
    }

    // 查询条件：字段下拉 + 单一关键词 + 独立时间范围开关（不再用互斥单选）
    [ObservableProperty] private int _queryFieldIndex;
    [ObservableProperty] private string _keyword = string.Empty;
    [ObservableProperty] private bool _useTimeRange;
    // 默认与“近 7 天”快捷范围一致（今天在内共 7 天）：首次勾选时间筛选不会落到“今天”而过滤掉历史数据
    [ObservableProperty] private DateTime _fromDate = DateTime.Today.AddDays(-6);
    [ObservableProperty] private DateTime _toDate = DateTime.Today;
    [ObservableProperty] private string _statusText = string.Empty;
    [ObservableProperty] private bool _hasStatusError;

    // 列显示分组：关键列（编号/条码/机型/判定）始终冻结，次要列按需显示
    [ObservableProperty] private bool _showMainMeasurements = true;
    [ObservableProperty] private bool _showSubMeasurements = true;
    [ObservableProperty] private bool _showExtraColumns = true;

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
        ResultCountText = Loc.F(
            "MsgHistoryResultScope",
            "可见 {0} · 已加载 {1} · 查询命中 {2}（OK {3} / NG {4}）",
            0, 0, 0, 0, 0);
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
        _isResetting = true;
        try
        {
            CancelDetailLoad();
            IsDetailOpen = false;
            QueryFieldIndex = 0;
            Keyword = string.Empty;
            UseTimeRange = false;
            FromDate = DateTime.Today.AddDays(-6);
            ToDate = DateTime.Today;
            FilterNgOnly = false;
            StandardFilterIndex = 0;
            RecordFilter = string.Empty;
            ExportAllMatching = false;
            Records.Clear();
            HasQueried = false;
            TotalRecordCount = 0;
            QueryOkCount = 0;
            QueryNgCount = 0;
            _lastHistoryQuery = null;
            ClearQualityDrilldown();
            UpdateVisibleRecordCount();
            SetStatus(string.Empty);
            OnPropertyChanged(nameof(CanLoadMore));
        }
        finally
        {
            _isResetting = false;
        }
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

        // 空关键词、未勾选时间范围、未勾选仅看 NG 且未选标准时，明确提示而不是静默查全部。
        if (kw == null && !UseTimeRange && !FilterNgOnly && StandardFilterCode == null)
        {
            SetStatus(Loc.T("MsgQueryNeedConditionNg", "Enter a keyword, enable the time range, or enable NG-only."), isError: true);
            HasQueried = false;
            TotalRecordCount = 0;
            QueryOkCount = 0;
            QueryNgCount = 0;
            Records.Clear();
            UpdateVisibleRecordCount();
            return;
        }

        if (UseTimeRange && FromDate.Date > ToDate.Date)
        {
            SetStatus(Loc.T("MsgHistoryInvalidDateRange", "The start date must be on or before the end date."), isError: true);
            HasQueried = false;
            TotalRecordCount = 0;
            QueryOkCount = 0;
            QueryNgCount = 0;
            Records.Clear();
            UpdateVisibleRecordCount();
            return;
        }

        ClearQualityDrilldown();
        var query = new HistoryRecordQuery(
            QueryType: type,
            Keyword: kw,
            FromInclusive: UseTimeRange ? FromDate.Date : null,
            ToExclusive: UseTimeRange ? ToDate.Date.AddDays(1) : null,
            Result: FilterNgOnly ? "NG" : null,
            Standard: StandardFilterCode);
        await ExecuteQueryAsync(query);
    }

    /// <summary>
    /// 用上次的条件重新查询数据库：新测试完成后无需重填条件即可刷新。
    /// 未查询过或查询进行中时不执行，避免误触发无条件的全量查询。
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanRefresh))]
    private async Task RefreshAsync()
    {
        if (!HasQueried || _lastHistoryQuery == null) return;
        ExportAllMatching = false;
        await ExecuteQueryAsync(_lastHistoryQuery);
    }

    public bool CanRefresh => HasQueried && !QueryCommand.IsRunning && RefreshCommand?.IsRunning != true;

    /// <summary>分页加载下一批：统计口径仍以全量查询结果为准。</summary>
    [RelayCommand]
    private async Task LoadMoreAsync()
    {
        if (!CanLoadMore) return;
        IsLoadingMore = true;
        try
        {
            if (_lastHistoryQuery == null) return;
            var page = await _repo.QueryRecordsPageAsync(
                _lastHistoryQuery,
                maxRows: PageSize,
                skipRows: Records.Count);
            _isUpdatingRecords = true;
            try
            {
                foreach (var item in page.Records) Records.Add(item);
            }
            finally
            {
                _isUpdatingRecords = false;
            }
            RecordView.Refresh();
            TotalRecordCount = page.TotalCount;
            QueryOkCount = page.OkCount;
            QueryNgCount = page.NgCount;
            UpdateVisibleRecordCount();
            SetStatus(page.TotalCount > Records.Count
                ? Loc.F("MsgHistoryPaged", "Showing latest {0} of {1} record(s). Use Load more for older rows; table search only filters loaded records.", Records.Count, page.TotalCount)
                : Loc.F("MsgHistoryFound", "Found {0} record(s).", Records.Count));
        }
        catch (Exception ex)
        {
            SetStatus(Loc.F("MsgHistoryLoadMoreFailed", "Failed to load more records: {0}", ex.Message), isError: true);
        }
        finally
        {
            IsLoadingMore = false;
            OnPropertyChanged(nameof(CanLoadMore));
        }
    }

    /// <summary>接收质量统计页的结构化下钻条件，并保留原始精确时间和规格版本。</summary>
    public async Task ApplyQualityDrilldownAsync(
        QualityDrilldownRequest request,
        CancellationToken ct = default)
    {
        if (request.ToExclusive <= request.FromInclusive)
            throw new ArgumentException("Quality drilldown end must be later than start.", nameof(request));

        _isApplyingQualityDrilldown = true;
        try
        {
            _qualityDrilldown = request;
            HasQualityDrilldown = true;
            IsNgOnlyLocked = request.ItemMustBeNg || !string.IsNullOrWhiteSpace(request.Result);
            QueryFieldIndex = string.IsNullOrWhiteSpace(request.ModelName) ? 0 : 3;
            Keyword = request.ModelName?.Trim() ?? string.Empty;
            UseTimeRange = true;
            FromDate = request.FromInclusive.Date;
            ToDate = request.ToExclusive.AddTicks(-1).Date;
            FilterNgOnly = string.Equals(request.Result, "NG", StringComparison.OrdinalIgnoreCase);
            StandardFilterIndex = request.Standard?.Trim().ToUpperInvariant() switch
            {
                "CN" => 1,
                "EU" => 2,
                "US" => 3,
                _ => 0
            };
            RecordFilter = string.Empty;
            QualityDrilldownText = BuildQualityDrilldownText(request);

            var query = new HistoryRecordQuery(
                FromInclusive: request.FromInclusive,
                ToExclusive: request.ToExclusive,
                ModelName: request.ModelName,
                LineNum: request.LineNum,
                Result: request.Result,
                ItemKey: request.ItemKey,
                ItemMustBeNg: request.ItemMustBeNg,
                SpecVersionKey: request.SpecVersionKey,
                Standard: string.IsNullOrWhiteSpace(request.Standard) ? null : request.Standard.Trim(),
                RecId: request.RecId);
            await ExecuteQueryAsync(query, ct);
        }
        finally
        {
            _isApplyingQualityDrilldown = false;
        }
    }

    [RelayCommand]
    private async Task ClearQualityDrilldownAsync()
    {
        ClearQualityDrilldown();
        await QueryAsync();
    }

    /// <summary>语言切换后重建下钻说明，不重新查询数据库。</summary>
    public void RefreshLocalizedText()
    {
        if (_qualityDrilldown != null)
            QualityDrilldownText = BuildQualityDrilldownText(_qualityDrilldown);
    }

    private async Task ExecuteQueryAsync(
        HistoryRecordQuery query,
        CancellationToken ct = default)
    {
        ExportAllMatching = false;
        var page = await _repo.QueryRecordsPageAsync(query, PageSize, 0, ct);
        _lastHistoryQuery = query;
        SelectedRecord = null;
        IsDetailOpen = false;
        TotalRecordCount = page.TotalCount;
        QueryOkCount = page.OkCount;
        QueryNgCount = page.NgCount;

        _isUpdatingRecords = true;
        try
        {
            Records.Clear();
            foreach (var record in page.Records) Records.Add(record);
        }
        finally
        {
            _isUpdatingRecords = false;
        }

        RecordView.Refresh();
        HasQueried = true;
        UpdateVisibleRecordCount();
        OnPropertyChanged(nameof(CanLoadMore));
        SetStatus(page.TotalCount > Records.Count
            ? Loc.F("MsgHistoryPaged", "Showing latest {0} of {1} record(s). Use Load more for older rows; table search only filters loaded records.", Records.Count, page.TotalCount)
            : Loc.F("MsgHistoryFound", "Found {0} record(s).", Records.Count));
    }

    private void ClearQualityDrilldown()
    {
        _qualityDrilldown = null;
        HasQualityDrilldown = false;
        QualityDrilldownText = string.Empty;
        IsNgOnlyLocked = false;
    }

    private static string BuildQualityDrilldownText(QualityDrilldownRequest request)
    {
        var parts = new List<string>
        {
            request.Source switch
            {
                QualityDrilldownSource.NgReason => Loc.T("QaDrillSourceReason", "NG reason"),
                QualityDrilldownSource.Capability => Loc.T("QaDrillSourceCapability", "Process capability"),
                QualityDrilldownSource.Alert => Loc.T("QaDrillSourceAlert", "Quality alert"),
                QualityDrilldownSource.Spc => Loc.T("QaDrillSourceSpc", "SPC control chart"),
                _ => Loc.T("QaDrillSourceBucket", "Yield group")
            },
            $"{request.FromInclusive:yyyy-MM-dd HH:mm:ss} ~ {request.ToExclusive.AddTicks(-1):yyyy-MM-dd HH:mm:ss}"
        };

        if (!string.IsNullOrWhiteSpace(request.ModelName))
            parts.Add(Loc.F("QaDrillModel", "Model {0}", request.ModelName));
        if (request.LineNum.HasValue)
            parts.Add(Loc.F("QaDrillLine", "Line {0}", request.LineNum.Value));
        if (!string.IsNullOrWhiteSpace(request.Standard))
            parts.Add(Loc.F("QaDrillStandard", "Standard {0}", request.Standard.Trim()));
        if (!string.IsNullOrWhiteSpace(request.Result))
            parts.Add(Loc.F("QaDrillResult", "Result {0}", request.Result));
        if (!string.IsNullOrWhiteSpace(request.ItemKey))
        {
            string item = ItemLabel(request.ItemKey);
            parts.Add(request.ItemMustBeNg
                ? Loc.F("QaDrillFailedItem", "Failed item {0}", item)
                : Loc.F("QaDrillMeasuredItem", "Measured item {0}", item));
        }
        if (!string.IsNullOrWhiteSpace(request.SpecVersionKey))
            parts.Add(Loc.T("QaDrillSpecVersion", "Matching specification version"));
        if (!string.IsNullOrWhiteSpace(request.RecId))
            parts.Add(Loc.F("QaDrillRecId", "Record {0}", request.RecId.Trim()));

        return Loc.F("QaDrillPrefix", "From quality statistics: {0}", string.Join(" · ", parts));
    }

    private static string ItemLabel(string key) => key switch
    {
        QualityStatisticsKeys.ItemFlow => Loc.T("QaItemFlow", "Air flow"),
        QualityStatisticsKeys.ItemPower => Loc.T("QaItemPower", "Input power"),
        QualityStatisticsKeys.ItemCurrent => Loc.T("QaItemCurrent", "Open current"),
        QualityStatisticsKeys.ItemP2 => Loc.T("QaItemP2", "Suction power"),
        QualityStatisticsKeys.ItemEfficiency => Loc.T("QaItemEfficiency", "Efficiency"),
        QualityStatisticsKeys.ItemVacuum => Loc.T("QaItemVacuum", "Max vacuum"),
        QualityStatisticsKeys.UnknownReason => Loc.T("QaItemUnknown", "Unidentified"),
        _ => key
    };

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

    /// <summary>
    /// 应用快捷时间范围并查询。清空表内二次筛选，避免旧关键字残留导致“时间对了却空表”的困惑。
    /// 查询关键词（上方）是数据库条件，不影响快捷范围语义，故保留。
    /// </summary>
    private Task ApplyQuickRangeAsync(DateTime from, DateTime to)
    {
        RecordFilter = string.Empty;
        UseTimeRange = true;
        FromDate = from;
        ToDate = to;
        return QueryAsync();
    }

    [RelayCommand]
    private Task QuickTodayAsync() => ApplyQuickRangeAsync(DateTime.Today, DateTime.Today);

    [RelayCommand]
    private Task QuickYesterdayAsync()
    {
        var yesterday = DateTime.Today.AddDays(-1);
        return ApplyQuickRangeAsync(yesterday, yesterday);
    }

    [RelayCommand]
    private Task QuickLast7DaysAsync() => ApplyQuickRangeAsync(DateTime.Today.AddDays(-6), DateTime.Today);

    [RelayCommand]
    private Task QuickThisMonthAsync()
        => ApplyQuickRangeAsync(new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1), DateTime.Today);

    /// <summary>生成报告数据：限值取自记录内的规格快照。</summary>
    public Task<TestReportData> BuildReportAsync(TestRecord record, ReportTexts texts, string softwareVersion)
        => Task.FromResult(new TestReportDataBuilder().Build(record, texts, softwareVersion));

    public Task<AppRuntimeSettings> GetRuntimeSettingsAsync() => _repo.GetRuntimeSettingsAsync();

    /// <summary>按记录机型取配方；标签尺寸随配方走，补打历史标签时也要按该机型规格出纸。</summary>
    public Task<VacuumModelSetting?> GetModelByNameAsync(string modelName)
        => _repo.GetModelByNameAsync(modelName);

    public string? GetExportUnavailableReason()    {
        if (!HasQueried)
            return Loc.T("MsgExportNoRecords", "No records to export. Please click Query first.");
        if (TotalRecordCount == 0)
            return Loc.T("MsgNoQueryResults", "The last query returned no records. Adjust the query conditions.");
        if (!ExportAllMatching && VisibleRecordCount == 0)
            return Loc.T("MsgNoVisibleRecords", "No visible records to export. Change the table filter or choose all query results.");
        return null;
    }

    /// <summary>
    /// 导出 Excel。全量导出走后台线程并支持取消；UI 线程只读一次范围快照。
    /// 保留原有返回值与状态文案语义，供页面与单测共用。
    /// </summary>
    public async Task<string?> ExportToExcelAsync(string? customSavePath = null, CancellationToken ct = default)
    {
        var unavailableReason = GetExportUnavailableReason();
        if (unavailableReason != null)
        {
            SetStatus(unavailableReason, isError: true);
            return null;
        }

        // 表内筛选的集合视图只能在 UI 线程访问，先在调用线程做一次快照。
        bool exportAll = ExportAllMatching;
        List<TestRecord>? visibleSnapshot = exportAll ? null : RecordView.Cast<TestRecord>().ToList();
        if (!exportAll && visibleSnapshot!.Count == 0)
        {
            SetStatus(Loc.T("MsgExportQueryResultsChanged", "No matching records remain to export. Please query again."), isError: true);
            return null;
        }

        string reportDirectory = Path.Combine(AppContext.BaseDirectory, "Report");
        // 默认导出到可写目录（App 启动时解析）；单测等未启动 App 的场景回退到安装目录下的 Exports。
        string exportDir = string.IsNullOrWhiteSpace(App.ExportDirectory)
            ? Path.Combine(AppContext.BaseDirectory, "Exports")
            : App.ExportDirectory;
        Directory.CreateDirectory(exportDir);
        string target = customSavePath ?? Path.Combine(exportDir, $"{DateTime.Now:yyyyMMddHHmmss}.xlsx");
        string sheetName = Loc.T("XlsxSheetRawRecords", "Raw Records");
        string astmRawSheetName = Loc.T("XlsxSheetAstmRawRecords", "ASTM Raw Records");

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
        _exportCts = linked;
        IsExporting = true;
        ExportProgress = 0;
        UpdateExportProgress(0, Loc.T("MsgExportPreparing", "Preparing export..."));

        try
        {
            // 查询与写盘放到后台线程：大结果集时界面保持可响应，并可在阶段间取消。
            var exportList = await Task.Run(async () =>
            {
                List<TestRecord> list;
                if (exportAll && (visibleSnapshot == null))
                {
                    UpdateExportProgress(15, Loc.T("MsgExportQuerying", "Querying all matching records..."));
                    linked.Token.ThrowIfCancellationRequested();
                    if (_lastHistoryQuery == null)
                        return new List<TestRecord>();
                    list = await _repo.QueryRecordsAsync(_lastHistoryQuery, linked.Token);
                }
                else
                {
                    list = exportAll ? Records.ToList() : visibleSnapshot!;
                }

                if (list.Count == 0) return list;
                linked.Token.ThrowIfCancellationRequested();
                UpdateExportProgress(60, Loc.F("MsgExportWriting", "Writing {0} record(s) to Excel...", list.Count));
                _exporter.ExportRecordsRouted(list, reportDirectory, target, sheetName, astmRawSheetName);
                return list;
            }, linked.Token);

            if (exportList.Count == 0)
            {
                SetStatus(Loc.T("MsgExportQueryResultsChanged", "No matching records remain to export. Please query again."), isError: true);
                return null;
            }

            UpdateExportProgress(100, Loc.T("MsgExportDone", "Export complete."));
            SetStatus(Loc.F("MsgExported", "Exported {0} record(s) to {1}", exportList.Count, target));
            return target;
        }
        catch (OperationCanceledException)
        {
            SetStatus(Loc.T("MsgExportCancelled", "Export cancelled."), isError: true);
            return null;
        }
        finally
        {
            IsExporting = false;
            ExportProgress = 0;
            ExportProgressText = string.Empty;
            if (ReferenceEquals(_exportCts, linked)) _exportCts = null;
        }
    }

    /// <summary>取消进行中的全量导出（在查询阶段与写盘前生效）。</summary>
    [RelayCommand]
    private void CancelExport() => _exportCts?.Cancel();

    /// <summary>后台线程更新进度时切回 UI 线程，测试宿主无 Application 时直接更新。</summary>
    private void UpdateExportProgress(int percent, string text)
       {
        var app = System.Windows.Application.Current;
        if (app == null || app.Dispatcher.CheckAccess())
        {
            ExportProgress = percent;
            ExportProgressText = text;
        }
        else
        {
            app.Dispatcher.BeginInvoke(new Action(() =>
            {
                ExportProgress = percent;
                ExportProgressText = text;
            }));
        }
    }
}
