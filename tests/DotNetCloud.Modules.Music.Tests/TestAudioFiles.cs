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
}
