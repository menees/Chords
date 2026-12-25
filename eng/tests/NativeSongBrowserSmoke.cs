using System.Collections.Specialized;
using System.Reflection;
using System.Runtime.InteropServices.WindowsRuntime;
using Menees.Chords.Book.Application;
using Menees.Chords.Book.Maui;
using Menees.Chords.Book.Maui.Platforms.Windows;
using Menees.Chords.Db;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static SetlistSmoke.SmokeMauiApp;
using MauiCollection = Microsoft.Maui.Controls.CollectionView;
using MauiGrid = Microsoft.Maui.Controls.Grid;
using MauiWebView = Microsoft.Maui.Controls.WebView;
using NativeMenuFlyout = Microsoft.UI.Xaml.Controls.MenuFlyout;
using NativeMenuItem = Microsoft.UI.Xaml.Controls.MenuFlyoutItem;
using NativeWebView = Microsoft.UI.Xaml.Controls.WebView2;

namespace SetlistSmoke;

internal static class NativeSongBrowserSmoke
{
	private const string ChartUrl = "https://example.invalid/song-reference";

	internal static async Task RunAsync(Microsoft.Maui.Controls.Window window)
	{
		Program.Trace("Verify browser viewport across source edits and performance Back");
		string[] preferenceKeys = ["ChordBook.CurrentBookPath", "ChordBook.RecentBooks"];
		string?[] preferences = [.. preferenceKeys.Select(key => Preferences.Default.Get<string?>(key, null))];
		Guid device = Guid.NewGuid();
		using FileSystemBookStore store = new(Path.Combine(AppContext.BaseDirectory, "BrowserBooks"));
		BookLocation book = await store.CreateBookAsync("Browser viewport", device);
		BookApplicationSession application = new();
		await application.ActivateAsync(store, book);
		Guid maybe = await application.CreateSongAsync("Maybe", ["Synthetic Artist"], ["Acoustic"],
			$"{{key: F#m}}\n{{meta: bpm 64}}\n{{capo: 2}}\n[F#m]Maybe original\n{ChartUrl}", device);
		Guid valley = await application.CreateSongAsync("Valley Of Worship", ["Synthetic Artist"], ["Christian"],
			"{key: A}\n[A]Original fixture", device);
		string before = await store.ReadDatabaseJsonAsync(book);
		ChordDatabase database = DatabaseJson.Deserialize(before);
		for (int index = 0; index < 720; index++)
		{
			char initial = index == 26 ? '1' : (char)('A' + (index % 26));
			string title = $"{initial} Scroll fixture {index:D4}";
			if (index == 719) title += " With a much longer title in an off-screen group";
			database.Songs.Add(new()
			{
				Id = Guid.CreateVersion7(), Title = title,
				Artists = [index == 25 ? "Zulu Artist" : "Synthetic Artist"], Revision = RevisionStamp.Initial(device),
			});
			if (index == 0)
			{
				database.Songs[^1].MetadataOverrides["tempo"] = ["108"];
				database.Songs[^1].MetadataOverrides["capo"] = ["12"];
			}
		}
		await store.CommitMetadataAsync(book, before, DatabaseJson.Serialize(database));
		using BookSession session = new(application, device);
		using SilentMetronome metronome = new();
		try
		{
			await session.OpenAsync(store.GetDirectory(book));
			Guid groupedTab = await session.SaveCustomTabAsync(new(null, "Christian", "tag:Christian OR title:\"Scroll fixture\"", "title"));
			var clipboard = new TestClipboard();
			MainPage page = new(session, new NoPicker(), metronome, clipboard);
			NavigationPage.SetHasNavigationBar(page, false);
			NavigationPage navigation = new(page);
			NativeKeyboardSmoke.Attach(navigation);
			window.Page = navigation;
			window.Width = 1100;
			window.Height = 800;
			await WaitAsync(() => page.FindByName<Microsoft.Maui.Controls.Label>("Status").Text.StartsWith("Ready."));
			await WaitAsync(() => page.FindByName<MauiWebView>("SongViewer").Handler?.PlatformView is NativeWebView { CoreWebView2: not null });
			Check(!page.FindByName<MauiGrid>("PerformanceSurface").IsVisible, "Browser warm-up displayed a chart");
			Program.Trace("WebView2 initialized while the song list was still visible");
			Call(page, "RefreshCustomTabs", groupedTab);
			await VerifyFirstEditAsync(page, session, valley);
			page.FindByName<BookTabs>("ManagementTabs").SelectedIndex = 0;
			await VerifyColumnsAsync(page);
			await VerifyJumpsAsync(page, session, maybe);
			Guid christian = await session.SaveCustomTabAsync(new(null, "Flat Christian", "tag:Acoustic OR title:\"Scroll fixture\"", null));
			foreach ((bool grouped, Guid? tab) in new (bool, Guid?)[] { (true, null), (false, null), (false, christian) })
			{
				if (tab is Guid id) Call(page, "RefreshCustomTabs", id);
				else session.SaveViewSort("Songs", grouped ? new() : new("title", true));
				Call(page, "ApplyFilter", string.Empty);
				if (tab is null) await VerifySelectionAsync(page, session);
				MauiCollection list = page.FindByName<MauiCollection>("SongList");
				Check(list.IsGrouped == grouped, "Scroll fixture did not switch grouping");
				SongRow row = Rows(page).Single(song => song.Id == maybe);
				SongGroup? group = ((IReadOnlyList<SongGroup>)Field(page, "songGroups")!).SingleOrDefault(item => item.Contains(row));
				list.ScrollTo(row, group, ScrollToPosition.Center, animate: false);
				await WaitAsync(() => Scroll(list).VerticalOffset > 1000);
				await Task.Delay(150);
				var anchor = VisibleAnchor(list);
				if (anchor.Y >= -2)
				{
					ScrollViewer scroll = Scroll(list);
					scroll.ChangeView(null, scroll.VerticalOffset + anchor.Y + 5, null, disableAnimation: true);
					await WaitAsync(() => VisibleAnchor(list).Y < -2);
					anchor = VisibleAnchor(list);
				}

				await OpenAsync(page, list, row);
				Check(page.FindByName<HorizontalStackLayout>("QuickDisplayControls").IsVisible, "Text chart lost its display controls");
				if (grouped)
				{
					await VerifyPerformanceToolbarAsync(window, page);
					await VerifyCopyTitleAndArtistAsync(page, clipboard, "Maybe Synthetic Artist");
					await VerifyExternalChartLinkAsync(page);
					await VerifyPerformanceMetronomeAsync(page, metronome);
				}
				await VerifyWebViewBackAsync(page);
				await ReturnedAsync(page, list, anchor);
				await OpenAsync(page, list, row);
				string updated = tab.HasValue ? "[A]Maybe edited on Christian tab" :
					grouped ? "[G]Maybe edited in grouped view" : "[D]Maybe edited in flat view";
				await SaveSourceAsync(page, session, maybe, updated);
				Call(page, "TryNavigateBack");
				await ReturnedAsync(page, list, anchor);
				Check(page.FindByName<Microsoft.Maui.Controls.SearchBar>("SongSearch").Text is null or "", "Save changed the search");
				Check(list.IsGrouped == grouped, "Save changed view sorting/grouping");
				await CaptureAsync(page, tab.HasValue ? "browser-return-christian.png" :
					grouped ? "browser-return-grouped.png" : "browser-return-flat.png");
				string view = tab.HasValue ? "Christian saved tab" : grouped ? "Grouped" : "Flat";
				Program.Trace($"{view} browser return after source Save: {anchor.Y:F1} -> {AnchorY(list, anchor.Id):F1} (visible row Y)");
				row = Rows(page).Single(song => song.Id == maybe);
				await OpenAsync(page, list, row);
				Call(page, "TryNavigateBack");
				page.FindByName<Microsoft.Maui.Controls.SearchBar>("SongSearch").Text = "Scroll fixture";
				await WaitAsync(() => Rows(page).Count == 720 && Scroll(list).VerticalOffset < 1);
				await Task.Delay(100);
				Check(Scroll(list).VerticalOffset < 1, "An old restoration overrode a newer search");
				page.FindByName<Microsoft.Maui.Controls.SearchBar>("SongSearch").Text = string.Empty;
			}
			await VerifyRecentPromotionAsync(page, session, maybe);
			await VerifySheetViewingAsync(page, session, maybe);
			string pdfPath = Path.Combine(AppContext.BaseDirectory, "PDF Back fixture.pdf");
			await File.WriteAllBytesAsync(pdfPath, SyntheticPdf.Create(2));
			await session.ImportAsync([pdfPath]);
			Call(page, "RefreshCatalogAfterEdit", "Synthetic PDF imported", true);
			var pdf = Rows(page).Single(song => song.Title == "PDF Back fixture");
			await OpenAsync(page, page.FindByName<MauiCollection>("SongList"), pdf);
			var browser = (Microsoft.UI.Xaml.Controls.WebView2)page.FindByName<Microsoft.Maui.Controls.WebView>("SongViewer").Handler!.PlatformView!;
			await VerifyCopyTitleAndArtistAsync(page, clipboard, "PDF Back fixture");
			var display = page.FindByName<HorizontalStackLayout>("QuickDisplayControls");
			Check(!display.IsVisible && ((FrameworkElement)display.Handler!.PlatformView!).Visibility == Microsoft.UI.Xaml.Visibility.Collapsed,
				"PDF display controls remain visible or occupy toolbar space");
			await browser.CoreWebView2.ExecuteScriptAsync("window.pdfToolbarResized=false;window.addEventListener('menees-chords-layout',()=>{window.pdfToolbarResized=true},{once:true})");
			window.Width = 900;
			await WaitForScriptAsync(browser, "window.pdfToolbarResized === true", "true");
			var previousButton = page.FindByName<FluentIconButton>("PreviousSongButton");
			var lockButton = page.FindByName<FluentIconButton>("PerformanceLockButton");
			Check(Math.Abs(previousButton.Y - lockButton.Y) < 1, "PDF-only controls made the toolbar wrap at 900 DIP");
			await CaptureAsync(page, "pdf-toolbar-no-text-controls.png");
			using (FileStream capture = File.Create(Path.Combine(AppContext.BaseDirectory, "pdf-toolbar-landscape.png")))
				await browser.CoreWebView2.CapturePreviewAsync(Microsoft.Web.WebView2.Core.CoreWebView2CapturePreviewImageFormat.Png, capture.AsRandomAccessStream());
			await browser.CoreWebView2.ExecuteScriptAsync("document.querySelector('#viewport').dispatchEvent(new KeyboardEvent('keydown',{key:'PageDown',bubbles:true,cancelable:true}))");
			await WaitForScriptAsync(browser, "document.querySelector('#page').value === '2'", "true");
			await browser.CoreWebView2.ExecuteScriptAsync("document.querySelector('#viewport').dispatchEvent(new KeyboardEvent('keydown',{key:'PageUp',bubbles:true,cancelable:true}))");
			await WaitForScriptAsync(browser, "document.querySelector('#page').value === '1'", "true");
			await VerifyWebViewBackAsync(page);
			window.Width = 1100;
			await OpenAsync(page, page.FindByName<MauiCollection>("SongList"), Rows(page).Single(song => song.Id == maybe));
			Check(display.IsVisible, "Returning to a text chart did not restore its display controls");
			await VerifyWebViewBackAsync(page);
			Program.Trace("PDF-only toolbar, resize, Page Up/Down, WebView Back and restored text controls passed");
			await VerifyRestoreAsync(page, session, application, store, book);
			session.FlushRecentHistory();
		}
		finally
		{
			session.FlushRecentHistory();
			foreach (string prefix in new[] { "ChordBook.RecentSongs.", "ChordBook.SongAccessTimes.", "ChordBook.ViewSort." })
				Preferences.Default.Remove(prefix + database.Id.ToString("D") + (prefix.EndsWith("ViewSort.") ? ".Songs" : string.Empty));
			for (int index = 0; index < preferenceKeys.Length; index++)
			{
				if (preferences[index] is string value) Preferences.Default.Set(preferenceKeys[index], value);
				else Preferences.Default.Remove(preferenceKeys[index]);
			}
		}
		Program.Trace("Browser viewport, real source Save/return, grouped/flat and stale-search cancellation passed");
	}

