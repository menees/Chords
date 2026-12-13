#region Using Directives

using Menees.Chords.Book.Application;
using Menees.Chords.Book.Maui.Platforms.Windows;

#endregion

namespace Menees.Chords.Book.Maui;

public partial class MainPage
{
	#region Options Menu

	private static async Task ShowOptionsGroupAsync(Page owner, OptionsGroupPage group)
	{
		await ScreenNavigation.PushAsync(owner, group).ConfigureAwait(true);
		await group.Completion.ConfigureAwait(true);
	}

	private async void HandleOptionsClicked(object? sender, EventArgs e)
		=> await this.RunBookMutationAsync(async () =>
		{
			OptionsGroupPage menu = new("Options");
			bool resume = false;
			menu.AddAction("Resume Last Performance", () =>
			{
				resume = true;
				return menu.PopAsync(CancellationToken.None);
			});

			menu.AddSection("Display and Editing");
			menu.AddAction("Display Settings", () => this.ShowChartDisplayAsync(menu));
			menu.AddAction("Song Columns", () => this.ManageSongColumnsAsync(menu));
			menu.AddAction("App and Editor", () => ShowOptionsGroupAsync(menu, new AppEditorOptionsPage(this.session)));
			this.AddPerformanceOptions(menu);
			this.AddBookOptions(menu);
			await ShowOptionsGroupAsync(this, menu).ConfigureAwait(true);
			if (resume)
			{
				await this.ResumeLastPerformanceAsync().ConfigureAwait(true);
			}
		}).ConfigureAwait(true);

	private void AddPerformanceOptions(OptionsGroupPage options)
	{
		options.AddSection("Performance");
		options.AddSubsection("Book Defaults");
		options.AddAction("Instruments", async () =>
		{
			InstrumentSettingsPage page = new(this.session);
			await ScreenNavigation.PushAsync(options, page).ConfigureAwait(true);
			await page.Completion.ConfigureAwait(true);
			if (page.RenamedInstrument)
			{
				this.RefreshCatalogAfterEdit("Instrument renamed.", refreshSetlistOverview: false);
			}
		});
		options.AddAction("Metronome Defaults", async () =>
		{
			MetronomePage page = new(null, this.session, this.metronome);
			await ScreenNavigation.PushAsync(options, page).ConfigureAwait(true);
			await page.Completion.ConfigureAwait(true);
		});

		options.AddSubsection("Controls");
		options.AddAction("Keyboard and Pedals", async () =>
		{
			PerformanceInputPage page = new(this.session);
			await ScreenNavigation.PushAsync(options, page).ConfigureAwait(true);
			await page.Completion.ConfigureAwait(true);
		});
	}

	private void AddBookOptions(OptionsGroupPage options)
	{
		options.AddSection("Book and Files");
		options.AddSubsection("Current Book");
		options.AddAction("Rename Book", () => this.RenameCurrentBookAsync(options));
		options.AddAction("Backup and Restore", async () =>
		{
			BookBackupPage page = new(this.session, this.picker);
			await ScreenNavigation.PushAsync(options, page).ConfigureAwait(true);
			if (await page.Completion.ConfigureAwait(true))
			{
				this.RefreshSongs("Restored book opened.");
			}
		});
		options.AddAction("Review Folder Changes", async () =>
		{
			options.SetStatus("Checking the book folder…");
			var preview = await this.session.PreviewReconcileAsync().ConfigureAwait(true);
			options.SetStatus(string.Empty);
			BookReconciliationPage page = new(this.session, preview);
			await ScreenNavigation.PushAsync(options, page).ConfigureAwait(true);
			if (await page.Completion.ConfigureAwait(true))
			{
				this.RefreshCatalogAfterEdit("Reviewed folder changes applied.");
			}
		});
		options.AddAction("Validate Book", async () =>
		{
			BookIntegrityPage page = new(this.session);
			await ScreenNavigation.PushAsync(options, page).ConfigureAwait(true);
			await page.Completion.ConfigureAwait(true);
		});

		options.AddSubsection("Windows");
		options.AddAction("File Associations", async () =>
		{
			await WindowsFileAssociations.ConfigureAsync().ConfigureAwait(true);
			options.SetStatus("Choose Menees ChordBook for .cho files in Windows Default apps.");
		});
	}

	#endregion

	#region Options Actions

	private async Task ResumeLastPerformanceAsync()
	{
		PerformanceResume? resume = await this.performanceStore.LoadAsync(this.session.Database!).ConfigureAwait(true);
		if (resume is null)
		{
			this.Status.Text = "No saved performance is available for the current songs and setlists.";
		}
		else
		{
			Dictionary<Guid, SongRow> rows = this.allSongs.ToDictionary(song => song.Id);
			SongRow[] songs = [.. resume.SongIds.Select(id => rows[id])];
			this.metronome.Stop();
			this.performanceSetlistId = resume.SetlistId;
			this.performanceEntryIds = resume.EntryIds;
			await this.ShowSongAsync(songs[resume.Index], songs, resume.Index, resume.Name).ConfigureAwait(true);
		}
	}

	private async Task RenameCurrentBookAsync(OptionsGroupPage owner)
	{
		string? name = await owner.DisplayPromptAsync(
			"Rename Book",
			"Enter the user-facing name for this chord book.",
			initialValue: this.session.Database?.Name).ConfigureAwait(true);
		if (!string.IsNullOrWhiteSpace(name))
		{
			await this.session.RenameAsync(name).ConfigureAwait(true);
			this.RefreshSongs("Book renamed.");
			owner.SetStatus("Book renamed.");
		}
	}

	private async Task ShowChartDisplayAsync(Page owner)
	{
		DisplaySettingsPage page = new(this.session, null);
		await ScreenNavigation.PushAsync(owner, page).ConfigureAwait(true);
		await page.Completion.ConfigureAwait(true);
	}

	private async Task ManageSongColumnsAsync(Page owner)
	{
		SongColumnsPage page = new(this.songColumns);
		await ScreenNavigation.PushAsync(owner, page).ConfigureAwait(true);
		if (await page.Completion.ConfigureAwait(true) is SongColumnSettings settings && !settings.Matches(this.songColumns))
		{
			settings.Save(this.session.DeviceId);
			bool visibilityChanged = !settings.HasSameVisibility(this.songColumns);
			this.songColumns = settings;
			if (visibilityChanged)
			{
				this.SizeSongListColumns();
				this.SizeSetlistSongColumns((SetlistEntryRow[])[.. this.selectedSetlistEntries]);
			}
			else
			{
				this.SongHeader.ReorderColumns(settings.Order);
				this.EntrySongHeader.ReorderColumns(settings.Order);
			}
		}
	}

	#endregion
}
