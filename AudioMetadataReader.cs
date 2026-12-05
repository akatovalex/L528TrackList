using System.IO;
using System.Runtime.InteropServices;

namespace L528TrackList;

public readonly record struct AudioMetadata(TimeSpan? Duration, string Artist);

public static class AudioMetadataReader
{
    private const uint GpsDefault = 0x00000000;
    private const ushort VtEmpty = 0;
    private const ushort VtNull = 1;
    private const ulong MaxReasonableTicks = 10_000UL * 3600UL * 10_000_000UL; // 10 000 часов

    private static Guid IidPropertyStore = new("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99");

    private static readonly PropertyKey PkeyMediaDuration = new(new Guid("64440490-4C8B-11D1-8B70-080036B11A03"), 3);
    private static readonly PropertyKey PkeyMusicDisplayArtist = new(new Guid("FD122953-FA93-4EF7-92C3-04C946B2F7C8"), 100);
    private static readonly PropertyKey PkeyMusicArtist = new(new Guid("56A3372E-CE9C-11D2-9F0E-006097C686F6"), 2);
    private static readonly PropertyKey PkeyAuthor = new(new Guid("F29F85E0-4FF9-1068-AB91-08002B27B3D9"), 4);
    private static readonly PropertyKey PkeyMusicAlbumArtist = new(new Guid("56A3372E-CE9C-11D2-9F0E-006097C686F6"), 13);

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct PropertyKey
    {
        public Guid FormatId;
        public uint PropertyId;

        public PropertyKey(Guid formatId, uint propertyId)
        {
            FormatId = formatId;
            PropertyId = propertyId;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PropVariant
    {
        public ushort Vt;
        public ushort Reserved1;
        public ushort Reserved2;
        public ushort Reserved3;
        public ulong Data1;
        public ulong Data2;
    }

    [ComImport]
    [Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyStore
    {
        [PreserveSig]
        int GetCount(out uint cProps);

        [PreserveSig]
        int GetAt(uint iProp, out PropertyKey pkey);

        [PreserveSig]
        int GetValue(ref PropertyKey key, out PropVariant pv);

        [PreserveSig]
        int SetValue(ref PropertyKey key, ref PropVariant pv);

        [PreserveSig]
        int Commit();
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = true)]
    private static extern int SHGetPropertyStoreFromParsingName(
        [MarshalAs(UnmanagedType.LPWStr)] string pszPath,
        IntPtr pbc,
        uint flags,
        ref Guid riid,
        [MarshalAs(UnmanagedType.Interface)] out IPropertyStore? ppv);

    [DllImport("propsys.dll", PreserveSig = true)]
    private static extern int PropVariantToUInt64(ref PropVariant propvarIn, out ulong pulRet);

    [DllImport("propsys.dll", CharSet = CharSet.Unicode, PreserveSig = true)]
    private static extern int PropVariantToStringAlloc(ref PropVariant propvar, out IntPtr ppszOut);

    [DllImport("ole32.dll", PreserveSig = true)]
    private static extern int PropVariantClear(ref PropVariant pvar);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr ILCreateFromPathW([MarshalAs(UnmanagedType.LPWStr)] string pszPath);

    [DllImport("shell32.dll")]
    private static extern void ILFree(IntPtr pidl);

    [DllImport("shell32.dll", PreserveSig = true)]
    private static extern int SHOpenFolderAndSelectItems(IntPtr pidlFolder, uint cidl, IntPtr apidl, uint dwFlags);

    public static AudioMetadata Read(string fullPath, bool readDuration, bool readArtist)
    {
        if ((!readDuration && !readArtist) || !FatAudioScanner.IsSafeLocalPath(fullPath) || fullPath.Length >= 260)
            return new AudioMetadata(null, string.Empty);

        IPropertyStore? store = null;
        try
        {
            var iid = IidPropertyStore;
            int hr = SHGetPropertyStoreFromParsingName(fullPath, IntPtr.Zero, GpsDefault, ref iid, out store);
            if (hr != 0 || store is null)
                return new AudioMetadata(null, string.Empty);

            TimeSpan? duration = readDuration ? ReadDuration(store) : null;
            string artist = readArtist ? ReadArtist(store) : string.Empty;

            return new AudioMetadata(duration, artist);
        }
        catch
        {
            return new AudioMetadata(null, string.Empty);
        }
        finally
        {
            if (store is not null)
                Marshal.FinalReleaseComObject(store);
        }
    }

    public static bool RevealInExplorer(string fullPath)
    {
        if (!FatAudioScanner.IsSafeLocalPath(fullPath) || !File.Exists(fullPath))
            return false;

        IntPtr pidl = IntPtr.Zero;
        try
        {
            pidl = ILCreateFromPathW(fullPath);
            if (pidl == IntPtr.Zero)
                return false;

            return SHOpenFolderAndSelectItems(pidl, 0, IntPtr.Zero, 0) == 0;
        }
        catch
        {
            return false;
        }
        finally
        {
            if (pidl != IntPtr.Zero)
                ILFree(pidl);
        }
    }

    public static string FormatDuration(TimeSpan? duration)
    {
        if (duration is null || duration.Value < TimeSpan.Zero)
            return string.Empty;

        var d = duration.Value;
        int totalHours = (int)d.TotalHours;
        return totalHours > 0
            ? $"{totalHours}:{d.Minutes:D2}:{d.Seconds:D2}"
            : $"{d.Minutes:D2}:{d.Seconds:D2}";
    }

    private static TimeSpan? ReadDuration(IPropertyStore store)
    {
        var key = PkeyMediaDuration;
        PropVariant pv = default;
        try
        {
            if (store.GetValue(ref key, out pv) != 0 || pv.Vt is VtEmpty or VtNull)
                return null;

            if (PropVariantToUInt64(ref pv, out ulong ticks) == 0 && ticks > 0 && ticks <= MaxReasonableTicks)
                return TimeSpan.FromTicks((long)ticks);

            return null;
        }
        finally
        {
            PropVariantClear(ref pv);
        }
    }

    private static string ReadArtist(IPropertyStore store)
    {
        PropertyKey[] keys =
        {
            PkeyMusicDisplayArtist,
            PkeyMusicArtist,
            PkeyAuthor,
            PkeyMusicAlbumArtist
        };

        foreach (var rawKey in keys)
        {
            var key = rawKey;
            PropVariant pv = default;
            IntPtr strPtr = IntPtr.Zero;
            try
            {
                if (store.GetValue(ref key, out pv) != 0 || pv.Vt is VtEmpty or VtNull)
                    continue;

                if (PropVariantToStringAlloc(ref pv, out strPtr) == 0 && strPtr != IntPtr.Zero)
                {
                    var text = FatAudioScanner.SanitizeText(Marshal.PtrToStringUni(strPtr), maxLength: 120);
                    if (!string.IsNullOrEmpty(text))
                        return text;
                }
            }
            finally
            {
                if (strPtr != IntPtr.Zero)
                    Marshal.FreeCoTaskMem(strPtr);
                PropVariantClear(ref pv);
            }
        }

        return string.Empty;
    }
}