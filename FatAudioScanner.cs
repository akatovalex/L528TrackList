using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32.SafeHandles;

namespace L528TrackList;

public static partial class FatAudioScanner
{
    private const int ErrorFileNotFound = 2;
    private const int ErrorNoMoreFiles = 18;
    private const int MaxDirectoryDepth = 64;
    private const int MaxTrackCount = 200_000;

    private const uint FileAttributeHidden = 0x00000002;
    private const uint FileAttributeSystem = 0x00000004;
    private const uint FileAttributeDirectory = 0x00000010;
    private const uint FileAttributeReparsePoint = 0x00000400;

    private const uint FindFirstExLargeFetch = 0x00000002;

    private static readonly HashSet<string> SystemSkipDirectories = new(StringComparer.OrdinalIgnoreCase)
    {
        "System Volume Information",
        "$RECYCLE.BIN",
        "RECYCLER",
        ".Spotlight-V100",
        ".Trashes",
        ".fseventsd"
    };

    [GeneratedRegex(@"^[A-Za-z]:\\")]
    private static partial Regex LocalDrivePathRegex();

    private enum FINDEX_INFO_LEVELS
    {
        FindExInfoStandard = 0,
        FindExInfoBasic = 1
    }

    private enum FINDEX_SEARCH_OPS
    {
        FindExSearchNameMatch = 0
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FILETIME
    {
        public uint dwLowDateTime;
        public uint dwHighDateTime;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WIN32_FIND_DATAW
    {
        public uint dwFileAttributes;
        public FILETIME ftCreationTime;
        public FILETIME ftLastAccessTime;
        public FILETIME ftLastWriteTime;
        public uint nFileSizeHigh;
        public uint nFileSizeLow;
        public uint dwReserved0;
        public uint dwReserved1;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string cFileName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 14)]
        public string cAlternateFileName;
    }

    private sealed class SafeFindHandle : SafeHandleZeroOrMinusOneIsInvalid
    {
        private SafeFindHandle() : base(ownsHandle: true) { }

        protected override bool ReleaseHandle() => FindClose(handle);
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFindHandle FindFirstFileExW(
        string lpFileName,
        FINDEX_INFO_LEVELS fInfoLevelId,
        out WIN32_FIND_DATAW lpFindFileData,
        FINDEX_SEARCH_OPS fSearchOp,
        IntPtr lpSearchFilter,
        uint dwAdditionalFlags);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool FindNextFileW(SafeFindHandle hFindFile, out WIN32_FIND_DATAW lpFindFileData);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool FindClose(IntPtr hFindFile);

    public static bool IsSafeLocalPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return false;

        if (path.StartsWith(@"\\", StringComparison.Ordinal))
            return false;

        foreach (char c in path)
        {
            if (c < 0x20)
                return false;
        }

        if (!LocalDrivePathRegex().IsMatch(path))
            return false;

        try
        {
            var full = Path.GetFullPath(path);
            return !full.StartsWith(@"\\", StringComparison.Ordinal) && LocalDrivePathRegex().IsMatch(full);
        }
        catch
        {
            return false;
        }
    }

    public static string SanitizeText(string? value, int maxLength = 300)
    {
        if (string.IsNullOrWhiteSpace(value))
            return string.Empty;

        var sb = new StringBuilder(Math.Min(value.Length, maxLength));
        bool prevSpace = false;

        foreach (char c in value)
        {
            if (IsForbiddenControlOrBidi(c))
                continue;

            if (char.IsWhiteSpace(c))
            {
                if (sb.Length > 0 && !prevSpace)
                {
                    sb.Append(' ');
                    prevSpace = true;
                }
                continue;
            }

            sb.Append(c);
            prevSpace = false;
            if (sb.Length >= maxLength)
                break;
        }

        return sb.ToString().Trim();
    }

    private static bool IsForbiddenControlOrBidi(char c)
    {
        if (c < 0x20 && c != '\t')
            return true;

        return c is '\u007F'
            or '\u061C'
            or '\u200E' or '\u200F'
            or (>= '\u202A' and <= '\u202E')
            or (>= '\u2066' and <= '\u2069');
    }