	private static async Task VerifyRecentPromotionAsync(MainPage page, BookSession session, Guid songId)
	{
		foreach (Guid id in Rows(page).Where(song => song.Id != songId).Take(35).Select(song => song.Id))
		{
			session.RecordSongAccess(id);
		}

		var tabs = page.FindByName<BookTabs>("ManagementTabs");
		tabs.SelectedIndex = 2;
		var list = page.FindByName<MauiCollection>("SongList");
		SongRow target = Rows(page).Single(song => song.Id == songId);
		var group = ((IReadOnlyList<SongGroup>)Field(page, "songGroups")!).Single();
		list.ScrollTo(target, group, ScrollToPosition.Center, animate: false);
		await WaitAsync(() => Scroll(list).VerticalOffset > 200);
		await OpenAsync(page, list, target);
		await WaitAsync(() => session.SearchRecentSongs(null, false)[0].Id == songId);
		Call(page, "TryNavigateBack");
		await WaitAsync(() => Rows(page)[0].Id == songId && Scroll(list).VerticalOffset < 1
			&& NativeRows(list).Any(row => row.Id == songId && row.Y >= 0 && row.Y < Scroll(list).ViewportHeight));
		Check(Rows(page).Count(song => song.Id == songId) == 1, "Opening from Recent duplicated the song.");
		await CaptureAsync(page, "browser-recent-promoted.png");
		tabs.SelectedIndex = 0;
		Program.Trace("A song opened from the bottom of Recent was visible at the top after Back");
	}

