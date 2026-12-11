using System.Buffers;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using static SpaceManager.Native;

namespace SpaceManager;

sealed class Job
{
    static int _next;
    public readonly int Id = Interlocked.Increment(ref _next);
    public string Kind, Title, Status = "running", Error, Phase;
    public long Files, Bytes, Done, Total;
    public readonly double Start = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0;
    public double End;
    public object Result;
    public readonly CancellationTokenSource Cts = new();

    public object ToDict() => new { id = Id, kind = Kind, title = Title, status = Status, error = Error, phase = Phase, files = Files, bytes = Bytes, done = Done, total = Total, start = Start, end = End };

    static readonly List<Job> All = new();
    public static Job[] List() { lock (All) return All.TakeLast(30).Reverse().ToArray(); }
    public static Job Get(int id) { lock (All) return All.FirstOrDefault(j => j.Id == id); }
    public static bool Busy(string kind) { lock (All) return All.Any(j => j.Kind == kind && j.Status == "running"); }

    public static Job Run(string kind, string title, Func<Job, object> work)
    {
        var job = new Job { Kind = kind, Title = title };
        lock (All) All.Add(job);
        App.Log("job_start", new { job.Id, kind, title });
        new Thread(() =>
        {
            try { job.Result = work(job); job.Status = job.Cts.IsCancellationRequested ? "cancelled" : "done"; }
            catch (OperationCanceledException) { job.Status = "cancelled"; }
            catch (Exception e) { job.Status = "error"; job.Error = e.Message; }
            job.End = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0;
            App.Log("job_end", new { job.Id, kind, job.Status, job.Error, seconds = job.End - job.Start });
        }) { IsBackground = true, Name = "job-" + kind }.Start();
        return job;
    }
}

static class Scanner
{
    static readonly List<VolIndex> Indexes = new();

    /// <summary>Most specific index that contains the path.</summary>
    public static VolIndex Covering(string path)
    {
        lock (Indexes)
            return Indexes.Where(i => i.Covers(path)).OrderByDescending(i => i.Root.Length).FirstOrDefault(i => i.Find(path) >= 0);
    }

    public static VolIndex[] All() { lock (Indexes) return Indexes.ToArray(); }

    public static bool CanUseMft(string path)
    {
        if (!App.IsAdmin) return false;
        try
        {
            var d = new DriveInfo(Path.GetPathRoot(path));
            return d.IsReady && d.DriveType == DriveType.Fixed && d.DriveFormat == "NTFS";
        }
        catch { return false; }
    }

    /// <summary>
    /// Admin + NTFS: read the whole volume's MFT (one sequential read) and answer any folder from memory.
    /// Otherwise: parallel NtQueryDirectoryFile walk of just the requested folder.
    /// </summary>
    public static VolIndex Scan(string path, Job job)
    {
        VolIndex idx = null;
        if (CanUseMft(path))
        {
            try { idx = Mft.Scan(Path.GetPathRoot(path), job); }
            catch (Exception e) when (e is not OperationCanceledException) { job.Phase = "MFT read failed (" + e.Message + "), falling back to walk"; }
        }
        idx ??= Walker.Scan(path, job);
        job.Cts.Token.ThrowIfCancellationRequested();
        lock (Indexes)
        {
            Indexes.RemoveAll(i => idx.Covers(i.Root));
            Indexes.Add(idx);
        }
        return idx;
    }

    /// <summary>Size of a folder: free if indexed, else a quick parallel walk.</summary>
    public static (long size, long files, bool exact) Measure(string path, CancellationToken ct, bool fresh = false)
    {
        var idx = fresh ? null : Covering(path);
        if (idx != null) { int id = idx.Find(path); return (idx.TAlloc[id], idx.TFiles[id], true); }
        if (File.Exists(path))
        {
            try { return (new FileInfo(path).Length, 1, true); } catch { return (0, 0, false); }
        }
        if (!Directory.Exists(path)) return (-1, 0, false);
        var j = new Job();
        ct.Register(j.Cts.Cancel);
        Walker.Run(path, j, null);
        return (j.Bytes, j.Files, true);
    }

