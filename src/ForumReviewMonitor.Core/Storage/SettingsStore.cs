using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using ForumReviewMonitor.Core.Models;

namespace ForumReviewMonitor.Core.Storage;

public sealed class SettingsStore
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public string DataDirectory { get; }
    public string SettingsFilePath => Path.Combine(DataDirectory, "settings.dat");
    public string? LoadWarning { get; private set; }

    private bool preserveOriginal;
    public string? RecoveryPath { get; private set; }

    public SettingsStore(string dataDirectory)
    {
        DataDirectory = dataDirectory;
    }

    public Settings Load()
    {
        LoadWarning = null;
        preserveOriginal = false;
        Directory.CreateDirectory(DataDirectory);
        try
        {
            var settings = JsonSerializer.Deserialize<Settings>(DpapiProtector.Transform(File.ReadAllBytes(SettingsFilePath), false), JsonOptions)
                ?? throw new InvalidDataException();
            ValidateProfileList(settings);
            return settings;
        }
        catch (FileNotFoundException) { return new Settings(); }
        catch
        {
            preserveOriginal = true;
            LoadWarning = "配置无法读取，已加载默认值。再次保存前会将原文件保留到 data/backups。跨电脑或 Windows 账号迁移后需重新填写凭据。";
            return new Settings();
        }
    }

    public void Save(Settings settings)
    {
        ValidateProfileList(settings);
        var encrypted = DpapiProtector.Transform(JsonSerializer.SerializeToUtf8Bytes(settings, JsonOptions), true);
        if (preserveOriginal)
        {
            try
            {
                var directory = Path.Combine(DataDirectory, "backups");
                Directory.CreateDirectory(directory);
                if (((File.GetAttributes(directory) | File.GetAttributes(SettingsFilePath)) & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("配置文件或备份目录使用了重解析点。");
                string path = Path.Combine(directory, $"settings-{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}.dat");
                File.Copy(SettingsFilePath, path, overwrite: false);
                RecoveryPath = path;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                throw new InvalidOperationException("无法备份原配置，已停止保存。请检查 data/backups 目录权限和磁盘空间。", ex);
            }
        }
        AtomicWrite(SettingsFilePath, encrypted);
        preserveOriginal = false;
        LoadWarning = null;
    }

    private static void ValidateProfileList(Settings settings)
    {
        if (settings.OtherForums == null || settings.OtherForums.Any(profile => profile?.OtherForums?.Count != 0))
            throw new InvalidDataException("论坛配置应为单层列表。");
        var addresses = new HashSet<Uri>();
        foreach (var site in settings.OtherForums.Prepend(settings))
        {
            site.ValidateAuthentication(requireAuth: false);
            if (!addresses.Add(site.BaseUri)) throw new InvalidDataException("论坛地址重复。");
            if (site.WeCom == null || site.DingTalk == null || site.Feishu == null)
                throw new InvalidDataException("论坛推送配置不完整。");
        }
    }

    public static void AtomicWrite(string path, byte[] content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temporary = path + ".tmp";
        File.WriteAllBytes(temporary, content);
        File.Move(temporary, path, true);
    }
}
