using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace System.Windows.Forms;

public enum DialogResult
{
    None = 0,
    OK = 1,
    Cancel = 2,
    Abort = 3,
    Retry = 4,
    Ignore = 5,
    Yes = 6,
    No = 7
}

public class FolderBrowserDialog : IDisposable
{
    public string Description { get; set; } = "选择文件夹";
    public string SelectedPath { get; set; } = "";
    public string InitialDirectory { get; set; } = "";
    public bool ShowNewFolderButton { get; set; } = true;
    public bool UseDescriptionForTitle { get; set; }
    public Environment.SpecialFolder RootFolder { get; set; }

    public DialogResult ShowDialog() => ShowDialog(null);

    public DialogResult ShowDialog(Window? owner)
    {
        var top = VioletToolBox.Mac.Compat.DialogHost.GetTopLevel(owner);
        if (top is null) return DialogResult.Cancel;
        var path = Dispatcher.UIThread.InvokeAsync(async () =>
        {
            var options = new FolderPickerOpenOptions { Title = Description, AllowMultiple = false };
            var initial = !string.IsNullOrWhiteSpace(InitialDirectory) ? InitialDirectory : SelectedPath;
            if (!string.IsNullOrWhiteSpace(initial) && Directory.Exists(initial))
                options.SuggestedStartLocation = await top.StorageProvider.TryGetFolderFromPathAsync(initial);
            var folders = await top.StorageProvider.OpenFolderPickerAsync(options);
            return folders.Count > 0 ? folders[0].TryGetLocalPath() : null;
        }).GetAwaiter().GetResult();
        if (string.IsNullOrEmpty(path)) return DialogResult.Cancel;
        SelectedPath = path!;
        return DialogResult.OK;
    }

    public void Dispose() { }
}

public class OpenFileDialog : IDisposable
{
    public string Title { get; set; } = "选择文件";
    public string FileName { get; set; } = "";
    public string Filter { get; set; } = "";
    public string InitialDirectory { get; set; } = "";
    public bool Multiselect { get; set; }
    public bool CheckFileExists { get; set; } = true;
    public string[] FileNames { get; private set; } = Array.Empty<string>();

    public DialogResult ShowDialog() => ShowDialog(null);

    public DialogResult ShowDialog(Window? owner)
    {
        var top = VioletToolBox.Mac.Compat.DialogHost.GetTopLevel(owner);
        if (top is null) return DialogResult.Cancel;
        var files = Dispatcher.UIThread.InvokeAsync(async () =>
        {
            var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = Title,
                AllowMultiple = Multiselect
            });
            return files.Select(f => f.TryGetLocalPath()).Where(p => !string.IsNullOrEmpty(p)).ToArray()!;
        }).GetAwaiter().GetResult();
        if (files.Length == 0) return DialogResult.Cancel;
        FileNames = files;
        FileName = files[0];
        return DialogResult.OK;
    }

    public void Dispose() { }
}

public class SaveFileDialog : IDisposable
{
    public string Title { get; set; } = "保存文件";
    public string FileName { get; set; } = "";
    public string Filter { get; set; } = "";
    public string InitialDirectory { get; set; } = "";
    public string DefaultExt { get; set; } = "";
    public bool OverwritePrompt { get; set; } = true;

    public DialogResult ShowDialog() => ShowDialog(null);

    public DialogResult ShowDialog(Window? owner)
    {
        var top = VioletToolBox.Mac.Compat.DialogHost.GetTopLevel(owner);
        if (top is null) return DialogResult.Cancel;
        var path = Dispatcher.UIThread.InvokeAsync(async () =>
        {
            var file = await top.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = Title,
                SuggestedFileName = FileName,
                DefaultExtension = DefaultExt.TrimStart('.')
            });
            return file?.TryGetLocalPath();
        }).GetAwaiter().GetResult();
        if (string.IsNullOrEmpty(path)) return DialogResult.Cancel;
        FileName = path!;
        return DialogResult.OK;
    }

    public void Dispose() { }
}
