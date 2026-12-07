using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace WalkieTalkie;

static class AudioFormat
{
    /// <summary>16 kHz, 16-bit mono — clear voice, ~256 kbit/s while talking (nothing on a LAN).</summary>
    public static readonly WaveFormat Pcm = new(16000, 16, 1);
    public static readonly WaveFormat Float = WaveFormat.CreateIeeeFloatWaveFormat(16000, 1);
    public const int FrameBytes = 640; // 20 ms
}

/// <summary>Records the microphone while push-to-talk is held and emits 20 ms frames.</summary>
public sealed class Recorder
{
    WaveInEvent? waveIn;
    readonly byte[] pending = new byte[AudioFormat.FrameBytes];
    int pendingLen;

    public float Gain { get; set; } = 1f;
    public event Action<byte[]>? Frame;
    public bool IsRecording => waveIn != null;

    public bool Start(int device)
    {
        if (waveIn != null) return true;
        pendingLen = 0;
        var w = new WaveInEvent
        {
            DeviceNumber = device,
            WaveFormat = AudioFormat.Pcm,
            BufferMilliseconds = 20,
            NumberOfBuffers = 4,
        };
        try
        {
            w.DataAvailable += OnData;
            w.RecordingStopped += (s, _) => ((IDisposable)s!).Dispose();
            w.StartRecording();
            waveIn = w;
            return true;
        }
        catch
        {
            w.Dispose();
            return false;
        }
    }

    public void Stop()
    {
        var w = waveIn;
        waveIn = null;
        try { w?.StopRecording(); } catch { }
    }

    void OnData(object? sender, WaveInEventArgs e)
    {
        var src = e.Buffer.AsSpan(0, e.BytesRecorded);
        float gain = Gain;
        while (src.Length > 0)
        {
            int n = Math.Min(src.Length, AudioFormat.FrameBytes - pendingLen);
            src[..n].CopyTo(pending.AsSpan(pendingLen));
            pendingLen += n;
            src = src[n..];
            if (pendingLen == AudioFormat.FrameBytes)
            {
                var frame = (byte[])pending.Clone();
                if (Math.Abs(gain - 1f) > 0.01f) ApplyGain(frame, gain);
                Frame?.Invoke(frame);
                pendingLen = 0;
            }
        }
    }

    static void ApplyGain(byte[] pcm, float gain)
    {
        for (int i = 0; i < pcm.Length; i += 2)
        {
            int v = (int)(BitConverter.ToInt16(pcm, i) * gain);
            v = Math.Clamp(v, short.MinValue, short.MaxValue);
            pcm[i] = (byte)v;
            pcm[i + 1] = (byte)(v >> 8);
        }
    }
}

/// <summary>
/// Mixes incoming voices (one jitter buffer per remote PC) plus local beeps.
/// The speaker device is only opened while there is something to play,
/// so the app doesn't keep Windows from sleeping.
/// </summary>
public sealed class Player : IDisposable
{
    sealed class Remote
    {
        public required BufferedWaveProvider Buffer;
        public required ISampleProvider Sample;
        public DateTime LastPacket;
    }

    static readonly TimeSpan BurstGap = TimeSpan.FromMilliseconds(300);
    static readonly byte[] Prebuffer = new byte[AudioFormat.FrameBytes * 3]; // 60 ms of silence

    readonly object gate = new();
    readonly Dictionary<Guid, Remote> remotes = new();
    readonly MixingSampleProvider mixer = new(AudioFormat.Float) { ReadFully = true };
    readonly VolumeSampleProvider volume;
    WaveOutEvent? output;
    int device;
    DateTime busyUntil = DateTime.MinValue;

    public Player(int device, float vol)
    {
        this.device = device;
        volume = new VolumeSampleProvider(mixer) { Volume = vol };
    }

    public void Configure(int newDevice, float vol)
    {
        lock (gate)
        {
            volume.Volume = vol;
            if (newDevice != device)
            {
                device = newDevice;
                CloseOutput();
            }
        }
    }

