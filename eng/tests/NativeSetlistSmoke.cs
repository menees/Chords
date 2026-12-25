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

internal enum AcceptancePhase { Browser, Setlists, Editor, Sync }

internal static class Program
{
	private static readonly object ReportLock = new();
	internal static AcceptancePhase? Phase { get; } =
		Enum.TryParse(Environment.GetEnvironmentVariable("CHORDBOOK_SMOKE_PHASE"), out AcceptancePhase phase) && Enum.IsDefined(phase) ? phase : null;
	internal static string ReportDirectory { get; } = Phase is AcceptancePhase selected
		? Path.Combine(AppContext.BaseDirectory, selected.ToString()) : AppContext.BaseDirectory;
	private static readonly string TracePath = Path.Combine(ReportDirectory, "trace.txt");
	internal static bool BrowseBenchmark { get; } = Environment.GetCommandLineArgs().Contains("--browse-benchmark", StringComparer.Ordinal);
	internal static bool SongBrowserOnly { get; } = Environment.GetCommandLineArgs().Contains("--song-browser", StringComparer.Ordinal);
	internal static bool DisplaySettingsOnly { get; } = Environment.GetCommandLineArgs().Contains("--display-settings", StringComparer.Ordinal);
	internal static bool SyncReportOnly { get; } = Environment.GetCommandLineArgs().Contains("--sync-report", StringComparer.Ordinal);
	internal static bool CaptureScreenshots { get; } = BrowseBenchmark || SongBrowserOnly || DisplaySettingsOnly || SyncReportOnly
		|| Environment.GetEnvironmentVariable("CHORDBOOK_SMOKE_CAPTURE_SCREENSHOTS") == "1";

