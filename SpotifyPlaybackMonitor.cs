using Windows.Media.Control;
using Session = Windows.Media.Control.GlobalSystemMediaTransportControlsSession;
using Manager = Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager;
using Status = Windows.Media.Control.GlobalSystemMediaTransportControlsSessionPlaybackStatus;

namespace SpotifyAdMuter;

internal readonly record struct Playback(string Source, Status StatusCode, bool Next, bool Previous)
{
    public bool IsAd => StatusCode == Status.Playing && !Next && !Previous;

    public override string ToString() =>
        $"SMTC {Source} status={StatusCode} next={Next} prev={Previous} => " +
        (IsAd ? "ad" : StatusCode == Status.Playing ? "content" : "not playing");
}

internal sealed class SpotifyPlaybackMonitor(Action<string> notify) : IDisposable
{
    private Manager? _manager;
    private Session? _session;
    private bool _disposed;

    public async Task StartAsync()
    {
        var manager = await Manager.RequestAsync();
        if (_disposed) return;
        _manager = manager;
        manager.SessionsChanged += SessionsChanged;
    }

    private void SessionsChanged(Manager sender, SessionsChangedEventArgs args) => notify("sessions");
    private void PlaybackChanged(Session sender, PlaybackInfoChangedEventArgs args) => notify("playback");
    private void MediaChanged(Session sender, MediaPropertiesChangedEventArgs args) => notify("media");

    private void Bind(Session? session)
    {
        if (ReferenceEquals(_session, session)) return;
        if (_session != null)
        {
            _session.PlaybackInfoChanged -= PlaybackChanged;
            _session.MediaPropertiesChanged -= MediaChanged;
        }
        _session = session;
        if (session != null)
        {
            session.PlaybackInfoChanged += PlaybackChanged;
            session.MediaPropertiesChanged += MediaChanged;
        }
    }

    public Playback? Read()
    {
        Session? selected = null;
        Playback? result = null;
        if (_manager == null) return null;
        foreach (var session in _manager.GetSessions())
        {
            string id = session.SourceAppUserModelId;
            if (!id.Equals("Spotify.exe", StringComparison.OrdinalIgnoreCase) &&
                !id.StartsWith("SpotifyAB.SpotifyMusic_", StringComparison.OrdinalIgnoreCase))
                continue;

            var info = session.GetPlaybackInfo();
            if (info?.Controls is not { } controls) continue;
            selected = session;
            result = new Playback(id, info.PlaybackStatus, controls.IsNextEnabled, controls.IsPreviousEnabled);
            if (info.PlaybackStatus == Status.Playing) break;
        }
        Bind(selected);
        return result;
    }

    public void Dispose()
    {
        _disposed = true;
        if (_manager != null) _manager.SessionsChanged -= SessionsChanged;
        Bind(null);
    }
}
