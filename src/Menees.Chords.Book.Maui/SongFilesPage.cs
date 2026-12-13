#region Using Directives

using Menees.Chords.Book.Maui.Services;

#endregion

namespace Menees.Chords.Book.Maui;

public sealed partial class SongFilesPage : ContentPage
{
	#region Private Data

	private const double DisabledActionOpacity = 0.4;
	private readonly Guid songId;
	private readonly BookSession session;
	private readonly IWindowsPicker picker;
	private readonly TaskCompletionSource<bool> completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
	private List<SongFileRow> rows = [];
	private bool busy;
	private bool changed;

	#endregion

	#region Public API

	public SongFilesPage(Guid songId, BookSession session, IWindowsPicker picker)
	{
		this.songId = songId;
		this.session = session;
		this.picker = picker;
		this.InitializeComponent();
		this.reveal.IsVisible = OperatingSystem.IsWindows();
		bool hasDestination = session.Database!.Songs.Any(song => song.Id != songId && !song.IsArchived);
		FluentMenuItem[] copyMenu =
		[
			new("Duplicate Sheet", () => this.HandleDuplicate(this, EventArgs.Empty)),
			new(
				"Copy To Another Song…",
				() => this.HandleCopyToSong(this, EventArgs.Empty),
				"Copy the selected sheet to another song in this book",
				IsEnabled: hasDestination),
		];
		this.copy.MenuItems = copyMenu;
		this.heading.Text = session.Database!.Songs.Single(song => song.Id == songId).Title + " — Sheets";
		this.Refresh();
	}

	public Task<bool> Completion => this.completion.Task;

	#endregion

	#region Protected Methods

	protected override bool OnBackButtonPressed()
	{
		this.HandleClose(this, EventArgs.Empty);
		return true;
	}

	#endregion

	#region Private Methods

	private void Refresh(Guid? selectedId = null)
	{
		this.rows = [.. this.session.GetSongFiles(this.songId).Select(file => new SongFileRow(file))];
		this.files.ItemsSource = this.rows;
		this.files.SelectedItem = this.rows.FirstOrDefault(file => file.Id == selectedId);
		this.UpdateActions();
	}

	private void HandleSelectionChanged(object? sender, SelectionChangedEventArgs e) => this.UpdateActions();

	private void UpdateActions()
	{
		SongFileRow? selected = this.files.SelectedItem as SongFileRow;
		int index = selected is null ? -1 : this.rows.IndexOf(selected);
		this.add.IsEnabled = !this.session.Database!.Songs.Single(song => song.Id == this.songId).IsArchived;
		this.copy.IsEnabled = selected is not null;
		this.prefer.IsEnabled = selected is { IsArchived: false } && index > 0;
		this.compare.IsEnabled = this.rows.Count == 2 || (selected is not null && this.rows.Count > 2);
		this.compare.Opacity = this.compare.IsEnabled ? 1 : DisabledActionOpacity;
		this.edit.IsEnabled = selected is { CanEdit: true };
		this.up.IsEnabled = index > 0;
		this.down.IsEnabled = index >= 0 && index + 1 < this.rows.Count;
		this.rename.IsEnabled = selected is not null;
		this.reveal.IsEnabled = selected is not null && this.session.DirectoryPath is not null;
		this.archive.IsEnabled = selected is { IsRecoveryVersion: false };
		this.archive.SetIcon(
			selected is { IsArchived: true } ? "ArchiveArrowBack" : "Archive",
			selected is { IsArchived: true } ? "Restore" : "Archive");
		this.delete.IsEnabled = selected is { IsArchived: true };
	}

	private async void HandleAdd(object? sender, EventArgs e)
		=> await this.RunAsync(async () =>
		{
			IReadOnlyList<string> paths = await this.picker.PickFilesAsync(CancellationToken.None).ConfigureAwait(true);
			int count = paths.Count == 0 ? 0 : await this.session.ImportSongFilesAsync(this.songId, paths).ConfigureAwait(true);
			this.status.Text = $"Added {count:N0} sheet(s). Identical content already in this song is skipped, including archived sheets.";
			return count > 0;
		}).ConfigureAwait(true);

