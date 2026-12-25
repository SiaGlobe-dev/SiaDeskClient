/* MIT License · Copyright (c) 2026 Elena Me, SiaGlobe, SiaPLC. Source: http://siaplc.ru · Part of SIA GLOBE Ecosystem. · MANIFEST-CODE-MIT */
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;

namespace SiaDeskClient;

/// Сортировка как в Проводнике Windows: папки сверху, потом файлы,
/// внутри — по имени в естественном порядке (file2 раньше file10).
public static class NavSort
{
    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int StrCmpLogicalW(string a, string b);

    private static int Compare(string a, string b)
    {
        try { return StrCmpLogicalW(a, b); }
        catch { return string.Compare(a, b, StringComparison.CurrentCultureIgnoreCase); }
    }

    /// Папки сверху, файлы снизу, каждый список — по имени.
    public static List<NavNode> Order(IEnumerable<NavNode> nodes)
    {
        return nodes
            .OrderByDescending(n => n.IsFolder)
            .ThenBy(n => n.Name, Comparer<string>.Create(Compare))
            .ToList();
    }

    /// Переставить детей узла на месте.
    public static void Reorder(NavNode node)
    {
        if (node.Children.Count < 2) return;

        var ordered = Order(node.Children);

        node.Children.Clear();
        foreach (var child in ordered) node.Children.Add(child);
    }
}
