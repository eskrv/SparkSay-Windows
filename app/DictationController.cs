using System.Diagnostics;
using System.Windows;
using System.Windows.Threading;
namespace SparkSay;

internal enum DictationPhase
{
    Idle,
    // The microphone is opening while the field is checked and the model is loaded.
    Starting,
    Recording,
    // The last words are recognised and written into the field.
    Finishing
}

// What a dictation needs from the window that shows it. Called on the interface thread.
internal interface IDictationView
{
    void PhaseChanged(DictationPhase phase);
    void ShowStatus(string text);
    void ShowText(string text);
    void ShowLevel(float level);
    // Why the chosen model cannot be used now, or null when it can.
    string? ModelProblem();
    // Keeps a finished phrase in the journal and counts it. Returns what went wrong, or null.
    string? KeepPhrase(string text);
    string? CountPhrase(string text, TimeSpan spoken);
    void Learned(List<(string From, string To)> found);
}

// One dictation after another: from the key press, through the microphone and the
// recogniser, to text confirmed in the field or left on the clipboard. The window shows
// it and the dictation key drives it; neither is needed to understand it.
internal sealed class DictationController : IDisposable
{
    // Everything that belongs to one dictation. A new one starts from nothing, so no
    // state of the previous dictation can leak into it.
    private sealed class Session(bool system)
    {
        // Started with the dictation key, for the field of another program.
        internal bool System { get; } = system;
        internal nint Window { get; } = system ? DesktopTarget.ForegroundWindow() : 0;
        internal Recording Recording { get; } = new();
        internal LiveDelivery Live { get; } = new();
        internal DesktopTarget? Target;
        internal PasteFallback? Fallback;
        internal bool StopRequested, Cancelled, DeliveryFailed, TextShown;
        internal long StoppedAt, NextLiveAttempt;
        // What the field is known to hold of this dictation.
        internal string Delivered = "";
        internal string Preview = "", Stable = "", Committed = "";
        internal PreviewFrame? Pending;
        internal Task Delivery = Task.CompletedTask;
    }
    private sealed record PreviewFrame(string Text, string Stable, string Committed);

    private const string Done = "Готово";
    private static readonly TimeSpan SecureCheckLimit = TimeSpan.FromMilliseconds(300);
    // Shorter recordings that hold no words are slips of the key and are not remarked on.
    private static readonly TimeSpan RemarkAfter = TimeSpan.FromSeconds(1);
    private readonly UserSettings settings;
    private readonly DictationOverlay overlay;
    private readonly IDictationView view;
    private readonly DispatcherTimer previewTimer = new() { Interval = TimeSpan.FromMilliseconds(45) };
    private readonly QueuedPress queued = new();
    private Session? current;
    private CorrectionWatch? correctionWatch;
    private TaskCompletionSource? idle;
    private bool closing;

    internal DictationPhase Phase { get; private set; }
    internal bool Active => Phase != DictationPhase.Idle;
    // The panel shows a dictation for another program.
    internal bool UsesPanel => current?.System == true;
    internal Task WhenIdle() => Active ? (idle ??= new(TaskCreationOptions.RunContinuationsAsynchronously)).Task : Task.CompletedTask;

    internal DictationController(UserSettings settings, DictationOverlay overlay, IDictationView view)
    {
        this.settings = settings;
        this.overlay = overlay;
        this.view = view;
        previewTimer.Tick += (_, _) =>
        {
            if (current is { } session)
                Refresh(session);
        };
    }

    // The dictation key went down.
    internal void Press()
    {
        if (!settings.PushToTalk)
            _ = Toggle(true);
        else if (Phase == DictationPhase.Idle)
            _ = Begin(true);
        // The previous dictation is still being finished: the press must not be lost,
        // or the user speaks into nothing.
        else if (current is { StopRequested: true })
            queued.Press(hold: true, SinceStop);
    }
    internal void Release()
    {
        queued.Release();
        if (UsesPanel)
            Stop();
    }
    // The dictation key was only part of a shortcut (Ctrl+C, Ctrl+click): stop and leave no text behind.
    internal void Cancel()
    {
        queued.Release();
        if (!UsesPanel)
            return;
        current!.Cancelled = true;
        Stop();
    }
    // system: the dictation key; otherwise the button in the window.
    internal Task Toggle(bool system)
    {
        if (current is not { } session)
            return Begin(system);
        if (!session.StopRequested)
            return Stop();
        // While the previous dictation is being finished, a press asks for the next one.
        if (system)
            queued.Press(hold: false, SinceStop);
        return Task.CompletedTask;
    }
    internal Task Stop()
    {
        if (current is not { StopRequested: false } session)
            return Task.CompletedTask;
        MarkStopped(session);
        if (Phase == DictationPhase.Recording)
            return Finish(session);
        // Begin goes on to Finish by itself: what was said until now is kept.
        session.Recording.RequestStop();
        return Task.CompletedTask;
    }
    // From now on a press of the key asks for the next dictation.
    private static void MarkStopped(Session session)
    {
        session.StopRequested = true;
        session.StoppedAt = Environment.TickCount64;
    }
    // SparkSay is closing: finish what was said and start nothing more.
    internal Task Shutdown()
    {
        closing = true;
        queued.Release();
        _ = Stop();
        return WhenIdle();
    }
    internal void StopWatchingCorrections() => correctionWatch?.Stop();
    private void OnInterface(Action action) => previewTimer.Dispatcher.BeginInvoke(action);
    private long SinceStop => Environment.TickCount64 - (current?.StoppedAt ?? 0);

