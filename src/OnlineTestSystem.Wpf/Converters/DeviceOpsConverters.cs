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
            "Electric" => Loc.T("DevElectric", "Power meter (ZWD415)"),
            "TempHumi" => Loc.T("DevTempHumi", "Temp/Humidity (BDSWL)"),
            "PowerSupply" => Loc.T("DevPowerSupply", "DC power supply (PSU)"),
            "AcPowerSource" => Loc.T("DevAcPowerSource", "AC power source (HEC-1110)"),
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
            return Loc.F("EvtMsgAutoReconnectFailed", "Auto-reconnect failed: {0}", ReconnectStatusText.Translate(text[(text.IndexOf(':') + 1)..].Trim()));
        if (lower.StartsWith("auto reconnect:"))
            return Loc.F("EvtMsgAutoReconnect", "Auto-reconnect: {0}", ReconnectStatusText.Translate(text[(text.IndexOf(':') + 1)..].Trim()));
        if (lower.StartsWith("self-test:"))
            return Loc.F("EvtMsgSelfTest", "Self-test: {0}", ReconnectStatusText.Translate(text[(text.IndexOf(':') + 1)..].Trim()));

        const string noDataPrefix = "no data for over ";
        const string noDataSuffix = "s during test";
        if (lower.StartsWith(noDataPrefix) && lower.EndsWith(noDataSuffix)
            && text.Length > noDataPrefix.Length + noDataSuffix.Length)
        {
            string seconds = text[noDataPrefix.Length..^noDataSuffix.Length].Trim();
            return Loc.F("EvtMsgNoData", "No data for over {0}s during test", seconds);
        }

        return text;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

/// <summary>
/// 把硬件层返回的稳定英文状态标签翻成当前语言，用于重连/自检弹窗与事件表；
/// 未知内容（如驱动异常原文）保持原样，与审计入库的稳定编码分离。
/// </summary>
public static class ReconnectStatusText
{
    public static string Translate(string? message)
    {
        string text = message?.Trim() ?? string.Empty;
        if (text.Length == 0) return string.Empty;

        return text.ToLowerInvariant() switch
        {
            "mock" => Loc.T("ReconnectStatusMock", "Simulation mode"),
            "settings not applied" => Loc.T("ReconnectStatusSettingsNotApplied", "Settings not applied"),
            "already connected" => Loc.T("ReconnectStatusAlreadyConnected", "Already connected"),
            "test in progress" => Loc.T("ReconnectStatusTestInProgress", "Test in progress"),
            "disabled" => Loc.T("ReconnectStatusDisabled", "Disabled"),
            "reconnected" => Loc.T("ReconnectStatusReconnected", "Reconnected"),
            "no response" => Loc.T("ReconnectStatusNoResponse", "No response"),
            _ => text
        };
    }
}
