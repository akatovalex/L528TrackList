using System.IO;
using System.Text.RegularExpressions;

namespace L528TrackList;

public static partial class TrackCompactor
{
    [GeneratedRegex(@"\d+")]
    private static partial Regex DigitsRegex();

    [GeneratedRegex(@"[\s_\-\.\(\)\[\],;]+")]
    private static partial Regex SeparatorsRegex();

    [GeneratedRegex(@"#(?:\s*#)+")]
    private static partial Regex MultiPlaceholderRegex();

    private sealed class LogicalItem
    {
        public required TrackEntry First { get; init; }
        public required TrackEntry Last { get; init; }
        public required int Count { get; init; }
        public TimeSpan? Duration { get; init; }
        public string Artist { get; init; } = string.Empty;
    }

    public static List<OutputRow> BuildRows(IReadOnlyList<TrackEntry> tracks, AppSettings settings)
    {
        var result = new List<OutputRow>();
        if (tracks.Count == 0)
            return result;

        var items = BuildLogicalItems(tracks, settings.CompactPrint);

        if (!settings.GroupByFolder)
        {
            foreach (var item in items)
                result.Add(CreateTrackRow(item, settings, isInGroup: false, groupId: 0));
            return result;
        }

        // Группируем только подряд идущие записи одной папки, чтобы нумерация L-528 никогда не сбивалась
        var seenFolders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int groupId = 0;
        int i = 0;

        while (i < items.Count)
        {
            string folder = items[i].First.FolderPath;
            int j = i + 1;
            while (j < items.Count && string.Equals(items[j].First.FolderPath, folder, StringComparison.OrdinalIgnoreCase))
                j++;

            groupId++;
            bool isContinuation = !seenFolders.Add(folder);

            int totalFiles = 0;
            TimeSpan sumDuration = TimeSpan.Zero;
            bool hasDuration = false;
            for (int k = i; k < j; k++)
            {
                totalFiles += items[k].Count;
                if (items[k].Duration is TimeSpan d)
                {
                    sumDuration += d;
                    hasDuration = true;
                }
            }

            var firstTrack = items[i].First;
            var lastTrack = items[j - 1].Last;
            string rangeText = firstTrack.Number == lastTrack.Number
                ? firstTrack.NumberFormatted
                : $"{firstTrack.NumberFormatted}–{lastTrack.NumberFormatted}";

            string folderTitle = FormatFolderHeaderTitle(folder, settings.PathMode);
            if (isContinuation)
                folderTitle += " (продолжение)";

            var metaParts = new List<string> { rangeText, $"{totalFiles} шт." };
            string durText = settings.ShowDuration && hasDuration ? AudioMetadataReader.FormatDuration(sumDuration) : string.Empty;
            if (!string.IsNullOrEmpty(durText))
                metaParts.Add(durText);

            result.Add(new OutputRow
            {
                IsGroupHeader = true,
                IsInGroup = false,
                GroupId = groupId,
                NumberStart = firstTrack.Number,
                NumberEnd = lastTrack.Number,
                Count = totalFiles,
                NumberLabel = rangeText,
                PathLabel = folderTitle,
                CountLabel = $"{totalFiles} шт.",
                DurationLabel = durText,
                GroupMetaLabel = string.Join(" • ", metaParts),
                FirstFullPath = firstTrack.FullPath,
                FolderPath = folder
            });

            for (int k = i; k < j; k++)
                result.Add(CreateTrackRow(items[k], settings, isInGroup: true, groupId: groupId));

            i = j;
        }

        return result;
    }

    public static List<OutputRow> FilterRows(IReadOnlyList<OutputRow> rows, string query)
    {
        if (string.IsNullOrWhiteSpace(query))
            return rows as List<OutputRow> ?? rows.ToList();

        var filtered = new List<OutputRow>();
        int i = 0;

        while (i < rows.Count)
        {
            if (rows[i].IsGroupHeader)
            {
                var header = rows[i];
                int groupId = header.GroupId;
                int j = i + 1;
                while (j < rows.Count && !rows[j].IsGroupHeader && rows[j].GroupId == groupId)
                    j++;

                if (header.MatchesQuery(query))
                {
                    for (int k = i; k < j; k++)
                        filtered.Add(rows[k]);
                }
                else
                {
                    bool headerAdded = false;
                    for (int k = i + 1; k < j; k++)
                    {
                        if (rows[k].MatchesQuery(query))
                        {
                            if (!headerAdded)
                            {
                                filtered.Add(header);
                                headerAdded = true;
                            }
                            filtered.Add(rows[k]);
                        }
                    }
                }

                i = j;
            }
            else
            {
                if (rows[i].MatchesQuery(query))
                    filtered.Add(rows[i]);
                i++;
            }
        }

        return filtered;
    }

