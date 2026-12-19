using System;
using System.Linq;
using ForumReviewMonitor.Core.Models;

namespace ForumReviewMonitor.Core.Services;

public static class SiteProfileService
{
    public static bool HasCredentials(Settings site) =>
        !string.IsNullOrWhiteSpace(site.AuthMode == "Cookie" ? site.Cookie : site.ApiKey);

    public static Settings CopySite(Settings site) => new()
    {
        ForumUrl = site.ForumUrl,
        AuthMode = site.AuthMode,
        Cookie = site.Cookie,
        ApiKey = site.ApiKey,
        ApiUsername = site.ApiUsername,
        IntervalMinutes = site.IntervalMinutes,
        RepeatMinutes = site.RepeatMinutes,
        OverdueHours = site.OverdueHours,
        CloseToTray = site.CloseToTray,
        ThemeMode = NormalizeThemeMode(site.ThemeMode),
        WeCom = new RobotSettings { Enabled = site.WeCom.Enabled, Webhook = site.WeCom.Webhook, Secret = site.WeCom.Secret },
        DingTalk = new RobotSettings { Enabled = site.DingTalk.Enabled, Webhook = site.DingTalk.Webhook, Secret = site.DingTalk.Secret },
        Feishu = new RobotSettings { Enabled = site.Feishu.Enabled, Webhook = site.Feishu.Webhook, Secret = site.Feishu.Secret }
    };

    public static string NormalizeThemeMode(string? mode) => mode switch
    {
        "Light" => "Light",
        "Dark" => "Dark",
        _ => "System"
    };

    public static Settings Select(Settings current, Settings selected, bool keepCurrent)
    {
        var root = CopySite(selected);
        root.CloseToTray = current.CloseToTray;
        root.ThemeMode = NormalizeThemeMode(current.ThemeMode);
        root.OtherForums = current.OtherForums.Where(s => s != selected).Select(CopySite).ToList();
        if (keepCurrent) root.OtherForums.Add(CopySite(current));
        CheckUnique(root);
        return root;
    }

    public static void CheckUnique(Settings root)
    {
        root.ValidateAuthentication(false);
        if (root.OtherForums.Any(s => s.BaseUri == root.BaseUri))
            throw new InvalidOperationException("该论坛已存在，请从论坛列表中选择。");
    }
}
