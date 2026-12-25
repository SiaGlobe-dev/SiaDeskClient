/* MIT License · Copyright (c) 2026 Elena Me, SiaGlobe, SiaPLC. Source: http://siaplc.ru · Part of SIA GLOBE Ecosystem. · MANIFEST-CODE-MIT */
using System;
using System.Runtime.InteropServices;
using System.Text;

namespace SiaDeskClient.Services;

/// <summary>
/// Кто впереди на экране: оболочка Windows (панель задач, «Пуск», поиск,
/// представление задач) или обычное окно. Нужно режиму «окно поверх панели
/// задач»: пока оболочка открыта, верхний слой уступаем ей, иначе держим сами.
/// Только чтение состояния — ничего не двигает и не скрывает.
/// </summary>
public static class ShellLayer
{
    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassNameW(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

    private static readonly string[] ShellClasses =
    {
        "Shell_TrayWnd",                  // панель задач
        "Shell_SecondaryTrayWnd",         // панель задач на втором мониторе
        "Windows.UI.Core.CoreWindow",     // «Пуск», поиск, центр уведомлений
        "XamlExplorerHostIslandWindow",   // представление задач / alt-tab
        "Shell_CharmWindow",
        "SearchUI",
        "TopLevelWindowForSearchUI"
    };

    /// <summary>Открыто ли сейчас меню оболочки поверх остальных окон.</summary>
    public static bool IsShellInFront()
    {
        var h = GetForegroundWindow();
        if (h == IntPtr.Zero) return false;

        var sb = new StringBuilder(256);
        if (GetClassNameW(h, sb, sb.Capacity) == 0) return false;

        var cls = sb.ToString();
        foreach (var shell in ShellClasses)
            if (string.Equals(cls, shell, StringComparison.Ordinal)) return true;

        return false;
    }
}
