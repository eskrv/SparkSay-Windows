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
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] private static extern void tinyasr_session_free(IntPtr session);
    private IntPtr model, session;
    private bool reusable;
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
            throw new InvalidOperationException(Encoding.UTF8.GetString(error).TrimEnd('\0'));
        return loaded;
    }
    internal Transcript Transcript { get; } = new();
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
    internal string LastEventJson { get; private set; } = "[]";
    private void Consume(IntPtr pointer)
    {
        LastEventJson = Marshal.PtrToStringUTF8(pointer) ?? throw new InvalidOperationException("Native result missing");
        Transcript.Consume(LastEventJson);
    }
    public void Dispose()
    {
        if (session != IntPtr.Zero)
        {
            tinyasr_session_free(session);
            session = IntPtr.Zero;
        }
        if (model != IntPtr.Zero)
        {
            lock (CacheGate)
            {
                if (reusable && cached == IntPtr.Zero)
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
