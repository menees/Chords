using System.Collections.ObjectModel;
using System.Reflection;
using System.Runtime.InteropServices.WindowsRuntime;
using Menees.Chords.Book.Application;
using Menees.Chords.Book.Maui;
using Menees.Chords.Book.Maui.Platforms.Windows;
using Menees.Chords.Book.Maui.Services;
using Menees.Chords.Db;
using Microsoft.Maui.Hosting;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Media;
using NativeElement = Microsoft.UI.Xaml.FrameworkElement;

namespace SetlistSmoke;

internal static class Program
{
	private static readonly object ReportLock = new();
	private static readonly string TracePath = Path.Combine(AppContext.BaseDirectory, "trace.txt");
	internal static bool BrowseBenchmark { get; } = Environment.GetCommandLineArgs().Contains("--browse-benchmark", StringComparer.Ordinal);
	internal static bool DisplaySettingsOnly { get; } = Environment.GetCommandLineArgs().Contains("--display-settings", StringComparer.Ordinal);

	[STAThread]
	static void Main()
	{
		Trace(BrowseBenchmark ? "Starting the browsing benchmark" : "Starting the native setlist fixture");
		AppDomain.CurrentDomain.UnhandledException += (_, args) => Fail(args.ExceptionObject.ToString()!);
		_ = Task.Run(async () =>
		{
			await Task.Delay(TimeSpan.FromMinutes(BrowseBenchmark ? 5 : 2.5));
			try { Fail("The Windows fixture timed out. The last completed startup or measurement step is below."); }
			finally { Environment.Exit(2); }
		});
		WinRT.ComWrappersSupport.InitializeComWrappers();
		Microsoft.UI.Xaml.Application.Start(_ =>
		{
			SynchronizationContext.SetSynchronizationContext(new Microsoft.UI.Dispatching.DispatcherQueueSynchronizationContext(
				Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread()));
			try { new SmokeWindowsApp(); }
			catch (Exception error) { Fail(error.ToString()); Microsoft.UI.Xaml.Application.Current?.Exit(); }
		});
	}

	internal static void Result(string value)
	{
		lock (ReportLock) File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "result.txt"), value);
	}

	internal static void Fail(string message) => Result(message + "\r\n\r\n" + ReadTrace());

	internal static string ReadTrace()
	{
		lock (ReportLock) return File.Exists(TracePath) ? File.ReadAllText(TracePath) : string.Empty;
	}

	internal static void Trace(string value)
	{
		lock (ReportLock) File.AppendAllText(TracePath, value + "\r\n");
	}
}

public sealed partial class SmokeWindowsApp : Microsoft.Maui.MauiWinUIApplication
{
	private readonly WindowsFileActivation activation = new();
	internal static IReadOnlyList<string> StartupFiles { get; private set; } = [];
	internal static TaskCompletionSource<IReadOnlyList<string>> Redirected { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
	private bool launched;

	public SmokeWindowsApp()
	{
		string profile = Program.BrowseBenchmark
			? Directory.CreateTempSubdirectory("ChordBookBenchmarkWebView-").FullName
			: Path.Combine(AppContext.BaseDirectory, "LocalProfile");
		WindowsWebViewProfile.Configure(profile);
		this.InitializeComponent();
		this.UnhandledException += (_, args) => { Program.Fail(args.Exception.ToString()); args.Handled = true; this.Exit(); };
	}
	protected override async void OnLaunched(Microsoft.UI.Xaml.LaunchActivatedEventArgs args)
	{
		if (Program.BrowseBenchmark)
		{
			base.OnLaunched(args);
			return;
		}

		if (!await this.activation.StartAsync(paths =>
		{
			if (!this.launched) StartupFiles = paths;
			else Redirected.TrySetResult(paths);
		})) { this.Exit(); return; }
		base.OnLaunched(args);
		this.activation.DeliverInitial();
		this.launched = true;
	}

	protected override MauiApp CreateMauiApp() => MauiApp.CreateBuilder().UseMauiApp<SmokeMauiApp>()
		.ConfigureMauiHandlers(handlers => handlers
			.AddHandler<TransposePicker, TransposePickerHandler>()
			.AddHandler<FluentIconButton, FluentIconButtonHandler>()
			.AddHandler<ArchiveToggle, FluentIconToggleHandler>()
			.AddHandler<FluentIconToggle, FluentIconToggleHandler>()
			.AddHandler<BookTabs, BookTabsHandler>()
			.AddHandler<PositionEntry, PositionEntryHandler>()
			.AddHandler<OutputEditor, OutputEditorHandler>()
			.AddHandler<WebView, WindowsWebViewHandler>()
			.AddHandler<OpenBookSplitButton, FluentIconSplitButtonHandler>()
			.AddHandler<FluentIconSplitButton, FluentIconSplitButtonHandler>()).Build();
}

public sealed partial class SmokeMauiApp : Microsoft.Maui.Controls.Application
{
	public SmokeMauiApp() => this.InitializeComponent();
	protected override Microsoft.Maui.Controls.Window CreateWindow(Microsoft.Maui.IActivationState? activationState)
	{
		Label status = new() { Text = Program.BrowseBenchmark ? "Preparing the 10,000-song browsing benchmark…" : "Disposable setlist acceptance" };
		var loading = new ContentPage { Padding = 24, Content = status };
		var window = new Microsoft.Maui.Controls.Window(loading) { Width = 1100, Height = 800 };
		loading.Loaded += async (_, _) =>
		{
			try { await RunAsync(window, status); }
			catch (Exception error) { Program.Fail(error.ToString()); }
			finally { Microsoft.UI.Xaml.Application.Current.Exit(); }
		};
		return window;
	}

