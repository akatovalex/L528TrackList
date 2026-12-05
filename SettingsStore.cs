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
            if (!File.Exists(path) || IsReparsePoint(SettingsDirectory) || IsReparsePoint(path))
                return new AppSettings();

            var info = new FileInfo(path);
            if (info.Length <= 0 || info.Length > MaxSettingsBytes)
                return new AppSettings();

            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            var parsed = JsonSerializer.Deserialize<AppSettings>(fs, JsonOptions);
            return Sanitize(parsed ?? new AppSettings());
        }
        catch
        {
            return new AppSettings();
        }
    }

    public static void Save(AppSettings settings)
    {
        string? tempPath = null;
        try
        {
            Directory.CreateDirectory(SettingsDirectory);
            if (IsReparsePoint(SettingsDirectory) || IsReparsePoint(SettingsPath))
                return;

            var clean = Sanitize(settings);
            var json = JsonSerializer.Serialize(clean, JsonOptions);

            tempPath = Path.Combine(SettingsDirectory, $"settings.{Guid.NewGuid():N}.tmp");
            File.WriteAllText(tempPath, json);
            File.Move(tempPath, SettingsPath, overwrite: true);
            tempPath = null;
        }
        catch
        {
            // Ошибка записи настроек не должна блокировать работу приложения
        }
        finally
        {
            if (tempPath is not null)
            {
                try { File.Delete(tempPath); } catch { }
            }
        }
    }

    private static bool IsReparsePoint(string path)
    {
        try
        {
            if (!File.Exists(path) && !Directory.Exists(path))
                return false;
            return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;
        }
        catch
        {
            return true;
        }
    }

    private static AppSettings Sanitize(AppSettings s)
    {
        if (!Enum.IsDefined(typeof(ScanOrderMode), s.OrderMode))
            s.OrderMode = ScanOrderMode.FatDfsFilesFirst;

        if (!Enum.IsDefined(typeof(PathDisplayMode), s.PathMode))
            s.PathMode = PathDisplayMode.FullRelativePath;

        if (s.ActiveTabIndex is < 0 or > 1)
            s.ActiveTabIndex = 0;

        if (s.PrintColumns is < 1 or > 2)
            s.PrintColumns = 1;

        if (s.PrintFontSize is < 7.5 or > 14.0)
            s.PrintFontSize = 9.5;

        if (!s.ExtMp3 && !s.ExtWma && !s.ExtWav && !s.ExtFlac)
            s.ExtMp3 = true;

        if (!FatAudioScanner.IsSafeLocalPath(s.LastSourcePath))
            s.LastSourcePath = string.Empty;

        return s;
    }
}