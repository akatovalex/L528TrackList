using System.IO;
using System.Text.Json;

namespace L528TrackList;

public static class SettingsStore
{
    private const long MaxSettingsBytes = 256 * 1024;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        MaxDepth = 16,
        PropertyNameCaseInsensitive = true
    };

    private static string SettingsDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "L528TrackList");

    private static string SettingsPath => Path.Combine(SettingsDirectory, "settings.json");

    public static AppSettings Load()
    {
        try
        {
            var path = SettingsPath;
            if (!File.Exists(path))
                return new AppSettings();

            var info = new FileInfo(path);
            if (info.Length <= 0 || info.Length > MaxSettingsBytes)
                return new AppSettings();

            var json = File.ReadAllText(path);
            var parsed = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions);
            return Sanitize(parsed ?? new AppSettings());
        }
        catch
        {
            return new AppSettings();
        }
    }

    public static void Save(AppSettings settings)
    {
        try
        {
            Directory.CreateDirectory(SettingsDirectory);
            var clean = Sanitize(settings);
            var json = JsonSerializer.Serialize(clean, JsonOptions);

            var tempPath = Path.Combine(SettingsDirectory, $"settings.{Guid.NewGuid():N}.tmp");
            File.WriteAllText(tempPath, json);
            File.Move(tempPath, SettingsPath, overwrite: true);
        }
        catch
        {
            // Ошибка записи настроек не должна блокировать закрытие приложения
        }
    }

    private static AppSettings Sanitize(AppSettings s)
    {
        if (!Enum.IsDefined(typeof(ScanOrderMode), s.OrderMode))
            s.OrderMode = ScanOrderMode.FatDfsFilesFirst;

        if (s.ActiveTabIndex is < 0 or > 1)
            s.ActiveTabIndex = 0;

        if (s.PrintColumns is < 1 or > 2)
            s.PrintColumns = 1;

        if (s.PrintFontSize is < 7.5 or > 14.0)
            s.PrintFontSize = 9.5;

        if (!s.ExtMp3 && !s.ExtWma && !s.ExtWav && !s.ExtFlac)
            s.ExtMp3 = true;

        if (s.LastSourcePath.StartsWith(@"\\", StringComparison.Ordinal))
            s.LastSourcePath = string.Empty;

        return s;
    }
}