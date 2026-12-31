using System.Collections.ObjectModel;
using System.Globalization;
using System.Text;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Core.Services;
using OnlineTestSystem.Data.Services;
using OnlineTestSystem.Hardware;
using OnlineTestSystem.Wpf.Controls;
using OnlineTestSystem.Wpf.Services;
using Serilog;


namespace OnlineTestSystem.Wpf.ViewModels;

/// <summary>
/// MainViewModel 的命令与生命周期部分（partial 拆分，主文件为 MainViewModel.cs）。
/// </summary>
public partial class MainViewModel
{
    public async Task LoadQuickSwitchModelsAsync()
    {
        var list = await _repo.GetAllModelsAsync();
        QuickSwitchModels.Clear();
        foreach (var item in list)
            QuickSwitchModels.Add(item);
    }

    public async Task<bool> QuickActivateModelAsync(VacuumModelSetting model)
    {
        if (IsTesting || model == null) return false;
        if (string.Equals(ActiveModel.ModelName, model.ModelName, StringComparison.OrdinalIgnoreCase))
            return false;

        var before = await _repo.GetRuntimeSettingsAsync();
        var after = await _repo.GetRuntimeSettingsAsync();
        after.ActiveModelName = model.ModelName;
        var audit = _audit?.Create(AuditActions.ActivateModel, model.ModelName, before, after);

        await _repo.ActivateModelWithAuditAsync(model.ModelName, audit);
        if (_audit != null && audit != null)
            await _audit.AnchorAsync(audit);

        await TryReloadConfigurationAsync();
        return true;
    }

    [RelayCommand]
    private void ToggleMockPower()
    {
        if (!IsMockMode) return;
        _hw.MockState.CleanerPoweredOn = !_hw.MockState.CleanerPoweredOn;
        IsMockPoweredOn = _hw.MockState.CleanerPoweredOn;
    }

    [RelayCommand]
    private void ToggleTheme()
    {
        IsDarkTheme = !IsDarkTheme;

        // 先只写偏好、不立即换肤：换肤后按钮/下拉框会停留在旧皮肤，必须重启才一致。
        App.ApplyTheme(IsDarkTheme);
        (Application.Current as App)?.RequestRestart();
    }

    [RelayCommand]
    private async Task ToggleLanguageAsync()
    {
        // 保留快捷键/旧入口的循环切换；外观弹层使用 SetLanguageCommand 直接选择。
        string nextLang = RuntimeSettings.Language switch
        {
            "en-US" => "zh-CN",
            "zh-CN" => "de-DE",
            _ => "en-US"
        };
        await SetLanguageAsync(nextLang);
    }

    [RelayCommand]
    private async Task SetLanguageAsync(string? language)
    {
        if (string.IsNullOrWhiteSpace(language) || language == RuntimeSettings.Language)
            return;

        RuntimeSettings.Language = language;
        await _repo.SaveRuntimeSettingsAsync(RuntimeSettings);
        App.ApplyLanguage(language);
        CurrentLanguageLabel = LanguageLabel(language);
        _lastWorkflowKey = null;
        RefreshWorkflowSteps(StepIndex, _engine.CurrentSnapshot.Phase, OverallStatus);
        UpdateHardwareConnectionStatus();
        UiNotifier.Info(Loc.T("MsgLanguageSwitched", "Language switched"));
    }

    private static string LanguageLabel(string language) => language switch
    {
        "zh-CN" => "中",
        "de-DE" => "DE",
        _ => "EN"
    };

    private void TrackBackgroundTask(Task task)
    {
        lock (_backgroundTaskGate)
            _backgroundTasks.Add(task);
        _ = task.ContinueWith(
            completed =>
            {
                lock (_backgroundTaskGate)
                    _backgroundTasks.Remove(completed);
            },
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    public async Task PrepareForShutdownAsync()
    {
        HardwareSafetyException? safetyError = null;
        try
        {
            await PauseMonitoringAsync();
        }
        catch (HardwareSafetyException ex)
        {
            safetyError = ex;
        }

        await SaveSerialNumberAsync();
        await ReplayPendingRecordsAsync();
        // 给后台原始数据持久化（归档 + 明细入表）一个有上限的收尾窗口；未完成的部分由 Journal 兜底。
        try
        {
            await _engine.FlushRawDataAsync().WaitAsync(TimeSpan.FromSeconds(5));
        }
        catch (Exception ex)
        {
            IReadOnlyList<RawDataJob> unfinished = _engine.GetPendingRawDataJobs();
            Log.Warning(ex,
                "Raw data background persistence did not finish before shutdown; {Count} unfinished job(s): {RecIds}; Journal kept for recovery",
                unfinished.Count, string.Join(", ", unfinished.Select(x => x.RecId)));
        }
        await DrainBackgroundTasksAsync();

        if (safetyError != null)
            throw safetyError;
    }

    private async Task DrainBackgroundTasksAsync()
    {
        while (true)
        {
            Task[] tasks;
            lock (_backgroundTaskGate)
                tasks = _backgroundTasks.ToArray();
            if (tasks.Length == 0) return;

            try
            {
                await Task.WhenAll(tasks);
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "A tracked background task failed during shutdown drain");
            }
        }
    }
}
