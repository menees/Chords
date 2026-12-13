using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Text;
using Menees.Chords.Book.Application;
using Menees.Chords.Book.Maui;
using Menees.Chords.Db;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using static SetlistSmoke.SmokeMauiApp;
using Grid = Microsoft.Maui.Controls.Grid;
using MauiCollection = Microsoft.Maui.Controls.CollectionView;
using MauiWindow = Microsoft.Maui.Controls.Window;
using NativeWebView = Microsoft.UI.Xaml.Controls.WebView2;
using WinScrollViewer = Microsoft.UI.Xaml.Controls.ScrollViewer;

namespace SetlistSmoke;

internal static class NativeSongBrowserBenchmark
{
	private const int SongCount = 10_000;
	private const int ProgressInterval = 500;
	private const string CatalogFileName = "database.json";
	private const int SearchCount = 100;
	private const int Trials = 7;
	private const string Filter = "tag:Showcase";
	private const string BooleanFilter = "(tag:Showcase OR tag:BenchmarkMissing) AND NOT tag:BenchmarkExcluded";
	private const string ChartTitle = "B Browsing fixture 00001";
	private const string ChartFilter = "title:\"B Browsing fixture 00001\"";

	internal static async Task RunAsync(MauiWindow window, Label status)
	{
		Program.Trace($"Windows {Environment.OSVersion.Version}; process {System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture}; "
			+ $"{Environment.ProcessorCount} logical processors");
		string[] preferenceKeys = ["ChordBook.CurrentBookPath", "ChordBook.RecentBooks"];
		string?[] previousPreferences = [.. preferenceKeys.Select(key => Preferences.Default.Get<string?>(key, null))];
		Guid device = Guid.NewGuid();
		string bookDirectory = Directory.CreateTempSubdirectory("ChordBookBrowseBenchmark-").FullName;
		Program.Trace($"Creating {SongCount:N0} test sheets in {bookDirectory}");
		IProgress<int> progress = new Progress<int>(created =>
		{
			status.Text = $"Preparing the benchmark. {created:N0} of {SongCount:N0} test sheets created.";
			Program.Trace($"Created {created:N0} of {SongCount:N0} test sheets");
		});
		long setupStarted = Stopwatch.GetTimestamp();
		await Task.Run(() => Seed(bookDirectory, device, progress));
		status.Text = "Opening the generated benchmark book…";
		Program.Trace(FormattableString.Invariant($"Test book preparation {Stopwatch.GetElapsedTime(setupStarted).TotalMilliseconds:F1} ms"));
		BookApplicationSession application = new();
		using BookSession session = new(application, device);
		using SilentMetronome metronome = new();
		using PhaseProfile? profile = PhaseProfile.Open();
		try
		{
			long openStarted = Stopwatch.GetTimestamp();
			await session.OpenAsync(bookDirectory);
			double loadMs = Stopwatch.GetElapsedTime(openStarted).TotalMilliseconds;
			MainPage page = new(session, new NoPicker(), metronome);
			NavigationPage.SetHasNavigationBar(page, false);
			window.Page = new NavigationPage(page);
			window.Width = 1100;
			window.Height = 800;
			var list = page.FindByName<MauiCollection>("SongList");
			double firstRowsMs = Stopwatch.GetElapsedTime(openStarted, await WaitForRowsAsync(page, list, SongCount)).TotalMilliseconds;
			Program.Trace(FormattableString.Invariant(
				$"First book open {loadMs:F1} ms; book open to first rendered rows {firstRowsMs:F1} ms; viewport 1100 × 800 DIP"));

			string databasePath = Path.Combine(bookDirectory, CatalogFileName);
			string before = await File.ReadAllTextAsync(databasePath);
			DateTime lastWriteBefore = File.GetLastWriteTimeUtc(databasePath);
			var field = page.FindByName<SearchBar>("SongSearch");
			Program.Trace("Measuring song browser search, clear, and sort");
			await MeasureBrowsingAsync(page, list, field, session, profile);
			Program.Trace("Measuring chart open and paging");
			await MeasureChartAsync(page, list, field, profile);
			profile?.Report();
			session.FlushRecentHistory();
			Check(File.GetLastWriteTimeUtc(databasePath) == lastWriteBefore && await File.ReadAllTextAsync(databasePath) == before,
				"Browsing and last-accessed history changed the catalog");
			Program.Trace("Catalog bytes and write timestamp unchanged after browsing and history flush");
			Program.Result("PASS: Windows browsing benchmark completed.\r\n" + Program.ReadTrace());
		}
		finally
		{
			if (session.Database is ChordDatabase database)
			{
				session.FlushRecentHistory();
				Preferences.Default.Remove("ChordBook.RecentSongs." + database.Id.ToString("D"));
				Preferences.Default.Remove("ChordBook.SongAccessTimes." + database.Id.ToString("D"));
				Preferences.Default.Remove("ChordBook.ViewSort." + database.Id.ToString("D") + ".Songs");
				Preferences.Default.Remove("ChordBook.PerformanceCursor." + database.Id.ToString("D"));
			}

			for (int index = 0; index < preferenceKeys.Length; index++)
			{
				if (previousPreferences[index] is string value) Preferences.Default.Set(preferenceKeys[index], value);
				else Preferences.Default.Remove(preferenceKeys[index]);
			}
		}
	}

