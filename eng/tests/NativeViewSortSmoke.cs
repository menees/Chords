using Menees.Chords.Book.Application;
using Menees.Chords.Book.Maui;
using Menees.Chords.Db;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using static SetlistSmoke.SmokeMauiApp;
using NativeButton = Microsoft.UI.Xaml.Controls.Button;

namespace SetlistSmoke;

internal static class NativeViewSortSmoke
{
	public static async Task RunAsync(MainPage page, BookSession session, BookApplicationSession app, FileSystemBookStore store, BookLocation book)
	{
		Program.Trace("Verify local view date sorting and native dialog");
		Guid bookId = app.Database!.Id;
		string[] keys = ["Songs", "Artists", "Recent"];
		try
		{
			Call(page, "ShowManagementTab", false, false);
			Song alpha = app.Database.Songs.Single(song => song.Title == "Alpha");
			Song zulu = app.Database.Songs.Single(song => song.Title == "Zulu");
			DateTimeOffset start = new(2020, 1, 1, 0, 0, 0, TimeSpan.Zero);
			alpha.Revision.ModifiedUtc = start;
			zulu.Revision.ModifiedUtc = start.AddDays(1);
			string before = await store.ReadDatabaseJsonAsync(book);
			Task pending = (Task)Call(page, "ChangeViewSortAsync")!;
			ContentDialog dialog = await FindDialogAsync(page);
			var fields = (StackPanel)dialog.Content;
			ComboBox picker = fields.Children.OfType<ComboBox>().Single();
			string?[] options = picker.Items.OfType<ComboBoxItem>().Select(item => item.Tag as string).ToArray();
			Check(options.Contains("created") && options.Contains("modified") && options.Contains("accessed"), "Date sort fields missing");
			Check((picker.SelectedItem as ComboBoxItem)?.Tag is null, "New view sort must default to original view ordering");
			picker.SelectedItem = picker.Items.OfType<ComboBoxItem>().Single(item => item.Tag as string == "modified");
			fields.Children.OfType<Microsoft.UI.Xaml.Controls.CheckBox>().Single().IsChecked = true;
			await CaptureAsync(dialog, "view-sort-dialog.png");
			Invoke(dialog, "Apply");
			await pending;
			Check(!page.FindByName<CollectionView>("SongList").IsGrouped, "Date sort must be chronological across the Songs view");
			Check(Visible(page).SequenceEqual(new[] { zulu.Id, alpha.Id }), "Modified descending order incorrect");
			var jumps = page.FindByName<Microsoft.Maui.Controls.ScrollView>("SongJumps");
			var letters = page.FindByName<VerticalStackLayout>("JumpLetters").Children.OfType<Microsoft.Maui.Controls.Button>().Where(button => button.IsVisible);
			Check(!jumps.IsVisible && !letters.Any(), "Chronological view displayed title jumps");
			session.SaveViewSort("Songs", new("tempo", false));
			Call(page, "ApplyFilter", "");
			Check(!jumps.IsVisible && !letters.Any(), "Numeric sort displayed title jumps");
			session.SaveViewSort("Songs", new("title", true));
			Call(page, "ApplyFilter", "");
			Check(jumps.IsVisible && letters.Select(button => button.Text).SequenceEqual(new[] { "A", "Z" }),
				"Flat title sort lost title jumps");
			session.SaveViewSort("Songs", new("modified", true));
			Call(page, "ApplyFilter", "");
			Check(session.GetViewSort("Artists") is null, "Songs sorting leaked to Artists");
			using (BookSession reopened = new(app, session.DeviceId))
			{
				Check(reopened.GetViewSort("Songs") == new SongViewSort("modified", true), "Local sort did not persist across sessions");
			}
			Check(await store.ReadDatabaseJsonAsync(book) == before, "Sorting modified the catalog");
			pending = (Task)Call(page, "ChangeViewSortAsync")!;
			dialog = await FindDialogAsync(page);
			fields = (StackPanel)dialog.Content;
			picker = fields.Children.OfType<ComboBox>().Single();
			Check((picker.SelectedItem as ComboBoxItem)?.Tag as string == "modified", "Dialog lost saved field");
			picker.SelectedItem = picker.Items.OfType<ComboBoxItem>().Single(item => item.Tag as string == "created");
			Invoke(dialog, "Cancel");
			await pending;
			Check(session.GetViewSort("Songs") == new SongViewSort("modified", true), "Cancel changed sorting");
			Check(Visible(page).SequenceEqual(new[] { zulu.Id, alpha.Id }), "Cancel changed song order");

			page.FindByName<SearchBar>("SongSearch").Text = "Zulu";
			Check(Visible(page).SequenceEqual(new[] { zulu.Id }), "Sorting lost search filtering");
			page.FindByName<SearchBar>("SongSearch").Text = "(title:Alpha OR title:Zulu) AND NOT title:Alpha";
			Check(Visible(page).SequenceEqual(new[] { zulu.Id }), "The live browser did not apply the Boolean filter");
			page.FindByName<SearchBar>("SongSearch").Text = "(title:Alpha OR";
			Check(Visible(page).SequenceEqual(new[] { zulu.Id }) && page.FindByName<Label>("Status").Text.Contains("parentheses"),
				"The live browser did not retain results and show feedback for an incomplete query");
			page.FindByName<SearchBar>("SongSearch").Text = "";
			Call(page, "ShowManagementTab", false, false);
			Check(Visible(page).SequenceEqual(new[] { zulu.Id, alpha.Id }), "Sort lost on view return");

			session.RecordSongAccess(zulu.Id);
			session.RecordSongAccess(alpha.Id);
			session.SaveViewSort("Songs", new("accessed", true));
			Call(page, "ApplyFilter", "");
			Check(Visible(page).SequenceEqual(new[] { alpha.Id, zulu.Id }), "Device access dates not applied");
			session.FlushRecentHistory();
			using (BookSession reopened = new(app, session.DeviceId))
			{
				Check(reopened.SortSongs(reopened.SearchSongs("", false), "accessed", true).Select(song => song.Id)
					.SequenceEqual(new[] { alpha.Id, zulu.Id }), "Device access dates did not persist");
			}
			Check(await store.ReadDatabaseJsonAsync(book) == before, "Access history rewrote the catalog");
			pending = (Task)Call(page, "ChangeViewSortAsync")!;
			dialog = await FindDialogAsync(page);
			fields = (StackPanel)dialog.Content;
			picker = fields.Children.OfType<ComboBox>().Single();
			picker.SelectedItem = picker.Items.OfType<ComboBoxItem>().Single(item => item.Tag is null);
			Invoke(dialog, "Apply");
			await pending;
			Check(session.GetViewSort("Songs") is null && page.FindByName<CollectionView>("SongList").IsGrouped, "Default did not restore A-Z view");
			await CaptureAsync(page, "view-sort-default.png");

			await VerifySearchHelpAsync(page);

			Guid tabId = await session.SaveCustomTabAsync(new(null, "Saved test view", "title:Zulu OR title:Alpha", "artist", "title", true));
			try
			{
				session.SaveViewSort(tabId.ToString("D"), new("title", false));
				Call(page, "RefreshCustomTabs", tabId);
				Check(page.FindByName<CollectionView>("SongList").IsGrouped && Visible(page).SequenceEqual(new[] { zulu.Id, alpha.Id }),
					"Saved tab did not use the grouping and order from Edit Tab");
				Check(string.IsNullOrEmpty(page.FindByName<SearchBar>("SongSearch").Text),
					"Saved tab replaced the live filter with its Boolean query");
			}
			finally
			{
				Call(page, "ShowManagementTab", false, false);
				await app.DeleteCustomTabAsync(tabId, session.DeviceId);
				Call(page, "RefreshCustomTabs", (object?)null);
				Preferences.Default.Remove("ChordBook.ViewSort." + bookId.ToString("D") + "." + tabId.ToString("D"));
			}
		}
		finally
		{
			session.FlushRecentHistory();
			foreach (string key in keys) Preferences.Default.Remove("ChordBook.ViewSort." + bookId.ToString("D") + "." + key);
			Preferences.Default.Remove("ChordBook.RecentSongs." + bookId.ToString("D"));
			Preferences.Default.Remove("ChordBook.SongAccessTimes." + bookId.ToString("D"));
		}
		Program.Trace("Native view dates, per-view persistence, cancel/default, history reload and unchanged catalog passed");
	}

