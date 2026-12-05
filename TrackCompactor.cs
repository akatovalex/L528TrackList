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

    private interface ITreeNode
    {
        int NumberStart { get; }
        int NumberEnd { get; }
        int TotalFiles { get; }
        TimeSpan? TotalDuration { get; }
        string FirstFullPath { get; }
        string FolderPath { get; }
    }

    private sealed class ItemNode : ITreeNode
    {
        public required LogicalItem Item { get; init; }
        public int NumberStart => Item.First.Number;
        public int NumberEnd => Item.Last.Number;
        public int TotalFiles => Item.Count;
        public TimeSpan? TotalDuration => Item.Duration;
        public string FirstFullPath => Item.First.FullPath;
        public string FolderPath => Item.First.FolderPath;
    }

    private sealed class FolderNode : ITreeNode
    {
        public required string SegmentName { get; init; }
        public required string FolderPath { get; init; }
        public List<ITreeNode> Children { get; } = new();

        public int NumberStart => Children[0].NumberStart;
        public int NumberEnd => Children[^1].NumberEnd;
        public int TotalFiles => Children.Sum(c => c.TotalFiles);
        public string FirstFullPath => Children[0].FirstFullPath;

        public TimeSpan? TotalDuration
        {
            get
            {
                TimeSpan sum = TimeSpan.Zero;
                bool any = false;
                foreach (var c in Children)
                {
                    if (c.TotalDuration is TimeSpan d)
                    {
                        sum += d;
                        any = true;
                    }
                }
                return any ? sum : null;
            }
        }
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
                result.Add(CreateFlatTrackRow(item, settings));
            return result;
        }

        // Строим дерево вложенных каталогов в точном порядке FAT (без пересортировки)
        var rootChildren = new List<ITreeNode>();
        foreach (var item in items)
        {
            var segments = SplitSegments(item.First.FolderPath);
            AppendItemToTree(rootChildren, segments, 0, item);
        }

        var seenFolderPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int groupId = 0;

        foreach (var node in rootChildren)
        {
            EmitTreeNode(node, indentLevel: 0, prefixParts: Array.Empty<string>(), settings, seenFolderPaths, ref groupId, result);
        }

        return result;
    }

    private static string[] SplitSegments(string folderPath)
    {
        if (string.IsNullOrWhiteSpace(folderPath))
            return Array.Empty<string>();

        return folderPath.Split(
            new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar },
            StringSplitOptions.RemoveEmptyEntries);
    }

    private static void AppendItemToTree(List<ITreeNode> levelNodes, string[] segments, int depth, LogicalItem item)
    {
        if (depth >= segments.Length)
        {
            levelNodes.Add(new ItemNode { Item = item });
            return;
        }

        string seg = segments[depth];
        string subPath = string.Join(Path.DirectorySeparatorChar, segments.Take(depth + 1));

        // Объединяем только с последним узлом, если это та же папка — порядок номеров остаётся нетронутым
        if (levelNodes.Count > 0 &&
            levelNodes[^1] is FolderNode lastFolder &&
            string.Equals(lastFolder.SegmentName, seg, StringComparison.OrdinalIgnoreCase))
        {
            AppendItemToTree(lastFolder.Children, segments, depth + 1, item);
        }
        else
        {
            var folderNode = new FolderNode
            {
                SegmentName = seg,
                FolderPath = subPath
            };
            levelNodes.Add(folderNode);
            AppendItemToTree(folderNode.Children, segments, depth + 1, item);
        }
    }

    private static void EmitTreeNode(
        ITreeNode node,
        int indentLevel,
        IReadOnlyList<string> prefixParts,
        AppSettings settings,
        HashSet<string> seenFolderPaths,
        ref int groupId,
        List<OutputRow> output)
    {
        if (node is ItemNode itemNode)
        {
            string prefixText = prefixParts.Count > 0 ? string.Join(" - ", prefixParts) : string.Empty;
            output.Add(CreateGroupedLeafRow(itemNode.Item, prefixText, indentLevel, groupId, settings));
            return;
        }

        if (node is FolderNode folderNode)
        {
            // Если в каталоге (и его подкаталогах) осталась только 1 итоговая строка — схлопываем её в одну строку
            if (TryGetSingleLeaf(folderNode, out var singleLeaf, out var chainSegments))
            {
                var allParts = new List<string>(prefixParts.Count + chainSegments.Count);
                allParts.AddRange(prefixParts);
                allParts.AddRange(chainSegments);
                string prefixText = string.Join(" - ", allParts);

                output.Add(CreateGroupedLeafRow(singleLeaf.Item, prefixText, indentLevel, groupId, settings));
                return;
            }

            // Несколько элементов: выводим заголовок каталога и вложенных детей
            int currentGroupId = ++groupId;
            bool isContinuation = !seenFolderPaths.Add(folderNode.FolderPath);

            var titleParts = new List<string>(prefixParts.Count + 1);
            titleParts.AddRange(prefixParts);
            titleParts.Add(folderNode.SegmentName);
            string title = string.Join(" - ", titleParts);
            if (isContinuation)
                title += " (продолжение)";

            string rangeText = folderNode.NumberStart == folderNode.NumberEnd
                ? FormatNum(folderNode.NumberStart, folderNode.Children[0], settings.PadZeros)
                : $"{FormatFirstNum(folderNode)}–{FormatLastNum(folderNode)}";

            var metaParts = new List<string> { rangeText, $"{folderNode.TotalFiles} шт." };
            string durText = settings.ShowDuration && folderNode.TotalDuration is TimeSpan td
                ? AudioMetadataReader.FormatDuration(td)
                : string.Empty;
            if (!string.IsNullOrEmpty(durText))
                metaParts.Add(durText);

            output.Add(new OutputRow
            {
                IsGroupHeader = true,
                IndentLevel = indentLevel,
                GroupId = currentGroupId,
                NumberStart = folderNode.NumberStart,
                NumberEnd = folderNode.NumberEnd,
                Count = folderNode.TotalFiles,
                NumberLabel = rangeText,
                PathLabel = title,
                CountLabel = $"{folderNode.TotalFiles} шт.",
                DurationLabel = durText,
                GroupMetaLabel = string.Join(" • ", metaParts),
                FirstFullPath = folderNode.FirstFullPath,
                FolderPath = folderNode.FolderPath
            });

            foreach (var child in folderNode.Children)
            {
                EmitTreeNode(child, indentLevel + 1, Array.Empty<string>(), settings, seenFolderPaths, ref groupId, output);
            }
        }
    }

    private static bool TryGetSingleLeaf(FolderNode folder, out ItemNode leaf, out List<string> chainSegments)
    {
        chainSegments = new List<string> { folder.SegmentName };
        FolderNode current = folder;

        while (true)
        {
            if (current.Children.Count != 1)
            {
                leaf = null!;
                return false;
            }

            var onlyChild = current.Children[0];
            if (onlyChild is ItemNode itemNode)
            {
                leaf = itemNode;
                return true;
            }

            if (onlyChild is FolderNode subFolder)
            {
                chainSegments.Add(subFolder.SegmentName);
                current = subFolder;
                continue;
            }

            leaf = null!;
            return false;
        }
    }

    private static string FormatFirstNum(ITreeNode node) => node switch
    {
        ItemNode i => i.Item.First.NumberFormatted,
        FolderNode f => FormatFirstNum(f.Children[0]),
        _ => node.NumberStart.ToString()
    };

    private static string FormatLastNum(ITreeNode node) => node switch
    {
        ItemNode i => i.Item.Last.NumberFormatted,
        FolderNode f => FormatLastNum(f.Children[^1]),
        _ => node.NumberEnd.ToString()
    };

    private static string FormatNum(int num, ITreeNode firstChild, bool padZeros) =>
        padZeros ? FormatFirstNum(firstChild) : num.ToString();

    public static List<OutputRow> FilterRows(IReadOnlyList<OutputRow> rows, string query)
    {
        if (string.IsNullOrWhiteSpace(query))
            return rows as List<OutputRow> ?? rows.ToList();

        var include = new bool[rows.Count];
        var headerStack = new Stack<int>();

        for (int i = 0; i < rows.Count; i++)
        {
            var row = rows[i];
            while (headerStack.Count > 0 && rows[headerStack.Peek()].IndentLevel >= row.IndentLevel)
                headerStack.Pop();

            if (row.MatchesQuery(query))
            {
                include[i] = true;
                foreach (int hIdx in headerStack)
                    include[hIdx] = true;

                // Если совпал сам заголовок каталога — показываем всё его содержимое
                if (row.IsGroupHeader)
                {
                    int j = i + 1;
                    while (j < rows.Count && rows[j].IndentLevel > row.IndentLevel)
                    {
                        include[j] = true;
                        j++;
                    }
                }
            }

            if (row.IsGroupHeader)
                headerStack.Push(i);
        }

        var filtered = new List<OutputRow>();
        for (int i = 0; i < rows.Count; i++)
        {
            if (include[i])
                filtered.Add(rows[i]);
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

    private static OutputRow CreateFlatTrackRow(LogicalItem item, AppSettings settings)
    {
        bool isRange = item.Count > 1;
        string numberLabel = isRange
            ? $"({item.First.NumberFormatted} - {item.Last.NumberFormatted})"
            : item.First.NumberFormatted;

        string filePart = FormatFilePart(item, settings);
        string pathLabel = FormatFlatPath(item.First.FolderPath, filePart, settings.PathMode);

        string artistLabel = settings.ShowArtist && !string.IsNullOrEmpty(item.Artist)
            ? $"{item.Artist} — "
            : string.Empty;

        string durationLabel = settings.ShowDuration
            ? AudioMetadataReader.FormatDuration(item.Duration)
            : string.Empty;

        return new OutputRow
        {
            IsGroupHeader = false,
            IndentLevel = 0,
            GroupId = 0,
            NumberStart = item.First.Number,
            NumberEnd = item.Last.Number,
            Count = item.Count,
            PrefixPathLabel = string.Empty,
            NumberLabel = numberLabel,
            ArtistLabel = artistLabel,
            PathLabel = pathLabel,
            CountLabel = isRange ? $" ({item.Count} шт.)" : string.Empty,
            DurationLabel = durationLabel,
            FirstFullPath = item.First.FullPath,
            FolderPath = item.First.FolderPath
        };
    }

    private static OutputRow CreateGroupedLeafRow(
        LogicalItem item,
        string prefixPathLabel,
        int indentLevel,
        int groupId,
        AppSettings settings)
    {
        bool isRange = item.Count > 1;
        string numberLabel = isRange
            ? $"({item.First.NumberFormatted} - {item.Last.NumberFormatted})"
            : item.First.NumberFormatted;

        string filePart = FormatFilePart(item, settings);

        string artistLabel = settings.ShowArtist && !string.IsNullOrEmpty(item.Artist)
            ? $"{item.Artist} — "
            : string.Empty;

        string durationLabel = settings.ShowDuration
            ? AudioMetadataReader.FormatDuration(item.Duration)
            : string.Empty;

        return new OutputRow
        {
            IsGroupHeader = false,
            IndentLevel = indentLevel,
            GroupId = groupId,
            NumberStart = item.First.Number,
            NumberEnd = item.Last.Number,
            Count = item.Count,
            PrefixPathLabel = prefixPathLabel,
            NumberLabel = numberLabel,
            ArtistLabel = artistLabel,
            PathLabel = filePart,
            CountLabel = isRange ? $" ({item.Count} шт.)" : string.Empty,
            DurationLabel = durationLabel,
            FirstFullPath = item.First.FullPath,
            FolderPath = item.First.FolderPath
        };
    }

    private static string FormatFilePart(LogicalItem item, AppSettings settings)
    {
        string firstFileName = Path.GetFileName(item.First.RelativePath);
        string firstDisplay = settings.ShowFileExtension
            ? firstFileName
            : Path.GetFileNameWithoutExtension(firstFileName);

        if (item.Count <= 1)
            return firstDisplay;

        string lastFileName = Path.GetFileName(item.Last.RelativePath);
        if (settings.CompactShowLastFile)
        {
            string lastDisplay = settings.ShowFileExtension
                ? lastFileName
                : Path.GetFileNameWithoutExtension(lastFileName);
            return $"{firstDisplay} .. {lastDisplay}";
        }

        string lastBase = Path.GetFileNameWithoutExtension(lastFileName);
        var matches = DigitsRegex().Matches(lastBase);
        if (matches.Count > 0)
        {
            string lastNumToken = matches[^1].Value;
            return $"{firstDisplay} .. {lastNumToken}";
        }

        return firstDisplay;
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