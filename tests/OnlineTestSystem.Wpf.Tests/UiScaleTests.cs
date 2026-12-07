using System.Windows;

namespace OnlineTestSystem.Wpf.Tests;

[Collection(WpfCollection.Name)]
public class UiScaleTests(WpfDispatcherFixture ui)
{
    [Fact]
    public Task ApplyUiScale_SupportsExpandedRangeAndUpdatesResources()
        => ui.RunAsync(() =>
        {
            double originalScale = App.UiScale;
            try
            {
                App.ApplyUiScale(0.8, persist: false);
                Assert.Equal(0.8, App.UiScale);
                Assert.Equal(9.6, (double)Application.Current.Resources["FontSize.CaptionSmall"]);

                App.ApplyUiScale(1.5, persist: false);
                Assert.Equal(1.5, App.UiScale);
                Assert.Equal(18.0, (double)Application.Current.Resources["FontSize.CaptionSmall"]);

                App.ApplyUiScale(0.79, persist: false);
                Assert.Equal(0.8, App.UiScale);

                App.ApplyUiScale(1.51, persist: false);
                Assert.Equal(1.5, App.UiScale);
            }
            finally
            {
                App.ApplyUiScale(originalScale, persist: false);
            }

            return Task.CompletedTask;
        });
}