	internal static async Task VerifySharedFilterAsync(MainPage page, BookSession session, BookApplicationSession app, FileSystemBookStore store, BookLocation book)
	{
		Program.Trace("Verify the shared filter across Songs, Setlists, Recent, and a saved tab");
		var tabs = page.FindByName<BookTabs>("ManagementTabs");
		var songs = page.FindByName<SearchBar>("SongSearch");
		var setlists = page.FindByName<SearchBar>("SetlistSearch");
		Guid alpha = app.Database!.Songs.Single(song => song.Title == "Alpha").Id;
		Guid zulu = app.Database.Songs.Single(song => song.Title == "Zulu").Id;
		Guid tab = await session.SaveCustomTabAsync(new(null, "Alpha only", "title:Alpha", null));
		try
		{
			string before = await store.ReadDatabaseJsonAsync(book);
			songs.Text = "Zulu";
			Check(Visible(page).SequenceEqual(new[] { zulu }), "Songs did not apply its live filter");
			tabs.SelectedIndex = 1;
			Check(setlists.Text == "Zulu" && ((SetlistRow[])Field(page, "visibleSetlists")!).Length == 0,
				"Setlists did not inherit and apply the live filter");
			setlists.Text = "Practice";
			Check(((SetlistRow[])Field(page, "visibleSetlists")!).Single().Name == "Practice", "Setlists did not apply its edited filter");
			tabs.SelectedIndex = 2;
			Check(songs.Text == "Practice" && !Visible(page).Any(), "Recent did not inherit the text edited on Setlists");
			Call(page, "RefreshCustomTabs", tab);
			Check(songs.Text == "Practice" && !Visible(page).Any(), "The saved tab replaced the live filter or skipped its effect");
			songs.Text = "title:Zulu OR title:Alpha";
			Check(Visible(page).SequenceEqual(new[] { alpha }), "The live Boolean filter escaped the saved tab's filter");
			tabs.SelectedIndex = 0;
			Check(songs.Text == "title:Zulu OR title:Alpha" && Visible(page).SequenceEqual(new[] { alpha, zulu }),
				"Returning to Songs did not preserve the live filter or restore its scope");
			songs.Text = "(title:Zulu OR";
			Check(Visible(page).SequenceEqual(new[] { alpha, zulu }), "An incomplete query dropped the current view's results");
			Call(page, "RefreshCustomTabs", tab);
			Check(!Visible(page).Any() && page.FindByName<Label>("Status").Text.Contains("parentheses"),
				"The saved tab displayed another tab's results for an invalid live filter");
			songs.Text = string.Empty;
			Check(Visible(page).SequenceEqual(new[] { alpha }), "Clearing the live filter removed the saved filter");
			Check(string.IsNullOrEmpty(setlists.Text) && await store.ReadDatabaseJsonAsync(book) == before,
				"Clearing the live filter failed to propagate or changed the saved definition");
		}
		finally
		{
			tabs.SelectedIndex = 0;
			songs.Text = string.Empty;
			await app.DeleteCustomTabAsync(tab, session.DeviceId);
			Call(page, "RefreshCustomTabs", (object?)null);
		}

		Program.Trace("Shared tab filter, saved query intersection and unchanged catalog passed");
	}

