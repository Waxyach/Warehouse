using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace Warehouse.Services;

public sealed class WindowService : IWindowService
{
    private Window? _window;

    public XamlRoot? XamlRoot => _window?.Content?.XamlRoot;

    public DispatcherQueue? DispatcherQueue => _window?.DispatcherQueue;

    public nint WindowHandle => _window is null ? 0 : WindowNative.GetWindowHandle(_window);

    public event Action<string, InfoBarSeverity>? NotificationRequested;

    public void AttachWindow(Window window)
    {
        _window = window;
    }

    public void ShowNotification(string message, InfoBarSeverity severity = InfoBarSeverity.Informational)
    {
        if (string.IsNullOrWhiteSpace(message))
        {
            return;
        }

        if (DispatcherQueue is { HasThreadAccess: false } dq)
        {
            dq.TryEnqueue(() => NotificationRequested?.Invoke(message, severity));
            return;
        }

        NotificationRequested?.Invoke(message, severity);
    }

    public async Task<string?> PickSaveFileAsync(string suggestedFileName, string fileTypeLabel, string extension)
    {
        if (_window is null)
        {
            return null;
        }

        var normalizedExt = extension.StartsWith('.') ? extension : $".{extension}";

        var picker = new FileSavePicker
        {
            SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
            SuggestedFileName = suggestedFileName
        };

        picker.FileTypeChoices.Add(fileTypeLabel, new List<string> { normalizedExt });
        InitializeWithWindow.Initialize(picker, WindowHandle);

        var file = await picker.PickSaveFileAsync();
        return file?.Path;
    }

    public async Task<string?> ResolveExportSavePathAsync(
        string suggestedFileName,
        string fileTypeLabel,
        string extension,
        string? defaultExportDirectory)
    {
        var normalizedExt = extension.StartsWith('.') ? extension : $".{extension}";

        if (!string.IsNullOrWhiteSpace(defaultExportDirectory))
        {
            try
            {
                Directory.CreateDirectory(defaultExportDirectory);
                var safeName = string.Concat(suggestedFileName.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));
                if (string.IsNullOrWhiteSpace(safeName))
                {
                    safeName = $"export_{DateTime.Now:yyyyMMdd_HHmmss}";
                }

                var candidate = Path.Combine(defaultExportDirectory, $"{safeName}{normalizedExt}");
                var index = 2;
                while (File.Exists(candidate))
                {
                    candidate = Path.Combine(defaultExportDirectory, $"{safeName} ({index}){normalizedExt}");
                    index++;
                }

                return candidate;
            }
            catch
            {
                // Якщо папку створити не вдалося, відкриваємо стандартний діалог збереження.
            }
        }

        return await PickSaveFileAsync(suggestedFileName, fileTypeLabel, normalizedExt);
    }

    public Task<string?> PickOpenFileAsync(string extension) =>
        PickOpenFileAsync([extension]);

    public async Task<string?> PickOpenFileAsync(IReadOnlyList<string> extensions)
    {
        if (_window is null || extensions.Count == 0)
        {
            return null;
        }

        var picker = new FileOpenPicker
        {
            SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
            ViewMode = PickerViewMode.List
        };

        foreach (var extension in extensions)
        {
            var normalizedExt = extension.StartsWith('.') ? extension : $".{extension}";
            picker.FileTypeFilter.Add(normalizedExt);
        }

        InitializeWithWindow.Initialize(picker, WindowHandle);

        var file = await picker.PickSingleFileAsync();
        return file?.Path;
    }

    public async Task<string?> PickFolderAsync()
    {
        if (_window is null)
        {
            return null;
        }

        var picker = new FolderPicker
        {
            SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
            ViewMode = PickerViewMode.List
        };

        picker.FileTypeFilter.Add("*");
        InitializeWithWindow.Initialize(picker, WindowHandle);

        var folder = await picker.PickSingleFolderAsync();
        return folder?.Path;
    }

    public bool OpenPathInShell(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        try
        {
            if (Directory.Exists(path) || File.Exists(path))
            {
                Process.Start(new ProcessStartInfo(path)
                {
                    UseShellExecute = true
                });
                return true;
            }

            return false;
        }
        catch
        {
            return false;
        }
    }

    public async Task<bool> PrintPdfBytesAsync(byte[] pdfBytes, string documentName)
    {
        if (pdfBytes is null || pdfBytes.Length == 0)
        {
            return false;
        }

        var safeName = string.Concat(documentName.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));
        if (string.IsNullOrWhiteSpace(safeName))
        {
            safeName = $"document_{DateTime.Now:yyyyMMdd_HHmmss}";
        }

        var tempDir = Path.Combine(Path.GetTempPath(), "WarehousePrint");
        Directory.CreateDirectory(tempDir);

        var filePath = Path.Combine(tempDir, $"{safeName}_{DateTime.Now:HHmmss}.pdf");
        await File.WriteAllBytesAsync(filePath, pdfBytes);

        try
        {
            Process.Start(new ProcessStartInfo(filePath)
            {
                UseShellExecute = true,
                Verb = "print"
            });
            return true;
        }
        catch (Win32Exception)
        {
            Process.Start(new ProcessStartInfo(filePath)
            {
                UseShellExecute = true
            });
            return true;
        }
    }
}

