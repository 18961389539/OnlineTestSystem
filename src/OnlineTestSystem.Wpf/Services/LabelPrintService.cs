using System.Printing;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using OnlineTestSystem.Core.Models;

namespace OnlineTestSystem.Wpf.Services;

/// <summary>
/// 标签打印。支持指定打印机队列与自定义纸张尺寸；
/// 自动打印走独立 STA 线程，打印机脱机时不会卡住测试主流程。
/// </summary>
public class LabelPrintService
{
    private const double DipPerMm = 96.0 / 25.4;
    private readonly LabelDocumentBuilder _builder = new();

    public FixedDocument BuildDocument(TestRecord record, LabelOptions options)
        => _builder.Build(record, options);

    public IReadOnlyList<string> GetInstalledPrinters()
    {
        try
        {
            using var server = new LocalPrintServer();
            return server
                .GetPrintQueues(new[] { EnumeratedPrintQueueTypes.Local, EnumeratedPrintQueueTypes.Connections })
                .Select(q => string.IsNullOrWhiteSpace(q.FullName) ? q.Name : q.FullName)
                .Where(x => !string.IsNullOrWhiteSpace(x))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(x => x, StringComparer.CurrentCulture)
                .ToList();
        }
        catch
        {
            // 打印服务被禁用（部分精简系统）时返回空列表，界面仍可手动输入队列名
            return Array.Empty<string>();
        }
    }

    public bool Print(FixedDocument document, LabelOptions options, bool allowPrinterDialog, out string? error)
    {
        error = null;
        LocalPrintServer? server = null;
        try
        {
            var dialog = new PrintDialog();
            PrintQueue? queue = null;

            if (!string.IsNullOrWhiteSpace(options.PrinterName))
            {
                server = new LocalPrintServer();
                try
                {
                    queue = server.GetPrintQueue(options.PrinterName);
                }
                catch
                {
                    queue = null;
                }
            }

            if (queue == null && allowPrinterDialog)
            {
                if (dialog.ShowDialog() != true)
                {
                    error = "cancelled";
                    return false;
                }
                queue = dialog.PrintQueue;
            }

            queue ??= LocalPrintServer.GetDefaultPrintQueue();
            dialog.PrintQueue = queue;

            // 标签机按驱动里配置的纸张走；这里再显式给一次自定义尺寸，
            // 避免驱动默认 A4 时把 60×40 的标签缩放到整页。
            var ticket = dialog.PrintTicket;
            if (ticket != null)
            {
                ticket.PageMediaSize = new PageMediaSize(
                    PageMediaSizeName.Unknown,
                    options.WidthMm * DipPerMm,
                    options.HeightMm * DipPerMm);
                ticket.PageOrientation = PageOrientation.Portrait;
                dialog.PrintTicket = ticket;
            }

            dialog.PrintDocument(document.DocumentPaginator, "Test label");
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
        finally
        {
            server?.Dispose();
        }
    }

    /// <summary>
    /// 测试完成后自动打印：独立 STA 线程构建并发送，失败只回调错误、不影响主流程。
    /// </summary>
    public virtual void PrintInBackground(TestRecord record, LabelOptions options, Action<string>? onError = null)
    {
        var thread = new Thread(() =>
        {
            try
            {
                var document = _builder.Build(record, options);
                if (!Print(document, options, allowPrinterDialog: false, out var error)
                    && !string.Equals(error, "cancelled", StringComparison.Ordinal))
                {
                    onError?.Invoke(error ?? "unknown");
                }
            }
            catch (Exception ex)
            {
                onError?.Invoke(ex.Message);
            }
        })
        {
            IsBackground = true,
            Name = "LabelPrint"
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
    }
}
