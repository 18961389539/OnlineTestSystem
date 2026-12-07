using System.Globalization;
using System.Windows.Data;

namespace OnlineTestSystem.Wpf.Converters;

/// <summary>把 DeviceKind 名称翻成当前语言，用于事件表。</summary>
public sealed class DeviceNameConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        => value?.ToString() switch
        {
            "Io" => Loc.T("DevIo", "IO board (4I4D)"),
            "Pressure" => Loc.T("DevPressure", "Vacuum gauge (218A)"),
            "Electric" => Loc.T("DevElectric", "Power meter (871XC)"),
            "TempHumi" => Loc.T("DevTempHumi", "Temp/Humidity (BDSWL)"),
            var other => other ?? string.Empty
        };

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

/// <summary>设备事件类型的本地化显示。</summary>
public sealed class DeviceEventKindConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        => value?.ToString() switch
        {
            "Disconnected" => Loc.T("EvtDisconnected", "Disconnected"),
            "Reconnected" => Loc.T("EvtReconnected", "Reconnected"),
            "Error" => Loc.T("EvtError", "Communication error"),
            "SelfTest" => Loc.T("EvtSelfTest", "Self-test"),
            "NoData" => Loc.T("EvtNoData", "No data"),
            var other => other ?? string.Empty
        };

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

/// <summary>把监控服务写入的稳定英文事件标签翻译为当前语言，技术错误细节保持原样。</summary>
public sealed class DeviceEventMessageConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        string text = value?.ToString()?.Trim() ?? string.Empty;
        if (text.Length == 0) return string.Empty;

        string lower = text.ToLowerInvariant();
        if (lower is "device online" or "online" or "connected")
            return Loc.T("EvtMsgOnline", "Device online");
        if (lower is "device offline" or "offline" or "disconnected")
            return Loc.T("EvtMsgOffline", "Device offline");

        if (lower.StartsWith("auto reconnect failed:"))
            return Loc.F("EvtMsgAutoReconnectFailed", "Auto-reconnect failed: {0}", text[(text.IndexOf(':') + 1)..].Trim());
        if (lower.StartsWith("auto reconnect:"))
            return Loc.F("EvtMsgAutoReconnect", "Auto-reconnect: {0}", text[(text.IndexOf(':') + 1)..].Trim());
        if (lower.StartsWith("self-test:"))
            return Loc.F("EvtMsgSelfTest", "Self-test: {0}", text[(text.IndexOf(':') + 1)..].Trim());

        return text;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotSupportedException();
}
