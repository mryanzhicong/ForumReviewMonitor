using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace ForumReviewMonitor.Core.Models;

public sealed class Settings
{
    public string ForumUrl { get; set; } = "https://forum.openeuler.org/";
    public string AuthMode { get; set; } = "Cookie";
    public string Cookie { get; set; } = "";
    public string ApiKey { get; set; } = "";
    public string ApiUsername { get; set; } = "";
    public int IntervalMinutes { get; set; } = 15;
    public bool CloseToTray { get; set; } = true;
    public string ThemeMode { get; set; } = "System";
    public int RepeatMinutes { get; set; } = 0;
    public int OverdueHours { get; set; }
    public List<Settings> OtherForums { get; set; } = new();
    public RobotSettings WeCom { get; set; } = new();
    public RobotSettings DingTalk { get; set; } = new();
    public RobotSettings Feishu { get; set; } = new();

    [JsonIgnore]
    public Uri BaseUri => new(ForumUrl.TrimEnd('/') + "/");

    public void Validate(bool requireAuth = true)
    {
        ValidateAuthentication(requireAuth);
        if (IntervalMinutes < 1 || IntervalMinutes > 1440)
            throw new InvalidOperationException("检查间隔应为 1–1440 分钟。");
        if (RepeatMinutes < 0 || RepeatMinutes > 10080)
            throw new InvalidOperationException("重复提醒应为 0–10080 分钟，0 表示关闭。");
        if (OverdueHours is < 0 or > 8760)
            throw new InvalidOperationException("超时提醒应为 0–8760 小时，0 表示关闭。");
        ValidateRobot(WeCom, "企业微信", "qyapi.weixin.qq.com", "/cgi-bin/webhook/send");
        ValidateRobot(DingTalk, "钉钉", "oapi.dingtalk.com", "/robot/send");
        ValidateRobot(Feishu, "飞书", "open.feishu.cn", "/open-apis/bot/v2/hook/");
    }

    public void ValidateAuthentication(bool requireAuth = true)
    {
        if (!Uri.TryCreate(ForumUrl, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps ||
            uri.UserInfo != "" || uri.Query != "" || uri.Fragment != "" || !uri.IsWellFormedOriginalString() ||
            uri.AbsolutePath.Contains("%2f", StringComparison.OrdinalIgnoreCase) ||
            uri.AbsolutePath.Contains("%5c", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("论坛地址必须是 HTTPS 根地址或子目录地址，不能包含账号、查询参数或片段。");
        if (AuthMode != "Cookie" && AuthMode != "API Key")
            throw new InvalidOperationException("请选择认证方式。");
        if (requireAuth && string.IsNullOrWhiteSpace(AuthMode == "Cookie" ? Cookie : ApiKey))
            throw new InvalidOperationException("请填写所选认证方式的凭据。");
        foreach (var value in new[] { Cookie, ApiKey, ApiUsername })
        {
            if (value.Contains('\r') || value.Contains('\n'))
                throw new InvalidOperationException("认证信息不能包含换行。");
        }
    }

    public static void ValidatePushChannel(string name, RobotSettings robot)
    {
        switch (name)
        {
            case "企业微信": ValidateRobot(robot, name, "qyapi.weixin.qq.com", "/cgi-bin/webhook/send"); break;
            case "钉钉": ValidateRobot(robot, name, "oapi.dingtalk.com", "/robot/send"); break;
            case "飞书": ValidateRobot(robot, name, "open.feishu.cn", "/open-apis/bot/v2/hook/"); break;
            default: throw new InvalidOperationException("未知推送渠道。");
        }
    }

    private static void ValidateRobot(RobotSettings robot, string name, string host, string path)
    {
        if (!robot.Enabled) return;
        if (!Uri.TryCreate(robot.Webhook, UriKind.Absolute, out var uri) ||
            uri.Scheme != "https" ||
            uri.Host != host ||
            !uri.AbsolutePath.StartsWith(path, StringComparison.Ordinal) ||
            uri.UserInfo != "")
            throw new InvalidOperationException($"请填写有效的{name}群机器人 HTTPS Webhook。");
    }
}

public sealed class RobotSettings
{
    public bool Enabled { get; set; }
    public string Webhook { get; set; } = "";
    public string Secret { get; set; } = "";
}
