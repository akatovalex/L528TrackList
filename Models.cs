using System.Windows;

namespace L528TrackList;

public enum ScanOrderMode
{
    FatDfsFilesFirst = 0,
    FatDfsEntryOrder = 1,
    FatBfs = 2,
    FatDfsFoldersFirst = 3
}

public enum PathDisplayMode
{
    FullRelativePath = 0,
    ParentAndFileName = 1,
    FileNameOnly = 2
}

public sealed record ScanOrderOption(ScanOrderMode Mode, string Title, string Hint)
{
    public override string ToString() => Title;
}

public sealed record PathModeOption(PathDisplayMode Mode, string Title)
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
    public TimeSpan? Duration { get; init; }
    public string Artist { get; init; } = string.Empty;
}

public sealed class OutputRow
{
    public bool IsGroupHeader { get; init; }
    public int IndentLevel { get; init; }
    public int GroupId { get; init; }

    public required int NumberStart { get; init; }
    public required int NumberEnd { get; init; }
    public required int Count { get; init; }

    public string PrefixPathLabel { get; init; } = string.Empty;
    public required string NumberLabel { get; init; }
    public string ArtistLabel { get; init; } = string.Empty;
    public required string PathLabel { get; init; }
    public string CountLabel { get; init; } = string.Empty;
    public string DurationLabel { get; init; } = string.Empty;
    public string GroupMetaLabel { get; init; } = string.Empty;

    public required string FirstFullPath { get; init; }
    public required string FolderPath { get; init; }

    public bool IsCollapsedFolder => !IsGroupHeader && !string.IsNullOrEmpty(PrefixPathLabel);
    public string NumberBadgeText => $" {NumberLabel} ";

    public Thickness GroupIndentMargin => new(IndentLevel * 14.0, IndentLevel == 0 ? 4.0 : 2.5, 0, 1.5);
    public Thickness CollapsedFolderIndentMargin => new(IndentLevel * 14.0, IndentLevel == 0 ? 3.5 : 2.0, 0, 1.5);
    public Thickness TrackIndentMargin => new(IndentLevel * 14.0 + 2.0, 1.0, 2.0, 1.0);

    public string DisplayLine
    {
        get
        {
            if (IsGroupHeader)
                return string.IsNullOrEmpty(GroupMetaLabel) ? PathLabel : $"{PathLabel} [{GroupMetaLabel}]";

            string dur = string.IsNullOrEmpty(DurationLabel) ? string.Empty : $"  [{DurationLabel}]";
            if (IsCollapsedFolder)
                return $"[{PrefixPathLabel}] {NumberLabel} - {ArtistLabel}{PathLabel}{CountLabel}{dur}";

            return $"{NumberLabel} - {ArtistLabel}{PathLabel}{CountLabel}{dur}";
        }
    }

    public bool MatchesQuery(string query)
    {
        if (DisplayLine.Contains(query, StringComparison.OrdinalIgnoreCase))
            return true;

        if (!IsGroupHeader && int.TryParse(query, out int number) && number >= NumberStart && number <= NumberEnd)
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
    public required bool DurationLoaded { get; init; }
    public required bool ArtistLoaded { get; init; }
    public required bool TrackLimitReached { get; init; }

    public TimeSpan? TotalDuration
    {
        get
        {
            TimeSpan sum = TimeSpan.Zero;
            bool any = false;
            foreach (var t in Tracks)
            {
                if (t.Duration is TimeSpan d)
                {
                    sum += d;
                    any = true;
                }
            }
            return any ? sum : null;
        }
    }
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
    public PathDisplayMode PathMode { get; set; } = PathDisplayMode.FullRelativePath;
    public bool PadZeros { get; set; } = true;
    public bool IncludeHidden { get; set; }
    public bool CompactPrint { get; set; }
    public bool CompactShowLastFile { get; set; }
    public bool ShowFileExtension { get; set; }
    public bool GroupByFolder { get; set; }
    public bool ShowDuration { get; set; } = true;
    public bool ShowArtist { get; set; }

    public bool ExtMp3 { get; set; } = true;
    public bool ExtWma { get; set; }
    public bool ExtWav { get; set; }
    public bool ExtFlac { get; set; }

    public int PrintColumns { get; set; } = 1;
    public double PrintFontSize { get; set; } = 9.5;
    public bool PrintFolderSeparators { get; set; } = true;
    public bool PrintPageNumbers { get; set; } = true;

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