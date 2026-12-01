namespace PhoneBox.Agent;

/// <summary>
/// The Spectrum bars capture off Windows: on macOS 14.2 or later a Core Audio tap of everything the Mac plays
/// (<see cref="MacAudioTap"/>), the same ring, analysis and frame rate as the Windows loopback. Linux has none.
/// macOS asks for "System Audio Recording" the first time; until it is allowed the tap delivers silence.
/// </summary>
public sealed partial class SpectrumAnalyzer
{
    private readonly Lock _gate = new();
    private readonly float[] _ring = new float[FftSize * 2];
    private readonly float[] _last = new float[FftSize];
    private int _ringPos;
    private long _lastAudio, _lastSound, _startedAt;
    private int _ticking, _tickCount;
    private MacAudioTap? _tap;
    private string? _outputUid; // the default output when capture started, to follow a change like Windows does
    private System.Threading.Timer? _timer;
    private int _sampleRate = 48000;
    private bool _failing, _silenceHinted;

    /// <summary>A tap that hears nothing but zeros this long is most likely not allowed yet (System Audio Recording).</summary>
    private const long SilenceHintMs = 20_000;

    private bool Running { get { lock (_gate) return _tap is not null; } }

    private void Start()
    {
        if (!OperatingSystem.IsMacOS())
        {
            Log.LogDebug("spectrum: capturing the output device needs Windows or macOS");
            return;
        }
        lock (_gate)
        {
            if (_tap is not null) return;
            try
            {
                var tap = MacAudioTap.Start(OnSamples);
                _tap = tap;
                _sampleRate = (int)Math.Round(tap.SampleRate);
                _outputUid = MacAudioTap.DefaultOutputUid();
                _startedAt = _lastSound = Now;
                _timer = new System.Threading.Timer(_ => Tick(), null, 0, 1000 / Fps);
                _failing = false;
                Log.LogInformation("spectrum: system audio tap started ({Rate} Hz, {Ch} ch)", tap.SampleRate, tap.Channels);
            }
            catch (Exception ex)
            {
                // a panel asks every second while the widget shows: warn once, then quietly until capture works
                if (!_failing) Log.LogWarning("spectrum: cannot tap the Mac's audio: {Msg}", ex.Message);
                else Log.LogDebug("spectrum: cannot tap the Mac's audio: {Msg}", ex.Message);
                _failing = true;
            }
        }
    }

    private void Stop(string why = "no visualizer on screen")
    {
        MacAudioTap? tap;
        lock (_gate)
        {
            tap = _tap;
            _tap = null;
            _timer?.Dispose();
            _timer = null;
        }
        if (tap is null) return;
        try { tap.Dispose(); } catch (Exception ex) { Log.LogDebug("spectrum: {Msg}", ex.Message); }
        _frame = null;
        Log.LogInformation("spectrum: system audio tap stopped ({Why})", why);
    }

    /// <summary>Mono samples from the tap's IO thread, into the ring.</summary>
    private void OnSamples(float[] mono, int count)
    {
        if (count <= 0) return;
        var loud = false;
        lock (_ring)
        {
            for (var i = 0; i < count; i++)
            {
                var v = mono[i];
                if (v != 0) loud = true;
                _ring[_ringPos] = float.IsFinite(v) ? v : 0;
                _ringPos = (_ringPos + 1) % _ring.Length;
            }
        }
        var now = Now;
        Interlocked.Exchange(ref _lastAudio, now);
        if (loud) Interlocked.Exchange(ref _lastSound, now);
    }

    private void Tick()
    {
        if (Interlocked.Exchange(ref _ticking, 1) == 1) return;
        try
        {
            var everySecond = ++_tickCount % Fps == 0;
            if (Now >= Interlocked.Read(ref _wantedUntil) || (everySecond && !Shown())) { Stop(); return; }
            // the tap's aggregate device is clocked by the output it started on: follow the user to a new one
            if (everySecond && MacAudioTap.DefaultOutputUid() is { } uid && uid != _outputUid) { Stop("default output changed"); Start(); return; }
            if (everySecond && !_silenceHinted && Now - Interlocked.Read(ref _lastSound) > SilenceHintMs
                && Now - Interlocked.Read(ref _startedAt) > SilenceHintMs)
            {
                _silenceHinted = true;
                Log.LogInformation("spectrum: the system audio tap hears only silence. If music is playing, allow PhoneBoxAgent in "
                    + "System Settings › Privacy & Security › Screen & System Audio Recording › System Audio Recording Only, then restart the agent");
            }
            if (Now - Interlocked.Read(ref _lastAudio) > 250) { _frame = new int[Bands]; return; }
            lock (_ring)
            {
                var start = (_ringPos - FftSize + _ring.Length) % _ring.Length;
                for (var i = 0; i < FftSize; i++) _last[i] = _ring[(start + i) % _ring.Length];
            }
            _frame = Analyze(_last, _sampleRate);
        }
        catch (Exception ex) { Log.LogDebug("spectrum: {Msg}", ex.Message); }
        finally { Interlocked.Exchange(ref _ticking, 0); }
    }

    public void Dispose() => Stop("agent stopping");
}