	private static async Task VerifySheetViewingAsync(MainPage page, BookSession session, Guid songId)
	{
		string text = Path.Combine(AppContext.BaseDirectory, "Maybe Guitar Shapes.cho");
		string pdf = Path.Combine(AppContext.BaseDirectory, "Maybe Scan.pdf");
		await File.WriteAllTextAsync(text, "{key: B}\r\n{capo: 4}\r\n[G]Guitar shapes");
		await File.WriteAllBytesAsync(pdf, SyntheticPdf.Create(2));
		var review = await session.ReviewImportAsync([text, pdf]);
		using (review)
		{
			await session.ApplyImportAsync(review, review.Items.Select(item => new BookImportDecision(item.Id, BookImportAction.ImportNewSong)).ToArray());
		}
		Guid original = session.GetSongFiles(songId).Single().Id;
		Guid shapes = session.Database!.SongFiles.Single(file => file.RelativePath.StartsWith("Maybe Guitar Shapes ", StringComparison.Ordinal)).Id;
		Guid scan = session.Database.SongFiles.Single(file => file.MediaKind == MediaKind.Pdf).Id;
		foreach (Guid id in new[] { shapes, scan })
		{
			Guid owner = session.Database.SongFiles.Single(file => file.Id == id).SongId;
			await session.DuplicateSongFileAsync(owner, id);
			if (id == scan) await session.DuplicateSongFileAsync(owner, id);
		}

		Call(page, "RefreshCatalogAfterEdit", "Arrangements and archived versions imported", true);
		string catalogPath = Path.Combine(session.DirectoryPath!, "database.json");
		string before = await File.ReadAllTextAsync(catalogPath);
		var list = page.FindByName<MauiCollection>("SongList");
		await OpenAsync(page, list, Rows(page).Single(song => song.Id == songId));
		Check(page.FindByName<FluentIconSplitButton>("PerformanceSheetButton") is null, "The old sheet switcher remains.");
		Check(((DocumentPositionKey?)Field(page, "currentPositionKey"))?.FileId == original, "Opened the wrong chart.");
		var single = await OpenSheetMenuAsync(page, "Manage Sheet");
		Check(!single.FindByName<FluentIconButton>("preview").IsVisible && !single.FindByName<FluentIconButton>("compare").IsVisible
			&& !single.FindByName<FluentIconButton>("restore").IsVisible && !single.FindByName<FluentIconButton>("delete").IsVisible,
			"A single active sheet offered an unavailable action");
		ClickBack(single);
		await WaitAsync(() => !(bool)Field(page, "bookMutationInProgress")!);
		Call(page, "TryNavigateBack");
		foreach (Guid id in new[] { shapes, scan })
		{
			Guid owner = session.Database.SongFiles.Single(file => file.Id == id).SongId;
			await OpenAsync(page, list, Rows(page).Single(song => song.Id == owner));
			Check(((DocumentPositionKey?)Field(page, "currentPositionKey"))?.FileId == id, "Opened the wrong arrangement.");
			var sheets = await OpenSheetMenuAsync(page, "Manage Sheets");
			var sheetList = sheets.FindByName<MauiCollection>("files");
			var preview = sheets.FindByName<FluentIconButton>("preview");
			var compare = sheets.FindByName<FluentIconButton>("compare");
			var restore = sheets.FindByName<FluentIconButton>("restore");
			var delete = sheets.FindByName<FluentIconButton>("delete");
			var toolbar = sheets.FindByName<FlexLayout>("actions").Children;
			Check(preview.IsVisible && !preview.IsEnabled && preview.Icon == "ReadingList"
				&& toolbar.IndexOf(preview) + 1 == toolbar.IndexOf(restore),
				"Preview must be visible before Restore and disabled until selected.");
			Check(compare.IsVisible == (id == shapes) && !restore.IsVisible && !delete.IsVisible,
				"Only a two-sheet pair can be compared without a selection");
			sheetList.SelectedItem = sheetList.ItemsSource.Cast<SongFileRow>().Single(row => row.Id == id);
			Check(compare.IsVisible && compare.IsEnabled && !restore.IsVisible && !delete.IsVisible,
				"The active sheet offered Restore or Delete, or omitted Compare");
			sheetList.SelectedItem = sheetList.ItemsSource.Cast<SongFileRow>().First(row => row.IsUserArchived);
			Check(preview.IsEnabled && compare.IsVisible && delete.IsVisible && delete.IsEnabled && !restore.IsVisible,
				"An archived alternate should offer Preview, Compare and Delete while the active chart remains");
			if (id == shapes) await CaptureAsync(sheets, "sheet-preview-action.png");
			((IButtonController)preview).SendClicked();
			await WaitAsync(() => page.Navigation.NavigationStack.LastOrDefault() is ContentPage { Title: "Preview Sheet", Handler: not null });
			var previewPage = (ContentPage)page.Navigation.NavigationStack.Last();
			var web = ((MauiGrid)previewPage.Content).Children.OfType<MauiWebView>().Single();
			await WaitAsync(() => web.Handler?.PlatformView is NativeWebView);
			var browser = (NativeWebView)web.Handler!.PlatformView!;
			await WaitAsync(() => browser.CoreWebView2 is not null);
			await WaitForScriptAsync(browser, id == shapes ? "document.body.textContent.includes('Guitar shapes')"
				: "document.querySelector('#count')?.textContent.includes('2')", "true");
			var status = ((MauiGrid)previewPage.Content).Children.OfType<Microsoft.Maui.Controls.Label>().Single();
			await WaitAsync(() => !status.IsVisible);
			using (FileStream capture = File.Create(Path.Combine(AppContext.BaseDirectory, id == shapes ? "sheet-preview-text.png" : "sheet-preview-pdf.png")))
				await browser.CoreWebView2.CapturePreviewAsync(Microsoft.Web.WebView2.Core.CoreWebView2CapturePreviewImageFormat.Png, capture.AsRandomAccessStream());
			ClickBack(previewPage);
			await WaitAsync(() => page.Navigation.NavigationStack.LastOrDefault() == sheets);
			Check(((SongFileRow)sheetList.SelectedItem).IsUserArchived, "Preview changed the management selection.");
			ClickBack(sheets);
			await WaitAsync(() => !(bool)Field(page, "bookMutationInProgress")!);
			Call(page, "TryNavigateBack");
		}
		Check(await File.ReadAllTextAsync(catalogPath) == before, "Viewing separate arrangements changed the catalog.");
		Program.Trace("Single and multiple sheet menus, native tooltips, archived text and PDF previews, and unchanged catalog passed");
	}

	private static async Task VerifyRestoreAsync(
		MainPage page, BookSession session, BookApplicationSession application, FileSystemBookStore store, BookLocation book)
	{
		Guid archived = await session.CreateSongAsync("Archived fixture", [], [], "Restored fixture");
		await session.SetSongFileArchivedAsync(archived, session.GetSongFiles(archived).Single().Id, true);
		Guid recovered = await session.CreateSongAsync("Recovery fixture", [], [], "Restored fixture");
		Guid fileId = session.GetSongFiles(recovered).Single().Id;
		await session.RenameSongFileAsync(recovered, fileId, "Recovered Recovery fixture");
		string before = await store.ReadDatabaseJsonAsync(book);
		ChordDatabase database = DatabaseJson.Deserialize(before);
		SongFile file = database.SongFiles.Single(item => item.Id == fileId);
		file.IsArchived = true;
		file.RecoveryVersion = new() { OriginalConflictingFileId = fileId, WinningFileId = fileId, RecoveredFromSyncUtc = DateTimeOffset.UtcNow };
		await store.CommitMetadataAsync(book, before, DatabaseJson.Serialize(database));
		await application.ReloadAsync();
		Call(page, "RefreshCatalogAfterEdit", "Restore fixtures added", true);
		await VerifyRestoredChartAsync(page, session, archived);
		await VerifyRestoredChartAsync(page, session, recovered);
		Program.Trace("Archived-only and recovery-only songs restored their charts without a comparison");
	}

	private static async Task VerifyRestoredChartAsync(MainPage page, BookSession session, Guid id)
	{
		await OpenAsync(page, page.FindByName<MauiCollection>("SongList"), Rows(page).Single(song => song.Id == id));
		var browser = (NativeWebView)page.FindByName<MauiWebView>("SongViewer").Handler!.PlatformView!;
		await WaitForScriptAsync(browser, "document.body.textContent.includes('This song has no active file.')", "true");
		var sheets = await OpenSheetMenuAsync(page, "Manage Sheet");
		var restore = sheets.FindByName<FluentIconButton>("restore");
		var delete = sheets.FindByName<FluentIconButton>("delete");
		Check(!restore.IsVisible && !delete.IsVisible, "Restore or Delete appeared without a selection");
		var list = sheets.FindByName<MauiCollection>("files");
		list.SelectedItem = list.ItemsSource.Cast<SongFileRow>().Single();
		Check(restore.IsVisible && restore.IsEnabled && restore.Description == "Restore" && delete.IsVisible
			&& !sheets.FindByName<FluentIconButton>("compare").IsVisible, "The only sheet could not be restored");
		((IButtonController)restore).SendClicked();
		await WaitAsync(() => !restore.IsVisible && !delete.IsVisible && session.GetSongFiles(id).Single().IsDefault);
		ClickBack(sheets);
		await WaitAsync(() => !(bool)Field(page, "bookMutationInProgress")! && (bool)Field(page, "viewerReady")!);
		await WaitForScriptAsync(browser, "document.body.textContent.includes('Restored fixture')", "true");
		Call(page, "TryNavigateBack");
		Check(!session.GetSongFiles(id).Single().DisplayName.StartsWith("Recovered ", StringComparison.Ordinal),
			"Restore left the recovery filename prefix");
	}