    public static List<DriveOption> GetAvailableDrives()
    {
        var result = new List<DriveOption>();

        foreach (var drive in DriveInfo.GetDrives())
        {
            if (drive.DriveType is not (DriveType.Removable or DriveType.Fixed))
                continue;

            try
            {
                if (!drive.IsReady)
                    continue;

                var label = SanitizeText(drive.VolumeLabel, 64);
                if (string.IsNullOrEmpty(label))
                    label = "Без метки";

                var fs = string.IsNullOrWhiteSpace(drive.DriveFormat) ? "?" : drive.DriveFormat;
                var gb = drive.TotalSize / (1024.0 * 1024.0 * 1024.0);
                var kind = drive.DriveType == DriveType.Removable ? "USB" : "Диск";

                result.Add(new DriveOption
                {
                    RootPath = drive.RootDirectory.FullName,
                    DisplayName = $"{drive.Name}  {label} ({kind}, {fs}, {gb:0.#} ГБ)",
                    FileSystem = fs,
                    IsRemovable = drive.DriveType == DriveType.Removable
                });
            }
            catch
            {
                // Недоступный кардридер или извлекаемый накопитель
            }
        }

        result.Sort((a, b) =>
        {
            int byType = b.IsRemovable.CompareTo(a.IsRemovable);
            return byType != 0 ? byType : string.Compare(a.RootPath, b.RootPath, StringComparison.OrdinalIgnoreCase);
        });

        return result;
    }

    public static Task<ScanResult> ScanStaAsync(
        string rootPath,
        ScanOrderMode mode,
        HashSet<string> allowedExtensions,
        bool includeHidden,
        bool padZeros,
        bool readDuration,
        bool readArtist,
        IProgress<string>? progress,
        CancellationToken ct)
    {
        var tcs = new TaskCompletionSource<ScanResult>(TaskCreationOptions.RunContinuationsAsynchronously);

        var thread = new Thread(() =>
        {
            try
            {
                var result = Scan(rootPath, mode, allowedExtensions, includeHidden, padZeros, readDuration, readArtist, progress, ct);
                tcs.TrySetResult(result);
            }
            catch (OperationCanceledException)
            {
                tcs.TrySetCanceled(ct);
            }
            catch (Exception ex)
            {
                tcs.TrySetException(ex);
            }
        })
        {
            IsBackground = true,
            Name = "L528FatScannerSTA"
        };

        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();

        return tcs.Task;
    }

    public static ScanResult Scan(
        string rootPath,
        ScanOrderMode mode,
        HashSet<string> allowedExtensions,
        bool includeHidden,
        bool padZeros,
        bool readDuration,
        bool readArtist,
        IProgress<string>? progress,
        CancellationToken ct)
    {
        if (!IsSafeLocalPath(rootPath))
            throw new ArgumentException("Разрешены только локальные диски (сетевые UNC-пути запрещены).");

        var normalizedRoot = Path.GetFullPath(rootPath).TrimEnd(Path.DirectorySeparatorChar);
        var driveRoot = Path.GetPathRoot(normalizedRoot) ?? normalizedRoot;

        string volumeLabel = driveRoot;
        string fileSystem = "Неизвестно";
        try
        {
            var di = new DriveInfo(driveRoot);
            if (di.IsReady)
            {
                var cleanLabel = SanitizeText(di.VolumeLabel, 64);
                volumeLabel = string.IsNullOrEmpty(cleanLabel) ? driveRoot : cleanLabel;
                fileSystem = di.DriveFormat;
            }
        }
        catch
        {
            volumeLabel = driveRoot;
        }

        progress?.Report($"Обход каталогов {rootPath}...");

        var rawItems = new List<(string RelativePath, string FullPath, string FolderPath)>();
        int skippedFolders = 0;
        bool limitReached = false;

        switch (mode)
        {
            case ScanOrderMode.FatDfsFilesFirst:
                TraverseDfsFilesFirst(normalizedRoot, string.Empty, 0, allowedExtensions, includeHidden, rawItems, ref skippedFolders, ref limitReached, ct);
                break;
            case ScanOrderMode.FatDfsEntryOrder:
                TraverseDfsEntryOrder(normalizedRoot, string.Empty, 0, allowedExtensions, includeHidden, rawItems, ref skippedFolders, ref limitReached, ct);
                break;
            case ScanOrderMode.FatBfs:
                TraverseBfs(normalizedRoot, allowedExtensions, includeHidden, rawItems, ref skippedFolders, ref limitReached, ct);
                break;
            case ScanOrderMode.FatDfsFoldersFirst:
                TraverseDfsFoldersFirst(normalizedRoot, string.Empty, 0, allowedExtensions, includeHidden, rawItems, ref skippedFolders, ref limitReached, ct);
                break;
        }

        int width = padZeros ? Math.Max(3, rawItems.Count.ToString().Length) : 1;
        var tracks = new List<TrackEntry>(rawItems.Count);
        bool needMetadata = readDuration || readArtist;

        for (int i = 0; i < rawItems.Count; i++)
        {
            ct.ThrowIfCancellationRequested();

            var item = rawItems[i];
            AudioMetadata meta = default;

            if (needMetadata)
            {
                if (i == 0 || (i + 1) % 25 == 0 || i == rawItems.Count - 1)
                    progress?.Report($"Чтение метаданных: {i + 1} / {rawItems.Count}...");

                meta = AudioMetadataReader.Read(item.FullPath, readDuration, readArtist);
            }

            int num = i + 1;
            tracks.Add(new TrackEntry
            {
                Number = num,
                NumberFormatted = padZeros ? num.ToString().PadLeft(width, '0') : num.ToString(),
                RelativePath = SanitizeText(item.RelativePath, 512),
                FullPath = item.FullPath,
                FolderPath = SanitizeText(item.FolderPath, 400),
                Duration = meta.Duration,
                Artist = meta.Artist
            });
        }

        return new ScanResult
        {
            SourcePath = rootPath,
            VolumeLabel = volumeLabel,
            FileSystem = fileSystem,
            Mode = mode,
            Tracks = tracks,
            SkippedFolders = skippedFolders,
            DurationLoaded = readDuration,
            ArtistLoaded = readArtist,
            TrackLimitReached = limitReached
        };
    }

