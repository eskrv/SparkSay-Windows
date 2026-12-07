using System.IO;
using SparkSay;
using System.Diagnostics;
var timer = Stopwatch.StartNew();
await ModelFiles.DownloadAsync(CancellationToken.None);
ModelFiles.Verify();
Console.WriteLine("Model download and hashes: OK");
using var session = new TinyAsr("en");
Console.WriteLine($"Native model initialization: {timer.ElapsedMilliseconds} ms");
for (int i = 0; i < 20; i++) session.Push(new float[1600]);
var text = session.Finish();
if (!string.IsNullOrWhiteSpace(text)) throw new Exception("Unexpected transcript for silence");
Console.WriteLine("Silence test: OK");

if (args.Length > 0)
{
    using var reader = new BinaryReader(File.OpenRead(args[0]));
    if (new string(reader.ReadChars(4)) != "RIFF")
        throw new InvalidDataException("RIFF");
    reader.ReadUInt32();
    if (new string(reader.ReadChars(4)) != "WAVE")
        throw new InvalidDataException("WAVE");
    byte[]? pcm = null;
    bool valid = false;
    while (reader.BaseStream.Position + 8 <= reader.BaseStream.Length)
    {
        string id = new string(reader.ReadChars(4));
        int size = reader.ReadInt32();
        long next = reader.BaseStream.Position + size + (size % 2);
        if (size < 0 || next > reader.BaseStream.Length + 1)
            throw new InvalidDataException("WAV size");
        if (id == "fmt ")
        {
            int encoding = reader.ReadUInt16(), channels = reader.ReadUInt16(), rate = reader.ReadInt32();
            reader.ReadInt32();
            reader.ReadUInt16();
            int bits = reader.ReadUInt16();
            valid = encoding == 1 && channels == 1 && rate == 16000 && bits == 16;
        }
        else if (id == "data")
        {
            pcm = reader.ReadBytes(size);
            break;
        }
        reader.BaseStream.Position = next;
    }
    if (!valid || pcm == null)
        throw new InvalidDataException("Expected PCM16 mono 16k");
    using var speech = new TinyAsr("");
    for (int i = 0; i < pcm.Length; i += 3200)
    {
        int count = Math.Min(3200, pcm.Length - i) / 2;
        var samples = new float[count];
        for (int j = 0; j < count; j++)
            samples[j] = BitConverter.ToInt16(pcm, i + j * 2) / 32768f;
        speech.Push(samples);
    }
    for (int i = 0; i < 8; i++)
        speech.Push(new float[1600]);
    var result = speech.Finish();
    Console.WriteLine("Russian synthetic fixture: " + result);
    if (args.Length > 1)
    {
        if (!result.Contains(args[1], StringComparison.OrdinalIgnoreCase))
            throw new Exception("Expected test phrase not found");
    }
    else if (!result.Contains("распознав", StringComparison.OrdinalIgnoreCase)
        || !result.Contains("интернет", StringComparison.OrdinalIgnoreCase))
        throw new Exception("Russian recognition did not match known fixture");
    Console.WriteLine("TinyASR Russian speech: PASS");
}