    private void Enter(DictationPhase phase)
    {
        Phase = phase;
        view.PhaseChanged(phase);
    }
    // Said where the user is looking: the window is usually hidden while they dictate.
    private void Refuse(string reason, bool system)
    {
        DeliveryLog.Write("dictation:refused");
        view.ShowStatus(reason);
        if (system)
            overlay.Notice(settings.OverlayAtTop, reason);
    }

    private async Task Begin(bool system)
    {
        if (closing)
            return;
        correctionWatch?.Stop();
        correctionWatch = null;
        if (view.ModelProblem() is { } problem)
        {
            Refuse(problem, system);
            return;
        }
        var clock = Stopwatch.StartNew();
        var session = new Session(system);
        current = session;
        Enter(DictationPhase.Starting);
        view.ShowStatus("Загрузка модели…");
        try
        {
            // The microphone opens before anything else: people begin to speak as they press
            // the key. What it hears waits in memory until the field has been checked.
            session.Recording.Listening += () => OnInterface(() =>
            {
                if (ReferenceEquals(current, session) && session.System)
                    overlay.Listening();
            });
            session.Recording.Failed += () => OnInterface(() =>
            {
                if (ReferenceEquals(current, session))
                    Stop();
            });
            var starting = session.Recording.StartAsync(settings.Language, settings.ModelId, settings.Microphone,
                (text, stable, committed, _) => Volatile.Write(ref session.Pending, new PreviewFrame(text, stable, committed)));
            if (system)
                overlay.Begin(settings.OverlayAtTop, settings.ShowTranscript, settings.ShowWave, listening: false);
            long shown = clock.ElapsedMilliseconds;
            if (system && await SecureFocusedAsync())
            {
                MarkStopped(session);
                session.Recording.Discard();
                Refuse("Диктовка недоступна в поле пароля.", system);
                await Abandon(session, starting);
                return;
            }
            long examined = clock.ElapsedMilliseconds;
            session.Recording.Accept();
            var capture = system ? Task.Run(() => CaptureField(session.Window)) : null;
            await starting;
            if (capture != null)
                (session.Target, session.Fallback) = await capture;
            DeliveryLog.Write($"perf:start-ms={clock.ElapsedMilliseconds} panel-ms={shown} field-check-ms={examined}");
            if (!session.StopRequested)
            {
                session.TextShown = true;
                view.ShowText("");
                view.ShowStatus("Идёт запись");
                Enter(DictationPhase.Recording);
                previewTimer.Start();
                return;
            }
        }
        catch (Exception ex)
        {
            DeliveryLog.Write("dictation:start-failed " + ex.GetBaseException().GetType().Name);
            var reason = Failure.Text(ex);
            view.ShowStatus(reason);
            if (system)
                overlay.End(reason);
            await Abandon(session, Task.CompletedTask);
            return;
        }
        await Finish(session);
    }
    private async Task Abandon(Session session, Task starting)
    {
        try
        {
            await starting;
        }
        catch { /* the dictation is being given up anyway */ }
        try
        {
            await session.Recording.StopAsync();
        }
        catch { /* the same */ }
        Leave();
    }
    private void Leave()
    {
        previewTimer.Stop();
        current = null;
        Enter(DictationPhase.Idle);
        var waiting = idle;
        idle = null;
        waiting?.SetResult();
        // The dictation key was pressed again meanwhile and, if it is a held key, is still down.
        if (queued.Take())
        {
            DeliveryLog.Write("dictation:queued-start");
            _ = Begin(true);
        }
    }

    // The focused element belongs to another application, so it is inspected off the
    // interface thread. An application that does not answer in time is left to the
    // capture checks, which reject password fields as well.
    private static async Task<bool> SecureFocusedAsync()
    {
        var check = Task.Run(DesktopTarget.SecureFocused);
        return await Task.WhenAny(check, Task.Delay(SecureCheckLimit)) == check && check.Result;
    }
    private static (DesktopTarget? Target, PasteFallback? Fallback) CaptureField(nint window)
    {
        var target = DesktopTarget.ForegroundWindow() == window ? DesktopTarget.Capture() : null;
        return (target, target == null ? PasteFallback.Capture(window) : null);
    }

