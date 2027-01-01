using System.Windows;
using System.Windows.Controls;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Wpf.Services;

namespace OnlineTestSystem.Wpf.Views;

public partial class ConfigPackageWindow : Window
{
    public ConfigPackageWindow(ConfigPackagePreview preview)
    {
        InitializeComponent();

        SourceValue.Text = string.IsNullOrWhiteSpace(preview.SourceMachine) ? "—" : preview.SourceMachine;
        CreatedValue.Text = preview.CreatedAt.ToString("yyyy-MM-dd HH:mm");
        VersionValue.Text = string.IsNullOrWhiteSpace(preview.AppVersion) ? "—" : preview.AppVersion;
        ModelValue.Text = Loc.F("CfgModelCounts", "{0} new / {1} updated",
                                preview.NewModels.Count, preview.UpdatedModels.Count)
                          + " · " + Loc.F("CfgCalibrationCount", "{0} calibration(s)", preview.CalibrationCount);
        NoteValue.Text = string.IsNullOrWhiteSpace(preview.Note) ? "—" : preview.Note;

        var warnings = preview.Warnings
            .Select(ConfigPackageText.DescribeWarning)
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .ToList();
        if (warnings.Count > 0)
        {
            WarningList.ItemsSource = warnings;
            WarningPanel.Visibility = Visibility.Visible;
        }

        ScopeHint.Text = BuildScopeHint(preview);

        CbModels.Checked += OnScopeChanged;
        CbModels.Unchecked += OnScopeChanged;
        CbCalibration.Checked += OnScopeChanged;
        CbCalibration.Unchecked += OnScopeChanged;
        CbRuntime.Checked += OnScopeChanged;
        CbRuntime.Unchecked += OnScopeChanged;
        CbLabel.Checked += OnScopeChanged;
        CbLabel.Unchecked += OnScopeChanged;

        UpdateScope();
    }

    /// <summary>用户勾选的导入范围；未确认时也保留当前勾选状态。</summary>
    public ConfigImportScope SelectedScope { get; private set; } = ConfigImportScope.All;

    private static string BuildScopeHint(ConfigPackagePreview preview)
    {
        var lines = new List<string>();

        if (preview.NewModels.Count > 0)
            lines.Add(Loc.F("CfgNewModelsLine", "Will add: {0}", string.Join(", ", preview.NewModels.Take(8))));
        if (preview.UpdatedModels.Count > 0)
            lines.Add(Loc.F("CfgUpdatedModelsLine", "Will update: {0}", string.Join(", ", preview.UpdatedModels.Take(8))));

        lines.Add(Loc.T("CfgScopeHintBody",
            "Models are merged by name: existing names are updated, local-only models are kept. Calibration overwrites the unified calibration coefficients."));

        return string.Join(Environment.NewLine, lines);
    }

    private void OnScopeChanged(object sender, RoutedEventArgs e) => UpdateScope();

    private void UpdateScope()
    {
        var scope = ConfigImportScope.None;
        if (CbModels.IsChecked == true) scope |= ConfigImportScope.Models;
        if (CbCalibration.IsChecked == true) scope |= ConfigImportScope.Calibration;
        if (CbRuntime.IsChecked == true) scope |= ConfigImportScope.Runtime;
        if (CbLabel.IsChecked == true) scope |= ConfigImportScope.Label;

        SelectedScope = scope;
        ImportButton.IsEnabled = scope != ConfigImportScope.None;
    }

    private void OnImportClick(object sender, RoutedEventArgs e)
    {
        if (SelectedScope == ConfigImportScope.None) return;
        DialogResult = true;
    }

    private void OnCancelClick(object sender, RoutedEventArgs e) => Close();
}
