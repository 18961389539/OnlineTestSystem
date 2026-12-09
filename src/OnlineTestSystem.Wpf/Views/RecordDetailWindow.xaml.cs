using System.Windows;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Wpf.ViewModels;

namespace OnlineTestSystem.Wpf.Views;

public partial class RecordDetailWindow : Window
{
    public RecordDetailWindow(HistoryDetailViewModel vm, TestRecord record)
    {
        InitializeComponent();
        DetailView.DataContext = vm;
        Loaded += async (_, _) => await vm.LoadAsync(record);
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();
}