    private static List<LogicalItem> BuildLogicalItems(IReadOnlyList<TrackEntry> tracks, bool compactSeries)
    {
        var items = new List<LogicalItem>(tracks.Count);

        if (!compactSeries)
        {
            foreach (var t in tracks)
            {
                items.Add(new LogicalItem
                {
                    First = t,
                    Last = t,
                    Count = 1,
                    Duration = t.Duration,
                    Artist = t.Artist
                });
            }
            return items;
        }

        int i = 0;
        while (i < tracks.Count)
        {
            var first = tracks[i];
            var firstKey = BuildSeriesKey(first);

            int j = i + 1;
            if (firstKey is not null)
            {
                while (j < tracks.Count && tracks[j].Number == tracks[j - 1].Number + 1)
                {
                    var nextKey = BuildSeriesKey(tracks[j]);
                    if (nextKey is null || !firstKey.Value.Equals(nextKey.Value))
                        break;
                    j++;
                }
            }

            int lastIndex = j - 1;
            TimeSpan sum = TimeSpan.Zero;
            bool hasDuration = false;
            string commonArtist = string.Empty;

            for (int k = i; k <= lastIndex; k++)
            {
                if (tracks[k].Duration is TimeSpan d)
                {
                    sum += d;
                    hasDuration = true;
                }

                if (string.IsNullOrEmpty(commonArtist) && !string.IsNullOrEmpty(tracks[k].Artist))
                    commonArtist = tracks[k].Artist;
            }

            items.Add(new LogicalItem
            {
                First = first,
                Last = tracks[lastIndex],
                Count = lastIndex - i + 1,
                Duration = hasDuration ? sum : null,
                Artist = commonArtist
            });

            i = j;
        }

        return items;
    }

    private static OutputRow CreateTrackRow(LogicalItem item, AppSettings settings, bool isInGroup, int groupId)
    {
        bool isRange = item.Count > 1;
        string numberLabel = isRange
            ? $"({item.First.NumberFormatted} - {item.Last.NumberFormatted})"
            : item.First.NumberFormatted;

        string firstName = Path.GetFileName(item.First.RelativePath);
        string lastName = Path.GetFileName(item.Last.RelativePath);
        string filePart = isRange ? $"{firstName} .. {lastName}" : firstName;

        string pathLabel;
        if (isInGroup)
        {
            // Внутри сгруппированного каталога путь папки уже выведен в заголовке — не дублируем его
            pathLabel = filePart;
        }
        else
        {
            pathLabel = FormatFlatPath(item.First.FolderPath, filePart, settings.PathMode);
        }

        string artistLabel = settings.ShowArtist && !string.IsNullOrEmpty(item.Artist)
            ? $"{item.Artist} — "
            : string.Empty;

        string durationLabel = settings.ShowDuration
            ? AudioMetadataReader.FormatDuration(item.Duration)
            : string.Empty;

        return new OutputRow
        {
            IsGroupHeader = false,
            IsInGroup = isInGroup,
            GroupId = groupId,
            NumberStart = item.First.Number,
            NumberEnd = item.Last.Number,
            Count = item.Count,
            NumberLabel = numberLabel,
            ArtistLabel = artistLabel,
            PathLabel = pathLabel,
            CountLabel = isRange ? $" ({item.Count} шт.)" : string.Empty,
            DurationLabel = durationLabel,
            FirstFullPath = item.First.FullPath,
            FolderPath = item.First.FolderPath
        };
    }

    private static string FormatFlatPath(string folderPath, string filePart, PathDisplayMode mode)
    {
        if (string.IsNullOrEmpty(folderPath) || mode == PathDisplayMode.FileNameOnly)
            return filePart;

        if (mode == PathDisplayMode.ParentAndFileName)
        {
            string parentName = Path.GetFileName(folderPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            return string.IsNullOrEmpty(parentName)
                ? filePart
                : $"{parentName}{Path.DirectorySeparatorChar}{filePart}";
        }

        return $"{folderPath}{Path.DirectorySeparatorChar}{filePart}";
    }

    private static string FormatFolderHeaderTitle(string folderPath, PathDisplayMode mode)
    {
        if (string.IsNullOrEmpty(folderPath))
            return "Корень флешки";

        if (mode == PathDisplayMode.ParentAndFileName)
        {
            string parentName = Path.GetFileName(folderPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            return string.IsNullOrEmpty(parentName) ? folderPath : parentName;
        }

        return folderPath;
    }

    private readonly record struct SeriesKey(string FolderPath, string Extension, string Skeleton);

    private static SeriesKey? BuildSeriesKey(TrackEntry track)
    {
        var fileName = Path.GetFileName(track.RelativePath);
        var ext = Path.GetExtension(fileName);
        var nameWithoutExt = Path.GetFileNameWithoutExtension(fileName);

        if (string.IsNullOrEmpty(nameWithoutExt))
            return null;

        bool hasDigit = false;
        bool hasLetter = false;
        foreach (char c in nameWithoutExt)
        {
            if (char.IsDigit(c)) hasDigit = true;
            else if (char.IsLetter(c)) hasLetter = true;
        }

        if (!hasDigit)
            return null;

        string skeleton;
        if (!hasLetter)
        {
            skeleton = "#";
        }
        else
        {
            var lower = nameWithoutExt.ToLowerInvariant();
            var noDigits = DigitsRegex().Replace(lower, "#");
            var cleanSep = SeparatorsRegex().Replace(noDigits, " ").Trim();
            skeleton = MultiPlaceholderRegex().Replace(cleanSep, "#");
        }

        return new SeriesKey(
            track.FolderPath.ToLowerInvariant(),
            ext.ToLowerInvariant(),
            skeleton);
    }
}