    public void AddAudio(Guid sender, ReadOnlySpan<byte> pcm)
    {
        if (pcm.Length == 0 || pcm.Length % 2 != 0) return;
        var now = DateTime.UtcNow;
        lock (gate)
        {
            if (!remotes.TryGetValue(sender, out var r))
            {
                var buf = new BufferedWaveProvider(AudioFormat.Pcm)
                {
                    BufferDuration = TimeSpan.FromSeconds(2),
                    DiscardOnBufferOverflow = true,
                    ReadFully = true,
                };
                r = new Remote { Buffer = buf, Sample = buf.ToSampleProvider() };
                remotes[sender] = r;
                mixer.AddMixerInput(r.Sample);
            }

            if (now - r.LastPacket > BurstGap || r.Buffer.BufferedDuration > TimeSpan.FromMilliseconds(400))
            {
                // New transmission (or we drifted behind): reset and add a small cushion against jitter.
                r.Buffer.ClearBuffer();
                r.Buffer.AddSamples(Prebuffer, 0, Prebuffer.Length);
            }
            r.LastPacket = now;
            r.Buffer.AddSamples(pcm.ToArray(), 0, pcm.Length);
            busyUntil = now.AddSeconds(2);
            EnsurePlaying();
        }
    }

    public void PlayTone(params (double hz, int ms)[] parts)
    {
        lock (gate)
        {
            mixer.AddMixerInput(new Tone(parts));
            var until = DateTime.UtcNow.AddMilliseconds(parts.Sum(p => p.ms) + 1500);
            if (until > busyUntil) busyUntil = until;
            EnsurePlaying();
        }
    }

    /// <summary>Call periodically: frees idle remotes and closes the speaker when quiet.</summary>
    public void Tick()
    {
        var now = DateTime.UtcNow;
        lock (gate)
        {
            foreach (var (id, r) in remotes.ToArray())
            {
                if (now - r.LastPacket > TimeSpan.FromSeconds(15))
                {
                    mixer.RemoveMixerInput(r.Sample);
                    remotes.Remove(id);
                }
            }
            if (output != null && now > busyUntil) CloseOutput();
        }
    }

    void EnsurePlaying()
    {
        try
        {
            if (output == null)
            {
                output = new WaveOutEvent { DeviceNumber = device, DesiredLatency = 120, NumberOfBuffers = 3 };
                output.Init(volume);
            }
            if (output.PlaybackState != PlaybackState.Playing) output.Play();
        }
        catch
        {
            CloseOutput(); // device unplugged / busy — try again on the next packet
        }
    }

    void CloseOutput()
    {
        try { output?.Stop(); } catch { }
        try { output?.Dispose(); } catch { }
        output = null;
    }

    public void Dispose()
    {
        lock (gate) CloseOutput();
    }

    /// <summary>Short beep sequence with soft edges (no clicks). hz = 0 means a pause.</summary>
    sealed class Tone : ISampleProvider
    {
        readonly (double hz, int samples)[] parts;
        int part, pos;
        double phase;
        public WaveFormat WaveFormat => AudioFormat.Float;

        public Tone((double hz, int ms)[] p) =>
            parts = p.Select(x => (x.hz, x.ms * 16)).ToArray();

        public int Read(float[] buffer, int offset, int count)
        {
            int n = 0;
            while (n < count && part < parts.Length)
            {
                var (hz, len) = parts[part];
                if (pos >= len) { part++; pos = 0; continue; }
                float env = Math.Min(1f, Math.Min(pos, len - pos) / 80f);
                buffer[offset + n] = hz <= 0 ? 0f : (float)(Math.Sin(phase) * 0.18 * env);
                phase += 2 * Math.PI * hz / 16000.0;
                pos++;
                n++;
            }
            return n; // fewer than requested => mixer removes us
        }
    }
}
