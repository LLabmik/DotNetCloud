using System.Text;
using DotNetCloud.Modules.Music.Data.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace DotNetCloud.Modules.Music.Tests;

/// <summary>
/// Covers the corrupt-ID3v2 fallback: an embedded-art (APIC) frame with a payload shorter than
/// 5 bytes makes TagLib reject the whole file. Metadata extraction must still return the audio
/// properties (duration/bitrate/sample rate) by re-reading the payload with the tag skipped.
/// </summary>
[TestClass]
public sealed class MusicMetadataServiceTests
{
    private static string WriteTempFile(byte[] content)
    {
        var path = Path.Combine(Path.GetTempPath(), $"dnc-music-{Guid.NewGuid():N}.mp3");
        File.WriteAllBytes(path, content);
        return path;
    }

    [TestMethod]
    public void ExtractMetadata_CorruptPictureFrame_StillReadsDurationFromPath()
    {
        var path = WriteTempFile(BuildMp3WithCorruptPictureFrame());
        try
        {
            var service = new MusicMetadataService(NullLogger<MusicMetadataService>.Instance);

            var metadata = service.ExtractMetadata(path);

            Assert.IsNotNull(metadata, "The audio-only fallback should still return metadata.");
            Assert.IsTrue(metadata.DurationTicks > 0, "Duration must be recovered from the audio payload.");
            Assert.IsTrue(metadata.Bitrate is > 0, "Bitrate must be recovered from the audio payload.");
            Assert.AreEqual(Path.GetFileNameWithoutExtension(path), metadata.Title,
                "With the tag skipped, the title falls back to the file name.");
        }
        finally
        {
            File.Delete(path);
        }
    }

    [TestMethod]
    public void ExtractMetadata_CorruptPictureFrame_StillReadsDurationFromStream()
    {
        var bytes = BuildMp3WithCorruptPictureFrame();
        using var stream = new MemoryStream(bytes);
        var service = new MusicMetadataService(NullLogger<MusicMetadataService>.Instance);

        var metadata = service.ExtractMetadata(stream, "audio/mpeg", "track.mp3");

        Assert.IsNotNull(metadata);
        Assert.IsTrue(metadata.DurationTicks > 0, "Duration must be recovered from the audio payload.");
        Assert.AreEqual("track", metadata.Title);
    }

    /// <summary>
    /// Some encoders leave junk between the ID3v2 tag and the first MPEG frame. TagLib parses the
    /// tags but cannot find the frame stream, so it reports a zero duration/bitrate. The MPEG frame
    /// chain must then be walked directly to recover the duration.
    /// </summary>
    [TestMethod]
    public void TryReadMpegAudioInfo_JunkBeforeAudioFrames_MeasuresFrameChain()
    {
        var bytes = BuildMp3WithJunkBeforeFrames();
        using var stream = new MemoryStream(bytes);
        var service = new MusicMetadataService(NullLogger<MusicMetadataService>.Instance);

        var info = service.TryReadMpegAudioInfo(stream);

        Assert.IsNotNull(info, "The frame chain must be located behind the junk.");
        // 50 frames x 1152 samples at 44.1 kHz
        var expected = 50L * 1152 * TimeSpan.TicksPerSecond / 44100;
        Assert.AreEqual(expected, info.DurationTicks, "Duration must come from the frame count.");
        Assert.AreEqual(128000, info.Bitrate, "Bitrate must come from the first frame header.");
        Assert.AreEqual(44100, info.SampleRate, "Sample rate must come from the first frame header.");
        Assert.AreEqual(2, info.Channels, "Channel count must come from the first frame header.");
    }

    [TestMethod]
    public void ExtractMetadata_JunkBeforeAudioFrames_StillReturnsDuration()
    {
        var path = WriteTempFile(BuildMp3WithJunkBeforeFrames());
        try
        {
            var service = new MusicMetadataService(NullLogger<MusicMetadataService>.Instance);

            var metadata = service.ExtractMetadata(path);

            Assert.IsNotNull(metadata, "Metadata must be returned even when TagLib reports no duration.");
            Assert.IsTrue(metadata.DurationTicks > 0, "Duration must be recovered by walking the MPEG frames.");
        }
        finally
        {
            File.Delete(path);
        }
    }

    [TestMethod]
    public void ExtractMetadata_JunkBeforeAudioFrames_StillReturnsDurationFromStream()
    {
        var bytes = BuildMp3WithJunkBeforeFrames();
        using var stream = new MemoryStream(bytes);
        var service = new MusicMetadataService(NullLogger<MusicMetadataService>.Instance);

        var metadata = service.ExtractMetadata(stream, "audio/mpeg", "junk-track.mp3");

        Assert.IsNotNull(metadata);
        Assert.IsTrue(metadata.DurationTicks > 0, "Duration must be recovered by walking the MPEG frames.");
    }