    // Shows the newest recognised words and gives the field those that have settled.
    private void Refresh(Session session)
    {
        if (Interlocked.Exchange(ref session.Pending, null) is { } frame)
        {
            session.Preview = frame.Text;
            session.Stable = frame.Stable;
            session.Committed = frame.Committed;
            view.ShowText(frame.Text);
        }
        float level = session.Recording.LatestLevel;
        view.ShowLevel(level);
        if (session.System)
            overlay.Update(session.Preview, level);
        if (Phase == DictationPhase.Recording && session.System && !settings.InsertAfterDictation
            && session.Target != null && !session.DeliveryFailed && session.Delivery.IsCompleted
            && Environment.TickCount64 >= session.NextLiveAttempt
            && session.Live.Next(settings, session.Delivered, session.Stable, session.Committed, Environment.TickCount64) is { } next)
            session.Delivery = DeliverLive(session, next.Raw, next.Text);
    }
    private async Task DeliverLive(Session session, string raw, string text)
    {
        await Deliver(session, text, live: true);
        if (session.Delivered == text)
            session.Live.Confirmed(raw);
    }

    private enum Outcome { Written, Later, Failed }
    private async Task Deliver(Session session, string text, bool live = false)
    {
        if (session.Target is not { } target || session.DeliveryFailed || text == session.Delivered)
            return;
        var previous = session.Delivered;
        try
        {
            var (outcome, words) = await Task.Run(() => Write(target, previous, text, live));
            if (outcome == Outcome.Written)
            {
                session.Delivered = text;
                foreach (var (word, point) in words)
                    overlay.Flight(word, point, settings.Effect, settings.EffectOpacity, settings.EffectScale);
                return;
            }
            // A pending write may have been confirmed before the failure: recovery must start
            // from what the field really holds, or the clipboard would repeat those words.
            session.Delivered = target.Inserted;
            if (outcome == Outcome.Later)
            {
                DeliveryLog.Write("delivery:deferred");
                session.NextLiveAttempt = Environment.TickCount64 + 200;
                return;
            }
            DeliveryLog.Write("delivery:failed");
        }
        catch (Exception ex)
        {
            DeliveryLog.Write("delivery:error " + ex.GetType().Name);
            session.Delivered = target.Inserted;
        }
        session.DeliveryFailed = true;
    }
    private (Outcome Outcome, List<(string Word, Point Destination)> Words) Write(DesktopTarget target, string previous, string text, bool live)
    {
        if (live && DesktopTarget.ModifiersHeld() && !target.CanLiveWithModifiers())
            return (Outcome.Later, []);
        var clock = Stopwatch.StartNew();
        bool applied = target.Apply(text, !live && settings.InsertAfterDictation);
        DeliveryLog.Write($"perf:apply-ms={clock.ElapsedMilliseconds} success={applied}");
        if (!applied)
            return (target.CanRetry() || target.HasUnconfirmedWrite ? Outcome.Later : Outcome.Failed, []);
        if (settings.InsertAfterDictation)
            return (Outcome.Written, []);
        var words = target.WordLocations(TranscriptDelivery.NewWords(previous, text));
        DeliveryLog.Write($"effects:words={words.Count} revised={!text.StartsWith(previous, StringComparison.Ordinal)}");
        return (Outcome.Written, words);
    }

