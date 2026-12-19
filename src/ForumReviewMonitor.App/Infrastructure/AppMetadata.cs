using System;
using System.Reflection;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ForumReviewMonitor.App.Infrastructure;

public static class AppMetadata
{
    private static readonly Assembly AppAssembly = typeof(AppMetadata).Assembly;

    public static string AssemblyName { get; } = AppAssembly.GetName().Name ?? "ForumReviewMonitor";

    public static string Version { get; } = ResolveVersion();

    public static string VersionTag { get; } = "v" + Version;

    public static string Copyright { get; } =
        AppAssembly.GetCustomAttribute<AssemblyCopyrightAttribute>()?.Copyright ?? "";

    public static string AboutText { get; } =
        string.IsNullOrWhiteSpace(Copyright)
            ? $"Discourse 论坛审核助手 · {VersionTag}"
            : $"Discourse 论坛审核助手 · {VersionTag}    {Copyright}";

    public static Uri IconUri { get; } =
        new($"pack://application:,,,/{AssemblyName};component/Assets/app.ico");

    public static Uri LogoUri { get; } =
        new($"pack://application:,,,/{AssemblyName};component/Assets/app-logo.png");

    public static ImageSource LogoImage => BitmapFrame.Create(LogoUri);

    private static string ResolveVersion()
    {
        var informational = AppAssembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (!string.IsNullOrWhiteSpace(informational))
        {
            int plus = informational.IndexOf('+');
            return plus >= 0 ? informational[..plus] : informational;
        }
        var version = AppAssembly.GetName().Version;
        return version == null ? "0.0.0" : $"{version.Major}.{version.Minor}.{version.Build}";
    }
}
