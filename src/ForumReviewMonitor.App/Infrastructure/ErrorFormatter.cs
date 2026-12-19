using System;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using ForumReviewMonitor.Core.Clients;

namespace ForumReviewMonitor.App.Infrastructure;

internal static class ErrorFormatter
{
    public static string SafeError(Exception ex) => ex switch
    {
        AuthenticationException => ex.Message,
        InvalidOperationException => ex.Message,
        HttpRequestException => "网络连接失败，请检查网络或系统代理。",
        OperationCanceledException => "请求超时或操作已取消。",
        JsonException => "接口返回格式异常，无法读取有效 JSON。",
        IOException or UnauthorizedAccessException => "数据文件读写失败，请检查程序目录权限或磁盘空间。",
        CryptographicException => "Windows 凭据加密／解密失败。",
        _ => "操作失败（" + ex.GetType().Name + "），请检查配置后重试。"
    };
}
