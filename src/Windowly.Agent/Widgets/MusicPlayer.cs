using global::Windows.Media.Control;
using Windowly.Core;
using Manager = global::Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager;
using Session = global::Windows.Media.Control.GlobalSystemMediaTransportControlsSession;

namespace Windowly.Agent.Widgets;

/// <summary>What is playing right now. Cover and Color stay the same objects until the picture changes.</summary>
internal sealed record Track(string App, string Title, string Artist, bool Playing, bool CanPrevious, bool CanNext, Picture? Cover, Rgb? Color)
{
    public TimeSpan Position { get; init; }
    public TimeSpan Length { get; init; }
    public double Speed { get; init; } = 1;
    public DateTimeOffset Measured { get; init; }

    /// <summary>Share of the song played by now, 0 to 1. Players report only now and then, so this counts on.</summary>
    public double Progress
    {
        get
        {
            if (Length <= TimeSpan.Zero) return 0;
            var position = Position + (Playing ? (DateTimeOffset.UtcNow - Measured) * Speed : TimeSpan.Zero);
            return Math.Clamp(position / Length, 0, 1);
        }
    }

    public bool LooksLike(Track? other) => other is not null &&
        this == other with { Position = Position, Length = Length, Speed = Speed, Measured = Measured } && Length > TimeSpan.Zero == other.Length > TimeSpan.Zero;
}

/// <summary>
/// Follows the same media controls Windows shows on its lock screen, so it needs no Spotify login.
/// Windows calls back only when something changes. All work happens off the main thread.
/// </summary>
internal static class MusicPlayer
{
    private static Action? _changed;
    private static Manager? _manager;
    private static Session? _session;
    private static Picture? _cover;
    private static Rgb? _color;
    private static int _asked, _failures;
    private static volatile bool _coverIsOld = true;
    private static volatile Track? _latest;

    public static Track? Latest => _latest;

    /// <param name="changed">Called on another thread whenever Latest is new.</param>
    public static void Start(Action changed)
    {
        if (_changed is not null) return;
        _changed = changed;
        Ask();
    }

    public static void Stop()
    {
        if (_changed is null) return;
        _changed = null;
        Ask(); // the next round lets go of everything
    }

    public static void Toggle() => Tell(s => s.TryTogglePlayPauseAsync());
    public static void Next() => Tell(s => s.TrySkipNextAsync());
    public static void Previous() => Tell(s => s.TrySkipPreviousAsync());

    private static void Tell(Func<Session, global::Windows.Foundation.IAsyncOperation<bool>> command)
    {
        if (_session is not { } session) return;
        _ = Task.Run(async () =>
        {
            try { await command(session); }
            catch (Exception e) { Log.Write($"The music player didn't answer: {e.Message}"); }
        });
    }

    /// <summary>Reads again. Requests that arrive while reading are answered by one more round.</summary>
    private static void Ask()
    {
        if (Interlocked.Increment(ref _asked) != 1) return;
        _ = Task.Run(async () =>
        {
            int seen;
            do
            {
                seen = Volatile.Read(ref _asked);
                try
                {
                    await Read();
                    _failures = 0;
                }
                catch (Exception e)
                {
                    // A player that is just starting isn't ready yet, and one can close halfway through an
                    // answer. Look again a few times; after that, wait for Windows to report a change.
                    Follow(null);
                    _latest = null;
                    _changed?.Invoke();
                    if (++_failures <= 5) _ = Task.Delay(700).ContinueWith(_ => Ask());
                    else Log.Write($"Could not read what is playing: {e}");
                }
            }
            while (Interlocked.CompareExchange(ref _asked, 0, seen) != seen);
        });
    }

