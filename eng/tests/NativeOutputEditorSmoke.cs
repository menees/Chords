using System.Reflection;
using System.Text;
using Menees.Chords.Book.Maui;
using Menees.Chords.Db;
using Menees.Chords.Sync;
using static SetlistSmoke.SmokeMauiApp;
using MauiProgressBar = Microsoft.Maui.Controls.ProgressBar;
using NativeProgressBar = Microsoft.UI.Xaml.Controls.ProgressBar;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace SetlistSmoke;

internal static class NativeOutputEditorSmoke
{
	public static async Task RunAsync(Microsoft.Maui.Controls.Window window, BookSession session, FileSystemBookStore store, BookLocation location)
	{
		Program.Trace("Verify native output follows text changes after layout");
		OutputEditor editor = new() { Text = Lines(150) };
		ContentPage page = new() { Content = new Microsoft.Maui.Controls.Grid { Children = { editor } } };
		window.Page = page;
		await WaitAsync(() => editor.Handler?.PlatformView is TextBox { IsLoaded: true });
		TextBox text = (TextBox)editor.Handler!.PlatformView!;
		ScrollViewer? scroll = null;
		await WaitAsync(() => (scroll = FindScrollViewer(text)) is { ScrollableHeight: > 0 });
		await WaitAsync(() => AtBottom(scroll!));
		if (!text.IsReadOnly) throw new Exception("Sync output must remain read-only.");

		scroll!.ChangeView(null, 0, null, disableAnimation: true);
		await WaitAsync(() => scroll.VerticalOffset == 0);
		await Task.Delay(150);
		if (scroll.VerticalOffset != 0) throw new Exception("Idle output prevents reading older lines.");
		editor.Text += "\nAppended line";
		await WaitAsync(() => text.Text.EndsWith("Appended line") && AtBottom(scroll));

		scroll.ChangeView(null, 0, null, disableAnimation: true);
		await WaitAsync(() => scroll.VerticalOffset == 0);
		editor.Text = Lines(400) + "\nCompleted synthetic sync.";
		await WaitAsync(() => text.Text.EndsWith("Completed synthetic sync.") && AtBottom(scroll));
		double beforeBurst = scroll.ScrollableHeight;
		for (int index = 0; index < 50; index++) editor.Text += "\nBurst " + index;
		await WaitAsync(() => text.Text.EndsWith("Burst 49") && scroll.ScrollableHeight > beforeBurst && AtBottom(scroll));
		editor.Text = string.Empty;
		await WaitAsync(() => text.Text.Length == 0 && scroll.ScrollableHeight == 0 && scroll.VerticalOffset == 0);
		editor.Text = "Short report\nCompleted.";
		await WaitAsync(() => text.Text.EndsWith("Completed.") && scroll.VerticalOffset == 0);
		editor.Text = Lines(200);
		await WaitAsync(() => scroll.ScrollableHeight > 0 && AtBottom(scroll));
		Program.Trace($"Output scrolling passed: offset {scroll.VerticalOffset}; bottom {scroll.ScrollableHeight}.");
		await VerifySharedSyncPageAsync(window, session, store, location);
	}

