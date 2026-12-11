using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace SpaceManager;

static unsafe class Native
{
    public const uint GENERIC_READ = 0x80000000;
    public const uint FILE_LIST_DIRECTORY = 0x1;
    public const uint SYNCHRONIZE = 0x00100000;
    public const uint FILE_SHARE_ALL = 0x1 | 0x2 | 0x4;
    public const uint OPEN_EXISTING = 3;
    public const uint FILE_FLAG_BACKUP_SEMANTICS = 0x02000000;
    public const uint FSCTL_GET_NTFS_VOLUME_DATA = 0x00090064;

    public const uint ATTR_DIRECTORY = 0x10;
    public const uint ATTR_REPARSE = 0x400;
    public const uint ATTR_OFFLINE = 0x1000;
    public const uint ATTR_RECALL_ON_OPEN = 0x40000;
    public const uint ATTR_RECALL_ON_DATA_ACCESS = 0x400000;
    public const uint IO_REPARSE_TAG_MOUNT_POINT = 0xA0000003;
    public const uint IO_REPARSE_TAG_SYMLINK = 0xA000000C;

    public const int STATUS_NO_MORE_FILES = unchecked((int)0x80000006);
    public const int FileIdFullDirectoryInformation = 38;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr sec, uint disposition, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern bool DeviceIoControl(SafeFileHandle h, uint code, IntPtr inBuf, int inLen, void* outBuf, int outLen, out int returned, IntPtr overlapped);

    [StructLayout(LayoutKind.Sequential)]
    public struct IO_STATUS_BLOCK { public IntPtr Status; public IntPtr Information; }

    [DllImport("ntdll.dll")]
    public static extern int NtQueryDirectoryFile(SafeFileHandle h, IntPtr ev, IntPtr apc, IntPtr ctx, out IO_STATUS_BLOCK iosb,
        void* buffer, uint length, int infoClass, byte returnSingle, IntPtr fileName, byte restartScan);

    [StructLayout(LayoutKind.Sequential)]
    public struct NTFS_VOLUME_DATA_BUFFER
    {
        public long VolumeSerialNumber, NumberSectors, TotalClusters, FreeClusters, TotalReserved;
        public uint BytesPerSector, BytesPerCluster, BytesPerFileRecordSegment, ClustersPerFileRecordSegment;
        public long MftValidDataLength, MftStartLcn, Mft2StartLcn, MftZoneStart, MftZoneEnd;
    }

    // Recycle Bin
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct SHFILEOPSTRUCT
    {
        public IntPtr hwnd; public uint wFunc; public string pFrom; public string pTo; public ushort fFlags;
        public int fAnyOperationsAborted; public IntPtr hNameMappings; public string lpszProgressTitle;
    }
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    static extern int SHFileOperationW(ref SHFILEOPSTRUCT op);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    public static extern int SHEmptyRecycleBinW(IntPtr hwnd, string root, uint flags);

    [StructLayout(LayoutKind.Sequential)]
    public struct SHQUERYRBINFO { public int cbSize; public long i64Size; public long i64NumItems; }
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    public static extern int SHQueryRecycleBinW(string root, ref SHQUERYRBINFO info);

    /// <summary>Move to Recycle Bin. FOF_WANTNUKEWARNING makes Windows ask before it would permanently delete (item too big for the bin).</summary>
    public static (bool ok, string error) Recycle(string path)
    {
        const uint FO_DELETE = 3;
        const ushort FOF_SILENT = 0x4, FOF_NOCONFIRMATION = 0x10, FOF_ALLOWUNDO = 0x40, FOF_NOERRORUI = 0x400, FOF_WANTNUKEWARNING = 0x4000;
        (bool, string) result = (false, "not run");
        var t = new Thread(() =>
        {
            var op = new SHFILEOPSTRUCT
            {
                wFunc = FO_DELETE,
                pFrom = path + "\0",
                fFlags = FOF_SILENT | FOF_NOCONFIRMATION | FOF_ALLOWUNDO | FOF_NOERRORUI | FOF_WANTNUKEWARNING,
            };
            int rc = SHFileOperationW(ref op);
            result = rc == 0 && op.fAnyOperationsAborted == 0 ? (true, null) : (false, op.fAnyOperationsAborted != 0 ? "Cancelled" : $"Shell error 0x{rc:X}");
        });
        t.SetApartmentState(ApartmentState.STA); // shell file operations want STA
        t.Start(); t.Join();
        return result;
    }

    public static long FiletimeToUnix(long ft) => ft <= 116444736000000000L ? 0 : (ft - 116444736000000000L) / 10_000_000L;
}
