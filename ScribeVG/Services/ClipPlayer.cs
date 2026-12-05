using System.Windows.Threading;
using WinRtPlayer = Windows.Media.Playback.MediaPlayer;
using WpfPlayer = System.Windows.Media.MediaPlayer;

namespace ScribeVG.Services;

/// <summary>
/// Plays sentence clips with the modern Windows player (Windows.Media.Playback), and falls back
/// to WPF's MediaPlayer if that isn't available. WPF's player needs the "Windows Media Player
/// Legacy" optional feature, which newer Windows installs often lack ("Windows Media Player
/// version 10 or later is required"). Events are raised on the UI thread.
/// </summary>
public sealed class ClipPlayer : IDisposable
{
    public const string MissingMediaHelp =
        "Windows can't play audio here. In Settings > System > Optional features, add \"Media Feature Pack\" (Windows N) or \"Windows Media Player Legacy\", then restart ScribeVG.";

    private readonly Dispatcher _dispatcher;
    private WinRtPlayer? _modern;
    private bool _modernBroken;
    private WpfPlayer? _legacy;
    private string? _currentPath;
    private int _generation;

    public ClipPlayer(Dispatcher dispatcher)
    {
        _dispatcher = dispatcher;
    }

    public event EventHandler? Ended;
    public event EventHandler<string>? Failed;

    public void Play(string path)
    {
        Stop();
        _currentPath = path;
        var generation = ++_generation;
        if (!_modernBroken && TryPlayModern(path, generation)) return;
        PlayLegacy(path, generation);
    }

    public void Stop()
    {
        _generation++;
        try { _modern?.Pause(); } catch (Exception) { /* nothing was open */ }
        try { if (_modern is not null) _modern.Source = null; } catch (Exception) { /* already cleared */ }
        try { _legacy?.Stop(); } catch (Exception) { /* nothing was open */ }
    }

    /// <summary>Release the open clip so its cache file can be deleted.</summary>
    public void Close()
    {
        Stop();
        try { _legacy?.Close(); } catch (Exception) { /* nothing was open */ }
        _currentPath = null;
    }

    private bool TryPlayModern(string path, int generation)
    {
        try
        {
            if (_modern is null)
            {
                _modern = new WinRtPlayer { AutoPlay = false };
                _modern.MediaEnded += (_, _) => OnUi(() => Ended?.Invoke(this, EventArgs.Empty));
                _modern.MediaFailed += (_, e) =>
                {
                    var message = e.ErrorMessage;
                    var failedGeneration = _generation;
                    OnUi(() =>
                    {
                        if (failedGeneration != _generation || _currentPath is null) return;
                        // Media Foundation can't decode here; try WPF's player for this and later clips.
                        _modernBroken = true;
                        PlayLegacy(_currentPath, _generation, modernError: message);
                    });
                };
            }
            _modern.Source = Windows.Media.Core.MediaSource.CreateFromUri(new Uri(path, UriKind.Absolute));
            _modern.Play();
            return true;
        }
        catch (Exception)
        {
            // WinRT media isn't available (older or stripped-down Windows).
            _modernBroken = true;
            try { _modern?.Dispose(); } catch (Exception) { /* ignore */ }
            _modern = null;
            return false;
        }
    }

    private void PlayLegacy(string path, int generation, string? modernError = null)
    {
        if (generation != _generation) return;
        try
        {
            if (_legacy is null)
            {
                _legacy = new WpfPlayer();
                _legacy.MediaEnded += (_, _) => Ended?.Invoke(this, EventArgs.Empty);
                _legacy.MediaFailed += (_, e) => Failed?.Invoke(this, Describe(e.ErrorException?.Message));
            }
            _legacy.Open(new Uri(path, UriKind.Absolute));
            _legacy.Play();
        }
        catch (Exception ex)
        {
            Failed?.Invoke(this, Describe(ex.Message ?? modernError));
        }
    }

    private static string Describe(string? error) =>
        error is not null && error.Contains("Windows Media Player", StringComparison.OrdinalIgnoreCase)
            ? MissingMediaHelp
            : $"Couldn't play that clip: {error ?? "unknown error"}";

    private void OnUi(Action action)
    {
        if (_dispatcher.CheckAccess()) action();
        else _dispatcher.BeginInvoke(action);
    }

    public void Dispose()
    {
        Close();
        try { _modern?.Dispose(); } catch (Exception) { /* ignore */ }
        _modern = null;
    }
}