    /// <summary>
    /// A FLAC file whose metadata blocks are truncated makes TagLib throw. The STREAMINFO block
    /// must still be read directly so the track gets a real duration (and is not re-parsed on
    /// every later scan because DurationTicks == 0).
    /// </summary>
    [TestMethod]
    public void ExtractMetadata_FlacWithTruncatedMetadataBlock_ReadsDurationFromStreamInfo()
    {
        var path = Path.Combine(Path.GetTempPath(), $"dnc-music-{Guid.NewGuid():N}.flac");
        File.WriteAllBytes(path, BuildFlacWithTruncatedPictureBlock());
        try
        {
            var service = new MusicMetadataService(NullLogger<MusicMetadataService>.Instance);

            var metadata = service.ExtractMetadata(path);

            Assert.IsNotNull(metadata, "The STREAMINFO fallback should still return metadata.");
            Assert.AreEqual(10 * TimeSpan.TicksPerSecond, metadata.DurationTicks,
                "Duration must come from the STREAMINFO sample count / sample rate.");
            Assert.AreEqual(44100, metadata.SampleRate);
            Assert.AreEqual(2, metadata.Channels);
            Assert.AreEqual(Path.GetFileNameWithoutExtension(path), metadata.Title,
                "Without readable tags, the title falls back to the file name.");
        }
        finally
        {
            File.Delete(path);
        }
    }

    [TestMethod]
    public void TryReadFlacStreamInfo_ValidStreamInfo_ReturnsDurationAndFormat()
    {
        using var stream = new MemoryStream(BuildFlacStreamInfo(48000, 2, 48000 * 30, isLastBlock: true, tail: []));
        var service = new MusicMetadataService(NullLogger<MusicMetadataService>.Instance);

        var info = service.TryReadFlacStreamInfo(stream);

        Assert.IsNotNull(info, "A FLAC STREAMINFO block must be parsed.");
        Assert.AreEqual(30 * TimeSpan.TicksPerSecond, info.DurationTicks);
        Assert.AreEqual(48000, info.SampleRate);
        Assert.AreEqual(2, info.Channels);
        Assert.IsTrue(info.Bitrate > 0, "Average bitrate must be derived from the file length.");
    }

    /// <summary>
    /// A FLAC container can never hold an MPEG frame chain. The MPEG walker buffers up to 256 MB,
    /// so it must refuse to run on FLAC — otherwise a FLAC TagLib rejected is scanned as MPEG and
    /// costs seconds per track (the FLAC import hot spot).
    /// </summary>
    [TestMethod]
    public void TryReadMpegAudioInfo_FlacContainer_DoesNotWalkFrames()
    {
        // FLAC magic + STREAMINFO, then a payload that contains a valid MPEG frame chain.
        var flac = BuildFlacStreamInfo(44100, 2, 44100, isLastBlock: true, tail: TestAudioFiles.BuildMpegFrames(10));
        using var stream = new MemoryStream(flac);
        var service = new MusicMetadataService(NullLogger<MusicMetadataService>.Instance);

        var info = service.TryReadMpegAudioInfo(stream);

        Assert.IsNull(info, "MPEG frame walking must be skipped for a FLAC container.");
    }

