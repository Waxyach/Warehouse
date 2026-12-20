using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Warehouse.Services;

public interface IWindowService
{
    XamlRoot? XamlRoot { get; }

    DispatcherQueue? DispatcherQueue { get; }

    nint WindowHandle { get; }

    event Action<string, InfoBarSeverity>? NotificationRequested;

    void AttachWindow(Window window);

    void ShowNotification(string message, InfoBarSeverity severity = InfoBarSeverity.Informational);

    Task<string?> PickSaveFileAsync(string suggestedFileName, string fileTypeLabel, string extension);

    Task<string?> ResolveExportSavePathAsync(
        string suggestedFileName,
        string fileTypeLabel,
        string extension,
        string? defaultExportDirectory);

    Task<string?> PickOpenFileAsync(string extension);

    Task<string?> PickOpenFileAsync(IReadOnlyList<string> extensions);

    Task<string?> PickFolderAsync();

    bool OpenPathInShell(string path);

    Task<bool> PrintPdfBytesAsync(byte[] pdfBytes, string documentName);
}

