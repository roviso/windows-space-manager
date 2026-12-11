namespace SpaceManager;

/// <summary>
/// Flat, array-of-fields file tree. Built once by either engine, then every folder query is an O(children) lookup:
/// no re-scan when you drill down. Sizes are allocated bytes (size on disk) unless noted.
/// </summary>
sealed class VolIndex
{
    public const byte USED = 1, DIR = 2, GONE = 4, CLOUD = 8;

    public string Root;        // "C:\" (MFT, whole volume) or the folder that was walked
    public string Engine;      // "mft" | "walk"
    public int N, RootId;
    public int[] Parent;
    public long[] Alloc, Size;
    public uint[] MTime;       // unix seconds
    public string[] Name;
    public byte[] Flags;

    public long[] TAlloc, TSize;
    public int[] TFiles, ChildStart, Children;
    public long Files, Dirs, Errors;
    public double Seconds;
    public DateTime At = DateTime.UtcNow;

    public bool IsDir(int i) => (Flags[i] & DIR) != 0;
    public bool Alive(int i) => (Flags[i] & (USED | GONE)) == USED;

    /// <summary>CSR child lists + bottom-up totals. BFS from the root makes the tree order explicit, so parent ids can be in any order (MFT).</summary>
    public void Build()
    {
        var start = new int[N + 1];
        for (int i = 0; i < N; i++)
        {
            int p = Parent[i];
            if (i != RootId && (Flags[i] & USED) != 0 && (uint)p < (uint)N && p != i && (Flags[p] & DIR) != 0) start[p + 1]++;
        }
        for (int i = 0; i < N; i++) start[i + 1] += start[i];
        var kids = new int[start[N]];
        var pos = (int[])start.Clone();
        for (int i = 0; i < N; i++)
        {
            int p = Parent[i];
            if (i != RootId && (Flags[i] & USED) != 0 && (uint)p < (uint)N && p != i && (Flags[p] & DIR) != 0) kids[pos[p]++] = i;
        }
        ChildStart = start; Children = kids;

        var order = new int[N];
        int head = 0, tail = 0;
        order[tail++] = RootId;
        while (head < tail)
        {
            int v = order[head++];
            for (int k = start[v]; k < start[v + 1]; k++) order[tail++] = kids[k];
        }
        TAlloc = new long[N]; TSize = new long[N]; TFiles = new int[N];
        long files = 0, dirs = 0;
        for (int k = tail - 1; k >= 0; k--)
        {
            int v = order[k];
            TAlloc[v] += Alloc[v]; TSize[v] += Size[v];
            if ((Flags[v] & DIR) == 0) { TFiles[v]++; files++; } else dirs++;
            if (v != RootId) { int p = Parent[v]; TAlloc[p] += TAlloc[v]; TSize[p] += TSize[v]; TFiles[p] += TFiles[v]; }
        }
        Files = files; Dirs = dirs;
    }

    public string PathOf(int id)
    {
        if (id == RootId) return Root;
        var parts = new List<string>();
        for (int v = id, guard = 0; v != RootId && guard < 4096; v = Parent[v], guard++) parts.Add(Name[v]);
        parts.Reverse();
        return Root.TrimEnd('\\') + "\\" + string.Join('\\', parts);
    }

    public bool Covers(string path) =>
        path.Equals(Root, StringComparison.OrdinalIgnoreCase) ||
        path.StartsWith(Root.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase);

    public int Find(string path)
    {
        if (!Covers(path)) return -1;
        if (path.TrimEnd('\\').Equals(Root.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)) return RootId;
        int cur = RootId;
        foreach (var seg in path.Substring(Root.TrimEnd('\\').Length + 1).Split('\\', StringSplitOptions.RemoveEmptyEntries))
        {
            int next = -1;
            for (int k = ChildStart[cur]; k < ChildStart[cur + 1]; k++)
            {
                int c = Children[k];
                if (Alive(c) && string.Equals(Name[c], seg, StringComparison.OrdinalIgnoreCase)) { next = c; break; }
            }
            if (next < 0) return -1;
            cur = next;
        }
        return cur;
    }

    public IEnumerable<int> Kids(int id)
    {
        for (int k = ChildStart[id]; k < ChildStart[id + 1]; k++) if (Alive(Children[k])) yield return Children[k];
    }

    /// <summary>Remove a subtree after delete: subtract its totals from every ancestor. O(depth).</summary>
    public void Remove(int id)
    {
        long a = TAlloc[id], s = TSize[id]; int f = TFiles[id];
        Flags[id] |= GONE;
        for (int v = id; v != RootId;) { v = Parent[v]; TAlloc[v] -= a; TSize[v] -= s; TFiles[v] -= f; }
        Files -= f;
    }

    /// <summary>Apply a size/file-count change to a node and every ancestor.</summary>
    public void Adjust(int id, long dAlloc, int dFiles)
    {
        for (int v = id; ; v = Parent[v])
        {
            TAlloc[v] += dAlloc; TSize[v] += dAlloc; TFiles[v] += dFiles;
            if (v == RootId) break;
        }
        Files += dFiles;
    }