    private async Task Finish(Session session)
    {
        Enter(DictationPhase.Finishing);
        view.ShowStatus("Обработка…");
        if (session.System)
            overlay.Processing();
        string message = Done, notice = "", replacements = "";
        try
        {
            var transcript = await session.Recording.StopAsync();
            var replaced = new List<(string From, string To)>();
            // A shortcut that merely shared the dictation key leaves no text behind.
            var final = session.Cancelled ? "" : settings.ApplyDictionary(transcript, replaced);
            if (settings.ShowReplacements && replaced.Count > 0)
                replacements = "Заменено: " + string.Join(",  ", replaced.Select(r => r.From + " → " + r.To));
            message = Remark(session, final);
            // Written down before the field is touched, so no failure there can lose it.
            if (!string.IsNullOrWhiteSpace(final) && view.KeepPhrase(final) is { } unkept)
                message = unkept;
            await session.Delivery;
            Refresh(session);
            if (final.Length > 0 || session.TextShown)
                view.ShowText(final);
            view.ShowLevel(0);
            if (!string.IsNullOrWhiteSpace(final))
            {
                if (session.System)
                {
                    var (said, urgent) = await DeliverFinal(session, final);
                    message = said ?? message;
                    notice = urgent ? said! : "";
                }
                if (view.CountPhrase(final, session.Recording.CapturedDuration) is { } uncounted)
                    message += " · Не удалось сохранить данные: " + uncounted;
            }
        }
        catch (Exception ex)
        {
            DeliveryLog.Write("dictation:failed " + ex.GetBaseException().GetType().Name);
            message = Failure.Text(ex);
            await session.Delivery;
            Refresh(session);
            if (!string.IsNullOrWhiteSpace(session.Preview) && !session.Cancelled)
            {
                // The words heard so far are all there is: they are kept like a finished phrase.
                view.ShowText(session.Preview);
                view.KeepPhrase(session.Preview);
                if (session.System && session.Delivered != session.Preview)
                {
                    var (said, saved) = await Recover(session.Delivered, session.Preview, whole: false);
                    message += " · " + said;
                    notice = saved ? said : "";
                }
            }
        }
        finally
        {
            view.ShowStatus(message);
            if (session.System)
            {
                if (notice.Length > 0 || message != Done || replacements.Length == 0)
                    overlay.End(notice.Length > 0 ? notice : message == Done ? null : message);
                else
                    overlay.End(replacements, TimeSpan.FromSeconds(3));
            }
            Leave();
        }
    }
    // Why the recording ended or brought nothing, when the user could not tell otherwise.
    private static string Remark(Session session, string final)
    {
        var recording = session.Recording;
        if (session.Cancelled)
            return Done;
        if (recording.DeviceLost)
            return "Микрофон отключился · распознано записанное";
        if (recording.LimitReached)
            return "Достигнут предел 15 минут · распознано записанное";
        if (recording.FellBehind)
            return "Распознавание не успевает за речью · распознано записанное";
        if (!string.IsNullOrWhiteSpace(final) || recording.CapturedDuration < RemarkAfter)
            return Done;
        return recording.Silent ? "Микрофон молчит: проверьте, не выключен ли он" : "Речь не распознана";
    }

    // The finished text goes into the field. Returns what to say about it, and whether the
    // clipboard now holds something the user has to paste.
    private async Task<(string? Message, bool Recovered)> DeliverFinal(Session session, string final)
    {
        if (session.Target == null && !session.DeliveryFailed && session.Window != 0 && DesktopTarget.ForegroundWindow() == session.Window)
            session.Target = await Task.Run(() => DesktopTarget.ForegroundWindow() == session.Window ? DesktopTarget.Capture() : null);
        for (int i = 0; i < 10 && DesktopTarget.ModifiersHeld(); i++)
            await Task.Delay(20);
        if (session.DeliveryFailed && session.Target != null && await Task.Run(session.Target.CanRetry))
        {
            session.DeliveryFailed = false;
            DeliveryLog.Write("delivery:retry-at-final");
        }
        await Deliver(session, final);
        for (int retry = 0; TranscriptDelivery.RetryFinal(retry, session.Target != null, session.Delivered == final, session.DeliveryFailed); retry++)
        {
            await Task.Delay(200);
            await Deliver(session, final);
        }
        if (session.Delivered == final)
        {
            if (settings.LearnCorrections && session.Target != null && !session.DeliveryFailed)
                correctionWatch = CorrectionWatch.Start(session.Target, TimeSpan.FromSeconds(settings.CorrectionWindowSeconds), view.Learned);
            return (null, false);
        }
        // No live writes were possible if no verified target was ever captured.
        // Do not try a blind paste after any attempted or uncertain write.
        if (session.Fallback is { } fallback
            && PasteFallback.Eligible(session.Target != null, session.DeliveryFailed, session.Delivered)
            && await Task.Run(() => fallback.TryPaste(final)))
        {
            DeliveryLog.Write("delivery:compatibility-paste-attempted");
            return ("Попытка вставки, проверьте текст", false);
        }
        // After an unconfirmed write the field is unknown, so everything is offered.
        return await Recover(session.Delivered, final, whole: session.Target?.HasUnconfirmedWrite == true);
    }
    // Offers through the clipboard only what is missing from the field.
    private static async Task<(string Message, bool Recovered)> Recover(string delivered, string final, bool whole)
    {
        var (text, kind) = whole ? (final, RecoveryKind.Replace) : TranscriptDelivery.Recovery(delivered, final);
        bool copied = await Task.Run(() => ClipboardText.TrySet(text));
        DeliveryLog.Write($"delivery:clipboard-recovery kind={kind} copied={copied}");
        if (!copied)
            return ("Буфер обмена занят. Текст сохранён в окне SparkSay", false);
        return (kind switch
        {
            RecoveryKind.Remainder => "Вставлено частично · остаток в буфере · Ctrl+V",
            RecoveryKind.Replace => "Вставлено частично · полный текст в буфере",
            _ => "Текст скопирован · Ctrl+V"
        }, true);
    }

    public void Dispose()
    {
        previewTimer.Stop();
        correctionWatch?.Stop();
    }
}
