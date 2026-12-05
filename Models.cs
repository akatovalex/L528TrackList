namespace L528TrackList;

public enum ScanOrderMode
{
    FatDfsFilesFirst = 0,
    FatDfsEntryOrder = 1,
    FatBfs = 2,
    FatDfsFoldersFirst = 3
}

public sealed record ScanOrderOption(ScanOrderMode Mode, string Title, string Hint)
{
    public override string ToString() => Title;
}

public sealed class TrackEntry
{
    public required int Number { get; init; }
    public required string NumberFormatted { get; init; }
    public required string RelativePath { get; init; }
    public required string FullPath { get; init; }
    public required string FolderPath { get; init; }

    public string DisplayLine => $"{NumberFormatted} - {RelativePath}";
}

public sealed class OutputRow
{
    public required int NumberStart { get; init; }
    public required int NumberEnd { get; init; }
    public required int Count { get; init; }
    public required string NumberLabel { get; init; }
    public required string PathLabel { get; init; }
    public required string CountLabel { get; init; }
    public required string FirstFullPath { get; init; }
    public required string FolderPath { get; init; }

    public bool IsRange => Count > 1;
    public string DisplayLine => $"{NumberLabel} - {PathLabel}{CountLabel}";

    public bool MatchesQuery(string query)
    {
        if (DisplayLine.Contains(query, StringComparison.OrdinalIgnoreCase))
            return true;

        if (int.TryParse(query, out int number) && number >= NumberStart && number <= NumberEnd)
            return true;

        return false;
    }
}

public sealed class DriveOption
{
    public required string RootPath { get; init; }
    public required string DisplayName { get; init; }
    public required string FileSystem { get; init; }
    public required bool IsRemovable { get; init; }

    public override string ToString() => DisplayName;
}

public sealed class ScanResult
{
    public required string SourcePath { get; init; }
    public required string VolumeLabel { get; init; }
    public required string FileSystem { get; init; }
    public required ScanOrderMode Mode { get; init; }
    public required List<TrackEntry> Tracks { get; init; }
    public required int SkippedFolders { get; init; }
}

public sealed class AppSettings
{
    public int? WindowLeftPx { get; set; }
    public int? WindowTopPx { get; set; }
    public int? WindowWidthPx { get; set; }
    public int? WindowHeightPx { get; set; }
    public bool HasManualHeight { get; set; }
    public int ActiveTabIndex { get; set; }

    public string LastSourcePath { get; set; } = string.Empty;
    public ScanOrderMode OrderMode { get; set; } = ScanOrderMode.FatDfsFilesFirst;
    public bool PadZeros { get; set; } = true;
    public bool IncludeHidden { get; set; }
    public bool CompactPrint { get; set; }

    public bool ExtMp3 { get; set; } = true;
    public bool ExtWma { get; set; }
    public bool ExtWav { get; set; }
    public bool ExtFlac { get; set; }

    public int PrintColumns { get; set; } = 1;
    public double PrintFontSize { get; set; } = 9.5;
    public bool PrintFolderSeparators { get; set; } = true;

    public HashSet<string> GetActiveExtensions()
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (ExtMp3) set.Add(".mp3");
        if (ExtWma) set.Add(".wma");
        if (ExtWav) set.Add(".wav");
        if (ExtFlac) set.Add(".flac");
        if (set.Count == 0) set.Add(".mp3");
        return set;
    }
}