    /// <summary>
    /// Metadata and embedded art are read in one pass; the art bytes must match the embedded payload
    /// so the importer can cache them without opening the file a second time.
    /// </summary>
    [TestMethod]
    public void ExtractMetadataAndArt_EmbeddedPicture_ReturnsArtInSamePass()
    {
        var pngPayload = new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x01, 0x02, 0x03 };
        var path = Path.Combine(Path.GetTempPath(), $"dnc-music-{Guid.NewGuid():N}.mp3");
        File.WriteAllBytes(path, TestAudioFiles.BuildMp3WithEmbeddedPng(pngPayload));
        try
        {
            var service = new MusicMetadataService(NullLogger<MusicMetadataService>.Instance);

            var result = service.ExtractMetadataAndArt(path);

            Assert.IsNotNull(result);
            Assert.IsTrue(result.Value.Metadata.HasEmbeddedArt, "The metadata must report embedded art.");
            Assert.IsNotNull(result.Value.Art, "The embedded picture must be returned in the same pass.");
            CollectionAssert.AreEqual(pngPayload, result.Value.Art!.Value.Data);
            Assert.AreEqual("image/png", result.Value.Art!.Value.MimeType);
        }
        finally
        {
            File.Delete(path);
        }
    }

    /// <summary>
    /// Ogg Vorbis stores cover art as a base64 <c>METADATA_BLOCK_PICTURE</c> Xiph comment field.
    /// Some taggers (ffmpeg) keep the FLAC metadata-block header in the field, which TagLib#'s
    /// picture parser rejects. Reading the picture must then cost only the artwork — not the tags
    /// or the duration — otherwise the track imported with no metadata and DurationTicks = 0 and
    /// was re-parsed on every later scan.
    /// </summary>
    [TestMethod]
    public void ExtractMetadataAndArt_OggWithForeignPictureRecord_KeepsTagsAndDuration()
    {
        var pictureField = TestAudioFiles.BuildMetadataBlockPictureBase64(imageBytes: 256, prependBlockHeader: true);
        var path = Path.Combine(Path.GetTempPath(), $"dnc-music-{Guid.NewGuid():N}.ogg");
        File.WriteAllBytes(path, TestAudioFiles.BuildOggVorbis("Ogg Title", "Ogg Artist", pictureField));
        try
        {
            var service = new MusicMetadataService(NullLogger<MusicMetadataService>.Instance);

            var result = service.ExtractMetadataAndArt(path);

            Assert.IsNotNull(result, "A rejected picture record must not discard the metadata pass.");
            Assert.AreEqual("Ogg Title", result.Value.Metadata.Title);
            Assert.AreEqual("Ogg Artist", result.Value.Metadata.Artist);
            Assert.IsTrue(result.Value.Metadata.DurationTicks > 0, "Duration must still be read from the Ogg stream.");
            Assert.IsNull(result.Value.Art);
            Assert.IsFalse(result.Value.Metadata.HasEmbeddedArt);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [TestMethod]
    public void ExtractMetadataAndArt_OggWithValidPictureRecord_ReturnsArtAndTags()
    {
        var pictureField = TestAudioFiles.BuildMetadataBlockPictureBase64(imageBytes: 256);
        var path = Path.Combine(Path.GetTempPath(), $"dnc-music-{Guid.NewGuid():N}.ogg");
        File.WriteAllBytes(path, TestAudioFiles.BuildOggVorbis("Ogg Title", "Ogg Artist", pictureField));
        try
        {
            var service = new MusicMetadataService(NullLogger<MusicMetadataService>.Instance);

            var result = service.ExtractMetadataAndArt(path);

            Assert.IsNotNull(result);
            Assert.AreEqual("Ogg Title", result.Value.Metadata.Title);
            Assert.AreEqual("Ogg Artist", result.Value.Metadata.Artist);
            Assert.IsTrue(result.Value.Metadata.DurationTicks > 0);
            Assert.IsTrue(result.Value.Metadata.HasEmbeddedArt);
            Assert.IsNotNull(result.Value.Art);
            Assert.AreEqual(256, result.Value.Art!.Value.Data.Length);
            Assert.AreEqual("image/jpeg", result.Value.Art!.Value.MimeType);
        }
        finally
        {
            File.Delete(path);
        }
    }

    /// <summary>
    /// Builds an MP3 whose ID3v2.3 tag is followed by junk (as written by some encoders) before the
    /// first MPEG frame, so TagLib cannot locate the frame chain.
    /// </summary>
    private static byte[] BuildMp3WithJunkBeforeFrames()
    {
        var titleFrame = BuildId3v23Frame("TIT2", [0x00, .. Encoding.ASCII.GetBytes("Tagged Title")]);
        var header = new byte[10];
        header[0] = (byte)'I';
        header[1] = (byte)'D';
        header[2] = (byte)'3';
        header[3] = 3; // v2.3.0
        header[5] = 0; // no flags
        var size = titleFrame.Length;
        header[6] = (byte)((size >> 21) & 0x7F);
        header[7] = (byte)((size >> 14) & 0x7F);
        header[8] = (byte)((size >> 7) & 0x7F);
        header[9] = (byte)(size & 0x7F);

        // Junk with no MPEG sync bytes, so the frame scan has to skip over it.
        var junk = new byte[512];
        for (var i = 0; i < junk.Length; i++)
        {
            junk[i] = (byte)(0x11 + (i % 7));
        }

        const int frameCount = 50;
        const int frameLength = 417; // 144 * 128000 / 44100
        var audio = new byte[frameCount * frameLength];
        for (var i = 0; i < frameCount; i++)
        {
            var offset = i * frameLength;
            // MPEG-1 Layer III, no CRC, 128 kbps, 44.1 kHz, no padding
            audio[offset] = 0xFF;
            audio[offset + 1] = 0xFB;
            audio[offset + 2] = 0x90;
            audio[offset + 3] = 0x00;
        }

        return [.. header, .. titleFrame, .. junk, .. audio];
    }

    /// <summary>
    /// Builds a minimal MP3: ID3v2.3 tag (valid TIT2 + 1-byte APIC payload) followed by
    /// 50 CBR MPEG-1 Layer III frames at 128 kbps / 48 kHz (384 bytes each).
    /// </summary>
    private static byte[] BuildMp3WithCorruptPictureFrame()
    {
        var titleFrame = BuildId3v23Frame("TIT2", [0x00, .. Encoding.ASCII.GetBytes("Tagged Title")]);
        var corruptApicFrame = BuildId3v23Frame("APIC", [0x00]);

        var frames = titleFrame.Concat(corruptApicFrame).ToArray();
        var header = new byte[10];
        header[0] = (byte)'I';
        header[1] = (byte)'D';
        header[2] = (byte)'3';
        header[3] = 3; // v2.3.0
        header[4] = 0;
        header[5] = 0; // no flags
        var size = frames.Length;
        header[6] = (byte)((size >> 21) & 0x7F);
        header[7] = (byte)((size >> 14) & 0x7F);
        header[8] = (byte)((size >> 7) & 0x7F);
        header[9] = (byte)(size & 0x7F);

        const int frameCount = 50;
        const int frameLength = 384; // 144 * 128000 / 48000
        var audio = new byte[frameCount * frameLength];
        for (var i = 0; i < frameCount; i++)
        {
            var offset = i * frameLength;
            // MPEG-1 Layer III, no CRC, 128 kbps, 48 kHz, no padding
            audio[offset] = 0xFF;
            audio[offset + 1] = 0xFB;
            audio[offset + 2] = 0x90;
            audio[offset + 3] = 0x64;
        }

        return [.. header, .. frames, .. audio];
    }

    private static byte[] BuildId3v23Frame(string id, byte[] payload)
    {
        var frame = new byte[10 + payload.Length];
        Encoding.ASCII.GetBytes(id).CopyTo(frame, 0);
        frame[4] = (byte)(payload.Length >> 24);
        frame[5] = (byte)(payload.Length >> 16);
        frame[6] = (byte)(payload.Length >> 8);
        frame[7] = (byte)payload.Length;
        frame[8] = 0;
        frame[9] = 0;
        payload.CopyTo(frame, 10);
        return frame;
    }

    /// <summary>
    /// Builds a FLAC header: "fLaC" + STREAMINFO (optionally marked last) + tail bytes.
    /// </summary>
    private static byte[] BuildFlacStreamInfo(
        int sampleRate, int channels, long totalSamples, bool isLastBlock, byte[] tail)
    {
        var streamInfo = new byte[34];
        streamInfo[0] = 0x10; // min block size 4096 (not parsed)
        streamInfo[1] = 0x00;
        streamInfo[2] = 0x10; // max block size 4096 (not parsed)
        streamInfo[3] = 0x00;

        const int bitsPerSample = 16;
        streamInfo[10] = (byte)((sampleRate >> 12) & 0xFF);
        streamInfo[11] = (byte)((sampleRate >> 4) & 0xFF);
        streamInfo[12] = (byte)(((sampleRate & 0x0F) << 4)
            | (((channels - 1) & 0x07) << 1)
            | (((bitsPerSample - 1) >> 4) & 0x01));
        streamInfo[13] = (byte)((((bitsPerSample - 1) & 0x0F) << 4)
            | (int)((totalSamples >> 32) & 0x0F));
        streamInfo[14] = (byte)((totalSamples >> 24) & 0xFF);
        streamInfo[15] = (byte)((totalSamples >> 16) & 0xFF);
        streamInfo[16] = (byte)((totalSamples >> 8) & 0xFF);
        streamInfo[17] = (byte)(totalSamples & 0xFF);

        var blockHeader = new byte[4];
        blockHeader[0] = (byte)(isLastBlock ? 0x80 : 0x00); // bit 7 = last block, type 0 = STREAMINFO
        blockHeader[3] = 34; // block length

        return [(byte)'f', (byte)'L', (byte)'a', (byte)'C', .. blockHeader, .. streamInfo, .. tail];
    }

    /// <summary>
    /// Builds a FLAC file whose PICTURE metadata block header claims 100 bytes but the payload is
    /// truncated, so TagLib throws while reading the metadata blocks.
    /// </summary>
    private static byte[] BuildFlacWithTruncatedPictureBlock()
    {
        var flac = BuildFlacStreamInfo(44100, 2, 44100 * 10, isLastBlock: false, tail: []);
        var pictureHeader = new byte[4];
        pictureHeader[0] = 0x86; // last block flag + type 6 (PICTURE)
        pictureHeader[3] = 100;  // claims 100 bytes, only 4 follow
        var truncated = new byte[] { 0x00, 0x00, 0x00, 0x03 };
        return [.. flac, .. pictureHeader, .. truncated];
    }
}
