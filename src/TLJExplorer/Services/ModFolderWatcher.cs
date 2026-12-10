using System.Collections.Concurrent;
using System.IO;
using Avalonia.Threading;
using TLJExplorer.Core.FileSystem;

namespace TLJExplorer.Services;

/// <summary>Fired when a mod file appears, changes, or disappears under one of the watched mod folders.</summary>
/// <param name="Node">The affected VFS node; <see cref="FsNode.ModPath"/> has been updated already.</param>
/// <param name="Kind">What happened to the mod file.</param>
public sealed record ModChangeNotification(FsNode Node, ModChangeKind Kind);

public enum ModChangeKind { Added, Updated, Removed }

/// <summary>
/// Watches the loaded install and optional external mods folder and updates the corresponding
/// <see cref="FsNode.ModPath"/> when mod files are added, changed, or removed at runtime. Events are
/// debounced per target node so multi-write saves from external tools coalesce into a single UI refresh.
/// </summary>
public sealed class ModFolderWatcher : IDisposable
{
    private static readonly TimeSpan DebounceDelay = TimeSpan.FromMilliseconds(150);

    private readonly VirtualFileSystem _vfs;
    private readonly Dispatcher _dispatcher;
    private readonly Action<ModChangeNotification> _onChange;
    private readonly List<FileSystemWatcher> _watchers = [];
    private readonly Dictionary<string, FsNode> _byAbsolutePath = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, FsNode?> _uniqueExternalByName = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<FsNode, (Timer Timer, string Path, ModChangeKind Kind)> _pending = new();
    private bool _disposed;

    public ModFolderWatcher(VirtualFileSystem vfs, Dispatcher dispatcher, Action<ModChangeNotification> onChange)
    {
        _vfs = vfs;
        _dispatcher = dispatcher;
        _onChange = onChange;

        IndexExistingMods(_vfs.Root);
        AttachWatchers();
    }

    /// <summary>
    /// Walks the VFS once and records every archived file's expected mod paths (exact name + all
    /// <see cref="VirtualFileSystem.SwapArchiveToModCandidates"/> swaps) for both in-install <c>xarc/</c>
    /// and <see cref="VirtualFileSystem.ExternalModsDir"/>.
    /// </summary>
    private void IndexExistingMods(FsNode node)
    {
        string installRoot = Path.GetFullPath(_vfs.BaseDir).TrimEnd('\\', '/');
        string? externalRoot = string.IsNullOrEmpty(_vfs.ExternalModsDir)
            ? null
            : Path.GetFullPath(_vfs.ExternalModsDir).TrimEnd('\\', '/');

        IndexNodeRecursive(node, installRoot, externalRoot);
    }

    private void IndexNodeRecursive(FsNode node, string installRoot, string? externalRoot)
    {
        foreach (FsNode child in node.Children)
        {
            if ((child.NodeType & FsNodeType.File) != 0 && (child.NodeType & FsNodeType.InArchive) != 0 &&
                !string.IsNullOrEmpty(child.ArchivePath))
            {
                string? archiveDir = Path.GetDirectoryName(child.ArchivePath);
                if (!string.IsNullOrEmpty(archiveDir))
                {
                    string modDir = Path.Combine(archiveDir, "xarc");
                    RegisterCandidates(modDir, child);

                    if (externalRoot is not null)
                    {
                        string? rel = TryGetRelativePath(installRoot, archiveDir);
                        if (rel is not null)
                        {
                            string extModDir = Path.Combine(externalRoot, rel, "xarc");
                            RegisterCandidates(extModDir, child);
                        }

                        RegisterUniqueExternalName(child.Name, child);
                        foreach (string swapped in VirtualFileSystem.SwapArchiveToModCandidates(child.Name))
                            RegisterUniqueExternalName(swapped, child);
                    }
                }
            }

            if ((child.NodeType & FsNodeType.Directory) != 0)
                IndexNodeRecursive(child, installRoot, externalRoot);
        }
    }

    private void RegisterCandidates(string modDir, FsNode target)
    {
        _byAbsolutePath.TryAdd(Path.Combine(modDir, target.Name), target);
        foreach (string swapped in VirtualFileSystem.SwapArchiveToModCandidates(target.Name))
            _byAbsolutePath.TryAdd(Path.Combine(modDir, swapped), target);
    }

