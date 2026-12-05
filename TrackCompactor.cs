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

    public static List<OutputRow> BuildRows(IReadOnlyList<TrackEntry> tracks, bool compactSeries)
    {
        var result = new List<OutputRow>(tracks.Count);
        if (tracks.Count == 0)
            return result;

        if (!compactSeries)
        {
            foreach (var track in tracks)
                result.Add(CreateSingleRow(track));
            return result;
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
            if (lastIndex > i)
                result.Add(CreateRangeRow(first, tracks[lastIndex], lastIndex - i + 1));
            else
                result.Add(CreateSingleRow(first));

            i = j;
        }

        return result;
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

        // Объединяем только файлы, в имени которых есть номер
        if (!hasDigit)
            return null;

        string skeleton;
        if (!hasLetter)
        {
            // Имена только из цифр и разделителей (например, 001.mp3, 01-02.mp3)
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

    private static OutputRow CreateSingleRow(TrackEntry track) => new()
    {
        NumberStart = track.Number,
        NumberEnd = track.Number,
        Count = 1,
        NumberLabel = track.NumberFormatted,
        PathLabel = track.RelativePath,
        CountLabel = string.Empty,
        FirstFullPath = track.FullPath,
        FolderPath = track.FolderPath
    };

    private static OutputRow CreateRangeRow(TrackEntry first, TrackEntry last, int count)
    {
        var firstName = Path.GetFileName(first.RelativePath);
        var lastName = Path.GetFileName(last.RelativePath);
        var folderPrefix = string.IsNullOrEmpty(first.FolderPath)
            ? string.Empty
            : first.FolderPath + Path.DirectorySeparatorChar;

        return new OutputRow
        {
            NumberStart = first.Number,
            NumberEnd = last.Number,
            Count = count,
            NumberLabel = $"({first.NumberFormatted} - {last.NumberFormatted})",
            PathLabel = $"{folderPrefix}{firstName} .. {lastName}",
            CountLabel = $" ({count} шт.)",
            FirstFullPath = first.FullPath,
            FolderPath = first.FolderPath
        };
    }
}