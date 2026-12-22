using System.IO;
using System.Runtime.InteropServices;
using System.Text;
namespace SparkSay;

internal sealed class TinyAsr : IDisposable
{
    private const string Dll = "tinyasr.dll";
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] private static extern IntPtr tinyasr_load(byte[] model, nuint modelLength, byte[] vad, nuint vadLength, byte[] error, nuint errorLength);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] private static extern void tinyasr_free(IntPtr model);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] private static extern void tinyasr_set_threads(IntPtr model, uint threads);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] private static extern IntPtr tinyasr_session_new(IntPtr model, [MarshalAs(UnmanagedType.LPUTF8Str)] string language, [MarshalAs(UnmanagedType.LPUTF8Str)] string startLanguage, IntPtr clock, uint beam, int lowCpu);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] private static extern IntPtr tinyasr_session_push(IntPtr session, float[] pcm, nuint length);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] private static extern IntPtr tinyasr_session_finish(IntPtr session);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] private static extern void tinyasr_session_abort(IntPtr session);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] private static extern nuint tinyasr_session_kept(IntPtr session);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] private static extern void tinyasr_session_free(IntPtr session);
    private IntPtr model, session;
    private bool reusable;
    // Keeps Abort, on any thread, away from a session that Dispose is freeing. Never held while recognising.
    private readonly object sessionGate = new();
    private volatile bool aborted;
    private static readonly object CacheGate = new();
    private static IntPtr cached;
    private static long expires;
    private const int IdleMilliseconds = 30_000;
    private static readonly System.Threading.Timer CacheTimer = new(_ =>
    {
        lock (CacheGate)
        {
            if (cached == IntPtr.Zero)
                return;
            long remaining = expires - Environment.TickCount64;
            if (remaining > 0)
            {
                CacheTimer!.Change((int)remaining, Timeout.Infinite);
                return;
            }
            tinyasr_free(cached);
            cached = IntPtr.Zero;
        }
    }, null, Timeout.Infinite, Timeout.Infinite);
    internal static void ClearCache()
    {
        lock (CacheGate)
        {
            CacheTimer.Change(Timeout.Infinite, Timeout.Infinite);
            if (cached != IntPtr.Zero)
            {
                tinyasr_free(cached);
                cached = IntPtr.Zero;
            }
        }
    }
    private static IntPtr RentModel()
    {
        lock (CacheGate)
        {
            if (cached != IntPtr.Zero)
            {
                if (Environment.TickCount64 < expires && ModelFiles.Available)
                {
                    var value = cached;
                    cached = IntPtr.Zero;
                    CacheTimer.Change(Timeout.Infinite, Timeout.Infinite);
                    return value;
                }
                tinyasr_free(cached);
                cached = IntPtr.Zero;
            }
        }
        ModelFiles.Verify();
        var a = File.ReadAllBytes(ModelFiles.Asr);
        var v = File.ReadAllBytes(ModelFiles.Vad);
        var error = new byte[1024];
        var loaded = tinyasr_load(a, (nuint)a.Length, v, (nuint)v.Length, error, (nuint)error.Length);
        if (loaded == IntPtr.Zero)
        {
            // The engine gives its reason in English: that is for the journal, not for the user.
            DeliveryLog.Write("recognition:model-load-failed " + Encoding.UTF8.GetString(error).TrimEnd('\0'));
            throw new InvalidOperationException("Модель TinyASR не загрузилась. Скачайте её заново в настройках.");
        }
        return loaded;
    }
    internal Transcript Transcript { get; } = new();
    // For the checks in verification/: the last call's events as they came, and the audio the engine holds.
    internal string LastEvents { get; private set; } = "[]";
    internal int KeptSamples => (int)tinyasr_session_kept(session);
    internal TinyAsr(string language)
    {
        model = RentModel();
        try
        {
            tinyasr_set_threads(model, (uint)Math.Min(4, Environment.ProcessorCount));
            var automatic = string.IsNullOrEmpty(language) || language == "auto";
            session = tinyasr_session_new(model, automatic ? "ru,en" : language, automatic ? "ru" : language, IntPtr.Zero, 4, 0);
            if (session == IntPtr.Zero)
                throw new InvalidOperationException("Не удалось запустить TinyASR");
            Push(new float[1600]);
            Push(new float[1600]);
        }
        catch
        {
            Dispose();
            throw;
        }
    }
    internal void Push(float[] samples) => Consume(tinyasr_session_push(session, samples, (nuint)samples.Length));
    internal string Finish()
    {
        Consume(tinyasr_session_finish(session));
        reusable = true;
        return Transcript.Final;
    }
    // Stops recognition from any thread: a Push or Finish running elsewhere ends soon, and it
    // and every later one throw OperationCanceledException. Harmless when repeated or after Dispose.
    internal void Abort()
    {
        lock (sessionGate)
        {
            aborted = true;
            if (session != IntPtr.Zero)
                tinyasr_session_abort(session);
        }
    }
    private void Consume(IntPtr pointer)
    {
        if (aborted)
            throw new OperationCanceledException("Распознавание остановлено");
        if (pointer == IntPtr.Zero)
        {
            DeliveryLog.Write("recognition:no-result");
            throw new InvalidOperationException("Ошибка распознавания");
        }
        LastEvents = Marshal.PtrToStringUTF8(pointer)!;
        Transcript.Consume(LastEvents);
    }
    public void Dispose()
    {
        IntPtr ended;
        lock (sessionGate)
        {
            ended = session;
            session = IntPtr.Zero;
        }
        if (ended != IntPtr.Zero)
            tinyasr_session_free(ended);
        if (model != IntPtr.Zero)
        {
            lock (CacheGate)
            {
                // Stopping a session leaves the model intact, so the next dictation can take it.
                if ((reusable || aborted) && cached == IntPtr.Zero)
                {
                    cached = model;
                    expires = Environment.TickCount64 + IdleMilliseconds;
                    CacheTimer.Change(IdleMilliseconds, Timeout.Infinite);
                }
                else
                    tinyasr_free(model);
                model = IntPtr.Zero;
            }
        }
    }
}
