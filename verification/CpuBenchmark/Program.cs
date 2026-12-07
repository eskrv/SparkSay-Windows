using SparkSay;
using System.Diagnostics;
using System.Text;
foreach (var path in args)
{
    using var r = new BinaryReader(File.OpenRead(path));
    r.ReadBytes(12);
    byte[]? data = null;
    while (r.BaseStream.Position + 8 <= r.BaseStream.Length)
    {
        var id = Encoding.ASCII.GetString(r.ReadBytes(4));
        int n = r.ReadInt32();
        if (id == "data")
        {
            data = r.ReadBytes(n);
            break;
        }
        r.BaseStream.Position += n + (n % 2);
    }
    if (data == null)
        throw new Exception("Missing data");
    using var a = new TinyAsr("auto");
    var policy = new LiveRevisionPolicy();
    var timer = Stopwatch.StartNew();
    string shown = "", lastPreview = "";
    long lastChange = 0, lastDelivery = 0;
    var gaps = new List<long>();
    int corrections = 0, appends = 0;
    long first = 0;
    var observed = new Dictionary<string, long>();
    var ages = new List<long>();
    var nativeAges = new List<long>();
    for (int i = 0; i < data.Length; i += 2560)
    {
        var samples = new float[Math.Min(2560, data.Length - i) / 2];
        for (int j = 0; j < samples.Length; j++)
            samples[j] = BitConverter.ToInt16(data, i + j * 2) / 32768f;
        long due = (i + samples.Length * 2) / 32;
        int wait = (int)(due - timer.ElapsedMilliseconds);
        if (wait > 0)
            await Task.Delay(wait);
        a.Push(samples);
        var now = timer.ElapsedMilliseconds;
        var preview = a.Transcript.Preview;
        if (preview != lastPreview)
        {
            lastPreview = preview;
            lastChange = now;
        }
        using (var json = System.Text.Json.JsonDocument.Parse(a.LastEventJson))
        {
            foreach (var evt in json.RootElement.EnumerateArray())
            {
                foreach (var key in new[] { "words", "open", "tail" })
                {
                    if (!evt.TryGetProperty(key, out var arr))
                        continue;
                    foreach (var word in arr.EnumerateArray())
                    {
                        var value = word.GetProperty("text").GetString()!;
                        if (!word.TryGetProperty("end", out var end))
                            continue;
                        long audioEnd = (long)(end.GetDouble() * 1000) - 200;
                        if (audioEnd < 0)
                            continue;
                        var k = value + "@" + audioEnd;
                        if (observed.TryAdd(k, now))
                            nativeAges.Add(Math.Max(0, now - audioEnd));
                    }
                }
            }
        }
        var stable = string.Join(" ", a.Transcript.Stable);
        var next = policy.Next(shown, stable, a.Transcript.Final, now);
        if (next != null && next != shown)
        {
            if (first == 0)
                first = now;
            if (lastDelivery > 0)
                gaps.Add(now - lastDelivery);
            lastDelivery = now;
            foreach (var w in next.Split(' ').Skip(shown.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length))
            {
                var hit = observed.Where(x => x.Key.StartsWith(w + "@",
                    StringComparison.Ordinal)).OrderByDescending(x => x.Value).FirstOrDefault();
                if (hit.Key != null)
                    ages.Add(now - hit.Value);
            }
            if (next.StartsWith(shown, StringComparison.Ordinal))
                appends++;
            else
                corrections++;
            shown = next;
        }
    }
    var final = a.Finish();
    nativeAges.Sort();
    ages.Sort();
    Console.WriteLine($"Native word event median={nativeAges.ElementAtOrDefault(nativeAges.Count / 2)}ms; app policy post-event median={ages.ElementAtOrDefault(ages.Count / 2)}ms; approximate sample");
    Console.WriteLine($"{Path.GetFileName(path)} audio={data.Length / 32}ms first={first}ms max-gap={(gaps.Count > 0 ? gaps.Max() : 0)}ms appends={appends} corrections={corrections} final-diff={shown != final} final={final}");
}
