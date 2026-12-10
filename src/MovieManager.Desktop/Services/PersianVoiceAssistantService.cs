using System.Diagnostics;
using System.IO;
using NAudio.Wave;

namespace MovieManager.Desktop.Services;

/// <summary>Local Persian voice I/O: microphone capture + whisper.cpp STT + Piper TTS.</summary>
public sealed class PersianVoiceAssistantService : IDisposable
{
    private readonly object _gate = new();
    private WaveIn? _input;
    private WaveFileWriter? _writer;
    private TaskCompletionSource<Exception?>? _stopped;
    private string? _recordingPath;
    private bool _disposed;

    public bool IsRecording => _input is not null;

    public void StartRecording(int deviceNumber = 0)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_input is not null) throw new InvalidOperationException("Voice recording is already active.");
        var path = Path.Combine(Path.GetTempPath(), "MovieManager-Voice-" + Guid.NewGuid().ToString("N") + ".wav");
        var input = new WaveIn
        {
            DeviceNumber = deviceNumber,
            WaveFormat = new WaveFormat(16000, 16, 1),
            BufferMilliseconds = 100
        };
        _recordingPath = path;
        _writer = new WaveFileWriter(path, input.WaveFormat);
        _stopped = new TaskCompletionSource<Exception?>(TaskCreationOptions.RunContinuationsAsynchronously);
        input.DataAvailable += (_, e) =>
        {
            lock (_gate) _writer?.Write(e.Buffer, 0, e.BytesRecorded);
        };
        input.RecordingStopped += (_, e) =>
        {
            lock (_gate)
            {
                _writer?.Dispose();
                _writer = null;
            }
            _stopped?.TrySetResult(e.Exception);
            input.Dispose();
            if (ReferenceEquals(_input, input)) _input = null;
        };
        _input = input;
        try { input.StartRecording(); }
        catch
        {
            _input = null;
            input.Dispose();
            _writer?.Dispose();
            _writer = null;
            TryDelete(path);
            _recordingPath = null;
            throw;
        }
    }

    public async Task<string> StopAndTranscribeAsync(string whisperCliPath, string whisperModelPath,
        CancellationToken cancellationToken = default)
    {
        var input = _input ?? throw new InvalidOperationException("Start voice recording before transcribing.");
        var path = _recordingPath ?? throw new InvalidOperationException("The recording file is unavailable.");
        var stopped = _stopped ?? throw new InvalidOperationException("The recording state is unavailable.");
        input.StopRecording();
        Exception? stopError;
        try
        {
            stopError = await stopped.Task.WaitAsync(TimeSpan.FromSeconds(10), cancellationToken);
        }
        catch
        {
            // Ensure the recording callback has a chance to close the WAV writer before cleanup.
            try { await stopped.Task.WaitAsync(TimeSpan.FromSeconds(2)); } catch { }
            _recordingPath = null;
            TryDelete(path);
            throw;
        }
        _recordingPath = null;
        if (stopError is not null) { TryDelete(path); throw new IOException("Microphone recording failed.", stopError); }

        var info = new FileInfo(path);
        if (!info.Exists || info.Length < 2048) { TryDelete(path); throw new InvalidDataException("The recording is too short. Please speak for at least one second."); }
        if (info.Length > 24 * 1024 * 1024) { TryDelete(path); throw new InvalidDataException("Voice recording exceeded the 24 MiB safety limit."); }
        if (!CanResolveExecutable(whisperCliPath)) { TryDelete(path); throw new FileNotFoundException("Whisper CLI was not found. Select whisper-cli.exe in Settings.", whisperCliPath); }
        if (string.IsNullOrWhiteSpace(whisperModelPath) || !File.Exists(whisperModelPath)) { TryDelete(path); throw new FileNotFoundException("Choose an existing local multilingual Whisper model in Settings.", whisperModelPath); }

        var outputPrefix = Path.Combine(Path.GetTempPath(), "MovieManager-Voice-Transcript-" + Guid.NewGuid().ToString("N"));
        try
        {
            var start = new ProcessStartInfo(ResolveExecutable(whisperCliPath))
            {
                UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardOutput = true, RedirectStandardError = true
            };
            foreach (var arg in new[] { "-m", whisperModelPath, "-f", path, "-l", "fa", "-otxt", "-of", outputPrefix, "-nt", "-np" })
                start.ArgumentList.Add(arg);
            using var process = Process.Start(start) ?? throw new InvalidOperationException("Could not start whisper-cli.exe.");
            var stdout = process.StandardOutput.ReadToEndAsync(cancellationToken);
            var stderr = process.StandardError.ReadToEndAsync(cancellationToken);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromMinutes(2));
            try { await process.WaitForExitAsync(timeout.Token); }
            catch { try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch { } throw; }
            var error = await stderr;
            _ = await stdout;
            if (process.ExitCode != 0) throw new InvalidOperationException("Whisper transcription failed: " + error);
            var transcriptPath = outputPrefix + ".txt";
            if (!File.Exists(transcriptPath)) throw new InvalidDataException("Whisper did not create a transcript. Check the selected CLI build.");
            var transcript = (await File.ReadAllTextAsync(transcriptPath, cancellationToken)).Trim();
            if (transcript.Length > 2000) transcript = transcript[..2000];
            if (string.IsNullOrWhiteSpace(transcript)) throw new InvalidDataException("No Persian speech was recognized. Try again closer to the microphone.");
            return transcript;
        }
        finally
        {
            TryDelete(path);
            TryDelete(outputPrefix + ".txt");
        }
    }

    public async Task SpeakPersianAsync(string text, string piperExecutablePath, string piperModelPath,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        text = (text ?? string.Empty).Trim();
        if (text.Length == 0) return;
        if (text.Length > 5000) text = text[..5000];
        if (!CanResolveExecutable(piperExecutablePath)) throw new FileNotFoundException("Piper was not found. Select piper.exe in Settings.", piperExecutablePath);
        if (string.IsNullOrWhiteSpace(piperModelPath) || !File.Exists(piperModelPath))
            throw new FileNotFoundException("Choose an existing Persian Piper .onnx voice model in Settings.", piperModelPath);

        var wavPath = Path.Combine(Path.GetTempPath(), "MovieManager-Persian-TTS-" + Guid.NewGuid().ToString("N") + ".wav");
        try
        {
            var start = new ProcessStartInfo(ResolveExecutable(piperExecutablePath))
            {
                UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardInput = true, RedirectStandardError = true, RedirectStandardOutput = false
            };
            start.ArgumentList.Add("--model"); start.ArgumentList.Add(piperModelPath);
            start.ArgumentList.Add("--output_file"); start.ArgumentList.Add(wavPath);
            using var process = Process.Start(start) ?? throw new InvalidOperationException("Could not start Piper.");
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromMinutes(2));
            // Drain stderr while Piper is running so a full redirected pipe cannot deadlock synthesis.
            var errorTask = process.StandardError.ReadToEndAsync(timeout.Token);
            string error;
            try
            {
                await process.StandardInput.WriteAsync(text.AsMemory(), timeout.Token);
                process.StandardInput.Close();
                await process.WaitForExitAsync(timeout.Token);
                error = await errorTask;
            }
            catch
            {
                try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch { }
                throw;
            }
            if (process.ExitCode != 0) throw new InvalidOperationException("Persian speech synthesis failed: " + error);
            if (!File.Exists(wavPath)) throw new InvalidDataException("Piper did not create the audio output.");

            using var reader = new AudioFileReader(wavPath);
            using var output = new WaveOutEvent();
            output.Init(reader);
            output.Play();
            while (output.PlaybackState == PlaybackState.Playing)
                await Task.Delay(100, cancellationToken);
        }
        finally { TryDelete(wavPath); }
    }

    private static bool CanResolveExecutable(string? configuredPath)
    {
        if (string.IsNullOrWhiteSpace(configuredPath)) return false;
        if (File.Exists(configuredPath)) return true;
        if (Path.IsPathRooted(configuredPath) || configuredPath.Contains(Path.DirectorySeparatorChar) || configuredPath.Contains(Path.AltDirectorySeparatorChar))
            return false;
        var pathValue = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        return pathValue.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Any(directory => File.Exists(Path.Combine(directory.Trim(), configuredPath)));
    }

    private static string ResolveExecutable(string configuredPath)
    {
        if (File.Exists(configuredPath) || Path.IsPathRooted(configuredPath) || configuredPath.Contains(Path.DirectorySeparatorChar) || configuredPath.Contains(Path.AltDirectorySeparatorChar))
            return configuredPath;
        var pathValue = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        foreach (var directory in pathValue.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var candidate = Path.Combine(directory.Trim(), configuredPath);
            if (File.Exists(candidate)) return candidate;
        }
        return configuredPath; // Let ProcessStartInfo provide the platform-native error details.
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        var activeInput = _input;
        if (activeInput is not null)
        {
            try
            {
                activeInput.StopRecording();
                _stopped?.Task.Wait(TimeSpan.FromSeconds(2));
            }
            catch { }
        }
        lock (_gate) { _writer?.Dispose(); _writer = null; }
        if (_recordingPath is not null) TryDelete(_recordingPath);
        _input = null;
    }
}
