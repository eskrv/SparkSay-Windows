using System.IO;
using System.Net.Http;
using System.Net.Sockets;
namespace SparkSay;

// What the user is told about an error. SparkSay's own errors say in Russian what to do;
// those of .NET are in English and name files and addresses that mean nothing to the user.
internal static class Failure
{
    private const int SharingViolation = 32, LockViolation = 33, HandleDiskFull = 39, DiskFull = 112;

    // There is no connection, or it was lost on the way.
    internal static bool Offline(Exception ex) => ex is HttpRequestException { StatusCode: null } or HttpIOException
        || ex is IOException { InnerException: SocketException };

    internal static string Text(Exception error)
    {
        for (var ex = error; ex != null; ex = ex.InnerException)
            if (Known(ex) is { } text)
                return text;
        return error is OperationCanceledException or TimeoutException
            ? "Истекло время ожидания. Повторите."
            : "Неожиданная ошибка: " + error.GetBaseException().Message;
    }

    private static string? Known(Exception ex) => ex switch
    {
        _ when Offline(ex) => "Нет связи с сервером. Проверьте подключение и повторите.",
        HttpRequestException { StatusCode: { } code } => $"Сервер ответил ошибкой {(int)code}. Повторите позже.",
        DllNotFoundException or EntryPointNotFoundException or BadImageFormatException =>
            "Не найдена часть SparkSay, которая распознаёт речь. Скачайте SparkSay заново.",
        UnauthorizedAccessException => "Нет доступа к файлам SparkSay.",
        IOException when Code(ex) is SharingViolation or LockViolation => "Файл занят другой программой. Повторите.",
        IOException when Code(ex) is DiskFull or HandleDiskFull => "На диске не хватает места.",
        OutOfMemoryException => "Не хватает памяти. Закройте лишние программы и повторите.",
        // Its message repeats those of the errors inside it.
        AggregateException => null,
        _ => ex.Message.Any(c => c is >= 'А' and <= 'я') ? ex.Message : null
    };
    // The Windows error behind it, if there is one.
    private static int Code(Exception ex) => (ex.HResult & 0xFFFF0000) == 0x80070000 ? ex.HResult & 0xFFFF : 0;
}