	private static async Task<SongFilesPage> OpenSheetMenuAsync(MainPage page, string title)
	{
		var button = page.FindByName<FluentIconSplitButton>("PerformanceSongButton");
		var native = (SplitButton)button.Handler!.PlatformView!;
		var items = ((NativeMenuFlyout)native.Flyout).Items.Cast<NativeMenuItem>().ToArray();
		Check(items.Select(item => item.Text).SequenceEqual(new[] { "Performance Settings", "Display Settings", title })
			&& items.All(item => ToolTipService.GetToolTip(item) is null), "Wrong song menu or redundant tooltips");
		button.MenuItems.Single(action => action.Text == title).Invoke();
		await WaitAsync(() => page.Navigation.NavigationStack.LastOrDefault() is SongFilesPage { Handler: not null });
		var sheets = (SongFilesPage)page.Navigation.NavigationStack.Last();
		Check(sheets.Title == title && sheets.FindByName<Microsoft.Maui.Controls.Label>("heading").Text.EndsWith(" — " + title, StringComparison.Ordinal),
			"Sheet page title did not match the menu");
		return sheets;
	}

	private static void ClickBack(ContentPage page)
	{
		var header = ((MauiGrid)page.Content).Children.OfType<ScreenHeader>().Single();
		((IButtonController)header.Children.OfType<FluentIconButton>().Single(button => button.Description == "Back")).SendClicked();
	}

	internal static async Task VerifyColdViewerAsync(Microsoft.Maui.Controls.Window window)
	{
		MauiWebView web = new();
		window.Page = new ContentPage { Content = web };
		await WaitAsync(() => web.Handler?.PlatformView is NativeWebView { IsLoaded: true });
		var browser = (NativeWebView)web.Handler!.PlatformView!;
		Check(browser.CoreWebView2 is null, "The cold-chart regression needs a fresh WebView2 control");

		using WindowsDocumentViewer viewer = new(web);
		Task first = viewer.LoadAsync(new("<html><head></head><body>Superseded</body></html>"), 1, startAtEnd: false);
		Check(!first.IsCompleted, "The first chart load returned before WebView2 initialization");
		viewer.Clear();
		Task second = viewer.LoadAsync(new("<html><head></head><body>Current chart</body></html>"), 3, startAtEnd: false);
		await Task.WhenAll(first, second).WaitAsync(TimeSpan.FromSeconds(30));
		await WaitForScriptAsync(browser, "document.body?.textContent === 'Current chart'", "true");
		Check(web.Source is null, "Chart navigation went through MAUI's separate async HTML loader");

		viewer.Clear();
		await WaitForScriptAsync(browser, "location.href === 'about:blank'", "true");
		Program.Trace("Cold WebView2 chart load waited for initialization, skipped superseded navigation, and cleared on Back");
	}

	private static async Task VerifyCopyTitleAndArtistAsync(MainPage page, IClipboard clipboard, string expected)
	{
		var header = page.FindByName<ScreenHeader>("PerformanceHeader");
		var copy = page.FindByName<FluentIconButton>("CopyTitleAndArtistButton");
		Check(header.Actions[0] == copy && copy.Icon == "Copy" && copy.Description == "Copy Title and Artist"
			&& copy.IsVisible && copy.IsEnabled, "Copy Title and Artist was not the first action after Back");
		((IButtonController)copy).SendClicked();
		Check(await clipboard.GetTextAsync() == expected, "Copy Title and Artist did not copy the current song's search text");
		Program.Trace("Copy Title and Artist copied " + expected);
	}

	private sealed class TestClipboard : IClipboard
	{
		private string? text;

		public event EventHandler<EventArgs>? ClipboardContentChanged;

		public bool HasText => !string.IsNullOrEmpty(this.text);

		public Task<string?> GetTextAsync() => Task.FromResult(this.text);

		public Task SetTextAsync(string? text)
		{
			this.text = text;
			this.ClipboardContentChanged?.Invoke(this, EventArgs.Empty);
			return Task.CompletedTask;
		}
	}

	private static async Task VerifyPerformanceToolbarAsync(Microsoft.Maui.Controls.Window window, MainPage page)
	{
		var notation = page.FindByName<Picker>("QuickNotation");
		var transpose = page.FindByName<TransposePicker>("QuickTranspose");
		var position = page.FindByName<Label>("PerformancePosition");
		var native = (Microsoft.UI.Xaml.Controls.ContentControl)transpose.Handler!.PlatformView!;
		var steps = ((StackPanel)native.Content).Children.OfType<Microsoft.UI.Xaml.Controls.Button>()
			.Where(button => button.Content is "+" or "−").ToArray();
		Check(steps.Length == 2, "The transpose selector did not have two native step buttons");
		Check(notation.IsVisible && transpose.ShowStepButtons, "The wide song toolbar omitted display controls");

		string original = position.Text;
		position.Text = "9 / 70";
		try
		{
			window.Width = 900;
			await WaitAsync(() => !notation.IsVisible && transpose.ShowStepButtons);
			await CaptureAsync(page, "performance-toolbar-no-notation.png");
			CheckPositionFits();

			window.Width = 650;
			await WaitAsync(() => !notation.IsVisible && !transpose.ShowStepButtons
				&& steps.All(button => button.Visibility == Microsoft.UI.Xaml.Visibility.Collapsed));
			Check(Descendants(native).OfType<DropDownButton>().Single().Visibility == Microsoft.UI.Xaml.Visibility.Visible,
				"The compact toolbar hid the transpose selector");
			await CaptureAsync(page, "performance-toolbar-compact.png");
			CheckPositionFits();
		}
		finally
		{
			position.Text = original;
			window.Width = 1100;
		}

		await WaitAsync(() => notation.IsVisible && transpose.ShowStepButtons
			&& steps.All(button => button.Visibility == Microsoft.UI.Xaml.Visibility.Visible));
		CheckPositionFits();
		Check(!page.FindByName<Label>("ViewerLoading").IsVisible, "The opening message covered the rendered chart");
		Program.Trace("Performance toolbar hid notation first, then the step buttons, and restored both on widening");

		void CheckPositionFits()
		{
			var label = (FrameworkElement)position.Handler!.PlatformView!;
			label.Measure(new(double.PositiveInfinity, double.PositiveInfinity));
			Check(label.ActualWidth >= label.DesiredSize.Width - 1, "The performance position text clipped");
		}
	}

	internal static async Task WaitForScriptAsync(Microsoft.UI.Xaml.Controls.WebView2 browser, string script, string expected)
	{
		for (int attempt = 0; attempt < 300; attempt++)
		{
			if (await browser.CoreWebView2.ExecuteScriptAsync(script) == expected) return;
			await Task.Delay(20);
		}
		throw new Exception("WebView did not produce " + expected + " from " + script);
	}

	private static async Task VerifyExternalChartLinkAsync(MainPage page)
	{
		var browser = (Microsoft.UI.Xaml.Controls.WebView2)page.FindByName<Microsoft.Maui.Controls.WebView>("SongViewer").Handler!.PlatformView!;
		await WaitForScriptAsync(browser, "document.querySelector('a.source-link') !== null", "true");
		string before = browser.CoreWebView2.Source;
		ILauncher original = Launcher.Default;
		FieldInfo implementation = typeof(Launcher).GetFields(BindingFlags.Static | BindingFlags.NonPublic)
			.Single(field => field.FieldType == typeof(ILauncher));
		RecordingLauncher launcher = new();
		implementation.SetValue(null, launcher);
		try
		{
			await browser.CoreWebView2.ExecuteScriptAsync("document.querySelector('a.source-link').click()");
			await WaitAsync(() => launcher.Opened?.AbsoluteUri == ChartUrl);
			Check(browser.CoreWebView2.Source == before && (bool)Field(page, "viewerReady")!, "Chart navigation left the sheet or reset its ready state");
			await WaitForScriptAsync(browser, "document.querySelector('a.source-link') !== null", "true");
			Program.Trace("Bare URL chart link went to the external launcher and left the chart ready");
		}
		finally
		{
			implementation.SetValue(null, original);
		}
	}

