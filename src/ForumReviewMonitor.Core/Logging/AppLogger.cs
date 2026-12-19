using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace ForumReviewMonitor.Core.Logging;

public sealed class AppLogger
{
    public string LogsDirectory { get; }
    public event Action<string>? Added;
    private readonly Queue<string> lines = new();

    public AppLogger(string? logsDirectory = null)
    {
        LogsDirectory = logsDirectory ?? Path.Combine(AppContext.BaseDirectory, "data", "logs");
    }

    public IEnumerable<string> Lines => lines.ToArray();

    public void Write(string level, string message)
    {
        string line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} [{level}] {message}";
        try
        {
            Directory.CreateDirectory(LogsDirectory);
            string path = Path.Combine(LogsDirectory, DateTime.Now.ToString("yyyy-MM-dd") + ".log");
            if (File.Exists(path) && new FileInfo(path).Length > 5 * 1024 * 1024)
                File.Move(path, Path.Combine(LogsDirectory, DateTime.Now.ToString("yyyy-MM-dd-HHmmss-ffff") + ".log"));
            File.AppendAllText(path, line + Environment.NewLine, Encoding.UTF8);
            foreach (string old in Directory.GetFiles(LogsDirectory, "*.log").Where(x => File.GetLastWriteTime(x) < DateTime.Now.AddDays(-30)))
                File.Delete(old);
        }
        catch
        {
            line += " [日志文件写入失败，请检查目录权限和磁盘空间]";
        }
        lines.Enqueue(line);
        while (lines.Count > 2000) lines.Dequeue();
        Added?.Invoke(line);
    }
}
