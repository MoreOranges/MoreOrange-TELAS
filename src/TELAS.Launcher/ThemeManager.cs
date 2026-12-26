using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;

namespace TELAS.Launcher;

public enum AppThemeMode
{
    System,
    Light,
    Dark
}

public static class ThemeManager
{
    public static AppThemeMode CurrentMode { get; private set; } = AppThemeMode.System;
    public static bool IsCurrentlyLight { get; private set; }

    public static AppThemeMode Parse(string? raw) => raw?.Trim().ToLowerInvariant() switch
    {
        "light" => AppThemeMode.Light,
        "dark" => AppThemeMode.Dark,
        _ => AppThemeMode.System
    };

    public static string ToConfigString(AppThemeMode mode) => mode switch
    {
        AppThemeMode.Light => "light",
        AppThemeMode.Dark => "dark",
        _ => "system"
    };

    public static bool IsSystemLightTheme()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            var val = key?.GetValue("AppsUseLightTheme");
            if (val is int flag) return flag != 0;
        }
        catch
        {
            // Default to dark if registry cannot be read.
        }
        return false;
    }

    public static void Apply(AppThemeMode mode)
    {
        CurrentMode = mode;
        bool isLight = mode switch
        {
            AppThemeMode.Light => true,
            AppThemeMode.Dark => false,
            _ => IsSystemLightTheme()
        };
        IsCurrentlyLight = isLight;

        var res = Application.Current.Resources;
        if (isLight)
        {
            Set(res, "BgCanvas", "#F3F5F8");
            Set(res, "BgSidebar", "#FFFFFF");
            Set(res, "BgSurface", "#FFFFFF");
            Set(res, "BgElevated", "#F8FAFC");
            Set(res, "BgConsole", "#F1F5F9");
            Set(res, "FgConsole", "#1E293B");
            Set(res, "HoverBg", "#F1F5F9");
            Set(res, "BorderSubtle", "#E2E8F0");
            Set(res, "TextPrimary", "#0F172A");
            Set(res, "TextMuted", "#64748B");
            Set(res, "Accent", "#0284C7");
            Set(res, "AccentHover", "#0369A1");
            Set(res, "PrimaryBtnFg", "#FFFFFF");
            Set(res, "InputBg", "#FFFFFF");
            Set(res, "CheckBoxBorder", "#94A3B8");
            Set(res, "DisabledBg", "#CBD5E1");
            Set(res, "DisabledFg", "#64748B");
            Set(res, "ActiveNavBg", "#E0F2FE");
            Set(res, "ActiveNavFg", "#0369A1");
            Set(res, "NeutralBg", "#E2E8F0");
            Set(res, "PassBg", "#DCFCE7");
            Set(res, "PassFg", "#15803D");
            Set(res, "WarnBg", "#FEF3C7");
            Set(res, "WarnFg", "#B45309");
            Set(res, "FailBg", "#FEE2E2");
            Set(res, "FailFg", "#B91C1C");
        }
        else
        {
            Set(res, "BgCanvas", "#0E1015");
            Set(res, "BgSidebar", "#12151C");
            Set(res, "BgSurface", "#171B24");
            Set(res, "BgElevated", "#202532");
            Set(res, "BgConsole", "#0A0C10");
            Set(res, "FgConsole", "#D1D5DB");
            Set(res, "HoverBg", "#2A3142");
            Set(res, "BorderSubtle", "#2A3040");
            Set(res, "TextPrimary", "#F3F4F6");
            Set(res, "TextMuted", "#9CA3AF");
            Set(res, "Accent", "#38BDF8");
            Set(res, "AccentHover", "#0EA5E9");
            Set(res, "PrimaryBtnFg", "#06121A");
            Set(res, "InputBg", "#0E1015");
            Set(res, "CheckBoxBorder", "#3B4358");
            Set(res, "DisabledBg", "#2A3040");
            Set(res, "DisabledFg", "#6B7280");
            Set(res, "ActiveNavBg", "#163244");
            Set(res, "ActiveNavFg", "#38BDF8");
            Set(res, "NeutralBg", "#1E222E");
            Set(res, "PassBg", "#123524");
            Set(res, "PassFg", "#4ADE80");
            Set(res, "WarnBg", "#3B290C");
            Set(res, "WarnFg", "#FBBF24");
            Set(res, "FailBg", "#3B1518");
            Set(res, "FailFg", "#F87171");
        }
    }

    public static SolidColorBrush GetBrush(string key) =>
        Application.Current.Resources[key] as SolidColorBrush ?? Brushes.Transparent;

    private static void Set(ResourceDictionary res, string key, string hex) =>
        res[key] = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
}
