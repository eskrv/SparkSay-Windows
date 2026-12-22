using System.Collections.Concurrent;
using System.Windows;
using SparkSay;

// Everything about writing into a field that can be checked without a real one: what is
// typed, how the result is recognised, and when nothing more may be written.
internal static class InsertionSmoke
{
    private static readonly List<(string Name, Action Body)> Checks = [];
    private static void Check(string name, Action body) => Checks.Add((name, body));
    private static void Expect<T>(T actual, T wanted, string what)
    {
        if (!Equals(actual, wanted))
            throw new Exception($"{what}: expected \"{wanted}\", got \"{actual}\"");
    }
    private static void Applies(DesktopTarget target, string text, bool final = false)
    {
        if (!target.Apply(text, final))
            throw new Exception($"\"{text}\" was not applied: " + string.Join(", ", DeliveryLog.Lines));
        Expect(target.Inserted, text, "what the field is known to hold");
    }
    private static void Refuses(DesktopTarget target, string text, bool final = false) =>
        Expect(target.Apply(text, final), false, $"\"{text}\" is applied");

    private static int Main()
    {
        Writing();
        Revising();
        Trouble();
        Misprints();
        Habits();
        Places();
        Rules();
        var failed = Together(Checks);
        foreach (var (name, reason) in failed.Order())
            Console.WriteLine($"FAIL {name}: {reason}");
        Console.WriteLine(failed.Count == 0 ? $"Writing into a field, {Checks.Count} checks: PASS" : $"{failed.Count} of {Checks.Count} checks failed");
        return failed.Count == 0 ? 0 : 1;
    }
    // Many checks wait for a field that does not answer: they wait at the same time.
    private static List<(string Name, string Reason)> Together(IEnumerable<(string Name, Action Body)> checks)
    {
        var failed = new ConcurrentBag<(string, string)>();
        var threads = checks.Select(check =>
        {
            var thread = new Thread(() =>
            {
                try
                {
                    check.Body();
                }
                catch (Exception ex)
                {
                    failed.Add((check.Name, ex.Message));
                }
            }, 256 * 1024);
            thread.Start();
            return thread;
        }).ToList();
        threads.ForEach(t => t.Join());
        return failed.ToList();
    }

    private static void Writing()
    {
        Check("words are added one after another", () =>
        {
            var editor = new FakeEditor("");
            var target = editor.Capture();
            Applies(target, "раз");
            Applies(target, "раз два");
            Expect(editor.Field, "раз два", "field");
            Expect(editor.Keys, "type раз | type  два", "only the new words are typed");
        });
        Check("one space separates the dictation from what it continues", () =>
        {
            var editor = new FakeEditor("Привет.");
            var target = editor.Capture();
            Applies(target, "Раз");
            Applies(target, "Раз два");
            Expect(editor.Field, "Привет. Раз два", "field");
            if (!target.TryGetResult(out var text, out int from, out int to))
                throw new Exception("No result");
            Expect(text[from..to], "Раз два", "where the dictation is");
        });
        Check("the text after the caret stays where it is", () =>
        {
            var editor = new FakeEditor("prefix suffix", 7);
            var target = editor.Capture();
            Applies(target, "раз ");
            Applies(target, "раз два ");
            Expect(editor.Field, "prefix раз два suffix", "field");
            if (!target.TryGetResult(out var text, out int from, out int to))
                throw new Exception("No result");
            Expect(text[from..to], "раз два ", "where the dictation is");
        });
        Check("selected text is replaced", () =>
        {
            var editor = new FakeEditor("one two three", 4, 7);
            var target = editor.Capture();
            Applies(target, "раз");
            Applies(target, "раз два");
            Expect(editor.Field, "one раз два three", "field");
        });
        Check("the caret on a new line is reported before the line break", () =>
        {
            var editor = new FakeEditor("Привет.\n", 7) { Rich = true, Skew = 1 };
            var target = editor.Capture();
            Applies(target, "Раз");
            Applies(target, "Раз два");
            Expect(editor.Field, "Привет.\nРаз два", "field");
        });
        Check("a finished dictation is pasted at once and the clipboard given back", () =>
        {
            var editor = new FakeEditor("");
            Applies(editor.Capture(), "Раз два.", final: true);
            Expect(editor.Keys, "paste Раз два.", "keys");
            Expect(editor.Finished, 1, "clipboard given back");
        });
        Check("without the clipboard a finished dictation is typed", () =>
        {
            var editor = new FakeEditor("") { ClipboardFails = true };
            Applies(editor.Capture(), "Раз два.", final: true);
            Expect(editor.Keys, "type Раз два.", "keys");
        });
        Check("a value is set while the keys of the shortcut are held", () =>
        {
            var editor = new FakeEditor("prefix suffix", 7) { Held = true, TakesValue = true };
            var target = editor.Capture();
            Expect(target.CanLiveWithModifiers(), true, "keys do no harm");
            Applies(target, "раз ");
            Applies(target, "раз два ");
            Expect(editor.Field, "prefix раз два suffix", "field");
            Expect(editor.Keys.Contains("type"), false, "something was typed");
            editor.Held = false;
            Applies(target, "раз два три ");
            Expect(editor.Field, "prefix раз два три suffix", "field");
        });
        Check("a slow field is waited for", () =>
        {
            var editor = new FakeEditor("") { Lag = TimeSpan.FromMilliseconds(400) };
            var target = editor.Capture();
            Applies(target, "раз");
            Applies(target, "раз два");
            Expect(editor.Keys, "type раз | type  два", "keys");
        });
        Check("a long text is waited for longer", () =>
        {
            var editor = new FakeEditor("") { Lag = TimeSpan.FromMilliseconds(2500) };
            Applies(editor.Capture(), Long + ". " + Long);
        });
        Check("what the field shows in passing is not taken for the result", () =>
        {
            // One letter wrong for a moment, and one of two spaces missing for a moment.
            var mistyped = new FakeEditor("") { Lag = TimeSpan.FromMilliseconds(20), Meanwhile = new("рзз два", 7, 7) };
            Applies(mistyped.Capture(), "раз два");
            Expect(mistyped.Keys, "type раз два", "keys");
            var spaced = new FakeEditor("черновик  ") { Rich = true, Lag = TimeSpan.FromMilliseconds(300), Meanwhile = new("черновик раз", 12, 12) };
            var target = spaced.Capture();
            Applies(target, "раз");
            spaced.Lag = default;
            Applies(target, "раз два");
            Expect(spaced.Field, "черновик  раз два", "field");
        });
    }