    private readonly record struct RawEntry(string Name, bool IsDirectory);

    private static List<RawEntry>? ReadRawDirectoryEntries(string directoryPath, bool includeHidden, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        var searchPattern = ToExtendedPath(Path.Combine(directoryPath, "*"));
        using var handle = FindFirstFileExW(
            searchPattern,
            FINDEX_INFO_LEVELS.FindExInfoBasic,
            out var data,
            FINDEX_SEARCH_OPS.FindExSearchNameMatch,
            IntPtr.Zero,
            FindFirstExLargeFetch);

        if (handle.IsInvalid)
        {
            int err = Marshal.GetLastWin32Error();
            return err is ErrorFileNotFound or ErrorNoMoreFiles ? new List<RawEntry>() : null;
        }

        var list = new List<RawEntry>();
        do
        {
            ct.ThrowIfCancellationRequested();

            var name = data.cFileName;
            if (name is "." or "..")
                continue;

            uint attrs = data.dwFileAttributes;
            bool isDir = (attrs & FileAttributeDirectory) != 0;
            bool isReparse = (attrs & FileAttributeReparsePoint) != 0;
            bool isHiddenOrSystem = (attrs & (FileAttributeHidden | FileAttributeSystem)) != 0;

            if (isReparse)
                continue;

            if (isDir && SystemSkipDirectories.Contains(name))
                continue;

            if (!includeHidden)
            {
                if (isHiddenOrSystem)
                    continue;
                if (name.StartsWith("._", StringComparison.Ordinal))
                    continue;
            }

            list.Add(new RawEntry(name, isDir));
        }
        while (FindNextFileW(handle, out data));

        return list;
    }

    private static void TraverseDfsFilesFirst(
        string currentDir,
        string relativeDir,
        int depth,
        HashSet<string> extensions,
        bool includeHidden,
        List<(string RelativePath, string FullPath, string FolderPath)> output,
        ref int skippedFolders,
        ref bool limitReached,
        CancellationToken ct)
    {
        if (depth > MaxDirectoryDepth || limitReached)
        {
            if (depth > MaxDirectoryDepth) skippedFolders++;
            return;
        }

        var entries = ReadRawDirectoryEntries(currentDir, includeHidden, ct);
        if (entries is null)
        {
            skippedFolders++;
            return;
        }

        var subDirs = new List<string>();
        foreach (var entry in entries)
        {
            if (entry.IsDirectory)
            {
                subDirs.Add(entry.Name);
            }
            else if (IsMatchingAudio(entry.Name, extensions))
            {
                if (!TryAddFile(currentDir, relativeDir, entry.Name, output))
                {
                    limitReached = true;
                    return;
                }
            }
        }

        foreach (var dirName in subDirs)
        {
            if (limitReached)
                return;

            var nextFull = Path.Combine(currentDir, dirName);
            var nextRel = string.IsNullOrEmpty(relativeDir) ? dirName : Path.Combine(relativeDir, dirName);
            TraverseDfsFilesFirst(nextFull, nextRel, depth + 1, extensions, includeHidden, output, ref skippedFolders, ref limitReached, ct);
        }
    }

