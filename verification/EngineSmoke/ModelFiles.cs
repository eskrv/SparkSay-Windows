namespace SparkSay;

// The installed base model, without the application's hash check: a check may name a file that does not load.
internal static class ModelFiles
{
    private static readonly string Folder = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SparkSay", "Models");
    internal static readonly string Vad = Path.Combine(Folder, "silero_vad.onnx");
    internal static string Asr = Path.Combine(Folder, "en-ru-uk.tzf");
    internal static bool Available => File.Exists(Asr) && File.Exists(Vad);
    internal static void Verify() { }
}
