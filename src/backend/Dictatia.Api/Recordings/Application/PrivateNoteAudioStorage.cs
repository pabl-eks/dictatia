using System.Buffers.Binary;
using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Security.Cryptography;
using Microsoft.Extensions.Options;

namespace Dictatia.Api.Recordings.Application;

public sealed record PrivateNoteAudioUpload(
    Stream Content,
    string? DeclaredContentType,
    string? FileName,
    DateTimeOffset? RecordedAtUtc = null,
    DateTimeOffset? ImportedFileModifiedAtUtc = null);

public sealed record ValidatedAudio(string ContentType, long ByteLength, double DurationSeconds, string Sha256, string StorageKey);

public interface IPrivateNoteAudioStorage
{
    Task<(string TempPath, ValidatedAudio Audio)> StageAsync(PrivateNoteAudioUpload upload, CancellationToken cancellationToken);
    Task<string> FinalizeAsync(string tempPath, ValidatedAudio audio, CancellationToken cancellationToken);
    Task DeleteAsync(string? storageKey, CancellationToken cancellationToken);
    Task<Stream?> OpenReadAsync(string storageKey, CancellationToken cancellationToken);
    Task ReconcileAsync(IReadOnlySet<string> referencedKeys, CancellationToken cancellationToken);
}

public sealed class PrivateNoteAudioOptions
{
    public const string SectionName = "PrivateNotes:Audio";
    public string StoragePath { get; set; } = Path.Combine(AppContext.BaseDirectory, "private-data", "private-note-audio");

    [Range(1, PrivateNoteAudioStorage.MaxClipsPerNote)]
    public int MaxClipsPerNote { get; set; } = PrivateNoteAudioStorage.MaxClipsPerNote;

    [Range(1, PrivateNoteAudioStorage.MaxAggregateDurationSeconds)]
    public double MaxAggregateDurationSeconds { get; set; } = PrivateNoteAudioStorage.MaxAggregateDurationSeconds;

    [Range(1, PrivateNoteAudioStorage.MaxAggregateBytes)]
    public long MaxAggregateBytes { get; set; } = PrivateNoteAudioStorage.MaxAggregateBytes;
}

public sealed class PrivateNoteAudioStorage(IOptions<PrivateNoteAudioOptions> options, ILogger<PrivateNoteAudioStorage> logger) : IPrivateNoteAudioStorage
{
    public const long MaxBytes = 26_214_400;
    public const double MaxDurationSeconds = 600;
    public const int MaxClipsPerNote = 12;
    public const double MaxAggregateDurationSeconds = 3_600;
    public const long MaxAggregateBytes = 209_715_200;
    private readonly string root = Path.GetFullPath(options.Value.StoragePath);

    public async Task<(string TempPath, ValidatedAudio Audio)> StageAsync(PrivateNoteAudioUpload upload, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(root);
        var tempPath = Path.Combine(root, $"tmp-{Guid.NewGuid():N}.upload");
        try
        {
            await using (var output = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 64 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                var buffer = new byte[64 * 1024];
                long total = 0;
                int read;
                while ((read = await upload.Content.ReadAsync(buffer, cancellationToken)) > 0)
                {
                    total += read;
                    if (total > MaxBytes) throw new AudioValidationException("payload_too_large", "Audio exceeds the 25 MiB limit.");
                    await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                }
            }

            var validated = await AudioValidator.ValidateAsync(tempPath, cancellationToken);
            logger.LogDebug("Private note audio validated. Format={Format}, DurationSeconds={DurationSeconds}, ByteLength={ByteLength}", validated.ContentType, validated.DurationSeconds, validated.ByteLength);
            var extension = validated.ContentType switch
            {
                "audio/mpeg" => ".mp3",
                "audio/wav" => ".wav",
                "audio/mp4" => ".m4a",
                _ => ".webm"
            };
            validated = validated with { StorageKey = $"{Guid.NewGuid():N}{extension}" };
            return (tempPath, validated);
        }
        catch (AudioValidationException exception)
        {
            logger.LogWarning("Private note audio validation rejected an upload. Code={Code}, Reason={Reason}", exception.Code, exception.Message);
            TryDelete(tempPath);
            throw;
        }
        catch
        {
            TryDelete(tempPath);
            throw;
        }
    }

    public Task<string> FinalizeAsync(string tempPath, ValidatedAudio audio, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Directory.CreateDirectory(root);
        var destination = ResolveKey(audio.StorageKey);
        File.Move(tempPath, destination, overwrite: false);
        return Task.FromResult(audio.StorageKey);
    }

