using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace Microsoft.Win32;

/// <summary>
/// WPF Microsoft.Win32.OpenFileDialog 的 Avalonia 兼容实现。
/// 复用上游代码时无需修改调用点；macOS 下通过原生 NSOpenPanel 选择文件。
/// </summary>
public class OpenFileDialog
{
    public string Title { get; set; } = "选择文件";
    public string InitialDirectory { get; set; } = "";
    public string FileName { get; set; } = "";
    public string DefaultExt { get; set; } = "";
    public bool Multiselect { get; set; }
    public bool CheckFileExists { get; set; } = true;
    public string Filter { get; set; } = "";
    public IReadOnlyList<string> FileNames { get; private set; } = Array.Empty<string>();

    public bool? ShowDialog() => ShowDialog(null);

    public bool? ShowDialog(Window? owner)
    {
        var top = VioletToolBox.Mac.Compat.DialogHost.GetTopLevel(owner);
        if (top is null) return false;
        return Dispatcher.UIThread.InvokeAsync(async () =>
        {
            var options = new FilePickerOpenOptions
            {
                Title = Title,
                AllowMultiple = Multiselect,
                FileTypeFilter = ParseFilter(Filter)
            };
            if (!string.IsNullOrWhiteSpace(InitialDirectory) && Directory.Exists(InitialDirectory))
                options.SuggestedStartLocation = await top.StorageProvider.TryGetFolderFromPathAsync(InitialDirectory);
            var files = await top.StorageProvider.OpenFilePickerAsync(options);
            FileNames = files.Select(f => f.TryGetLocalPath()).Where(p => !string.IsNullOrEmpty(p)).ToArray()!;
            if (FileNames.Count > 0) FileName = FileNames[0];
            return FileNames.Count > 0;
        }).GetAwaiter().GetResult();
    }

    internal static List<FilePickerFileType>? ParseFilter(string filter)
    {
        if (string.IsNullOrWhiteSpace(filter)) return null;
        var result = new List<FilePickerFileType>();
        foreach (var part in filter.Split('|'))
        {
            var idx = part.IndexOf('(');
            if (idx < 0) continue;
            var label = part[..idx].Trim();
            var ext = part[(idx + 1)..].TrimEnd(')').Split(';')
                .Select(s => s.Trim().TrimStart('*'))
                .Where(s => s.StartsWith('.'))
                .ToArray();
            if (ext.Length > 0) result.Add(new FilePickerFileType(label) { Patterns = ext });
        }
        return result.Count > 0 ? result : null;
    }
}

/// <summary>
/// WPF Microsoft.Win32.SaveFileDialog 的 Avalonia 兼容实现。
/// </summary>
public class SaveFileDialog
{
    public string Title { get; set; } = "保存文件";
    public string InitialDirectory { get; set; } = "";
    public string FileName { get; set; } = "";
    public string DefaultExt { get; set; } = "";
    public string Filter { get; set; } = "";
    public bool OverwritePrompt { get; set; } = true;
    public bool AddExtension { get; set; } = true;

    public string? ShowDialog() => ShowDialog(null);

    public string? ShowDialog(Window? owner)
    {
        var top = VioletToolBox.Mac.Compat.DialogHost.GetTopLevel(owner);
        if (top is null) return null;
        return Dispatcher.UIThread.InvokeAsync(async () =>
        {
            var options = new FilePickerSaveOptions
            {
                Title = Title,
                SuggestedFileName = FileName,
                DefaultExtension = DefaultExt.TrimStart('.'),
                FileTypeChoices = OpenFileDialog.ParseFilter(Filter)
            };
            if (!string.IsNullOrWhiteSpace(InitialDirectory) && Directory.Exists(InitialDirectory))
                options.SuggestedStartLocation = await top.StorageProvider.TryGetFolderFromPathAsync(InitialDirectory);
            var file = await top.StorageProvider.SaveFilePickerAsync(options);
            var path = file?.TryGetLocalPath();
            if (!string.IsNullOrEmpty(path)) FileName = path!;
            return path;
        }).GetAwaiter().GetResult();
    }
}
