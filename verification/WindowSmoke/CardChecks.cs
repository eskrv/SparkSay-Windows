using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using static SparkSay.Checking;
using static SparkSay.Sight;

namespace SparkSay;

// The card that edits one dictionary entry.
public partial class MainWindow
{
    private static readonly (string, Action)[] CardChecks =
    [
        ("a new entry is typed and saved without the mouse", NewEntryByKeyboard),
        ("everything on the card is reached with Tab", CardStops),
        ("variants are removed and edited with the keyboard and the mouse", Variants),
        ("a long variant keeps its ✕ inside the card", LongVariant),
        ("a card with many variants fits the screen", ManyVariants),
    ];

    // Opens the card, lets the check work with it and returns how it was closed.
    private static bool? InCard(MainWindow owner, DictionaryEntryWindow card, Action<Hand> work)
    {
        ExceptionDispatchInfo? failure = null;
        card.Loaded += (_, _) => card.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () =>
        {
            try
            {
                Wait(100);
                work(new Hand(card));
            }
            catch (Exception ex)
            {
                failure = ExceptionDispatchInfo.Capture(ex);
            }
            finally
            {
                card.Close();
            }
        });
        var answer = card.ShowDialog();
        failure?.Throw();
        return answer;
    }
    private static void Type(string text) => ((TextBox)Keyboard.FocusedElement).Text = text;
    // Presses Tab until the control with this name has the focus.
    private static FrameworkElement TabTo(Hand hand, string name)
    {
        for (int i = 0; i < 40; i++)
        {
            if (Keyboard.FocusedElement is FrameworkElement stop && Spoken(stop).StartsWith(name))
                return stop;
            hand.Press(Key.Tab);
        }
        throw new CheckFailed($"Tab does not reach «{name}»");
    }

    private static void NewEntryByKeyboard() => InWindow((w, _) =>
    {
        var card = new DictionaryEntryWindow(w, null, []);
        var answer = InCard(w, card, hand =>
        {
            Type("SparkSay");
            hand.Press(Key.Enter);
            Type("спарк сэй");
            hand.Press(Key.Enter);
            Require(card.IsVisible && Keyboard.FocusedElement is TextBox { Text: "" }, "Enter in the variant field does not add a variant");
            Type("спарк сей, спаркс");
            hand.Press(Key.Enter);
            Require(card.IsVisible, "Enter closed the card with a variant in the field");
            hand.Press(Key.Enter);
            Require(!card.IsVisible, "Enter in the empty field does not save");
        });
        Require(answer == true && card.Replacement == "SparkSay" && card.Variants.SequenceEqual(["спарк сэй", "спарк сей", "спаркс"]),
            $"{answer}: {card.Replacement} for {string.Join(", ", card.Variants)}");

        card = new DictionaryEntryWindow(w, "SparkSay", ["спарк"]);
        answer = InCard(w, card, hand =>
        {
            Type("спарк сэй");
            hand.Press(Key.Enter, ModifierKeys.Control);
            Require(!card.IsVisible, "Ctrl+Enter does not save");
        });
        Require(answer == true && card.Variants.SequenceEqual(["спарк", "спарк сэй"]), "Ctrl+Enter saved " + string.Join(", ", card.Variants));

        card = new DictionaryEntryWindow(w, null, []);
        InCard(w, card, hand =>
        {
            hand.Press(Key.Enter, ModifierKeys.Control);
            Require(card.IsVisible && Unseen(card, "Укажите, как писать") is null, "an empty entry is not refused");
        });
        card = new DictionaryEntryWindow(w, "SparkSay", ["спарк"]);
        answer = InCard(w, card, hand => hand.Press(Key.Escape));
        Require(answer == false, "Esc does not cancel");
    });

    private static void CardStops() => InWindow((w, _) =>
    {
        var card = new DictionaryEntryWindow(w, "SparkSay", ["спарк сэй", "спарк сей"]);
        InCard(w, card, hand =>
        {
            var wrong = new List<string>();
            foreach (var name in new[] { "Сохранить", "Отмена", "Удалить замену", "Закрыть", "спарк сэй", "Писать как", "Когда распознано как" })
            {
                var stop = TabTo(hand, name);
                if (FocusMark(card, stop) < 30)
                    wrong.Add(name + " is not marked");
            }
            foreach (var peer in Peers(System.Windows.Automation.Peers.UIElementAutomationPeer.CreatePeerForElement(card)).Where(p => p.IsControlElement()))
                if (Unspeakable(peer.GetName()) is { } bad)
                    wrong.Add("«" + bad + "» is read aloud");
            Require(wrong.Count == 0, string.Join("; ", wrong));
        });
        foreach (var key in new[] { Key.Enter, Key.Space })
        {
            card = new DictionaryEntryWindow(w, "SparkSay", ["спарк"]);
            Require(InCard(w, card, hand =>
            {
                TabTo(hand, "Отмена");
                hand.Press(key);
                Require(!card.IsVisible, key + " on «Отмена» does nothing");
            }) == false, key + " on «Отмена» saved the entry");
        }
        card = new DictionaryEntryWindow(w, "SparkSay", ["спарк"]);
        Require(InCard(w, card, hand =>
        {
            TabTo(hand, "Удалить замену");
            hand.Press(Key.Space);
        }) == true && card.DeleteRequested, "«Удалить замену» does nothing");
    });

    private static void Variants() => InWindow((w, _) =>
    {
        var card = new DictionaryEntryWindow(w, "SparkSay", ["первый", "второй", "третий", "четвёртый"]);
        var answer = InCard(w, card, hand =>
        {
            TabTo(hand, "первый");
            hand.Press(Key.Right);
            Require(Spoken((UIElement)Keyboard.FocusedElement).StartsWith("второй"), "the arrow does not go to the next variant");
            hand.Press(Key.Delete);
            Require(Spoken((UIElement)Keyboard.FocusedElement).StartsWith("третий"), "after a variant is removed the focus is on " + Which(Keyboard.FocusedElement));
            hand.Press(Key.Enter);
            Require(card.IsVisible && Keyboard.FocusedElement is TextBox { Text: "третий" }, "Enter on a variant does not take it to the field");
            Type("третья");
            hand.Press(Key.Enter);
            // The mouse: ✕ removes, the text edits.
            hand.Click(All<FrameworkElement>(card).First(e => e.IsVisible && "Убрать вариант".Equals(e.ToolTip)));
            Require(card.IsVisible && Unseen(card, "первый") != null, "✕ does not remove a variant");
            hand.Click(All<TextBlock>(card).First(t => t.Text == "четвёртый"));
            Require(Keyboard.FocusedElement is TextBox { Text: "четвёртый" }, "a click does not take a variant to the field");
            hand.Press(Key.Enter, ModifierKeys.Control);
        });
        Require(answer == true && card.Variants.SequenceEqual(["третья", "четвёртый"]), "the card saved " + string.Join(", ", card.Variants));
    });

    private static void LongVariant() => InWindow((w, _) =>
    {
        const string text = "очень длинная фраза которую модель услышала вместо короткого названия программы";
        var card = new DictionaryEntryWindow(w, "SparkSay", ["спарк", text]);
        InCard(w, card, _ =>
        {
            var field = All<TextBox>(card).Last();
            double edge = field.TransformToAncestor(card).Transform(new Point(field.ActualWidth, 0)).X;
            foreach (var remove in All<FrameworkElement>(card).Where(e => "Убрать вариант".Equals(e.ToolTip)))
                Require(remove.TransformToAncestor(card).Transform(new Point(remove.ActualWidth, 0)).X is var right && right <= edge + 1, $"a ✕ is at {right:F0} and the card's content ends at {edge:F0}");
            var line = All<TextBlock>(card).First(t => t.Text == text);
            Require(line.TextTrimming != TextTrimming.None, "the variant is cut without a sign");
            Require(All<FrameworkElement>(card).Any(e => e.IsAncestorOf(line) && e.ToolTip?.ToString()?.Contains(text) == true) || line.ToolTip?.ToString()?.Contains(text) == true,
                "nothing shows the whole variant");
        });
    });

    private static void ManyVariants() => InWindow((w, _) =>
    {
        var card = new DictionaryEntryWindow(w, "SparkSay", Enumerable.Range(0, 60).Select(i => "вариант распознавания " + i));
        InCard(w, card, hand =>
        {
            var screen = SystemParameters.WorkArea;
            Require(card.ActualHeight <= screen.Height && card.Top >= screen.Top - 1 && card.Top + card.ActualHeight <= screen.Bottom + 1,
                $"the card is {card.ActualHeight:F0} high at {card.Top:F0} on a screen of {screen.Height:F0}");
            foreach (var words in new[] { "Сохранить", "Писать как", "Регистр букв" })
                Require(Unseen(card, words) is null, $"«{words}» {Unseen(card, words)}");
            // The last variants can be scrolled to.
            var last = All<TextBlock>(card).First(t => t.Text == "вариант распознавания 59");
            last.BringIntoView();
            Wait();
            Require(Hidden(last) is null, "the last variant " + Hidden(last));
        });
    });
}
