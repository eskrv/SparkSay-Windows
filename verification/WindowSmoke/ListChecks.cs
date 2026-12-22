using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using static SparkSay.Checking;
using static SparkSay.Sight;

namespace SparkSay;

// The dictionary, the journal and the statistics.
public partial class MainWindow
{
    private static readonly (string, Action)[] ListChecks =
    [
        ("a double click on a bin deletes one entry, and «Отменить» brings back only that", DeleteEntry),
        ("a double click on a bin deletes one phrase, and «Отменить» brings back only that", DeletePhrase),
        ("an entry that cannot be deleted stays in the list", DeleteFailed),
        ("the journal is up to date when it opens and after midnight", FreshJournal),
        ("long replacements, large totals and the chart scale are shown whole", NothingCut),
    ];

    private static int AfterDoubleClick => System.Windows.Forms.SystemInformation.DoubleClickTime + 100;
    private static Button Bin(DependencyObject list, int row) => All<Button>(list).Where(b => "Удалить".Equals(b.ToolTip)).ElementAt(row);
    private Button UndoButton()
    {
        var undo = All<Button>(this).FirstOrDefault(b => b.IsVisible && "Отменить".Equals(b.Content));
        Require(undo != null, "nothing offers to take the deletion back");
        Require(Hidden(undo!) is null, "«Отменить» " + Hidden(undo!));
        return undo!;
    }

    private static void DeleteEntry() => InWindow((w, hand) =>
    {
        w.Open(w.DictionaryPage);
        string Kept() => string.Join(" ", w.settings.Dictionary.Select(r => r.To));
        hand.DoubleClick(Bin(w.ReplacementList, 1));
        Require(Kept() == "Слово0 Слово2 Слово3 Слово4", "a double click left " + Kept());
        // The dictionary goes on changing; only the deleted entry comes back.
        w.settings.Dictionary.Add(new("новое", "Новое"));
        w.settings.Dictionary.RemoveAll(r => r.To == "Слово4");
        hand.Click(w.UndoButton());
        Require(Kept() == "Слово0 Слово1 Слово2 Слово3 Новое", "after «Отменить» the dictionary holds " + Kept());
        Require(string.Join(" ", UserSettings.Load().Dictionary.Select(r => r.To)) == Kept(), "the file holds something else");
        Require(w.ReplacementList.Items.Count == 5, "the list shows " + w.ReplacementList.Items.Count);
        Wait(AfterDoubleClick);
        hand.Click(Bin(w.ReplacementList, 0));
        hand.Press(Key.Z, ModifierKeys.Control);
        Require(Kept().StartsWith("Слово0") && w.settings.Dictionary[0].Learned, "Ctrl+Z does not bring the entry back as it was");
    }, w =>
    {
        w.Height = 1000;
        Fill(w);
    });

    private static void DeletePhrase() => InWindow((w, hand) =>
    {
        w.Open(w.HistoryPage);
        string Kept() => string.Join(", ", w.history.Select(i => i.Text));
        hand.DoubleClick(Bin(w.HistoryList, 1));
        Require(Kept() == "Фраза 0, Фраза 2", "a double click left " + Kept());
        HistorySearch.Add(w.history, "Новая фраза", DateTimeOffset.Now.AddMinutes(1));
        hand.Click(w.UndoButton());
        Require(Kept() == "Новая фраза, Фраза 0, Фраза 1, Фраза 2", "after «Отменить» the journal holds " + Kept());
        Require(LocalHistory.Load().Count == 4, "the file holds " + LocalHistory.Load().Count);
    }, Fill);

