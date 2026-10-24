using System.ComponentModel;
using System.Diagnostics;
using Microsoft.Extensions.Options;

namespace Dictatia.Api.Recordings.Application;

public sealed class PrivateNoteAudioConversionOptions
{
    public const string SectionName = "PrivateNotes:AudioConversion";
    public string FfmpegPath { get; set; } = "ffmpeg";
    public int TimeoutSeconds { get; set; } = 30;
    public int MaxConcurrentConversions { get; set; } = 2;
    public long MaxOutputBytes { get; set; } = 32 * 1024 * 1024;
}

public interface IPrivateNoteAudioConverter
{
    Task<Stream> ConvertToMp3Async(Stream source, CancellationToken cancellationToken);
}

public sealed class FfmpegPrivateNoteAudioConverter : IPrivateNoteAudioConverter, IDisposable
{
    private readonly PrivateNoteAudioConversionOptions options;
    private readonly ILogger<FfmpegPrivateNoteAudioConverter> logger;
    private readonly SemaphoreSlim conversionSlots;

    public FfmpegPrivateNoteAudioConverter(
        IOptions<PrivateNoteAudioConversionOptions> options,
        ILogger<FfmpegPrivateNoteAudioConverter> logger)
    {
        this.options = options.Value;
        this.logger = logger;
        conversionSlots = new(Math.Clamp(this.options.MaxConcurrentConversions, 1, 8));
    }

    public async Task<Stream> ConvertToMp3Async(Stream source, CancellationToken cancellationToken)
    {
        await conversionSlots.WaitAsync(cancellationToken);
        string? inputPath = null;
        string? outputPath = null;
        try
        {
            var directory = Path.Combine(Path.GetTempPath(), "dictatia-private-note-conversion");
            Directory.CreateDirectory(directory);
            inputPath = Path.Combine(directory, $"input-{Guid.NewGuid():N}.audio");
            outputPath = Path.Combine(directory, $"output-{Guid.NewGuid():N}.mp3");

            await CopyBoundedAsync(source, inputPath, cancellationToken);
            using var process = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = options.FfmpegPath,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardError = true,
                    RedirectStandardOutput = false,
                }
            };
            process.StartInfo.ArgumentList.Add("-hide_banner");
            process.StartInfo.ArgumentList.Add("-loglevel");
            process.StartInfo.ArgumentList.Add("error");
            process.StartInfo.ArgumentList.Add("-nostdin");
            process.StartInfo.ArgumentList.Add("-y");
            process.StartInfo.ArgumentList.Add("-i");
            process.StartInfo.ArgumentList.Add(inputPath);
            process.StartInfo.ArgumentList.Add("-map");
            process.StartInfo.ArgumentList.Add("0:a:0");
            process.StartInfo.ArgumentList.Add("-vn");
            process.StartInfo.ArgumentList.Add("-ac");
            process.StartInfo.ArgumentList.Add("1");
            process.StartInfo.ArgumentList.Add("-threads");
            process.StartInfo.ArgumentList.Add("1");
            process.StartInfo.ArgumentList.Add("-codec:a");
            process.StartInfo.ArgumentList.Add("libmp3lame");
            process.StartInfo.ArgumentList.Add("-b:a");
            process.StartInfo.ArgumentList.Add("128k");
            process.StartInfo.ArgumentList.Add("-map_metadata");
            process.StartInfo.ArgumentList.Add("-1");
            process.StartInfo.ArgumentList.Add("-fs");
            process.StartInfo.ArgumentList.Add(Math.Max(1, options.MaxOutputBytes).ToString(System.Globalization.CultureInfo.InvariantCulture));
            process.StartInfo.ArgumentList.Add("-f");
            process.StartInfo.ArgumentList.Add("mp3");
            process.StartInfo.ArgumentList.Add(outputPath);

            try
            {
                if (!process.Start()) throw new InvalidOperationException("The audio converter could not be started.");
            }
            catch (Exception exception) when (exception is Win32Exception or InvalidOperationException)
            {
                throw new AudioConversionException("private_note_audio_conversion_unavailable", "The audio converter is unavailable.", exception);
            }