    private const string Long = "Сегодня мы посмотрели на первую часть отчёта и решили продолжить завтра";
    private static readonly string Revised = Long.Replace("первую", "вторую");

    private static void Revising()
    {
        Check("a revised ending is typed again", () =>
        {
            var editor = new FakeEditor("prefix suffix", 7);
            var target = editor.Capture();
            Applies(target, "раз два ");
            Applies(target, "раз три ");
            Expect(editor.Field, "prefix раз три suffix", "field");
            Applies(target, "раз три четыре ");
            Expect(editor.Field, "prefix раз три четыре suffix", "field");
        });
        Check("a shorter result removes what is left over", () =>
        {
            var editor = new FakeEditor("начало");
            var target = editor.Capture();
            Applies(target, "раз два три");
            Applies(target, "раз два");
            Expect(editor.Field, "начало раз два", "field");
            Applies(target, "раз два пять");
            Expect(editor.Field, "начало раз два пять", "field");
        });
        Check("a change in the middle leaves the rest alone", () =>
        {
            var editor = new FakeEditor("до  после", 3);
            var target = editor.Capture();
            Applies(target, Long);
            Applies(target, Revised);
            Expect(editor.Field, "до " + Revised + " после", "field");
            Expect(editor.Did.Last(d => d.StartsWith("type")), "type втор", "only the middle is typed");
            Applies(target, Revised + " утром");
            Expect(editor.Field, "до " + Revised + " утром после", "the next words follow the last one");
        });
        Check("words are taken out of the middle", () =>
        {
            var editor = new FakeEditor("");
            var target = editor.Capture();
            var shorter = Long.Replace("первую ", "");
            Applies(target, Long);
            Applies(target, shorter);
            Expect(editor.Field, shorter, "field");
            Applies(target, shorter + " утром");
            Expect(editor.Field, shorter + " утром", "field");
        });
        Check("the caret returns to the end with the keyboard", () =>
        {
            var editor = new FakeEditor("") { IgnoresCaret = true };
            var target = editor.Capture();
            Applies(target, Long);
            Applies(target, Revised);
            Expect(editor.From, Revised.Length, "caret");
            Applies(target, Revised + " утром");
            Expect(editor.Field, Revised + " утром", "field");
        });
        Check("an editor that only pretends to select is corrected with the keyboard", () =>
        {
            var editor = new FakeEditor("до  после", 3) { Rich = true, IgnoresSelect = true };
            var target = editor.Capture();
            Applies(target, "один два три");
            Applies(target, "один пять три");
            Expect(editor.Field, "до один пять три после", "field");
            editor.Did.Clear();
            Applies(target, "один пять семь");
            Expect(editor.Field, "до один пять семь после", "field");
            Expect(editor.Keys, "left 3 | type семь", "the second time it is not asked to select");
        });
        Check("an editor that cannot select is corrected with the keyboard", () =>
        {
            var editor = new FakeEditor("") { RefusesSelect = true };
            var target = editor.Capture();
            Applies(target, Long);
            Applies(target, Revised);
            Expect(editor.Field, Revised, "field");
        });
        Check("a selection that comes out wrong is made with the keyboard", () =>
        {
            foreach (bool placesCaret in new[] { true, false })
            {
                var editor = new FakeEditor("") { SelectsLess = 1, IgnoresCaret = !placesCaret };
                var target = editor.Capture();
                Applies(target, Long);
                Applies(target, Revised);
                Expect((editor.Field, editor.From, editor.To), (Revised, Revised.Length, Revised.Length), "field and caret");
            }
        });
        Check("a caret that the user moves during a change in the middle stays there", () =>
        {
            var editor = new FakeEditor("");
            var target = editor.Capture();
            Applies(target, Long);
            editor.Typing = (e, t) => (e.Field[..e.From] + t + e.Field[e.To..], 2);
            Applies(target, Revised);
            Expect((editor.Field, editor.From, editor.To), (Revised, 2, 2), "field and caret");
        });
        Check("an editor in which nothing selects keeps its text and caret", () =>
        {
            var editor = new FakeEditor("") { IgnoresSelect = true, KeyboardSelectsLess = 1 };
            var target = editor.Capture();
            Applies(target, "раз два");
            Refuses(target, "раз три");
            Expect(editor.Field, "раз два", "field");
            Expect((editor.From, editor.To), (7, 7), "caret");
            Applies(target, "раз два три");
            Expect(editor.Field, "раз два три", "field");
        });
        Check("one press for an emoji and for an accented letter", () =>
        {
            var editor = new FakeEditor("") { IgnoresSelect = true };
            var target = editor.Capture();
            Applies(target, "да \U0001F44D\U0001F3FD и\u0306 вот");
            Applies(target, "да, вот");
            Expect(editor.Field, "да, вот", "field");
        });
        Check("the keyboard is not used while a key is held", () =>
        {
            var editor = new FakeEditor("") { IgnoresSelect = true };
            var target = editor.Capture();
            Applies(target, "раз два");
            editor.Held = true;
            editor.Did.Clear();
            Refuses(target, "раз три");
            Expect(editor.Keys, "", "what was done to the field");
            Expect(target.CanRetry(), true, "it can be tried again");
            editor.Held = false;
            Applies(target, "раз три");
            Expect(editor.Field, "раз три", "field");
        });
        Check("no key is ever sent to another window or while the user holds one", () =>
        {
            var editors = new (string Name, Func<FakeEditor> New)[]
            {
                ("ordinary", () => new("")),
                ("selects only from the keyboard", () => new("") { IgnoresSelect = true }),
                ("does not place a caret", () => new("") { IgnoresCaret = true }),
                ("selects wrong", () => new("") { SelectsLess = 1, IgnoresCaret = true, KeyboardSelectsLess = 1 })
            };
            var failed = Together(
                from kind in editors
                from final in new[] { true, false }
                from next in new[] { Long + " утром", Revised, Long[..^7], Long.Replace("завтра", "вечером") }
                from reads in Enumerable.Range(1, 12).Concat(kind.Name == "ordinary" ? [] : [16, 20, 24, 28, 32, 36, 40, 50, 60])
                from gone in new[] { true, false }
                select ($"{(gone ? "gone" : "held")} after {reads} reads, final={final}, {kind.Name}, {next[30..]}", (Action)(() =>
                {
                    var editor = kind.New();
                    var target = editor.Capture();
                    Applies(target, Long);
                    if (gone)
                        editor.GoneAfter = reads;
                    else
                        editor.HeldAfter = reads;
                    target.Apply(next, final);
                    Expect(editor.Blind, false, "a key went astray");
                    Expect(editor.Field == Long || editor.Field == next, true, "the field holds one text or the other");
                    if (kind.Name == "ordinary" && !gone)
                        Expect((editor.From, editor.To), (editor.Field.Length, editor.Field.Length), "caret");
                })));
            if (failed.Count > 0)
                throw new Exception($"{failed.Count} times, for example {failed[0].Name}: {failed[0].Reason}");
        });
        foreach (var next in new[] { Revised, Long.Replace("на первую", "вместе на первую"), Long + " утром", Long[..^7] })
            Check($"a paste that is not sent leaves the caret at the end: \"{next}\"", () =>
            {
                var editor = new FakeEditor("");
                var target = editor.Capture();
                Applies(target, Long);
                editor.Preparing = () => editor.Held = true;
                bool erases = Long.StartsWith(next);
                if (erases)
                    editor.Held = true;
                Refuses(target, next, final: true);
                Expect(target.HasUnconfirmedWrite, false, "the write is in doubt");
                Expect(editor.Field, Long, "field");
                Expect((editor.From, editor.To), (Long.Length, Long.Length), "the caret, so that the user's next key replaces nothing");
                Expect(editor.Finished, 2, "clipboard given back");
                editor.Preparing = null;
                editor.Held = false;
                Applies(target, next, final: true);
                Expect(editor.Field, next, "field");
            });
    }

