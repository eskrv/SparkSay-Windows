using System.Diagnostics;
using System.IO;
namespace SparkSay;

// Microsoft's Visual C++ package. Only whisper.cpp needs it; most computers have it, and it
// is not in SparkSay's folder: its files may not be passed on with a program under the GPL.
internal static class VisualCpp
{
    internal const string Download = "https://aka.ms/vc14/vc_redist.x64.exe";
    // whisper.cpp was built with this version, and an older package may crash it.
    private static readonly Version Needed = new(14, 44);
    // The checks look elsewhere.
    internal static string Folder { get; set; } = Environment.SystemDirectory;

    internal static bool Ready => new[] { "vcruntime140.dll", "vcruntime140_1.dll", "msvcp140.dll", "vcomp140.dll" }.All(name =>
    {
        var file = Path.Combine(Folder, name);
        if (!File.Exists(file))
            return false;
        var found = FileVersionInfo.GetVersionInfo(file);
        return new Version(found.FileMajorPart, found.FileMinorPart) >= Needed;
    });
    internal static bool MissingFor(string modelId) => AdditionalModels.Find(modelId)?.Engine == BatchEngine.Whisper && !Ready;
}