            var errorTask = process.StandardError.ReadToEndAsync();
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(options.TimeoutSeconds, 1, 120)));
            try
            {
                await process.WaitForExitAsync(timeout.Token);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                Kill(process);
                await process.WaitForExitAsync(CancellationToken.None);
                _ = await errorTask;
                throw new AudioConversionException("private_note_audio_conversion_timeout", "The audio conversion timed out.");
            }
            catch
            {
                Kill(process);
                await process.WaitForExitAsync(CancellationToken.None);
                _ = await errorTask;
                throw;
            }

            _ = await errorTask;
            if (process.ExitCode != 0)
            {
                logger.LogWarning("Private note MP3 conversion failed with exit code {ExitCode}.", process.ExitCode);
                throw new AudioConversionException("private_note_audio_conversion_failed", "The audio could not be converted to MP3.");
            }

            var info = new FileInfo(outputPath);
            if (!info.Exists || info.Length is <= 0 or > 32 * 1024 * 1024 || info.Length > options.MaxOutputBytes)
                throw new AudioConversionException("private_note_audio_conversion_failed", "The converted audio is invalid or too large.");

            try
            {
                var validated = await AudioValidator.ValidateAsync(outputPath, cancellationToken);
                if (!string.Equals(validated.ContentType, "audio/mpeg", StringComparison.Ordinal))
                    throw new InvalidDataException("The converter did not produce an MP3 file.");
            }
            catch (Exception exception) when (exception is AudioValidationException or InvalidDataException)
            {
                throw new AudioConversionException("private_note_audio_conversion_failed", "The converted audio is invalid.", exception);
            }

            var stream = new TemporaryAudioStream(outputPath);
            outputPath = null;
            return stream;
        }
        catch (AudioConversionException)
        {
            throw;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "Private note MP3 conversion failed unexpectedly.");
            throw new AudioConversionException(
                "private_note_audio_conversion_failed",
                "The audio could not be converted to MP3.",
                exception);
        }
        finally
        {
            TryDelete(inputPath);
            TryDelete(outputPath);
            conversionSlots.Release();
        }
    }

    public void Dispose() => conversionSlots.Dispose();

    private static async Task CopyBoundedAsync(Stream source, string path, CancellationToken cancellationToken)
    {
        await using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 64 * 1024,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        var buffer = new byte[64 * 1024];
        long total = 0;
        int read;
        while ((read = await source.ReadAsync(buffer, cancellationToken)) > 0)
        {
            total += read;
            if (total > PrivateNoteAudioStorage.MaxBytes)
                throw new AudioConversionException("private_note_audio_conversion_failed", "The source audio is too large.");
            await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
        }
    }

    private static void Kill(Process process)
    {
        try
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
        }
        catch { }
    }

    private static void TryDelete(string? path)
    {
        try { if (path is not null && File.Exists(path)) File.Delete(path); }
        catch { }
    }

    private sealed class TemporaryAudioStream(string path) : Stream
    {
        private readonly FileStream inner = new(path, FileMode.Open, FileAccess.Read, FileShare.Read, 64 * 1024,
            FileOptions.Asynchronous | FileOptions.SequentialScan | FileOptions.DeleteOnClose);
        private int disposed;

        public override bool CanRead => inner.CanRead;
        public override bool CanSeek => inner.CanSeek;
        public override bool CanWrite => false;
        public override long Length => inner.Length;
        public override long Position { get => inner.Position; set => inner.Position = value; }
        public override void Flush() => inner.Flush();
        public override int Read(byte[] buffer, int offset, int count) => inner.Read(buffer, offset, count);
        public override int Read(Span<byte> buffer) => inner.Read(buffer);
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => inner.ReadAsync(buffer, offset, count, cancellationToken);
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => inner.ReadAsync(buffer, cancellationToken);
        public override long Seek(long offset, SeekOrigin origin) => inner.Seek(offset, origin);
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override void Write(ReadOnlySpan<byte> buffer) => throw new NotSupportedException();
        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => Task.FromException(new NotSupportedException());
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default) => ValueTask.FromException(new NotSupportedException());

        protected override void Dispose(bool disposing)
        {
            if (disposing && Interlocked.Exchange(ref disposed, 1) == 0) inner.Dispose();
            base.Dispose(disposing);
        }

        public override async ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref disposed, 1) == 0) await inner.DisposeAsync();
            GC.SuppressFinalize(this);
        }
    }
}

public sealed class AudioConversionException(string code, string message, Exception? innerException = null)
    : Exception(message, innerException)
{
    public string Code { get; } = code;
}
