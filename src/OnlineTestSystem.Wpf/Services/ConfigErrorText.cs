using OnlineTestSystem.Core.Services;

namespace OnlineTestSystem.Wpf.Services;

/// <summary>
/// 配置 / 安全类异常的文案出口。
/// 这类异常在 Core / Data 层只给英文技术描述（日志、排障、单测断言都靠它），
/// 界面必须经这里换成本地化文案，否则中文 / 德文界面会冒出英文长句。
/// 没有 <c>Code</c> 的旧抛出点退回英文描述 —— 至少不丢信息。
/// </summary>
public static class ConfigErrorText
{
    public static string Describe(Exception ex)
    {
        string? code = ex switch
        {
            TestConfigurationException t => t.Code,
            HardwareSafetyException h => h.Code,
            _ => null
        };
        if (string.IsNullOrEmpty(code)) return ex.Message;

        string text = Loc.T(code, ex.Message);
        // 资源缺失时 Loc.T 直接回退英文原文，不要拿占位符去格式化。
        if (text == ex.Message) return text;

        object[] args = Arguments(ex);
        if (args.Length == 0)
        {
            // 本地化文案带占位符但异常没带实参（漏传）：宁可用英文原文，
            // 也不能把 "{0}" 原样显示给操作员。
            return text.Contains('{') ? ex.Message : text;
        }

        try
        {
            return string.Format(text, args);
        }
        catch (FormatException)
        {
            // 占位符数量 / 格式与实参不匹配，同样退回英文原文而不是崩在 UI 线程上。
            return ex.Message;
        }
    }

    private static object[] Arguments(Exception ex) => ex switch
    {
        TestConfigurationException t => t.Args,
        HardwareSafetyException h => h.Args,
        _ => Array.Empty<object>()
    };
}
