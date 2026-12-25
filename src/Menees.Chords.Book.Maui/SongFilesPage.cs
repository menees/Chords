#region Using Directives

using Menees.Chords.Book.Maui.Services;
using Menees.Chords.Db;

#endregion

namespace Menees.Chords.Book.Maui;

public sealed partial class SongFilesPage : ContentPage
{
	#region Private Data

	internal const string SingleSheetTitle = "Manage Sheet";
	internal const string MultipleSheetsTitle = "Manage Sheets";

	private readonly Guid songId;
	private readonly string songTitle;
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
		this.songTitle = session.Database!.Songs.Single(song => song.Id == songId).Title;
		this.Refresh();
	}

	public Task<bool> Completion => this.completion.Task;

	internal static string GetTitle(int count) => count == 1 ? SingleSheetTitle : MultipleSheetsTitle;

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
		this.Title = GetTitle(this.rows.Count);
		this.heading.Text = this.songTitle + " — " + this.Title;
		this.preview.IsVisible = this.rows.Count > 1;
		this.files.ItemsSource = this.rows;
		this.status.Text ??= this.rows.Count > 1 ? "Use Compare Sheets to review an archived or recovered version." : null;
		this.files.SelectedItem = this.rows.FirstOrDefault(file => file.Id == selectedId);
		this.UpdateActions();
	}

	private void HandleSelectionChanged(object? sender, SelectionChangedEventArgs e) => this.UpdateActions();

	private void UpdateActions()
	{
		SongFileRow? selected = this.files.SelectedItem as SongFileRow;
		this.preview.IsEnabled = this.preview.IsVisible && selected is not null;
		this.compare.IsVisible = this.compare.IsEnabled = this.rows.Count == 2 || (selected is not null && this.rows.Count > 2);
		this.edit.IsEnabled = selected is { CanEdit: true };
		this.rename.IsEnabled = selected is not null;
		this.reveal.IsEnabled = selected is not null && this.session.DirectoryPath is not null;
		this.restore.IsVisible = this.restore.IsEnabled = selected is not null && this.rows.All(row => row.IsArchived || row.IsRecoveryVersion);
		this.delete.IsVisible = this.delete.IsEnabled = selected is { IsArchived: true };
	}

	private async void HandleReveal(object? sender, EventArgs e)
		=> await this.RunAsync(async () =>
		{
			SongFileRow selected = (SongFileRow)this.files.SelectedItem;
			string folder = this.session.DirectoryPath ?? throw new InvalidOperationException("The book folder is unavailable.");
			await this.picker.ShowFileInExplorerAsync(Path.Combine(folder, selected.ManagedFileName), CancellationToken.None).ConfigureAwait(true);
			return false;
		}).ConfigureAwait(true);

	private async void HandlePreview(object? sender, EventArgs e)
		=> await this.RunAsync(async () =>
		{
			SongFileRow selected = (SongFileRow)this.files.SelectedItem;
			SheetPreviewPage page = new(this.session, this.songId, selected.Id, selected.Name);
			await ScreenNavigation.PushAsync(this, page).ConfigureAwait(true);
			return false;
		}).ConfigureAwait(true);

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

	private async void HandleRename(object? sender, EventArgs e)
		=> await this.RunAsync(async () =>
		{
			SongFileRow selected = (SongFileRow)this.files.SelectedItem;
			string? name = await this.DisplayPromptAsync(
				"Rename Sheet",
				"Enter a sheet name. The file type is retained.",
				initialValue: System.IO.Path.GetFileNameWithoutExtension(
					PortableManagedFileName.GetDisplayName(selected.ManagedFileName, selected.Id))).ConfigureAwait(true);
			bool rename = !string.IsNullOrWhiteSpace(name);
			if (rename)
			{
				await this.session.RenameSongFileAsync(this.songId, selected.Id, name!).ConfigureAwait(true);
				this.status.Text = "Sheet renamed.";
			}

			return rename;
		}).ConfigureAwait(true);

	private async void HandleRestore(object? sender, EventArgs e)
		=> await this.RunAsync(async () =>
		{
			SongFileRow selected = (SongFileRow)this.files.SelectedItem;
			await this.session.RestoreSheetAsync(this.songId, selected).ConfigureAwait(true);
			this.status.Text = "Sheet restored.";
			return true;
		}).ConfigureAwait(true);

	private async void HandleDelete(object? sender, EventArgs e)
		=> await this.RunAsync(async () =>
		{
			SongFileRow selected = (SongFileRow)this.files.SelectedItem;
			bool confirmed = await this.DisplayAlertAsync(
				selected.IsRecoveryVersion ? "Delete recovery sheet?" : "Delete archived sheet?",
				$"Permanently delete {selected.Name}? This cannot be undone.",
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
