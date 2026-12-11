using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

using OnlineTestSystem.Wpf.Shortcuts;

namespace OnlineTestSystem.Wpf.Views;

public partial class ModernDialogWindow : Window
{
    public MessageBoxResult Result { get; private set; } = MessageBoxResult.None;
    private MessageBoxResult _primaryResult = MessageBoxResult.OK;
    private MessageBoxResult _secondaryResult = MessageBoxResult.Cancel;
    private MessageBoxResult _tertiaryResult = MessageBoxResult.No;

    public ModernDialogWindow(
        string message,
        string title,
        MessageBoxButton buttons,
        MessageBoxImage icon,
        MessageBoxResult defaultResult = MessageBoxResult.None)
    {
        InitializeComponent();
        TxtTitle.Text = title;
        Title = title;
        TxtMessage.Text = message;

        ConfigureIcon(icon);
        ConfigureButtons(buttons, defaultResult);
    }

    private void ConfigureIcon(MessageBoxImage icon)
    {
        string iconKey;
        Brush bg;
        Brush fg;

        switch (icon)
        {
            case MessageBoxImage.Error:
                iconKey = "Icon.Warning";
                bg = ThemeBrush.Get("Brush.DangerSurface", 0xFFFEE2E2);
                fg = ThemeBrush.Get("Brush.Danger", 0xFFDC2626);
                break;
            case MessageBoxImage.Warning:
                iconKey = "Icon.Warning";
                bg = ThemeBrush.Get("Brush.WarningSurface", 0xFFFFF7ED);
                fg = ThemeBrush.Get("Brush.Warning", 0xFFB45309);
                break;
            default:
                iconKey = "Icon.Info";
                bg = ThemeBrush.Get("Brush.InfoSurface", 0xFFEFF6FF);
                fg = ThemeBrush.Get("Brush.Info", 0xFF1D4ED8);
                break;
        }

        IconBadge.Background = bg;
        IconPath.Fill = fg;
        if (Application.Current?.TryFindResource(iconKey) is Geometry geo)
            IconPath.Data = geo;
    }

    private void ConfigureButtons(MessageBoxButton buttons, MessageBoxResult defaultResult)
    {
        string yes = Loc.T("BtnYes", "Yes");
        string no = Loc.T("BtnNo", "No");
        string ok = Loc.T("BtnConfirm", "Confirm");
        string cancel = Loc.T("BtnCancel", "Cancel");

        switch (buttons)
        {
            case MessageBoxButton.OKCancel:
                _primaryResult = MessageBoxResult.OK;
                _secondaryResult = MessageBoxResult.Cancel;
                BtnPrimary.Content = ok;
                BtnSecondary.Content = cancel;
                BtnSecondary.Visibility = Visibility.Visible;
                BtnPrimary.IsDefault = defaultResult != MessageBoxResult.Cancel;
                BtnSecondary.IsCancel = true;
                break;

            case MessageBoxButton.YesNo:
                _primaryResult = MessageBoxResult.Yes;
                _secondaryResult = MessageBoxResult.No;
                BtnPrimary.Content = yes;
                BtnSecondary.Content = no;
                BtnSecondary.Visibility = Visibility.Visible;
                if (defaultResult == MessageBoxResult.No)
                    BtnSecondary.IsDefault = true;
                else
                    BtnPrimary.IsDefault = true;
                BtnSecondary.IsCancel = true;
                break;

            case MessageBoxButton.YesNoCancel:
                _primaryResult = MessageBoxResult.Yes;
                _secondaryResult = MessageBoxResult.No;
                _tertiaryResult = MessageBoxResult.Cancel;
                BtnPrimary.Content = yes;
                BtnSecondary.Content = no;
                BtnTertiary.Content = cancel;
                BtnSecondary.Visibility = Visibility.Visible;
                BtnTertiary.Visibility = Visibility.Visible;
                BtnPrimary.IsDefault = defaultResult != MessageBoxResult.No && defaultResult != MessageBoxResult.Cancel;
                BtnTertiary.IsCancel = true;
                break;

            default:
                _primaryResult = MessageBoxResult.OK;
                BtnPrimary.Content = ok;
                BtnPrimary.IsDefault = true;
                BtnPrimary.IsCancel = true;
                break;
        }
    }

    private void OnPrimaryClick(object sender, RoutedEventArgs e)
    {
        Result = _primaryResult;
        DialogResult = _primaryResult is MessageBoxResult.OK or MessageBoxResult.Yes;
        Close();
    }

    private void OnSecondaryClick(object sender, RoutedEventArgs e)
    {
        Result = _secondaryResult;
        DialogResult = false;
        Close();
    }

    private void OnTertiaryClick(object sender, RoutedEventArgs e)
    {
        Result = _tertiaryResult;
        DialogResult = false;
        Close();
    }

    private void OnHeaderCloseClick(object sender, RoutedEventArgs e)
    {
        Result = BtnTertiary.Visibility == Visibility.Visible
            ? _tertiaryResult
            : BtnSecondary.Visibility == Visibility.Visible
                ? _secondaryResult
                : _primaryResult;
        DialogResult = false;
        Close();
    }

    private void OnWindowKeyDown(object sender, KeyEventArgs e)
    {
        if (ShortcutCatalog.TryMatch(ShortcutScope.Dialog, e, out _))
        {
            e.Handled = true;
            OnHeaderCloseClick(sender, e);
        }
    }
}
