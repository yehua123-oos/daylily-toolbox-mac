using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;

namespace VioletToolBox.Mac.Compat;

internal static class DialogHost
{
    public static TopLevel? GetTopLevel(Window? owner = null)
    {
        if (owner is not null) return owner;
        if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            return desktop.MainWindow;
        return null;
    }
}
