using System.IO;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Microsoft.Win32.SafeHandles;

namespace L528TrackList;

public static partial class FatAudioScanner
{
    private const int ErrorFileNotFound = 2;
    private const int ErrorNoMoreFiles = 18;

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

    public static bool IsSafeLocalPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return false;

        if (path.StartsWith(@"\\", StringComparison.Ordinal))
            return false;

        return LocalDrivePathRegex().IsMatch(path);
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

                var label = string.IsNullOrWhiteSpace(drive.VolumeLabel) ? "Без метки" : drive.VolumeLabel.Trim();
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

        // Сначала съёмные флешки, затем остальные диски
        result.Sort((a, b) =>
        {
            int byType = b.IsRemovable.CompareTo(a.IsRemovable);
            return byType != 0 ? byType : string.Compare(a.RootPath, b.RootPath, StringComparison.OrdinalIgnoreCase);
        });

        return result;
    }

    public static ScanResult Scan(
        string rootPath,
        ScanOrderMode mode,
        HashSet<string> allowedExtensions,
        bool includeHidden,
        bool padZeros,
        CancellationToken ct)
    {
        if (!IsSafeLocalPath(rootPath))
            throw new ArgumentException("Разрешены только локальные диски (сетевые UNC-пути запрещены).");

        var normalizedRoot = Path.GetFullPath(rootPath).TrimEnd(Path.DirectorySeparatorChar);
        var driveRoot = Path.GetPathRoot(normalizedRoot) ?? normalizedRoot;

        string volumeLabel = string.Empty;
        string fileSystem = "Неизвестно";
        try
        {
            var di = new DriveInfo(driveRoot);
            if (di.IsReady)
            {
                volumeLabel = string.IsNullOrWhiteSpace(di.VolumeLabel) ? driveRoot : di.VolumeLabel.Trim();
                fileSystem = di.DriveFormat;
            }
        }
        catch
        {
            volumeLabel = driveRoot;
        }

        var rawItems = new List<(string RelativePath, string FullPath, string FolderPath)>();
        int skippedFolders = 0;

        switch (mode)
        {
            case ScanOrderMode.FatDfsFilesFirst:
                TraverseDfsFilesFirst(normalizedRoot, string.Empty, allowedExtensions, includeHidden, rawItems, ref skippedFolders, ct);
                break;
            case ScanOrderMode.FatDfsEntryOrder:
                TraverseDfsEntryOrder(normalizedRoot, string.Empty, allowedExtensions, includeHidden, rawItems, ref skippedFolders, ct);
                break;
            case ScanOrderMode.FatBfs:
                TraverseBfs(normalizedRoot, allowedExtensions, includeHidden, rawItems, ref skippedFolders, ct);
                break;
            case ScanOrderMode.FatDfsFoldersFirst:
                TraverseDfsFoldersFirst(normalizedRoot, string.Empty, allowedExtensions, includeHidden, rawItems, ref skippedFolders, ct);
                break;
        }

        int width = padZeros ? Math.Max(3, rawItems.Count.ToString().Length) : 1;
        var tracks = new List<TrackEntry>(rawItems.Count);

        for (int i = 0; i < rawItems.Count; i++)
        {
            int num = i + 1;
            var item = rawItems[i];
            tracks.Add(new TrackEntry
            {
                Number = num,
                NumberFormatted = padZeros ? num.ToString().PadLeft(width, '0') : num.ToString(),
                RelativePath = item.RelativePath,
                FullPath = item.FullPath,
                FolderPath = item.FolderPath
            });
        }

        return new ScanResult
        {
            SourcePath = rootPath,
            VolumeLabel = volumeLabel,
            FileSystem = fileSystem,
            Mode = mode,
            Tracks = tracks,
            SkippedFolders = skippedFolders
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

            // Пропускаем симлинки/точки повторной обработки во избежание зацикливания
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
        HashSet<string> extensions,
        bool includeHidden,
        List<(string RelativePath, string FullPath, string FolderPath)> output,
        ref int skippedFolders,
        CancellationToken ct)
    {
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
                AddFile(currentDir, relativeDir, entry.Name, output);
            }
        }

        foreach (var dirName in subDirs)
        {
            var nextFull = Path.Combine(currentDir, dirName);
            var nextRel = string.IsNullOrEmpty(relativeDir) ? dirName : Path.Combine(relativeDir, dirName);
            TraverseDfsFilesFirst(nextFull, nextRel, extensions, includeHidden, output, ref skippedFolders, ct);
        }
    }

    private static void TraverseDfsEntryOrder(
        string currentDir,
        string relativeDir,
        HashSet<string> extensions,
        bool includeHidden,
        List<(string RelativePath, string FullPath, string FolderPath)> output,
        ref int skippedFolders,
        CancellationToken ct)
    {
        var entries = ReadRawDirectoryEntries(currentDir, includeHidden, ct);
        if (entries is null)
        {
            skippedFolders++;
            return;
        }

        foreach (var entry in entries)
        {
            if (entry.IsDirectory)
            {
                var nextFull = Path.Combine(currentDir, entry.Name);
                var nextRel = string.IsNullOrEmpty(relativeDir) ? entry.Name : Path.Combine(relativeDir, entry.Name);
                TraverseDfsEntryOrder(nextFull, nextRel, extensions, includeHidden, output, ref skippedFolders, ct);
            }
            else if (IsMatchingAudio(entry.Name, extensions))
            {
                AddFile(currentDir, relativeDir, entry.Name, output);
            }
        }
    }

    private static void TraverseDfsFoldersFirst(
        string currentDir,
        string relativeDir,
        HashSet<string> extensions,
        bool includeHidden,
        List<(string RelativePath, string FullPath, string FolderPath)> output,
        ref int skippedFolders,
        CancellationToken ct)
    {
        var entries = ReadRawDirectoryEntries(currentDir, includeHidden, ct);
        if (entries is null)
        {
            skippedFolders++;
            return;
        }

        var files = new List<string>();
        foreach (var entry in entries)
        {
            if (entry.IsDirectory)
            {
                var nextFull = Path.Combine(currentDir, entry.Name);
                var nextRel = string.IsNullOrEmpty(relativeDir) ? entry.Name : Path.Combine(relativeDir, entry.Name);
                TraverseDfsFoldersFirst(nextFull, nextRel, extensions, includeHidden, output, ref skippedFolders, ct);
            }
            else if (IsMatchingAudio(entry.Name, extensions))
            {
                files.Add(entry.Name);
            }
        }

        foreach (var fileName in files)
        {
            AddFile(currentDir, relativeDir, fileName, output);
        }
    }

    private static void TraverseBfs(
        string rootDir,
        HashSet<string> extensions,
        bool includeHidden,
        List<(string RelativePath, string FullPath, string FolderPath)> output,
        ref int skippedFolders,
        CancellationToken ct)
    {
        var queue = new Queue<(string FullDir, string RelDir)>();
        queue.Enqueue((rootDir, string.Empty));

        while (queue.Count > 0)
        {
            var (currentDir, relativeDir) = queue.Dequeue();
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
                    queue.Enqueue((nextFull, nextRel));
                }
                else if (IsMatchingAudio(entry.Name, extensions))
                {
                    AddFile(currentDir, relativeDir, entry.Name, output);
                }
            }
        }
    }

    private static void AddFile(
        string currentDir,
        string relativeDir,
        string fileName,
        List<(string RelativePath, string FullPath, string FolderPath)> output)
    {
        // Расширение файла всегда сохраняется
        var relPath = string.IsNullOrEmpty(relativeDir) ? fileName : Path.Combine(relativeDir, fileName);
        var fullPath = Path.Combine(currentDir, fileName);
        output.Add((relPath, fullPath, relativeDir));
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