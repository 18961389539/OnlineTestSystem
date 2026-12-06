using System.IO;
using OnlineTestSystem.Wpf.Services;

namespace OnlineTestSystem.Wpf.Tests;

public class LoginPreferencesTests
{
    [Fact]
    public void SaveAndLoad_RemembersUserNameOnly()
    {
        string dir = Path.Combine(Path.GetTempPath(), $"ots_login_{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            var path = Path.Combine(dir, "login.json");
            var preferences = new LoginPreferencesService(path);

            preferences.SaveUserName("  admin  ");

            Assert.Equal("admin", preferences.LoadUserName());
            Assert.False(File.ReadAllText(path).Contains("password", StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void SaveEmpty_RemovesPreferenceAndCorruptFileIsIgnored()
    {
        string dir = Path.Combine(Path.GetTempPath(), $"ots_login_{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            var path = Path.Combine(dir, "login.json");
            var preferences = new LoginPreferencesService(path);

            preferences.SaveUserName("admin");
            preferences.SaveUserName(null);
            Assert.Null(preferences.LoadUserName());
            Assert.False(File.Exists(path));

            File.WriteAllText(path, "not-json");
            Assert.Null(preferences.LoadUserName());
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }
}