    public Task DeleteAsync(string? storageKey, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(storageKey)) return Task.CompletedTask;
        var path = ResolveKey(storageKey);
        if (File.Exists(path)) File.Delete(path);
        return Task.CompletedTask;
    }

    public Task<Stream?> OpenReadAsync(string storageKey, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var path = ResolveKey(storageKey);
        if (!File.Exists(path)) return Task.FromResult<Stream?>(null);
        Stream stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 64 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
        return Task.FromResult<Stream?>(stream);
    }

    public Task ReconcileAsync(IReadOnlySet<string> referencedKeys, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(root);
        var cutoff = DateTime.UtcNow.AddHours(-1);
        foreach (var path in Directory.EnumerateFiles(root))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var info = new FileInfo(path);
            if (info.LastWriteTimeUtc > cutoff) continue;
            if (info.Name.EndsWith(".upload", StringComparison.OrdinalIgnoreCase) ||
                (info.Name.EndsWith(".mp3", StringComparison.OrdinalIgnoreCase) || info.Name.EndsWith(".wav", StringComparison.OrdinalIgnoreCase) || info.Name.EndsWith(".m4a", StringComparison.OrdinalIgnoreCase) || info.Name.EndsWith(".webm", StringComparison.OrdinalIgnoreCase) || info.Name.EndsWith(".weba", StringComparison.OrdinalIgnoreCase)) &&
                !referencedKeys.Contains(info.Name))
            {
                try { info.Delete(); } catch (Exception exception) { logger.LogWarning(exception, "Private note audio cleanup could not remove an unreferenced file."); }
            }
        }
        return Task.CompletedTask;
    }

    private string ResolveKey(string key)
    {
        if (key.Contains(Path.DirectorySeparatorChar) || key.Contains(Path.AltDirectorySeparatorChar) || key.Contains("..", StringComparison.Ordinal))
            throw new InvalidOperationException("Invalid private note audio storage key.");
        var path = Path.GetFullPath(Path.Combine(root, key));
        if (!path.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("Invalid private note audio storage key.");
        return path;
    }

    private static void TryDelete(string path) { try { if (File.Exists(path)) File.Delete(path); } catch { } }
}

public sealed class AudioValidationException(string code, string message) : Exception(message)
{
    public string Code { get; } = code;
}

internal static class AudioValidator
{
    public static async Task<ValidatedAudio> ValidateAsync(string path, CancellationToken cancellationToken)
    {
        var bytes = await File.ReadAllBytesAsync(path, cancellationToken);
        if (bytes.Length is 0) throw new AudioValidationException("invalid_audio", "Audio is empty or corrupt.");
        if (bytes.Length > PrivateNoteAudioStorage.MaxBytes) throw new AudioValidationException("payload_too_large", "Audio exceeds the 25 MiB limit.");
        try
        {
            var result = bytes.AsSpan() switch
            {
                var span when IsWave(span) => ParseWave(span),
                var span when IsMp4(span) => ParseMp4(span),
                var span when IsWebm(span) => ParseWebm(span),
                _ => ParseMp3(bytes)
            };
            if (result.DurationSeconds <= 0 || double.IsNaN(result.DurationSeconds) || double.IsInfinity(result.DurationSeconds))
                throw new AudioValidationException("invalid_audio", "Audio duration could not be determined.");
            if (result.DurationSeconds > PrivateNoteAudioStorage.MaxDurationSeconds + 0.001)
                throw new AudioValidationException("audio_duration_exceeded", "Audio exceeds the 10 minute limit.");
            var hash = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
            return result with { Sha256 = hash, StorageKey = string.Empty };
        }
        catch (AudioValidationException) { throw; }
        catch (Exception exception) when (exception is ArgumentException or InvalidDataException or IndexOutOfRangeException or OverflowException or EndOfStreamException)
        {
            throw new AudioValidationException("invalid_audio", "Audio is corrupt or unsupported.");
        }
    }

    private static bool IsWave(ReadOnlySpan<byte> b) => b.Length >= 12 && b[..4].SequenceEqual("RIFF"u8) && b[8..12].SequenceEqual("WAVE"u8);
    private static bool IsMp4(ReadOnlySpan<byte> b) => b.Length >= 12 && b[4..8].SequenceEqual("ftyp"u8);
    private static bool IsWebm(ReadOnlySpan<byte> b) => b.Length >= 4 && b[..4].SequenceEqual(new byte[] { 0x1A, 0x45, 0xDF, 0xA3 });