	[STAThread]
	static void Main()
	{
		Directory.CreateDirectory(ReportDirectory);
		Trace(Phase.HasValue ? $"Starting the {Phase} acceptance phase"
			: BrowseBenchmark ? "Starting the browsing benchmark" : "Starting the native setlist fixture");
		AppDomain.CurrentDomain.UnhandledException += (_, args) => Fail(args.ExceptionObject.ToString()!);
		_ = Task.Run(async () =>
		{
			await Task.Delay(TimeSpan.FromMinutes(BrowseBenchmark ? 5 : 2.5));
			try { Fail("The Windows fixture timed out. The last completed startup or measurement step is below."); }
			finally
			{
				// A native UI hang can also block managed shutdown.
				using var process = System.Diagnostics.Process.GetCurrentProcess();
				process.Kill();
			}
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
		lock (ReportLock) File.WriteAllText(Path.Combine(ReportDirectory, "result.txt"), value);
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
			: Path.Combine(Program.ReportDirectory, "LocalProfile");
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

		if (Program.SongBrowserOnly || Program.Phase == AcceptancePhase.Browser)
		{
			await NativeSongBrowserSmoke.VerifyColdViewerAsync(window);
			if (Program.Phase == AcceptancePhase.Browser) await NativeBookStartupSmoke.RunAsync(window);
			await NativeSongBrowserSmoke.RunAsync(window);
			Program.Result("PASS: Native browser position after edit, Recent promotion, separate arrangements, and text and PDF preview.");
			return;
		}

		Program.Trace("Create synthetic book");
		string root = Path.Combine(Program.ReportDirectory, "DisposableBooks");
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
		if (Program.SyncReportOnly || Program.Phase == AcceptancePhase.Sync)
		{
			// The legacy conflict fixture still exercises older catalogs.
			string previous = await store.ReadDatabaseJsonAsync(location);
			ChordDatabase legacy = DatabaseJson.Deserialize(previous);
			legacy.SchemaVersion = ChordDatabase.LegacySchemaVersion;
			await store.CommitMetadataAsync(location, previous, legacy);
			await app.ReloadAsync();
			var instruments = new InstrumentSettingsService(app);
			await instruments.SaveProfileAsync(null, "Acoustic Guitar", device);
			await instruments.SaveProfileAsync(null, "Electric Guitar", device);
		}
		else
		{
			Song song = app.Database!.Songs.Single(item => item.Id == zulu);
			await app.SaveSongPerformanceAsync(app.Database.Id, song.Id, song.Revision.Revision, new() { CapoFret = 2 }, device);
		}
		typeof(BookSession).GetField("store", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(session, store);
		typeof(BookSession).GetField("location", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(session, location);
		typeof(BookSession).GetProperty("DirectoryPath")!.SetValue(session, store.GetDirectory(location));
		if (Program.SyncReportOnly || Program.Phase == AcceptancePhase.Sync)
		{
			await NativeOutputEditorSmoke.RunAsync(window, session, store, location);
			Program.Result("PASS: Native output scrolling and shared cloud sync report.");
			return;
		}

		using SilentMetronome metronome = new();
		MainPage page = new(session, new NoPicker(), metronome);
		NavigationPage.SetHasNavigationBar(page, false);
		NavigationPage navigation = new(page);
		NativeKeyboardSmoke.Attach(navigation);
		window.Page = navigation;
		await WaitAsync(() => page.FindByName<Label>("Status").Text.StartsWith("Ready"));
		if (Program.Phase == AcceptancePhase.Editor)
		{
			await NativeMetadataImportSmoke.RunAsync(page);
			await NativeSongMetadataSmoke.RunAsync(page, session);
			await NativeSongMetadataSmoke.RunBulkTagsAsync(page, session);
			await NativeImportReviewSmoke.RunAsync(page, session);
			await NativeSongMetadataSmoke.RunNewSongAsync(page, session);
			await NativeFileOpeningSmoke.RunAsync(page, session, app, store, location);
			Program.Result("PASS: Native metadata and source editing, bulk tags, import review, New Song, and file activation.");
			return;
		}

		await VerifyOneDriveToolbarAsync(page, store, location);
		await VerifyOptionsGroupsAsync(page, session, app, store, location);
		if (Program.DisplaySettingsOnly)
		{
			await VerifyPerformanceSettingsAsync(page, session, zulu);
			await VerifySheetActionsAsync(page, session, app, alpha);
			await VerifySongColumnsAsync(page, session, store, location, list);
			await VerifyDeviceDisplayAsync(page, session, app, store, location, zulu);
			await VerifyNotationAvailabilityAsync(page, session, app, store, location, zulu);
			Program.Result("PASS: OneDrive toolbar, flat Options, App and Editor defaults, song columns, display and song performance settings, Manage Sheets and file reveal path.");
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
		Check(page.FindByName<VisualElement>("QuickInstrument") is null, "The old instrument selector remains.");
		Click(page, "NextSongButton");
		await WaitAsync(() => (bool)Field(page, "viewerReady")!);
		Check(transpose.Offset == 0, "Quick transpose leaked to the next song");
		Click(page, "PreviousSongButton");
		await WaitAsync(() => (bool)Field(page, "viewerReady")!);
		Check(transpose.Offset == 9, "Returning to the song lost its quick transpose");
		Program.Trace("Quick transpose scopes and restores the song and setlist offsets");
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
		Check(!page.FindByName<FluentIconButton>("DuplicateSetlistButton").IsVisible, "Duplicate was available during draft editing");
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
		var preset = page.FindByName<Picker>("SetlistPreset");
		Check(preset.IsVisible && preset.SelectedItem as string == "Use Song Settings", "Setlist preset was missing.");
		preset.SelectedItem = "Bass";
		Check(((SetlistEdit)Field(page, "setlistEdit")!).Value.PerformancePreset == PerformancePreset.Bass, "Bass was not staged.");
		Check(await store.ReadDatabaseJsonAsync(location) == initial, "Changing the preset wrote before Save.");
		await CaptureAsync(page, "setlist-editor.png");
		Click(page, "EditSetlistButton");
		await WaitAsync(() => !Busy(page) && page.FindByName<FluentIconButton>("EditSetlistButton").Description == "Edit");
		Check(page.FindByName<Grid>("SetlistDetail").IsVisible, "Save left current setlist");
		string saved = await store.ReadDatabaseJsonAsync(location);
		Check(saved != initial, "Save did not persist sorting");
		Check(DatabaseJson.Deserialize(saved).Setlists.Single().PerformancePreset == PerformancePreset.Bass, "Bass did not persist.");
		var single = await session.GetPresentationAsync(zulu);
		var bassView = await session.GetPresentationAsync(zulu, list, original[0]);
		Check(single.Title.Contains("Capo 2") && bassView.Title.EndsWith("Bass") && single.OriginalKey == bassView.OriginalKey,
			"Setlist Bass changed the sounding key or the saved song settings.");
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
		Program.Trace("Setlist save retry passed");
		await VerifyDuplicateSetlistAsync(page, session, store, location);
		if (Program.CaptureScreenshots)
		{
			window.Width = 800;
			await Task.Delay(150);
			await CaptureAsync(page, "setlist-detail-narrow.png");
		}
		await NativeViewSortSmoke.RunAsync(page, session, app, store, location);
		Program.Result("PASS: Native Options, display scopes and song columns, tab filters, performance navigation, setlist editing, duplication, save retry, and view date sorting.");
	}

	private static async Task VerifyDuplicateSetlistAsync(MainPage page, BookSession session, FileSystemBookStore store, BookLocation location)
	{
		Program.Trace("Verify Duplicate Setlist, cancellation and independent copy");
		var duplicate = page.FindByName<FluentIconButton>("DuplicateSetlistButton");
		Check(duplicate.IsVisible && duplicate.IsEnabled && duplicate.Icon == "Copy", "Duplicate Setlist missing from detail");
		string before = await store.ReadDatabaseJsonAsync(location);
		Setlist original = session.Database!.Setlists.Single();
		Click(page, "DuplicateSetlistButton");
		await ChooseAsync(page, "Cancel");
		await WaitAsync(() => !Busy(page));
		Check(await store.ReadDatabaseJsonAsync(location) == before, "Cancel wrote to the catalog");
		Click(page, "DuplicateSetlistButton");
		var root = (NativeElement)page.Handler!.PlatformView!;
		Microsoft.UI.Xaml.Controls.TextBox? input = null;
		await WaitAsync(() =>
		{
			input = VisualTreeHelper.GetOpenPopupsForXamlRoot(root.XamlRoot).SelectMany(p => Descendants(p.Child))
				.OfType<Microsoft.UI.Xaml.Controls.TextBox>().SingleOrDefault();
			return input is { ActualWidth: > 0 };
		});
		Check(input!.Text == "Copy of " + original.Name, "Missing suggested copy name");
		input.Text = "Practice Bass";
		await ChooseAsync(page, "Duplicate");
		await WaitAsync(() => !Busy(page) && page.FindByName<Label>("SetlistDetailName").Text == "Practice Bass");
		Setlist copy = session.Database.Setlists.Single(item => item.Id != original.Id);
		Check(copy.PerformancePreset == PerformancePreset.Bass && copy.Date == original.Date && copy.Name == "Practice Bass",
			"Duplicate did not preserve the performance preset or date");
		Check(copy.Entries.Select(item => item.SongId).SequenceEqual(original.Entries.Select(item => item.SongId))
			&& !copy.Entries.Select(item => item.Id).Intersect(original.Entries.Select(item => item.Id)).Any(),
			"Duplicate changed the order or reused occurrence identities");
		Check(((SetlistRow)Field(page, "currentSetlist")!).Id == copy.Id, "Duplicate did not open the new setlist");
		await CaptureAsync(page, "duplicate-setlist.png");
		Program.Trace("Duplicate Setlist opened the new list with the expected date, preset and repeated songs");
	}

	private static async Task VerifySheetActionsAsync(MainPage owner, BookSession session, BookApplicationSession app, Guid destination)
	{
		SongFileCatalogItem file = session.GetSongFiles(destination).Single();
		var picker = new NoPicker();
		SongFilesPage sheets = new(destination, session, picker);
		await owner.Navigation.PushAsync(sheets, false);
		Check(sheets.Title == "Manage Sheet" && sheets.FindByName<Label>("heading").Text.EndsWith(" — Manage Sheet", StringComparison.Ordinal),
			"Sheet management title was missing");
		var files = sheets.FindByName<CollectionView>("files");
		var compare = sheets.FindByName<FluentIconButton>("compare");
		var reveal = sheets.FindByName<FluentIconButton>("reveal");
		Check(!reveal.IsEnabled && !compare.IsVisible, "Sheet actions were available without a selection or with only one sheet");
		files.SelectedItem = ((IEnumerable<SongFileRow>)files.ItemsSource).Single();
		Check(!sheets.FindByName<FluentIconButton>("preview").IsVisible, "Preview Sheet was visible for a single chart");
		Check(reveal.IsEnabled && reveal.Icon == "FolderOpen" && compare.Icon == "ItemCompare" && !compare.IsVisible,
			"Manage Sheet actions were unavailable");
		await CaptureAsync(sheets, "manage-sheets.png");
		((IButtonController)reveal).SendClicked();
		await WaitAsync(() => picker.LastRevealPath is not null);
		string expectedPath = Path.Combine(session.DirectoryPath!, file.Name);
		Check(picker.LastRevealPath == expectedPath && File.Exists(expectedPath), "File reveal did not pass the selected managed sheet to the picker");
		ClickScreenAction(sheets, "Back");
		Check(!await sheets.Completion, "Viewing a sheet changed the book");
	}

	private static async Task VerifyPerformanceSettingsAsync(MainPage page, BookSession session, Guid song)
	{
		Program.Trace("Open song performance settings");
		await WaitAsync(() => !Busy(page));
		Task pending = (Task)Call(page, "ManageSongAsync", session.SearchSongs(null, includeArchived: true).Single(row => row.Id == song), "Performance Settings")!;
		if (pending.IsCompleted) throw new Exception(page.FindByName<Label>("Status").Text);
		await WaitAsync(() => page.Navigation.NavigationStack.Last() is ContentPage { Title: "Performance Settings", Handler: not null });
		ContentPage editor = (ContentPage)page.Navigation.NavigationStack.Last();
		var picker = ((ScrollView)((Grid)editor.Content).Children[1]).Content as VerticalStackLayout;
		var choices = picker!.Children.OfType<Grid>().SelectMany(row => row.Children.OfType<Picker>()).Single(item => item.Title == "Choose a preset");
		Program.Trace("Stage the Bass preset");
		choices.SelectedItem = "Bass";
		Program.Trace("Bass selection returned");
		Check(session.Database!.Songs.Single(item => item.Id == song).Performance.CapoFret == 2, "Preset applied before Save");
		await CaptureAsync(editor, "performance-settings.png");
		ClickScreenAction(editor, "Save");
		await pending;
		Song stored = session.Database.Songs.Single(item => item.Id == song);
		Check(stored.Performance.CapoFret == 0, "Bass did not save the no-capo setting");
		Program.Trace("Song performance preset saved");
		await session.SaveSongPerformanceAsync(session.Database.Id, song, stored.Revision.Revision, new() { CapoFret = 2 });
		Call(page, "RefreshCatalogAfterEdit", "Restored fixture settings", true);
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
				"Display and Editing", "Performance", "Book Defaults", "Controls", "Book and Files", "Current Book", "Windows", "About",
			}), "The main Options page omitted an expected section");
		await CaptureAsync(menu, "options-main.png");
		var assembly = typeof(MainPage).Assembly;
		Version version = assembly.GetName().Version!;
		string timestamp = assembly.GetCustomAttributes<AssemblyMetadataAttribute>().Single(item => item.Key == "BuildTime").Value!;
		var culture = System.Globalization.CultureInfo.InvariantCulture;
		DateTimeOffset built = DateTimeOffset.Parse(timestamp, culture).ToLocalTime();
		string copyright = assembly.GetCustomAttribute<AssemblyCopyrightAttribute>()!.Copyright;
		Label[] about = OptionsBody(menu).Children.OfType<Label>().TakeLast(3).ToArray();
		Check(about[0].Text == "Menees ChordBook " + version.ToString(version.Revision == 0 ? 3 : 4)
			&& about[1].Text == "Built " + built.ToString("yyyy-MM-dd HH:mm:ss zzz", culture)
			&& about[2].Text == copyright, "About did not show the MAUI assembly's version, build time and copyright");
		Program.Trace("Options About matched assembly metadata. " + string.Join(" / ", about.Select(label => label.Text)));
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
			.Any(text => text.Text == "Capo 2" && text.ActualWidth > 0));
		page.Window.Width = 480;
		await WaitAsync(() => (header.Fields & CatalogColumn.Compact) != 0
			&& header.Children.OfType<CatalogCell>().Any(cell => cell.Text == "Song Settings" && !cell.IsVisible));
		await WaitAsync(() => Descendants(root).OfType<Microsoft.UI.Xaml.Controls.TextBlock>()
			.Any(text => text.Text == "Capo 2" && text.ActualWidth > 0));
		page.Window.Width = 1100;
		await WaitAsync(() => (header.Fields & CatalogColumn.Compact) == 0);
		search.Text = "Alpha";
		await WaitAsync(() => header.IsVisible && (header.Fields & CatalogColumn.Instruments) == 0);
		search.Text = "Zulu";
		await WaitAsync(() => (header.Fields & CatalogColumn.Instruments) != 0);
		await WaitAsync(() => Descendants(root).OfType<Microsoft.UI.Xaml.Controls.TextBlock>()
			.Any(text => text.Text == "Capo 2" && text.ActualWidth > 0));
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
			Check(FindPicker(settings, "Song Settings").SelectedIndex == 1 && FindPicker(settings, "Album").SelectedIndex == 2,
				"Song Columns defaults should be If Populated for Song Settings and Never for Album");
			Check(!FindMoveButton(settings, "Artist", "Up").IsEnabled && !FindMoveButton(settings, "Sort Artist", "Down").IsEnabled,
				"The first and last column could be moved past the ends");
			FindPicker(settings, "Album").SelectedIndex = 0;
			FindPicker(settings, "Tags").SelectedIndex = 0;
			FindPicker(settings, "Duration").SelectedIndex = 1;
			FindPicker(settings, "Capo").SelectedIndex = 2;

			FluentIconButton up = FindMoveButton(settings, "Song Settings", "Up");
			int startingRow = Grid.GetRow((BindableObject)FindColumnRow(settings, "Song Settings"));
			for (int move = 0; move < startingRow; move++)
			{
				((IButtonController)up).SendClicked();
			}

			Check(!up.IsEnabled && Grid.GetRow((BindableObject)FindColumnRow(settings, "Song Settings")) == 0,
				"Moving Song Settings did not reorder the settings form");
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
			await WaitAsync(() => RowY("Zulu") < RowY("Capo 2")
				&& RowY("Capo 2") < RowY("Synthetic Artist"));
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
			((IButtonController)FindMoveButton(settings, "Song Settings", "Down")).SendClicked();
			ClickColumnAction(settings, "Save");
			await WaitAsync(() => HeaderPosition(header, CatalogColumn.Artist) == 1 && HeaderPosition(header, CatalogColumn.Instruments) == 2);
			Check(ReferenceEquals(songMeasurement, measurementField.GetValue(header))
				&& ReferenceEquals(setlistMeasurement, measurementField.GetValue(entryHeader)), "A column move remeasured the lists");

			settings = await OpenColumnsAsync(useMenu: false);
			((IButtonController)FindMoveButton(settings, "Song Settings", "Up")).SendClicked();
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
				Call(page, "ManageSongAsync", session.SearchSongs(null, includeArchived: true).Single(row => row.Id == song), "Display Settings");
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

	private static async Task VerifyNotationAvailabilityAsync(
		MainPage page, BookSession session, BookApplicationSession app, FileSystemBookStore store, BookLocation location, Guid song)
	{
		Program.Trace("Verify available chord notations and paired rendering");
		const string Required = "Roman (Letter)";
		const string SongNotation = "Letter (Nashville)";
		string key = "ChordBook.EnabledNotations." + session.DeviceId.ToString("D");
		DisplayProfile previous = session.Database!.BookSettings.DefaultDisplayProfile;
		await app.SaveDisplaySettingsAsync(null, new() { NotationSystem = Required }, session.DeviceId);
		await app.SaveSongDisplayOverrideAsync(song, new() { NotationSystem = SongNotation }, session.DeviceId);
		string before = await store.ReadDatabaseJsonAsync(location);

		static Dictionary<string, CheckBox> Checks(ContentPage options)
			=> OptionsBody(options).Children.OfType<VerticalStackLayout>().Single().Children.OfType<Grid>()
				.SelectMany(row => row.Children.OfType<CheckBox>()).ToDictionary(SemanticProperties.GetDescription);

		try
		{
			ContentPage options = await OpenAppEditorOptionsAsync(page);
			Dictionary<string, CheckBox> checks = Checks(options);
			Check(checks.Count == 9 && !checks[Required + " (current book default)"].IsEnabled
				&& checks[Required + " (current book default)"].IsChecked, "An otherwise disabled book default was not required");
			Check(checks.Where(item => item.Value.IsChecked && item.Value.IsEnabled).Select(item => item.Key)
				.SequenceEqual(new[] { "Letter", "Nashville", "Roman", "Letter (Nashville)", "Nashville (Letter)" }),
				"The initial enabled choices differ from the expected defaults");
			await CaptureAsync(options, "available-chord-notations.png");
			checks[SongNotation].IsChecked = false;
			checks["Nashville (Roman)"].IsChecked = true;
			ClickScreenAction(options, "Save");
			await CloseOptionsMenuAsync(page);
			Check(await store.ReadDatabaseJsonAsync(location) == before, "Availability edited the book catalog");

			using BookSession reopened = new(app, session.DeviceId);
			Check((await reopened.GetPresentationAsync(song)).Html?.Contains(">II<span class=\"chord-secondary\"> (Bb)") == true,
				"The disabled song choice did not fall back to the book default after reopening");
			Check(session.Database!.Songs.Single(item => item.Id == song).DisplayOverride?.NotationSystem == SongNotation,
				"Disabling the notation deleted the saved song preference");

			Call(page, "ManageSongAsync", session.SearchSongs(null, includeArchived: true).Single(row => row.Id == song), "Display Settings");
			await WaitAsync(() => page.Navigation.NavigationStack.Last() is DisplaySettingsPage
				{ Handler.PlatformView: NativeElement { IsLoaded: true } });
			var display = (DisplaySettingsPage)page.Navigation.NavigationStack.Last();
			object form = typeof(DisplaySettingsPage).GetField("portable", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(display)!;
			var picker = (Picker)form.GetType().GetField("notation", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(form)!;
			Check(Equals(picker.SelectedItem, SongNotation + " (unavailable)") && !picker.ItemsSource.Contains(SongNotation)
				&& picker.ItemsSource.Contains(Required), "Song settings did not indicate the disabled saved choice");
			ClickScreenAction(display, "Back");
			await WaitAsync(() => display.Completion.IsCompleted && !Busy(page));

			SongRow row = session.SearchSongs(null, includeArchived: false).Single(item => item.Id == song);
			await (Task)Call(page, "ShowSongAsync", row, new[] { row }, 0, null, false, true, false, null)!;
			var quick = page.FindByName<Picker>("QuickNotation");
			Check(!quick.ItemsSource.Contains(SongNotation) && quick.ItemsSource.Contains(Required)
				&& quick.ItemsSource.Contains("Nashville (Roman)") && Equals(quick.SelectedItem, "Default"),
				"The quick picker did not apply the availability settings");
			quick.SelectedItem = "Nashville (Roman)";
			var browser = (Microsoft.UI.Xaml.Controls.WebView2)page.FindByName<WebView>("SongViewer").Handler!.PlatformView!;
			await NativeSongBrowserSmoke.WaitForScriptAsync(browser,
				"document.querySelector('.chord-pair')?.textContent === '2 (II)'"
				+ " && getComputedStyle(document.querySelector('.chord-pair')).whiteSpace === 'nowrap'", "true");
			using (FileStream capture = File.Create(Path.Combine(AppContext.BaseDirectory, "paired-chord-performance.png")))
			{
				await browser.CoreWebView2.CapturePreviewAsync(
					Microsoft.Web.WebView2.Core.CoreWebView2CapturePreviewImageFormat.Png, capture.AsRandomAccessStream());
			}

			quick.SelectedItem = "Default";
			await NativeSongBrowserSmoke.WaitForScriptAsync(browser,
				"document.querySelector('.chord-pair')?.textContent === 'II (Bb)'", "true");
			var performanceHeader = page.FindByName<ScreenHeader>("PerformanceHeader");
			((IButtonController)performanceHeader.Children.OfType<FluentIconButton>().Single()).SendClicked();
			await WaitAsync(() => !page.FindByName<Grid>("PerformanceSurface").IsVisible);

			options = await OpenAppEditorOptionsAsync(page);
			checks = Checks(options);
			Check(!checks[SongNotation].IsChecked && checks["Nashville (Roman)"].IsChecked, "Saved availability was lost");
			checks[SongNotation].IsChecked = true;
			ClickScreenAction(options, "Save");
			await CloseOptionsMenuAsync(page);
			Check((await session.GetPresentationAsync(song)).Html?.Contains("Bb<span class=\"chord-secondary\"> (2)") == true,
				"Re-enabling the song choice did not restore its paired notation");
			Check(await store.ReadDatabaseJsonAsync(location) == before, "Changing availability rewrote the catalog");
		}
		finally
		{
			Preferences.Default.Remove(key);
			await app.SaveSongDisplayOverrideAsync(song, new(), session.DeviceId);
			await app.SaveDisplaySettingsAsync(null, previous, session.DeviceId);
		}

		Program.Trace("Availability defaults, required book choice, filter and fallback, saved preference, and WebView2 pairs passed");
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
			"Metronome Defaults", "Keyboard and Pedals",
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
		throw new Exception("Fixture did not reach the expected state.");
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
		// Repeated RenderTargetBitmap captures across the full run can crash the native renderer during later resizes.
		if (!Program.CaptureScreenshots) return;
		Program.Trace("Capture " + name);
		var bitmap = new Microsoft.UI.Xaml.Media.Imaging.RenderTargetBitmap();
		await bitmap.RenderAsync(view);
		byte[] pixels = (await bitmap.GetPixelsAsync()).ToArray();
		Check(pixels.Length > 0, "Empty native page capture");
		using FileStream output = File.Create(Path.Combine(Program.ReportDirectory, name));
		var encoder = await global::Windows.Graphics.Imaging.BitmapEncoder.CreateAsync(global::Windows.Graphics.Imaging.BitmapEncoder.PngEncoderId, output.AsRandomAccessStream());
		encoder.SetPixelData(global::Windows.Graphics.Imaging.BitmapPixelFormat.Bgra8, global::Windows.Graphics.Imaging.BitmapAlphaMode.Premultiplied,
			(uint)bitmap.PixelWidth, (uint)bitmap.PixelHeight, 96, 96, pixels);
		await encoder.FlushAsync();
	}
}

internal sealed class NoPicker : IWindowsPicker
{
	internal string? LastRevealPath { get; private set; }

	public Task<IReadOnlyList<string>> PickFilesAsync(CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<string>>([]);
	public Task<string?> PickFolderAsync(CancellationToken cancellationToken) => Task.FromResult<string?>(null);
	public Task<string?> PickFileAsync(string extension, CancellationToken cancellationToken) => Task.FromResult<string?>(null);
	public Task<string?> SaveFileAsync(string suggestedName, string extension, string description, CancellationToken cancellationToken) => Task.FromResult<string?>(null);
	public Task OpenFolderAsync(string path, CancellationToken cancellationToken) => Task.CompletedTask;
	public Task ShowFileInExplorerAsync(string path, CancellationToken cancellationToken)
	{
		cancellationToken.ThrowIfCancellationRequested();
		this.LastRevealPath = path;
		return Task.CompletedTask;
	}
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