    private static void Trouble()
    {
        Check("a field changed before the first word is taken as it is", () =>
        {
            var editor = new FakeEditor("старый черновик");
            var target = editor.Capture();
            (editor.Field, editor.From, editor.To) = ("(", 1, 1);
            Expect(target.CanRetry(), true, "it can be written into");
            Applies(target, "раз");
            Applies(target, "раз два");
            Expect(editor.Field, "(раз два", "field");
        });
        Check("a field changed after the first word is left alone", () =>
        {
            var editor = new FakeEditor("");
            var target = editor.Capture();
            Applies(target, "раз");
            (editor.Field, editor.From, editor.To) = ("раз!", 4, 4);
            Refuses(target, "раз два");
            Expect(target.CanRetry(), false, "it can be tried again");
            Expect(editor.Field, "раз!", "field");
            // The user took the change back.
            (editor.Field, editor.From, editor.To) = ("раз", 3, 3);
            Applies(target, "раз два");
            Expect(editor.Field, "раз два", "field after the change was taken back");
        });
        Check("a selection of the user's own is left alone", () =>
        {
            var editor = new FakeEditor("");
            var target = editor.Capture();
            Applies(target, "раз два");
            (editor.From, editor.To) = (0, 3);
            Refuses(target, "раз два три");
            Expect((editor.Field, editor.From, editor.To), ("раз два", 0, 3), "field and selection");
            // It can also appear while a write is being prepared.
            (editor.From, editor.To) = (7, 7);
            editor.Preparing = () => (editor.From, editor.To) = (0, 3);
            Refuses(target, "раз три", final: true);
            Expect((editor.Field, editor.From, editor.To), ("раз два", 0, 3), "field and selection made meanwhile");
        });
        Check("nothing is typed after the focus has gone", () =>
        {
            var editor = new FakeEditor("");
            var target = editor.Capture();
            editor.Focused = false;
            Refuses(target, "раз");
            Expect(target.CanRetry(), false, "it can be tried again");
            Expect(editor.Keys, "", "keys");
        });
        Check("nothing is typed while a key is held", () =>
        {
            var editor = new FakeEditor("") { Held = true };
            var target = editor.Capture();
            Expect(target.CanLiveWithModifiers(), false, "keys do no harm");
            Refuses(target, "раз");
            Expect(editor.Keys, "", "keys");
            Expect(target.CanRetry(), true, "it can be tried again");
        });
        Check("text that never appears is not sent again", () =>
        {
            var editor = new FakeEditor("черновик") { Typing = (e, _) => (e.Field, e.From) };
            var target = editor.Capture();
            Refuses(target, "раз");
            Refuses(target, "раз два");
            Expect(target.HasUnconfirmedWrite, true, "the write is in doubt");
            Expect(editor.Keys, "type  раз", "keys");
        });
        Check("text that appears late is recognised", () =>
        {
            var editor = new FakeEditor("") { Lag = TimeSpan.FromMilliseconds(2200) };
            var target = editor.Capture();
            Refuses(target, "раз");
            Expect(target.HasUnconfirmedWrite, true, "the write is in doubt");
            Thread.Sleep(900);
            Expect(target.CanRetry(), true, "it can be tried again");
            Expect(target.Inserted, "раз", "the late text is known");
            Expect(editor.Keys, "type раз", "keys");
        });
        Check("input that Windows refuses leaves nothing in doubt", () =>
        {
            var editor = new FakeEditor("") { Accepts = Sent.None };
            var target = editor.Capture();
            Refuses(target, "раз");
            Expect(target.HasUnconfirmedWrite, false, "the write is in doubt");
            editor.Accepts = Sent.All;
            Applies(target, "раз");
        });
        Check("input taken in part is in doubt", () =>
        {
            var editor = new FakeEditor("") { Accepts = Sent.Part };
            var target = editor.Capture();
            Refuses(target, "раз");
            Expect(target.HasUnconfirmedWrite, true, "the write is in doubt");
        });
        Check("a beginning that arrived is continued", () =>
        {
            var editor = new FakeEditor("до  после", 3);
            var target = editor.Capture();
            Applies(target, "раз");
            editor.Typing = (e, text) =>
            {
                e.Typing = null;
                return (e.Field.Insert(e.From, text[..3]), e.From + 3);
            };
            Refuses(target, "раз два три");
            Expect(target.HasUnconfirmedWrite, false, "the write is in doubt");
            Expect(target.Inserted, "раз дв", "what has arrived");
            Applies(target, "раз два три");
            Expect(editor.Field, "до раз два три после", "field");
        });
        Check("a beginning of a revised ending is continued", () =>
        {
            var editor = new FakeEditor("до  после", 3);
            var target = editor.Capture();
            Applies(target, "раз два");
            editor.Typing = (e, text) =>
            {
                e.Typing = null;
                return (e.Field[..e.From] + text[..1] + e.Field[e.To..], e.From + 1);
            };
            Refuses(target, "раз три");
            Expect(target.Inserted, "раз т", "what has arrived");
            Applies(target, "раз три");
            Expect(editor.Field, "до раз три после", "field");
        });
        Check("a revised ending that has not arrived is in doubt", () =>
        {
            var editor = new FakeEditor("");
            var target = editor.Capture();
            Applies(target, "раз два");
            editor.Typing = (e, _) => (e.Field[..e.From], e.From);
            Refuses(target, "раз три");
            Expect(target.HasUnconfirmedWrite, true, "the write is in doubt");
        });
        Check("the beginning of a long write is not continued", () =>
        {
            var editor = new FakeEditor("") { Typing = (_, text) => (text[..5], 5) };
            var target = editor.Capture();
            Refuses(target, Long, final: true);
            Expect(target.HasUnconfirmedWrite, true, "the write is in doubt");
            Refuses(target, Long, final: true);
            Expect(editor.Did.Count, 1, "pastes");
            Expect(editor.Finished, 0, "clipboard given back while the text may still be needed there");
        });
        foreach (var draft in new[] { "черновик ", "" })
            Check($"a lost first character is put back after \"{draft}\"", () =>
            {
                var editor = new FakeEditor(draft.Length > 0 ? draft : "\n", draft.Length)
                {
                    Rich = true,
                    Typing = (e, text) =>
                    {
                        e.Typing = null;
                        return (draft + text[1..], draft.Length + text.Length - 1);
                    }
                };
                var target = editor.Capture();
                Refuses(target, "раз два");
                Expect(target.HasUnconfirmedWrite, false, "the write is in doubt");
                Applies(target, "раз два");
                Expect(editor.Field, draft + "раз два", "field");
            });
        Check("a paste is not sent once the field has changed or gone", () =>
        {
            var changed = new FakeEditor("");
            changed.Preparing = () => (changed.Field, changed.From, changed.To) = ("!", 1, 1);
            Refuses(changed.Capture(), "раз", final: true);
            Expect(changed.Keys, "", "keys");
            var gone = new FakeEditor("");
            gone.Preparing = () => gone.Focused = false;
            Refuses(gone.Capture(), "раз", final: true);
            Expect(gone.Keys, "", "keys");
        });
        Check("a field that would become too long is not written into", () =>
        {
            var editor = new FakeEditor(new string('а', 49_990) + " ");
            Refuses(editor.Capture(), "раз два три четыре");
            Expect(editor.Keys, "", "keys");
        });
        Check("a program that closes is not written into again", () =>
        {
            var editor = new FakeEditor("") { Typing = (_, _) => throw new InvalidOperationException() };
            var target = editor.Capture();
            Refuses(target, "раз");
            Expect(target.HasUnconfirmedWrite, true, "the write is in doubt");
        });
    }

