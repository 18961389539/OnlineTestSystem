using System.Collections.Specialized;
using System.ComponentModel;
using System.Windows;
using System.Windows.Threading;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Wpf.ViewModels;

namespace OnlineTestSystem.Wpf.Views;

/// <summary>
/// 中栏测量区自适应布局：按视口宽高与配方项数自动选择
/// 舒适单列 → 舒适多列 → 紧凑单列 → 紧凑多列，尽量一屏展示全部测量项；
/// 测试过程中高亮并自动滚动到当前步骤对应的分组。
/// </summary>
public partial class MainWindow
{
    private const double MeasurementComfortableRowHeight = 60;
    private const double MeasurementCompactRowHeight = 38;
    private const double MeasurementGroupHeaderHeight = 25;
    private const double MeasurementComfortableMinColumnWidth = 336;
    private const double MeasurementCompactMinColumnWidth = 204;
    private const double MeasurementColumnGap = 8;

    private bool _measurementLayoutQueued;
    private int _lastScrolledMeasurementGroup = -1;
    private MeasurementLayout _currentMeasurementLayout = new(false, 1);

    internal readonly record struct MeasurementLayout(bool IsCompact, int Columns);

    internal MeasurementLayout CurrentMeasurementLayout => _currentMeasurementLayout;

    /// <summary>
    /// 纯计算：给定各分组项数、可用宽高与界面字号缩放，选出能一屏放下的最舒适布局；
    /// 都放不下时退回紧凑 + 当前宽度允许的最多列数（尽量少滚动）。
    /// </summary>
    internal static MeasurementLayout ChooseMeasurementLayout(
        IReadOnlyList<int> groupItemCounts, double viewportWidth, double viewportHeight, double uiScale = 1.0)
    {
        if (groupItemCounts.Count == 0 || groupItemCounts.All(count => count <= 0)
            || viewportWidth <= 0 || viewportHeight <= 0)
        {
            return new MeasurementLayout(false, 1);
        }

        double scale = Math.Max(1.0, uiScale);
        double headerHeight = MeasurementGroupHeaderHeight * scale;
        double compactRowHeight = MeasurementCompactRowHeight * scale;
        double comfortableRowHeight = MeasurementComfortableRowHeight;

        double EstimateHeight(double rowHeight, int columns)
        {
            int rows = 0;
            foreach (int count in groupItemCounts)
                rows += (count + columns - 1) / columns;
            return rows * rowHeight + groupItemCounts.Count * headerHeight;
        }

        int MaxColumns(double minColumnWidth)
            => Math.Max(1, (int)Math.Floor((viewportWidth + MeasurementColumnGap) / (minColumnWidth + MeasurementColumnGap)));

        // 舒适行自身有最小列宽（名称/实测值/上下限），窄于该宽度时直接走紧凑行，避免横向裁切。
        int maxComfortable = viewportWidth >= MeasurementComfortableMinColumnWidth
            ? MaxColumns(MeasurementComfortableMinColumnWidth)
            : 0;
        for (int columns = 1; columns <= maxComfortable; columns++)
        {
            if (EstimateHeight(comfortableRowHeight, columns) <= viewportHeight + 0.5)
                return new MeasurementLayout(false, columns);
        }

        int maxCompact = viewportWidth >= MeasurementCompactMinColumnWidth
            ? MaxColumns(MeasurementCompactMinColumnWidth)
            : 1;
        for (int columns = 1; columns <= maxCompact; columns++)
        {
            if (EstimateHeight(compactRowHeight, columns) <= viewportHeight + 0.5)
                return new MeasurementLayout(true, columns);
        }

        return new MeasurementLayout(true, maxCompact);
    }

    private void InitializeMeasurementLayout()
    {
        _vm.MeasurementGroups.CollectionChanged += OnMeasurementGroupsChanged;
        _vm.PropertyChanged += OnMeasurementViewModelPropertyChanged;
        MeasurementScrollViewer.SizeChanged += (_, _) => UpdateMeasurementLayout();
        Loaded += (_, _) => UpdateMeasurementLayout();
    }

    private void OnMeasurementGroupsChanged(object? sender, NotifyCollectionChangedEventArgs e)
        => QueueMeasurementLayoutUpdate();

