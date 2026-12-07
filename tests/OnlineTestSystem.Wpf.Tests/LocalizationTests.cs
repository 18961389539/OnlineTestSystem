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

    [Fact]
    public Task GermanAuditDetailText_IsTranslatedAtDisplayTime()
        => ui.RunAsync(async () =>
        {
            await Task.CompletedTask;

            var dictionaries = Application.Current.Resources.MergedDictionaries;
            int index = -1;
            for (int i = 0; i < dictionaries.Count; i++)
            {
                if ((dictionaries[i].Source?.OriginalString ?? string.Empty)
                    .Contains("Strings.", StringComparison.OrdinalIgnoreCase))
                {
                    index = i;
                    break;
                }
            }

            Assert.True(index >= 0);
            var original = dictionaries[index];
            dictionaries[index] = Load("de-DE");
            try
            {
                Assert.Equal("Konto deaktiviert", AuditDetailText.Translate("account disabled"));
                Assert.Equal("Passwort durch Administrator zurückgesetzt",
                    AuditDetailText.Translate("password reset by administrator"));
                Assert.Equal("12 Eintrag/Einträge entfernt",
                    AuditDetailText.Translate("12 record(s) removed"));
                Assert.Equal("Rolle", AuditDetailText.FieldLabel("Role"));
                Assert.Equal("Aktiv", AuditDetailText.FieldValue("IsActive", "True"));
                Assert.Equal("Bediener", AuditDetailText.FieldValue("Role", "Operator"));

                // 自 v2 起条码与标定档绑定随配方走，配方审计详情里会出现这两个字段：
                // 缺映射会直接显示英文属性名，现场看不懂改了哪一项。
                Assert.Equal("Barcode", AuditDetailText.FieldLabel("UseBarcode"));
                Assert.Equal("Kalibrierprofil", AuditDetailText.FieldLabel("CalibrationProfileKey"));
                Assert.Equal("Ja", AuditDetailText.FieldValue("UseBarcode", "True"));
                // 空串表示「自动选档」，不能显示成空白
                Assert.Equal("Automatisch (nach gemessener Spannung)",
                    AuditDetailText.FieldValue("CalibrationProfileKey", string.Empty));
                Assert.Equal("Amend3b", AuditDetailText.FieldValue("CalibrationProfileKey", "Amend3b"));
            }
            finally
            {
                dictionaries[index] = original;
            }
        });

    private static ResourceDictionary Load(string language)
        => new()
        {
            Source = new Uri(
                $"/OnlineTestSystem.Wpf;component/Resources/Strings.{language}.xaml",
                UriKind.Relative)
        };
}