	private async void HandleDuplicate(object? sender, EventArgs e)
	{
		Guid? duplicateId = null;
		await this.RunAsync(
			async () =>
			{
				SongFileRow selected = (SongFileRow)this.files.SelectedItem;
				duplicateId = await this.session.DuplicateSongFileAsync(this.songId, selected.Id).ConfigureAwait(true);
				this.status.Text = "Sheet duplicated.";
				return true;
			},
			() => duplicateId).ConfigureAwait(true);
	}

	private async void HandleCopyToSong(object? sender, EventArgs e)
		=> await this.RunAsync(async () =>
		{
			SongFileRow selected = (SongFileRow)this.files.SelectedItem;
			SheetCopyPage.Destination? destination = await SheetCopyPage.ChooseAsync(this, this.session, this.songId, selected.Name).ConfigureAwait(true);
			if (destination is not null)
			{
				await this.session.CopySongFileToSongAsync(this.songId, selected.Id, destination.Id).ConfigureAwait(true);
				this.status.Text = $"Copied {selected.Name} to {destination.Title}.";
			}

			return destination is not null;
		}).ConfigureAwait(true);

	private async void HandleReveal(object? sender, EventArgs e)
		=> await this.RunAsync(async () =>
		{
			SongFileRow selected = (SongFileRow)this.files.SelectedItem;
			string folder = this.session.DirectoryPath ?? throw new InvalidOperationException("The book folder is unavailable.");
			await this.picker.ShowFileInExplorerAsync(Path.Combine(folder, selected.ManagedFileName), CancellationToken.None).ConfigureAwait(true);
			return false;
		}).ConfigureAwait(true);

	private async void HandlePrefer(object? sender, EventArgs e) => await this.MoveAsync(1, relative: false).ConfigureAwait(true);

	private async void HandleCompare(object? sender, EventArgs e)
		=> await this.RunAsync(async () =>
		{
			bool automaticPair = this.rows.Count == 2;
			SongFileRow? left = automaticPair ? this.rows[0] : this.files.SelectedItem as SongFileRow;
			SongFileRow? right = automaticPair ? this.rows[1] : null;
			if (left is not null && !automaticPair && this.rows.Count > 2)
			{
				SongFileRow[] other = [.. this.rows.Where(row => row.Id != left.Id)];
				string[] choices = [.. other.Select((row, index) => $"{index + 1}. {row.Name} — {row.Details}")];
				string? selected = await this.DisplayActionSheetAsync("Compare with which sheet?", "Cancel", null, choices).ConfigureAwait(true);
				int index = Array.IndexOf(choices, selected);
				right = index >= 0 ? other[index] : null;
			}

			bool result = false;
			if (left is not null && right is not null)
			{
				var comparison = await this.session.CompareSongVersionsAsync(this.songId, left.Id, right.Id).ConfigureAwait(true);
				SongVersionComparisonPage page = new(comparison.WithChronologicalOrder(), this.session);
				await ScreenNavigation.PushAsync(this, page).ConfigureAwait(true);
				result = await page.Completion.ConfigureAwait(true);
			}

			return result;
		}).ConfigureAwait(true);

	private async void HandleEdit(object? sender, EventArgs e)
		=> await this.RunAsync(async () =>
		{
			SongFileRow selected = (SongFileRow)this.files.SelectedItem;
			var document = await this.session.GetSongFileEditAsync(this.songId, selected.Id).ConfigureAwait(true);
			SongEditorPage editor = new(document, this.session);
			await ScreenNavigation.PushAsync(this, editor).ConfigureAwait(true);
			return await editor.Completion.ConfigureAwait(true);
		}).ConfigureAwait(true);