    private static ValidatedAudio ParseWave(ReadOnlySpan<byte> b)
    {
        if (BinaryPrimitives.ReadUInt32LittleEndian(b[4..]) + 8L > b.Length) throw new InvalidDataException();
        var offset = 12; int byteRate = 0; long dataLength = 0;
        while (offset + 8 <= b.Length)
        {
            var size = BinaryPrimitives.ReadUInt32LittleEndian(b[(offset + 4)..]);
            var start = offset + 8; var end = checked(start + (long)size);
            if (end > b.Length) throw new InvalidDataException();
            if (b.Slice(offset, 4).SequenceEqual("fmt "u8) && size >= 16)
            {
                var format = BinaryPrimitives.ReadUInt16LittleEndian(b[start..]);
                var channels = BinaryPrimitives.ReadUInt16LittleEndian(b[(start + 2)..]);
                var sampleRate = BinaryPrimitives.ReadUInt32LittleEndian(b[(start + 4)..]);
                byteRate = checked((int)BinaryPrimitives.ReadUInt32LittleEndian(b[(start + 8)..]));
                var blockAlign = BinaryPrimitives.ReadUInt16LittleEndian(b[(start + 12)..]);
                var bitsPerSample = BinaryPrimitives.ReadUInt16LittleEndian(b[(start + 14)..]);
                if (format == 0 || channels == 0 || sampleRate == 0 || blockAlign == 0 || bitsPerSample == 0 || byteRate <= 0) throw new InvalidDataException();
            }
            else if (b.Slice(offset, 4).SequenceEqual("data"u8)) dataLength = size;
            offset = (int)(end + (size & 1));
        }
        if (byteRate <= 0 || dataLength <= 0) throw new InvalidDataException();
        return new ValidatedAudio("audio/wav", b.Length, (double)dataLength / byteRate, string.Empty, string.Empty);
    }

    private static ValidatedAudio ParseMp3(byte[] b)
    {
        var offset = 0;
        if (b.Length >= 10 && b.AsSpan(0, 3).SequenceEqual("ID3"u8))
        {
            if ((b[6] & 0x80) != 0 || (b[7] & 0x80) != 0 || (b[8] & 0x80) != 0 || (b[9] & 0x80) != 0) throw new InvalidDataException();
            var size = (b[6] << 21) | (b[7] << 14) | (b[8] << 7) | b[9]; offset = 10 + size;
        }
        long frames = 0; double seconds = 0;
        while (offset + 4 <= b.Length)
        {
            if (b[offset] != 0xFF || (b[offset + 1] & 0xE0) != 0xE0) { offset++; continue; }
            var h = BinaryPrimitives.ReadUInt32BigEndian(b.AsSpan(offset, 4));
            var version = (h >> 19) & 3; var layer = (h >> 17) & 3; var bitrateIndex = (h >> 12) & 15; var sampleIndex = (h >> 10) & 3;
            if (version == 1 || layer == 0 || bitrateIndex is 0 or 15 || sampleIndex == 3) { offset++; continue; }
            var sampleRate = new[] { 44100, 48000, 32000 }[(int)sampleIndex]; if (version == 2) sampleRate /= 2; else if (version == 0) sampleRate /= 4;
            var bitrates = layer == 3 ? (version == 3 ? new[] { 0, 32, 40, 48, 56, 64, 80, 96, 112, 128, 160, 192, 224, 256, 320 } : new[] { 0, 8, 16, 24, 32, 40, 48, 56, 64, 80, 96, 112, 128, 144, 160 }) : (version == 3 ? new[] { 0, 32, 40, 48, 56, 64, 80, 96, 112, 128, 160, 192, 224, 256, 320 } : new[] { 0, 8, 16, 24, 32, 40, 48, 56, 64, 80, 96, 112, 128, 144, 160 });
            var bitrate = bitrates[(int)bitrateIndex] * 1000; var padding = ((h >> 9) & 1) == 1 ? 1 : 0;
            var samples = layer == 3 ? (version == 3 ? 1152 : 576) : (version == 3 ? 1152 : 576);
            var frameLength = layer == 3 ? (version == 3 ? 144 * bitrate / sampleRate + padding : 72 * bitrate / sampleRate + padding) : 144 * bitrate / sampleRate + padding;
            if (frameLength < 4 || offset + frameLength > b.Length) throw new InvalidDataException();
            frames++; seconds += (double)samples / sampleRate; offset += frameLength;
        }
        if (frames == 0) throw new InvalidDataException();
        return new ValidatedAudio("audio/mpeg", b.Length, seconds, string.Empty, string.Empty);
    }

