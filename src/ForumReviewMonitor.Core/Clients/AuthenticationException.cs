using System;

namespace ForumReviewMonitor.Core.Clients;

public sealed class AuthenticationException : Exception
{
    public AuthenticationException(string? reason = null)
        : base((reason == null ? "" : reason + " ") + "请确认凭据完整、尚未过期，且账号具有审核权限。")
    {
    }
}