    /// <summary>Depth-first pass over all live descendants.</summary>
    public void Walk(int id, Action<int> visit)
    {
        var stack = new Stack<int>();
        stack.Push(id);
        while (stack.Count > 0)
        {
            int v = stack.Pop();
            visit(v);
            for (int k = ChildStart[v]; k < ChildStart[v + 1]; k++) if (Alive(Children[k])) stack.Push(Children[k]);
        }
    }

    // ------------------------------------------------------------------ insights

    static readonly string[] AgeLabels = { "Under 30 days", "30 – 90 days", "90 – 180 days", "6 – 12 months", "1 – 2 years", "Over 2 years" };
    static readonly HashSet<string> BloatNames = new(StringComparer.OrdinalIgnoreCase)
        { "node_modules", ".venv", "venv", "__pycache__", ".next", ".nuxt", ".gradle", ".terraform", ".tox", ".pytest_cache", ".mypy_cache", ".parcel-cache", ".turbo", ".angular" };

    public object Insights(int id, long minFile = 50L << 20)
    {
        var top = new PriorityQueue<int, long>();
        var types = new Dictionary<string, long[]>(StringComparer.OrdinalIgnoreCase);
        var typeLookup = types.GetAlternateLookup<ReadOnlySpan<char>>();
        var ages = new long[6, 2];
        var bloat = new List<int>();
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();

        var stack = new Stack<(int v, bool inBloat)>();
        stack.Push((id, false));
        while (stack.Count > 0)
        {
            var (v, inBloat) = stack.Pop();
            bool isB = inBloat;
            if (IsDir(v))
            {
                if (!inBloat && v != id && IsBloat(v)) { bloat.Add(v); isB = true; }
                for (int k = ChildStart[v]; k < ChildStart[v + 1]; k++) if (Alive(Children[k])) stack.Push((Children[k], isB));
                continue;
            }
            long a = Alloc[v];
            if (a >= minFile)
            {
                if (top.Count < 500) top.Enqueue(v, a);
                else if (a > Alloc[top.Peek()]) { top.Dequeue(); top.Enqueue(v, a); }
            }
            var name = Name[v].AsSpan();
            int dot = name.LastIndexOf('.');
            var ext = dot > 0 && name.Length - dot - 1 is > 0 and <= 12 ? name[(dot + 1)..] : "(none)".AsSpan();
            if (!typeLookup.TryGetValue(ext, out var rec)) { rec = new long[2]; types[ext.ToString().ToLowerInvariant()] = rec; }
            rec[0] += a; rec[1]++;
            double days = Math.Max(0, now - MTime[v]) / 86400.0;
            int b = days < 30 ? 0 : days < 90 ? 1 : days < 180 ? 2 : days < 365 ? 3 : days < 730 ? 4 : 5;
            ages[b, 0] += a; ages[b, 1]++;
        }

        var topList = new List<int>();
        while (top.Count > 0) topList.Add(top.Dequeue());
        topList.Reverse();
        return new
        {
            path = PathOf(id),
            topFiles = topList.Select(FileObj),
            types = types.OrderByDescending(kv => kv.Value[0]).Take(60).Select(kv => new { ext = kv.Key, size = kv.Value[0], files = kv.Value[1] }),
            ages = Enumerable.Range(0, 6).Select(i => new { bucket = i, label = AgeLabels[i], size = ages[i, 0], files = ages[i, 1] }),
            devBloat = bloat.Where(v => TAlloc[v] >= 1 << 20).OrderByDescending(v => TAlloc[v]).Take(200)
                .Select(v => new { path = PathOf(v), name = Name[v], size = TAlloc[v], files = TFiles[v], mtime = MTime[v] }),
        };
    }

    bool IsBloat(int v)
    {
        var n = Name[v];
        if (BloatNames.Contains(n)) return true;
        // Rust target/, .NET bin+obj: only when a project file sits next to them
        if (n.Equals("target", StringComparison.OrdinalIgnoreCase)) return SiblingHas(v, s => s.Equals("Cargo.toml", StringComparison.OrdinalIgnoreCase));
        if (n.Equals("obj", StringComparison.OrdinalIgnoreCase) || n.Equals("bin", StringComparison.OrdinalIgnoreCase))
            return SiblingHas(v, s => s.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase) || s.EndsWith(".fsproj", StringComparison.OrdinalIgnoreCase) || s.EndsWith(".vbproj", StringComparison.OrdinalIgnoreCase));
        return false;
    }

    bool SiblingHas(int v, Func<string, bool> pred)
    {
        int p = Parent[v];
        for (int k = ChildStart[p]; k < ChildStart[p + 1]; k++) if (pred(Name[Children[k]])) return true;
        return false;
    }

    public object FileObj(int v) => new { path = PathOf(v), name = Name[v], size = Alloc[v], logical = Size[v], mtime = MTime[v], cloud = (Flags[v] & CLOUD) != 0 };

    public object Meta() => new { root = Root, engine = Engine, files = Files, dirs = Dirs, errors = Errors, seconds = Math.Round(Seconds, 3), at = new DateTimeOffset(At).ToUnixTimeSeconds(), total = TAlloc[RootId] };
}