    private static ValidatedAudio ParseMp4(ReadOnlySpan<byte> b)
    {
        var ftypSize = BinaryPrimitives.ReadUInt32BigEndian(b);
        if (ftypSize < 16 || ftypSize > b.Length) throw new InvalidDataException();
        var brand = System.Text.Encoding.ASCII.GetString(b.Slice(8, 4));
        if (!brand.StartsWith("M4", StringComparison.Ordinal) && !brand.StartsWith("mp", StringComparison.Ordinal) && brand is not "isom" and not "iso2") throw new InvalidDataException();
        var handler = FindBox(b, "hdlr"u8);
        if (handler.Length < 12 || !handler.Slice(8, 4).SequenceEqual("soun"u8)) throw new InvalidDataException();
        var mvhd = FindBox(b, "mvhd"u8); if (mvhd.Length < 20) throw new InvalidDataException();
        var version = mvhd[0]; double duration; uint timescale;
        if (version == 0) { timescale = BinaryPrimitives.ReadUInt32BigEndian(mvhd[12..]); var value = BinaryPrimitives.ReadUInt32BigEndian(mvhd[16..]); duration = (double)value / timescale; }
        else { timescale = BinaryPrimitives.ReadUInt32BigEndian(mvhd[20..]); var value = BinaryPrimitives.ReadUInt64BigEndian(mvhd[24..]); duration = (double)value / timescale; }
        if (timescale == 0) throw new InvalidDataException();
        return new ValidatedAudio("audio/mp4", b.Length, duration, string.Empty, string.Empty);
    }

    private static ReadOnlySpan<byte> FindBox(ReadOnlySpan<byte> b, ReadOnlySpan<byte> wanted)
    {
        var offset = 0;
        while (offset + 8 <= b.Length)
        {
            var size = BinaryPrimitives.ReadUInt32BigEndian(b[offset..]); var header = 8L;
            if (size == 1) { if (offset + 16 > b.Length) break; size = checked((uint)BinaryPrimitives.ReadUInt64BigEndian(b[(offset + 8)..])); header = 16; }
            if (size < header || offset + size > b.Length) break;
            if (b.Slice(offset + 4, 4).SequenceEqual(wanted)) return b.Slice(offset + (int)header, (int)size - (int)header);
            var nested = FindBox(b.Slice(offset + (int)header, (int)size - (int)header), wanted); if (!nested.IsEmpty) return nested;
            offset += (int)size;
        }
        return ReadOnlySpan<byte>.Empty;
    }

    private static ValidatedAudio ParseWebm(ReadOnlySpan<byte> b)
    {
        var ebml = ReadElement(b, 0, b.Length);
        if (ebml.Id != 0x1A45DFA3) throw new InvalidDataException();
        ValidateEbmlHeader(b[ebml.PayloadOffset..(ebml.PayloadOffset + ebml.PayloadLength)]);

        var segment = ReadElement(b, ebml.NextOffset, b.Length);
        if (segment.Id != 0x18538067) throw new InvalidDataException();
        var segmentEnd = segment.PayloadOffset + segment.PayloadLength;
        var state = new WebmScanState();
        var offset = segment.PayloadOffset;
        while (offset < segmentEnd)
        {
            var element = ReadElement(b, offset, segmentEnd);
            var elementEnd = element.NextOffset;
            if (element.UnknownSize && element.Id == 0x1F43B675)
                elementEnd = FindNextCluster(b, element.PayloadOffset, segmentEnd);

            switch (element.Id)
            {
                case 0x1549A966:
                    ParseWebmInfo(b[element.PayloadOffset..elementEnd], state);
                    break;
                case 0x1654AE6B:
                    ParseWebmTracks(b[element.PayloadOffset..elementEnd], state);
                    break;
                case 0x1F43B675:
                    ParseWebmCluster(b[element.PayloadOffset..elementEnd], state);
                    break;
            }

            if (elementEnd <= offset) throw new InvalidDataException();
            offset = elementEnd;
        }

        if (state.AudioTrackNumber is null || !state.AudioBlockSeen)
            throw new InvalidDataException();

        var explicitDuration = state.DurationUnits is { } durationUnits
            ? ConvertTimecodeUnits(durationUnits, state.TimecodeScale)
            : (double?)null;
        if (explicitDuration is double.PositiveInfinity)
            throw new AudioValidationException("audio_duration_exceeded", "Audio exceeds the 10 minute limit.");
        if (explicitDuration is <= 0 or double.NaN or double.NegativeInfinity)
            throw new AudioValidationException("audio_duration_unknown", "WebM duration could not be determined reliably.");

        var timestampDuration = state.MaxTimestampSeconds;
        if (timestampDuration > PrivateNoteAudioStorage.MaxDurationSeconds + 1e-9)
            throw new AudioValidationException("audio_duration_exceeded", "Audio exceeds the 10 minute limit.");

        double duration;
        if (explicitDuration is null)
        {
            if (!state.HasReliableEnd)
                throw new AudioValidationException("audio_duration_unknown", "WebM duration could not be determined reliably.");
            duration = state.MaxEndSeconds;
        }
        else
        {
            duration = explicitDuration.Value;
            if (state.HasReliableEnd) duration = Math.Max(duration, state.MaxEndSeconds);
        }

        if (double.IsNaN(duration) || double.IsInfinity(duration) || duration <= 0)
            throw new AudioValidationException("audio_duration_unknown", "WebM duration could not be determined reliably.");
        if (duration > PrivateNoteAudioStorage.MaxDurationSeconds + 1e-9)
            throw new AudioValidationException("audio_duration_exceeded", "Audio exceeds the 10 minute limit.");
        return new ValidatedAudio("audio/webm", b.Length, duration, string.Empty, string.Empty);
    }