	private static async Task RunAsync(Microsoft.Maui.Controls.Window window, Label status)
	{
		if (Program.BrowseBenchmark)
		{
			await NativeSongBrowserBenchmark.RunAsync(window, status);
			return;
		}

		if (!Program.DisplaySettingsOnly)
		{
			await NativeSongBrowserSmoke.VerifyColdViewerAsync(window);
			await NativeBookStartupSmoke.RunAsync(window);
			await NativeSongBrowserSmoke.RunAsync(window);
		}
		Program.Trace("Create synthetic book");
		string root = Path.Combine(AppContext.BaseDirectory, "DisposableBooks");
		using FileSystemBookStore store = new(root);
		Guid device = Guid.NewGuid();
		BookLocation location = await store.CreateBookAsync("Disposable setlist acceptance", device);
		BookApplicationSession app = new();
		await app.ActivateAsync(store, location);
		Guid zulu = await app.CreateSongAsync("Zulu", ["Synthetic Artist"], ["Acoustic"],
			"{key: Bb}\n{tempo: 108}\n{capo: 2}\n{duration: 3:08}\n[Bb]Zulu", device);
		Guid alpha = await app.CreateSongAsync("Alpha", ["Synthetic Artist"], [], "[G]Alpha", device);
		Guid list = await app.CreateSetlistAsync("Practice", device);
		IReadOnlyList<Guid> original = await app.AddSongsToSetlistAsync(list, [zulu, alpha, zulu], device);
		SetlistEdit dated = app.GetSetlistEdit(list);
		dated.Value.Date = new DateOnly(2026, 11, 7);
		await app.SaveSetlistEditAsync(dated, device);
		using BookSession session = new(app, device);
		Guid acoustic = await session.Instruments.SaveProfileAsync(null, "Acoustic Guitar", device);
		Guid electric = await session.Instruments.SaveProfileAsync(null, "Electric Guitar", device);
		foreach (Guid instrument in new[] { acoustic, electric })
		{
			await session.Instruments.SaveSongSettingsAsync(session.Instruments.GetSongSettings(zulu, instrument), new(), device);
		}
		typeof(BookSession).GetField("store", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(session, store);
		typeof(BookSession).GetField("location", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(session, location);
		typeof(BookSession).GetProperty("DirectoryPath")!.SetValue(session, store.GetDirectory(location));
		using SilentMetronome metronome = new();
		MainPage page = new(session, new NoPicker(), metronome);
		NavigationPage.SetHasNavigationBar(page, false);
		NavigationPage navigation = new(page);
		NativeKeyboardSmoke.Attach(navigation);
		window.Page = navigation;
		await WaitAsync(() => page.FindByName<Label>("Status").Text.StartsWith("Ready"));
		await VerifyOneDriveToolbarAsync(page, store, location);
		await VerifyOptionsGroupsAsync(page, session, app, store, location);
		if (Program.DisplaySettingsOnly)
		{
			await VerifySongColumnsAsync(page, session, store, location, list);
			await VerifyDeviceDisplayAsync(page, session, app, store, location, zulu);
			await VerifyInstrumentSettingsAsync(page, session, list, zulu);
			await VerifySheetActionsAsync(page, session, app, alpha);
			Program.Result("PASS: OneDrive toolbar, flat Options, App and Editor defaults, song columns, display and instrument scopes, sheet copying and File Explorer.");
			return;
		}

		await VerifySongColumnsAsync(page, session, store, location, list);
		await NativeViewSortSmoke.VerifySharedFilterAsync(page, session, app, store, location);
		await VerifyDeviceDisplayAsync(page, session, app, store, location, zulu);
		Call(page, "ShowManagementTab", true, false);
		Call(page, "HandleNewSetlistClicked", null, EventArgs.Empty);
		var mainRoot = (NativeElement)page.Handler!.PlatformView!;
		Microsoft.UI.Xaml.Controls.TextBox? newSetlist = null;
		await WaitAsync(() =>
		{
			newSetlist = VisualTreeHelper.GetOpenPopupsForXamlRoot(mainRoot.XamlRoot).SelectMany(p => Descendants(p.Child))
				.OfType<Microsoft.UI.Xaml.Controls.TextBox>().SingleOrDefault();
			return newSetlist is { ActualWidth: > 0 };
		});
		Check(newSetlist!.Text == string.Empty && newSetlist.PlaceholderText == "New Setlist", "New Setlist prefilled its name");
		await ChooseAsync(page, "Cancel");
		await WaitAsync(() => !Busy(page));
		var overview = page.FindByName<CatalogGrid>("SetlistHeader");
		Check(overview.IsVisible && overview.Fields == (CatalogColumn.Songs | CatalogColumn.Date | CatalogColumn.Duration),
			"Setlist overview did not show its date, song count and partial duration columns");
		CatalogCell durationHeader = overview.Children.OfType<CatalogCell>().Single(cell => cell.Text == "Duration");
		Check(overview.ColumnDefinitions[Grid.GetColumn((BindableObject)durationHeader)].Width.IsAbsolute
			&& overview.ColumnDefinitions[0].Width.IsAbsolute, "Setlist overview did not fit the final Duration column");
		SetlistRow setlist = session.GetSetlists().Single();
		Check(setlist.DurationText == "6:16 (2/3 timed)", "Setlist duration did not identify partial timing");
		var setlistJumps = page.FindByName<VerticalStackLayout>("SetlistJumpLetters");
		await NativeSongBrowserSmoke.VerifyJumpBoundsAsync(page, page.FindByName<CollectionView>("SetlistList"),
			setlistJumps.Children.OfType<Button>().Single());
		await CaptureAsync(page, "setlist-columns-overview.png");
		Call(page, "OpenSetlist", list);
		var entryHeader = page.FindByName<CatalogGrid>("EntrySongHeader");
		Check((entryHeader.Fields & (CatalogColumn.Key | CatalogColumn.Capo | CatalogColumn.Tags))
			== (CatalogColumn.Key | CatalogColumn.Capo | CatalogColumn.Tags), "Setlist detail lost catalog columns");
		await CaptureAsync(page, "setlist-columns-detail.png");
		var nativeEntries = (Microsoft.UI.Xaml.Controls.ListViewBase)page.FindByName<CollectionView>("SetlistEntries").Handler!.PlatformView!;
		nativeEntries.Focus(Microsoft.UI.Xaml.FocusState.Programmatic);
		await NativeKeyboardSmoke.AltLeftAsync(page);
		await WaitAsync(() => !page.FindByName<Grid>("SetlistDetail").IsVisible);
		Call(page, "OpenSetlist", list);
		Program.Trace("Alt+Left returned from focused setlist entries to the setlist overview");
		var entriesView = page.FindByName<CollectionView>("SetlistEntries");
		entriesView.SelectedItem = ((IEnumerable<SetlistEntryRow>)entriesView.ItemsSource).First();
		await WaitAsync(() => page.FindByName<Grid>("PerformanceSurface").IsVisible && (bool)Field(page, "viewerReady")!);
		var viewer = (Microsoft.UI.Xaml.Controls.WebView2)page.FindByName<WebView>("SongViewer").Handler!.PlatformView!;
		var transpose = page.FindByName<TransposePicker>("QuickTranspose");
		transpose.Offset = 9;
		await WaitAsync(() => (bool)Field(page, "viewerReady")!);
		var selector = page.FindByName<InstrumentSelector>("QuickInstrument");
		var instrumentMenu = ((FluentIconSplitButton)selector.Content).MenuItems;
		Check(instrumentMenu.Any(choice => choice.Text == "Instrument Settings"), "Instrument menu omitted its settings action");
		foreach ((Guid id, string name, int offset) in new[] { (electric, "Electric Guitar", 0), (acoustic, "Acoustic Guitar", 9) })
		{
			instrumentMenu.Single(choice => choice.Text == name).Invoke();
			await WaitAsync(() => (bool)Field(page, "viewerReady")!);
			Check(selector.SelectedId == id && transpose.Offset == offset, "Quick transpose leaked between instruments");
		}
		Click(page, "NextSongButton");
		await WaitAsync(() => (bool)Field(page, "viewerReady")!);
		Check(transpose.Offset == 0, "Quick transpose leaked to the next song");
		Click(page, "PreviousSongButton");
		await WaitAsync(() => (bool)Field(page, "viewerReady")!);
		Check(transpose.Offset == 9, "Returning to the song lost its quick transpose");
		Program.Trace("Quick transpose scopes and restores the song and instrument offsets");
		await viewer.CoreWebView2.ExecuteScriptAsync("document.body.dispatchEvent(new KeyboardEvent('keydown',{key:'ArrowLeft',altKey:true,bubbles:true,cancelable:true}))");
		await WaitAsync(() => !page.FindByName<Grid>("PerformanceSurface").IsVisible && page.FindByName<Grid>("SetlistDetail").IsVisible);
		await WaitAsync(() => NativeKeyboardSmoke.HasBackTargetFocus(page));
		Program.Trace("Focus after song Back: " + NativeKeyboardSmoke.DescribeFocus(page));
		await NativeKeyboardSmoke.AltLeftAsync(page);
		await WaitAsync(() => !page.FindByName<Grid>("SetlistDetail").IsVisible);
		Call(page, "OpenSetlist", list);
		Program.Trace("Song -> setlist -> overview used two Back gestures without manually refocusing");
		string initial = await store.ReadDatabaseJsonAsync(location);
		Click(page, "EditSetlistButton");
		await WaitAsync(() => page.FindByName<FluentIconButton>("EditSetlistButton").Description == "Save");
		Check(page.FindByName<FluentIconButton>("SetlistEditorBackButton").IsVisible, "Editor Back missing");
		Check(!page.FindByName<FluentIconButton>("ManagementBackButton").IsVisible, "Duplicate Back");
		Check(!page.FindByName<Grid>("ManagementBookToolbar").IsVisible, "Book toolbar must not bypass editor");
		var rows = (ObservableCollection<SetlistEntryRow>)page.FindByName<CollectionView>("SetlistEntries").ItemsSource;
		rows.Move(2, 0);
		Call(page, "HandleSetlistReorderCompleted", null, EventArgs.Empty);
		Click(page, "SortSetlistButton");
		await WaitAsync(() => !Busy(page));
		Check(await store.ReadDatabaseJsonAsync(location) == initial, "Sorting wrote before Save");
		rows = (ObservableCollection<SetlistEntryRow>)page.FindByName<CollectionView>("SetlistEntries").ItemsSource;
		Check(rows.Select(row => row.EntryId).SequenceEqual(new[] { original[1], original[2], original[0] }), "Sort lost repeated occurrence ordering");
		await WaitAsync(() => Descendants((NativeElement)page.Handler!.PlatformView!).OfType<Microsoft.UI.Xaml.Controls.TextBlock>()
			.Count(t => t.Text == "Zulu" && t.ActualWidth > 0) >= 2);
		await CaptureAsync(page, "setlist-editor.png");
		Click(page, "EditSetlistButton");
		await WaitAsync(() => !Busy(page) && page.FindByName<FluentIconButton>("EditSetlistButton").Description == "Edit");
		Check(page.FindByName<Grid>("SetlistDetail").IsVisible, "Save left current setlist");
		string saved = await store.ReadDatabaseJsonAsync(location);
		Check(saved != initial, "Save did not persist sorting");
		Program.Trace("Sort and Save passed; verify discard and selection return");
		Click(page, "EditSetlistButton");
		await WaitAsync(() => !Busy(page));
		Click(page, "ArchiveSetlistButton");
		await WaitAsync(() => !Busy(page));
		Check(await store.ReadDatabaseJsonAsync(location) == saved, "Archive wrote before Save");
		Click(page, "SetlistEditorBackButton");
		await ChooseAsync(page, "Keep Editing");
		await WaitAsync(() => !(bool)Field(page, "leavingSetlistEdit")!);
		Check(page.FindByName<FluentIconButton>("EditSetlistButton").Description == "Save", "Keep Editing left editor");
		Click(page, "AddSetlistSongsButton");
		await WaitAsync(() => (bool)Field(page, "selectingSongs")!);
		Click(page, "SelectAllSongsButton");
		Check(page.FindByName<CollectionView>("SongList").SelectedItems.Count == 2, "Select All failed during setlist addition");
		Click(page, "UnselectAllSongsButton");
		Check(page.FindByName<CollectionView>("SongList").SelectedItems.Count == 0, "Unselect All failed during setlist addition");
		Check(await store.ReadDatabaseJsonAsync(location) == saved, "Selection changed the unsaved setlist");
		page.FindByName<CollectionView>("SongList").SelectedItems = [((IReadOnlyList<SongRow>)Field(page, "visibleSongs")!)[0]];
		Click(page, "AddSelectedSongsButton");
		await ChooseAsync(page, "Cancel");
		await WaitAsync(() => !Busy(page));
		Check((bool)Field(page, "selectingSongs")! && ((SetlistEdit)Field(page, "setlistEdit")!).Value.Entries.Count == 3,
			"Cancel changed the setlist draft or left selection mode");
		Click(page, "AddSelectedSongsButton");
		await ChooseAsync(page, "Add Anyway");
		await WaitAsync(() => !(bool)Field(page, "selectingSongs")! && !Busy(page));
		Check(((SetlistEdit)Field(page, "setlistEdit")!).Value.Entries.Count == 4, "Add Songs did not update draft");
		Check(await store.ReadDatabaseJsonAsync(location) == saved, "Add Songs wrote before Save");
		Click(page, "AddSetlistSongsButton");
		await WaitAsync(() => (bool)Field(page, "selectingSongs")!);
		Click(page, "ManagementBackButton");
		await WaitAsync(() => !(bool)Field(page, "selectingSongs")!);
		Check(page.FindByName<Grid>("SetlistDetail").IsVisible && page.FindByName<FluentIconButton>("EditSetlistButton").Description == "Save",
			"Selection cancel lost editor context");
		Check(((SetlistEdit)Field(page, "setlistEdit")!).HasChanges, "Selection cancel discarded pending changes");
		Click(page, "SetlistEditorBackButton");
		await ChooseAsync(page, "Discard Changes");
		await WaitAsync(() => page.FindByName<FluentIconButton>("EditSetlistButton").Description == "Edit");
		Check(page.FindByName<Grid>("SetlistDetail").IsVisible, "Discard left current setlist");
		Check(await store.ReadDatabaseJsonAsync(location) == saved, "Discard changed catalog");
		Click(page, "EditSetlistButton");
		await WaitAsync(() => !Busy(page));
		Click(page, "SetlistEditorBackButton");
		await WaitAsync(() => page.FindByName<FluentIconButton>("EditSetlistButton").Description == "Edit");
		Program.Trace("Verify save failure retains draft and retry succeeds");
		Click(page, "EditSetlistButton");
		await WaitAsync(() => !Busy(page));
		((SetlistEdit)Field(page, "setlistEdit")!).Value.Name = "Retained after failure";
		using (FileStream locked = File.Open(Path.Combine(store.GetDirectory(location), "database.json"), FileMode.Open, FileAccess.Read, FileShare.None))
		{
			Click(page, "EditSetlistButton");
			await WaitAsync(() => !Busy(page));
			Check(page.FindByName<FluentIconButton>("EditSetlistButton").Description == "Save", "Failed save closed editor");
			Check(((SetlistEdit)Field(page, "setlistEdit")!).Value.Name == "Retained after failure", "Failed save lost draft");
		}
		Check(await store.ReadDatabaseJsonAsync(location) == saved, "Failed save modified catalog");
		Click(page, "EditSetlistButton");
		await WaitAsync(() => !Busy(page) && page.FindByName<FluentIconButton>("EditSetlistButton").Description == "Edit");
		Check(DatabaseJson.Deserialize(await store.ReadDatabaseJsonAsync(location)).Setlists.Single().Name == "Retained after failure", "Save retry failed");
		window.Width = 800;
		await Task.Delay(150);
		await CaptureAsync(page, "setlist-detail-narrow.png");
		await NativeViewSortSmoke.RunAsync(page, session, app, store, location);
		await NativeMetadataImportSmoke.RunAsync(page);
		await NativeSongMetadataSmoke.RunAsync(page, session);
		await NativeSongMetadataSmoke.RunBulkTagsAsync(page, session);
		await NativeImportReviewSmoke.RunAsync(page, session);
		await NativeSongMetadataSmoke.RunNewSongAsync(page, session);
		await NativeFileOpeningSmoke.RunAsync(page, session, app, store, location);
		await NativeOutputEditorSmoke.RunAsync(window, session);
		Program.Result("PASS: Paired metadata import/export icons, New/Edit Song setlist Save/Cancel/Discard, New Song, directive export, Clean/Undo, Recent/opening and native filter clear; onscreen song and setlist jumps, filtered/tab-specific labels and group navigation; wide and compact song columns, empty filtered columns, setlist overview/detail columns and partial durations; filtered/grouped/flat Select All and Unselect All, batched 721-song selection, narrow toolbar and setlist-addition selection; setlist Select Songs, compact toolbar, Tags column and selection Edit Tags union/add/remove/clear-all, cancel/no source changes and exclusion search; mixed import review failure categories/named errors/valid Apply; grouped/flat browser row preservation after actual text Save/Back and stale-search cancellation; legacy-source startup/recent books, file activation/opening, metadata directive review, view date sorting, output auto-scroll and production setlist Sort/Save, stable repeated entries, no writes before Save, editor Back, Keep Editing, staged song addition, song-selection cancel, Discard, unchanged Back and failed-save/retry all passed on a disposable book.");
	}

	private static async Task VerifySheetActionsAsync(MainPage owner, BookSession session, BookApplicationSession app, Guid destination)
	{
		Program.Trace("Verify the Copy split button, Compare Sheets icon, and File Explorer");
		Guid source = await app.CreateSongAsync("Alpha", (string[])["Synthetic Artist"], [], "{key: E}\n[E]An alternate sheet", session.DeviceId);
		SongFileCatalogItem file = session.GetSongFiles(source).Single();
		await session.RenameSongFileAsync(source, file.Id, "Alpha, Café (alternate)");
		file = session.GetSongFiles(source).Single();
		Guid existingDefault = session.GetSongFiles(destination).Single(sheet => sheet.IsDefault).Id;
		SongFilesPage sheets = new(source, session, new WindowsPicker());
		await owner.Navigation.PushAsync(sheets, false);
		var files = sheets.FindByName<CollectionView>("files");
		var copy = sheets.FindByName<FluentIconSplitButton>("copy");
		var compare = sheets.FindByName<FluentIconButton>("compare");
		var reveal = sheets.FindByName<FluentIconButton>("reveal");
		var actions = sheets.FindByName<Microsoft.Maui.Controls.FlexLayout>("actions");
		Check(!copy.IsEnabled && !reveal.IsEnabled && !compare.IsEnabled, "Sheet actions were enabled without a selection or with only one sheet");
		files.SelectedItem = ((IEnumerable<SongFileRow>)files.ItemsSource).Single();
		Check(copy.IsEnabled && reveal.IsEnabled && reveal.Icon == "FolderOpen"
			&& reveal.Handler?.PlatformView is Microsoft.UI.Xaml.Controls.Button { Content: Microsoft.UI.Xaml.Controls.PathIcon },
			"Sheet actions or the native FolderOpen icon were unavailable");
		Check(compare.Icon == "ItemCompare" && !compare.IsEnabled
			&& compare.Handler?.PlatformView is Microsoft.UI.Xaml.Controls.Button { Content: Microsoft.UI.Xaml.Controls.PathIcon },
			"Compare Sheets did not render ItemCompare or was enabled with one sheet");
		var nativeCopy = (Microsoft.UI.Xaml.Controls.SplitButton)copy.Handler!.PlatformView!;
		var menu = (Microsoft.UI.Xaml.Controls.MenuFlyout)nativeCopy.Flyout;
		var copyPeer = FrameworkElementAutomationPeer.CreatePeerForElement(nativeCopy);
		Check(menu.Items.OfType<Microsoft.UI.Xaml.Controls.MenuFlyoutItem>().Select(item => item.Text)
			.SequenceEqual((string[])["Duplicate Sheet", "Copy To Another Song…"]), "The Copy dropdown was missing a requested action");

		async Task InvokeMenuAsync(string text)
		{
			((IExpandCollapseProvider)copyPeer.GetPattern(PatternInterface.ExpandCollapse)).Expand();
			var command = menu.Items.OfType<Microsoft.UI.Xaml.Controls.MenuFlyoutItem>().Single(item => item.Text == text);
			await WaitAsync(() => menu.IsOpen && command.ActualWidth > 0);
			var peer = FrameworkElementAutomationPeer.CreatePeerForElement(command);
			((IInvokeProvider)peer.GetPattern(PatternInterface.Invoke)).Invoke();
		}

		((IInvokeProvider)copyPeer.GetPattern(PatternInterface.Invoke)).Invoke();
		await WaitAsync(() => actions.IsEnabled && session.GetSongFiles(source).Count == 2);
		Check(files.SelectedItem is SongFileRow duplicate && duplicate.Id != file.Id, "The primary Copy action did not select a duplicate");
		files.SelectedItem = null;
		Check(compare.IsEnabled, "Two sheets did not allow compare without a selection");
		((IButtonController)compare).SendClicked();
		await WaitAsync(() => owner.Navigation.NavigationStack.Last() is ContentPage { Title: "Compare Sheets" } comparison
			&& ((ScreenHeader)((Grid)comparison.Content).Children[0]).Children.OfType<FluentIconButton>()
				.Any(button => button.Description == "Back" && button.IsEnabled));
		ClickScreenAction((ContentPage)owner.Navigation.NavigationStack.Last(), "Back");
		await WaitAsync(() => actions.IsEnabled);

		files.SelectedItem = ((IEnumerable<SongFileRow>)files.ItemsSource).Single(row => row.Id == file.Id);
		await InvokeMenuAsync("Duplicate Sheet");
		await WaitAsync(() => actions.IsEnabled && session.GetSongFiles(source).Count == 3);
		files.SelectedItem = null;
		Check(!compare.IsEnabled, "Compare with more than two sheets requires a selection");
		files.SelectedItem = ((IEnumerable<SongFileRow>)files.ItemsSource).Single(row => row.Id == file.Id);
		Check(compare.IsEnabled, "Selecting a sheet did not enable Compare Sheets");
		await CaptureAsync(sheets, "manage-sheets-actions.png");
		string before = await File.ReadAllTextAsync(Path.Combine(session.DirectoryPath!, "database.json"));

		async Task<(ContentPage Chooser, SearchBar Search, CollectionView Choices, FluentIconButton Copy)> OpenChooserAsync()
		{
			await InvokeMenuAsync("Copy To Another Song…");
			await WaitAsync(() => owner.Navigation.NavigationStack.Last() is ContentPage { Title: "Copy Sheet to Another Song" });
			var chooser = (ContentPage)owner.Navigation.NavigationStack.Last();
			var layout = (Grid)chooser.Content;
			var body = (Grid)layout.Children[1];
			var header = (ScreenHeader)layout.Children[0];
			return (chooser, body.Children.OfType<SearchBar>().Single(), body.Children.OfType<CollectionView>().Single(),
				header.Actions.OfType<FluentIconButton>().Single(button => button.Description == "Copy Sheet"));
		}

		var choice = await OpenChooserAsync();
		Check(!choice.Copy.IsEnabled, "The picker selected a destination automatically");
		ClickScreenAction(choice.Chooser, "Back");
		await WaitAsync(() => actions.IsEnabled);
		Check(await File.ReadAllTextAsync(Path.Combine(session.DirectoryPath!, "database.json")) == before, "Cancel changed the book");
		choice = await OpenChooserAsync();
		choice.Search.Text = "Alpha Synthetic Artist";
		object target = choice.Choices.ItemsSource.Cast<object>().Single();
		Check((Guid)target.GetType().GetProperty("Id")!.GetValue(target)! == destination, "The filter included the source or the wrong destination");
		choice.Choices.SelectedItem = target;
		await CaptureAsync(choice.Chooser, "copy-sheet-destination.png");
		((IButtonController)choice.Copy).SendClicked();
		await WaitAsync(() => actions.IsEnabled && session.GetSongFiles(destination).Count == 2);
		SongFileCatalogItem added = session.GetSongFiles(destination).Single(sheet => sheet.Id != existingDefault);
		Check(!added.IsDefault && session.GetSongFiles(source).Single(sheet => sheet.IsDefault).Id == file.Id,
			"Copy changed the default or removed the original");

		var status = sheets.FindByName<Label>("status");
		string copied = await File.ReadAllTextAsync(Path.Combine(session.DirectoryPath!, "database.json"));
		Check(status.Text.StartsWith("Copied ", StringComparison.Ordinal), "The copy result was not shown");
		((IButtonController)reveal).SendClicked();
		await WaitAsync(() => actions.IsEnabled);
		Check(status.Text.StartsWith("Copied ", StringComparison.Ordinal), $"File Explorer failed: {status.Text}");
		Check(await File.ReadAllTextAsync(Path.Combine(session.DirectoryPath!, "database.json")) == copied, "File Explorer changed the book");
		Program.Trace("Revealed sheet: " + Path.Combine(session.DirectoryPath!, file.Name));
		ClickScreenAction(sheets, "Back");
		Check(await sheets.Completion, "Copy did not report a changed book");
	}

	private static async Task VerifyInstrumentSettingsAsync(MainPage page, BookSession session, Guid list, Guid song)
	{
		Program.Trace("Verify instrument defaults and the setlist entry scope");
		Guid bass = await session.Instruments.SaveProfileAsync(null, "Bass Guitar", session.DeviceId);
		Guid piano = await session.Instruments.SaveProfileAsync(null, "Piano", session.DeviceId);

		async Task<SongInstrumentSettingsPage> SongEditorAsync()
		{
			await WaitAsync(() => page.Navigation.NavigationStack.Last() is SongInstrumentSettingsPage
				{ Handler.PlatformView: NativeElement { IsLoaded: true } });
			return (SongInstrumentSettingsPage)page.Navigation.NavigationStack.Last();
		}

		static T Control<T>(ContentPage editor, string field)
			=> (T)editor.GetType().GetField(field, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(editor)!;

		async Task SaveAsync(ContentPage editor, Task<bool> completion, bool fromOptions = false)
		{
			var header = (ScreenHeader)((Grid)editor.Content).Children[0];
			((IButtonController)header.Actions.OfType<FluentIconButton>().Single(button => button.Description == "Save")).SendClicked();
			await WaitAsync(() => completion.IsCompleted);
			if (fromOptions)
			{
				await CloseOptionsMenuAsync(page);
			}
			await WaitAsync(() => !Busy(page));
			Check(await completion, "Instrument settings did not save");
		}

		static void SelectAssigned(Picker picker, string name)
		{
			picker.SelectedItem = picker.ItemsSource.Cast<InstrumentProfileInfo>().Single(profile => profile.Name == name);
		}

		async Task<InstrumentSettingsPage> BookEditorAsync()
		{
			ContentPage performanceOptions = await OpenOptionsMenuAsync(page);
			ClickOption(performanceOptions, "Instruments");
			await WaitAsync(() => page.Navigation.NavigationStack.Last() is InstrumentSettingsPage
				{ Handler.PlatformView: NativeElement { IsLoaded: true } });
			var settings = (InstrumentSettingsPage)page.Navigation.NavigationStack.Last();
			Control<Picker>(settings, "profiles").SelectedItem = "Bass Guitar";
			return settings;
		}

		InstrumentSettingsPage editor = await BookEditorAsync();
		var mode = Control<Picker>(editor, "defaultCapo");
		Check(mode.SelectedIndex == (int)InstrumentCapoMode.Up, "Bass did not start with its inherited raise default");
		Check(Control<Label>(editor, "profileHeading").Text == "New song assignments for Bass Guitar"
			&& !ReferenceEquals(mode.Parent, Control<Picker>(editor, "bookDefault").Parent),
			"Instrument defaults did not form a separate group for the selected profile");
		await CaptureAsync(editor, "book-instrument-capo-default.png");
		Control<Picker>(editor, "profiles").SelectedItem = "Piano";
		Check(mode.SelectedIndex == (int)InstrumentCapoMode.Up
			&& session.Instruments.GetNewAssignmentOptions(song, piano) is
				{ CapoFret: null, TransposeSemitones: 0, CapoBehavior: CapoBehavior.RaiseShownChords },
			"Piano did not start with its inherited raise default");
		await CaptureAsync(editor, "book-instrument-piano-capo-default.png");
		Control<Picker>(editor, "profiles").SelectedItem = "Bass Guitar";
		mode.SelectedIndex = (int)InstrumentCapoMode.ConcertPitch;
		Check(Control<Label>(editor, "capoHelp").Text.Contains("saves a fixed transpose", StringComparison.Ordinal),
			"The capo-free preset did not explain its saved transpose");
		await SaveAsync(editor, editor.Completion, fromOptions: true);
		Check(session.Instruments.GetNewAssignmentOptions(song, bass).CapoFret == 0, "Explicit capo-free default did not apply");

		editor = await BookEditorAsync();
		Control<Picker>(editor, "defaultCapo").SelectedIndex = (int)InstrumentCapoMode.Up;
		await SaveAsync(editor, editor.Completion, fromOptions: true);
		Check(session.Instruments.GetNewAssignmentOptions(song, bass) is { CapoFret: null, CapoBehavior: CapoBehavior.RaiseShownChords },
			"Profile capo default did not apply to new song settings");

		Guid entryId = session.Database!.Setlists.Single(item => item.Id == list).Entries[0].Id;
		SetlistEntrySettings original = session.GetSetlistEntrySettings(list, entryId);
		await session.SaveSetlistEntrySettingsAsync(original, null, 2, null);
		Call(page, "ShowManagementTab", true, false);
		Call(page, "OpenSetlist", list);
		var entries = page.FindByName<CollectionView>("SetlistEntries");
		var first = ((IEnumerable<SetlistEntryRow>)entries.ItemsSource).First();
		entries.SelectedItem = first;
		await WaitAsync(() => page.FindByName<Grid>("PerformanceSurface").IsVisible && (bool)Field(page, "viewerReady")!);
		await WaitAsync(() => !Busy(page));
		var surface = page.FindByName<Grid>("PerformanceSurface");
		var performanceHeader = page.FindByName<ScreenHeader>("PerformanceHeader");
		((IButtonController)performanceHeader.Children.OfType<FluentIconButton>().Single()).SendClicked();
		await WaitAsync(() => !surface.IsVisible);
		ContentPage menu = await OpenOptionsMenuAsync(page);
		ClickOption(menu, "Resume Last Performance");
		await WaitAsync(() => ReferenceEquals(page.Navigation.NavigationStack.Last(), page) && !Busy(page)
			&& surface.IsVisible && (bool)Field(page, "viewerReady")!);
		Check(Field(page, "performanceSetlistId") is Guid resumedList && resumedList == list,
			"Resume Last Performance did not return to the saved setlist");
		Program.Trace("Resume Last Performance reopened the saved setlist from Options");
		var instrument = page.FindByName<InstrumentSelector>("QuickInstrument");
		void OpenInstrumentMenu() =>
			((FluentIconSplitButton)instrument.Content).MenuItems.Single(item => item.Text == "Instrument Settings").Invoke();
		OpenInstrumentMenu();
		SongInstrumentSettingsPage songEditor = await SongEditorAsync();
		Control<Picker>(songEditor, "entryInstrument").SelectedItem = "Bass Guitar";
		((IButtonController)Control<Button>(songEditor, "clearTranspose")).SendClicked();
		Check(session.GetSetlistEntrySettings(list, first.EntryId).TransposeSemitones == 2, "Entry edit committed before Save");
		await CaptureAsync(songEditor, "instrument-for-setlist-entry.png");
		await SaveAsync(songEditor, songEditor.Completion);
		Check(instrument.SelectedId == bass && session.GetSetlistEntrySettings(list, first.EntryId).InstrumentProfileId == bass,
			"Saving from the instrument menu did not switch the current entry");
		Check(session.GetSetlistEntrySettings(list, first.EntryId).TransposeSemitones is null, "Entry transpose stayed set after clearing it");
		Check(session.Instruments.GetAssignedProfiles(song).All(profile => profile.Id != bass)
			&& session.Database!.Setlists.Single().Entries.Skip(1).All(entry => entry.InstrumentProfileId is null),
			"An entry-only instrument changed the song or another entry");

		OpenInstrumentMenu();
		songEditor = await SongEditorAsync();
		var assigned = Control<Picker>(songEditor, "instrument");
		Check(assigned.ItemsSource.Cast<InstrumentProfileInfo>().Select(profile => profile.Name).SequenceEqual(["Acoustic Guitar", "Electric Guitar"]),
			"Song editor exposed an unassigned profile");
		var header = (ScreenHeader)((Grid)songEditor.Content).Children[0];
		Check(header.Actions.OfType<FluentIconButton>().Select(button => button.Description).SequenceEqual(["Save"]),
			"Song screen exposed book-profile commands");
		((IButtonController)Control<Button>(songEditor, "add")).SendClicked();
		await ChooseAsync(page, "1. Bass Guitar", songEditor);
		await WaitAsync(() => assigned.SelectedItem is InstrumentProfileInfo profile && profile.Id == bass);
		var transpose = Control<Entry>(songEditor, "transpose");
		Check(Control<Label>(songEditor, "settingsHeading").Text == "Settings for Bass Guitar"
			&& string.IsNullOrEmpty(Control<Entry>(songEditor, "capo").Text) && transpose.Text == "0"
			&& Control<Picker>(songEditor, "behavior").SelectedIndex == (int)CapoBehavior.RaiseShownChords,
			"Adding Bass Guitar did not show its own inherited capo settings");
		transpose.Text = "5";
		SelectAssigned(assigned, "Acoustic Guitar");
		Check(Control<Label>(songEditor, "settingsHeading").Text == "Settings for Acoustic Guitar",
			"The instrument settings group did not follow the picker");
		SelectAssigned(assigned, "Bass Guitar");
		Check(transpose.Text == "5", "Switching assigned instruments lost draft settings");
		SelectAssigned(assigned, "Electric Guitar");
		((IButtonController)Control<Button>(songEditor, "remove")).SendClicked();
		Check(session.Instruments.GetAssignedProfiles(song).All(profile => profile.Id != bass)
			&& session.Instruments.GetAssignedProfiles(song).Count == 2, "Assignment edit committed before Save");
		await SaveAsync(songEditor, songEditor.Completion);
		Check(session.Instruments.GetAssignedProfiles(song).Select(profile => profile.Name).SequenceEqual(["Acoustic Guitar", "Bass Guitar"])
			&& session.Instruments.GetSongSettings(song, bass).Options.TransposeSemitones == 5
			&& session.Instruments.GetProfiles().Any(profile => profile.Name == "Electric Guitar"), "Saving song assignments changed the book profiles or lost a draft");

		OpenInstrumentMenu();
		songEditor = await SongEditorAsync();
		SelectAssigned(Control<Picker>(songEditor, "instrument"), "Bass Guitar");
		((IButtonController)Control<Button>(songEditor, "reset")).SendClicked();
		Check(Control<Entry>(songEditor, "transpose").Text == "0" && session.Instruments.GetSongSettings(song, bass).Options.TransposeSemitones == 5,
			"Reset failed to stage the selected instrument's defaults");
		header = (ScreenHeader)((Grid)songEditor.Content).Children[0];
		((IButtonController)header.Children.OfType<FluentIconButton>().Single()).SendClicked();
		await ChooseAsync(page, "Discard Changes", songEditor);
		Check(!await songEditor.Completion && session.Instruments.GetSongSettings(song, bass).Options.TransposeSemitones == 5,
			"Discard applied a staged reset");
		Program.Trace("Capo defaults, isolated entry settings, and staged assignment changes passed");
	}

	private static async Task VerifyOneDriveToolbarAsync(MainPage page, FileSystemBookStore store, BookLocation location)
	{
		string before = await store.ReadDatabaseJsonAsync(location);
		var import = page.FindByName<FluentIconButton>("ImportButton");
		var options = page.FindByName<FluentIconButton>("OptionsButton");
		var oneDrive = page.FindByName<FluentIconButton>("OneDriveButton");
		await WaitAsync(() => oneDrive.IsEnabled && oneDrive.Width > 0);
		Check(import.X < options.X && options.X < oneDrive.X, "Expected Import, Options, then OneDrive on the main toolbar");
		Check(oneDrive is { Icon: "CloudSync", Description: "OneDrive",
			Handler.PlatformView: Microsoft.UI.Xaml.Controls.Button { Content: Microsoft.UI.Xaml.Controls.PathIcon } },
			"OneDrive did not render the Fluent Cloud Sync icon");
		await CaptureAsync(page, "onedrive-main-toolbar.png");
		Click(page, "OneDriveButton");
		await WaitAsync(() => page.Navigation.NavigationStack.Last() is CloudSyncPage
			{ Title: "OneDrive", Handler.PlatformView: NativeElement { IsLoaded: true } });
		Check(ReferenceEquals(page.Navigation.NavigationStack[^2], page) && !oneDrive.IsEnabled,
			"OneDrive did not open directly from the main toolbar under the book operation guard");
		var sync = (CloudSyncPage)page.Navigation.NavigationStack.Last();
		var syncHeader = (ScreenHeader)((Grid)sync.Content).Children[0];
		var back = syncHeader.Children.OfType<FluentIconButton>().Single(button => button.Description == "Back");
		await WaitAsync(() => back.IsEnabled
			&& syncHeader.Actions.OfType<FluentIconButton>().Any(button => button.Description == "Sync Now" && button.IsEnabled));
		((IButtonController)back).SendClicked();
		await WaitAsync(() => ReferenceEquals(page.Navigation.NavigationStack.Last(), page) && oneDrive.IsEnabled);
		Check(page.FindByName<Grid>("SongSurface").IsVisible, "Back from OneDrive did not return to the song list");
		Check(await store.ReadDatabaseJsonAsync(location) == before, "Opening the OneDrive page changed the disposable book");
		Program.Trace("OneDrive opened from the main toolbar and Back returned directly to the song list");
	}

	private static async Task VerifyOptionsGroupsAsync(
		MainPage page, BookSession session, BookApplicationSession app, FileSystemBookStore store, BookLocation location)
	{
		Program.Trace("Verify the flat Options page and App and Editor settings");
		string before = await store.ReadDatabaseJsonAsync(location);
		ContentPage menu = await OpenOptionsMenuAsync(page);
		Check(OptionsBody(menu).Children.OfType<Label>().Where(label => SemanticProperties.GetHeadingLevel(label) != SemanticHeadingLevel.None)
			.Select(label => label.Text).SequenceEqual(new[]
			{
				"Display and Editing", "Performance", "Book Defaults", "Controls", "Book and Files", "Current Book", "Windows",
			}), "The main Options page omitted an expected section");
		await CaptureAsync(menu, "options-main.png");
		ClickOption(menu, "Rename Book");
		await ChooseAsync(page, "Cancel", menu);
		await WaitAsync(() => OptionsBody(menu).IsEnabled);
		ClickOption(menu, "Backup and Restore");
		await WaitAsync(() => page.Navigation.NavigationStack.Last() is BookBackupPage
			{ Handler.PlatformView: NativeElement { IsLoaded: true } });
		ClickScreenAction((ContentPage)page.Navigation.NavigationStack.Last(), "Back");
		await CloseOptionsMenuAsync(page);
		Check(await store.ReadDatabaseJsonAsync(location) == before, "Opening and closing book options changed the book");

		ContentPage display = await OpenAppEditorOptionsAsync(page);
		var form = OptionsBody(display);
		Check(!form.Children.OfType<FlexLayout>().Any(), "App and Editor exposed links to other settings pages");
		Picker theme = form.Children.OfType<Grid>().SelectMany(row => row.Children).OfType<Picker>().Single();
		Check(theme.ItemsSource.Cast<string>().SequenceEqual(new[] { "System", "Light", "Dark" }),
			"App appearance is not editable in the Display and Editing group");
		CheckBox editor = form.Children.OfType<Grid>().SelectMany(row => row.Children).OfType<CheckBox>().Single();
		bool original = editor.IsChecked;
		editor.IsChecked = !original;
		int originalTheme = theme.SelectedIndex;
		theme.SelectedIndex = originalTheme == 1 ? 2 : 1;
		await CaptureAsync(display, "options-app-and-editor.png");
		Check(await store.ReadDatabaseJsonAsync(location) == before, "Editing inline options saved before Save");
		ClickScreenAction(display, "Back");
		await ChooseAsync(page, "Discard Changes", display);
		await CloseOptionsMenuAsync(page);
		Check(await store.ReadDatabaseJsonAsync(location) == before, "Discard committed an editor draft");

		menu = await OpenOptionsMenuAsync(page);
		ClickOption(menu, "Display Settings");
		await WaitAsync(() => page.Navigation.NavigationStack.Last() is DisplaySettingsPage
			{ Handler.PlatformView: NativeElement { IsLoaded: true } });
		var child = (DisplaySettingsPage)page.Navigation.NavigationStack.Last();
		var previousProfile = session.Database!.BookSettings.DefaultDisplayProfile;
		var bookForm = typeof(DisplaySettingsPage).GetField("portable", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(child)!;
		var size = (Entry)bookForm.GetType().GetField("size", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(bookForm)!;
		size.Text = "27";
		ClickScreenAction(child, "Save");
		await WaitAsync(() => child.Completion.IsCompleted && ReferenceEquals(page.Navigation.NavigationStack.Last(), menu)
			&& OptionsBody(menu).IsEnabled);
		Check(await child.Completion, "Chart display settings did not save");

		ClickOption(menu, "App and Editor");
		await WaitAsync(() => page.Navigation.NavigationStack.Last() is ContentPage
			{ Title: "App and Editor", Handler.PlatformView: NativeElement { IsLoaded: true } });
		display = (ContentPage)page.Navigation.NavigationStack.Last();
		editor = OptionsBody(display).Children.OfType<Grid>().SelectMany(row => row.Children).OfType<CheckBox>().Single();
		Check(editor.IsChecked == original, "Reopening App and Editor lost the book setting");
		editor.IsChecked = !original;
		ClickScreenAction(display, "Save");
		await CloseOptionsMenuAsync(page);
		Check(session.Database.BookSettings.UseLongChordProDirectiveNames == !original
			&& session.Database.BookSettings.DefaultDisplayProfile.FontSize == 27,
			"Saving the parent editor draft did not preserve the changed chart defaults");
		await app.SaveEditorDirectiveNamesAsync(session.Database.Id, !original, original, session.DeviceId);
		await app.SaveDisplaySettingsAsync(null, previousProfile, session.DeviceId);
		Program.Trace("Direct Options actions, child return, App and Editor discard, and independent Saves passed");
	}

	private static async Task VerifySongColumnsAsync(
		MainPage page, BookSession session, FileSystemBookStore store, BookLocation location, Guid setlist)
	{
		Program.Trace("Verify filtered song columns and saved column preferences");
		CatalogGrid header = page.FindByName<CatalogGrid>("SongHeader");
		SearchBar search = page.FindByName<SearchBar>("SongSearch");
		await WaitAsync(() => (header.Fields & CatalogColumn.Instruments) != 0);
		Check((header.Fields & (CatalogColumn.Album | CatalogColumn.Duration)) == 0, "Optional columns were visible at their defaults");
		var root = (NativeElement)page.Handler!.PlatformView!;
		await WaitAsync(() => Descendants(root).OfType<Microsoft.UI.Xaml.Controls.TextBlock>()
			.Any(text => text.Text == "Acoustic Guitar, Electric Guitar" && text.ActualWidth > 0));
		page.Window.Width = 480;
		await WaitAsync(() => (header.Fields & CatalogColumn.Compact) != 0
			&& header.Children.OfType<CatalogCell>().Any(cell => cell.Text == "Instruments" && !cell.IsVisible));
		await WaitAsync(() => Descendants(root).OfType<Microsoft.UI.Xaml.Controls.TextBlock>()
			.Any(text => text.Text == "Acoustic Guitar, Electric Guitar" && text.ActualWidth > 0));
		page.Window.Width = 1100;
		await WaitAsync(() => (header.Fields & CatalogColumn.Compact) == 0);
		search.Text = "Alpha";
		await WaitAsync(() => header.IsVisible && (header.Fields & CatalogColumn.Instruments) == 0);
		search.Text = "Zulu";
		await WaitAsync(() => (header.Fields & CatalogColumn.Instruments) != 0);
		await WaitAsync(() => Descendants(root).OfType<Microsoft.UI.Xaml.Controls.TextBlock>()
			.Any(text => text.Text == "Acoustic Guitar, Electric Guitar" && text.ActualWidth > 0));
		search.Text = string.Empty;

		string before = await store.ReadDatabaseJsonAsync(location);
		string key = "ChordBook.SongColumnLayout." + session.DeviceId.ToString("D");
		string legacyKey = "ChordBook.SongColumns." + session.DeviceId.ToString("D");

		async Task<ContentPage> OpenColumnsAsync(bool useMenu)
		{
			if (useMenu)
			{
				ContentPage options = await OpenOptionsMenuAsync(page);
				ClickOption(options, "Song Columns");
			}
			else
			{
				Call(page, "ManageSongColumnsAsync", page);
			}
			await WaitAsync(() => page.Navigation.NavigationStack.Last().GetType().Name == "SongColumnsPage"
				&& page.Navigation.NavigationStack.Last().Handler?.PlatformView is NativeElement { IsLoaded: true });
			return (ContentPage)page.Navigation.NavigationStack.Last();
		}

		static void ClickColumnAction(ContentPage settings, string caption)
		{
			var header = (ScreenHeader)((Grid)settings.Content).Children[0];
			var button = caption == "Back" ? header.Children.OfType<FluentIconButton>().Single()
				: header.Actions.OfType<FluentIconButton>().Single(action => action.Description == caption);
			((IButtonController)button).SendClicked();
		}

		static Grid FindColumnRow(ContentPage settings, string heading)
		{
			var scroll = (ScrollView)((Grid)settings.Content).Children[1];
			var fields = ((VerticalStackLayout)scroll.Content).Children.OfType<Grid>().Single();
			return fields.Children.OfType<Grid>().Single(row => row.Children.OfType<Picker>()
				.Any(picker => SemanticProperties.GetDescription(picker) == heading));
		}

		static Picker FindPicker(ContentPage settings, string heading)
			=> FindColumnRow(settings, heading).Children.OfType<Picker>().Single();

		static FluentIconButton FindMoveButton(ContentPage settings, string heading, string direction)
			=> FindColumnRow(settings, heading).Children.OfType<FluentIconButton>()
				.Single(button => button.Description == $"Move {heading} {direction}");

		static int HeaderPosition(CatalogGrid grid, CatalogColumn field)
			=> grid.Children.OfType<CatalogCell>().SingleOrDefault(cell => CatalogGrid.GetField(cell) == field && cell.IsVisible)
				is CatalogCell found ? Grid.GetColumn((BindableObject)found) : -1;

		using SilentMetronome metronome = new();
		try
		{
			Preferences.Default.Set(legacyKey, ((long)CatalogColumn.Instruments << 32) | (uint)CatalogColumn.Genre);
			MainPage legacyPage = new(session, new NoPicker(), metronome);
			object legacySettings = Field(legacyPage, "songColumns")!;
			MethodInfo getMode = legacySettings.GetType().GetMethod("GetMode", BindingFlags.Instance | BindingFlags.NonPublic)!;
			Check(getMode.Invoke(legacySettings, [CatalogColumn.Genre])!.ToString() == "Always"
				&& getMode.Invoke(legacySettings, [CatalogColumn.Instruments])!.ToString() == "IfPopulated",
				"Existing column visibility settings were not carried forward");

			ContentPage settings = await OpenColumnsAsync(useMenu: true);
			Check(FindPicker(settings, "Instruments").SelectedIndex == 1 && FindPicker(settings, "Album").SelectedIndex == 2,
				"Song Columns defaults should be If Populated for Instruments and Never for Album");
			Check(!FindMoveButton(settings, "Artist", "Up").IsEnabled && !FindMoveButton(settings, "Sort Artist", "Down").IsEnabled,
				"The first and last column could be moved past the ends");
			FindPicker(settings, "Album").SelectedIndex = 0;
			FindPicker(settings, "Tags").SelectedIndex = 0;
			FindPicker(settings, "Duration").SelectedIndex = 1;
			FindPicker(settings, "Capo").SelectedIndex = 2;

			FluentIconButton up = FindMoveButton(settings, "Instruments", "Up");
			int startingRow = Grid.GetRow((BindableObject)FindColumnRow(settings, "Instruments"));
			for (int move = 0; move < startingRow; move++)
			{
				((IButtonController)up).SendClicked();
			}

			Check(!up.IsEnabled && Grid.GetRow((BindableObject)FindColumnRow(settings, "Instruments")) == 0,
				"Moving Instruments did not reorder the settings form");
			await CaptureAsync(settings, "song-column-order-settings.png");
			ClickColumnAction(settings, "Save");
			await CloseOptionsMenuAsync(page);
			await WaitAsync(() => !Busy(page) && HeaderPosition(header, CatalogColumn.Instruments) == 1
				&& HeaderPosition(header, CatalogColumn.Album) > 1 && HeaderPosition(header, CatalogColumn.Duration) > 1
				&& HeaderPosition(header, CatalogColumn.Capo) == -1);
			Check(HeaderPosition(header, CatalogColumn.None) == 0, "Title moved away from the first column");
			Check(header.Children.OfType<CatalogCell>().Any(cell => cell.Text == "Album" && cell.IsVisible),
				"Always did not show the empty Album column");
			await WaitAsync(() => Descendants(root).OfType<Microsoft.UI.Xaml.Controls.TextBlock>()
				.Any(text => text.Text == "3:08" && text.ActualWidth > 0));
			search.Text = "Zulu";
			await WaitAsync(() => page.FindByName<Label>("Status").Text.StartsWith("Showing 1 of"));
			page.Window.Width = 480;
			await WaitAsync(() => (header.Fields & CatalogColumn.Compact) != 0);
			double RowY(string text) => Descendants(root).OfType<Microsoft.UI.Xaml.Controls.TextBlock>()
				.FirstOrDefault(cell => cell.Text == text && cell.ActualHeight > 0)?.TransformToVisual(null).TransformPoint(new(0, 0)).Y
				?? double.PositiveInfinity;
			await WaitAsync(() => RowY("Zulu") < RowY("Acoustic Guitar, Electric Guitar")
				&& RowY("Acoustic Guitar, Electric Guitar") < RowY("Synthetic Artist"));
			page.Window.Width = 1100;
			await WaitAsync(() => (header.Fields & CatalogColumn.Compact) == 0);
			search.Text = "Alpha";
			await WaitAsync(() => (header.Fields & CatalogColumn.Duration) == 0 && (header.Fields & CatalogColumn.Album) != 0);
			page.Window.Width = 480;
			await WaitAsync(() => (header.Fields & CatalogColumn.Compact) != 0
				&& header.Children.OfType<CatalogCell>().Any(cell => cell.Text == "Tags" && cell.IsVisible));
			page.Window.Width = 1100;
			await WaitAsync(() => (header.Fields & CatalogColumn.Compact) == 0);
			search.Text = string.Empty;

			Call(page, "ShowManagementTab", true, false);
			Call(page, "OpenSetlist", setlist);
			var entryHeader = page.FindByName<CatalogGrid>("EntrySongHeader");
			await WaitAsync(() => HeaderPosition(entryHeader, CatalogColumn.Instruments) == 1
				&& HeaderPosition(entryHeader, CatalogColumn.Album) > 1 && HeaderPosition(entryHeader, CatalogColumn.Duration) > 1);
			Call(page, "ShowSetlistOverview");
			Call(page, "ShowManagementTab", false, false);
			MainPage reopened = new(session, new NoPicker(), metronome);
			object currentSettings = Field(page, "songColumns")!;
			MethodInfo matches = currentSettings.GetType().GetMethod("Matches", BindingFlags.Instance | BindingFlags.NonPublic)!;
			Check((bool)matches.Invoke(currentSettings, [Field(reopened, "songColumns")])!, "Column settings did not reload");

			FieldInfo measurementField = typeof(CatalogGrid).GetField("measurement", BindingFlags.Instance | BindingFlags.NonPublic)!;
			object? songMeasurement = measurementField.GetValue(header);
			object? setlistMeasurement = measurementField.GetValue(entryHeader);
			settings = await OpenColumnsAsync(useMenu: false);
			((IButtonController)FindMoveButton(settings, "Instruments", "Down")).SendClicked();
			ClickColumnAction(settings, "Save");
			await WaitAsync(() => HeaderPosition(header, CatalogColumn.Artist) == 1 && HeaderPosition(header, CatalogColumn.Instruments) == 2);
			Check(ReferenceEquals(songMeasurement, measurementField.GetValue(header))
				&& ReferenceEquals(setlistMeasurement, measurementField.GetValue(entryHeader)), "A column move remeasured the lists");

			settings = await OpenColumnsAsync(useMenu: false);
			((IButtonController)FindMoveButton(settings, "Instruments", "Up")).SendClicked();
			ClickColumnAction(settings, "Back");
			await ChooseAsync(page, "Discard Changes", settings);
			await WaitAsync(() => ReferenceEquals(page.Navigation.NavigationStack.Last(), page));
			Check(HeaderPosition(header, CatalogColumn.Instruments) == 2, "Discard applied an unsaved column move");

			settings = await OpenColumnsAsync(useMenu: false);
			ClickColumnAction(settings, "Reset to Default Columns");
			ClickColumnAction(settings, "Save");
			await WaitAsync(() => ReferenceEquals(page.Navigation.NavigationStack.Last(), page)
				&& HeaderPosition(header, CatalogColumn.Artist) == 1 && HeaderPosition(header, CatalogColumn.Instruments) > 2
				&& HeaderPosition(header, CatalogColumn.Album) == -1 && HeaderPosition(header, CatalogColumn.Capo) > 0);
			Check(await store.ReadDatabaseJsonAsync(location) == before, "Display of song columns wrote book metadata");
			Program.Trace("Song column order, per-view visibility, setlist layout, reset, discard and local settings verified");
		}
		finally
		{
			Preferences.Default.Remove(key);
			Preferences.Default.Remove(legacyKey);
		}
	}

	private static async Task VerifyDeviceDisplayAsync(
		MainPage page, BookSession session, BookApplicationSession app, FileSystemBookStore store, BookLocation location, Guid song)
	{
		Program.Trace("Verify book and song display scopes");
		string directory = store.GetDirectory(location);
		string catalogPath = Path.Combine(directory, "database.json");
		string sheetPath = Path.Combine(directory, session.Database!.SongFiles.Single(file => file.SongId == song).RelativePath);
		Guid otherSong = session.Database.Songs.Single(item => item.Id != song).Id;
		byte[] originalSheet = File.ReadAllBytes(sheetPath);
		string key = "ChordBook.DeviceSettings." + session.DeviceId.ToString("D");
		string songKey = $"{key}.{session.Database.Id:N}.{song:N}";

		bool displayOpenedFromOptions = false;
		async Task<DisplaySettingsPage> OpenDisplayAsync(bool forSong)
		{
			if (forSong)
			{
				Call(page, "ManageSongAsync", song, "Display Settings");
			}
			else
			{
				ContentPage options = await OpenOptionsMenuAsync(page);
				displayOpenedFromOptions = true;
				ClickOption(options, "Display Settings");
			}

			await WaitAsync(() => page.Navigation.NavigationStack.Last() is DisplaySettingsPage
				{ Handler.PlatformView: NativeElement { IsLoaded: true } });
			return (DisplaySettingsPage)page.Navigation.NavigationStack.Last();
		}

		static T FieldValue<T>(object owner, string name)
			=> (T)owner.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(owner)!;

		static T Control<T>(DisplaySettingsPage display, bool local, string name)
			=> FieldValue<T>(FieldValue<VerticalStackLayout>(display, local ? "local" : "portable"), name);

		static void ClickAction(DisplaySettingsPage display, string caption)
		{
			var header = (ScreenHeader)((Grid)display.Content).Children[0];
			var button = caption == "Back" ? header.Children.OfType<FluentIconButton>().Single()
				: header.Actions.OfType<FluentIconButton>().Single(action => action.Description == caption);
			((IButtonController)button).SendClicked();
		}

		async Task SaveAsync(DisplaySettingsPage display)
		{
			ClickAction(display, "Save");
			await WaitAsync(() => display.Completion.IsCompleted);
			Check(await display.Completion, "Display settings did not save");
			if (displayOpenedFromOptions)
			{
				await CloseOptionsMenuAsync(page);
				displayOpenedFromOptions = false;
			}
			await WaitAsync(() => !Busy(page));
		}

		try
		{
			byte[] before = File.ReadAllBytes(catalogPath);
			DisplaySettingsPage display = await OpenDisplayAsync(forSong: false);
			var bookScope = FieldValue<RadioButton>(display, "bookScope");
			var deviceScope = FieldValue<RadioButton>(display, "deviceScope");
			Check(bookScope.IsChecked && Equals(bookScope.Content, "Book Defaults"), "Display Settings did not open at Book Defaults");
			Control<Entry>(display, false, "size").Text = "20";
			deviceScope.IsChecked = true;
			var localSize = Control<Entry>(display, true, "size");
			var localFont = Control<Picker>(display, true, "font");
			Check(localSize.Text == string.Empty && Equals(localFont.SelectedItem, "Inherit"), "Device values did not start inherited");
			localSize.Text = "128";
			ClickAction(display, "Save");
			Check(FieldValue<Label>(display, "status").IsVisible && !display.Completion.IsCompleted && !Preferences.Default.ContainsKey(key)
				&& File.ReadAllBytes(catalogPath).SequenceEqual(before), "A save with invalid device settings committed a draft");
			localSize.Text = "32";
			localFont.SelectedItem = "Monospace";
			Control<Picker>(display, true, "notation").SelectedItem = "Roman";
			bookScope.IsChecked = true;
			Check(!deviceScope.IsChecked && Control<Entry>(display, false, "size").IsVisible
				&& Control<Entry>(display, false, "size").Text == "20", "Radio selection did not restore the book draft");
			await SaveAsync(display);
			Check(session.Database.BookSettings.DefaultDisplayProfile.FontSize == 20, "Book and device changes did not save together");
			string globalPreference = Preferences.Default.Get(key, string.Empty);
			Check(globalPreference.Contains("\"FontSize\":32") && globalPreference.Contains("\"FontFamily\":\"Monospace\"")
				&& !globalPreference.Contains("Theme") && !globalPreference.Contains("Columns"), "Device values were not sparse");

			display = await OpenDisplayAsync(forSong: true);
			bookScope = FieldValue<RadioButton>(display, "bookScope");
			deviceScope = FieldValue<RadioButton>(display, "deviceScope");
			Check(bookScope.IsChecked && Equals(bookScope.Content, "Song in This Book"), "Song display did not open at the portable scope");
			Check(Control<Entry>(display, false, "size").Text == string.Empty
				&& Equals(Control<Picker>(display, false, "font").SelectedItem, "Inherit"), "Song book-level values did not start inherited");
			Control<Entry>(display, false, "size").Text = "26";
			Control<Picker>(display, false, "font").SelectedItem = "Serif";
			deviceScope.IsChecked = true;
			Check(Control<Entry>(display, true, "size").Text == string.Empty && Equals(deviceScope.Content, "Song on This Device") && !bookScope.IsChecked,
				"Song device values did not start inherited");
			Control<Entry>(display, true, "size").Text = "34";
			Control<Picker>(display, true, "font").SelectedItem = "Default";
			Control<Picker>(display, true, "columns").SelectedItem = "2";
			var preview = FieldValue<WebView>(display, "preview");
			await WaitAsync(() => (preview.Handler?.PlatformView as Microsoft.UI.Xaml.Controls.WebView2)?.CoreWebView2 is not null);
			var browser = (Microsoft.UI.Xaml.Controls.WebView2)preview.Handler!.PlatformView!;
			await NativeSongBrowserSmoke.WaitForScriptAsync(browser,
				"document.body?.innerText.includes('Sample')"
				+ " && Array.from(document.querySelectorAll('style')).some(s => s.textContent.includes('font-size: 34px'))", "true");
			await CaptureAsync(display, "song-display-on-this-device.png");
			await SaveAsync(display);

			string monospaceStyle = ".chord-sheet {" + Environment.NewLine + "\tfont-family: var(--monospace-font-family);";
			string chart = (await session.GetPresentationAsync(song)).Html!;
			Check(chart.Contains("font-size: 34px") && chart.Contains(">II</span>") && chart.Contains("--maximum-columns:2")
				&& !chart.Contains("font-family: serif;") && !chart.Contains(monospaceStyle),
				"Song device choices did not win independently over lower scopes");
			string otherChart = (await session.GetPresentationAsync(otherSong)).Html!;
			Check(otherChart.Contains("font-size: 32px") && otherChart.Contains(monospaceStyle),
				"Song-specific choices changed a different song");
			string songPreference = Preferences.Default.Get(songKey, string.Empty);
			Check(songPreference.Contains("\"FontFamily\":\"Default\"") && songPreference.Contains("\"AutoColumns\":false"),
				"The song preference lost explicit Default or fixed columns");

			using BookSession reopened = new(app, session.DeviceId);
			using BookSession otherDevice = new(app, Guid.NewGuid());
			Check((await reopened.GetPresentationAsync(song)).Html == chart, "Song device settings did not persist across sessions");
			string portableChart = (await otherDevice.GetPresentationAsync(song)).Html!;
			Check(portableChart.Contains("font-size: 26px") && portableChart.Contains("font-family: serif;") && portableChart.Contains(">Bb</span>"),
				"The second device did not inherit the portable song profile");

			SongEditorPage editor = new(await session.GetSongEditAsync(song), session);
			NavigationPage.SetHasNavigationBar(editor, false);
			await page.Navigation.PushAsync(editor);
			editor.FindByName<FluentIconToggle>("showPreview").IsChecked = true;
			await WaitAsync(() => (editor.FindByName<WebView>("preview").Source as HtmlWebViewSource)?.Html.Contains("font-size: 34px") == true);
			await page.Navigation.PopAsync();

			before = File.ReadAllBytes(catalogPath);
			DateTime writeTime = File.GetLastWriteTimeUtc(catalogPath);
			string portable = session.SettingsTransfer.Export();
			display = await OpenDisplayAsync(forSong: true);
			FieldValue<RadioButton>(display, "deviceScope").IsChecked = true;
			Control<Entry>(display, true, "size").Text = "36";
			ClickAction(display, "Back");
			await ChooseAsync(page, "Discard Changes", display);
			Check(!await display.Completion && Preferences.Default.Get(songKey, string.Empty) == songPreference, "Discard changed the song-device scope");
			await WaitAsync(() => !Busy(page));

			SongRow row = session.SearchSongs(null, includeArchived: false).Single(item => item.Id == song);
			await (Task)Call(page, "ShowSongAsync", row, new[] { row }, 0, null, false, true, false, null)!;
			var performance = page.FindByName<Grid>("PerformanceSurface");
			var viewer = (Microsoft.UI.Xaml.Controls.WebView2)page.FindByName<WebView>("SongViewer").Handler!.PlatformView!;
			await NativeSongBrowserSmoke.WaitForScriptAsync(viewer,
				"document.querySelector('.chord-sheet') && getComputedStyle(document.querySelector('.chord-sheet')).fontSize === '34px'", "true");
			display = await OpenDisplayAsync(forSong: true);
			FieldValue<RadioButton>(display, "deviceScope").IsChecked = true;
			ClickAction(display, "Clear Overrides in This Scope");
			Check(Preferences.Default.ContainsKey(songKey), "Clear Overrides committed before Save");
			await SaveAsync(display);
			string inherited = (await session.GetPresentationAsync(song)).Html!;
			Check(inherited.Contains("font-size: 26px") && inherited.Contains("font-family: serif;") && !Preferences.Default.ContainsKey(songKey),
				"Clearing the song-device scope did not restore song-book settings");
			Check(File.ReadAllBytes(catalogPath).SequenceEqual(before) && File.GetLastWriteTimeUtc(catalogPath) == writeTime
				&& session.SettingsTransfer.Export() == portable, "Local scope edits changed portable data");
			await NativeSongBrowserSmoke.WaitForScriptAsync(viewer,
				"document.querySelector('.chord-sheet') && getComputedStyle(document.querySelector('.chord-sheet')).fontSize === '26px'", "true");
			Check(performance.IsVisible, "Saving song display settings did not return to its chart");
			var performanceHeader = page.FindByName<ScreenHeader>("PerformanceHeader");
			((IButtonController)performanceHeader.Children.OfType<FluentIconButton>().Single()).SendClicked();
			await WaitAsync(() => !performance.IsVisible);

			display = await OpenDisplayAsync(forSong: true);
			ClickAction(display, "Clear Overrides in This Scope");
			await SaveAsync(display);
			Check((await session.GetPresentationAsync(song)).Html!.Contains("font-size: 32px"), "Song did not fall back to general device settings");

			Check((await otherDevice.GetPresentationAsync(song)).Html!.Contains("font-size: 20px")
				&& File.ReadAllBytes(sheetPath).SequenceEqual(originalSheet), "Book defaults did not apply or a display edit changed source bytes");
			await app.SaveDisplaySettingsAsync(null, new(), session.DeviceId);
			Program.Trace("Display scopes passed for all four layers, fonts, editor preview, independent devices, discard, and resets");
		}
		finally
		{
			typeof(BookSession).GetMethod("SaveDeviceDisplayOverride", BindingFlags.Instance | BindingFlags.NonPublic)!
				.Invoke(session, new object?[] { null, new DisplayOverride() });
			Preferences.Default.Remove(songKey);
		}
	}

	private static async Task<ContentPage> OpenOptionsMenuAsync(MainPage page)
	{
		Click(page, "OptionsButton");
		await WaitAsync(() => page.Navigation.NavigationStack.Last() is ContentPage
			{ Title: "Options", Handler.PlatformView: NativeElement { IsLoaded: true } });
		var menu = (ContentPage)page.Navigation.NavigationStack.Last();
		Check(OptionButtons(menu).Select(button => button.Text).SequenceEqual(new[]
		{
			"Resume Last Performance", "Display Settings", "Song Columns", "App and Editor",
			"Instruments", "Metronome Defaults", "Keyboard and Pedals",
			"Rename Book", "Backup and Restore", "Review Folder Changes", "Validate Book", "File Associations",
		}), "The main Options page did not expose its actions in order");
		return menu;
	}

	internal static async Task<ContentPage> OpenAppEditorOptionsAsync(MainPage page)
	{
		ContentPage menu = await OpenOptionsMenuAsync(page);
		ClickOption(menu, "App and Editor");
		await WaitAsync(() => page.Navigation.NavigationStack.Last() is ContentPage
			{ Title: "App and Editor", Handler.PlatformView: NativeElement { IsLoaded: true } });
		return (ContentPage)page.Navigation.NavigationStack.Last();
	}

	private static VerticalStackLayout OptionsBody(ContentPage group)
		=> (VerticalStackLayout)((ScrollView)((Grid)group.Content).Children[1]).Content;

	private static IEnumerable<Button> OptionButtons(ContentPage options)
		=> OptionsBody(options).Children.OfType<FlexLayout>().SelectMany(row => row.Children).OfType<Button>();

	private static void ClickOption(ContentPage options, string caption)
		=> ((IButtonController)OptionButtons(options).Single(button => button.Text == caption)).SendClicked();

	private static void ClickScreenAction(ContentPage page, string caption)
	{
		var header = (ScreenHeader)((Grid)page.Content).Children[0];
		var button = caption == "Back" ? header.Children.OfType<FluentIconButton>().Single()
			: header.Actions.OfType<FluentIconButton>().Single(action => action.Description == caption);
		((IButtonController)button).SendClicked();
	}

	internal static async Task CloseOptionsMenuAsync(MainPage page)
	{
		await WaitAsync(() => page.Navigation.NavigationStack.Last() is ContentPage { Title: "Options" } menu && OptionsBody(menu).IsEnabled);
		ClickScreenAction((ContentPage)page.Navigation.NavigationStack.Last(), "Back");
		await WaitAsync(() => ReferenceEquals(page.Navigation.NavigationStack.Last(), page) && !Busy(page));
	}

	internal static object? Field(MainPage page, string name) => typeof(MainPage).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(page);
	internal static object? Call(MainPage page, string name, params object?[] args) => typeof(MainPage).GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(page, args);
	private static bool Busy(MainPage page) => (bool)Field(page, "bookMutationInProgress")!;
	private static void Click(MainPage page, string name) { Program.Trace("Click " + name); ((IButtonController)page.FindByName<Button>(name)).SendClicked(); }
	internal static void Check(bool value, string message) { if (!value) throw new Exception(message); }
	internal static async Task WaitAsync(Func<bool> ready)
	{
		for (int attempt = 0; attempt < 300; attempt++) { if (ready()) return; await Task.Delay(20); }
		throw new Exception("Setlist editor did not reach expected state. " + File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "trace.txt")));
	}
	internal static IEnumerable<Microsoft.UI.Xaml.DependencyObject> Descendants(Microsoft.UI.Xaml.DependencyObject parent)
	{
		yield return parent;
		for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
			foreach (var child in Descendants(VisualTreeHelper.GetChild(parent, i))) yield return child;
	}
	private static async Task ChooseAsync(MainPage page, string caption, VisualElement? surface = null)
	{
		Program.Trace("Choose " + caption + "; status=" + page.FindByName<Label>("Status").Text + "; busy=" + Busy(page)
			+ "; leaving=" + Field(page, "leavingSetlistEdit") + "; editing=" + Field(page, "editingSetlist"));
		var root = (NativeElement)(surface ?? page).Handler!.PlatformView!;
		NativeElement? choice = null;
		await WaitAsync(() =>
		{
			var elements = VisualTreeHelper.GetOpenPopupsForXamlRoot(root.XamlRoot).SelectMany(p => Descendants(p.Child)).ToArray();
			choice = elements.OfType<Microsoft.UI.Xaml.Controls.Button>().FirstOrDefault(b => Equals(b.Content, caption));
			choice ??= elements.OfType<Microsoft.UI.Xaml.Controls.ListViewItem>()
				.FirstOrDefault(item => Equals(item.Content, caption) || Descendants(item).OfType<Microsoft.UI.Xaml.Controls.TextBlock>().Any(t => t.Text == caption));
			return choice is { ActualWidth: > 0 };
		});
		var peer = FrameworkElementAutomationPeer.CreatePeerForElement(choice!);
		if (peer.GetPattern(PatternInterface.Invoke) is IInvokeProvider invoke) invoke.Invoke();
		else if (peer.GetPattern(PatternInterface.SelectionItem) is ISelectionItemProvider selection) selection.Select();
		else throw new Exception("Action sheet choice has no invocation/selection pattern: " + choice!.GetType());
		await WaitAsync(() => VisualTreeHelper.GetOpenPopupsForXamlRoot(root.XamlRoot).Count == 0);
		await Task.Delay(100);
	}
	internal static Task CaptureAsync(Microsoft.Maui.Controls.Page page, string name)
		=> CaptureAsync((Microsoft.UI.Xaml.UIElement)page.Handler!.PlatformView!, name);

	internal static async Task CaptureAsync(Microsoft.UI.Xaml.UIElement view, string name)
	{
		await Task.Delay(100);
		var bitmap = new Microsoft.UI.Xaml.Media.Imaging.RenderTargetBitmap();
		await bitmap.RenderAsync(view);
		byte[] pixels = (await bitmap.GetPixelsAsync()).ToArray();
		Check(pixels.Length > 0, "Empty native page capture");
		using FileStream output = File.Create(Path.Combine(AppContext.BaseDirectory, name));
		var encoder = await global::Windows.Graphics.Imaging.BitmapEncoder.CreateAsync(global::Windows.Graphics.Imaging.BitmapEncoder.PngEncoderId, output.AsRandomAccessStream());
		encoder.SetPixelData(global::Windows.Graphics.Imaging.BitmapPixelFormat.Bgra8, global::Windows.Graphics.Imaging.BitmapAlphaMode.Premultiplied,
			(uint)bitmap.PixelWidth, (uint)bitmap.PixelHeight, 96, 96, pixels);
		await encoder.FlushAsync();
	}
}

internal sealed class NoPicker : IWindowsPicker
{
	public Task<IReadOnlyList<string>> PickFilesAsync(CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<string>>([]);
	public Task<string?> PickFolderAsync(CancellationToken cancellationToken) => Task.FromResult<string?>(null);
	public Task<string?> PickFileAsync(string extension, CancellationToken cancellationToken) => Task.FromResult<string?>(null);
	public Task<string?> SaveFileAsync(string suggestedName, string extension, string description, CancellationToken cancellationToken) => Task.FromResult<string?>(null);
	public Task OpenFolderAsync(string path, CancellationToken cancellationToken) => Task.CompletedTask;
	public Task ShowFileInExplorerAsync(string path, CancellationToken cancellationToken) => Task.CompletedTask;
}
internal sealed class SilentMetronome : IMetronomeEngine
{
	public MetronomeSettings CurrentSettings { get; private set; } = new();
	public bool IsRunning { get; private set; }
	public int CurrentBeat => this.IsRunning ? 1 : 0;
	public int BeatsPerMeasure => this.CurrentSettings.BeatsPerMeasure;
	public bool VisualEnabled => this.CurrentSettings.VisualEnabled;
	public bool AccentFirstBeat => this.CurrentSettings.AccentFirstBeat;
	public MetronomeVisualState? VisualPulse => null;
	public Task StartAsync(MetronomeSettings settings, CancellationToken cancellationToken = default)
	{
		this.CurrentSettings = settings;
		this.IsRunning = true;
		return Task.CompletedTask;
	}
	public void Stop() => this.IsRunning = false;
	public void Dispose() { }
}
