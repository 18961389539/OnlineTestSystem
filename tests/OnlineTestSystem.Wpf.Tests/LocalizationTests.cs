using System.Windows;
using OnlineTestSystem.Wpf.Services;

namespace OnlineTestSystem.Wpf.Tests;

/// <summary>三套语言资源必须键集合一致，避免切换德文/中文后出现空白文案。</summary>
[Collection(WpfCollection.Name)]
public class LocalizationTests(WpfDispatcherFixture ui)
{
    [Fact]
    public Task LanguageDictionaries_HaveIdenticalKeys()
        => ui.RunAsync(async () =>
        {
            await Task.CompletedTask;
            var english = Load("en-US");
            var chinese = Load("zh-CN");
            var german = Load("de-DE");

            var englishKeys = english.Keys.Cast<object>().Select(x => x.ToString()!).ToHashSet(StringComparer.Ordinal);
            var chineseKeys = chinese.Keys.Cast<object>().Select(x => x.ToString()!).ToHashSet(StringComparer.Ordinal);
            var germanKeys = german.Keys.Cast<object>().Select(x => x.ToString()!).ToHashSet(StringComparer.Ordinal);

            Assert.Empty(englishKeys.Except(germanKeys));
            Assert.Empty(germanKeys.Except(englishKeys));
            Assert.Empty(englishKeys.Except(chineseKeys));
            Assert.Empty(chineseKeys.Except(englishKeys));

            Assert.Equal("Deutsch", german["LangGerman"]);
            Assert.Equal("Auf Deutsch umgeschaltet", german["MsgLanguageSwitched"]);
        });

    private static ResourceDictionary Load(string language)
        => new()
        {
            Source = new Uri(
                $"/OnlineTestSystem.Wpf;component/Resources/Strings.{language}.xaml",
                UriKind.Relative)
        };
}