    private static void ValidateEbmlHeader(ReadOnlySpan<byte> payload)
    {
        var offset = 0;
        var hasDocType = false;
        while (offset < payload.Length)
        {
            var element = ReadElement(payload, offset, payload.Length);
            if (element.Id == 0x4282)
            {
                hasDocType = payload[element.PayloadOffset..(element.PayloadOffset + element.PayloadLength)].SequenceEqual("webm"u8);
            }
            offset = element.NextOffset;
        }
        if (!hasDocType) throw new InvalidDataException();
    }

    private static void ParseWebmInfo(ReadOnlySpan<byte> payload, WebmScanState state)
    {
        var offset = 0;
        while (offset < payload.Length)
        {
            var element = ReadElement(payload, offset, payload.Length);
            switch (element.Id)
            {
                case 0x2AD7B1:
                    var scale = ReadUnsignedInteger(payload[element.PayloadOffset..(element.PayloadOffset + element.PayloadLength)]);
                    if (scale == 0 || scale > long.MaxValue) throw new InvalidDataException();
                    state.TimecodeScale = (long)scale;
                    break;
                case 0x4489:
                    var durationBytes = payload[element.PayloadOffset..(element.PayloadOffset + element.PayloadLength)];
                    if (durationBytes.Length is not (4 or 8)) throw new InvalidDataException();
                    var duration = durationBytes.Length == 4
                        ? BitConverter.Int32BitsToSingle(BinaryPrimitives.ReadInt32BigEndian(durationBytes))
                        : BitConverter.Int64BitsToDouble(BinaryPrimitives.ReadInt64BigEndian(durationBytes));
                    if (double.IsNaN(duration) || double.IsInfinity(duration) || duration < 0) throw new InvalidDataException();
                    state.DurationUnits = duration;
                    break;
                case 0x56AA:
                    var codecDelay = ReadUnsignedInteger(payload[element.PayloadOffset..(element.PayloadOffset + element.PayloadLength)]);
                    if (codecDelay > long.MaxValue) throw new InvalidDataException();
                    state.CodecDelaySeconds = (double)codecDelay / 1_000_000_000d;
                    break;
            }
            offset = element.NextOffset;
        }
    }

