using Avalonia.Threading;
using LibVLCSharp.Shared;

namespace TLJExplorer.Services;

/// <summary>
/// Thin wrapper around a LibVLCSharp <see cref="MediaPlayer"/> shaped to match the WPF
/// <c>System.Windows.Media.MediaPlayer</c>/<c>MediaElement</c> API the app used to call directly, so the
/// sound and video panel call sites need only a mechanical rename. Used headless (no attached
/// <c>VideoView</c>) for the sound panel; the video panel additionally attaches <see cref="NativePlayer"/>
/// to a <c>LibVLCSharp.Avalonia.VideoView</c>.
/// </summary>
/// <remarks>
/// LibVLC's native events fire on its own callback threads, not the UI thread. <see cref="MediaOpened"/>
/// and <see cref="MediaEnded"/> are re-posted onto <see cref="Dispatcher.UIThread"/> here so callers can
/// touch UI state directly. All transport commands (<see cref="Open"/>, <see cref="Play"/>,
/// <see cref="Pause"/>, <see cref="Stop"/>, <see cref="Close"/>, <see cref="CloseAsync"/>) are serialized
/// through a single ordered queue so an off-thread <see cref="CloseAsync"/> can never race with a
/// subsequent <see cref="Open"/>/<see cref="Play"/>.
/// </remarks>
public sealed class LibVlcMediaPlayer : IDisposable
{
    private readonly object _queueLock = new();
    private Task _tail = Task.CompletedTask;
    private long _generation;
    private bool _disposed;

    public MediaPlayer NativePlayer { get; }

    /// <summary>Fires once the media's duration becomes known -- the closest LibVLC analog of WPF
    /// MediaPlayer's <c>MediaOpened</c>, which callers typically use to read <see cref="Duration"/>.</summary>
    public event EventHandler? MediaOpened;

    /// <summary>Fires when playback reaches the end of the media.</summary>
    public event EventHandler? MediaEnded;

    public LibVlcMediaPlayer()
    {
        NativePlayer = new MediaPlayer(LibVlcRuntime.Shared);
        NativePlayer.LengthChanged += (_, _) => Dispatcher.UIThread.Post(() => MediaOpened?.Invoke(this, EventArgs.Empty));
        NativePlayer.EndReached += (_, _) => Dispatcher.UIThread.Post(() => MediaEnded?.Invoke(this, EventArgs.Empty));
    }

    private void Enqueue(Action action)
    {
        lock (_queueLock)
        {
            if (_disposed)
                return;

            _tail = _tail.ContinueWith(
                _ =>
                {
                    if (!_disposed)
                        action();
                },
                CancellationToken.None,
                TaskContinuationOptions.None,
                TaskScheduler.Default);
        }
    }

    /// <summary>Attaches <paramref name="path"/> as the current media without starting playback (mirrors
    /// WPF MediaPlayer's <c>Open</c>).</summary>
    public void Open(string path)
    {
        Interlocked.Increment(ref _generation);
        Enqueue(() =>
        {
            using var media = new Media(LibVlcRuntime.Shared, path);
            NativePlayer.Media = media;
        });
    }

    public void Play() => Enqueue(() => NativePlayer.Play());

    public void Pause() => Enqueue(() => NativePlayer.Pause());

    public void Stop()
    {
        Interlocked.Increment(ref _generation);
        Enqueue(() => NativePlayer.Stop());
    }

    /// <summary>Detaches the current media synchronously (mirrors WPF MediaPlayer/MediaElement's <c>Close</c>).</summary>
    public void Close()
    {
        Interlocked.Increment(ref _generation);
        Task pending;
        lock (_queueLock)
        {
            if (_disposed)
                return;

            pending = _tail = _tail.ContinueWith(
                _ =>
                {
                    if (!_disposed)
                    {
                        NativePlayer.Stop();
                        NativePlayer.Media = null;
                    }
                },
                CancellationToken.None,
                TaskContinuationOptions.None,
                TaskScheduler.Default);
        }

        pending.GetAwaiter().GetResult();
    }

    /// <summary>
    /// Non-blocking variant of <see cref="Close"/> that runs on the serialized command queue. If a newer
    /// <see cref="Open"/> is queued before this executes, the stale close is skipped automatically.
    /// </summary>
    public void CloseAsync()
    {
        long gen = Interlocked.Increment(ref _generation);
        Enqueue(() =>
        {
            if (Volatile.Read(ref _generation) != gen)
                return;

            NativePlayer.Stop();
            NativePlayer.Media = null;
        });
    }

    public bool HasDurationTimeSpan => NativePlayer.Length >= 0;

    /// <summary>Media duration, or <see langword="null"/> if not yet known (mirrors WPF's
    /// <c>NaturalDuration.HasTimeSpan</c> / <c>NaturalDuration.TimeSpan</c> pair).</summary>
    public TimeSpan? Duration => NativePlayer.Length >= 0 ? TimeSpan.FromMilliseconds(NativePlayer.Length) : null;

    public TimeSpan Position
    {
        get => TimeSpan.FromMilliseconds(Math.Max(0, NativePlayer.Time));
        set => Enqueue(() => NativePlayer.Time = (long)value.TotalMilliseconds);
    }

    public void Dispose()
    {
        Task tail;
        lock (_queueLock)
        {
            if (_disposed)
                return;
            _disposed = true;
            tail = _tail;
        }

        try { tail.Wait(TimeSpan.FromSeconds(1)); }
        catch { }

        NativePlayer.Dispose();
    }
}
