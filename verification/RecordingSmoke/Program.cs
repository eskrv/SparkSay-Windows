using SparkSay;

// One recording from the key press to the recognised text, with a microphone and a
// recogniser that do what the check asks of them.
int failures = 0;
void Require(bool condition, string message)
{
    Console.WriteLine((condition ? "PASS " : "FAIL ") + message);
    if (!condition)
        failures++;
}
static Task Start(Recording r, string model = "tinyasr") => r.StartAsync("auto", model, "", (_, _, _, _) => { });
async Task<Exception?> Error(Task task)
{
    try
    {
        await task.WaitAsync(TimeSpan.FromSeconds(10));
        return null;
    }
    catch (Exception ex)
    {
        return ex;
    }
}
async Task<bool> Soon(Func<bool> condition)
{
    for (int i = 0; i < 200 && !condition(); i++)
        await Task.Delay(10);
    return condition();
}
const int block = 1280;

{
    TinyAsr.Reset();
    TinyAsr.Loaded.Reset();
    var mic = new FakeMicrophone();
    var r = new Recording(_ => mic);
    bool listening = false;
    r.Listening += () => listening = true;
    var start = Start(r);
    Require(await Soon(() => listening) && !start.IsCompleted, "the microphone listens before the model is loaded");
    mic.Speak(1000, 5);
    TinyAsr.Loaded.Set();
    await start;
    await Task.Delay(100);
    Require(TinyAsr.Heard == 0, "nothing is recognised before the dictation is accepted");
    r.Accept();
    mic.Speak(1000, 5);
    Require(await r.StopAsync() == "heard " + 10 * block, "words said while the model was loading are recognised");
    Require(await Soon(() => mic.Disposed) && !r.Silent && !r.DeviceLost, "the microphone is released");
}
{
    TinyAsr.Reset();
    var mic = new FakeMicrophone();
    var r = new Recording(_ => mic);
    var start = Start(r);
    await start;
    mic.Speak(1000, 5);
    r.Discard();
    Require(await r.StopAsync() == "" && TinyAsr.Heard == 0, "a refused dictation is never recognised");
    Require(await Soon(() => mic.Disposed) && !mic.Capturing, "a refused dictation closes the microphone");
}
{
    TinyAsr.Reset();
    var mic = new FakeMicrophone();
    mic.Opened.Reset();
    var r = new Recording(_ => mic);
    var start = Start(r);
    r.Accept();
    await Soon(() => mic.Asked);
    var stop = r.StopAsync();
    await Task.Delay(100);
    mic.Opened.Set();
    Require(await Error(start) == null && await Error(stop) == null && await Soon(() => mic.Disposed) && !mic.Capturing,
        "a stop while the microphone is opening is not lost");
}
{
    TinyAsr.Reset();
    var mic = new FakeMicrophone { StartsLater = true };
    var r = new Recording(_ => mic);
    await Start(r);
    r.Accept();
    var stop = r.StopAsync();
    mic.Capturing = true;
    mic.Speak(1000);
    Require(!mic.Capturing && await stop == "heard " + block, "a stop that comes before the first sound takes effect with it");
}
{
    TinyAsr.Reset();
    var mic = new FakeMicrophone { Refusal = new InvalidOperationException("Микрофон не найден") };
    var r = new Recording(_ => mic);
    var error = await Error(Start(r));
    Require(error?.Message == "Микрофон не найден" && await Soon(() => mic.Disposed), "a microphone that cannot open says why");
}
{
    TinyAsr.Reset();
    var mic = new FakeMicrophone();
    mic.Opened.Reset();
    var r = new Recording(_ => mic) { OpenLimit = TimeSpan.FromSeconds(1.5) };
    var error = await Error(Start(r));
    Require(error?.Message.StartsWith("Микрофон не отвечает") == true, "a hung microphone does not hang the dictation");
    Require(await Task.WhenAny(r.StopAsync(), Task.Delay(700)) is Task<string>, "and is not waited for again");
    mic.Opened.Set();
    Require(await Soon(() => mic.Answered && !mic.Capturing), "a microphone that answers too late is closed");
}
{
    TinyAsr.Reset();
    TinyAsr.Loaded.Reset();
    var mic = new FakeMicrophone();
    var r = new Recording(_ => mic) { LoadLimit = TimeSpan.FromMilliseconds(200) };
    var error = await Error(Start(r));
    Require(error?.Message == "Модель загружается слишком долго. Повторите диктовку.", "a slow model is reported in Russian");
    TinyAsr.Loaded.Set();
}
{
    TinyAsr.Reset();
    var mic = new FakeMicrophone();
    var r = new Recording(_ => mic);
    await Start(r);
    r.Accept();
    mic.Speak(1000, 3);
    mic.Unplug();
    Require(await r.StopAsync() == "heard " + 3 * block && r.DeviceLost, "an unplugged microphone keeps what it heard");
}
{
    TinyAsr.Reset();
    var mic = new FakeMicrophone();
    var r = new Recording(_ => mic);
    await Start(r);
    r.Accept();
    mic.Unplug();
    Require((await Error(r.StopAsync()))?.Message == "Микрофон отключился. Подключите его и повторите.",
        "a microphone unplugged before it heard anything is an error");
}
foreach (bool refuses in new[] { true, false })
{
    TinyAsr.Reset();
    var mic = new FakeMicrophone { Mute = !refuses, StopRefusal = refuses ? new InvalidOperationException("waveInStop") : null };
    var r = new Recording(_ => mic);
    await Start(r);
    r.Accept();
    mic.Speak(1000, 3);
    Require(await r.StopAsync() == "heard " + 3 * block && !r.DeviceLost && await Soon(() => mic.Disposed),
        refuses ? "an error while the microphone stops loses nothing" : "a microphone that does not confirm the stop loses nothing");
}
{
    TinyAsr.Reset();
    var mic = new FakeMicrophone { Mute = true };
    var r = new Recording(_ => mic);
    await Start(r);
    mic.Speak(1000, 600);
    Require(!mic.Capturing && r.FellBehind, "a recogniser that falls far behind ends the recording");
    r.Accept();
    await Soon(() => TinyAsr.Heard > 0);
    mic.Speak(1000, 3);
    Require(await r.StopAsync() == "heard " + 512 * block, "and what was recorded before that is recognised, without a gap");
}
{
    TinyAsr.Reset();
    var mic = new FakeMicrophone();
    var r = new Recording(_ => mic);
    await Start(r);
    r.Accept();
    mic.Speak(1, 20);
    await r.StopAsync();
    Require(r.Silent, "a muted microphone is noticed");
}
{
    TinyAsr.Reset();
    var mic = new FakeMicrophone();
    var r = new Recording(_ => mic);
    await Start(r);
    r.Accept();
    // The last block crosses the limit.
    mic.Speak(1000, samples: 100);
    for (int i = 0; i < 11250; i++)
    {
        mic.Speak(1000);
        if (i % 100 == 0)
            await Soon(() => TinyAsr.Heard >= i * (long)block);
    }
    Require(!mic.Capturing && r.LimitReached, "the recording ends at 15 minutes");
    Require(await r.StopAsync() == "heard " + 15L * 60 * 16000, "and is recognised to the last sample");
}
{
    TinyAsr.Reset();
    TinyAsr.Finished.Reset();
    var mic = new FakeMicrophone();
    var r = new Recording(_ => mic) { FinishLimit = TimeSpan.FromMilliseconds(200) };
    await Start(r);
    r.Accept();
    mic.Speak(1000);
    var error = await Error(r.StopAsync());
    Require(error is TimeoutException && await Soon(() => TinyAsr.Aborted), "recognition that takes too long is stopped");
}
{
    var mic = new FakeMicrophone();
    var r = new Recording(_ => mic);
    await Start(r, "batch");
    r.Accept();
    mic.Speak(1000, 4);
    Require(await r.StopAsync() == "batch " + 4 * block, "a model that recognises afterwards gets the whole recording");
}
Console.WriteLine(failures == 0 ? "Recording tests passed." : $"{failures} recording check(s) failed.");
return failures == 0 ? 0 : 1;
