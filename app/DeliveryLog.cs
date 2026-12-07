using System.IO;
namespace SparkSay;

internal static class DeliveryLog
{
    private static readonly object Gate = new();
    internal static void Write(string code)
    {
        try
        {
            lock (Gate)
            {
                var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SparkSay");
                Directory.CreateDirectory(root);
                var path = Path.Combine(root, "delivery.log");
                if (File.Exists(path) && new FileInfo(path).Length > 256 * 1024)
                    File.Move(path, path + ".previous", true);
                File.AppendAllText(path, DateTimeOffset.Now.ToString("O") + " " + code + Environment.NewLine);
            }
        }
        catch { }
    }
}
