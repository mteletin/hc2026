using Hc2000.Machine.Video;

namespace Hc2000.App.Audio;

/// <summary>Single-emulation-worker audio owner. True from ProcessFrame selects audio
/// backpressure exclusively; false requires the runtime's monotonic fallback.</summary>
public sealed class BeeperAudioOutput : IDisposable
{
    private const int MaxPendingAsyncFrames = 2;

    private readonly record struct MixJob(long EndTick, BeeperEdge[] Edges, BeeperEdge[] EarEdges,
        X3PcmEdge[] X3Edges, bool TapeMonitoring);

    private readonly int owner = Environment.CurrentManagedThreadId;
    private readonly long masterHz;
    private readonly IAudioWait wait;
    private readonly Action<string>? diagnostic;
    private readonly BeeperResampler resampler;
    private readonly BeeperResampler? earResampler;
    private readonly X3StereoResampler? x3Resampler;
    private readonly bool asyncMixing;
    private readonly object mixerSync = new();
    private readonly Queue<MixJob> mixQueue = new();
    private CancellationTokenSource? mixerCts;
    private Thread? mixerThread;
    private bool mixerBusy;
    private bool mixerStop;
    public bool TapeMonitoringEnabled { get; set; } = true;
    private volatile IQueuedAudioSink? sink;
    private bool playing, disposed, reported;
    private long cursor;
    private BeeperEdge pins;
    private int queueHighWaterSamples;
    private int softwareStarvations;
    /// <summary>Maximum queued PCM frames, equal to scalar samples in mono.</summary>
    public int QueueHighWaterSamples => Volatile.Read(ref queueHighWaterSamples);
    public int SoftwareStarvations => Volatile.Read(ref softwareStarvations);
    public bool Available => sink is not null && !disposed;
    public int SampleRate => resampler.SampleRate;
    internal bool UsesAsyncMixing => asyncMixing && x3Resampler is not null && sink is not null && !disposed;

    public BeeperAudioOutput(long masterHz, IQueuedAudioSink? sink,
        IAudioWait? wait = null, Action<string>? diagnostic = null, bool physicalChannels = false,
        bool stereo = false, bool asyncMixing = false)
    {
        if (sink is not null && sink.SampleRate is not (44100 or 48000))
            throw new ArgumentException("Unsupported PCM rate.", nameof(sink));
        if (sink is not null && sink.Channels != (stereo ? 2 : 1))
            throw new ArgumentException("Sink channels do not match the configured audio output.", nameof(sink));
        this.masterHz = masterHz;
        this.sink = sink;
        this.wait = wait ?? new AudioWait();
        this.diagnostic = diagnostic;
        this.asyncMixing = asyncMixing && stereo;
        resampler = new(masterHz, sink?.SampleRate ?? 48000, channel: physicalChannels ? BeeperChannel.Bel : BeeperChannel.LegacyMix);
        if (physicalChannels) earResampler = new(masterHz, resampler.SampleRate, channel: BeeperChannel.EarMonitor);
        if (stereo) x3Resampler = new(masterHz, resampler.SampleRate);
        if (sink is not null) TrySink(() => sink.Pause(true));
    }

    /// <summary>Construct on the worker. Disabled mode does not load any native library. When
    /// <paramref name="capturePath"/> names the sound-dump route, the live sink is wrapped so
    /// the machine's audio stream is written to the WAV while it runs; with no live sink the
    /// file is still written - silent, and saying why it is. A capture failure keeps the
    /// machine's sound; only the dump is reported.</summary>
    public static BeeperAudioOutput Open(long masterHz, bool enabled, Action<string>? diagnostic = null,
        string? capturePath = null, bool stereo = false)
    {
        IQueuedAudioSink? sink = null;
        string? unavailable = null;
        if (enabled)
        {
            try { sink = SdlQueuedAudioSink.Open(channels: stereo ? (byte)2 : (byte)1); }
            catch (Exception ex) when (IsSinkError(ex))
            {
                unavailable = ex.Message;
                diagnostic?.Invoke($"Audio unavailable: {unavailable}");
            }
        }
        if (capturePath is not null)
        {
            try
            {
                if (sink is not null)
                    sink = new CapturingAudioSink(sink, capturePath);
                else
                    SoundDumpSilentFile.Write(capturePath,
                        enabled ? "Audio unavailable: " + unavailable : "Audio is disabled.");
            }
            catch (Exception ex)
            {
                diagnostic?.Invoke($"Sound dump unavailable: {ex.Message}");
            }
        }
        return new(masterHz, sink, diagnostic: diagnostic, physicalChannels: true, stereo: stereo,
            asyncMixing: stereo && sink is not null);
    }