    private static void ParseWebmTracks(ReadOnlySpan<byte> payload, WebmScanState state)
    {
        var offset = 0;
        while (offset < payload.Length)
        {
            var element = ReadElement(payload, offset, payload.Length);
            if (element.Id != 0xAE) { offset = element.NextOffset; continue; }
            var trackPayload = payload[element.PayloadOffset..(element.PayloadOffset + element.PayloadLength)];
            ulong? number = null;
            var isAudio = false;
            var isOpus = false;
            var hasAudioSettings = false;
            var trackOffset = 0;
            while (trackOffset < trackPayload.Length)
            {
                var trackElement = ReadElement(trackPayload, trackOffset, trackPayload.Length);
                var value = trackPayload[trackElement.PayloadOffset..(trackElement.PayloadOffset + trackElement.PayloadLength)];
                switch (trackElement.Id)
                {
                    case 0xD7: number = ReadUnsignedInteger(value); break;
                    case 0x83: isAudio = ReadUnsignedInteger(value) == 2; break;
                    case 0x86: isOpus = value.SequenceEqual("A_OPUS"u8); break;
                    case 0xE1: hasAudioSettings = true; break;
                }
                trackOffset = trackElement.NextOffset;
            }
            if (number is > 0 and <= uint.MaxValue && isAudio && isOpus && hasAudioSettings)
                state.AudioTrackNumber ??= (uint)number.Value;
            offset = element.NextOffset;
        }
    }

    private static void ParseWebmCluster(ReadOnlySpan<byte> payload, WebmScanState state)
    {
        var offset = 0;
        long? clusterTimecode = null;
        while (offset < payload.Length)
        {
            var element = ReadElement(payload, offset, payload.Length);
            var value = payload[element.PayloadOffset..(element.PayloadOffset + element.PayloadLength)];
            if (element.Id == 0xE7)
            {
                var timecode = ReadUnsignedInteger(value);
                if (timecode > long.MaxValue) throw new InvalidDataException();
                clusterTimecode = (long)timecode;
            }
            else if (element.Id == 0xA3)
            {
                if (clusterTimecode is null) throw new InvalidDataException();
                ParseWebmBlock(value, clusterTimecode.Value, null, state);
            }
            else if (element.Id == 0xA0)
            {
                if (clusterTimecode is null) throw new InvalidDataException();
                ParseWebmBlockGroup(value, clusterTimecode.Value, state);
            }
            offset = element.NextOffset;
        }
        if (clusterTimecode is null) throw new InvalidDataException();
    }

    private static void ParseWebmBlockGroup(ReadOnlySpan<byte> payload, long clusterTimecode, WebmScanState state)
    {
        var offset = 0;
        ReadOnlySpan<byte> block = default;
        long? duration = null;
        var discardPaddingSeconds = 0d;
        while (offset < payload.Length)
        {
            var element = ReadElement(payload, offset, payload.Length);
            var value = payload[element.PayloadOffset..(element.PayloadOffset + element.PayloadLength)];
            if (element.Id == 0xA1) block = value;
            else if (element.Id == 0x9B)
            {
                var blockDuration = ReadUnsignedInteger(value);
                if (blockDuration == 0 || blockDuration > long.MaxValue) throw new InvalidDataException();
                duration = (long)blockDuration;
            }
            else if (element.Id == 0x75A2)
            {
                var discardPadding = ReadSignedInteger(value);
                discardPaddingSeconds = discardPadding / 1_000_000_000d;
            }
            offset = element.NextOffset;
        }
        if (block.IsEmpty) throw new InvalidDataException();
        ParseWebmBlock(block, clusterTimecode, duration, state, discardPaddingSeconds);
    }

    private static void ParseWebmBlock(ReadOnlySpan<byte> payload, long clusterTimecode, long? blockDuration, WebmScanState state, double discardPaddingSeconds = 0)
    {
        var track = ReadVintValue(payload, out var trackBytes);
        if (track == 0 || track > uint.MaxValue || payload.Length < trackBytes + 3) throw new InvalidDataException();
        var relativeTimecode = BinaryPrimitives.ReadInt16BigEndian(payload[trackBytes..]);
        var flags = payload[trackBytes + 2];
        var packetPayload = payload[(trackBytes + 3)..];
        if (packetPayload.IsEmpty) throw new InvalidDataException();
        if (state.AudioTrackNumber != (uint)track) return;

        var timestamp = checked(clusterTimecode + relativeTimecode);
        if (timestamp < 0) throw new InvalidDataException();
        var timestampSeconds = ConvertTimecodeUnits(timestamp, state.TimecodeScale) - state.CodecDelaySeconds;
        if (double.IsNaN(timestampSeconds) || double.IsNegativeInfinity(timestampSeconds)) throw new InvalidDataException();
        if (double.IsPositiveInfinity(timestampSeconds)) throw new AudioValidationException("audio_duration_exceeded", "Audio exceeds the 10 minute limit.");
        state.AudioBlockSeen = true;
        state.MaxTimestampSeconds = Math.Max(state.MaxTimestampSeconds, timestampSeconds);

        double? packetDuration = null;
        if (blockDuration is { } durationUnits)
            packetDuration = ConvertTimecodeUnits(durationUnits, state.TimecodeScale);
        else if (TryGetOpusDuration(packetPayload, flags, out var opusDuration))
            packetDuration = opusDuration;

        if (packetDuration is not { } seconds || double.IsNaN(seconds) || double.IsInfinity(seconds) || seconds <= 0) return;
        var endSeconds = timestampSeconds + seconds - discardPaddingSeconds;
        if (double.IsNaN(endSeconds) || double.IsInfinity(endSeconds)) throw new InvalidDataException();
        state.HasReliableEnd = true;
        state.MaxEndSeconds = Math.Max(state.MaxEndSeconds, endSeconds);
    }

