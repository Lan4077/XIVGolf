using System;
using System.Collections.Generic;
using System.IO;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace XIVGolf.Feedback;

/// <summary>
/// Plays loose .wav files (sound packs such as the Wii Golf one, which ships next to the plugin's .dll). The game's
/// sound engine only plays its own data files, so these go through a small always-running mixer on the default output
/// device instead. Several sounds can overlap. Local only: nothing is sent to the game or other players.
/// </summary>
public sealed class CustomSoundPlayer : IDisposable
{
    private static readonly WaveFormat MixFormat = WaveFormat.CreateIeeeFloatWaveFormat(44100, 2);

    private readonly object gate = new();
    private readonly Dictionary<string, float[]?> cache = new(StringComparer.OrdinalIgnoreCase);
    private WaveOutEvent? output;
    private MixingSampleProvider? mixer;
    private bool disposed;

    /// <summary>
    /// Set from NAudio's playback thread when the output stopped on its own (e.g. the audio device was unplugged);
    /// the next sound then opens the output again instead of feeding a dead mixer.
    /// </summary>
    private volatile bool outputStopped;

    /// <summary>After the output device failed to open, wait until then (Environment.TickCount64) before trying again.</summary>
    private long reopenAfter;

    private const int ReopenDelayMs = 10_000;

    /// <summary>A sound started by <see cref="Play"/>, so it can be stopped early.</summary>
    public sealed class Handle
    {
        internal ISampleProvider? Input;
    }

    public void Dispose()
    {
        lock (gate)
        {
            disposed = true;
            CloseOutput();
            cache.Clear();
        }
    }

    /// <summary>Plays a .wav file at <paramref name="volume"/> (0..1). Returns null if the file can't be played.</summary>
    public Handle? Play(string path, float volume)
    {
        if (volume <= 0.001f)
            return null;

        try
        {
            var samples = Load(path);
            if (samples == null || samples.Length == 0)
                return null;

            lock (gate)
            {
                if (!EnsureOutput())
                    return null;
                var input = new VolumeSampleProvider(new CachedSampleProvider(samples)) { Volume = Math.Clamp(volume, 0f, 1f) };
                mixer!.AddMixerInput(input);
                return new Handle { Input = input };
            }
        }
        catch (Exception ex)
        {
            Plugin.Log.Warning($"Could not play {Path.GetFileName(path)}: {ex.Message}");
            return null;
        }
    }

    /// <summary>
    /// Adds a sound made in code (44.1 kHz stereo float samples, interleaved) under <paramref name="key"/>, which
    /// <see cref="Play"/> then takes like a file path.
    /// </summary>
    public void Register(string key, float[] samples)
    {
        lock (gate)
        {
            if (!disposed)
                cache[key] = samples;
        }
    }

    /// <summary>
    /// Decodes files in the background so their first play doesn't stall the game thread (decoding a .wav takes a
    /// few milliseconds). Already cached files are skipped; failures are only logged, as in <see cref="Play"/>.
    /// </summary>
    public void Preload(IReadOnlyList<string> paths)
    {
        System.Threading.Tasks.Task.Run(() =>
        {
            foreach (var path in paths)
            {
                lock (gate)
                {
                    if (disposed)
                        return;
                }

                Load(path);
            }
        });
    }

    /// <summary>Stops a sound early (e.g. the strong-hit whoosh when the ball touches something).</summary>
    public void Stop(Handle? handle)
    {
        if (handle?.Input == null)
            return;
        lock (gate)
            mixer?.RemoveMixerInput(handle.Input);
        handle.Input = null;
    }

    /// <summary>Opens the output device and its mixer if needed (again, if it stopped). Call inside <see cref="gate"/>.</summary>
    private bool EnsureOutput()
    {
        if (disposed)
            return false;
        if (output != null && !outputStopped)
            return true;
        if (Environment.TickCount64 < reopenAfter)
            return false;

        CloseOutput();
        var newMixer = new MixingSampleProvider(MixFormat) { ReadFully = true }; // keeps running (silence) between sounds
        var newOutput = new WaveOutEvent { DesiredLatency = 100 };
        try
        {
            newOutput.Init(newMixer);
            newOutput.PlaybackStopped += OnPlaybackStopped;
            newOutput.Play();
        }
        catch
        {
            // No usable audio device: don't keep a half-open output; try again a little later.
            reopenAfter = Environment.TickCount64 + ReopenDelayMs;
            newOutput.PlaybackStopped -= OnPlaybackStopped;
            newOutput.Dispose();
            throw;
        }

        outputStopped = false;
        output = newOutput;
        mixer = newMixer;
        return true;
    }

    /// <summary>Stops and releases the output device. Call inside <see cref="gate"/>.</summary>
    private void CloseOutput()
    {
        if (output != null)
        {
            output.PlaybackStopped -= OnPlaybackStopped;
            try
            {
                output.Stop();
                output.Dispose();
            }
            catch (Exception ex)
            {
                Plugin.Log.Debug($"Closing the sound output failed: {ex.Message}");
            }
        }

        output = null;
        mixer = null;
    }

    /// <summary>NAudio's playback thread: the output ended by itself (device error), so reopen it on the next sound.</summary>
    private void OnPlaybackStopped(object? sender, StoppedEventArgs e)
    {
        if (sender != null && !ReferenceEquals(sender, output))
            return; // a late event from an output that was already replaced
        outputStopped = true;
        if (e.Exception != null)
            Plugin.Log.Warning($"Sound output stopped: {e.Exception.Message}");
    }

    /// <summary>Decodes a .wav once into 44.1 kHz stereo float samples (cached).</summary>
    private float[]? Load(string path)
    {
        lock (gate)
        {
            if (cache.TryGetValue(path, out var cached))
                return cached;
        }

        float[]? result = null;
        try
        {
            if (File.Exists(path))
            {
                using var reader = new WaveFileReader(path);
                ISampleProvider source = reader.ToSampleProvider();
                if (source.WaveFormat.Channels == 1)
                    source = new MonoToStereoSampleProvider(source);
                else if (source.WaveFormat.Channels > 2)
                    throw new InvalidDataException($"{source.WaveFormat.Channels} channels are not supported (mono or stereo only).");
                if (source.WaveFormat.SampleRate != MixFormat.SampleRate)
                    source = new WdlResamplingSampleProvider(source, MixFormat.SampleRate);

                var all = new List<float>();
                var buffer = new float[MixFormat.SampleRate * 2];
                int read;
                while ((read = source.Read(buffer, 0, buffer.Length)) > 0)
                    all.AddRange(new ArraySegment<float>(buffer, 0, read));

                result = all.ToArray();
            }
        }
        catch (Exception ex)
        {
            Plugin.Log.Warning($"Could not read {Path.GetFileName(path)}: {ex.Message}");
            result = null;
        }

        lock (gate)
        {
            if (!disposed) // a background preload can finish after the plugin was unloaded
                cache[path] = result;
        }

        return result;
    }

    /// <summary>Plays a decoded sound once from memory.</summary>
    private sealed class CachedSampleProvider : ISampleProvider
    {
        private readonly float[] samples;
        private int position;

        public CachedSampleProvider(float[] samples) => this.samples = samples;

        public WaveFormat WaveFormat => MixFormat;

        public int Read(float[] buffer, int offset, int count)
        {
            var n = Math.Min(count, samples.Length - position);
            if (n <= 0)
                return 0;
            Array.Copy(samples, position, buffer, offset, n);
            position += n;
            return n;
        }
    }
}