	private static void Seed(string bookDirectory, Guid device, IProgress<int> progress)
	{
		// This new, private fixture has no prior state to preserve. The benchmark measures normal
		// opening and browsing after fixture generation, and exercises no production writes here.
		ChordDatabase database = ChordDatabase.Create("10,000-song browsing benchmark", device);
		Guid instrument = Guid.CreateVersion7();
		database.InstrumentProfiles.Add(new() { Id = instrument, Name = "Acoustic Guitar", Revision = RevisionStamp.Initial(device) });
		byte[] standard = Encoding.UTF8.GetBytes("[C]A synthetic line for the browsing benchmark.");
		byte[] chart = Encoding.UTF8.GetBytes(string.Join('\n',
			Enumerable.Range(1, 120).Select(line => $"[C]Synthetic lyric line {line} [G]for a paginated chart.")));
		string standardHash = SongFileAnalyzer.Hash(standard);
		string chartHash = SongFileAnalyzer.Hash(chart);
		for (int index = 0; index < SongCount; index++)
		{
			string prefix = $"{(char)('A' + (index % 26))} Browsing fixture {index:D5}";
			string title = index % 17 == 0 ? prefix + " with a longer title" : prefix;
			Guid songId = Guid.CreateVersion7();
			Guid fileId = Guid.CreateVersion7();
			bool isChart = index == 1;
			bool featured = index % (SongCount / SearchCount) == 1;
			RevisionStamp revision = RevisionStamp.Initial(device);
			Song song = new()
			{
				Id = songId, Title = title, Artists = [$"Synthetic artist {index % 64:D2}"],
				Tags = featured ? ["Showcase"] : [$"Category {index % 31:D2}"], DurationSeconds = 150 + index % 240, Revision = revision,
			};
			song.MetadataOverrides["tempo"] = [(72 + (index % 96)).ToString(CultureInfo.InvariantCulture)];
			song.MetadataOverrides["key"] = [index % 2 == 0 ? "C" : "F#m"];
			if (index % 4 == 0) song.MetadataOverrides["capo"] = [(index % 6).ToString(CultureInfo.InvariantCulture)];
			database.Songs.Add(song);
			if (index % 10 == 1)
			{
				database.SongInstrumentSettings.Add(new()
				{
					Id = Guid.CreateVersion7(), SongId = songId, InstrumentProfileId = instrument, Revision = revision,
				});
			}

			string relativePath = PortableManagedFileName.Create(prefix, fileId, ".cho");
			byte[] bytes = isChart ? chart : standard;
			database.SongFiles.Add(new()
			{
				Id = fileId, SongId = songId, RelativePath = relativePath, MediaKind = MediaKind.Text, SourceFormat = SourceFormat.ChordPro,
				TextEncoding = "utf-8", ContentHash = isChart ? chartHash : standardHash, ObservedLength = bytes.Length, ContentRevision = 1,
				AnalysisVersion = SongFileAnalyzer.CurrentAnalysisVersion, Revision = revision,
			});
			File.WriteAllBytes(Path.Combine(bookDirectory, relativePath), bytes);
			int created = index + 1;
			if (created % ProgressInterval == 0) progress.Report(created);
		}

		File.WriteAllText(Path.Combine(bookDirectory, CatalogFileName), DatabaseJson.Serialize(database));
	}

