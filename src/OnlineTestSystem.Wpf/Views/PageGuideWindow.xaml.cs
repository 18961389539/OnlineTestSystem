using System.Globalization;
using System.Windows;
using System.Windows.Input;
using OnlineTestSystem.Wpf.Controls;

namespace OnlineTestSystem.Wpf.Views;

public partial class PageGuideWindow : Window
{
    private const double MinFontScale = PageGuideView.MinFontScale;
    private const double MaxFontScale = PageGuideView.MaxFontScale;
    private const double FontScaleStep = 0.1;

    private const string WidthPrefKey = "pageguide.width";
    private const string HeightPrefKey = "pageguide.height";
    private const string FontScalePrefKey = "pageguide.fontScale";

    private int _manualPageIndex = -1;
    private string _pageTitle = string.Empty;
    private double _fontScale = 1.0;

    public PageGuideWindow()
    {
        InitializeComponent();
        RestoreWindowSize();
        ApplyFontScale(LoadFontScalePreference(), persist: false);
        Closed += (_, _) => SaveWindowSize();
    }

    public void Apply(string body, int manualPageIndex, string pageTitle = "")
    {
        _manualPageIndex = manualPageIndex;
        _pageTitle = pageTitle?.Trim() ?? string.Empty;
        Guide.Body = body;
        UpdateManualButton();
        UpdateTitles();
    }

    private void UpdateManualButton()
    {
        var visibility = _manualPageIndex >= 0 ? Visibility.Visible : Visibility.Collapsed;
        ManualButton.Visibility = visibility;
        ManualSeparator.Visibility = visibility;
    }

    private void UpdateTitles()
    {
        string guideTitle = Loc.T("LblPageGuideTitle", "Page guide");
        if (string.IsNullOrWhiteSpace(_pageTitle))
        {
            Title = guideTitle;
            HeaderTitleText.Text = guideTitle;
            return;
        }

        string format = Loc.T("PageGuideWindowTitleFormat", "{0}");
        if (!format.Contains("{0}", StringComparison.Ordinal)) format = guideTitle + " · {0}";
        string title = string.Format(CultureInfo.CurrentCulture, format, _pageTitle);
        Title = title;
        HeaderTitleText.Text = title;
    }

    private void OnOpenManualClick(object sender, RoutedEventArgs e)
    {
        if (_manualPageIndex < 0) return;

        // 手册归属主窗口：关闭说明窗不应把完整手册一起关掉。
        Window? owner = Owner ?? Application.Current?.MainWindow;
        if (owner != null && !ReferenceEquals(owner, this))
            HelpWindow.ShowOrActivate(owner, _manualPageIndex);
        else
            HelpWindow.ShowOrActivate(this, _manualPageIndex);
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            Close();
            e.Handled = true;
            return;
        }

        if (Keyboard.Modifiers != ModifierKeys.Control) return;
        switch (e.Key)
        {
            case Key.OemPlus:
            case Key.Add:
                ApplyFontScale(_fontScale + FontScaleStep);
                e.Handled = true;
                break;
            case Key.OemMinus:
            case Key.Subtract:
                ApplyFontScale(_fontScale - FontScaleStep);
                e.Handled = true;
                break;
            case Key.D0:
            case Key.NumPad0:
                ApplyFontScale(1.0);
                e.Handled = true;
                break;
        }
    }

    private void OnFontDecreaseClick(object sender, RoutedEventArgs e) => ApplyFontScale(_fontScale - FontScaleStep);

    private void OnFontIncreaseClick(object sender, RoutedEventArgs e) => ApplyFontScale(_fontScale + FontScaleStep);

    private void OnFontResetClick(object sender, RoutedEventArgs e) => ApplyFontScale(1.0);

    private void ApplyFontScale(double scale, bool persist = true)
    {
        _fontScale = Math.Round(Math.Clamp(scale, MinFontScale, MaxFontScale), 1);
        Guide.FontScale = _fontScale;
        FontScaleLabel.Text = $"{_fontScale * 100:0}%";
        FontDecreaseButton.IsEnabled = _fontScale > MinFontScale + 0.001;
        FontIncreaseButton.IsEnabled = _fontScale < MaxFontScale - 0.001;
        FontResetButton.IsEnabled = Math.Abs(_fontScale - 1.0) > 0.001;

        if (persist)
            App.SaveUiPreference(FontScalePrefKey, _fontScale.ToString("0.00", CultureInfo.InvariantCulture));
    }

    private static double LoadFontScalePreference()
    {
        string? text = App.LoadUiPreference(FontScalePrefKey);
        return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double scale)
            ? Math.Round(Math.Clamp(scale, MinFontScale, MaxFontScale), 1)
            : 1.0;
    }

    private void RestoreWindowSize()
    {
        double maxWidth = Math.Max(MinWidth, SystemParameters.WorkArea.Width - 40);
        double maxHeight = Math.Max(MinHeight, SystemParameters.WorkArea.Height - 40);
        Width = LoadSizePreference(WidthPrefKey, MinWidth, maxWidth, 820);
        Height = LoadSizePreference(HeightPrefKey, MinHeight, maxHeight, 600);
    }

    private static double LoadSizePreference(string key, double min, double max, double fallback)
    {
        string? text = App.LoadUiPreference(key);
        return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double value)
            ? Math.Clamp(value, min, max)
            : Math.Clamp(fallback, min, max);
    }

    private void SaveWindowSize()
    {
        Rect bounds = WindowState == WindowState.Normal
            ? new Rect(Left, Top, ActualWidth, ActualHeight)
            : RestoreBounds;
        if (bounds.Width < MinWidth || bounds.Height < MinHeight) return;

        App.SaveUiPreference(WidthPrefKey, bounds.Width.ToString("0.##", CultureInfo.InvariantCulture));
        App.SaveUiPreference(HeightPrefKey, bounds.Height.ToString("0.##", CultureInfo.InvariantCulture));
    }
}
