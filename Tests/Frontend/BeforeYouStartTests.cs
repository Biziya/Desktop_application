using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using Frontend.Shared.Help;
using Frontend.Shared.Infrastructure;

namespace Ct007.Tests.FrontendTests;

/// <summary>GUIDE-01…06: the startup Reminder and Help's Before you start, read from one source (help.yaml reminder).</summary>
public static partial class GammaCoreLogUpdateTests
{
    [Test("GUIDE-01", "Reminder: first start shows 3 numbered steps with the names in bold; Got it closes it for good")]
    public static async Task BeforeYouStartFirstStart()
    {
        using var folder = new TestFolder();
        var path = folder.Path("ui-settings.json");
        var (main, window, _) = await HelpShell(folder, UiSettings.Load(path));

        try
        {
            main.Help.OpenGuideIfNotSeen();
            await Settle(window);

            var card = Within<FrameworkElement>(window, "BeforeYouStart");
            Assert.True(card.IsVisible, "shown at the first start");
            Assert.Equal("Reminder", Within<TextBlock>(card, "BeforeYouStartTitle").Text, "title");
            Assert.True(Descendants(card).OfType<TextBlock>().Any(t => t.Text == "Quick check before you begin. This only takes a minute."), "subtitle");
            var steps = Within<ItemsControl>(card, "BeforeYouStartSteps");
            Assert.Equal(3, steps.Items.Count, "three steps");

            var bold = Descendants(steps).OfType<TextBlock>().Where(t => BoldMarkup.GetText(t).Length > 0).SelectMany(t => t.Inlines.OfType<Run>())
                .Where(r => r.FontWeight == FontWeights.SemiBold).Select(r => r.Text).ToArray();
            Assert.Sequence(new[] { "CT007", "Start Data Logging" }, bold, "names to find are bold");
            Assert.False(Descendants(card).OfType<TextBlock>().Any(t => t.Text.Contains("**", StringComparison.Ordinal)), "no ** shown");
            Assert.Sequence(new[] { "1", "2", "3" },
                Descendants(steps).OfType<TextBlock>().Select(t => t.Text).Where(t => t is "1" or "2" or "3"), "numbered");

            var gotIt = Within<Button>(card, "BeforeYouStartGotIt");
            Assert.Equal("Got it", gotIt.Content as string, "Got it button");
            Assert.True(AutomationProperties.GetHelpText(gotIt).Length > 0, "Got it has a screen-reader help text");
            gotIt.Command.Execute(null);
            await Settle(window);
            Assert.False(card.IsVisible, "Got it closes it");
            Assert.True(UiSettings.Load(path).BeforeYouStartSeen, "remembered");

            var next = new HelpPanel(HelpSettings.Load(AppContext.BaseDirectory), UiSettings.Load(path));
            next.OpenGuideIfNotSeen();
            Assert.False(next.IsGuideOpen, "not shown again at the next start");
        }
        finally
        {
            window.Close();
        }
    }

    [Test("GUIDE-02", "Reminder: Esc closes it; Show reminder in Help's Before you start reopens it and closes Help")]
    public static async Task BeforeYouStartReopen()
    {
        using var folder = new TestFolder();
        var (main, window, drawer) = await HelpShell(folder);

        try
        {
            main.Help.OpenGuide();
            await Settle(window);
            Assert.True(main.Help.IsGuideOpen, "open");
            Press(window, Key.Escape);
            Assert.False(main.Help.IsGuideOpen, "Esc closes the guide");

            main.ToggleHelp();
            await Settle(window);
            Assert.Equal("Core Information", main.Help.Page?.Page, "Help on Core Information");
            var link = Descendants(drawer).OfType<TextBlock>().Where(t => t.IsVisible).SelectMany(t => t.Inlines.OfType<Hyperlink>())
                .Single(h => AutomationProperties.GetAutomationId(h) == "HelpShowReminder");
            Assert.Equal("Show reminder", new TextRange(link.ContentStart, link.ContentEnd).Text, "link text");
            link.Command.Execute(null);
            await Settle(window);
            Assert.False(main.Help.IsOpen, "Help closes");
            Assert.True(main.Help.IsGuideOpen && Within<FrameworkElement>(window, "BeforeYouStart").IsVisible, "the guide shows again");

            Press(window, Key.F1);
            Press(window, Key.Escape);
            Assert.False(main.Help.IsGuideOpen, "Esc closes the guide first, on top of Help");
            Assert.True(main.Help.IsOpen, "Help stays open");
        }
        finally
        {
            window.Close();
        }
    }