    private static void Misprints()
    {
        // A WPF field sometimes takes the last character of a batch for an earlier one.
        static (string, int)? Mistyped(FakeEditor e, string text)
        {
            e.Typing = null;
            var wrong = text.Remove(1, 1).Insert(1, text[^1].ToString());
            var rest = e.Field.TrimEnd('\n');
            int at = Math.Min(e.From, rest.Length);
            return (rest.Insert(at, wrong), at + text.Length);
        }
        Check("a mistyped character is typed again", () =>
        {
            var editor = new FakeEditor("prefix suffix", 7) { Typing = Mistyped };
            Applies(editor.Capture(), "диктовки ");
            Expect(editor.Field, "prefix диктовки suffix", "field");
        });
        Check("a mistyped character in an empty chat field is typed again", () =>
        {
            var editor = new FakeEditor("\n", 0) { Rich = true, Typing = Mistyped };
            Applies(editor.Capture(), "диктовка в чате");
            Expect(editor.Field, "диктовка в чате", "field");
        });
        Check("a character that comes out the same again is the editor's choice", () =>
        {
            var editor = new FakeEditor("")
            {
                Typing = (e, text) => (e.Field[..e.From] + text.Replace('ё', 'е') + e.Field[e.To..], e.From + text.Length)
            };
            var target = editor.Capture();
            Applies(target, "ещё раз");
            Expect(editor.Field, "еще раз", "field");
            Expect(editor.Did.Count(d => d.StartsWith("type")), 2, "times it was typed");
            Applies(target, "ещё раз и два");
            Expect(editor.Field, "еще раз и два", "field");
        });
        Check("capitals, quotes and dashes of the editor's own are accepted", () =>
        {
            var editor = new FakeEditor("")
            {
                Typing = (e, text) =>
                {
                    var all = e.Field[..e.From] + text + e.Field[e.To..];
                    return (char.ToUpper(all[0]) + all[1..].Replace(" \"", " “").Replace('"', '”').Replace('-', '–'), e.From + text.Length);
                }
            };
            var target = editor.Capture();
            Applies(target, "он сказал \"да\" - и всё");
            Expect(editor.Field, "Он сказал “да” – и всё", "field");
            Expect(editor.Did.Count, 1, "times it was typed");
            Applies(target, "он сказал \"да\" - и ушёл");
            Expect(editor.Field, "Он сказал “да” – и ушёл", "field");
        });
        Check("a word before the dictation that the editor corrects", () =>
        {
            var editor = new FakeEditor("привет")
            {
                Typing = (e, text) =>
                {
                    e.Typing = null;
                    return ("П" + e.Field[1..] + text, e.From + text.Length);
                }
            };
            var target = editor.Capture();
            Applies(target, "раз");
            Applies(target, "раз два");
            Expect(editor.Field, "Привет раз два", "field");
        });
        Check("a mistyped character with the caret elsewhere is in doubt", () =>
        {
            var editor = new FakeEditor("") { Typing = (_, _) => ("рзз два", 3) };
            var target = editor.Capture();
            Refuses(target, "раз два");
            Expect(target.HasUnconfirmedWrite, true, "the write is in doubt");
        });
        Check("another change of the draft is in doubt", () =>
        {
            var editor = new FakeEditor("черновик") { Typing = (_, text) => ("перновик" + text, 8 + text.Length) };
            var target = editor.Capture();
            Refuses(target, "раз два");
            Expect(target.HasUnconfirmedWrite, true, "the write is in doubt");
        });
        Check("another text of the same length is not accepted", () =>
        {
            var editor = new FakeEditor("") { Typing = (_, text) => (new string('х', text.Length), text.Length) };
            var target = editor.Capture();
            Refuses(target, "раз два три");
            Expect(target.HasUnconfirmedWrite, true, "the write is in doubt");
        });
    }

