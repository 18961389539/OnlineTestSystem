using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Wpf.Controls;
using OnlineTestSystem.Wpf.Services;
using OnlineTestSystem.Wpf.Shortcuts;
using OnlineTestSystem.Wpf.ViewModels;

namespace OnlineTestSystem.Wpf.Views.Pages;

public partial class CalibrationPageView : UserControl, ISectionFocusHost
{
    public CalibrationPageView()
    {
        InitializeComponent();
    }

    /// <summary>配置校验“前往修复”要定位标定分区时，先把页签切回「标定系数」。</summary>
    public bool PrepareSection(string sectionKey)
    {
        if (!string.Equals(sectionKey, SectionKeys.CalibrationProfile, StringComparison.Ordinal)) return false;
        if (CalibrationCard.DataContext is CalibrationViewModel vm)
            vm.SelectedSectionIndex = (int)CalibrationPageSectionIndex.Coefficients;
        return true;
    }

    /// <summary>Ctrl+S 保存标定；手势定义见 <see cref="ShortcutCatalog"/>（Calibration 作用域）。</summary>
    private void OnPagePreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (CalibrationCard.DataContext is not CalibrationViewModel vm) return;
        if (!ShortcutCatalog.TryMatch(ShortcutScope.Calibration, e, out var shortcut)) return;

        if (shortcut.Id == ShortcutIds.SaveCalibration)
        {
            e.Handled = true;
            if (vm.HasUnsavedChanges)
                AsyncHandler.Run(SaveCalibrationAsync, Loc.T("ActSaveCalibration", "Saving calibration"));
        }
    }

    /// <summary>
    /// 仅供测试：只绑校准卡片。调试区的 ViewModel 要 HardwareManager，
    /// 为验证"非法系数拦不拦得住"去构造它没有意义，也会碰到串口相关状态。
    /// </summary>
    public void BindCalibrationForTests(CalibrationViewModel calibVm) => CalibrationCard.DataContext = calibVm;

    public void BindViewModel(CalibrationViewModel calibVm) => CalibrationCard.DataContext = calibVm;

    private void OnSaveCalibrationClick(object sender, RoutedEventArgs e)
        => AsyncHandler.Run(SaveCalibrationAsync, Loc.T("ActSaveCalibration", "Saving calibration"));

    private async Task SaveCalibrationAsync()
    {
        if (CalibrationCard.DataContext is not CalibrationViewModel calibVm) return;

        // 红框只是提示，真正拦住脏数据的是这里：等系数输入框都失焦再判。
        // 不拦的话，非法输入不会写回属性（ValidationStep=RawProposedValue），
        // ViewModel 里还是上一份合法值，保存会“成功”地写回旧数字。
        if (!EnsureInputsValid(out string message))
        {
            UiNotifier.Warning(message);
            return;
        }

        // 保存结果（成功/校验失败/大变更确认）由 ViewModel 统一写状态并弹轻提示，页面不再重复弹一次。
        await calibVm.ConfirmCommand.ExecuteAsync(null);
    }

    /// <summary>
    /// 标定系数 / 标准电压全部必须大于 0，一条不满足就拦下并聚焦到具体那个框。
    /// 与机种配方页共用 <see cref="InputValidationScanner"/>，判定口径完全一致。
    /// 单独公开是为了让页面测试不点保存也能验证拦截逻辑。
    /// </summary>
    public bool EnsureInputsValid(out string message)
    {
        if (!InputValidationScanner.TryFindInvalidInput(CalibrationCard, out var invalid, out string? fieldLabel))
        {
            message = string.Empty;
            return true;
        }

        InputValidationScanner.FocusInvalidInput(invalid);
        message = string.IsNullOrWhiteSpace(fieldLabel)
            ? Loc.T("MsgCalibrationInputInvalid",
                "Fix the highlighted numeric fields before saving the calibration.")
            : Loc.F("MsgCalibrationFieldInvalid",
                "Check '{0}': the value must be a number greater than 0.", fieldLabel);
        return false;
    }

    private void OnExportCalTransferClick(object sender, RoutedEventArgs e)
        => AsyncHandler.Run(ExportCalTransferAsync, Loc.T("ActExportCalTransfer", "Exporting calibration transfer"));

    private async Task ExportCalTransferAsync()
    {
        if (CalibrationCard.DataContext is not CalibrationViewModel vm) return;
        var dialog = new SaveFileDialog
        {
            Filter = CalibrationTransfer.FileFilter,
            DefaultExt = CalibrationTransfer.FileExtension,
            FileName = $"CalTransfer_{DateTime.Now:yyyyMMdd_HHmm}{CalibrationTransfer.FileExtension}",
            InitialDirectory = Directory.Exists(App.ExportDirectory) ? App.ExportDirectory : AppContext.BaseDirectory
        };
        if (dialog.ShowDialog() != true) return;

        await vm.ExportCalibrationTransferAsync(dialog.FileName, ReportTextsProvider.SoftwareVersion);
    }

    private void OnImportCalTransferClick(object sender, RoutedEventArgs e)
        => AsyncHandler.Run(ImportCalTransferAsync, Loc.T("ActImportCalTransfer", "Importing calibration transfer"));

    private async Task ImportCalTransferAsync()
    {
        if (CalibrationCard.DataContext is not CalibrationViewModel vm) return;
        var dialog = new OpenFileDialog
        {
            Filter = CalibrationTransfer.FileFilter,
            DefaultExt = CalibrationTransfer.FileExtension,
            InitialDirectory = Directory.Exists(App.ExportDirectory) ? App.ExportDirectory : AppContext.BaseDirectory
        };
        if (dialog.ShowDialog() != true) return;

        CalibrationTransferPackage package;
        try
        {
            package = await CalibrationTransfer.ReadAsync(dialog.FileName);
        }
        catch (Exception ex)
        {
            UiNotifier.Warning(Loc.F("MsgCalTransferImportFailed",
                "Importing the calibration transfer package failed: {0}", ex.Message));
            return;
        }

        var issues = CalibrationTransfer.Validate(package);
        if (issues.Count > 0)
        {
            string detail = string.Join(Environment.NewLine, issues.Select(CalibrationViewModel.DescribeTransferIssue));
            UiNotifier.ShowDialog(
                Window.GetWindow(this),
                Loc.T("MsgCalTransferInvalid", "Calibration transfer package is invalid.") + Environment.NewLine + detail,
                Loc.T("TitleValidation", "Validation"),
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return;
        }

        string profileList = string.Join(", ", package.Profiles.Select(p => p.ProfileKey));
        string summary = Loc.F("MsgCalTransferImportConfirm",
            "Import this calibration transfer package?\nSource station: {0}\nCreated (local): {1:yyyy-MM-dd HH:mm}\nProfiles: {2}\nChecksum: {3}\n\nLocal Box B/A coefficients and hole factors will be overwritten; local calibration certificates stay unchanged; verification is required after import.",
            string.IsNullOrWhiteSpace(package.SourceMachine) ? "—" : package.SourceMachine,
            package.CreatedAtUtc.ToLocalTime(),
            profileList,
            package.Checksum);
        var confirm = UiNotifier.ShowDialog(
            Window.GetWindow(this),
            summary,
            Loc.T("BtnImportCalTransfer", "Import calibration transfer package"),
            MessageBoxButton.YesNo,
            MessageBoxImage.Question,
            MessageBoxResult.No);
        if (confirm != MessageBoxResult.Yes) return;

        await vm.ImportCalibrationTransferAsync(package);
    }
}