	private static async Task VerifySharedSyncPageAsync(
		Microsoft.Maui.Controls.Window window, BookSession session, FileSystemBookStore store, BookLocation location)
	{
		using TestCloudConnection connection = new();
		CloudSyncPage page = new(session, connection);
		window.Page = page;
		const BindingFlags PrivateInstance = BindingFlags.Instance | BindingFlags.NonPublic;
		object? Field(string name) => typeof(CloudSyncPage).GetField(name, PrivateInstance)!.GetValue(page);
		object? Call(string name, params object?[] args) => typeof(CloudSyncPage).GetMethod(name, PrivateInstance)!.Invoke(page, args);
		await WaitAsync(() => Field("loaded") is true && Field("operation") is null);
		MauiProgressBar bar = (MauiProgressBar)Field("transferBar")!;
		OutputEditor report = (OutputEditor)Field("report")!;
		Label status = (Label)Field("status")!;
		Check(page.Title == "Test Cloud" && ((FluentIconButton)Field("connect")!).Description == "Reconnect Test Cloud",
			"Shared sync page did not use provider labels");

		report.Text = Lines(20);
		report.Focus();
		TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
		IProgress<BookSyncProgress>? progress = null;
		Task running = (Task)Call("RunAsync", (Func<CancellationToken, Task>)(_ =>
		{
			Call("SelectSyncSteps");
			progress = (IProgress<BookSyncProgress>)Call("CreateTransferProgress")!;
			return release.Task;
		}))!;
		async Task VerifyPhaseAsync(BookSyncPhase phase, string message, int step, int steps, int? done = null, int? total = null)
		{
			progress!.Report(new(message, done, total) { Phase = phase });
			double expected = (step - 1 + (done is int count ? (double)count / total!.Value : 0)) / steps;
			await WaitAsync(() => bar.IsVisible && Math.Abs(bar.Progress - expected) < 0.0001
				&& status.Text == $"Step {step} of {steps} · {message}");
			Check(!((ActivityIndicator)Field("working")!).IsRunning, "A sync phase switched to the spinner");
		}

		try
		{
			await VerifyPhaseAsync(BookSyncPhase.Connecting, "Checking sign-in", 1, 9);
			await VerifyPhaseAsync(BookSyncPhase.Comparing, "Comparing", 2, 9);
			await VerifyPhaseAsync(BookSyncPhase.PreparingSheets, "Prepared 2 of 2", 3, 9, 2, 2);
			await VerifyPhaseAsync(BookSyncPhase.UploadingSheets, "Uploaded 63 of 159", 4, 9, 63, 159);
			var target = (ICloudReplica)await connection.OpenBookAsync(session.Database!.Id, CancellationToken.None);
			var states = new ReplicaStateStore(Path.Combine(connection.StateDirectory, "ReviewFixture"));
			using (ReplicaStateLease lease = states.Acquire(new(session.Database.Id, session.DeviceId, target.Identity)))
			{
				BookSyncPreview preview = await BookSyncCoordinator.PreviewAsync(store, location, target, lease, SyncDirection.TwoWay, Guid.Empty);
				string review = (string)Call("CreateReviewText", preview, false)!;
				await VerifyLongTransferReportAsync(page, report, review);
			}

			await VerifyPhaseAsync(BookSyncPhase.SavingCloud, "Saving the cloud book…", 5, 9);
			await VerifyPhaseAsync(BookSyncPhase.CleaningCloud, "Removing obsolete cloud sheets: 3 of 6 files removed.", 6, 9, 3, 6);
			progress!.Report(new("Late upload") { Phase = BookSyncPhase.UploadingSheets });
			await Task.Delay(60);
			Check(Math.Abs(bar.Progress - (5.5 / 9)) < 0.0001 && status.Text.Contains("3 of 6"), "A stale phase moved the bar backward");
			await WaitAsync(() => bar.Handler?.PlatformView is NativeProgressBar { IsLoaded: true });
			NativeProgressBar native = (NativeProgressBar)bar.Handler!.PlatformView!;
			await WaitAsync(() => FindElement(native, "DeterminateProgressBarIndicator") is { ActualHeight: >= 9 });
			Check(FindElement(native, "ProgressBarTrack") is { ActualHeight: >= 9 }, "Native progress track is too thin");
			Check(((Microsoft.Maui.Controls.Grid)page.Content).Children.Cast<Microsoft.Maui.Controls.View>()
				.Single(child => child is VerticalStackLayout stack && stack.Children.Contains(bar)) is View panel
				&& Microsoft.Maui.Controls.Grid.GetRow(panel) < Microsoft.Maui.Controls.Grid.GetRow(report), "Progress must be above the report");
			Check(status.Text.Contains("3 of 6"), "Progress count was not shown beside the bar");
			await CaptureAsync(page, "cloud-cleanup-progress.png");
			await VerifyPhaseAsync(BookSyncPhase.SavingDevice, "Saving this device’s book…", 7, 9);
			await VerifyPhaseAsync(BookSyncPhase.SavingState, "Saving sync state…", 8, 9);
			await VerifyPhaseAsync(BookSyncPhase.Finishing, "Refreshing this device’s book…", 9, 9);
		}
		finally
		{
			release.TrySetResult();
			await running;
		}

		Check(!bar.IsVisible, "A completed operation left the bar visible");
		Picker direction = (Picker)Field("direction")!;
		direction.SelectedIndex = (int)SyncDirection.UpdateThisDevice;
		IProgress<BookSyncProgress> oldProgress = progress!;
		release = new(TaskCreationOptions.RunContinuationsAsynchronously);
		running = (Task)Call("RunAsync", (Func<CancellationToken, Task>)(_ =>
		{
			Call("SelectSyncSteps");
			progress = (IProgress<BookSyncProgress>)Call("CreateTransferProgress")!;
			return release.Task;
		}))!;
		try
		{
			await VerifyPhaseAsync(BookSyncPhase.Connecting, "Checking sign-in", 1, 6);
			await VerifyPhaseAsync(BookSyncPhase.Comparing, "Reading the cloud book…", 2, 6);
			await VerifyPhaseAsync(BookSyncPhase.PreparingSheets, "Downloaded 1 of 2", 3, 6, 1, 2);
			oldProgress.Report(new("Late progress from the previous run") { Phase = BookSyncPhase.Finishing });
			progress!.Report(new("A writable-only step") { Phase = BookSyncPhase.SavingCloud });
			progress.Report(new("Earlier sheet count", 0, 2) { Phase = BookSyncPhase.PreparingSheets });
			await Task.Delay(60);
			Check(Math.Abs(bar.Progress - (2.5 / 6)) < 0.0001 && status.Text.Contains("Downloaded 1 of 2"), "Unexpected progress replaced the active download step");
			await VerifyPhaseAsync(BookSyncPhase.SavingDevice, "Saving the downloaded book…", 4, 6);
			await VerifyPhaseAsync(BookSyncPhase.SavingState, "Saving sync state…", 5, 6);
			await VerifyPhaseAsync(BookSyncPhase.Finishing, "Opening the downloaded book…", 6, 6);
			await CaptureAsync(page, "cloud-download-progress.png");
		}
		finally
		{
			release.TrySetResult();
			await running;
		}

		Check(!bar.IsVisible, "A completed download left the bar visible");
		direction.SelectedIndex = (int)SyncDirection.TwoWay;
		var apply = (FluentIconButton)Field("apply")!;
		((IButtonController)apply).SendClicked();
		await WaitAsync(() => Field("operation") is null);
		Check(report.Text?.Contains("Completed") == true && report.Text.Contains("from Test Cloud") && !bar.IsVisible,
			"Shared cloud sync report or completed UI is incorrect: " + status.Text);
		((IButtonController)apply).SendClicked();
		await WaitAsync(() => Field("operation") is null);
		Check(status.Text.StartsWith("Already up to date.", StringComparison.Ordinal) && !bar.IsVisible, "No-op sync UI: " + status.Text);
		await CaptureAsync(page, "cloud-sync-idle.png");
		await VerifyAssignmentSyncAsync(page, session, store, location, connection, apply, report, status);

		ChordDatabase local = ChordDatabase.Create("Disposable conflict", session.DeviceId, DateTimeOffset.UtcNow);
		Guid songId = Guid.NewGuid();
		local.Songs.Add(new() { Id = songId, Title = "Practice Song" });
		ChordDatabase cloud = DatabaseJson.Deserialize(DatabaseJson.Serialize(local));
		BookMergeBase baseline = BookSyncMerger.CreateBase(local);
		local.Songs[0].Title = "Edited Practice Song";
		cloud.Songs.Clear();
		cloud.Tombstones.Add(new() { EntityType = nameof(Song), EntityId = songId });
		await (Task)Call("RunAsync", (Func<CancellationToken, Task>)(_ =>
		{
			BookSyncMerger.Merge(local, cloud, baseline, SyncDirection.TwoWay, session.DeviceId, DateTimeOffset.UtcNow);
			return Task.CompletedTask;
		}))!;
		Check(status.Text.Contains("See the report", StringComparison.Ordinal) && report.Text.Contains("Edited Practice Song", StringComparison.Ordinal)
			&& report.Text.Contains("Deleted on one replica", StringComparison.Ordinal) && !bar.IsVisible,
			"The blocked sync report did not identify the delete-versus-edit conflict");
		await CaptureAsync(page, "cloud-sync-blocked.png");
		Program.Trace("Shared sync page passed nine writable and six download steps, stale update rejection, native track and completion checks with the fake provider.");
	}

