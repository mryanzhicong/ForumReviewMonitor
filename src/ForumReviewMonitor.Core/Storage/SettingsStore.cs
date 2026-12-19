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

    public SettingsStore(string dataDirectory)
    {
        DataDirectory = dataDirectory;
    }

    public Settings Load()
    {
        LoadWarning = null;
        Directory.CreateDirectory(DataDirectory);
        if (!File.Exists(SettingsFilePath)) return new Settings();
        try
        {
            var settings = JsonSerializer.Deserialize<Settings>(DpapiProtector.Transform(File.ReadAllBytes(SettingsFilePath), false), JsonOptions)
                ?? throw new InvalidDataException();
            ValidateProfileList(settings);
            return settings;
        }
        catch
        {
            LoadWarning = "配置无法解密或已损坏，已加载默认值。原配置尚未覆盖；跨电脑或 Windows 账号迁移后需重新填写凭据。";
            return new Settings();
        }
    }

    public void Save(Settings settings)
    {
        ValidateProfileList(settings);
        AtomicWrite(SettingsFilePath, DpapiProtector.Transform(JsonSerializer.SerializeToUtf8Bytes(settings, JsonOptions), true));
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