	private static async Task MeasureBrowsingAsync(MainPage page, MauiCollection list, SearchBar field, BookSession session, PhaseProfile? profile)
	{
		await Task.Delay(250);
		List<double> search = [], clear = [], sort = [];
		for (int trial = 0; trial < Trials; trial++)
		{
			profile?.Begin();
			long started = Stopwatch.GetTimestamp();
			field.Text = Filter;
			long rendered = await WaitForRowsAsync(page, list, SearchCount);
			search.Add(Stopwatch.GetElapsedTime(started, rendered).TotalMilliseconds);
			profile?.Finish("Search", trial + 1, started, rendered, "jump controls and status complete");
			await Task.Delay(150);
			profile?.Begin();
			started = Stopwatch.GetTimestamp();
			field.Text = string.Empty;
			rendered = await WaitForRowsAsync(page, list, SongCount);
			clear.Add(Stopwatch.GetElapsedTime(started, rendered).TotalMilliseconds);
			profile?.Finish("Clear", trial + 1, started, rendered, "jump controls and status complete");
			await Task.Delay(250);
			profile?.Begin();
			started = Stopwatch.GetTimestamp();
			session.SaveViewSort("Songs", new("tempo", true));
			Call(page, "ApplyFilter", string.Empty);
			rendered = await WaitForRowsAsync(page, list, SongCount);
			sort.Add(Stopwatch.GetElapsedTime(started, rendered).TotalMilliseconds);
			profile?.Finish("Tempo sort", trial + 1, started, rendered, "jump controls and status complete");
			Check(!list.IsGrouped && Rows(page)[0].Tempo == "167", "Tempo sort did not render descending");
			session.SaveViewSort("Songs", new());
			Call(page, "ApplyFilter", string.Empty);
			await WaitForRowsAsync(page, list, SongCount);
			await Task.Delay(250);
		}

		Report("Search 10,000 → 100", search, 100);
		Report("Clear filter 100 → 10,000", clear, 100);
		Report("Sort 10,000 by tempo", sort, 100);
		List<double> booleanSearch = [];
		for (int trial = 0; trial < Trials; trial++)
		{
			profile?.Begin();
			long started = Stopwatch.GetTimestamp();
			field.Text = BooleanFilter;
			long rendered = await WaitForRowsAsync(page, list, SearchCount);
			booleanSearch.Add(Stopwatch.GetElapsedTime(started, rendered).TotalMilliseconds);
			profile?.Finish("Boolean search", trial + 1, started, rendered, "jump controls and status complete");
			await Task.Delay(150);
			field.Text = string.Empty;
			await WaitForRowsAsync(page, list, SongCount);
			await Task.Delay(250);
		}

		Report("Boolean search 10,000 → 100", booleanSearch, 100);
		await CaptureAsync(page, "browse-benchmark-10000.png");
	}

