using SpotifyAdMuter.Properties;
using Timer = System.Windows.Forms.Timer;

namespace SpotifyAdMuter;

public class Context : ApplicationContext
{
    private readonly DiagnosticsForm _diagnostics = new();
    private readonly NotifyIcon _icon = new() { Icon = Resources.UnmutedIcon, Text = "Waiting for Spotify" };
    private readonly Timer _timer = new() { Interval = 100 };
    private SpotifyPlaybackMonitor? _monitor;
    private AppMuter? _audio;
    private bool _autoMuted;
    private bool _manualAdOverride;
    private bool _closing;
    private int _pending;
    private string? _lastDecision;

    public Context()
    {
        _icon.ContextMenuStrip = new ContextMenuStrip();
        _icon.ContextMenuStrip.Items.Add("Diagnostics", null, (_, _) =>
        {
            _diagnostics.Show();
            _diagnostics.BringToFront();
        });
        _icon.ContextMenuStrip.Items.Add("Exit", null, (_, _) => ExitThread());
        _icon.MouseClick += (_, e) =>
        {
            if (e.Button == MouseButtons.Left) RefreshState("manual", true);
        };
        _icon.Visible = true;
        _timer.Tick += Tick;
        _timer.Start();
    }

    private async void Tick(object? sender, EventArgs e)
    {
        if (_monitor != null)
        {
            RefreshState("poll");
            return;
        }

        _timer.Stop();
        try
        {
            // Create the dispatcher handle on the Forms thread before subscribing.
            _ = _diagnostics.Handle;
            _monitor = new SpotifyPlaybackMonitor(QueueRefresh);
            await _monitor.StartAsync();
            if (_closing) return;
            Log("SMTC ready. Playing + next=False + prev=False => ad. Poll fallback: 2s.");
            RefreshState("start");
        }
        catch (Exception ex)
        {
            Log($"SMTC unavailable: {ex.Message}");
            ResetMonitor();
        }
        finally
        {
            if (!_closing)
            {
                _timer.Interval = 2000;
                _timer.Start();
            }
        }
    }

    private void QueueRefresh(string source)
    {
        if (Interlocked.Exchange(ref _pending, 1) != 0) return;
        try
        {
            _diagnostics.BeginInvoke(() =>
            {
                Interlocked.Exchange(ref _pending, 0);
                if (!_closing) RefreshState(source);
            });
        }
        catch (InvalidOperationException) { Interlocked.Exchange(ref _pending, 0); }
    }

    private void RefreshState(string source, bool manual = false)
    {
        Playback? playback = null;
        try { playback = _monitor?.Read(); }
        catch (Exception ex)
        {
            Log($"SMTC read failed: {ex.Message}");
            ResetMonitor();
        }

        bool ad = playback?.IsAd == true;
        if (!ad) _manualAdOverride = false;
        string decision = playback?.ToString() ?? "No Spotify SMTC session => unknown";
        if (decision != _lastDecision || source != "poll")
            Log($"{source}: {decision}");
        _lastDecision = decision;

        try
        {
            if (_audio != null && !_audio.IsActive) Detach();
            if (_audio == null && (playback != null || manual))
            {
                var candidate = new AppMuter();
                if (candidate.IsActive)
                {
                    _audio = candidate;
                    Log($"Audio attached PID={candidate.ProcessId}, muted={candidate.GetMute()}.");
                }
                else
                {
                    candidate.Dispose();
                    if (manual || _icon.Text != "Waiting for Spotify audio")
                        Log("No active Spotify audio on default output.");
                }
            }
            if (_audio == null)
            {
                UpdateIcon(false, "Waiting for Spotify audio");
                return;
            }

            bool muted = _audio.GetMute();
            if (manual)
            {
                muted = ApplyMute(!muted, "Manual");
                _autoMuted = false;
                _manualAdOverride = ad;
            }
            else if (ad && !_manualAdOverride && !muted)
            {
                muted = ApplyMute(true, "Ad");
                _autoMuted = true;
            }
            else if (!ad && _autoMuted)
            {
                if (muted) muted = ApplyMute(false, "End automatic mute");
                _autoMuted = false;
            }
            UpdateIcon(muted, $"{(muted ? "Muted" : "Unmuted")} | {decision}");
        }
        catch (Exception ex)
        {
            Log($"Audio failure 0x{ex.HResult:X8}: {ex.Message}");
            Detach();
        }
    }

    private bool ApplyMute(bool mute, string reason)
    {
        _audio!.SetMute(mute);
        Log($"{reason}: PID={_audio.ProcessId} verified muted={mute}.");
        return mute;
    }

    private void Detach()
    {
        if (_audio == null) return;
        try
        {
            if (_autoMuted) ApplyMute(false, "Release session");
        }
        catch (Exception ex) { Log($"Could not restore volume: {ex.Message}"); }
        _autoMuted = false;
        _audio.Dispose();
        _audio = null;
        Log("Audio detached.");
    }

    private void ResetMonitor()
    {
        try { _monitor?.Dispose(); }
        catch (Exception ex) { Log($"SMTC cleanup: {ex.Message}"); }
        _monitor = null;
    }

    private void UpdateIcon(bool muted, string text)
    {
        text = text[..Math.Min(text.Length, 127)];
        if (_icon.Text == text) return;
        _icon.Icon = muted ? Resources.MutedIcon : Resources.UnmutedIcon;
        _icon.Text = text;
    }

    private void Log(string message) =>
        _diagnostics.AddEntry($"{DateTime.Now:HH:mm:ss.fff}  {message}");

    protected override void ExitThreadCore()
    {
        _closing = true;
        _timer.Dispose();
        ResetMonitor();
        Detach();
        _icon.Dispose();
        _diagnostics.Dispose();
        base.ExitThreadCore();
    }
}