    /// <summary>
    /// After something outside the app changed a folder (a cleanup command), bring the index in line without a rescan:
    /// drop children that no longer exist, then correct the folder total to its freshly measured size.
    /// </summary>
    // ponytail: surviving children keep pre-clean sizes until the next scan; folder and ancestor totals are exact.
    public static void Resync(string path)
    {
        foreach (var idx in All())
        {
            int id = idx.Find(path);
            if (id < 0) continue;
            if (!File.Exists(path) && !Directory.Exists(path)) { if (id != idx.RootId) idx.Remove(id); continue; }
            if (idx.IsDir(id))
                foreach (var c in idx.Kids(id).ToList())
                {
                    var p = idx.PathOf(c);
                    if (!File.Exists(p) && !Directory.Exists(p)) idx.Remove(c);
                }
            var (size, files, _) = Measure(path, CancellationToken.None, fresh: true);
            idx.Adjust(id, Math.Max(0, size) - idx.TAlloc[id], (int)(files - idx.TFiles[id]));
        }
    }

    public static void ForgetPath(string path)
    {
        foreach (var idx in All())
        {
            int id = idx.Find(path);
            if (id >= 0 && id != idx.RootId) idx.Remove(id);
            else if (id == idx.RootId) lock (Indexes) Indexes.Remove(idx);
        }
    }
}

// =====================================================================================
// Engine 1: raw NTFS Master File Table reader (admin). Reads $MFT sequentially in 8 MB
// chunks on one thread while every core parses 1 KB records in parallel. No directory
// opens, no per-file syscalls: a 1M-file volume is ~1 GB of sequential I/O.
// =====================================================================================
static unsafe class Mft
{
    const long REF_MASK = 0xFFFFFFFFFFFFL;
    const int CHUNK = 4 << 20;
    readonly record struct Ext(int Base, long Size, long Alloc, bool HasData, string Name, int Ns, long Parent);

    public static VolIndex Scan(string drive, Job job)
    {
        var sw = Stopwatch.StartNew();
        string letter = drive.Substring(0, 2);
        job.Phase = "Reading NTFS Master File Table on " + letter;
        using var h = CreateFileW(@"\\.\" + letter, GENERIC_READ, FILE_SHARE_ALL, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
        if (h.IsInvalid) throw new Win32Exception();
        NTFS_VOLUME_DATA_BUFFER vd;
        if (!DeviceIoControl(h, FSCTL_GET_NTFS_VOLUME_DATA, IntPtr.Zero, 0, &vd, sizeof(NTFS_VOLUME_DATA_BUFFER), out _, IntPtr.Zero))
            throw new Win32Exception();

        int rs = (int)vd.BytesPerFileRecordSegment;
        long cs = vd.BytesPerCluster;
        // ponytail: assumes cluster size >= record size (true for every default NTFS format); 512-byte clusters would split records across runs.
        if (cs < rs) throw new NotSupportedException("cluster size smaller than MFT record");

        var r0 = new byte[Math.Max(rs, (int)vd.BytesPerSector)];
        ReadFull(h, r0, r0.Length, vd.MftStartLcn * cs);
        var rec0 = r0.AsSpan(0, rs);
        if (U32(rec0, 0) != 0x454C4946 || !Fixup(rec0)) throw new InvalidDataException("bad $MFT record 0");
        var runs = DataRuns(rec0);

        int n = (int)(vd.MftValidDataLength / rs);
        var idx = new VolIndex
        {
            Root = letter + "\\", Engine = "mft", N = n, RootId = 5,
            Parent = new int[n], Alloc = new long[n], Size = new long[n], MTime = new uint[n], Name = new string[n], Flags = new byte[n],
        };
        job.Total = n;
        var ext = new ConcurrentQueue<Ext>();

        // Cut the MFT stream into chunks, then let every core read + parse its own chunk.
        // Many outstanding reads keep the NVMe queue full; parsing overlaps I/O for free.
        var chunks = new List<(long disk, int len, long first)>();
        long streamPos = 0;
        foreach (var (lcn, clusters) in runs)
        {
            long runBytes = clusters * cs;
            if (lcn >= 0)
                for (long off = 0; off < runBytes && streamPos + off < vd.MftValidDataLength; off += CHUNK)
                    chunks.Add((lcn * cs + off, (int)Math.Min(CHUNK, Math.Min(runBytes - off, vd.MftValidDataLength - streamPos - off + cs - 1) / cs * cs), (streamPos + off) / rs));
            streamPos += runBytes;
            if (streamPos >= vd.MftValidDataLength) break;
        }
        Parallel.ForEach(chunks, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(4, Environment.ProcessorCount), CancellationToken = job.Cts.Token }, c =>
        {
            var buf = ArrayPool<byte>.Shared.Rent(c.len);
            try
            {
                int got = ReadFull(h, buf, c.len, c.disk);
                long files = 0;
                for (int o = 0; o + rs <= got; o += rs)
                {
                    long r = c.first + o / rs;
                    if (r >= n) break;
                    if (ParseRecord(buf.AsSpan(o, rs), (int)r, idx, ext)) files++;
                }
                Interlocked.Add(ref job.Done, got / rs);
                Interlocked.Add(ref job.Files, files);
            }
            finally { ArrayPool<byte>.Shared.Return(buf); }
        });

        // Attributes that overflowed into extension records belong to their base record.
        foreach (var e in ext)
        {
            if ((uint)e.Base >= (uint)n) continue;
            if (e.HasData) { idx.Size[e.Base] += e.Size; idx.Alloc[e.Base] += e.Alloc; }
            if (e.Name != null && (idx.Name[e.Base] == null)) { idx.Name[e.Base] = e.Name; idx.Parent[e.Base] = (int)e.Parent; }
        }
        idx.Name[5] = ""; idx.Parent[5] = 5; idx.Flags[5] = VolIndex.USED | VolIndex.DIR;

        job.Phase = "Building folder tree";
        idx.Build();
        idx.Seconds = sw.Elapsed.TotalSeconds;
        job.Files = idx.Files; job.Bytes = idx.TAlloc[5];
        return idx;
    }

