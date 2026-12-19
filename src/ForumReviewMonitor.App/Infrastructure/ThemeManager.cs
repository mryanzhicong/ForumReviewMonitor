using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using ForumReviewMonitor.Core.Services;
using Microsoft.Win32;

namespace ForumReviewMonitor.App.Infrastructure;

public static class ThemeManager
{
    private const int DwmwaUseImmersiveDarkMode = 20;
    private const int DwmwaUseImmersiveDarkModeBefore20H1 = 19;

    public static string CurrentMode { get; private set; } = "System";
    public static bool IsDarkActive { get; private set; }

    [DllImport("dwmapi.dll", PreserveSig = true)]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    public static bool IsSystemDarkMode()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            if (key?.GetValue("AppsUseLightTheme") is int value)
                return value == 0;
        }
        catch
        {
            // Fall back to light mode if registry access is unavailable.
        }
        return false;
    }

    public static bool ResolveIsDark(string? themeMode) => SiteProfileService.NormalizeThemeMode(themeMode) switch
    {
        "Dark" => true,
        "Light" => false,
        _ => IsSystemDarkMode()
    };

    public static void Apply(string? themeMode, Window? window = null)
    {
        CurrentMode = SiteProfileService.NormalizeThemeMode(themeMode);
        IsDarkActive = ResolveIsDark(CurrentMode);

        var resources = Application.Current?.Resources;
        if (resources != null)
        {
            foreach (var (key, hex) in GetPalette(IsDarkActive))
                resources[key] = CreateBrush(hex);
        }

        if (window != null)
            ApplyWindowTitleBar(window, IsDarkActive);
        else if (Application.Current != null)
        {
            foreach (Window w in Application.Current.Windows)
                ApplyWindowTitleBar(w, IsDarkActive);
        }
    }

    public static void ApplyWindowTitleBar(Window window, bool isDark)
    {
        if (!OperatingSystem.IsWindows()) return;
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero) return;
        int dark = isDark ? 1 : 0;
        if (DwmSetWindowAttribute(hwnd, DwmwaUseImmersiveDarkMode, ref dark, sizeof(int)) != 0)
            DwmSetWindowAttribute(hwnd, DwmwaUseImmersiveDarkModeBefore20H1, ref dark, sizeof(int));
    }

    public static Brush GetBrush(string key, string fallbackHex)
    {
        if (Application.Current?.TryFindResource(key) is Brush brush)
            return brush;
        return CreateBrush(fallbackHex);
    }

    private static SolidColorBrush CreateBrush(string hex)
    {
        var brush = (SolidColorBrush)new BrushConverter().ConvertFromString(hex)!;
        brush.Freeze();
        return brush;
    }

    private static IEnumerable<(string Key, string Hex)> GetPalette(bool dark) => dark
        ? new[]
        {
            ("WindowBackgroundBrush", "#0F172A"),
            ("SurfaceBrush", "#1E293B"),
            ("CardBrush", "#162032"),
            ("CardBorderBrush", "#334155"),
            ("TabBorderBrush", "#334155"),
            ("TabIdleBrush", "#162032"),
            ("TabSelectedBrush", "#1E3A5F"),
            ("TabSelectedForegroundBrush", "#93C5FD"),
            ("PrimaryTextBrush", "#E2E8F0"),
            ("HeadingTextBrush", "#F1F5F9"),
            ("MutedTextBrush", "#94A3B8"),
            ("AccentBrush", "#3B82F6"),
            ("InputBackgroundBrush", "#0F172A"),
            ("InputBorderBrush", "#475569"),
            ("ButtonBackgroundBrush", "#263449"),
            ("ButtonForegroundBrush", "#E2E8F0"),
            ("ButtonBorderBrush", "#475569"),
            ("ButtonDisabledBackgroundBrush", "#1B2638"),
            ("ButtonDisabledBorderBrush", "#334155"),
            ("ButtonDisabledForegroundBrush", "#64748B"),
            ("GridRowBackgroundBrush", "#1E293B"),
            ("GridHeaderBackgroundBrush", "#162032"),
            ("GridLineBrush", "#334155"),
            ("NeutralPanelBrush", "#1E293B"),
            ("NeutralPanelBorderBrush", "#334155"),
            ("SuccessPanelBrush", "#143326"),
            ("SuccessTextBrush", "#4ADE80"),
            ("ErrorPanelBrush", "#3B1818"),
            ("ErrorTextBrush", "#F87171"),
            ("InfoPanelBrush", "#172A4A"),
            ("InfoTextBrush", "#60A5FA"),
            ("WarningTextBrush", "#FBBF24"),
            ("ProgressTrackBrush", "#334155"),
            ("PopupHoverBrush", "#263850")
        }
        : new[]
        {
            ("WindowBackgroundBrush", "#F3F5F9"),
            ("SurfaceBrush", "#FFFFFF"),
            ("CardBrush", "#F7F9FC"),
            ("CardBorderBrush", "#DCE4EE"),
            ("TabBorderBrush", "#CCD5E0"),
            ("TabIdleBrush", "#EDF1F6"),
            ("TabSelectedBrush", "#EAF2FF"),
            ("TabSelectedForegroundBrush", "#174FBF"),
            ("PrimaryTextBrush", "#1E293B"),
            ("HeadingTextBrush", "#163861"),
            ("MutedTextBrush", "#526078"),
            ("AccentBrush", "#2563EB"),
            ("InputBackgroundBrush", "#FFFFFF"),
            ("InputBorderBrush", "#AEBAC8"),
            ("ButtonBackgroundBrush", "#FFFFFF"),
            ("ButtonForegroundBrush", "#24364B"),
            ("ButtonBorderBrush", "#AEBAC8"),
            ("ButtonDisabledBackgroundBrush", "#E8EDF3"),
            ("ButtonDisabledBorderBrush", "#C5CED9"),
            ("ButtonDisabledForegroundBrush", "#58677A"),
            ("GridRowBackgroundBrush", "#FFFFFF"),
            ("GridHeaderBackgroundBrush", "#F7F9FC"),
            ("GridLineBrush", "#DCE4EE"),
            ("NeutralPanelBrush", "#EDF2F8"),
            ("NeutralPanelBorderBrush", "#D7E0EA"),
            ("SuccessPanelBrush", "#E8F5EC"),
            ("SuccessTextBrush", "#166534"),
            ("ErrorPanelBrush", "#FFF0EE"),
            ("ErrorTextBrush", "#B42318"),
            ("InfoPanelBrush", "#EAF2FF"),
            ("InfoTextBrush", "#1D4ED8"),
            ("WarningTextBrush", "#B45309"),
            ("ProgressTrackBrush", "#E8EDF5"),
            ("PopupHoverBrush", "#EAF2FF")
        };
}