    public bool ProcessFrame(long startTick, long endTick, ReadOnlySpan<BeeperEdge> edges,
        int speedPercent, CancellationToken cancellationToken, ReadOnlySpan<BeeperEdge> earEdges = default) =>
        ProcessFrameCore(startTick, endTick, edges, speedPercent, cancellationToken, earEdges, []);

    internal bool ProcessFrameWithX3(long startTick, long endTick, ReadOnlySpan<BeeperEdge> edges,
        int speedPercent, CancellationToken cancellationToken, ReadOnlySpan<BeeperEdge> earEdges, ReadOnlySpan<X3PcmEdge> x3Edges) =>
        ProcessFrameCore(startTick, endTick, edges, speedPercent, cancellationToken, earEdges, x3Edges);

    /// <summary>Waits until every off-thread X3 mix job submitted so far has finished rendering and queueing.</summary>
    internal void Drain()
    {
        RequireOwner();
        ObjectDisposedException.ThrowIf(disposed, this);
        DrainMixer();
    }

    private bool ProcessFrameCore(long startTick, long endTick, ReadOnlySpan<BeeperEdge> edges,
        int speedPercent, CancellationToken cancellationToken, ReadOnlySpan<BeeperEdge> earEdges, ReadOnlySpan<X3PcmEdge> x3Edges)
    {
        RequireOwner();
        ObjectDisposedException.ThrowIf(disposed, this);
        cancellationToken.ThrowIfCancellationRequested();
        if (startTick != cursor || endTick < startTick) throw new ArgumentException("Audio intervals must be contiguous; reset on epoch changes.");
        var last = startTick;
        foreach (var edge in edges)
        {
            if (edge.MasterTick < last || edge.MasterTick > endTick) throw new ArgumentException("Unordered/out-of-interval edge.", nameof(edges));
            last = edge.MasterTick;
        }
        if (earResampler is not null)
        {
            last = startTick;
            foreach (var edge in earEdges)
            {
                if (edge.MasterTick < last || edge.MasterTick > endTick) throw new ArgumentException("Unordered/out-of-interval EAR edge.", nameof(earEdges));
                last = edge.MasterTick;
            }
        }
        if (x3Resampler is null && !x3Edges.IsEmpty) throw new ArgumentException("X3 requires stereo audio.", nameof(x3Edges));
        if (x3Resampler is not null) ValidateX3Edges(startTick, endTick, x3Edges);
        var nextPins = edges.Length > 0 ? edges[^1] : pins;
        var activeSink = sink;
        if (speedPercent != 100 || activeSink is null)
        {
            DrainMixer();
            Flush();
            resampler.Reset(endTick, nextPins.Speaker, nextPins.Microphone);
            var earPins = earEdges.Length > 0 ? earEdges[^1] : earResampler?.Pins ?? default;
            earResampler?.Reset(endTick, earPins.Speaker, earPins.Microphone);
            x3Resampler?.Skip(endTick, x3Edges);
            pins = nextPins;
            cursor = endTick;
            return false;
        }
        if (asyncMixing && x3Resampler is not null)
        {
            if ((Int128)(endTick - startTick) * SampleRate / masterHz > SampleRate * 10L)
                throw new ArgumentOutOfRangeException(nameof(endTick), "Split long intervals.");
            var job = new MixJob(endTick,
                edges.IsEmpty ? [] : edges.ToArray(),
                earResampler is null || earEdges.IsEmpty ? [] : earEdges.ToArray(),
                x3Edges.IsEmpty ? [] : x3Edges.ToArray(),
                TapeMonitoringEnabled);
            if (!EnqueueAsyncMix(job, cancellationToken))
            {
                DrainMixer();
                resampler.Reset(endTick, nextPins.Speaker, nextPins.Microphone);
                var earPins = earEdges.Length > 0 ? earEdges[^1] : earResampler?.Pins ?? default;
                earResampler?.Reset(endTick, earPins.Speaker, earPins.Microphone);
                x3Resampler.Skip(endTick, x3Edges);
                pins = nextPins;
                cursor = endTick;
                return false;
            }
            pins = nextPins;
            cursor = endTick;
            return true;
        }
        // Synchronous path: render validation must succeed before committing the frame cursor/pins.
        var ok = RenderAndQueue(endTick, edges, earEdges, x3Edges, TapeMonitoringEnabled, cancellationToken);
        pins = nextPins;
        cursor = endTick;
        return ok;
    }

