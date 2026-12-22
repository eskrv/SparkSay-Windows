using System.IO;
using System.Text;

/// A whisper.cpp model with hand-written weights and three words. It writes the name of the
/// language it was told to use; asked which one it hears, it prefers them in the given order.
/// The file is as long as the real one, because the length is checked before a model is loaded.
internal static class StandInWhisper
{
    private const int State = 8, Vocabulary = 51865, Mels = 80, Bins = 201, AudioContext = 1500, TextContext = 448;
    // Where a multilingual vocabulary of this size keeps its special tokens: the languages follow
    // the start of a transcript in the order of whisper.cpp's own list.
    private const int EndOfText = 50257, Start = 50258;
    private static readonly (string Name, int Id)[] Languages = [("en", 0), ("de", 2), ("ru", 4)];
    private const int Ending = 3;

    internal static void Write(string path, long length, params string[] preferred)
    {
        using var file = File.Create(path);
        using var writer = new BinaryWriter(file);
        writer.Write(0x67676d6c);
        foreach (var value in new[] { Vocabulary, AudioContext, State, 1, 1, TextContext, State, 1, 1, Mels, 1 })
            writer.Write(value);
        writer.Write(Mels);
        writer.Write(Bins);
        writer.Write(new byte[Mels * Bins * sizeof(float)]);
        var words = new[] { " " }.Concat(Languages.Select(l => l.Name)).ToArray();
        writer.Write(words.Length + 1);
        foreach (var word in words)
            Text(word);
        // The rest of the length is one more word, which nothing ever chooses.
        var weights = Weights(preferred);
        long rest = length - file.Position - sizeof(int) - weights.Length;
        writer.Write((int)rest);
        writer.Flush();
        file.Position += rest;
        file.Write(weights);

        void Text(string word)
        {
            writer.Write(word.Length);
            writer.Write(Encoding.ASCII.GetBytes(word));
        }
    }

    private static byte[] Weights(string[] preferred)
    {
        // Each language has a direction of its own, and so has the end of the text. A language
        // token points along its language; the word for it points there too, and to the end.
        var tokens = new float[Vocabulary * State];
        for (int i = 0; i < Languages.Length; i++)
        {
            tokens[(Start + 1 + Languages[i].Id) * State + i] = 10;
            tokens[(1 + i) * State + i] = 10;
            tokens[(1 + i) * State + Ending] = 10;
            tokens[Start * State + i] = preferred.Length - Array.IndexOf(preferred, Languages[i].Name);
        }
        tokens[EndOfText * State + Ending] = 40;

        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        Tensor("encoder.positional_embedding", [State, AudioContext], half: false);
        Tensor("encoder.conv1.weight", [3, Mels, State]);
        Tensor("encoder.conv1.bias", [1, State], half: false);
        Tensor("encoder.conv2.weight", [3, State, State]);
        Tensor("encoder.conv2.bias", [1, State], half: false);
        Norm("encoder.ln_post");
        Block("encoder.blocks.0");
        Tensor("decoder.positional_embedding", [State, TextContext], half: false);
        Tensor("decoder.token_embedding.weight", [State, Vocabulary], values: tokens);
        Norm("decoder.ln");
        // What the earlier tokens said reaches the last one unchanged.
        Block("decoder.blocks.0", passes: true);
        Norm("decoder.blocks.0.cross_attn_ln");
        Attention("decoder.blocks.0.cross_attn", passes: false);
        writer.Flush();
        return stream.ToArray();

        void Block(string name, bool passes = false)
        {
            Norm(name + ".attn_ln");
            Attention(name + ".attn", passes);
            Norm(name + ".mlp_ln");
            Tensor(name + ".mlp.0.weight", [State, 4 * State]);
            Tensor(name + ".mlp.0.bias", [4 * State], half: false);
            Tensor(name + ".mlp.2.weight", [4 * State, State]);
            Tensor(name + ".mlp.2.bias", [State], half: false);
        }
        void Attention(string name, bool passes)
        {
            var through = new float[State * State];
            for (int i = 0; passes && i < State; i++)
                through[i * State + i] = 1;
            foreach (var part in new[] { "query", "key", "value", "out" })
            {
                Tensor($"{name}.{part}.weight", [State, State], values: part is "value" or "out" ? through : null);
                if (part != "key")
                    Tensor($"{name}.{part}.bias", [State], half: false);
            }
        }
        void Norm(string name)
        {
            Tensor(name + ".weight", [State], half: false, values: Enumerable.Repeat(1f, State).ToArray());
            Tensor(name + ".bias", [State], half: false);
        }
        void Tensor(string name, int[] shape, bool half = true, float[]? values = null)
        {
            writer.Write(shape.Length);
            writer.Write(name.Length);
            writer.Write(half ? 1 : 0);
            foreach (var side in shape)
                writer.Write(side);
            writer.Write(Encoding.ASCII.GetBytes(name));
            foreach (var value in values ?? new float[shape.Aggregate((a, b) => a * b)])
            {
                if (half)
                    writer.Write((Half)value);
                else
                    writer.Write(value);
            }
        }
    }
}