	private static async Task MeasureChartAsync(MainPage page, MauiCollection list, SearchBar field, PhaseProfile? profile)
	{
		field.Text = ChartFilter;
		await WaitForRowsAsync(page, list, 1);
		SongRow chart = Rows(page).Single();
		Check(chart.Title == ChartTitle, "The benchmark chart filter selected the wrong song");
		bool browserReady = page.FindByName<WebView>("SongViewer").Handler?.PlatformView is NativeWebView { CoreWebView2: not null };
		Label loading = page.FindByName<Label>("ViewerLoading");
		Program.Trace($"WebView2 ready before selecting the first chart: {browserReady}");
		var warm = new List<double>();
		for (int trial = 0; trial <= Trials; trial++)
		{
			profile?.Begin();
			long started = Stopwatch.GetTimestamp();
			list.UpdateSelectedItems([chart]);
			long rendered;
			try
			{
				rendered = await WhenRenderedAsync(() =>
					Field(page, "viewerReady") is true && page.FindByName<Grid>("PerformanceSurface").IsVisible
					&& (profile is null || !loading.IsVisible));
			}
			catch (TimeoutException error)
			{
				throw new InvalidOperationException($"The benchmark chart did not render. {page.FindByName<Label>("Status").Text}", error);
			}

			double milliseconds = Stopwatch.GetElapsedTime(started, rendered).TotalMilliseconds;
			profile?.Finish(trial == 0 ? "First chart" : "Cached chart", trial == 0 ? 1 : trial, started, rendered, "WebView2 navigation requested");
			if (trial == 0) Program.Trace(FormattableString.Invariant($"First chart open {milliseconds:F1} ms"));
			else warm.Add(milliseconds);
			if (trial < Trials)
			{
				Call(page, "TryNavigateBack");
				await WaitForRowsAsync(page, list, 1);
				await Task.Delay(150);
			}
		}

		Report("Cached chart open", warm, 250);
		var browser = (NativeWebView)page.FindByName<WebView>("SongViewer").Handler!.PlatformView!;
		string initialState = await browser.CoreWebView2.ExecuteScriptAsync("window.meneesChordsViewer.getState().pageCount > 1");
		Check(initialState == "true", "The synthetic chart did not paginate");
		var turns = new List<double>();
		for (int trial = 0; trial < Trials; trial++)
		{
			int pageIndex = trial % 2 == 0 ? 1 : 0;
			string key = pageIndex == 1 ? "PageDown" : "PageUp";
			await browser.CoreWebView2.ExecuteScriptAsync($$"""
				(() => {
					window.benchmarkTurnMs = null;
					const started = performance.now();
					const observe = now => {
						if (window.meneesChordsViewer.getState().page === {{pageIndex}})
							window.benchmarkTurnMs = now - started;
						else if (now - started < 3000) requestAnimationFrame(observe);
					};
					requestAnimationFrame(observe);
					document.body.dispatchEvent(new KeyboardEvent('keydown', { key: '{{key}}', bubbles: true, cancelable: true }));
				})()
				""");
			double turn = -1;
			for (int poll = 0; poll < 150; poll++)
			{
				string value = await browser.CoreWebView2.ExecuteScriptAsync("window.benchmarkTurnMs");
				if (double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double elapsed))
				{
					turn = elapsed;
					break;
				}

				await Task.Delay(20);
			}

			Check(turn >= 0, $"Synthetic {key} did not move the chart to page {pageIndex + 1}");
			turns.Add(turn);
			await Task.Delay(150);
		}