	private static async Task VerifyAssignmentSyncAsync(
		CloudSyncPage page, BookSession session, FileSystemBookStore store, BookLocation location, TestCloudConnection connection,
		FluentIconButton apply, OutputEditor report, Label status)
	{
		string prev = await store.ReadDatabaseJsonAsync(location);
		ChordDatabase local = DatabaseJson.Deserialize(prev);
		ICloudReplica replica = await connection.OpenBookAsync(local.Id, CancellationToken.None);
		CloudBookSnapshot snapshot = (await CloudBookReader.ReadAsync(replica))!;
		Guid song = local.Songs.Single(item => item.Title == "Alpha").Id;
		Guid acoustic = local.InstrumentProfiles.Single(item => item.Name == "Acoustic Guitar").Id;
		Guid electric = local.InstrumentProfiles.Single(item => item.Name == "Electric Guitar").Id;
		foreach ((ChordDatabase catalog, int transpose) in new[] { (local, 2), (snapshot.Database, 4) })
		{
			catalog.SongInstrumentSettings.Add(new() { Id = Guid.NewGuid(), SongId = song, InstrumentProfileId = acoustic });
			catalog.SongInstrumentSettings.Add(new() { Id = Guid.NewGuid(), SongId = song, InstrumentProfileId = electric, TransposeSemitones = transpose });
		}

		snapshot.Database.Songs.Add(new() { Id = Guid.NewGuid(), Title = "Unrelated cloud song" });
		await store.CommitMetadataAsync(location, prev, local);
		using MemoryStream catalogBytes = new(Encoding.UTF8.GetBytes(DatabaseJson.Serialize(snapshot.Database)));
		await replica.ReplaceAsync(snapshot.DatabaseItem.Id, snapshot.DatabaseItem.Version, catalogBytes, CancellationToken.None);

		((IButtonController)apply).SendClicked();
		await WaitAsync(() => apply.IsEnabled && status.Text.StartsWith("Sync completed", StringComparison.Ordinal));
		Check(report.Text.Contains("Song “Alpha” · Electric Guitar — use this device.", StringComparison.Ordinal)
			&& report.Text.Contains("Consolidated identical instrument assignments (1)", StringComparison.Ordinal)
			&& report.Text.Contains("Alpha · Acoustic Guitar", StringComparison.Ordinal), "Completed sync did not name the assignment conflict and consolidation");
		Check(session.Database!.Songs.Any(item => item.Title == "Unrelated cloud song")
			&& session.Database.SongInstrumentSettings.Single(item => item.SongId == song && item.InstrumentProfileId == electric).TransposeSemitones == 2,
			"Sync did not keep the local instrument options and apply the unrelated cloud addition");
		await CaptureAsync(page, "cloud-sync-instrument-assignments.png");
		Program.Trace("Two-Way assignment sync retained local options, consolidated an identical assignment, and imported an unrelated catalog change.");

		prev = await store.ReadDatabaseJsonAsync(location);
		local = DatabaseJson.Deserialize(prev);
		snapshot = (await CloudBookReader.ReadAsync(replica))!;
		Guid acousticAssignment = local.SongInstrumentSettings.Single(item => item.SongId == song && item.InstrumentProfileId == acoustic).Id;
		Guid electricAssignment = local.SongInstrumentSettings.Single(item => item.SongId == song && item.InstrumentProfileId == electric).Id;
		local.SongInstrumentSettings.RemoveAll(item => item.Id == acousticAssignment);
		local.Tombstones.Add(new() { EntityType = nameof(SongInstrumentSetting), EntityId = acousticAssignment });
		local.SongInstrumentSettings.Single(item => item.Id == electricAssignment).TransposeSemitones = 6;
		snapshot.Database.SongInstrumentSettings.RemoveAll(item => item.Id == electricAssignment);
		snapshot.Database.Tombstones.Add(new() { EntityType = nameof(SongInstrumentSetting), EntityId = electricAssignment });
		snapshot.Database.SongInstrumentSettings.Single(item => item.Id == acousticAssignment).TransposeSemitones = 5;
		await store.CommitMetadataAsync(location, prev, local);
		using MemoryStream editedCatalog = new(Encoding.UTF8.GetBytes(DatabaseJson.Serialize(snapshot.Database)));
		await replica.ReplaceAsync(snapshot.DatabaseItem.Id, snapshot.DatabaseItem.Version, editedCatalog, CancellationToken.None);
		((IButtonController)apply).SendClicked();
		await WaitAsync(() => apply.IsEnabled && report.Text.Contains("kept this device’s edited assignment", StringComparison.Ordinal));
		Check(status.Text.StartsWith("Sync completed", StringComparison.Ordinal)
			&& report.Text.Contains("Alpha” · Electric Guitar — kept this device’s edited assignment", StringComparison.Ordinal)
			&& report.Text.Contains("Alpha” · Acoustic Guitar — kept this device’s removal", StringComparison.Ordinal)
			&& !report.Text.Contains("Consolidated identical instrument assignments", StringComparison.Ordinal),
			"Completed sync did not report both assignment deletion resolutions");
		await CaptureAsync(page, "cloud-sync-instrument-deletions.png");
		Program.Trace("Two-Way assignment deletion conflicts kept both local choices and appeared in the completed report.");

		prev = await store.ReadDatabaseJsonAsync(location);
		local = DatabaseJson.Deserialize(prev);
		snapshot = (await CloudBookReader.ReadAsync(replica))!;
		Guid unknownAssignment = Guid.NewGuid();
		local.Tombstones.Add(new() { EntityType = nameof(SongInstrumentSetting), EntityId = unknownAssignment });
		snapshot.Database.SongInstrumentSettings.Add(new()
		{
			Id = unknownAssignment, SongId = song, InstrumentProfileId = acoustic, TransposeSemitones = 7,
		});
		snapshot.Database.Songs.Add(new() { Id = Guid.NewGuid(), Title = "Cloud song alongside skipped assignment" });
		await store.CommitMetadataAsync(location, prev, local);
		using MemoryStream unknownCatalog = new(Encoding.UTF8.GetBytes(DatabaseJson.Serialize(snapshot.Database)));
		await replica.ReplaceAsync(snapshot.DatabaseItem.Id, snapshot.DatabaseItem.Version, unknownCatalog, CancellationToken.None);
		((IButtonController)apply).SendClicked();
		await WaitAsync(() => apply.IsEnabled && status.Text.Contains("Skipped 1 assignment", StringComparison.Ordinal));
		Check(status.Text.StartsWith("Sync completed", StringComparison.Ordinal)
			&& report.Text.Contains("Song “Alpha” · Acoustic Guitar — skipped this assignment", StringComparison.Ordinal)
			&& report.Text.Contains("no prior sync record", StringComparison.Ordinal)
			&& report.Text.Contains("Completed", StringComparison.Ordinal), "Completed sync did not name the skipped assignment");
		ChordDatabase saved = session.Database!;
		Check(saved.Songs.Any(item => item.Title == "Cloud song alongside skipped assignment")
			&& saved.SongInstrumentSettings.All(item => item.Id != unknownAssignment)
			&& saved.Tombstones.Any(item => item.EntityId == unknownAssignment), "Sync did not preserve the local choice and import the other song");
		snapshot = (await CloudBookReader.ReadAsync(replica))!;
		Check(snapshot.Database.SongInstrumentSettings.Single(item => item.Id == unknownAssignment).TransposeSemitones == 7
			&& snapshot.Database.Tombstones.All(item => item.EntityId != unknownAssignment), "Sync changed the skipped assignment on the cloud replica");
		await CaptureAsync(page, "cloud-sync-skipped-assignment.png");
		Program.Trace("Two-Way sync skipped an assignment without a prior record and imported the unrelated song.");
	}