	private sealed class RecordingLauncher : ILauncher
	{
		public Uri? Opened { get; private set; }

		public Task<bool> CanOpenAsync(Uri uri) => Task.FromResult(true);

		public Task<bool> OpenAsync(Uri uri) => this.TryOpenAsync(uri);

		public Task<bool> OpenAsync(OpenFileRequest request) => Task.FromResult(false);

		public Task<bool> TryOpenAsync(Uri uri)
		{
			this.Opened = uri;
			return Task.FromResult(true);
		}
	}

	private static async Task VerifyWebViewBackAsync(MainPage page)
	{
		var browser = (Microsoft.UI.Xaml.Controls.WebView2)page.FindByName<Microsoft.Maui.Controls.WebView>("SongViewer").Handler!.PlatformView!;
		Check(!browser.CoreWebView2.Settings.AreBrowserAcceleratorKeysEnabled, "Sheet WebView still handles browser shortcuts");
		await WaitForScriptAsync(browser, "window.chordBookBackInstalled === true", "true");
		await browser.CoreWebView2.ExecuteScriptAsync("document.body.dispatchEvent(new KeyboardEvent('keydown',{key:'ArrowLeft',altKey:true,bubbles:true,cancelable:true}))");
		await WaitAsync(() => !page.FindByName<MauiGrid>("PerformanceSurface").IsVisible);
	}

	private static async Task VerifyJumpsAsync(MainPage page, BookSession session, Guid maybe)
	{
		var jumps = page.FindByName<Microsoft.Maui.Controls.ScrollView>("SongJumps");
		var letters = page.FindByName<VerticalStackLayout>("JumpLetters");
		var list = page.FindByName<MauiCollection>("SongList");
		var tabs = page.FindByName<BookTabs>("ManagementTabs");
		var search = page.FindByName<Microsoft.Maui.Controls.SearchBar>("SongSearch");
		Microsoft.Maui.Controls.Button[] Buttons() => letters.Children.OfType<Microsoft.Maui.Controls.Button>().Where(button => button.IsVisible).ToArray();
		void CheckLabels(params string[] expected) => Check(Buttons().Select(button => button.Text).SequenceEqual(expected),
			$"Wrong jump labels on {tabs.Titles[tabs.SelectedIndex]}.");

		CheckLabels(["#", .. Enumerable.Range('A', 26).Select(initial => ((char)initial).ToString())]);
		await VerifyJumpBoundsAsync(page, list, Buttons()[0]);
		await CaptureAsync(page, "song-jumps-wide.png");
		object groupedSource = list.ItemsSource;
		var changes = new List<NotifyCollectionChangedAction>();
		var observedGroups = (INotifyCollectionChanged)groupedSource;
		NotifyCollectionChangedEventHandler recordChange = (_, args) => changes.Add(args.Action);
		observedGroups.CollectionChanged += recordChange;
		var allButtons = Buttons().ToDictionary(button => button.Text);
		var jumpZ = Buttons()[^1];
		var target = Rows(page).First(song => song.Title.StartsWith("Z", StringComparison.Ordinal));
		var sidebar = (FrameworkElement)jumps.Handler!.PlatformView!;
		var scroll = sidebar as ScrollViewer ?? Descendants(sidebar).OfType<ScrollViewer>().First();
		scroll.ChangeView(null, scroll.ScrollableHeight, null, disableAnimation: true);
		await VerifyJumpBoundsAsync(page, list, jumpZ);
		((IButtonController)jumpZ).SendClicked();
		await WaitAsync(() => NativeRows(list).Any(row => row.Id == target.Id && row.Y + row.Height > 0 && row.Y < Scroll(list).ViewportHeight));

		search.Text = "title:Maybe";
		CheckLabels("M");
		Check(ReferenceEquals(list.ItemsSource, groupedSource), "Filtering replaced the grouped MAUI source");
		Check(ReferenceEquals(Buttons()[0], allButtons["M"]) && !allButtons["Z"].IsVisible, "Filtering rebuilt or left unused A–Z buttons visible");
		var targetM = ((SongRow Song, SongGroup Group))Buttons()[0].CommandParameter;
		Check(targetM.Song.Id == maybe && targetM.Group.Count == 1, "Reused jump points at the previous group");
		page.Window.Width = 480;
		await VerifyJumpBoundsAsync(page, list, Buttons()[0]);
		await CaptureAsync(page, "song-jumps-compact.png");
		page.Window.Width = 1100;
		changes.Clear();
		Call(page, "ApplyFilter", search.Text);
		Check(changes.Count == 0, "An identical grouped result raised a collection change");
		search.Text = "title:\"M Scroll fixture\"";
		CheckLabels("M");
		Check(changes.SequenceEqual([NotifyCollectionChangedAction.Reset])
			&& ReferenceEquals(Buttons()[0], allButtons["M"]), "Changing a group did not produce one reset with a reused jump control");
		var newTarget = ((SongRow Song, SongGroup Group))Buttons()[0].CommandParameter;
		Check(newTarget.Song.Id != maybe && newTarget.Group.Count > 1, "Replacing a group kept a stale jump target");
		changes.Clear();
		search.Text = "No matching synthetic song";
		Check(!jumps.IsVisible && Buttons().Length == 0, "An empty result displayed jumps.");
		search.Text = string.Empty;
		Check(ReferenceEquals(list.ItemsSource, groupedSource) && Buttons().All(button => ReferenceEquals(button, allButtons[button.Text])),
			"Clearing the search replaced the grouped source or did not reuse the A–Z buttons");
		Check(changes.SequenceEqual([NotifyCollectionChangedAction.Reset, NotifyCollectionChangedAction.Reset]),
			"Each grouped refresh should publish one reset");
		observedGroups.CollectionChanged -= recordChange;

		tabs.SelectedIndex = 3;
		CheckLabels("S", "Z");
		await VerifyJumpBoundsAsync(page, list, Buttons()[0]);

		session.RecordSongAccess(maybe);
		tabs.SelectedIndex = 2;
		Check(Rows(page).Any(song => song.Id == maybe), "Recent had no song to test.");
		CheckLabels();
		Check(!jumps.IsVisible, "Recent displayed jumps.");

		Guid tab = await session.SaveCustomTabAsync(new(null, "Flat fixture", "title:Maybe", null));
		Call(page, "RefreshCustomTabs", tab);
		Check(!list.IsGrouped, "Title jumps added headings to a flat saved tab.");
		CheckLabels("M");
		await VerifyJumpBoundsAsync(page, list, Buttons()[0]);
		tabs.SelectedIndex = 0;
		search.Text = string.Empty;
		Program.Trace("Song jumps stayed onscreen on Songs, Artists and a flat saved tab; Z reached its first song. Recent omitted jumps.");
	}

	internal static async Task VerifyJumpBoundsAsync(MainPage page, MauiCollection list, Microsoft.Maui.Controls.Button button)
	{
		var surface = (FrameworkElement)page.Handler!.PlatformView!;
		var catalog = (FrameworkElement)list.Handler!.PlatformView!;
		await WaitAsync(() =>
		{
			if (button.Handler?.PlatformView is not FrameworkElement native || native.ActualWidth < 30 || native.ActualHeight < 20)
				return false;
			var buttonPoint = native.TransformToVisual(surface).TransformPoint(new(0, 0));
			var catalogPoint = catalog.TransformToVisual(surface).TransformPoint(new(0, 0));
			return buttonPoint.X >= catalogPoint.X + catalog.ActualWidth - 1
				&& buttonPoint.X + native.ActualWidth <= surface.ActualWidth + 1
				&& buttonPoint.Y >= 0 && buttonPoint.Y + native.ActualHeight <= surface.ActualHeight + 1;
		});
	}

