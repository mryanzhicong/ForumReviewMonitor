using System;
using System.IO;

namespace ForumReviewMonitor.Core.Storage;

public sealed class MonitorDataStore
{
    public string DataDirectory { get; }
    public string LogsDirectory => Path.Combine(DataDirectory, "logs");
    public SettingsStore Settings { get; }
    public SqliteDatabase Database { get; }
    public DeliveryStateRepository DeliveryStates { get; }
    public ReviewStatsRepository ReviewStats { get; }

    public MonitorDataStore(string? dataDirectory = null)
    {
        DataDirectory = dataDirectory ?? Path.Combine(AppContext.BaseDirectory, "data");
        Settings = new SettingsStore(DataDirectory);
        Database = new SqliteDatabase(DataDirectory);
        DeliveryStates = new DeliveryStateRepository(Database);
        ReviewStats = new ReviewStatsRepository(Database);
    }
}
