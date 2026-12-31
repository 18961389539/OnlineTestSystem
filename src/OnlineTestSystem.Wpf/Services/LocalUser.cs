namespace OnlineTestSystem.Wpf.Services;

/// <summary>
/// 单机单用户身份：设备不再有登录账号与角色，操作记录与测试记录统一归属本机。
/// 数据库里仍写稳定的 <see cref="UserName"/>（"local"），界面显示时再按当前语言翻译；
/// 旧记录里的历史用户名（admin/operator 等）按原样显示。
/// </summary>
public static class LocalUser
{
    public const string UserName = "local";
    public const string Role = "";

    /// <summary>写入测试记录/报告的操作员显示名。</summary>
    public static string DisplayName => Loc.T("LocalOperatorName", "Local operator");

    /// <summary>变更记录里操作人的显示文本：本机新记录翻译为「本机」，旧账号记录原样保留。</summary>
    public static string DisplayNameFor(string? userName)
        => string.IsNullOrWhiteSpace(userName)
           || string.Equals(userName, UserName, StringComparison.OrdinalIgnoreCase)
            ? Loc.T("LocalOperatorShort", "Local")
            : userName;
}