	private static async Task VerifyPerformanceMetronomeAsync(MainPage page, SilentMetronome metronome)
	{
		var settings = page.FindByName<FluentIconButton>("PerformanceMetronomeButton");
		var beatControl = page.FindByName<MauiGrid>("PerformanceBeatControl");
		var beatToggle = page.FindByName<Microsoft.Maui.Controls.Button>("PerformanceBeatToggle");
		((IButtonController)settings).SendClicked();
		var panel = (MetronomePanel)page.FindByName<ContentView>("MetronomeHost").Content!;
		var bpm = panel.FindByName<Microsoft.Maui.Controls.Entry>("bpm");
		Check(bpm.Text == "64", "Metronome panel did not inherit the chart's BPM");
		((IButtonController)panel.FindByName<FluentIconButton>("toggle")).SendClicked();
		await WaitAsync(() => metronome.IsRunning && metronome.CurrentSettings.BeatsPerMinute == 64);
		bpm.Text = "71";
		await WaitAsync(() => metronome.CurrentSettings.BeatsPerMinute == 71);
		((IButtonController)panel.FindByName<FluentIconButton>("closePanel")).SendClicked();
		await WaitAsync(() => beatControl.IsVisible && beatToggle.Width > 0 && beatControl.X >= settings.X + settings.Width);
		Check(beatToggle.Width == beatControl.Width && metronome.IsRunning, "The entire beat strip must be actionable beside the settings button");
		await CaptureAsync(page, "performance-metronome-toolbar.png");
		((IButtonController)beatToggle).SendClicked();
		await WaitAsync(() => !metronome.IsRunning && beatControl.IsVisible);
		Check(Equals(ToolTipProperties.GetText(beatToggle), "Start metronome"), "Paused beat strip lost its restart action");
		((IButtonController)beatToggle).SendClicked();
		await WaitAsync(() => metronome.IsRunning && metronome.CurrentSettings.BeatsPerMinute == 71);
		Check(Equals(ToolTipProperties.GetText(beatToggle), "Stop metronome"), "Running beat strip lost its stop action");
		Program.Trace("Metronome inherited 64 BPM and the adjacent toolbar strip stopped and restarted the unsaved 71 BPM playback.");
	}

	private static async Task VerifyColumnsAsync(MainPage page)
	{
		Program.Trace("Verify column alignment, filtering and compact layout");
		CatalogGrid header = page.FindByName<CatalogGrid>("SongHeader");
		MauiCollection list = page.FindByName<MauiCollection>("SongList");
		FrameworkElement platform = (FrameworkElement)list.Handler!.PlatformView!;
		TextBlock? FindRowCell(string value) => Descendants(platform).OfType<TextBlock>().FirstOrDefault(text => text.Text == value);
		CatalogCell FindHeaderCell(CatalogColumn field) => header.Children.OfType<CatalogCell>().Single(cell => CatalogGrid.GetField(cell) == field);
		Microsoft.Maui.GridLength ColumnWidth(CatalogColumn field) => header.ColumnDefinitions[MauiGrid.GetColumn((BindableObject)FindHeaderCell(field))].Width;
		static double ScreenX(FrameworkElement element) => element.TransformToVisual(null).TransformPoint(new(0, 0)).X;

		Call(page, "ApplyFilter", "title:Maybe");
		Program.Trace($"Filtered header fields: {header.Fields}");
		await WaitAsync(() => FindRowCell("F♯m") is { ActualWidth: > 0 } && FindRowCell("Acoustic") is { ActualWidth: > 0 });
		await CaptureAsync(page, "song-columns-wide.png");
		double shortTitleWidth = ColumnWidth(CatalogColumn.None).Value;
		Check(ColumnWidth(CatalogColumn.None).IsAbsolute && shortTitleWidth < header.Width / 4
			&& ColumnWidth(CatalogColumn.Capo).IsAbsolute && ColumnWidth(CatalogColumn.Tags).IsAbsolute
			&& ColumnWidth(CatalogColumn.Tags).Value < header.Width / 4,
			"Wide columns did not fit their content");
		ListViewItem nativeRow = VisibleSongItems(list)
			.Single(row => row.Content is Microsoft.Maui.Controls.Platform.ItemTemplateContext { Item: SongRow { Title: "Maybe" } });
		Program.Trace($"Header width {header.Width:F1}, list width {list.Width:F1}, item width {nativeRow.ActualWidth:F1}, item padding {nativeRow.Padding}");
		foreach ((CatalogColumn field, string value) in new[] { (CatalogColumn.Key, "F♯m"), (CatalogColumn.Tags, "Acoustic") })
		{
			var column = (FrameworkElement)FindHeaderCell(field).Handler!.PlatformView!;
			double headerX = ScreenX(column);
			double rowX = ScreenX(FindRowCell(value)!);
			Check(Math.Abs(headerX - rowX) < 1, $"Header and {field} cell do not align ({headerX:F1} vs {rowX:F1})");
		}
		page.Window.Width = 480;
		await WaitAsync(() => (header.Fields & CatalogColumn.Compact) != 0
			&& !FindHeaderCell(CatalogColumn.Artist).IsVisible && !FindHeaderCell(CatalogColumn.Tags).IsVisible);
		await WaitAsync(() => FindRowCell("Acoustic") is { ActualWidth: > 0 } && FindRowCell("Maybe") is { ActualWidth: > 0 }
			&& Math.Abs(ScreenX(FindRowCell("Acoustic")!) - ScreenX(FindRowCell("Maybe")!)) < 1);
		Check(ColumnWidth(CatalogColumn.Capo).IsAbsolute && ColumnWidth(CatalogColumn.Capo).Value < header.Width / 4,
			"The last visible compact column consumed spare width");
		await CaptureAsync(page, "song-columns-compact.png");
		page.Window.Width = 1100;
		await WaitAsync(() => (header.Fields & CatalogColumn.Compact) == 0);
		var timer = System.Diagnostics.Stopwatch.StartNew();
		Call(page, "ApplyFilter", "Scroll fixture");
		double resultUpdate = timer.Elapsed.TotalMilliseconds;
		await WaitAsync(() => header.Fields == (CatalogColumn.Artist | CatalogColumn.Tempo | CatalogColumn.Capo)
			&& ColumnWidth(CatalogColumn.None).Value > shortTitleWidth * 2);
		timer.Stop();
		Program.Trace($"Updated the 720-song grouped result in {resultUpdate:F1} ms, autosized in {timer.Elapsed.TotalMilliseconds:F1} ms including the wait interval");
		Check(ColumnWidth(CatalogColumn.Artist).IsAbsolute && !Descendants(platform).OfType<TextBlock>()
			.Any(cell => cell.Text.EndsWith("an off-screen group", StringComparison.Ordinal)),
			"Autosizing realized an off-screen row or failed to fit the Artist column");
		Check(!header.Children.OfType<CatalogCell>().Any(cell => cell.IsVisible && CatalogGrid.GetField(cell) is CatalogColumn.Key or CatalogColumn.Tags),
			"Columns without values in the filtered result are still visible");
		Call(page, "ApplyFilter", "0000");
		SongRow capoSong = Rows(page).Single();
		list.ScrollTo(capoSong, ((IReadOnlyList<SongGroup>)Field(page, "songGroups")!).Single(),
			ScrollToPosition.Start, animate: false);
		await WaitAsync(() => NativeRows(list).Any(row => row.Id == capoSong.Id
			&& row.Y + row.Height > 0 && row.Y < Scroll(list).ViewportHeight));
		await CaptureAsync(page, "song-columns-filtered-capo.png");
		ListViewItem capoRow = VisibleSongItems(list).Single(item =>
			item.Content is Microsoft.Maui.Controls.Platform.ItemTemplateContext { Item: SongRow song } && song.Id == capoSong.Id);
		var capo = Descendants(capoRow).OfType<TextBlock>().Single(cell => cell.Text == "12");
		var tempo = Descendants(capoRow).OfType<TextBlock>().Single(cell => cell.Text == "108");
		double capoGap = ScreenX(capo) - ScreenX(tempo);
		Check(ColumnWidth(CatalogColumn.Capo).IsAbsolute && capo.ActualWidth < header.Width / 4
			&& Math.Abs(capoGap - ColumnWidth(CatalogColumn.Tempo).Value) < 2,
			$"Capo moved away from BPM when Tags disappeared (gap {capoGap:F1}, Capo width {capo.ActualWidth:F1})");
		Call(page, "ApplyFilter", string.Empty);
		Call(page, "ApplyFilter", "title:Maybe");
		await Task.Delay(150);
		Check(Math.Abs(ColumnWidth(CatalogColumn.None).Value - shortTitleWidth) < 1,
			"A previous result changed widths after the current search");
		Call(page, "ApplyFilter", "No matching synthetic song");
		Check(!header.IsVisible, "An empty result displayed column headers");
		Call(page, "ApplyFilter", string.Empty);
	}

