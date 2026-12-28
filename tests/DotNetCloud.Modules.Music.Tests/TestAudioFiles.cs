using System.Text;

namespace DotNetCloud.Modules.Music.Tests;

/// <summary>
/// Builds small synthetic audio files so metadata extraction and import paths can be tested
/// without shipping binary fixtures.
/// </summary>
internal static class TestAudioFiles
{
    /// <summary>
    /// Builds an MP3 with a valid ID3v2.3 APIC frame carrying <paramref name="imageData"/>,
    /// followed by 50 CBR MPEG-1 Layer III frames (128 kbps, 44.1 kHz).
    /// </summary>
    public static byte[] BuildMp3WithEmbeddedPng(byte[] imageData)
    {
        var titleFrame = BuildId3v23Frame("TIT2", [0x00, .. Encoding.ASCII.GetBytes("Tagged Title")]);

        var apicPayload = new List<byte> { 0x00 }; // ISO-8859-1 encoding
        apicPayload.AddRange(Encoding.ASCII.GetBytes("image/png"));
        apicPayload.Add(0x00);
        apicPayload.Add(0x03); // front cover
        apicPayload.Add(0x00); // empty description
        apicPayload.AddRange(imageData);
        var apicFrame = BuildId3v23Frame("APIC", [.. apicPayload]);

        var frames = titleFrame.Concat(apicFrame).ToArray();
        var header = new byte[10];
        header[0] = (byte)'I';
        header[1] = (byte)'D';
        header[2] = (byte)'3';
        header[3] = 3; // v2.3.0
        var size = frames.Length;
        header[6] = (byte)((size >> 21) & 0x7F);
        header[7] = (byte)((size >> 14) & 0x7F);
        header[8] = (byte)((size >> 7) & 0x7F);
        header[9] = (byte)(size & 0x7F);

        return [.. header, .. frames, .. BuildMpegFrames(50)];
    }