	private async void HandleUp(object? sender, EventArgs e) => await this.MoveAsync(-1, relative: true).ConfigureAwait(true);

	private async void HandleDown(object? sender, EventArgs e) => await this.MoveAsync(1, relative: true).ConfigureAwait(true);

	private Task MoveAsync(int position, bool relative)
		=> this.RunAsync(async () =>
		{
			SongFileRow selected = (SongFileRow)this.files.SelectedItem;
			int target = relative ? this.rows.IndexOf(selected) + 1 + position : position;
			await this.session.SetSongFilePositionAsync(this.songId, selected.Id, target).ConfigureAwait(true);
			this.status.Text = "Sheet order saved.";
			return true;
		});

	private async void HandleRename(object? sender, EventArgs e)
		=> await this.RunAsync(async () =>
		{
			SongFileRow selected = (SongFileRow)this.files.SelectedItem;
			string? name = await this.DisplayPromptAsync(
				"Rename Sheet",
				"Enter a sheet name. The file type is retained.",
				initialValue: System.IO.Path.GetFileNameWithoutExtension(selected.Name)).ConfigureAwait(true);
			bool rename = !string.IsNullOrWhiteSpace(name);
			if (rename)
			{
				await this.session.RenameSongFileAsync(this.songId, selected.Id, name!).ConfigureAwait(true);
				this.status.Text = "Sheet renamed.";
			}

			return rename;
		}).ConfigureAwait(true);

	private async void HandleArchive(object? sender, EventArgs e)
		=> await this.RunAsync(async () =>
		{
			SongFileRow selected = (SongFileRow)this.files.SelectedItem;
			await this.session.SetSongFileArchivedAsync(this.songId, selected.Id, !selected.IsArchived).ConfigureAwait(true);
			this.status.Text = selected.IsArchived ? "Sheet restored." : "Sheet archived. Its content is retained.";
			return true;
		}).ConfigureAwait(true);

	private async void HandleDelete(object? sender, EventArgs e)
		=> await this.RunAsync(async () =>
		{
			SongFileRow selected = (SongFileRow)this.files.SelectedItem;
			bool confirmed = await this.DisplayAlertAsync(
				selected.IsRecoveryVersion ? "Delete recovery sheet?" : "Delete archived sheet?",
				$"Permanently delete {selected.Name}? Setlist and instrument preferences for this sheet will use their default instead. This cannot be undone.",
				"Delete Permanently",
				"Cancel").ConfigureAwait(true);
			if (confirmed)
			{
				await this.session.DeleteArchivedSongFileAsync(this.songId, selected.Id).ConfigureAwait(true);
				this.status.Text = selected.IsRecoveryVersion ? "Recovery sheet permanently deleted." : "Archived sheet permanently deleted.";
			}

			return confirmed;
		}).ConfigureAwait(true);

	private async Task RunAsync(Func<Task<bool>> operation, Func<Guid?>? newSelection = null)
	{
		if (!this.busy)
		{
			this.busy = true;
			this.actions.IsEnabled = false;
			this.files.IsEnabled = false;
			Guid? selectedId = (this.files.SelectedItem as SongFileRow)?.Id;
			try
			{
				if (await operation().ConfigureAwait(true))
				{
					this.changed = true;
					this.Refresh(newSelection?.Invoke() ?? selectedId);
				}
			}
#pragma warning disable CA1031 // Report file operations at the UI boundary and retain the open management view.
			catch (Exception exception)
			{
				this.status.Text = exception.Message;
				this.Refresh(selectedId);
			}
#pragma warning restore CA1031
			finally
			{
				this.files.IsEnabled = true;
				this.actions.IsEnabled = true;
				this.busy = false;
			}
		}
	}

	private async void HandleClose(object? sender, EventArgs e)
	{
		if (!this.busy)
		{
			await this.Navigation.PopAsync().ConfigureAwait(true);
			this.completion.TrySetResult(this.changed);
		}
	}

	#endregion
}