	private static async Task VerifySelectionAsync(MainPage page, BookSession session)
	{
		Program.Trace("Verify Select All / Unselect All in filtered and complete Songs views");
		string path = Path.Combine(session.DirectoryPath!, "database.json");
		string before = await File.ReadAllTextAsync(path);
		MauiCollection list = page.FindByName<MauiCollection>("SongList");
		var select = page.FindByName<FluentIconButton>("SelectAllSongsButton");
		var unselect = page.FindByName<FluentIconButton>("UnselectAllSongsButton");
		Call(page, "ApplyFilter", "title:Maybe");
		await WaitAsync(() => Rows(page).Count == 1);
		foreach (byte modifier in new byte[] { 0x11, 0x10 })
		{
			var platform = (FrameworkElement)list.Handler!.PlatformView!;
			ListViewItem? target = null;
			await WaitAsync(() => (target = VisibleSongItems(list).FirstOrDefault(item =>
				item.Content is Microsoft.Maui.Controls.Platform.ItemTemplateContext { Item: SongRow row } && row.Id == Rows(page).Single().Id))
				is { ActualHeight: > 0 });
			await NativeKeyboardSmoke.SelectWithModifierAsync(target!, modifier);
			await CaptureAsync(page, $"modified-click-{modifier:X2}-{list.IsGrouped}.png");
			await WaitAsync(() => (bool)Field(page, "selectingSongs")!);
			Check(list.SelectedItems.Count == 1 && Rows(page).Single().IsSelected
				&& !page.FindByName<MauiGrid>("PerformanceSurface").IsVisible, "Ctrl/Shift-click opened the chart or lost the clicked song");
			await NativeKeyboardSmoke.AltLeftAsync(page);
			await WaitAsync(() => !(bool)Field(page, "selectingSongs")!);
			Check(list.SelectionMode == Microsoft.Maui.Controls.SelectionMode.Multiple, "Alt+Left did not click selection Back");
		}

		Call(page, "ApplyFilter", "title:A*");
		await Task.Delay(100);
		var nativeList = (Microsoft.UI.Xaml.Controls.ListViewBase)list.Handler!.PlatformView!;
		Check(!nativeList.IsMultiSelectCheckBoxEnabled, "Normal browsing shows selection checkboxes");
		var candidates = VisibleSongItems(list)
			.Where(item => item.Content is Microsoft.Maui.Controls.Platform.ItemTemplateContext { Item: SongRow }
				&& item.ActualHeight > 0).OrderBy(item => item.TransformToVisual(nativeList).TransformPoint(new(0, 0)).Y).Take(3).ToArray();
		Check(candidates.Length == 3, "Range fixture has fewer than three visible songs");
		var adapter = Field(page, "songSelection")!;
		var tap = adapter.GetType().GetMethod("ProcessTap", BindingFlags.Instance | BindingFlags.NonPublic)!;
		Check(list.SelectedItems.Count == 0 && !(bool)Field(page, "selectingSongs")!, "Pointer fixture already has a selection");
		tap.Invoke(adapter, [candidates[0], global::Windows.System.VirtualKeyModifiers.Shift]);
		Check((bool)Field(page, "selectingSongs")! && list.SelectedItems.Count == 1, "Shift tap did not enter selection without a native SelectionChanged event");
		tap.Invoke(adapter, [candidates[2], global::Windows.System.VirtualKeyModifiers.Shift]);
		Check(list.SelectedItems.Count == 3 && candidates.All(item => ((SongRow)((Microsoft.Maui.Controls.Platform.ItemTemplateContext)item.Content).Item).IsSelected),
			"Held Shift taps did not select the full three-song range");
		tap.Invoke(adapter, [candidates[1], global::Windows.System.VirtualKeyModifiers.Shift]);
		Check(list.SelectedItems.Count == 2, "Shift range did not retain the first tap as its anchor");
		Call(page, "EndSongSelection");
		await NativeKeyboardSmoke.ExtendRangeWithShiftAsync(candidates[0]);
		Check((bool)Field(page, "selectingSongs")! && list.SelectedItems.Count == 3,
			$"Holding Shift from selection entry through native range extension selected {list.SelectedItems.Count} songs instead of three");
		Check(candidates.All(item => ((SongRow)((Microsoft.Maui.Controls.Platform.ItemTemplateContext)item.Content).Item).IsSelected),
			"Native Shift range missed a song");
		Call(page, "EndSongSelection");
		Call(page, "ApplyFilter", "title:Maybe");
		Program.Trace($"Ctrl/Shift-click, uninterrupted Shift range and Alt+Left selection exit passed (grouped={list.IsGrouped})");
		Call(page, "BeginSongSelection", new object?[] { null });
		Check(select.IsEnabled && !unselect.IsEnabled, "Initial selection action states incorrect");
		int notifications = 0;
		EventHandler<Microsoft.Maui.Controls.SelectionChangedEventArgs> changed = (_, _) => notifications++;
		list.SelectionChanged += changed;
		((IButtonController)select).SendClicked();
		Check(list.SelectedItems.Count == 1 && Rows(page).Single().IsSelected, "Select All escaped current filter");
		Check(!select.IsEnabled && unselect.IsEnabled, "All-selected action states incorrect");
		((IButtonController)unselect).SendClicked();
		Check(list.SelectedItems.Count == 0 && (bool)Field(page, "selectingSongs")!, "Unselect All left selection mode");
		Check(notifications == 2, "Bulk selection did not batch its notifications");
		list.SelectionChanged -= changed;
		Call(page, "EndSongSelection");
		Call(page, "ApplyFilter", string.Empty);
		Call(page, "BeginSongSelection", new object?[] { null });
		notifications = 0;
		list.SelectionChanged += changed;
		var timer = System.Diagnostics.Stopwatch.StartNew();
		((IButtonController)select).SendClicked();
		timer.Stop();
		Check(list.SelectedItems.Count == 722 && Rows(page).All(row => row.IsSelected), "Select All missed unrealized rows");
		Check(notifications == 1, "Large Select All emitted per-song notifications");
		Program.Trace($"Select {list.SelectedItems.Count} songs in {timer.Elapsed.TotalMilliseconds:F1} ms, {notifications} notification");
		page.Window.Width = 480;
		await Task.Delay(150);
		var toolbar = page.FindByName<Microsoft.Maui.Controls.FlexLayout>("SongSelectionToolbar");
		var actions = page.FindByName<Microsoft.Maui.Controls.HorizontalStackLayout>("SongSelectionActions");
		Check(actions.X >= 0 && actions.X + actions.Width <= toolbar.Width + 1, "Selection actions clipped in narrow window");
		await CaptureAsync(page, $"select-all-{list.IsGrouped}-narrow.png");
		((IButtonController)unselect).SendClicked();
		Check(notifications == 2 && Rows(page).All(row => !row.IsSelected), "Unselect All missed rows or emitted per-song events");
		Check(!page.FindByName<FluentIconButton>("TagSelectedSongsButton").IsEnabled, "Tag action remained enabled without selection");
		list.SelectionChanged -= changed;
		Call(page, "EndSongSelection");
		Call(page, "ApplyFilter", "title:No matching synthetic song");
		Call(page, "BeginSongSelection", new object?[] { null });
		Check(!select.IsEnabled && !unselect.IsEnabled, "Empty view selection actions enabled");
		Call(page, "EndSongSelection");
		Call(page, "ApplyFilter", string.Empty);
		page.Window.Width = 1100;
		await Task.Delay(100);
		Check(await File.ReadAllTextAsync(path) == before, "Selection actions wrote the catalog");
	}

