using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using ForumReviewMonitor.Core.Models;

namespace ForumReviewMonitor.Core.Clients;

public sealed class DiscourseClient : IDisposable
{
    private readonly HttpClient client;

    public DiscourseClient(HttpMessageHandler? handler = null)
    {
        client = new HttpClient(handler ?? new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
        {
            Timeout = TimeSpan.FromSeconds(30)
        };
    }

    public async Task<List<ReviewItem>> FetchAsync(Settings settings, CancellationToken ct)
    {
        settings.ValidateAuthentication();
        var endpoint = new Uri(settings.BaseUri, "review.json");
        Uri? next = new(endpoint, "?status=pending");
        int? expectedTotal = null;
        var visited = new HashSet<string>();
        var all = new Dictionary<long, ReviewItem>();
        while (next != null)
        {
            if (next.Scheme != endpoint.Scheme || next.Authority != endpoint.Authority ||
                next.AbsolutePath != endpoint.AbsolutePath || next.UserInfo != "" || next.Fragment != "")
                throw new InvalidOperationException("审核分页超出当前论坛的审核路径，已拒绝发送认证信息。");
            if (!visited.Add(next.AbsoluteUri) || visited.Count > 1000)
                throw new InvalidOperationException("审核分页异常，本次结果未更新。");
            using var request = CreateRequest(settings, next);
            using var response = await client.SendAsync(request, ct);
            if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                throw new AuthenticationException($"论坛返回 HTTP {(int)response.StatusCode}（未认证或访问被拒绝）。");
            if ((int)response.StatusCode is >= 300 and < 400)
                throw new AuthenticationException($"论坛返回 HTTP {(int)response.StatusCode} 重定向，未获得审核列表。");
            if ((int)response.StatusCode == 429)
                throw new InvalidOperationException("论坛请求限流（429），请稍后检查或增大间隔。");
            if (!response.IsSuccessStatusCode)
                throw new InvalidOperationException($"论坛返回 HTTP {(int)response.StatusCode}。");
            var body = await response.Content.ReadAsStringAsync(ct);
            if (body.TrimStart().StartsWith('<'))
                throw new AuthenticationException("论坛返回了 HTML 页面（可能是登录页或访问验证页），而非审核列表。");
            var page = ReviewParser.Parse(body);
            expectedTotal ??= page.Total;
            if (page.Total is int reportedTotal && reportedTotal != expectedTotal)
                throw new InvalidOperationException("分页期间待审核数量发生变化，请再次检查。");
            foreach (var item in page.Items) all[item.Id] = item;
            if (!string.IsNullOrWhiteSpace(page.Next))
            {
                var candidate = new Uri(endpoint, page.Next);
                var builder = new UriBuilder(candidate);
                if (!builder.Path.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                    builder.Path = builder.Path.TrimEnd('/') + ".json";
                next = builder.Uri;
            }
            else
            {
                next = null;
            }
            if (next != null && page.Items.Count == 0)
                throw new InvalidOperationException("审核分页为空但仍有下一页，本次结果未更新。");
            if (next == null && expectedTotal is int total && all.Count != total)
                throw new InvalidOperationException("审核列表在分页期间发生变化或返回不完整，请再次检查。");
        }
        return all.Values.OrderByDescending(x => x.Id).ToList();
    }

    public async Task<Dictionary<long, DateTimeOffset>> FetchCompletionTimesAsync(Settings settings, IEnumerable<long> ids, CancellationToken ct)
    {
        var result = new Dictionary<long, DateTimeOffset>();
        foreach (var id in ids.Distinct())
        {
            if (await FetchCompletionTimeAsync(settings, id, ct) is DateTimeOffset completedAt)
                result[id] = completedAt;
        }
        return result;
    }

    public async Task<DateTimeOffset?> FetchCompletionTimeAsync(Settings settings, long id, CancellationToken ct)
    {
        settings.ValidateAuthentication();
        using var request = CreateRequest(settings, new Uri(settings.BaseUri, $"review/{id}.json"));
        using var response = await client.SendAsync(request, ct);
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException($"读取审核项 #{id} 的详情失败（HTTP {(int)response.StatusCode}）。", null, response.StatusCode);
        string body = await response.Content.ReadAsStringAsync(ct);
        return ReviewParser.ParseCompletionTime(body, id);
    }

    private static HttpRequestMessage CreateRequest(Settings settings, Uri uri)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, uri);
        request.Headers.Accept.ParseAdd("application/json");
        request.Headers.UserAgent.ParseAdd("DiscourseReviewMonitor/2.0");
        if (settings.AuthMode == "Cookie")
        {
            string cookie = settings.Cookie.Trim();
            if (cookie.StartsWith("Cookie:", StringComparison.OrdinalIgnoreCase)) cookie = cookie[7..].Trim();
            request.Headers.Add("Cookie", cookie);
        }
        else
        {
            request.Headers.Add("Api-Key", settings.ApiKey.Trim());
            if (!string.IsNullOrWhiteSpace(settings.ApiUsername))
                request.Headers.Add("Api-Username", settings.ApiUsername.Trim());
        }
        return request;
    }

    public void Dispose() => client.Dispose();
}