	private static async Task VerifyLongTransferReportAsync(ContentPage page, OutputEditor report, string review)
	{
		string rows = string.Join("\r\n", Enumerable.Range(1, 159).Select(index =>
			$"  • Song {index:D3} — Synthetic Artist · Current sheet: Song {index:D3}.cho"));
		string lastLine = review.TrimEnd().Split('\n')[^1].Trim();
		report.Text = $"Synthetic sheet transfers\r\n{rows}\r\n\r\n{review}";
		await WaitAsync(() => report.Handler?.PlatformView is TextBox { IsLoaded: true });
		var text = (TextBox)report.Handler!.PlatformView!;
		await WaitAsync(() => FindScrollViewer(text) is { ScrollableHeight: > 0 });
		ScrollViewer scroll = FindScrollViewer(text)!;
		await WaitAsync(() => AtBottom(scroll));
		scroll.ChangeView(null, 0, null, disableAnimation: true);
		await WaitAsync(() => scroll.VerticalOffset == 0);
		scroll.ChangeView(null, scroll.ScrollableHeight, null, disableAnimation: true);
		await WaitAsync(() => AtBottom(scroll));
		int last = text.Text.LastIndexOf(lastLine, StringComparison.Ordinal);
		Check(last >= 0, "The ongoing report lost its last row");
		var row = text.GetRectFromCharacterIndex(last, trailingEdge: false);
		double visibleTop = scroll.TransformToVisual(text).TransformPoint(new(0, 0)).Y;
		double visibleBottom = Math.Min(text.ActualHeight, visibleTop + scroll.ViewportHeight);
		double clearance = visibleBottom - (row.Bottom - scroll.VerticalOffset);
		Program.Trace($"Ongoing report viewport {scroll.ViewportHeight:F1} DIP, scroll {scroll.VerticalOffset:F1}/{scroll.ScrollableHeight:F1}, "
			+ $"final row height {row.Height:F1}, clearance {clearance:F1} DIP.");
		await CaptureAsync(page, "cloud-upload-long-report.png");
		Check(row.Height > 0 && row.Top - scroll.VerticalOffset >= visibleTop && clearance >= 8,
			"The ongoing report must scroll far enough to leave clearance below its last line");
	}

