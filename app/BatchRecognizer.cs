using System.IO;
using Whisper.net;
using SherpaOnnx;

namespace SparkSay;

/// Non-streaming speech models. The microphone data stays in bounded memory,
/// and text arrives only after FinishAsync. Native decoding never writes audio.
internal sealed class BatchRecognizer : IDisposable
{
    private const int SampleRate = 16000;
    internal const int MaximumSamples = 15 * 60 * SampleRate;
    private const int MinimumSamples = 320;
    private readonly BatchModelSpec model;
    private readonly string directory;
    private readonly string language;
    private readonly List<float[]> buffers = new();
    private int count;
    private bool disposed, finished;
    private WhisperFactory? whisper;
    private OfflineRecognizer? sherpa;
    internal BatchRecognizer(BatchModelSpec spec, string language, string? root = null, CancellationToken token = default)
    {
        model = AdditionalModels.Find(spec.Id) ?? throw new ArgumentException("Неизвестная модель");
        this.language = language ?? "";
        directory = AdditionalModels.Verify(model, root, token);
        token.ThrowIfCancellationRequested();
        var threads = Math.Clamp(Environment.ProcessorCount / 2, 2, 4);
        try
        {
            if (model.Engine == BatchEngine.Whisper)
            {
                var opts = WhisperFactoryOptions.Default; opts.UseGpu = false;
                whisper = WhisperFactory.FromPath(Path.Combine(directory, model.Artifacts[0].FileName), opts);
            }
            else
            {
                var config = new OfflineRecognizerConfig();
                config.FeatConfig.SampleRate = SampleRate; config.FeatConfig.FeatureDim = model.Engine == BatchEngine.GigaAM ? 64 : 80;
                config.ModelConfig.Tokens = Path.Combine(directory, "tokens.txt"); config.ModelConfig.Provider = "cpu"; config.ModelConfig.NumThreads = threads; config.ModelConfig.Debug = 0;
                config.DecodingMethod = "greedy_search";
                if (model.Engine == BatchEngine.GigaAM) config.ModelConfig.NeMoCtc.Model = Path.Combine(directory, "model.int8.onnx");
                else
                {
                    config.ModelConfig.Transducer.Encoder = Path.Combine(directory, "encoder.int8.onnx");
                    config.ModelConfig.Transducer.Decoder = Path.Combine(directory, "decoder.int8.onnx");
                    config.ModelConfig.Transducer.Joiner = Path.Combine(directory, "joiner.int8.onnx"); config.ModelConfig.ModelType = "nemo_transducer";
                }
                sherpa = new OfflineRecognizer(config);
            }
        }
        catch { Dispose(); throw; }
    }
    internal void Push(float[] samples)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (finished) throw new InvalidOperationException("Запись уже завершена");
        if (samples.Length > MaximumSamples - count) throw new InvalidOperationException("Достигнут предел записи: 15 минут.");
        if (samples.Any(x => !float.IsFinite(x))) throw new InvalidDataException("Некорректные аудиоданные");
        if (samples.Length > 0) { buffers.Add((float[])samples.Clone()); count += samples.Length; }
    }
    internal async Task<string> FinishAsync(CancellationToken token = default)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (finished) throw new InvalidOperationException("Запись уже завершена"); finished = true;
        token.ThrowIfCancellationRequested();
        if (count < MinimumSamples) return "";
        var audio = new float[count]; int pos = 0; foreach (var b in buffers) { Array.Copy(b, 0, audio, pos, b.Length); pos += b.Length; Array.Clear(b); }
        buffers.Clear();
        try
        {
            var parts = new List<string>();
            int max = (model.Engine == BatchEngine.Parakeet ? 20 : 30) * SampleRate;
            for (int offset = 0; offset < audio.Length;)
            {
                token.ThrowIfCancellationRequested(); int length = SegmentLength(audio, offset, max);
                if (length < MinimumSamples) break;
                if (HasSignal(audio.AsSpan(offset, length)))
                {
                    var samples = audio.AsSpan(offset, length).ToArray();
                    try
                    {
                        if (whisper != null)
                        {
                            var builder = whisper.CreateBuilder().WithThreads(Math.Clamp(Environment.ProcessorCount / 2, 2, 4)).WithNoContext();
                            if (string.IsNullOrWhiteSpace(language) || language == "auto") builder.WithLanguageDetection(); else builder.WithLanguage(language);
                            await using var processor = builder.Build();
                            await foreach (var segment in processor.ProcessAsync(samples, token).ConfigureAwait(false))
                            {
                                if (!string.IsNullOrWhiteSpace(segment.Text)) parts.Add(segment.Text.Trim());
                            }
                        }
                        else if (sherpa != null)
                        {
                            using var stream = sherpa.CreateStream(); stream.AcceptWaveform(SampleRate, samples); sherpa.Decode(stream);
                            token.ThrowIfCancellationRequested(); var text = stream.Result.Text;
                            if (!string.IsNullOrWhiteSpace(text)) parts.Add(text.Trim());
                        }
                        else throw new InvalidOperationException("Движок модели недоступен");
                    }
                    finally { Array.Clear(samples); }
                }
                offset += length;
            }
            token.ThrowIfCancellationRequested(); return string.Join(" ", parts);
        }
        finally { Array.Clear(audio); }
    }
    internal static bool HasSignal(ReadOnlySpan<float> samples)
    {
        foreach (var value in samples) if (Math.Abs(value) > .00005f) return true;
        return false;
    }
    internal static int SegmentLength(float[] samples, int offset, int max)
    {
        var remaining = samples.Length - offset; if (remaining <= max) return remaining;
        const int search = 5 * SampleRate, window = 320;
        int chosen = max; double lowest = double.PositiveInfinity;
        for (int start = Math.Max(0, max - search); start + window <= max; start += window)
        {
            double energy = 0; for (int i = start; i < start + window; i++) { var v = samples[offset + i]; energy += v * v; }
            energy += .0001 * (max - start) / search;
            if (energy < lowest) { chosen = start + window / 2; lowest = energy; }
        }
        return Math.Clamp(chosen, 1, max);
    }
    public void Dispose()
    {
        if (disposed) return; disposed = true;
        foreach (var b in buffers) Array.Clear(b); buffers.Clear(); count = 0;
        whisper?.Dispose(); whisper = null; sherpa?.Dispose(); sherpa = null;
    }
}