    private static bool TryGetOpusDuration(ReadOnlySpan<byte> payload, byte flags, out double durationSeconds)
    {
        durationSeconds = 0;
        var lacing = flags & 0x06;
        if (lacing == 0) return TryGetOpusPacketDuration(payload, out durationSeconds);
        if (payload.IsEmpty) return false;
        var frameCount = payload[0] + 1;
        var offset = 1;
        if (frameCount == 0) return false;
        var frameSizes = new int[frameCount];
        if (lacing == 0x04)
        {
            if ((payload.Length - offset) % frameCount != 0) return false;
            var frameSize = (payload.Length - offset) / frameCount;
            Array.Fill(frameSizes, frameSize);
        }
        else if (lacing == 0x02)
        {
            var remaining = payload.Length - offset;
            for (var index = 0; index < frameCount - 1; index++)
            {
                var size = 0;
                byte part;
                do
                {
                    if (offset >= payload.Length) return false;
                    part = payload[offset++];
                    size = checked(size + part);
                } while (part == 255);
                frameSizes[index] = size;
                remaining -= size;
            }
            if (remaining < 0) return false;
            frameSizes[^1] = remaining;
        }
        else if (lacing == 0x06)
        {
            var firstSize = ReadEbmlSize(payload[offset..], out var firstSizeBytes, out var unknownSize);
            if (unknownSize || firstSize is < 1 or > int.MaxValue) return false;
            offset += firstSizeBytes;
            frameSizes[0] = (int)firstSize;
            var remaining = payload.Length - offset - frameSizes[0];
            if (remaining < 0) return false;
            for (var index = 1; index < frameCount - 1; index++)
            {
                var delta = ReadEbmlLacingSigned(payload[offset..], out var deltaBytes);
                offset += deltaBytes;
                var size = checked(frameSizes[index - 1] + delta);
                if (size is < 1 or > int.MaxValue) return false;
                frameSizes[index] = (int)size;
                remaining -= frameSizes[index];
                if (remaining < 0) return false;
            }
            frameSizes[^1] = remaining;
        }
        else return false;

        for (var index = 0; index < frameSizes.Length; index++)
        {
            if (frameSizes[index] <= 0 || offset + frameSizes[index] > payload.Length) return false;
            if (!TryGetOpusPacketDuration(payload.Slice(offset, frameSizes[index]), out var frameDuration)) return false;
            durationSeconds += frameDuration;
            offset += frameSizes[index];
        }
        return durationSeconds > 0 && double.IsFinite(durationSeconds);
    }

    private static bool TryGetOpusPacketDuration(ReadOnlySpan<byte> payload, out double durationSeconds)
    {
        durationSeconds = 0;
        if (payload.IsEmpty) return false;
        var config = payload[0] >> 3;
        var frameCountCode = payload[0] & 0x03;
        var frames = frameCountCode switch
        {
            0 => 1,
            1 or 2 => 2,
            3 when payload.Length >= 2 && (payload[1] & 0x3F) is > 0 and <= 48 => payload[1] & 0x3F,
            _ => 0
        };
        if (frames == 0) return false;
        double frameMilliseconds;
        if (config <= 11)
        {
            frameMilliseconds = (config % 4) switch
            {
                0 => 10d,
                1 => 20d,
                2 => 40d,
                _ => 60d
            };
        }
        else if (config <= 15)
            frameMilliseconds = (config % 2) == 0 ? 10d : 20d;
        else
        {
            frameMilliseconds = (config & 3) switch
            {
                0 => 2.5d,
                1 => 5d,
                2 => 10d,
                _ => 20d
            };
        }
        durationSeconds = frames * frameMilliseconds / 1_000d;
        return true;
    }

