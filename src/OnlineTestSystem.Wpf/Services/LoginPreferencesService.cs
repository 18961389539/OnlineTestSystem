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
        try
        {
            if (!File.Exists(_path)) return null;
            var json = File.ReadAllText(_path);
            var value = JsonSerializer.Deserialize<LoginPreference>(json);
            return string.IsNullOrWhiteSpace(value?.UserName) ? null : value.UserName;
        }
        catch
        {
            // 偏好文件损坏不应阻止登录。
            return null;
        }
    }

    public void SaveUserName(string? userName)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(userName))
            {
                if (File.Exists(_path)) File.Delete(_path);
                return;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            var json = JsonSerializer.Serialize(new LoginPreference { UserName = userName.Trim() });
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
    }
}