	private static FrameworkElement? FindElement(DependencyObject root, string name)
	{
		if (root is FrameworkElement element && element.Name == name) return element;
		for (int index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
			if (FindElement(VisualTreeHelper.GetChild(root, index), name) is { } child) return child;
		return null;
	}

	private sealed class TestCloudConnection : ICloudSyncConnection
	{
		private readonly InMemoryCloudReplica replica = new(new("test", "disposable-account", "disposable-folder"));
		public string ProviderName => "Test Cloud";
		public string AccountLabel => "Test account";
		public string AccountName => "disposable-account";
		public bool IsConnected => this.replica.IsAuthenticated;
		public string StateDirectory => Path.Combine(AppContext.BaseDirectory, "disposable-cloud-state");
		public int MaximumConcurrentTransfers => 1;
		public Task LoadAsync(CancellationToken token) => this.replica.AuthenticateAsync(token);
		public Task EnsureConnectedAsync(CancellationToken token) => this.replica.AuthenticateAsync(token);
		public Task ConnectAsync(CancellationToken token) => this.replica.AuthenticateAsync(token);
		public Task DisconnectAsync(CancellationToken token) => this.replica.DisconnectAsync(token);
		public Task<IReadOnlyList<CloudBookChoice>> ListBooksAsync(CancellationToken token) => Task.FromResult<IReadOnlyList<CloudBookChoice>>([]);
		public Task<ICloudReplica> OpenBookAsync(Guid bookId, CancellationToken token) => Task.FromResult<ICloudReplica>(this.replica);
		public ICloudReplica OpenFolder(string folderId) => this.replica;
		public void Dispose() { }
	}

	private static string Lines(int count) => string.Join("\n", Enumerable.Range(1, count).Select(index => $"Synthetic sync output line {index}"));
	private static bool AtBottom(ScrollViewer scroll) => Math.Abs(scroll.VerticalOffset - scroll.ScrollableHeight) < 1;
	private static ScrollViewer? FindScrollViewer(DependencyObject element)
	{
		if (element is ScrollViewer viewer) return viewer;
		for (int index = 0; index < VisualTreeHelper.GetChildrenCount(element); index++)
			if (FindScrollViewer(VisualTreeHelper.GetChild(element, index)) is ScrollViewer child) return child;
		return null;
	}
	private static async Task WaitAsync(Func<bool> ready)
	{
		for (int index = 0; index < 250; index++) { if (ready()) return; await Task.Delay(20); }
		throw new Exception("Native output did not reach the expected scroll position.");
	}
}