    // One habit of an editor: the field and the caret before, what is dictated, and what the
    // field then shows. An accepted result is followed by one more word, which must land right
    // after the dictation.
    private static void Habit(string name, string before, int caret, string typed, string shown, int shownCaret, bool accepted,
        bool rich = true, string[]? hints = null, bool final = false) => Check($"habit: {name}", () =>
    {
        var editor = new FakeEditor(before, caret)
        {
            Rich = rich,
            Names = hints ?? [],
            Typing = (e, _) =>
            {
                e.Typing = null;
                return (shown, shownCaret);
            }
        };
        var target = editor.Capture();
        Expect(target.Apply(typed, final), accepted, "accepted");
        Expect(target.HasUnconfirmedWrite, !accepted, "the write is in doubt");
        if (!accepted)
            return;
        Applies(target, typed + " и");
        Expect(editor.Field, shown.Insert(shownCaret, " и"), "field after the next word");
        Applies(target, typed);
        Expect(editor.Field, shown, "field after taking it back");
    });
    private static void Habits()
    {
        Habit("an empty editor holds a line break", "\n", 0, "Привет", "Привет", 6, true);
        Habit("the line break of an empty editor remains", "\n", 0, "Привет", "Привет\n", 6, true);
        Habit("an invisible character in an empty editor", "\u200b\n", 0, "Привет", "Привет", 6, true);
        Habit("the hint is the name of the field", "Сообщение", 9, "Привет", "Привет", 6, true, hints: ["Сообщение", ""]);
        Habit("a line break remains when the hint is gone", "Сообщение", 0, "Привет", "Привет\n", 6, true, hints: ["Сообщение"]);
        Habit("a hint with another name vanishes", "Ask anything", 0, "Hi there", "Hi there", 8, true);
        Habit("a hint with its line break vanishes", "Сообщение\n", 0, "Привет", "Привет", 6, true);
        Habit("a draft that is still there is no hint", "Сообщение", 0, "Привет", "ПриветСообщени", 6, false);
        Habit("the caret is not where the typing ended", "Сообщение", 0, "Привет", "Привет", 5, false);
        Habit("a draft vanishes, but the caret was not at its start", "Сообщение ", 3, "Привет", "Привет", 6, false);
        Habit("a plain field has no hints", "Сообщение", 0, "Привет", "Привет", 6, false, rich: false);

        Habit("a new line of spaces shows its break", "Привет. ", 8, "Hello", "Привет. \nHello", 14, true);
        Habit("a new line of spaces shows its two-character break", "Привет.  ", 9, "Hello", "Привет.  \r\nHello", 16, true);
        Habit("a break before the space", "Привет. ", 8, "Hello", "Привет.\n Hello", 14, false);
        Habit("a break after a mark", "Привет(", 7, "Hello", "Привет(\nHello", 13, false);
        Habit("two breaks", "Привет. ", 8, "Hello", "Привет. \n\nHello", 15, false);
        Habit("a break, but the caret elsewhere", "Привет. ", 8, "Hello", "Привет. \nHello", 13, false);
        Habit("a break in a plain field", "Привет. ", 8, "Hello", "Привет. \nHello", 14, false, rich: false);

        Habit("the text goes after the trailing space", "draft( ", 6, "hello", "draft( hello", 12, true, rich: false);
        Habit("the text goes after the trailing space, but the caret elsewhere", "draft( ", 6, "hello", "draft( hello", 11, false, rich: false);
        Habit("the text goes after another mark at the end", "draft!", 5, "hello", "draft! hello", 12, false, rich: false);
        Habit("the trailing space is dropped", "draft ", 5, "hello", "draft hello", 11, true);
        Habit("something else at the end is dropped", "draft!", 5, "hello", "draft hello", 11, false);
        Habit("the trailing space is dropped by a plain field", "draft ", 5, "hello", "draft hello", 11, false, rich: false);
        Habit("one of two spaces is dropped", "draft  ", 7, "hello", "draft hello", 11, true);
        Habit("one of two spaces is dropped at a paste", "draft  ", 7, "hello", "draft hello", 11, true, final: true);
        Habit("a dropped space joins two words", "draft ", 6, "hello", "drafthello", 10, false);
        Habit("a mark before the space is dropped", "draft! ", 7, "hello", "draft hello", 11, false);
        Habit("a mark at the end is dropped", "draft !", 7, "hello", "draft  hello", 12, false);
    }

