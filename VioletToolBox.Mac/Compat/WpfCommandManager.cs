using System;

namespace System.Windows.Input;

/// <summary>
/// WPF CommandManager 兼容层：Avalonia 无 RequerySuggested 全局事件，
/// 这里提供空实现以直接复用上游 RelayCommand 等纯逻辑代码。
/// </summary>
public static class CommandManager
{
    public static event EventHandler RequerySuggested
    {
        add { }
        remove { }
    }

    public static void InvalidateRequerySuggested() { }
}