    private void RegisterUniqueExternalName(string fileName, FsNode target)
    {
        if (!_uniqueExternalByName.TryGetValue(fileName, out FsNode? existing))
            _uniqueExternalByName[fileName] = target;
        else if (!ReferenceEquals(existing, target))
            _uniqueExternalByName[fileName] = null; // Ambiguous across archives.
    }

    private static string? TryGetRelativePath(string root, string subPath)
    {
        string full = Path.GetFullPath(subPath).TrimEnd('\\', '/');
        if (full.Equals(root, StringComparison.OrdinalIgnoreCase))
            return string.Empty;

        string withSep = root + Path.DirectorySeparatorChar;
        return full.StartsWith(withSep, StringComparison.OrdinalIgnoreCase)
            ? full[withSep.Length..]
            : null;
    }

    private void AttachWatchers()
    {
        TryWatchTree(_vfs.BaseDir);

        if (!string.IsNullOrEmpty(_vfs.ExternalModsDir) && Directory.Exists(_vfs.ExternalModsDir))
            TryWatchTree(_vfs.ExternalModsDir);
    }

    private void TryWatchTree(string rootDir)
    {
        if (string.IsNullOrEmpty(rootDir) || !Directory.Exists(rootDir))
            return;

        try
        {
            var w = new FileSystemWatcher(rootDir)
            {
                IncludeSubdirectories = true,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size,
                EnableRaisingEvents = true,
            };
            w.Created += (_, e) => OnFsEvent(e.FullPath, ModChangeKind.Added);
            w.Changed += (_, e) => OnFsEvent(e.FullPath, ModChangeKind.Updated);
            w.Deleted += (_, e) => OnFsEvent(e.FullPath, ModChangeKind.Removed);
            w.Renamed += (_, e) =>
            {
                OnFsEvent(e.OldFullPath, ModChangeKind.Removed);
                OnFsEvent(e.FullPath, ModChangeKind.Added);
            };
            _watchers.Add(w);
        }
        catch
        {
            // Some directories (network shares, permission-limited paths) can't be watched.
        }
    }

    private FsNode? ResolveNode(string fullPath)
    {
        if (_byAbsolutePath.TryGetValue(fullPath, out FsNode? exact))
            return exact;

        if (!string.IsNullOrEmpty(_vfs.ExternalModsDir))
        {
            string extRoot = Path.GetFullPath(_vfs.ExternalModsDir).TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
            if (Path.GetFullPath(fullPath).StartsWith(extRoot, StringComparison.OrdinalIgnoreCase))
            {
                string fileName = Path.GetFileName(fullPath);
                if (_uniqueExternalByName.TryGetValue(fileName, out FsNode? unique))
                    return unique;
            }
        }

        return null;
    }

    private void OnFsEvent(string path, ModChangeKind kind)
    {
        if (_disposed)
            return;

        FsNode? node = ResolveNode(path);
        if (node is null)
            return;

        _pending.AddOrUpdate(
            node,
            n =>
            {
                var timer = new Timer(_ => FlushDebounced(n), null, DebounceDelay, Timeout.InfiniteTimeSpan);
                return (timer, path, kind);
            },
            (_, existing) =>
            {
                try { existing.Timer.Change(DebounceDelay, Timeout.InfiniteTimeSpan); }
                catch (ObjectDisposedException) { }
                return (existing.Timer, path, kind);
            });
    }

    private void FlushDebounced(FsNode node)
    {
        if (_disposed || !_pending.TryRemove(node, out var entry))
            return;

        try { entry.Timer.Dispose(); }
        catch { }

        _dispatcher.Post(() =>
        {
            if (_disposed)
                return;

            node.ModPath = entry.Kind == ModChangeKind.Removed ? null : entry.Path;
            _onChange(new ModChangeNotification(node, entry.Kind));
        });
    }

    public void Dispose()
    {
        _disposed = true;

        foreach (var entry in _pending.Values)
        {
            try { entry.Timer.Dispose(); }
            catch { }
        }
        _pending.Clear();

        foreach (FileSystemWatcher w in _watchers)
        {
            try { w.EnableRaisingEvents = false; w.Dispose(); }
            catch { /* best effort on shutdown */ }
        }
        _watchers.Clear();
    }
}