    private void OnMeasurementViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(MainViewModel.StepIndex)
            or nameof(MainViewModel.IsTesting)
            or nameof(MainViewModel.CurrentPhase)
            or nameof(MainViewModel.OverallStatus))
        {
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded,
                new Action(() => UpdateMeasurementActiveGroup(scrollIfChanged: true)));
        }
    }

    private void QueueMeasurementLayoutUpdate()
    {
        if (_measurementLayoutQueued) return;
        _measurementLayoutQueued = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
        {
            _measurementLayoutQueued = false;
            UpdateMeasurementLayout();
        }));
    }

    private void UpdateMeasurementLayout()
    {
        double width = MeasurementScrollViewer.ActualWidth;
        double height = MeasurementScrollViewer.ActualHeight;
        if (width <= 0) width = MeasurementScrollViewer.ViewportWidth;
        if (height <= 0) height = MeasurementScrollViewer.ViewportHeight;
        if (width <= 0 || height <= 0) return;

        var groups = _vm.MeasurementGroups;
        if (groups.Count == 0) return;

        var counts = new int[groups.Count];
        for (int i = 0; i < groups.Count; i++) counts[i] = groups[i].Items.Count;

        var layout = ChooseMeasurementLayout(counts, width, height, App.UiScale);
        _currentMeasurementLayout = layout;

        foreach (var group in groups)
        {
            if (group.Columns != layout.Columns) group.Columns = layout.Columns;
            foreach (var item in group.Items)
            {
                if (item.IsCompact != layout.IsCompact) item.IsCompact = layout.IsCompact;
            }
        }

        UpdateMeasurementActiveGroup(scrollIfChanged: true);
    }

    private void UpdateMeasurementActiveGroup(bool scrollIfChanged)
    {
        var groups = _vm.MeasurementGroups;
        string? activeStep = null;
        if (_vm.IsTesting && _vm.StepIndex >= 1)
        {
            var steps = _vm.ActiveModel.EffectiveStepOrder
                .Where(_vm.ActiveModel.IsStepEnabled)
                .ToList();
            if (_vm.StepIndex <= steps.Count)
                activeStep = steps[_vm.StepIndex - 1];
        }

        int activeIndex = -1;
        for (int i = 0; i < groups.Count; i++)
        {
            bool isActive = activeStep != null
                && string.Equals(groups[i].Step, activeStep, StringComparison.OrdinalIgnoreCase);
            if (groups[i].IsActive != isActive) groups[i].IsActive = isActive;
            if (isActive) activeIndex = i;
        }

        if (activeIndex < 0)
        {
            _lastScrolledMeasurementGroup = -1;
            return;
        }

        if (scrollIfChanged && activeIndex != _lastScrolledMeasurementGroup)
        {
            _lastScrolledMeasurementGroup = activeIndex;
            int target = activeIndex;
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded,
                new Action(() => ScrollMeasurementGroupIntoView(target)));
        }
    }

    private void ScrollMeasurementGroupIntoView(int index)
    {
        var groups = _vm.MeasurementGroups;
        if (index < 0 || index >= groups.Count) return;

        var container = MeasurementGroupsControl.ItemContainerGenerator.ContainerFromIndex(index) as FrameworkElement;
        if (container is null || container.ActualHeight <= 0)
        {
            MeasurementScrollViewer.UpdateLayout();
            container = MeasurementGroupsControl.ItemContainerGenerator.ContainerFromIndex(index) as FrameworkElement;
        }
        if (container is null || container.ActualHeight <= 0) return;

        double viewportHeight = MeasurementScrollViewer.ViewportHeight;
        if (viewportHeight <= 0) return;

        var bounds = container.TransformToAncestor(MeasurementScrollViewer)
            .TransformBounds(new Rect(container.RenderSize));
        if (bounds.Top >= -0.5 && bounds.Bottom <= viewportHeight + 0.5) return;

        double targetOffset = MeasurementScrollViewer.VerticalOffset + bounds.Top;
        MeasurementScrollViewer.ScrollToVerticalOffset(Math.Max(0, targetOffset));
    }
}