	internal static async Task VerifySearchHelpAsync(Microsoft.Maui.Controls.Page page)
	{
		var searchHelp = typeof(MainPage).Assembly.GetType("Menees.Chords.Book.Maui.Platforms.Windows.WindowsSearchHelpDialog")!;
		Task pending = (Task)searchHelp.GetMethod("ShowAsync")!.Invoke(null, [page, CancellationToken.None])!;
		ContentDialog dialog = await FindDialogAsync(page);
		var help = (Microsoft.UI.Xaml.Controls.ScrollViewer)dialog.Content;
		var sections = (StackPanel)help.Content;
		var link = sections.Children.OfType<HyperlinkButton>().Single();
		Check(dialog.Title as string == "Search Help" && sections.Children.Count == 7
			&& link.NavigateUri.Host == "lucene.apache.org", "Search Help did not show topic sections and the Lucene link");
		ScrollBar? scrollbar = null;
		await WaitAsync(() =>
		{
			scrollbar = Descendants(help).OfType<ScrollBar>().FirstOrDefault(bar => bar.Orientation == Orientation.Vertical);
			return help.ScrollableHeight > 0 && scrollbar is { ActualWidth: > 0 };
		});
		double contentRight = sections.TransformToVisual(help).TransformPoint(new(sections.ActualWidth, 0)).X;
		double scrollbarLeft = scrollbar!.TransformToVisual(help).TransformPoint(new(0, 0)).X;
		double gutter = scrollbarLeft - contentRight;
		Check(gutter >= 8, $"Search Help leaves only {gutter:F1} DIP before the scrollbar track");
		await CaptureAsync(dialog, "search-help-dialog.png");

		help.ChangeView(null, help.ScrollableHeight, null, disableAnimation: true);
		await WaitAsync(() => help.VerticalOffset >= help.ScrollableHeight - 1);
		double linkBottom = link.TransformToVisual(help).TransformPoint(new(0, link.ActualHeight)).Y;
		Check(linkBottom <= help.ViewportHeight + 1, "The Lucene guide link is not visible at the bottom of Search Help");
		await CaptureAsync(dialog, "search-help-dialog-bottom.png");
		Invoke(dialog, "Close");
		await pending;
		Program.Trace($"Search Help reserved {gutter:F1} DIP before the scrollbar track and scrolled to the guide link");
	}

	private static IEnumerable<Guid> Visible(MainPage page) => ((IReadOnlyList<SongRow>)Field(page, "visibleSongs")!).Select(song => song.Id);
	private static async Task<ContentDialog> FindDialogAsync(Microsoft.Maui.Controls.Page page)
	{
		var root = (FrameworkElement)page.Handler!.PlatformView!;
		ContentDialog? dialog = null;
		await WaitAsync(() =>
		{
			dialog = VisualTreeHelper.GetOpenPopupsForXamlRoot(root.XamlRoot).SelectMany(p => Descendants(p.Child)).OfType<ContentDialog>().SingleOrDefault();
			return dialog is { ActualWidth: > 0 };
		});
		return dialog!;
	}
	private static void Invoke(ContentDialog dialog, string caption)
	{
		NativeButton button = Descendants(dialog).OfType<NativeButton>().Single(button => Equals(button.Content, caption));
		((IInvokeProvider)new ButtonAutomationPeer(button).GetPattern(PatternInterface.Invoke)).Invoke();
	}
}