    private static void Places()
    {
        Check("words fly to where they are in the field", () =>
        {
            var editor = new FakeEditor("prefix");
            var target = editor.Capture();
            Applies(target, "раз два");
            Expect(string.Join(" ", target.WordLocations([(0, 3), (4, 3)]).Select(p => $"{p.Word}@{p.Destination.X}")), "раз@7 два@11", "words");
        });
        Check("a word whose place is not known flies to the caret", () =>
        {
            var editor = new FakeEditor("") { KnowsPlaces = false };
            var target = editor.Capture();
            Applies(target, "раз два");
            Expect(string.Join(" ", target.WordLocations([(4, 3)]).Select(p => $"{p.Word}@{p.Destination.X}")), "два@7", "words");
        });
        Check("an editor that cannot place its caret still places the words", () =>
        {
            var editor = new FakeEditor("") { KnowsCaret = false };
            var target = editor.Capture();
            Applies(target, "раз два");
            Expect(target.WordLocations([(4, 3)]).Count, 1, "words");
        });
        Check("no word flies into a field that has changed", () =>
        {
            var editor = new FakeEditor("");
            var target = editor.Capture();
            Applies(target, "раз");
            editor.Field = "другое";
            Expect(target.WordLocations([(0, 3)]).Count, 0, "words");
        });
    }

