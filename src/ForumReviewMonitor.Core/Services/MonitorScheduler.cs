using System;
using System.Collections.Generic;
using System.Linq;
using ForumReviewMonitor.Core.Models;

namespace ForumReviewMonitor.Core.Services;

// All schedule mutations are serialized by the caller (e.g., UI dispatcher).
public sealed class MonitorScheduler
{
    private readonly Dictionary<Uri, SiteSession> sessions = new();

    public SiteSession For(Settings site)
    {
        if (!sessions.TryGetValue(site.BaseUri, out var value))
            sessions[site.BaseUri] = value = new SiteSession();
        return value;
    }

    public void Forget(Uri uri) => sessions.Remove(uri);

    public DateTimeOffset? Next(IEnumerable<Settings> sites) =>
        sites.Select(For).Where(session => !session.Checking).Select(session => (DateTimeOffset?)session.Due).Min();

    public Settings[] Begin(IEnumerable<Settings> sites, DateTimeOffset now, bool manual)
    {
        var due = sites.Where(s => !For(s).Checking && (manual || For(s).Due <= now)).ToArray();
        foreach (var site in due) For(site).Checking = true;
        return due;
    }

    public void Finish(Settings site, DateTimeOffset now)
    {
        var state = For(site);
        state.Checking = false;
        state.Due = now.AddMinutes(site.IntervalMinutes);
    }
}