    private void ValidateX3Edges(long startTick, long endTick, ReadOnlySpan<X3PcmEdge> x3Edges)
    {
        var previous = startTick;
        foreach (var edge in x3Edges)
        {
            if (edge.Tick < previous || edge.Tick > endTick || (uint)edge.Channel >= 4 || edge.Volume > 64)
                throw new ArgumentException("Unordered or invalid X3 edge.", nameof(x3Edges));
            previous = edge.Tick;
        }
        if ((Int128)(endTick - startTick) * SampleRate / masterHz > SampleRate * 10L)
            throw new ArgumentOutOfRangeException(nameof(endTick));
    }

    private bool EnqueueAsyncMix(MixJob job, CancellationToken cancellationToken)
    {
        lock (mixerSync)
        {
            EnsureMixerStartedLocked();
            while (mixQueue.Count >= MaxPendingAsyncFrames && sink is not null && !mixerStop)
            {
                cancellationToken.ThrowIfCancellationRequested();
                Monitor.Wait(mixerSync, 2);
            }
            if (sink is null || mixerStop) return false;
            mixQueue.Enqueue(job);
            Monitor.PulseAll(mixerSync);
            return true;
        }
    }

    private void EnsureMixerStartedLocked()
    {
        if (mixerThread is not null) return;
        mixerCts = new CancellationTokenSource();
        mixerStop = false;
        mixerThread = new Thread(MixerLoop) { IsBackground = true, Name = "HC2000 X3 mixer" };
        mixerThread.Start();
    }

    private void MixerLoop()
    {
        var token = mixerCts!.Token;
        while (true)
        {
            MixJob job;
            lock (mixerSync)
            {
                while (mixQueue.Count == 0 && !mixerStop)
                    Monitor.Wait(mixerSync);
                if (mixerStop && mixQueue.Count == 0)
                    return;
                job = mixQueue.Dequeue();
                mixerBusy = true;
                Monitor.PulseAll(mixerSync);
            }

            try
            {
                if (sink is not null)
                    RenderAndQueue(job.EndTick, job.Edges, job.EarEdges, job.X3Edges, job.TapeMonitoring, token);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                return;
            }
            finally
            {
                lock (mixerSync)
                {
                    mixerBusy = false;
                    Monitor.PulseAll(mixerSync);
                }
            }
        }
    }

    private void DrainMixer()
    {
        lock (mixerSync)
        {
            if (mixerThread is null) return;
            while (mixQueue.Count > 0 || mixerBusy)
                Monitor.Wait(mixerSync);
        }
    }

    private void StopMixer()
    {
        Thread? thread;
        CancellationTokenSource? cts;
        lock (mixerSync)
        {
            thread = mixerThread;
            cts = mixerCts;
            if (thread is null) return;
            mixerStop = true;
            mixQueue.Clear();
            Monitor.PulseAll(mixerSync);
        }
        try { cts?.Cancel(); } catch { }
        if (thread != Thread.CurrentThread) thread.Join();
        lock (mixerSync)
        {
            mixerThread = null;
            mixerCts = null;
            mixerBusy = false;
        }
        cts?.Dispose();
    }

    private bool RenderAndQueue(long endTick, ReadOnlySpan<BeeperEdge> edges, ReadOnlySpan<BeeperEdge> earEdges,
        ReadOnlySpan<X3PcmEdge> x3Edges, bool tapeMonitoring, CancellationToken cancellationToken)
    {
        var activeSink = sink;
        if (activeSink is null) return false;
        var pcm = resampler.Render(endTick, edges);
        if (earResampler is not null)
        {
            var ear = earResampler.Render(endTick, earEdges, tapeMonitoring ? 1 : 0);
            for (var i = 0; i < pcm.Length; i++) pcm[i] = Math.Clamp(pcm[i] + ear[i], -1, 1);
        }
        var channels = x3Resampler is null ? 1 : 2;
        if (x3Resampler is not null)
        {
            var stereoPcm = x3Resampler.Render(endTick, x3Edges);
            if (stereoPcm.Length != pcm.Length * 2) throw new InvalidOperationException("Audio frame clocks diverged.");
            for (var i = 0; i < pcm.Length; i++)
            {
                stereoPcm[2 * i] = Math.Clamp(stereoPcm[2 * i] + pcm[i], -1, 1);
                stereoPcm[2 * i + 1] = Math.Clamp(stereoPcm[2 * i + 1] + pcm[i], -1, 1);
            }
            pcm = stereoPcm;
        }
        try
        {
            var rate = activeSink.SampleRate;
            var target = rate * 40 / 1000;
            var high = rate * 60 / 1000;
            var cap = rate * 100 / 1000;
            if (playing && activeSink.QueuedFrames == 0) Interlocked.Increment(ref softwareStarvations);
            var offset = 0;
            while (offset < pcm.Length / channels)
            {
                WaitBelow(activeSink, cap - 1, cancellationToken);
                var queued = CheckedDepth(activeSink);
                var length = Math.Min(pcm.Length / channels - offset, cap - queued);
                activeSink.Queue(pcm.AsSpan(offset * channels, length * channels));
                RecordHighWater(checked(queued + length));
                offset += length;
                if (!playing && CheckedDepth(activeSink) >= target)
                {
                    activeSink.Pause(false);
                    playing = true;
                }
                if (playing && CheckedDepth(activeSink) > high) WaitBelow(activeSink, target, cancellationToken);
            }
            return true;
        }
        catch (Exception ex) when (IsSinkError(ex))
        {
            Disable(ex);
            return false;
        }
    }

