using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Threading;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using Snapr.Core;
using Snapr.Core.Recording;
using Snapr.Core.Video;

namespace Snapr.App.Services;

/// <summary>Records one microphone clip at a time into a WAV. The device is resolved up front but opened only in Start.</summary>
public sealed class VoiceClipRecorder : IDisposable
{
    readonly object _lock = new();
    MMDevice? _device;
    WasapiCapture? _capture;
    WaveFileWriter? _writer;
    string? _path;

    public VoiceClipRecorder(string? micDeviceId)
    {
        using var devices = new MMDeviceEnumerator();
        try
        {
            if (MicChoice.Next(micDeviceId, false) == MicAttempt.Chosen) _device = devices.GetDevice(micDeviceId!);
        }
        catch (Exception ex) when (ex is COMException or ArgumentException) { Log.Write("Chosen microphone unavailable; using the default", ex); }
        if (_device is { State: not DeviceState.Active })
        {
            _device.Dispose();   // GetDevice also returns unplugged and disabled microphones
            _device = null;
        }
        if (_device is null)
        {
            try
            {
                _device = devices.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Communications);
                if (_device.State != DeviceState.Active)
                {
                    _device.Dispose();
                    _device = null;
                    Unavailable = true;
                }
                else Fallback = micDeviceId is not null;
            }
            catch (Exception ex) when (ex is COMException or ArgumentException)
            {
                Log.Write("Microphone unavailable", ex);
                Unavailable = true;
            }
        }
        MicName = _device?.FriendlyName;
    }

    public string? MicName { get; }
    /// <summary>The chosen microphone failed and the default one is being used.</summary>
    public bool Fallback { get; }
    public bool Unavailable { get; }
    public bool IsRecording => _capture is not null;

    public void Start(string wavPath)
    {
        if (_device is null) throw new InvalidOperationException("No microphone is available.");
        if (_capture is not null) throw new InvalidOperationException("Already recording.");
        var capture = new WasapiCapture(_device);
        WaveFileWriter writer;
        try { writer = new WaveFileWriter(wavPath, capture.WaveFormat); }
        catch
        {
            capture.Dispose();
            throw;
        }
        capture.DataAvailable += (_, e) => { lock (_lock) _writer?.Write(e.Buffer, 0, e.BytesRecorded); };
        _writer = writer;
        try { capture.StartRecording(); }
        catch
        {
            _writer = null;
            writer.Dispose();
            capture.Dispose();
            throw;
        }
        _path = wavPath;
        _capture = capture;
    }

    /// <summary>Finalises the WAV. Returns its length in seconds, or null (file deleted) when it is too short to keep.</summary>
    public double? Stop()
    {
        if (_capture is null) return null;
        try { _capture.StopRecording(); }
        catch (Exception ex) when (ex is COMException or InvalidOperationException) { Log.Write("Stopping the microphone failed", ex); }
        TimeSpan length;
        try
        {
            lock (_lock)
            {
                length = _writer!.TotalTime;
                _writer.Dispose();   // finalises the WAV header
                _writer = null;
            }
        }
        finally
        {
            _capture.Dispose();
            _capture = null;
        }
        var path = _path!;
        if (length.TotalSeconds >= Walkthrough.MinClipSeconds) return length.TotalSeconds;
        try { File.Delete(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Write($"Could not delete {path}", ex); }
        return null;
    }

    public void Dispose()
    {
        Stop();
        _device?.Dispose();
        _device = null;
    }
}

/// <summary>Plays one clip at a time. Ended is raised on the UI thread (the one that created the player).</summary>
public sealed class ClipPlayer : IDisposable
{
    readonly Dispatcher _dispatcher = Dispatcher.CurrentDispatcher;
    WaveOutEvent? _out;
    AudioFileReader? _reader;

    public bool IsPlaying => _out is not null;
    public event Action? Ended;

    public void Play(string wavPath)
    {
        Stop();
        var reader = new AudioFileReader(wavPath);
        var output = new WaveOutEvent();
        try
        {
            output.Init(reader);
            // Natural end: PlaybackStopped is posted to the creating context; finish here unless Stop already did.
            output.PlaybackStopped += (_, _) => _dispatcher.BeginInvoke(() => { if (ReferenceEquals(_out, output)) Stop(); });
            _reader = reader;
            _out = output;
            output.Play();
        }
        catch
        {
            _out = null;
            _reader = null;
            output.Dispose();
            reader.Dispose();
            throw;
        }
    }

    public void Stop()
    {
        if (_out is not { } output) return;
        _out = null;   // detach first so the PlaybackStopped raised by Stop below is ignored
        output.Stop();
        output.Dispose();
        _reader?.Dispose();
        _reader = null;
        Ended?.Invoke();
    }

    public void Dispose()
    {
        if (_out is null) return;
        _out.Stop();
        _out.Dispose();
        _out = null;
        _reader?.Dispose();
        _reader = null;
    }
}
