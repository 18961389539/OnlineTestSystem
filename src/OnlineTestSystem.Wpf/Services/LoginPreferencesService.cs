using System.IO;
using System.Text.Json;

namespace OnlineTestSystem.Wpf.Services;

/// <summary>
/// 登录页的本地偏好：只记住用户名，绝不保存口令。
/// 文件位于当前用户的 LocalAppData，不随配置包导出，也不写入数据库。
/// </summary>
public sealed class LoginPreferencesService
{
    private readonly string _path;

    public LoginPreferencesService()
        : this(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "OnlineTestSystem",
            "login-preferences.json"))
    {
    }

    public LoginPreferencesService(string path) => _path = path;

    public string? LoadUserName()
    {
        var pref = Load();
        return string.IsNullOrWhiteSpace(pref?.UserName) ? null : pref.UserName;
    }

    public void SaveUserName(string? userName)
    {
        var current = Load() ?? new LoginPreference();
        current.UserName = string.IsNullOrWhiteSpace(userName) ? null : userName.Trim();
        Save(current);
    }

    public bool LoadHasSeenOnboarding() => Load()?.HasSeenOnboarding == true;

    public void SaveHasSeenOnboarding(bool seen)
    {
        var current = Load() ?? new LoginPreference();
        current.HasSeenOnboarding = seen;
        Save(current);
    }

    private LoginPreference? Load()
    {
        try
        {
            if (!File.Exists(_path)) return null;
            var json = File.ReadAllText(_path);
            return JsonSerializer.Deserialize<LoginPreference>(json);
        }
        catch
        {
            // 偏好文件损坏不应阻止登录。
            return null;
        }
    }

    private void Save(LoginPreference preference)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(preference.UserName) && !preference.HasSeenOnboarding)
            {
                if (File.Exists(_path)) File.Delete(_path);
                return;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            var json = JsonSerializer.Serialize(preference);
            File.WriteAllText(_path, json);
        }
        catch
        {
            // 只读磁盘或权限不足时静默降级为本次会话内记住。
        }
    }

    private sealed class LoginPreference
    {
        public string? UserName { get; set; }
        public bool HasSeenOnboarding { get; set; }
    }
}