	private static IReadOnlyList<SongRow> Rows(MainPage page) => (IReadOnlyList<SongRow>)Field(page, "visibleSongs")!;
	private static ScrollViewer Scroll(MauiCollection view)
		=> Descendants((FrameworkElement)view.Handler!.PlatformView!).OfType<ScrollViewer>().First();
	private static async Task VerifyFirstEditAsync(MainPage page, BookSession session, Guid songId)
	{
		MauiCollection list = page.FindByName<MauiCollection>("SongList");
		SongRow row = Rows(page).Single(song => song.Id == songId);
		SongGroup group = ((IReadOnlyList<SongGroup>)Field(page, "songGroups")!).Single(item => item.Contains(row));
		Check(list.IsGrouped && group.Key == "V", "Expected the grouped Christian tab");
		list.ScrollTo(row, group, ScrollToPosition.Center, animate: false);
		await WaitAsync(() => Scroll(list).VerticalOffset > 1000 && NativeRows(list).Any(item =>
			item.Id == songId && item.Y > 0 && item.Y + item.Height <= Scroll(list).ViewportHeight));
		await Task.Delay(150);
		var anchor = VisibleAnchor(list);
		Program.Trace($"First Christian edit at offset {Scroll(list).VerticalOffset:F1}, anchor Y {anchor.Y:F1}");
		var native = (ListViewBase)list.Handler!.PlatformView!;
		foreach (bool delayed in new[] { false, true })
		{
			var selected = VisibleSongItems(list).Single(item =>
				item.Content is Microsoft.Maui.Controls.Platform.ItemTemplateContext { Item: SongRow song } && song.Id == songId);
			selected.Focus(FocusState.Programmatic);
			selected.IsSelected = true;
			await WaitAsync(() => (bool)Field(page, "viewerReady")!);
			await SaveSourceAsync(page, session, songId, delayed ? "{key: A}\n[A]Second edit" : "{key: A}\n[A]First edit");

			var header = page.FindByName<ScreenHeader>("PerformanceHeader");
			var back = header.Children.OfType<FluentIconButton>().Single(button => button.Description == "Back");
			if (delayed)
			{
				// Simulate a reset to A while the returning list has no usable viewport.
				native.Height = 0;
			}

			((IButtonController)back).SendClicked();
			if (delayed)
			{
				await WaitAsync(() => native.ActualHeight == 0);
				Scroll(list).ChangeView(null, 0, null, disableAnimation: true);
				await Task.Delay(300);
				Check(Scroll(list).VerticalOffset < 1, "Delayed return did not start at the top");
				native.Height = double.NaN;
			}

			await ReturnedAsync(page, list, anchor);
			Program.Trace($"Christian Save and Back (delayed layout: {delayed}) restored anchor Y {AnchorY(list, anchor.Id):F1}");
		}
	}

	private static async Task SaveSourceAsync(MainPage page, BookSession session, Guid songId, string updated)
	{
		typeof(FluentIconSplitButton).GetMethod("Invoke", BindingFlags.Instance | BindingFlags.NonPublic)!
			.Invoke(page.FindByName<FluentIconSplitButton>("PerformanceSongButton"), null);
		await WaitAsync(() => page.Navigation.NavigationStack.LastOrDefault() is SongEditorPage { Handler: not null });
		SongEditorPage editor = (SongEditorPage)page.Navigation.NavigationStack.Last();
		const BindingFlags fields = BindingFlags.Instance | BindingFlags.NonPublic;
		await WaitAsync(() => (bool)typeof(SongEditorPage).GetField("ready", fields)!.GetValue(editor)!);
		var text = (ISongTextEditor)typeof(SongEditorPage).GetField("editor", fields)!.GetValue(editor)!;
		await text.ReplaceTextAsync(updated);
		((IButtonController)editor.FindByName<FluentIconButton>("saveButton")).SendClicked();
		Check(await editor.Completion.WaitAsync(TimeSpan.FromSeconds(15)), "Source edit did not save");
		await WaitAsync(() => (bool)Field(page, "viewerReady")! && !(bool)Field(page, "bookMutationInProgress")!);
		Check(page.FindByName<MauiGrid>("PerformanceSurface").IsVisible, "Save did not return to the open song");
		Check((await session.GetSongEditAsync(songId)).Text == updated, "Scroll test did not save actual source edits");
	}

	private static async Task OpenAsync(MainPage page, MauiCollection list, SongRow row)
	{
		list.UpdateSelectedItems([row]);
		await WaitAsync(() => page.FindByName<MauiGrid>("PerformanceSurface").IsVisible && (bool)Field(page, "viewerReady")!);
	}
	// WinUI keeps recycled containers in the visual tree after a list refresh.
	private static IEnumerable<ListViewItem> VisibleSongItems(MauiCollection list)
	{
		ScrollViewer viewport = Scroll(list);
		return Descendants(viewport).OfType<ListViewItem>().Where(item =>
		{
			if (!item.IsLoaded || item.ActualHeight <= 0 || item.Content is not Microsoft.Maui.Controls.Platform.ItemTemplateContext { Item: SongRow })
			{
				return false;
			}

			double top = item.TransformToVisual(viewport).TransformPoint(new(0, 0)).Y;
			return top < viewport.ViewportHeight && top + item.ActualHeight > 0;
		});
	}

	private static (Guid Id, double Y) VisibleAnchor(MauiCollection list)
		=> NativeRows(list).OrderBy(pair => pair.Y)
			.Select(pair => (pair.Id, pair.Y)).First();
	private static double AnchorY(MauiCollection list, Guid id) => NativeRows(list).SingleOrDefault(pair => pair.Id == id).Y;
	private static IEnumerable<(Guid Id, double Y, double Height)> NativeRows(MauiCollection list)
		=> VisibleSongItems(list)
			.Select(item => (((SongRow)((Microsoft.Maui.Controls.Platform.ItemTemplateContext)item.Content).Item).Id,
				item.TransformToVisual(Scroll(list)).TransformPoint(new(0, 0)).Y, item.ActualHeight));
	private static async Task ReturnedAsync(MainPage page, MauiCollection list, (Guid Id, double Y) anchor)
	{
		try
		{
			await WaitAsync(() => page.FindByName<MauiGrid>("ManagementSurface").IsVisible
				&& NativeRows(list).Any(pair => pair.Id == anchor.Id && Math.Abs(pair.Y - anchor.Y) < 1));
		}
		catch (Exception error)
		{
			var row = NativeRows(list).Where(pair => pair.Id == anchor.Id).Select(pair => (double?)pair.Y).FirstOrDefault();
			throw new InvalidOperationException(
				$"Browser anchor missed after Back. Expected Y {anchor.Y:F1}, actual Y {row:F1}, scroll offset {Scroll(list).VerticalOffset:F1}.", error);
		}

		await Task.Delay(300);
		Check(NativeRows(list).Any(pair => pair.Id == anchor.Id && Math.Abs(pair.Y - anchor.Y) < 1),
			"Browser row anchor drifted after restoration");
	}
}