    private static void DeleteFailed() => InWindow((w, hand) =>
    {
        w.Open(w.DictionaryPage);
        var file = Path.Combine(ModelFiles.Root, "settings.json");
        Directory.CreateDirectory(file);
        hand.Click(Bin(w.ReplacementList, 1));
        Require(w.settings.Dictionary.Count == 5 && w.settings.Dictionary[1].To == "Слово1" && w.ReplacementList.Items.Count == 5, "the entry is gone from the list and still in the file");
        Require(Unseen(w, "Не удалено") is null, "nothing says that it was not deleted");
        Directory.Delete(file);
        w.Open(w.HistoryPage);
        // What was said about the entry is not taken for a word about the phrase.
        if (w.FindName("MessageText") is TextBlock said)
            said.Text = "";
        Directory.CreateDirectory(Path.Combine(ModelFiles.Root, "history.json"));
        Wait(AfterDoubleClick);
        hand.Click(Bin(w.HistoryList, 1));
        Require(w.history.Count == 3 && w.history[1].Text == "Фраза 1", "the phrase is gone from the list and still in the file");
        Require(Unseen(w, "Не удалено") is null, "nothing says that the phrase was not deleted");
    }, w =>
    {
        w.Height = 1000;
        Fill(w);
    });

    private static void FreshJournal() => InWindow((w, hand) =>
    {
        // The list was made earlier, as it is after midnight.
        w.history.Insert(0, new HistoryItem(DateTimeOffset.Now, "Только что"));
        hand.Click(w.NavHistory);
        Wait(50);
        Require(Unseen(w, "Только что") is null, "the opened journal is an old one");
        var day = typeof(MainWindow).GetField("shownDay", BindingFlags.NonPublic | BindingFlags.Instance);
        Require(day != null, "nothing notices that a new day has begun");
        w.history[0] = new HistoryItem(DateTimeOffset.Now, "Уже завтра");
        day!.SetValue(w, DateTime.Today.AddDays(-1));
        ((System.Windows.Threading.DispatcherTimer)typeof(MainWindow).GetField("dayClock", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(w)!).Interval = TimeSpan.FromMilliseconds(20);
        Wait(200);
        Require(Unseen(w, "Уже завтра") is null && (DateTime)day.GetValue(w)! == DateTime.Today, "the open journal does not change with the day");
    }, Fill);

    private static void NothingCut() => InWindow((w, hand) =>
    {
        w.Open(w.DictionaryPage);
        Wait(50);
        var star = All<FrameworkElement>(w.ReplacementList).First(e => e.IsVisible && "Выучено из вашего исправления".Equals(e.ToolTip));
        Require(Hidden(star) is null, "the mark of a learned entry " + Hidden(star));
        var row = All<Grid>(w.ReplacementList).First(g => g.ColumnDefinitions.Count == 3 && g.IsAncestorOf(star));
        double end = row.ColumnDefinitions[0].ActualWidth + row.ColumnDefinitions[1].ActualWidth;
        double right = star.TransformToAncestor(row).Transform(new Point(star.ActualWidth, 0)).X;
        Require(right <= end + 1, $"the mark of a learned entry is at {right:F0} and its column ends at {end:F0}");
        Require(Unseen(w, "Москва") is null, "a long replacement " + Unseen(w, "Москва"));

        w.Width = w.MinWidth;
        w.Open(w.StatsPage);
        foreach (var total in new[] { w.StatWords, w.StatSessions, w.Statistics, w.StatSpeed })
        {
            total.Text = "1 234 567";
            Wait(30);
            Require(Hidden(total) is null, total.Name + " " + Hidden(total));
            var lines = All<FrameworkElement>(w.StatsPage).OfType<Border>().Where(b => b.IsVisible && Math.Abs(b.ActualWidth - 1) < .1).ToList();
            var place = total.TransformToAncestor(w.StatsPage).TransformBounds(new Rect(total.RenderSize));
            Require(!lines.Any(l => l.TransformToAncestor(w.StatsPage).Transform(new Point()).X is var x && x > place.Left && x < place.Right), total.Name + " runs over the line beside it");
        }
        foreach (var mark in w.ChartAxis.Children.OfType<TextBlock>())
            Require(mark.ActualHeight < mark.FontSize * 2, "the chart scale breaks «" + mark.Text + "» into two lines");
    }, w =>
    {
        w.settings.Dictionary =
        [
            new("мой адрес", "Москва, улица Большая Академическая, дом 15, корпус 2, квартира 148, домофон 148К", true),
            new("гитхаб", "GitHub")
        ];
        w.stats.Record(string.Join(" ", Enumerable.Repeat("слово", 6000)), TimeSpan.FromMinutes(40));
        w.RefreshDictionary();
        w.RefreshStats();
    });
}