    private static void TraverseDfsEntryOrder(
        string currentDir,
        string relativeDir,
        int depth,
        HashSet<string> extensions,
        bool includeHidden,
        List<(string RelativePath, string FullPath, string FolderPath)> output,
        ref int skippedFolders,
        ref bool limitReached,
        CancellationToken ct)
    {
        if (depth > MaxDirectoryDepth || limitReached)
        {
            if (depth > MaxDirectoryDepth) skippedFolders++;
            return;
        }

        var entries = ReadRawDirectoryEntries(currentDir, includeHidden, ct);
        if (entries is null)
        {
            skippedFolders++;
            return;
        }

        foreach (var entry in entries)
        {
            if (limitReached)
                return;

            if (entry.IsDirectory)
            {
                var nextFull = Path.Combine(currentDir, entry.Name);
                var nextRel = string.IsNullOrEmpty(relativeDir) ? entry.Name : Path.Combine(relativeDir, entry.Name);
                TraverseDfsEntryOrder(nextFull, nextRel, depth + 1, extensions, includeHidden, output, ref skippedFolders, ref limitReached, ct);
            }
            else if (IsMatchingAudio(entry.Name, extensions))
            {
                if (!TryAddFile(currentDir, relativeDir, entry.Name, output))
                {
                    limitReached = true;
                    return;
                }
            }
        }
    }

    private static void TraverseDfsFoldersFirst(
        string currentDir,
        string relativeDir,
        int depth,
        HashSet<string> extensions,
        bool includeHidden,
        List<(string RelativePath, string FullPath, string FolderPath)> output,
        ref int skippedFolders,
        ref bool limitReached,
        CancellationToken ct)
    {
        if (depth > MaxDirectoryDepth || limitReached)
        {
            if (depth > MaxDirectoryDepth) skippedFolders++;
            return;
        }

        var entries = ReadRawDirectoryEntries(currentDir, includeHidden, ct);
        if (entries is null)
        {
            skippedFolders++;
            return;
        }

        var files = new List<string>();
        foreach (var entry in entries)
        {
            if (limitReached)
                return;

            if (entry.IsDirectory)
            {
                var nextFull = Path.Combine(currentDir, entry.Name);
                var nextRel = string.IsNullOrEmpty(relativeDir) ? entry.Name : Path.Combine(relativeDir, entry.Name);
                TraverseDfsFoldersFirst(nextFull, nextRel, depth + 1, extensions, includeHidden, output, ref skippedFolders, ref limitReached, ct);
            }
            else if (IsMatchingAudio(entry.Name, extensions))
            {
                files.Add(entry.Name);
            }
        }

        foreach (var fileName in files)
        {
            if (!TryAddFile(currentDir, relativeDir, fileName, output))
            {
                limitReached = true;
                return;
            }
        }
    }

    private static void TraverseBfs(
        string rootDir,
        HashSet<string> extensions,
        bool includeHidden,
        List<(string RelativePath, string FullPath, string FolderPath)> output,
        ref int skippedFolders,
        ref bool limitReached,
        CancellationToken ct)
    {
        var queue = new Queue<(string FullDir, string RelDir, int Depth)>();
        queue.Enqueue((rootDir, string.Empty, 0));

        while (queue.Count > 0 && !limitReached)
        {
            var (currentDir, relativeDir, depth) = queue.Dequeue();
            if (depth > MaxDirectoryDepth)
            {
                skippedFolders++;
                continue;
            }

            var entries = ReadRawDirectoryEntries(currentDir, includeHidden, ct);
            if (entries is null)
            {
                skippedFolders++;
                continue;
            }

            foreach (var entry in entries)
            {
                if (entry.IsDirectory)
                {
                    var nextFull = Path.Combine(currentDir, entry.Name);
                    var nextRel = string.IsNullOrEmpty(relativeDir) ? entry.Name : Path.Combine(relativeDir, entry.Name);
                    queue.Enqueue((nextFull, nextRel, depth + 1));
                }
                else if (IsMatchingAudio(entry.Name, extensions))
                {
                    if (!TryAddFile(currentDir, relativeDir, entry.Name, output))
                    {
                        limitReached = true;
                        break;
                    }
                }
            }
        }
    }

    private static bool TryAddFile(
        string currentDir,
        string relativeDir,
        string fileName,
        List<(string RelativePath, string FullPath, string FolderPath)> output)
    {
        if (output.Count >= MaxTrackCount)
            return false;

        // Расширение файла всегда сохраняется
        var relPath = string.IsNullOrEmpty(relativeDir) ? fileName : Path.Combine(relativeDir, fileName);
        var fullPath = Path.Combine(currentDir, fileName);
        output.Add((relPath, fullPath, relativeDir));
        return true;
    }

    private static bool IsMatchingAudio(string fileName, HashSet<string> extensions)
    {
        var ext = Path.GetExtension(fileName);
        return !string.IsNullOrEmpty(ext) && extensions.Contains(ext);
    }

    private static string ToExtendedPath(string localPath)
    {
        if (localPath.StartsWith(@"\\?\", StringComparison.Ordinal))
            return localPath;
        return @"\\?\" + localPath;
    }
}