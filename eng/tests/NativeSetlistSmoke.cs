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

		await NativeSongBrowserSmoke.VerifyColdViewerAsync(window);
		await NativeBookStartupSmoke.RunAsync(window);
		await NativeSongBrowserSmoke.RunAsync(window);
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
		await NativeViewSortSmoke.VerifySharedFilterAsync(page, session, app, store, location);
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
	private static async Task ChooseAsync(MainPage page, string caption)
	{
		Program.Trace("Choose " + caption + "; status=" + page.FindByName<Label>("Status").Text + "; busy=" + Busy(page)
			+ "; leaving=" + Field(page, "leavingSetlistEdit") + "; editing=" + Field(page, "editingSetlist"));
		var root = (NativeElement)page.Handler!.PlatformView!;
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