    static int ReadFull(Microsoft.Win32.SafeHandles.SafeFileHandle h, byte[] buf, int len, long offset)
    {
        int got = 0;
        while (got < len)
        {
            int r = RandomAccess.Read(h, buf.AsSpan(got, len - got), offset + got);
            if (r <= 0) break;
            got += r;
        }
        return got;
    }

    static ushort U16(ReadOnlySpan<byte> s, int o) => BinaryPrimitives.ReadUInt16LittleEndian(s[o..]);
    static uint U32(ReadOnlySpan<byte> s, int o) => BinaryPrimitives.ReadUInt32LittleEndian(s[o..]);
    static long I64(ReadOnlySpan<byte> s, int o) => BinaryPrimitives.ReadInt64LittleEndian(s[o..]);

    /// <summary>Undo the NTFS update-sequence torn-write protection (last 2 bytes of every 512-byte stride).</summary>
    static bool Fixup(Span<byte> r)
    {
        int usaOff = U16(r, 4), usaCnt = U16(r, 6);
        if (usaCnt < 2 || usaOff + usaCnt * 2 > r.Length) return false;
        ushort usn = U16(r, usaOff);
        for (int i = 1; i < usaCnt; i++)
        {
            int p = i * 512 - 2;
            if (p + 2 > r.Length) break;
            if (U16(r, p) != usn) return false;
            r[p] = r[usaOff + i * 2];
            r[p + 1] = r[usaOff + i * 2 + 1];
        }
        return true;
    }

    /// <summary>Runlist of $MFT's own unnamed $DATA attribute. lcn = -1 marks a sparse run.</summary>
    // ponytail: assumes $MFT's $DATA lives in record 0 (no $ATTRIBUTE_LIST); only extremely fragmented MFTs overflow that.
    static List<(long lcn, long clusters)> DataRuns(ReadOnlySpan<byte> r)
    {
        int off = U16(r, 0x14);
        while (off + 16 <= r.Length)
        {
            uint type = U32(r, off);
            if (type == 0xFFFFFFFF) break;
            int len = (int)U32(r, off + 4);
            if (len < 16 || off + len > r.Length) break;
            if (type == 0x80 && r[off + 8] != 0 && r[off + 9] == 0)
            {
                var list = new List<(long, long)>();
                int p = off + U16(r, off + 0x20), end = off + len;
                long lcn = 0;
                while (p < end && r[p] != 0)
                {
                    int lenSz = r[p] & 0xF, offSz = r[p] >> 4;
                    p++;
                    long cl = 0;
                    for (int i = 0; i < lenSz; i++) cl |= (long)r[p + i] << (8 * i);
                    p += lenSz;
                    if (offSz == 0) { list.Add((-1, cl)); continue; }
                    long d = 0;
                    for (int i = 0; i < offSz; i++) d |= (long)r[p + i] << (8 * i);
                    if ((r[p + offSz - 1] & 0x80) != 0 && offSz < 8) d |= -1L << (8 * offSz);
                    p += offSz;
                    lcn += d;
                    list.Add((lcn, cl));
                }
                return list;
            }
            off += len;
        }
        throw new InvalidDataException("$MFT has no $DATA runlist");
    }

