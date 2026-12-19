using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using ForumReviewMonitor.Core.Models;

namespace ForumReviewMonitor.Core.Services;

public sealed class ConfigExportBundle
{
    public string Format { get; set; } = "ForumReviewMonitor.Config";
    public int Version { get; set; } = 1;
    public bool IncludesSecrets { get; set; }
    public DateTimeOffset ExportedAt { get; set; } = DateTimeOffset.UtcNow;
    public Settings Settings { get; set; } = new();
}

public sealed record ConfigImportResult(
    Settings Settings,
    int SiteCount,
    bool IncludesSecrets,
    int PreservedCredentialSites);

public static class SettingsTransferService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    public static string ExportJson(Settings settings, bool includeSecrets)
    {
        var copy = CloneAll(settings, includeSecrets);
        var bundle = new ConfigExportBundle
        {
            IncludesSecrets = includeSecrets,
            ExportedAt = DateTimeOffset.UtcNow,
            Settings = copy
        };
        return JsonSerializer.Serialize(bundle, JsonOptions);
    }

    public static ConfigImportResult ParseImportJson(string json, Settings? currentLocal = null)
    {
        if (string.IsNullOrWhiteSpace(json))
            throw new InvalidOperationException("配置文件内容为空。");

        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
            throw new InvalidOperationException("配置文件格式无效，根节点应为 JSON 对象。");

        Settings imported;
        bool includesSecrets;
        if (root.TryGetProperty("Settings", out var settingsEl) || root.TryGetProperty("settings", out settingsEl))
        {
            var bundle = JsonSerializer.Deserialize<ConfigExportBundle>(json, JsonOptions)
                ?? throw new InvalidOperationException("无法解析配置导出文件。");
            if (!string.IsNullOrWhiteSpace(bundle.Format) &&
                !string.Equals(bundle.Format, "ForumReviewMonitor.Config", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("不是本程序导出的配置文件。");
            imported = bundle.Settings ?? throw new InvalidOperationException("配置文件缺少设置内容。");
            includesSecrets = bundle.IncludesSecrets;
        }
        else if (root.TryGetProperty("ForumUrl", out _) || root.TryGetProperty("forumUrl", out _))
        {
            imported = JsonSerializer.Deserialize<Settings>(json, JsonOptions)
                ?? throw new InvalidOperationException("无法解析配置文件。");
            includesSecrets = imported.OtherForums.Prepend(imported).Any(HasAnySecret);
        }
        else
        {
            throw new InvalidOperationException("配置文件格式不识别，请选择由本程序导出的 JSON 配置文件。");
        }

        NormalizeAndValidate(imported);

        int preserved = 0;
        if (!includesSecrets && currentLocal != null)
        {
            var localMap = currentLocal.OtherForums
                .Prepend(currentLocal)
                .GroupBy(s => s.BaseUri)
                .ToDictionary(g => g.Key, g => g.First());

            foreach (var site in imported.OtherForums.Prepend(imported))
            {
                if (!localMap.TryGetValue(site.BaseUri, out var local)) continue;
                if (!HasAnySecret(local)) continue;
                site.AuthMode = local.AuthMode;
                site.Cookie = local.Cookie;
                site.ApiKey = local.ApiKey;
                site.ApiUsername = local.ApiUsername;
                site.WeCom = CloneRobot(local.WeCom);
                site.DingTalk = CloneRobot(local.DingTalk);
                site.Feishu = CloneRobot(local.Feishu);
                preserved++;
            }
            NormalizeAndValidate(imported);
        }

        return new ConfigImportResult(
            imported,
            imported.OtherForums.Count + 1,
            includesSecrets,
            preserved);
    }

    private static Settings CloneAll(Settings root, bool includeSecrets)
    {
        var copy = CloneSingle(root, includeSecrets);
        copy.OtherForums = root.OtherForums.Select(s => CloneSingle(s, includeSecrets)).ToList();
        return copy;
    }

    private static Settings CloneSingle(Settings site, bool includeSecrets)
    {
        var copy = SiteProfileService.CopySite(site);
        if (!includeSecrets)
        {
            copy.Cookie = "";
            copy.ApiKey = "";
            copy.ApiUsername = "";
            copy.WeCom = new RobotSettings();
            copy.DingTalk = new RobotSettings();
            copy.Feishu = new RobotSettings();
        }
        return copy;
    }

    private static RobotSettings CloneRobot(RobotSettings robot) => new()
    {
        Enabled = robot.Enabled,
        Webhook = robot.Webhook,
        Secret = robot.Secret
    };

    private static bool HasAnySecret(Settings site) =>
        !string.IsNullOrWhiteSpace(site.Cookie) ||
        !string.IsNullOrWhiteSpace(site.ApiKey) ||
        !string.IsNullOrWhiteSpace(site.WeCom.Webhook) ||
        !string.IsNullOrWhiteSpace(site.DingTalk.Webhook) ||
        !string.IsNullOrWhiteSpace(site.Feishu.Webhook);

    private static void NormalizeAndValidate(Settings root)
    {
        root.OtherForums ??= new List<Settings>();
        if (root.OtherForums.Any(profile => profile == null || (profile.OtherForums != null && profile.OtherForums.Count != 0)))
            throw new InvalidOperationException("论坛配置应为单层列表。");

        root.ThemeMode = SiteProfileService.NormalizeThemeMode(root.ThemeMode);
        var seen = new HashSet<Uri>();
        foreach (var site in root.OtherForums.Prepend(root))
        {
            site.OtherForums ??= new List<Settings>();
            site.WeCom ??= new RobotSettings();
            site.DingTalk ??= new RobotSettings();
            site.Feishu ??= new RobotSettings();
            site.ThemeMode = root.ThemeMode;
            site.CloseToTray = root.CloseToTray;
            site.Validate(requireAuth: false);
            if (!seen.Add(site.BaseUri))
                throw new InvalidOperationException($"配置文件包含重复论坛地址：{site.BaseUri}");
        }
    }
}