    private static void Rules()
    {
        Check("a space only after text", () =>
        {
            foreach (var text in new[] { "Привет, как дела?", "слово", "(цитата)", "он сказал \"да\"", "100%", "и так далее…", "«да»" })
                Expect(FieldText.LeadingSeparator(text, text.Length), " ", text);
            foreach (var text in new[] { "", "Привет, ", "строка\n", "github.com/", "user@", "(", "«", "пол-", "он сказал \"", "“" })
                Expect(FieldText.LeadingSeparator(text, text.Length), "", text);
            Expect(FieldText.LeadingSeparator("abc", 0), "", "the start of a text");
        });
        Check("what changes between two texts", () =>
        {
            Expect(FieldText.PlanChange("a b", "a b c"), new TextChange(3, 0, " c", 0), "added");
            Expect(FieldText.PlanChange("one two", "one too"), new TextChange(5, 2, "oo", 0), "ending");
            Expect(FieldText.PlanChange("раз два три", "раз пять три"), new TextChange(4, 7, "пять три", 0), "a short end is typed again");
            Expect(FieldText.PlanChange("привет мир как", "привет мир"), new TextChange(10, 4, "", 0), "shorter");
            Expect(FieldText.PlanChange("a\U0001F600b", "a\U0001F601b"), new TextChange(1, 3, "\U0001F601b", 0), "emoji");
            Expect(FieldText.PlanChange("раз и\u0306", "раз и\u0308"), new TextChange(4, 2, "и\u0308", 0), "accent");
            Expect(FieldText.PlanChange("да, " + Long, "нет, " + Long), new TextChange(0, 2, "нет", Long.Length + 2), "beginning");
            Expect(FieldText.PlanChange("да, " + Long, "нет, " + Long, toEnd: true),
                new TextChange(0, Long.Length + 4, "нет, " + Long, 0), "beginning, typed to the end");
            Expect(FieldText.PlanChange("\U0001F44E\U0001F3FD" + Long, "\U0001F44D\U0001F3FD" + Long),
                new TextChange(0, 4, "\U0001F44D\U0001F3FD", Long.Length), "an emoji of two parts");
        });
        Check("the caret below the text it is reported after", () =>
        {
            Rect dot = new(151, 66, 5, 17), below = new(27, 100, 1, 17), beside = new(156, 66, 1, 17);
            Expect(FieldText.CaretAfterLineBreak("Привет.\n", 7, 7, below, dot), 1, "line break");
            Expect(FieldText.CaretAfterLineBreak("Привет.\r\n", 7, 7, below, dot), 2, "two-character line break");
            Expect(FieldText.CaretAfterLineBreak("Привет.\n", 7, 7, beside, dot), 0, "drawn beside the text");
            Expect(FieldText.CaretAfterLineBreak("Привет.\n\n", 8, 8, new Rect(27, 84, 1, 17), new Rect(155, 66, 1, 17)), 0, "after a line break");
            Expect(FieldText.CaretAfterLineBreak("Привет. ", 7, 7, below, dot), 0, "before a space");
            Expect(FieldText.CaretAfterLineBreak("Привет.\n", 5, 7, below, dot), 0, "a selection");
            Expect(FieldText.CaretAfterLineBreak("Привет.\n", 7, 7, null, dot), 0, "the caret is not drawn");
            Expect(FieldText.CaretAfterLineBreak("Привет.\n", 7, 7, below, null), 0, "the text is not drawn");
        });
        Check("a paste without confirmation only where nothing was written", () =>
        {
            Expect(PasteFallback.Eligible(false, false, ""), true, "no field was ever found");
            Expect(PasteFallback.Eligible(true, false, ""), false, "a field was found");
            Expect(PasteFallback.Eligible(false, true, ""), false, "a write failed");
            Expect(PasteFallback.Eligible(false, false, "раз"), false, "something was written");
            Expect(PasteFallback.IsSupported("WoW"), true, "a program known to accept a paste");
            Expect(PasteFallback.IsSupported("notepad"), false, "any other program");
        });
    }
}