    static bool ParseRecord(Span<byte> r, int idxNo, VolIndex idx, ConcurrentQueue<Ext> ext)
    {
        if (U32(r, 0) != 0x454C4946 || !Fixup(r)) return false; // "FILE"
        ushort flags = U16(r, 0x16);
        if ((flags & 1) == 0) return false;                          // not in use
        long baseRef = I64(r, 0x20) & REF_MASK;
        int off = U16(r, 0x14);
        string name = null; int ns = -1; long parent = -1, mft = 0, size = 0, alloc = 0; uint siAttr = 0; bool hasData = false;

        while (off + 16 <= r.Length)
        {
            uint type = U32(r, off);
            if (type == 0xFFFFFFFF) break;
            int len = (int)U32(r, off + 4);
            if (len < 16 || off + len > r.Length) break;
            byte nonRes = r[off + 8], nameLen = r[off + 9];
            if (type == 0x10 && nonRes == 0)                         // $STANDARD_INFORMATION
            {
                int v = off + U16(r, off + 0x14);
                if (v + 0x24 <= r.Length) { mft = I64(r, v + 8); siAttr = U32(r, v + 0x20); }
            }
            else if (type == 0x30 && nonRes == 0)                    // $FILE_NAME: keep the Win32 name over the 8.3 DOS alias
            {
                int v = off + U16(r, off + 0x14);
                if (v + 0x42 <= r.Length)
                {
                    int thisNs = r[v + 0x41], chars = r[v + 0x40];
                    if ((name == null || (ns == 2 && thisNs != 2)) && v + 0x42 + chars * 2 <= r.Length)
                    {
                        name = new string(MemoryMarshal.Cast<byte, char>(r.Slice(v + 0x42, chars * 2)));
                        ns = thisNs;
                        parent = I64(r, v) & REF_MASK;
                    }
                }
            }
            else if (type == 0x80 && nameLen == 0)                   // unnamed $DATA
            {
                if (nonRes == 0) { size = U32(r, off + 0x10); hasData = true; } // resident: lives inside the MFT, 0 extra on disk
                else if (I64(r, off + 0x10) == 0)                    // first fragment carries the sizes
                {
                    alloc = I64(r, off + 0x28);
                    size = I64(r, off + 0x30);
                    // compressed / sparse (incl. cloud placeholders): real on-disk usage is the compressed size
                    if ((U16(r, off + 0x0C) & 0x8001) != 0 && U16(r, off + 0x20) >= 0x48) alloc = I64(r, off + 0x40);
                    hasData = true;
                }
            }
            off += len;
        }

        if (baseRef != 0)
        {
            if (hasData || name != null) ext.Enqueue(new Ext((int)baseRef, size, alloc, hasData, name, ns, parent));
            return false;
        }
        bool dir = (flags & 2) != 0;
        bool cloud = (siAttr & (ATTR_OFFLINE | ATTR_RECALL_ON_DATA_ACCESS | ATTR_RECALL_ON_OPEN)) != 0;
        idx.Flags[idxNo] = (byte)(VolIndex.USED | (dir ? VolIndex.DIR : 0) | (cloud ? VolIndex.CLOUD : 0));
        idx.Parent[idxNo] = (int)parent;
        idx.Name[idxNo] = name;
        idx.MTime[idxNo] = (uint)Math.Clamp(FiletimeToUnix(mft), 0, uint.MaxValue);
        idx.Size[idxNo] += size;
        idx.Alloc[idxNo] += alloc;
        return !dir;
    }
}

