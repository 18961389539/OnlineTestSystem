using System.Windows;
using OnlineTestSystem.Wpf.Views;

namespace OnlineTestSystem.Wpf.Tests;

[Collection(WpfCollection.Name)]
public class ManualElectricInputWindowTests(WpfDispatcherFixture ui)
{
    [Fact]
    public Task Dialog_LoadsWithResources_AndValidatesInputs()
        => ui.RunAsync(() =>
        {
            var window = new ManualElectricInputWindow(0.85);
            var content = (FrameworkElement)window.Content;
            content.Measure(new Size(460, 520));
            content.Arrange(new Rect(0, 0, 460, 520));
            content.UpdateLayout();

            Assert.True(ManualElectricInputWindow.TryParseValues("220", "4.0", "0.5", out var input, out _));
            Assert.Equal(440, input.Power, 3);
            Assert.Equal(0.5, input.PowerFactor, 3);

            Assert.False(ManualElectricInputWindow.TryParseValues("", "4", "1", out _, out _));
            Assert.False(ManualElectricInputWindow.TryParseValues("0", "4", "1", out _, out _));
            Assert.False(ManualElectricInputWindow.TryParseValues("220", "-1", "1", out _, out _));
            Assert.False(ManualElectricInputWindow.TryParseValues("220", "4", "-0.1", out _, out _));
            return Task.CompletedTask;
        });
}