    private static int FindNextCluster(ReadOnlySpan<byte> bytes, int start, int limit)
    {
        for (var offset = start; offset + 4 <= limit; offset++)
        {
            if (bytes[offset] != 0x1F || bytes[offset + 1] != 0x43 || bytes[offset + 2] != 0xB6 || bytes[offset + 3] != 0x75) continue;
            try
            {
                var candidate = ReadElement(bytes, offset, limit);
                if (candidate.Id == 0x1F43B675) return offset;
            }
            catch (InvalidDataException) { }
        }
        return limit;
    }

    private static WebmElement ReadElement(ReadOnlySpan<byte> bytes, int offset, int limit)
    {
        if (offset < 0 || offset >= limit) throw new InvalidDataException();
        var id = ReadEbmlId(bytes[offset..limit], out var idBytes);
        var size = ReadEbmlSize(bytes[(offset + idBytes)..limit], out var sizeBytes, out var unknownSize);
        var payloadOffset = checked(offset + idBytes + sizeBytes);
        var payloadLength = unknownSize ? limit - payloadOffset : checked((int)size);
        var nextOffset = checked(payloadOffset + payloadLength);
        if (payloadLength < 0 || nextOffset > limit) throw new InvalidDataException();
        return new WebmElement(id, payloadOffset, payloadLength, nextOffset, unknownSize);
    }

    private static uint ReadEbmlId(ReadOnlySpan<byte> value, out int bytes)
    {
        if (value.IsEmpty) throw new InvalidDataException();
        var first = value[0];
        var mask = 0x80;
        bytes = 1;
        while (bytes <= 4 && (first & mask) == 0) { mask >>= 1; bytes++; }
        if (bytes > 4 || value.Length < bytes) throw new InvalidDataException();
        uint result = 0;
        for (var index = 0; index < bytes; index++) result = (result << 8) | value[index];
        return result;
    }

    private static ulong ReadUnsignedInteger(ReadOnlySpan<byte> value)
    {
        if (value.IsEmpty || value.Length > 8) throw new InvalidDataException();
        ulong result = 0;
        foreach (var part in value) result = checked((result << 8) | part);
        return result;
    }

    private static long ReadSignedInteger(ReadOnlySpan<byte> value)
    {
        if (value.IsEmpty || value.Length > 8) throw new InvalidDataException();
        long result = value[0] >= 0x80 ? -1 : 0;
        foreach (var part in value) result = checked((result << 8) | part);
        return result;
    }

    private static ulong ReadVintValue(ReadOnlySpan<byte> value, out int bytes)
    {
        var size = ReadEbmlSize(value, out bytes, out var unknown);
        if (unknown) throw new InvalidDataException();
        return (ulong)size;
    }

    private static long ReadEbmlLacingSigned(ReadOnlySpan<byte> value, out int bytes)
    {
        var raw = ReadEbmlSize(value, out bytes, out var unknownSize);
        if (unknownSize) throw new InvalidDataException();
        var bias = (1L << (7 * bytes - 1)) - 1;
        return checked(raw - bias);
    }

    private static double ConvertTimecodeUnits(double units, long scale) => units * scale / 1_000_000_000d;

    private static long ReadEbmlSize(ReadOnlySpan<byte> value, out int bytes, out bool unknown)
    {
        if (value.IsEmpty) throw new InvalidDataException();
        var first = value[0];
        var mask = 0x80;
        bytes = 1;
        while (bytes <= 8 && (first & mask) == 0) { mask >>= 1; bytes++; }
        if (bytes > 8 || value.Length < bytes) throw new InvalidDataException();
        ulong result = (uint)(first & (mask - 1));
        for (var index = 1; index < bytes; index++) result = checked((result << 8) | value[index]);
        unknown = result == ((1UL << (7 * bytes)) - 1);
        if (unknown) return -1;
        if (result > long.MaxValue) throw new InvalidDataException();
        return (long)result;
    }

    private sealed class WebmScanState
    {
        public long TimecodeScale { get; set; } = 1_000_000;
        public double? DurationUnits { get; set; }
        public uint? AudioTrackNumber { get; set; }
        public bool AudioBlockSeen { get; set; }
        public bool HasReliableEnd { get; set; }
        public double CodecDelaySeconds { get; set; }
        public double MaxTimestampSeconds { get; set; }
        public double MaxEndSeconds { get; set; }
    }

    private readonly record struct WebmElement(uint Id, int PayloadOffset, int PayloadLength, int NextOffset, bool UnknownSize);
}