    private static async Task Read()
    {
        if (_changed is null)
        {
            Follow(null);
            if (_manager is not null)
            {
                _manager.SessionsChanged -= OnSessions;
                _manager.CurrentSessionChanged -= OnCurrent;
            }
            (_manager, _latest, _cover, _color) = (null, null, null, null);
            return;
        }
        if (_manager is null)
        {
            _manager = await Manager.RequestAsync();
            _manager.SessionsChanged += OnSessions;
            _manager.CurrentSessionChanged += OnCurrent;
        }

        // Spotify first, then any other player. Browsers mostly play videos, so they don't count as music.
        // Test runs see only the test player, so they can never press buttons in the real one.
        var sessions = _manager.GetSessions().Where(s => !AppPaths.IsIsolated || s.SourceAppUserModelId.Contains("StandIn")).ToArray();
        var session = sessions.FirstOrDefault(s => IsSpotify(s.SourceAppUserModelId)) ?? sessions.FirstOrDefault(s => !IsBrowser(s.SourceAppUserModelId));
        if (session?.SourceAppUserModelId != _session?.SourceAppUserModelId) Follow(session);
        if (_session is null)
        {
            _latest = null;
            _changed?.Invoke();
            return;
        }

        var getCover = _coverIsOld;
        _coverIsOld = false;
        var media = await _session.TryGetMediaPropertiesAsync();
        var playback = _session.GetPlaybackInfo();
        var time = _session.GetTimelineProperties();
        if (getCover) (_cover, _color) = await ReadCover(media);

        _latest = string.IsNullOrWhiteSpace(media.Title) ? null : new Track(
            _session.SourceAppUserModelId, media.Title, media.Artist,
            playback.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing,
            playback.Controls.IsPreviousEnabled, playback.Controls.IsNextEnabled, _cover, _color)
        {
            Position = time.Position - time.StartTime,
            Length = time.EndTime - time.StartTime,
            Speed = playback.PlaybackRate ?? 1,
            Measured = time.LastUpdatedTime,
        };
        _changed?.Invoke();
    }

    private static readonly string[] Browsers = ["308046B0AF4A39CB" /* Firefox */, "firefox", "chrome", "msedge", "brave", "opera", "vivaldi"];

    private static bool IsBrowser(string app) => Browsers.Any(b => app.Contains(b, StringComparison.OrdinalIgnoreCase));

    private static bool IsSpotify(string app) => app.Contains("spotify", StringComparison.OrdinalIgnoreCase);

    private static async Task<(Picture?, Rgb?)> ReadCover(GlobalSystemMediaTransportControlsSessionMediaProperties media)
    {
        if (media.Thumbnail is null) return (null, null);
        try
        {
            using var source = await media.Thumbnail.OpenReadAsync();
            using var bytes = new MemoryStream();
            await source.AsStreamForRead().CopyToAsync(bytes);
            var picture = PictureLoader.FromBytes(bytes.ToArray(), 480);
            // The same cover again, for example for the next song of an album: keep the object.
            if (_cover is not null && _cover.Pixels.AsSpan().SequenceEqual(picture.Pixels)) return (_cover, _color);
            return (picture, picture.MainColor());
        }
        catch (Exception e)
        {
            Log.Write($"Could not read the album cover: {e.Message}");
            return (null, null);
        }
    }

    private static void Follow(Session? session)
    {
        if (_session is not null)
        {
            _session.MediaPropertiesChanged -= OnMedia;
            _session.PlaybackInfoChanged -= OnPlayback;
            _session.TimelinePropertiesChanged -= OnTimeline;
        }
        _session = session;
        _coverIsOld = true;
        if (session is null) return;
        session.MediaPropertiesChanged += OnMedia;
        session.PlaybackInfoChanged += OnPlayback;
        session.TimelinePropertiesChanged += OnTimeline;
    }

    private static void OnSessions(Manager sender, SessionsChangedEventArgs e) => Ask();
    private static void OnCurrent(Manager sender, CurrentSessionChangedEventArgs e) => Ask();
    private static void OnPlayback(Session sender, PlaybackInfoChangedEventArgs e) => Ask();
    private static void OnTimeline(Session sender, TimelinePropertiesChangedEventArgs e) => Ask();
    private static void OnMedia(Session sender, MediaPropertiesChangedEventArgs e)
    {
        _coverIsOld = true;
        Ask();
    }
}