    [Test("GUIDE-05", "One source: Help's Core Information Before you start = the Reminder's steps (numbered, bold names); no GammaGuard or SPP")]
    public static async Task HelpBeforeYouStartMatchesReminder()
    {
        var help = HelpSettings.Load(AppContext.BaseDirectory);
        var core = help.For("Core Information")!;
        Assert.Sequence(help.Reminder!.Steps.Select(s => s.Summary), core.BeforeYouStart, "lines are the reminder summaries");
        Assert.Sequence(new[] { "Open the CT008 app.", "In CT008, connect to your CT007 device.", "Click Start Data Logging." },
            core.BeforeYouStart.Select(BoldMarkup.Plain), "the three steps, in order");
        Assert.Sequence(new[] { "1.", "2.", "3." }, core.BeforeYouStartLines.Select(l => l.Mark), "numbered");
        Assert.Sequence(new[] { "•" }, help.For("Monitoring")!.BeforeYouStartLines.Select(l => l.Mark), "other pages keep bullets");

        var yaml = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, HelpSettings.File));
        Assert.False(yaml.Contains("GammaGuard", StringComparison.Ordinal) || yaml.Contains("SPP", StringComparison.Ordinal)
            || yaml.Contains("Gamma Guard CT008", StringComparison.Ordinal), "no GammaGuard, SPP or Gamma Guard CT008 in help.yaml");
        Assert.Equal(1, yaml.Split("(by Gamma Guard)").Length - 1, "the maker is named once");

        // Shown in the drawer: numbered, with the names in bold.
        using var folder = new TestFolder();
        var (main, window, drawer) = await HelpShell(folder);

        try
        {
            main.ToggleHelp();
            await Settle(window);
            var lines = Within<ItemsControl>(drawer, "HelpBeforeYouStartLines");
            var bold = Descendants(lines).OfType<TextBlock>().SelectMany(t => t.Inlines.OfType<Run>())
                .Where(r => r.FontWeight == FontWeights.SemiBold).Select(r => r.Text).ToArray();
            Assert.Sequence(new[] { "CT008", "CT007", "Start Data Logging" }, bold, "names in bold");
            Assert.False(Descendants(lines).OfType<TextBlock>().Any(t => t.Text.Contains("**", StringComparison.Ordinal)), "no ** shown");
        }
        finally
        {
            window.Close();
        }

        // help.yaml validation of the flag.
        using var bad = new TestFolder();
        Directory.CreateDirectory(bad.Path("Config"));
        const string page = "pages:\n  - page: Measurement\n    purpose: x\n    steps: [a]\n    items: [{control: c, does: d}]\n"
            + "    troubleshooting: [{problem: p, fix: f}]\n    beforeYouStartFromReminder: true\n";

        void Fails(string yaml, string key, string what)
        {
            File.WriteAllText(bad.Path(HelpSettings.File), yaml);
            Assert.Contains(key, Assert.Throws<InvalidDataException>(() => HelpSettings.Load(bad.Root), what).Message, $"{what}: names the key");
        }

        Fails(page, "pages[0].beforeYouStartFromReminder", "no reminder");
        Fails(page + "    beforeYouStart: [x]\n" + "reminder: {title: R, steps: [{title: t, summary: s}]}\n", "pages[0].beforeYouStart", "both");
        Fails(page + "reminder: {title: R, steps: [{title: t}]}\n", "reminder.steps[0].summary", "step without summary");
    }
    [Test("GUIDE-04", "No binding errors with the Reminder open")]
    public static async Task GuideRenders()
    {
        Wpf.EnsureResources();
        using var folder = new TestFolder();
        var (main, _) = await Shell(folder, HelpSettings.Load(AppContext.BaseDirectory));
        var errors = await Wpf.RenderWindow(new Frontend.MainWindow(main), "before-you-start", beforeCapture: main.Help.OpenGuide);
        Assert.Sequence(Array.Empty<string>(), errors, "binding errors with the guide open");
    }

    [Test("GUIDE-06", "Before you start is named only in Help: the Reminder never says it; one chip, under On this page, jumps to it")]
    public static async Task BeforeYouStartOnlyInHelp()
    {
        HelpDrawer.AnimationsEnabled = () => false;
        using var folder = new TestFolder();
        var (main, window, drawer) = await HelpShell(folder);

        try
        {
            main.Help.OpenGuide();
            await Settle(window);
            var card = Within<FrameworkElement>(window, "BeforeYouStart");
            Assert.False(Descendants(card).OfType<TextBlock>().Any(t => t.Text.Contains("Before you start", StringComparison.OrdinalIgnoreCase)),
                "the Reminder never says Before you start");
            main.Help.CloseGuide();

            main.ToggleHelp();
            await Settle(window);
            Assert.Equal("Core Information", main.Help.Page?.Page, "Help on Core Information");
            var named = Descendants(drawer).OfType<Button>().Where(b => b.IsVisible && b.Content as string == "Before you start").ToArray();
            Assert.Equal(1, named.Length, "one Before you start button");
            Assert.Equal("HelpChip", AutomationProperties.GetAutomationId(named[0]), "and it is the On this page chip");

            // From further down, the chip jumps back to the Before you start box.
            main.Help.ScrollToSectionCommand.Execute(HelpSections.Troubleshooting);
            await Settle(window);
            Assert.True(drawer.PageScroller.VerticalOffset > 0, "scrolled down first");
            named[0].Command.Execute(named[0].CommandParameter);
            await Settle(window);
            Assert.Near(Math.Min(drawer.OffsetOf(HelpSections.BeforeYouStart), drawer.PageScroller.ScrollableHeight),
                drawer.PageScroller.VerticalOffset, 2, "the chip scrolls to Before you start");
            Assert.Equal(HelpSections.BeforeYouStart, main.Help.ActiveSection, "and highlights it");
        }
        finally
        {
            window.Close();
            HelpDrawer.AnimationsEnabled = () => SystemParameters.ClientAreaAnimation;
        }

        // Picture of Help on Core Information (CT007_SCREENSHOTS), checked for binding errors.
        using var second = new TestFolder();
        var (shown, _) = await Shell(second, HelpSettings.Load(AppContext.BaseDirectory));
        var errors = await Wpf.RenderWindow(new Frontend.MainWindow(shown), "core-information-help", beforeCapture: shown.ToggleHelp);
        Assert.Sequence(Array.Empty<string>(), errors, "binding errors with Help open on Core Information");
    }

    [Test("GUIDE-03", "**bold** markup: pairs become semibold runs, an unpaired ** is shown as typed; no guide in help.yaml means no button")]
    public static void BoldMarkupAndOptionalGuide()
    {
        string Show(string text) => string.Join("|", BoldMarkup.Parse(text).Select(r => (r.FontWeight == FontWeights.SemiBold ? "B:" : "") + r.Text));

        Assert.Equal("Click |B:Start| now.", Show("Click **Start** now."), "one pair");
        Assert.Equal("B:A| and |B:B", Show("**A** and **B**"), "two pairs, at the ends");
        Assert.Equal("a |B:b| c |**d", Show("a **b** c **d"), "unpaired ** kept");
        Assert.Equal("plain", Show("plain"), "no markup");
        Assert.Equal("", Show(""), "empty");

        var noGuide = new HelpPanel(null);
        Assert.False(noGuide.HasGuide, "no guide");
        noGuide.OpenGuide();
        Assert.False(noGuide.IsGuideOpen, "nothing to open");
        Assert.False(noGuide.OpenGuideCommand.CanExecute(null), "button disabled");
    }
}