    private void RecordHighWater(int depth)
    {
        int current;
        while (depth > (current = Volatile.Read(ref queueHighWaterSamples)))
        {
            if (Interlocked.CompareExchange(ref queueHighWaterSamples, depth, current) == current)
                return;
        }
    }

    public void Pause()
    {
        RequireOwner();
        ObjectDisposedException.ThrowIf(disposed, this);
        DrainMixer();
        Flush();
        resampler.Reset(cursor, pins.Speaker, pins.Microphone);
        if (earResampler is not null) earResampler.Reset(cursor, earResampler.Pins.Speaker, earResampler.Pins.Microphone);
        x3Resampler?.Reset(cursor, preserveLevels: true);
    }

    public void Reset(long epochTick = 0, bool speaker = false, bool microphone = false)
    {
        RequireOwner();
        ObjectDisposedException.ThrowIf(disposed, this);
        if (epochTick < 0) throw new ArgumentOutOfRangeException(nameof(epochTick));
        DrainMixer();
        Flush();
        cursor = epochTick;
        pins = new(epochTick, speaker, microphone);
        resampler.Reset(epochTick, speaker, microphone);
        earResampler?.Reset(epochTick);
        x3Resampler?.Reset(epochTick);
    }

    private int CheckedDepth(IQueuedAudioSink activeSink)
    {
        if (activeSink.QueuedSamples % activeSink.Channels != 0) throw new IOException("Incomplete audio frame in queue.");
        var depth = activeSink.QueuedFrames;
        if (depth < 0 || depth > SampleRate / 10) throw new IOException("Invalid/excessive audio queue depth.");
        return depth;
    }

    private void WaitBelow(IQueuedAudioSink activeSink, int threshold, CancellationToken cancellationToken)
    {
        var previous = CheckedDepth(activeSink);
        var progress = wait.Elapsed;
        while (previous > threshold)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (wait.Elapsed - progress >= TimeSpan.FromMilliseconds(500)) throw new IOException("Audio queue did not drain for 500ms.");
            wait.Wait(TimeSpan.FromMilliseconds(2), cancellationToken);
            var current = CheckedDepth(activeSink);
            if (current < previous) progress = wait.Elapsed;
            previous = current;
        }
    }

    private void Flush()
    {
        playing = false;
        var activeSink = sink;
        if (activeSink is not null) TrySink(() => { activeSink.Pause(true); activeSink.Clear(); });
    }
    private void TrySink(Action operation)
    {
        try { operation(); }
        catch (Exception ex) when (IsSinkError(ex)) { Disable(ex); }
    }
    private void Disable(Exception error)
    {
        var old = Interlocked.Exchange(ref sink, null);
        playing = false;
        try { old?.Dispose(); } catch (Exception ex) when (IsSinkError(ex)) { }
        lock (mixerSync)
        {
            mixQueue.Clear();
            Monitor.PulseAll(mixerSync);
        }
        if (!reported) { reported = true; diagnostic?.Invoke($"Audio disabled; monotonic pacing required: {error.Message}"); }
    }
    private static bool IsSinkError(Exception ex) => ex is IOException or InvalidOperationException
        or DllNotFoundException or EntryPointNotFoundException or BadImageFormatException or UnauthorizedAccessException;
    private void RequireOwner()
    {
        if (Environment.CurrentManagedThreadId != owner) throw new InvalidOperationException("Audio belongs to the emulation worker.");
    }
    public void Dispose()
    {
        RequireOwner();
        if (disposed) return;
        StopMixer();
        Flush();
        TrySink(() => sink?.Dispose());
        sink = null;
        disposed = true;
    }
}