		Report("Synthetic pedal key to chart page frame", turns, 50);
		await CaptureAsync(page, "browse-benchmark-chart.png");
	}

	private static void Report(string label, List<double> trials, int budget)
	{
		double median = trials.Order().ElementAt(trials.Count / 2);
		double max = trials.Max();
		string samples = string.Join(", ", trials.Select(value => value.ToString("F1", CultureInfo.InvariantCulture)));
		Program.Trace(FormattableString.Invariant(
			$"{label}: median {median:F1} ms, max {max:F1} ms, {trials.Count(value => value < budget)}/{trials.Count} under {budget} ms [{samples}]"));
	}

	private static IReadOnlyList<SongRow> Rows(MainPage page) => (IReadOnlyList<SongRow>)Field(page, "visibleSongs")!;

	private static async Task<long> WaitForRowsAsync(MainPage page, MauiCollection list, int count)
	{
		try
		{
			return await WhenRenderedAsync(() => FirstRowIsOnscreen(page, list, count));
		}
		catch (TimeoutException error)
		{
			var rows = Rows(page);
			throw new InvalidOperationException($"Expected the first of {count:N0} songs onscreen. "
				+ $"The model has {rows.Count:N0} songs, starting with {rows.FirstOrDefault()?.Title}.", error);
		}
	}

	private static bool FirstRowIsOnscreen(MainPage page, MauiCollection list, int count)
	{
		IReadOnlyList<SongRow> rows = Rows(page);
		if (rows.Count != count || list.Handler?.PlatformView is not FrameworkElement native || !list.IsVisible
			|| !page.FindByName<Grid>("ManagementSurface").IsVisible || native.Visibility != Microsoft.UI.Xaml.Visibility.Visible)
		{
			return false;
		}

		var viewport = Descendants(native).OfType<WinScrollViewer>().FirstOrDefault();
		return viewport is { ViewportHeight: > 0 } && Descendants(viewport).OfType<ListViewItem>().Any(item =>
			item.ActualHeight > 0 && item.Content is Microsoft.Maui.Controls.Platform.ItemTemplateContext { Item: SongRow row }
			&& row.Id == rows[0].Id && IsOnscreen(item, viewport));
	}

	private static bool IsOnscreen(ListViewItem item, WinScrollViewer viewport)
	{
		double top = item.TransformToVisual(viewport).TransformPoint(new(0, 0)).Y;
		return top < viewport.ViewportHeight && top + item.ActualHeight > 0;
	}

	private static async Task<long> WhenRenderedAsync(Func<bool> visible)
	{
		TaskCompletionSource<long> frame = new(TaskCreationOptions.RunContinuationsAsynchronously);
		void CheckFrame(object? sender, object args)
		{
			long timestamp = Stopwatch.GetTimestamp();
			if (visible()) frame.TrySetResult(timestamp);
		}

		CompositionTarget.Rendering += CheckFrame;
		try { return await frame.Task.WaitAsync(TimeSpan.FromSeconds(12)); }
		finally { CompositionTarget.Rendering -= CheckFrame; }
	}

	private sealed class PhaseProfile : IDisposable
	{
		private readonly PropertyInfo probe;
		private readonly List<(string Phase, long Timestamp)> checkpoints = new(10);
		private readonly List<string> samples = [];
		private bool collecting;

		private PhaseProfile(PropertyInfo probe)
		{
			this.probe = probe;
			probe.SetValue(null, (Action<string, long>)this.OnCheckpoint);
		}

		internal static PhaseProfile? Open()
		{
			if (!Environment.GetCommandLineArgs().Contains("--profile-browse-benchmark", StringComparer.Ordinal)) return null;
			Type type = typeof(MainPage).Assembly.GetType("Menees.Chords.Book.Maui.SongBrowserProfile", throwOnError: true)!;
			PropertyInfo probe = type.GetProperty("Record", BindingFlags.Static | BindingFlags.NonPublic)!;
			Program.Trace("Phase profiling enabled. Chart timings end at the first WinUI frame with the loading label cleared.");
			return new(probe);
		}

		internal void Begin()
		{
			this.checkpoints.Clear();
			this.collecting = true;
		}

		internal void Finish(string operation, int trial, long started, long rendered, string requiredCheckpoint)
		{
			this.collecting = false;
			Check(this.checkpoints.Any(checkpoint => checkpoint.Phase == requiredCheckpoint), $"Missing {requiredCheckpoint} in {operation} trial {trial}");
			long previous = started;
			var phases = new List<string>(this.checkpoints.Count + 1);
			foreach ((string phase, long timestamp) in this.checkpoints)
			{
				if (timestamp > rendered) break;
				phases.Add(FormatPhase(phase, previous, timestamp));
				previous = timestamp;
			}

			phases.Add(FormatPhase("first frame", previous, rendered));
			this.samples.Add($"{operation} {trial} | {string.Join(" | ", phases)}");
		}

		internal void Report()
		{
			Program.Trace("Phase timings per trial (milliseconds since the preceding checkpoint). Time to first frame can include deferred sizing and rendering.");
			Program.Trace(string.Join("\r\n", this.samples));
		}

		public void Dispose() => this.probe.SetValue(null, null);

		private static string FormatPhase(string phase, long from, long to)
			=> FormattableString.Invariant($"{phase} {Stopwatch.GetElapsedTime(from, to).TotalMilliseconds:F1}");

		private void OnCheckpoint(string phase, long timestamp)
		{
			if (this.collecting) this.checkpoints.Add((phase, timestamp));
		}
	}
}