// =====================================================================================
// Engine 2: parallel directory walk (no admin, any filesystem). One NtQueryDirectoryFile
// call returns hundreds of entries *with* size, allocation size, times and FileId, so
// there is no per-file stat. LIFO work-stealing across 2x cores; hard links deduped by FileId.
// =====================================================================================
static unsafe class Walker
{
    const int BUF = 256 * 1024;
    const int STATUS_INVALID_INFO_CLASS = unchecked((int)0xC0000003), STATUS_INVALID_PARAMETER = unchecked((int)0xC000000D), STATUS_NOT_SUPPORTED = unchecked((int)0xC00000BB);

    /// <summary>Lock-free append-only node store in 64K segments; ids are assigned at discovery, so parent id &lt; child id.</summary>
    public sealed class Store
    {
        const int SH = 16, SZ = 1 << SH, MASK = SZ - 1;
        int _count;
        readonly object _gate = new();
        readonly int[][] _parent = new int[1 << 14][];
        readonly long[][] _alloc = new long[1 << 14][], _size = new long[1 << 14][];
        readonly uint[][] _mt = new uint[1 << 14][];
        readonly string[][] _name = new string[1 << 14][];
        readonly byte[][] _fl = new byte[1 << 14][];

        public int Add(int parent, string name, long alloc, long size, uint mt, byte fl)
        {
            int id = Interlocked.Increment(ref _count) - 1;
            int s = id >> SH, i = id & MASK;
            if (Volatile.Read(ref _parent[s]) == null)
                lock (_gate)
                    if (_parent[s] == null)
                    {
                        _alloc[s] = new long[SZ]; _size[s] = new long[SZ]; _mt[s] = new uint[SZ]; _name[s] = new string[SZ]; _fl[s] = new byte[SZ];
                        Volatile.Write(ref _parent[s], new int[SZ]);
                    }
            _parent[s][i] = parent; _alloc[s][i] = alloc; _size[s][i] = size; _mt[s][i] = mt; _name[s][i] = name; _fl[s][i] = fl;
            return id;
        }

        public void Into(VolIndex x)
        {
            int n = _count;
            x.N = n;
            x.Parent = Flat(_parent, n); x.Alloc = Flat(_alloc, n); x.Size = Flat(_size, n); x.MTime = Flat(_mt, n); x.Name = Flat(_name, n); x.Flags = Flat(_fl, n);
        }

        static T[] Flat<T>(T[][] segs, int n)
        {
            var a = new T[n];
            for (int s = 0, done = 0; done < n; s++) { int c = Math.Min(SZ, n - done); Array.Copy(segs[s], 0, a, done, c); done += c; }
            return a;
        }
    }

    public static VolIndex Scan(string root, Job job)
    {
        var sw = Stopwatch.StartNew();
        job.Phase = "Walking " + root + (App.IsAdmin ? "" : " (relaunch as admin for MFT turbo)");
        var store = new Store();
        store.Add(-1, "", 0, 0, 0, VolIndex.USED | VolIndex.DIR);
        long errors = Run(root, job, store);
        job.Cts.Token.ThrowIfCancellationRequested();
        var idx = new VolIndex { Root = root, Engine = "walk", RootId = 0, Errors = errors };
        store.Into(idx);
        idx.Parent[0] = 0;
        job.Phase = "Building folder tree";
        idx.Build();
        idx.Seconds = sw.Elapsed.TotalSeconds;
        return idx;
    }

