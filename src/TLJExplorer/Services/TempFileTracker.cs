using System.IO;

namespace TLJExplorer.Services;

/// <summary>
/// Owns a single fixed scratch directory (<c>TLJExplorer/</c> under the OS temp folder) that extracted
/// sound/video files are written into. The directory is wiped wholesale on startup (sweeping up after
/// any prior crash) and again on exit. Also provides a size-bounded LRU cache so revisiting assets
/// avoids re-decoding/transcoding while keeping disk usage capped.
/// </summary>
public sealed class TempFileTracker
{
    public const long DefaultMaxCacheBytes = 256L * 1024 * 1024;

    private readonly object _cacheLock = new();
    private readonly Dictionary<string, LinkedListNode<CacheEntry>> _cacheMap = new(StringComparer.Ordinal);
    private readonly LinkedList<CacheEntry> _lru = new();
    private readonly long _maxCacheBytes;
    private long _currentCacheBytes;

    private sealed record CacheEntry(string Key, string Path, long SizeBytes);

    public string ScratchDirectory { get; } = Path.Combine(Path.GetTempPath(), "TLJExplorer");

    public TempFileTracker(long maxCacheBytes = DefaultMaxCacheBytes)
    {
        _maxCacheBytes = Math.Max(1024 * 1024, maxCacheBytes);
        // Sweep any leftovers from a prior crashed session, then re-create empty.
        Cleanup();
        Directory.CreateDirectory(ScratchDirectory);
    }

    /// <summary>Returns a fresh, unique file path inside the scratch dir with the given extension (leading dot).</summary>
    public string CreateTempFile(string extension)
    {
        Directory.CreateDirectory(ScratchDirectory);
        return Path.Combine(ScratchDirectory, $"{Guid.NewGuid():N}{extension}");
    }

    /// <summary>Creates and returns a fresh, unique subdirectory inside the scratch dir.</summary>
    public string CreateTempDirectory()
    {
        string path = Path.Combine(ScratchDirectory, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    /// <summary>
    /// Looks up a previously cached scratch file by <paramref name="cacheKey"/>. If present on disk,
    /// promotes it in the LRU and returns <see langword="true"/>.
    /// </summary>
    public bool TryGetCachedFile(string cacheKey, out string path)
    {
        lock (_cacheLock)
        {
            if (_cacheMap.TryGetValue(cacheKey, out LinkedListNode<CacheEntry>? node))
            {
                if (File.Exists(node.Value.Path))
                {
                    _lru.Remove(node);
                    _lru.AddFirst(node);
                    path = node.Value.Path;
                    return true;
                }

                _lru.Remove(node);
                _cacheMap.Remove(cacheKey);
                _currentCacheBytes = Math.Max(0, _currentCacheBytes - node.Value.SizeBytes);
            }
        }

        path = string.Empty;
        return false;
    }

    /// <summary>
    /// Registers a populated temp file under <paramref name="cacheKey"/> and evicts the least-recently-used
    /// entries until total cached bytes are within budget.
    /// </summary>
    public void RegisterCachedFile(string cacheKey, string path)
    {
        long size = 0;
        try
        {
            if (File.Exists(path))
                size = new FileInfo(path).Length;
        }
        catch (IOException)
        {
        }

        lock (_cacheLock)
        {
            if (_cacheMap.TryGetValue(cacheKey, out LinkedListNode<CacheEntry>? existing))
            {
                _lru.Remove(existing);
                _cacheMap.Remove(cacheKey);
                _currentCacheBytes = Math.Max(0, _currentCacheBytes - existing.Value.SizeBytes);
                if (!string.Equals(existing.Value.Path, path, StringComparison.OrdinalIgnoreCase))
                    TryDeleteFile(existing.Value.Path);
            }

            var entry = new CacheEntry(cacheKey, path, size);
            var node = _lru.AddFirst(entry);
            _cacheMap[cacheKey] = node;
            _currentCacheBytes += size;

            // Keep at least the most recent entry even if a single video exceeds the cap.
            while (_currentCacheBytes > _maxCacheBytes && _lru.Count > 1)
            {
                LinkedListNode<CacheEntry>? tail = _lru.Last;
                if (tail is null)
                    break;

                _lru.RemoveLast();
                _cacheMap.Remove(tail.Value.Key);
                _currentCacheBytes = Math.Max(0, _currentCacheBytes - tail.Value.SizeBytes);
                TryDeleteFile(tail.Value.Path);
            }
        }
    }

    /// <summary>Best-effort deletion of a single scratch file (e.g. after cancellation or failure).</summary>
    public static void TryDeleteFile(string? path)
    {
        if (string.IsNullOrEmpty(path))
            return;
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    /// <summary>Deletes the entire scratch directory and everything in it. Best-effort; individual failures are swallowed.</summary>
    public void Cleanup()
    {
        lock (_cacheLock)
        {
            _cacheMap.Clear();
            _lru.Clear();
            _currentCacheBytes = 0;
        }

        try
        {
            if (Directory.Exists(ScratchDirectory))
                Directory.Delete(ScratchDirectory, recursive: true);
        }
        catch (IOException)
        {
            // A file might still be locked (e.g. LibVLC holding a WAV open). The OS temp folder
            // gets swept eventually, and startup will retry.
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