    /// <summary>Builds 44.1 kHz MPEG-1 Layer III CBR frames (128 kbps, 417 bytes each).</summary>
    public static byte[] BuildMpegFrames(int frameCount)
    {
        const int frameLength = 417;
        var audio = new byte[frameCount * frameLength];
        for (var i = 0; i < frameCount; i++)
        {
            var offset = i * frameLength;
            audio[offset] = 0xFF;
            audio[offset + 1] = 0xFB;
            audio[offset + 2] = 0x90;
            audio[offset + 3] = 0x00;
        }

        return audio;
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

    private static readonly uint[] OggCrcTable = BuildOggCrcTable();

    private static uint[] BuildOggCrcTable()
    {
        var table = new uint[256];
        for (uint i = 0; i < 256; i++)
        {
            uint r = i << 24;
            for (var j = 0; j < 8; j++)
            {
                r = (r & 0x80000000) != 0 ? (r << 1) ^ 0x04C11DB7 : r << 1;
            }

            table[i] = r;
        }

        return table;
    }

    /// <summary>
    /// Builds a minimal Ogg Vorbis stream: identification header, Xiph comment header (title,
    /// artist and an optional raw <c>METADATA_BLOCK_PICTURE</c> field value) and
    /// <paramref name="audioPages"/> audio pages (44.1 kHz, 2 channels).
    /// </summary>
    public static byte[] BuildOggVorbis(string title, string artist, string? metadataBlockPictureField, int audioPages = 4)
    {
        var output = new MemoryStream();
        const uint serial = 0x1234;
        uint sequence = 0;

        var identification = new byte[30];
        identification[0] = 0x01;
        Encoding.ASCII.GetBytes("vorbis").CopyTo(identification, 1);
        identification[11] = 2; // channels
        BitConverter.GetBytes((uint)44100).CopyTo(identification, 12);
        BitConverter.GetBytes((uint)128000).CopyTo(identification, 20);
        identification[28] = 0xB8; // blocksizes
        identification[29] = 1; // framing bit
        WriteOggPacket(output, 0x02, ref sequence, serial, identification, 0);

        var comments = new List<string> { $"TITLE={title}", $"ARTIST={artist}" };
        if (!string.IsNullOrEmpty(metadataBlockPictureField))
        {
            comments.Add($"METADATA_BLOCK_PICTURE={metadataBlockPictureField}");
        }

        WriteOggPacket(output, 0x00, ref sequence, serial, BuildVorbisCommentPacket(comments), 0);

        var setup = new byte[64];
        setup[0] = 0x05;
        Encoding.ASCII.GetBytes("vorbis").CopyTo(setup, 1);
        WriteOggPacket(output, 0x00, ref sequence, serial, setup, 0);

        var audio = new byte[512];
        new Random(7).NextBytes(audio);
        for (var i = 0; i < audioPages; i++)
        {
            var flags = (byte)(i == audioPages - 1 ? 0x04 : 0x00);
            WriteOggPacket(output, flags, ref sequence, serial, audio, (long)(i + 1) * 4096);
        }

        return output.ToArray();
    }

    /// <summary>
    /// Builds a FLAC <c>PICTURE</c> block body (no metadata-block header) truncated to
    /// <paramref name="imageBytes"/> bytes of payload, base64-encoded as stored in a Xiph comment.
    /// </summary>
    public static string BuildMetadataBlockPictureBase64(int imageBytes, bool prependBlockHeader = false)
    {
        using var body = new MemoryStream();
        void Be32(uint value)
        {
            body.WriteByte((byte)(value >> 24));
            body.WriteByte((byte)(value >> 16));
            body.WriteByte((byte)(value >> 8));
            body.WriteByte((byte)value);
        }

        Be32(3); // front cover
        var mime = Encoding.ASCII.GetBytes("image/jpeg");
        Be32((uint)mime.Length);
        body.Write(mime);
        Be32(0); // description length
        Be32(500);
        Be32(500);
        Be32(24);
        Be32(0);
        Be32((uint)imageBytes);
        body.Write(new byte[imageBytes]);

        var picture = body.ToArray();
        if (prependBlockHeader)
        {
            // Some taggers (ffmpeg) keep the 4-byte FLAC metadata-block header in the field.
            var header = new byte[] { 0x86, (byte)(picture.Length >> 16), (byte)(picture.Length >> 8), (byte)picture.Length };
            picture = [.. header, .. picture];
        }

        return Convert.ToBase64String(picture);
    }

    private static byte[] BuildVorbisCommentPacket(List<string> comments)
    {
        var packet = new MemoryStream();
        packet.WriteByte(0x03);
        packet.Write(Encoding.ASCII.GetBytes("vorbis"));
        var vendor = Encoding.ASCII.GetBytes("dnc-tests");
        packet.Write(BitConverter.GetBytes((uint)vendor.Length));
        packet.Write(vendor);
        packet.Write(BitConverter.GetBytes((uint)comments.Count));
        foreach (var comment in comments)
        {
            var bytes = Encoding.UTF8.GetBytes(comment);
            packet.Write(BitConverter.GetBytes((uint)bytes.Length));
            packet.Write(bytes);
        }

        packet.WriteByte(0x01); // framing bit
        return packet.ToArray();
    }

    private static void WriteOggPacket(Stream output, byte firstPageFlags, ref uint sequence, uint serial, byte[] packet, long granule)
    {
        const int MaxPageData = 255 * 255;
        var offset = 0;
        var first = true;
        do
        {
            var length = Math.Min(MaxPageData, packet.Length - offset);
            var last = offset + length >= packet.Length;
            var lacing = new List<byte>();
            var remaining = length;
            while (remaining >= 255)
            {
                lacing.Add(255);
                remaining -= 255;
            }

            if (last)
            {
                lacing.Add((byte)remaining);
            }

            var flags = (byte)0;
            if (first)
            {
                flags |= firstPageFlags;
            }
            else
            {
                flags |= 0x01; // continued packet
            }

            var data = packet.AsSpan(offset, length).ToArray();
            var page = new byte[27 + lacing.Count + data.Length];
            page[0] = (byte)'O';
            page[1] = (byte)'g';
            page[2] = (byte)'g';
            page[3] = (byte)'S';
            page[5] = flags;
            BitConverter.GetBytes(last ? granule : -1).CopyTo(page, 6);
            BitConverter.GetBytes(serial).CopyTo(page, 14);
            BitConverter.GetBytes(sequence++).CopyTo(page, 18);
            page[26] = (byte)lacing.Count;
            lacing.CopyTo(page, 27);
            data.CopyTo(page, 27 + lacing.Count);

            uint crc = 0;
            for (var i = 0; i < page.Length; i++)
            {
                var b = i is >= 22 and < 26 ? (byte)0 : page[i];
                crc = (crc << 8) ^ OggCrcTable[((crc >> 24) ^ b) & 0xFF];
            }

            BitConverter.GetBytes(crc).CopyTo(page, 22);
            output.Write(page);

            offset += length;
            first = false;
        }
        while (offset < packet.Length);
    }
}
