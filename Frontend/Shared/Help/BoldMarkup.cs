using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;

namespace Frontend.Shared.Help;

/// <summary>
/// Attached text for a TextBlock where **two stars** around a word make it semibold (help.yaml marks the names to look
/// for on screen that way): BoldMarkup.Text="Click **Start Data Logging**." An unmatched ** is shown as typed.
/// </summary>
public static class BoldMarkup
{
    public static readonly DependencyProperty TextProperty = DependencyProperty.RegisterAttached(
        "Text", typeof(string), typeof(BoldMarkup), new PropertyMetadata("", (target, e) =>
        {
            if (target is TextBlock block)
            {
                block.Inlines.Clear();
                block.Inlines.AddRange(Parse(e.NewValue as string ?? ""));
            }
        }));

    public static string GetText(DependencyObject target) => (string)target.GetValue(TextProperty);

    public static void SetText(DependencyObject target, string value) => target.SetValue(TextProperty, value);

    /// <summary><paramref name="text"/> as shown, without the ** marks (for search).</summary>
    public static string Plain(string text) => string.Concat(Parse(text).Select(run => run.Text));

    /// <summary>The runs of <paramref name="text"/>: plain, and semibold between pairs of **.</summary>
    public static IReadOnlyList<Run> Parse(string text)
    {
        var parts = text.Split("**");
        var runs = new List<Run>();

        // Parts at odd positions are between a pair of **; an odd number of ** leaves the last one unpaired.
        var paired = parts.Length % 2 == 1 ? parts.Length : parts.Length - 1;

        for (var i = 0; i < parts.Length; i++)
        {
            var bold = i % 2 == 1 && i < paired;
            var part = i == paired ? "**" + parts[i] : parts[i];

            if (part.Length > 0)
            {
                runs.Add(bold ? new Run(part) { FontWeight = FontWeights.SemiBold } : new Run(part));
            }
        }

        return runs;
    }
}
