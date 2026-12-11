using System.Buffers;
using System.Collections.Concurrent;
using System.Security.Cryptography;

namespace SpaceManager;

/// <summary>
/// Duplicate finder that reads as little as possible: the index already groups by exact byte size (free),
/// then a 64 KB head hash splits most groups, and only survivors get a full SHA-256.
/// Cloud placeholders are skipped so hashing never triggers a OneDrive download.
/// </summary>
static class Dupes
{
    const long MIN = 1 << 20;
    public static readonly ConcurrentDictionary<string, object> Results = new(StringComparer.OrdinalIgnoreCase);

    public static object Find(string path, Job job)
    {
        var idx = Scanner.Covering(path) ?? throw new InvalidOperationException("Scan this folder first");
        int root = idx.Find(path);
        var bySize = new Dictionary<long, List<int>>();
        idx.Walk(root, v =>
        {
            if (idx.IsDir(v) || idx.Size[v] < MIN || idx.Alloc[v] == 0 || (idx.Flags[v] & VolIndex.CLOUD) != 0) return;
            if (!bySize.TryGetValue(idx.Size[v], out var l)) bySize[idx.Size[v]] = l = new List<int>(2);
            l.Add(v);
        });
        var cands = bySize.Where(kv => kv.Value.Count > 1).ToList();
        job.Total = cands.Sum(c => c.Value.Count);
        job.Phase = $"Hashing {job.Total:N0} same-size files";

        var groups = new ConcurrentBag<(long size, string hash, List<int> ids)>();
        Parallel.ForEach(cands, new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = job.Cts.Token }, kv =>
        {
            foreach (var head in kv.Value.GroupBy(v => Hash(idx.PathOf(v), 64 * 1024)).Where(g => g.Key != null && g.Count() > 1))
                foreach (var full in head.GroupBy(v => Hash(idx.PathOf(v), long.MaxValue)).Where(g => g.Key != null && g.Count() > 1))
                    groups.Add((kv.Key, full.Key, full.ToList()));
            Interlocked.Add(ref job.Done, kv.Value.Count);
            Interlocked.Add(ref job.Bytes, kv.Key * kv.Value.Count);
        });

        var list = groups.OrderByDescending(g => g.size * (g.ids.Count - 1)).Take(300).Select(g => new
        {
            size = g.size, hash = g.hash[..16], count = g.ids.Count, wasted = g.size * (g.ids.Count - 1),
            files = g.ids.OrderBy(v => idx.MTime[v]).Select(v => new { path = idx.PathOf(v), mtime = idx.MTime[v] }),
        }).ToList();
        var result = new { path, at = DateTimeOffset.UtcNow.ToUnixTimeSeconds(), groups = list, wasted = list.Sum(g => g.wasted), candidates = job.Total };
        Results[path] = result;
        return result;
    }

    static string Hash(string path, long limit)
    {
        var buf = ArrayPool<byte>.Shared.Rent(1 << 20);
        try
        {
            using var fs = new FileStream(path, new FileStreamOptions { Mode = FileMode.Open, Access = FileAccess.Read, Share = FileShare.ReadWrite | FileShare.Delete, Options = FileOptions.SequentialScan, BufferSize = 0 });
            using var h = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            long left = limit;
            int n;
            while (left > 0 && (n = fs.Read(buf, 0, (int)Math.Min(buf.Length, left))) > 0) { h.AppendData(buf, 0, n); left -= n; }
            return Convert.ToHexString(h.GetHashAndReset());
        }
        catch { return null; }
        finally { ArrayPool<byte>.Shared.Return(buf); }
    }
}
