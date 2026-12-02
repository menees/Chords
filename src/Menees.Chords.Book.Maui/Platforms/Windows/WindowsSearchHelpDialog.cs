#region Using Directives

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using WinScrollViewer = Microsoft.UI.Xaml.Controls.ScrollViewer;

#endregion

namespace Menees.Chords.Book.Maui.Platforms.Windows;

internal static class WindowsSearchHelpDialog
{
	#region Public Methods

	public static async Task ShowAsync(Microsoft.Maui.Controls.Page owner, CancellationToken cancellationToken = default)
	{
		cancellationToken.ThrowIfCancellationRequested();
		if (owner.Handler?.PlatformView is not FrameworkElement { XamlRoot: not null } root)
		{
			throw new InvalidOperationException("Search Help is not available yet.");
		}

		const int SectionGap = 16;
		const int ParagraphGap = 6;
		const int MaximumContentHeight = 560;
		const int ScrollbarGutter = 24;
		const string Fields = "Use title, artist, tag, key, genre, album, time, capo, or duration. "
			+ "Use an exact time signature such as time:6/8. Enter duration in seconds or m:ss.";
		const string Wildcards = "* matches any number of characters and ? matches one. A field pattern matches the whole value, "
			+ "as in tag:Christ* or artist:\"*Jones\". Wildcards work inside quotes.";
		const string Escapes = """Use a backslash to escape special characters, as in tag:\!Important, tag:\*, or tag:what\?."""
			+ """ Use \\ for a backslash and \" for a quote. Square brackets are literal.""";
		const string BooleanOperators = "Use uppercase NOT, AND, and OR, in that order of precedence. Parentheses group terms. "
			+ "Quote or escape an operator or parenthesis to search for it as text.";
		const string LuceneGuide = "https://lucene.apache.org/core/10_4_0/queryparser/org/apache/lucene/queryparser/flexible/standard/"
			+ "StandardQueryParser.html#boolean-operators-and-grouping-heading";
		StackPanel sections = new() { Spacing = SectionGap, Margin = new(0, 0, ScrollbarGutter, 0) };
		AddSection(
			"Combine terms",
			"Adjacent terms must all match. Plain text matches substrings. Use double quotes to group words into a phrase.",
			"""(artist:"Joni Mitchell" OR artist:"Carole King") AND NOT tag:Live""",
			BooleanOperators);
		AddSection(
			"Search by field",
			Fields,
			"Genre is independent of tags and can come from source metadata such as {meta: genre Folk}.");
		AddSection(
			"Match patterns and exclude values",
			Wildcards,
			"Use tag:* to find songs with tags or tag:!* to find songs without tags.",
			"Place ! just after a field’s colon to exclude a value, as in tag:!LyricOnly. Songs without that field also match.");
		AddSection(
			"Search for literal characters",
			Escapes);
		AddSection(
			"Filter by status",
			"Use true or false with archived, display, metronome, multiple, recovery, and archivedfiles. Enable Show Archived to include archived songs.");
		AddSection(
			"Save a search",
			"Choose New Tab from Song Views to save the current search. The search box narrows that saved search when you open the tab.",
			"The text in the search box follows you between tabs. Setlists matches that text against setlist names, dates, and notes.",
			"Existing saved searches keep their original interpretation until you change their saved filter.");
		sections.Children.Add(new HyperlinkButton
		{
			Content = "Lucene guide to Boolean operators and grouping",
			NavigateUri = new Uri(LuceneGuide),
		});

		ContentDialog dialog = new()
		{
			Title = "Search Help", XamlRoot = root.XamlRoot, RequestedTheme = root.ActualTheme,
			Content = new WinScrollViewer
			{
				Content = sections, MaxHeight = MaximumContentHeight,
				VerticalScrollBarVisibility = Microsoft.UI.Xaml.Controls.ScrollBarVisibility.Auto,
			},
			CloseButtonText = "Close", DefaultButton = ContentDialogButton.Close,
		};
		await dialog.ShowAsync().AsTask(cancellationToken).ConfigureAwait(true);

		void AddSection(string title, params string[] paragraphs)
		{
			StackPanel section = new() { Spacing = ParagraphGap };
			TextBlock heading = new() { Text = title, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };
			section.Children.Add(heading);
			foreach (string paragraph in paragraphs)
			{
				section.Children.Add(new TextBlock { Text = paragraph, TextWrapping = TextWrapping.Wrap });
			}

			sections.Children.Add(section);
		}
	}

	#endregion
}