    static string LongPath(string p) => p.StartsWith(@"\\?\") ? p : p.StartsWith(@"\\") ? @"\\?\UNC\" + p[2..] : @"\\?\" + p;

    /// <summary>Walk root. With a store: records every node. Without: only sums into job.Bytes / job.Files.</summary>
    public static long Run(string root, Job job, Store store)
    {
        var ct = job.Cts.Token;
        var stack = new ConcurrentStack<(int id, string path)>();
        var seen = new HashSet<long>[64];
        for (int i = 0; i < seen.Length; i++) seen[i] = new HashSet<long>();
        int pending = 1, infoClass = FileIdFullDirectoryInformation;
        long errors = 0;
        stack.Push((0, root));

        void Dir((int id, string path) w, byte* buf)
        {
            using var h = CreateFileW(LongPath(w.path), FILE_LIST_DIRECTORY | SYNCHRONIZE, FILE_SHARE_ALL, IntPtr.Zero, OPEN_EXISTING, FILE_FLAG_BACKUP_SEMANTICS, IntPtr.Zero);
            if (h.IsInvalid) { Interlocked.Increment(ref errors); return; }
            string prefix = w.path.EndsWith('\\') ? w.path : w.path + "\\";
            long bAlloc = 0, bFiles = 0;
            while (true)
            {
                int cls = Volatile.Read(ref infoClass);
                int st = NtQueryDirectoryFile(h, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, out _, buf, BUF, cls, 0, IntPtr.Zero, 0);
                if (st == STATUS_NO_MORE_FILES) break;
                if ((st == STATUS_INVALID_INFO_CLASS || st == STATUS_INVALID_PARAMETER || st == STATUS_NOT_SUPPORTED) && cls != 2)
                {
                    Volatile.Write(ref infoClass, 2); // FAT/exFAT/some network shares: no FileId variant
                    continue;
                }
                if (st < 0) { Interlocked.Increment(ref errors); break; }
                int nameOff = cls == 2 ? 68 : 80;
                byte* e = buf;
                while (true)
                {
                    uint next = *(uint*)e;
                    long mtime = *(long*)(e + 24), eof = *(long*)(e + 40), alloc = *(long*)(e + 48);
                    uint attr = *(uint*)(e + 56), ea = *(uint*)(e + 64);
                    int nlen = *(int*)(e + 60) / 2;
                    long fid = cls == 2 ? 0 : *(long*)(e + 72);
                    var nm = new ReadOnlySpan<char>(e + nameOff, nlen);
                    if (!(nm is "." or ".."))
                    {
                        bool link = (attr & ATTR_REPARSE) != 0 && (ea == IO_REPARSE_TAG_MOUNT_POINT || ea == IO_REPARSE_TAG_SYMLINK);
                        uint mt = (uint)Math.Clamp(FiletimeToUnix(mtime), 0, uint.MaxValue);
                        if ((attr & ATTR_DIRECTORY) != 0)
                        {
                            if (!link)
                            {
                                string name = new(nm);
                                int id = store?.Add(w.id, name, 0, 0, mt, VolIndex.USED | VolIndex.DIR) ?? 0;
                                Interlocked.Increment(ref pending);
                                stack.Push((id, prefix + name));
                            }
                        }
                        else if (!link && FirstSighting(seen, fid))
                        {
                            bool cloud = (attr & (ATTR_OFFLINE | ATTR_RECALL_ON_DATA_ACCESS | ATTR_RECALL_ON_OPEN)) != 0;
                            store?.Add(w.id, new string(nm), alloc, eof, mt, (byte)(VolIndex.USED | (cloud ? VolIndex.CLOUD : 0)));
                            bAlloc += alloc; bFiles++;
                        }
                    }
                    if (next == 0) break;
                    e += next;
                }
            }
            Interlocked.Add(ref job.Bytes, bAlloc);
            Interlocked.Add(ref job.Files, bFiles);
        }

        int threads = Math.Clamp(Environment.ProcessorCount * 2, 4, 48);
        var pool = new Thread[threads];
        for (int t = 0; t < threads; t++)
        {
            pool[t] = new Thread(() =>
            {
                byte* buf = (byte*)NativeMemory.Alloc(BUF);
                try
                {
                    var spin = new SpinWait();
                    while (!ct.IsCancellationRequested)
                    {
                        if (stack.TryPop(out var w))
                        {
                            spin.Reset();
                            try { Dir(w, buf); } catch { Interlocked.Increment(ref errors); }
                            if (Interlocked.Decrement(ref pending) == 0) break;
                        }
                        else if (Volatile.Read(ref pending) == 0) break;
                        else spin.SpinOnce();
                    }
                }
                finally { NativeMemory.Free(buf); }
            }) { IsBackground = true };
            pool[t].Start();
        }
        foreach (var t in pool) t.Join();
        return errors;
    }

    static bool FirstSighting(HashSet<long>[] seen, long fid)
    {
        if (fid == 0) return true;
        var set = seen[(int)((ulong)fid * 11400714819323198485UL >> 58)];
        lock (set) return set.Add(fid);
    }
}
