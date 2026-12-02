#region Using Directives

using System.Collections.ObjectModel;
using System.Globalization;
using System.Text;
using Menees.Chords.Book.Application;
using Menees.Chords.Book.Maui.Platforms.Windows;
using Menees.Chords.Book.Maui.Services;
using Menees.Chords.Db;

#endregion

namespace Menees.Chords.Book.Maui;

public partial class MainPage : ContentPage
{
	#region Private Data

	private const int MaximumPendingFiles = 32;

	private const double JumpButtonHeight = 27;
	private const double JumpButtonFontSize = 12;
	private const int SetlistsTabIndex = 1;
	private const int RecentTabIndex = 2;
	private const int ArtistsTabIndex = 3;
	private const int HistoryFlushSeconds = 30;
	private readonly WindowsSongListPosition songListPosition = new();
	private readonly SongGroupCollection songGroups = [];
	private readonly Dictionary<string, Button> songJumpButtons = new(StringComparer.Ordinal);
	private readonly WindowsSongSelection songSelection;
	private readonly WindowsCatalogTextMeasure catalogTextMeasure = new();
	private readonly Queue<string> pendingFiles = [];
	private readonly HashSet<string> pendingFilePaths = new(StringComparer.OrdinalIgnoreCase);
	private readonly Dictionary<(Guid Song, Guid? Instrument), int> quickTransposeOffsets = [];

	private readonly IDispatcherTimer historyTimer;
	private readonly IDispatcherTimer metronomeTimer;
	private readonly BookSession session;
	private readonly IWindowsPicker picker;
	private readonly IMetronomeEngine metronome;
	private readonly WindowsDocumentViewer documentViewer;
	private readonly DocumentPositionStore positionStore = new();
	private readonly PerformanceSessionStore performanceStore = new();
	private bool processingFiles;
	private bool fileOpeningReady;
	private Guid? openedSheetId;
	private Guid? filterBookId;
	private DocumentPositionKey? currentPositionKey;
	private IReadOnlyList<SetlistRow> allSetlists = [];
	private IReadOnlyList<SongRow> allSongs = [];
	private Guid? bulkTargetSetlistId;
	private SetlistGroup[] setlistGroups = [];
	private SetlistRow? currentSetlist;
	private IReadOnlyList<SongRow> visibleSongs = [];
	private SetlistRow[] visibleSetlists = [];
	private string? appliedSetlistFilter;
	private bool bookMutationInProgress;
	private int currentSongIndex = -1;
	private bool editingSetlist;
	private SetlistEdit? setlistEdit;
	private bool leavingSetlistEdit;
	private string? performanceContextName;
	private IReadOnlyList<SongRow> performanceSongs = [];
	private ObservableCollection<SetlistEntryRow> selectedSetlistEntries = [];
	private bool selectingSongs;
	private bool showingHtmlChart;
	private bool viewerReady;
	private bool navigatingSong;
	private bool executingInput;
	private MetronomePanel? metronomePanel;
	private MetronomeSettings? pausedMetronomeSettings;
	private bool togglingPerformanceMetronome;
	private Guid? performanceSetlistId;
	private IReadOnlyList<Guid> performanceEntryIds = [];
	private bool performanceLocked;
	private Guid? instrumentOverride;
	private Guid? quickTransposeBookId;
	private (Guid Song, Guid? Instrument)? quickTransposeTarget;
	private bool restoringQuickTranspose;
	private Guid? instrumentSongId;
	private Guid? instrumentEntryId;
	private bool confirmingPerformanceExit;
	private bool? previousKeepScreenOn;
	private bool windowActive = true;
	private int viewerGeneration;

	#endregion

	#region Constructors

	public MainPage(BookSession session, IWindowsPicker picker, IMetronomeEngine metronome)
	{
		this.InitializeComponent();
		this.songSelection = new(this.SongList, this.SelectFromModifiedTap);
		WindowsSearchClear.Configure(this.SongSearch);
		WindowsSearchClear.Configure(this.SetlistSearch);
		string[] songActions = ["Manage Sheets", "Display Settings", "Instrument Settings"];
		this.PerformanceSongButton.MenuItems = (FluentMenuItem[])[.. songActions
			.Select(action => new FluentMenuItem(action, async () =>
			{
				if (this.currentSongIndex >= 0 && this.currentSongIndex < this.performanceSongs.Count)
				{
					await this.ManageSongAsync(this.performanceSongs[this.currentSongIndex].Id, action).ConfigureAwait(true);
				}
			}))];
		this.OpenBookButton.RecentBookSelected += async (_, book) => await this.OpenRecentBookAsync(book).ConfigureAwait(true);
		this.documentViewer = new WindowsDocumentViewer(this.SongViewer);
		this.PerformanceHeader.ActionSizeChanged += (_, _) => this.UpdatePerformanceToolbar();
		this.QuickNotation.ItemsSource = new[] { "Default", "Letter", "Nashville", "Roman" };
		this.QuickNotation.SelectedIndex = 0;
		this.session = session;
		this.NavigatedTo += (_, _) => _ = this.ProcessPendingFilesAsync();
		this.picker = picker;
		this.metronome = metronome;
		this.metronomeTimer = this.Dispatcher.CreateTimer();
		this.metronomeTimer.Interval = TimeSpan.FromMilliseconds(50);
		this.metronomeTimer.Tick += (_, _) => this.UpdatePerformanceMetronome();
		this.historyTimer = this.Dispatcher.CreateTimer();
		this.historyTimer.Interval = TimeSpan.FromSeconds(HistoryFlushSeconds);
		this.historyTimer.Tick += (_, _) =>
		{
			this.session.FlushRecentHistory();
			this.positionStore.Flush();
		};
		this.Unloaded += (_, _) =>
		{
			this.metronome.Stop();
			this.metronomeTimer.Stop();
			this.historyTimer.Stop();
			this.session.FlushRecentHistory();
			this.RestoreScreenPolicy();
			this.positionStore.Flush();
		};
		this.Loaded += async (_, _) =>
		{
			this.historyTimer.Start();
			if (this.PerformanceSurface.IsVisible && !this.viewerReady && this.currentSongIndex >= 0 && this.currentSongIndex < this.performanceSongs.Count)
			{
				await this.ShowSongAsync(
					this.performanceSongs[this.currentSongIndex],
					this.performanceSongs,
					this.currentSongIndex,
					this.performanceContextName)
					.ConfigureAwait(true);
			}
		};
		this.ShowManagementTab(showSetlists: false);
		this.Loaded += this.HandleLoaded;
		this.Unloaded += (_, _) => this.songListPosition.Cancel(forgetPosition: false);
	}

	#endregion

	#region Public Methods

	public void QueueSongFiles(IReadOnlyList<string> paths)
	{
		ArgumentNullException.ThrowIfNull(paths);
		this.Dispatcher.Dispatch(() =>
		{
			bool queueFull = false;
			foreach (string path in paths)
			{
				if (this.pendingFiles.Count >= MaximumPendingFiles)
				{
					queueFull = true;
					break;
				}

				if (this.pendingFilePaths.Add(path))
				{
					this.pendingFiles.Enqueue(path);
				}
			}

			if (this.pendingFiles.Count > 0)
			{
				this.Window.Title = "Menees ChordBook — file waiting";
				this.Status.Text = queueFull
					? "Some files were not queued. Finish the pending file opens, then open the remaining files again."
					: "A file is waiting. Finish the current edit or operation to open it.";
			}

			_ = this.ProcessPendingFilesAsync();
		});
	}

	public void ApplyViewerTheme() => this.documentViewer.ApplyTheme();

	public void SetWindowActive(bool active)
	{
		this.windowActive = active;
		if (!active)
		{
			this.metronome.Stop();
		}

		this.UpdateScreenPolicy();
		if (active)
		{
			_ = this.ProcessPendingFilesAsync();
		}
	}

	#endregion

	#region Protected Methods

	protected override bool OnBackButtonPressed()
	{
		bool handled = this.TryNavigateBack();
		bool result = handled || base.OnBackButtonPressed();
		return result;
	}

	#endregion

	#region Private Methods

	private static void HandleJumpViewportChanged(object? sender, EventArgs e)
	{
		if (sender is Grid grid && grid.Height > 0)
		{
			foreach (ScrollView scroll in grid.Children.OfType<ScrollView>())
			{
				scroll.HeightRequest = grid.Height;
			}
		}
	}

	private static void HandleCatalogHeaderSizeChanged(object? sender, EventArgs e)
	{
		if (sender is CatalogGrid header)
		{
			header.UpdateHeaderLayout();
		}
	}

	private static void SetSongColumns(CatalogGrid header, IEnumerable<(SongRow Song, string Details)> rows, WindowsCatalogTextMeasure measure)
	{
		const CatalogColumn All = CatalogColumn.Artist | CatalogColumn.Key | CatalogColumn.Tempo | CatalogColumn.Capo | CatalogColumn.Tags;
		CatalogColumn columns = CatalogColumn.None;
		foreach (var row in rows)
		{
			columns |= row.Song.Columns;
			if (columns == All)
			{
				break;
			}
		}

		header.SizeToContent(columns, GetSongColumnContent(rows), measure);
	}

	private static IEnumerable<CatalogCellContent> GetSongColumnContent(IEnumerable<(SongRow Song, string Details)> rows)
	{
		foreach ((SongRow song, string details) in rows)
		{
			yield return new(CatalogColumn.None, song.Title, Archived: song.IsArchived);
			yield return new(CatalogColumn.None, details, Secondary: true);
			yield return new(CatalogColumn.Artist, song.Artist);
			yield return new(CatalogColumn.Key, song.Key);
			yield return new(CatalogColumn.Tempo, song.Tempo);
			yield return new(CatalogColumn.Capo, song.Capo);
			yield return new(CatalogColumn.Tags, song.Tags);
		}
	}

	private static IEnumerable<CatalogCellContent> GetSetlistColumnContent(IEnumerable<SetlistRow> setlists)
	{
		foreach (SetlistRow setlist in setlists)
		{
			yield return new(CatalogColumn.None, setlist.Name, Archived: setlist.IsArchived);
			yield return new(CatalogColumn.None, setlist.ArchiveText, Secondary: true);
			yield return new(CatalogColumn.Songs, setlist.EntryCount.ToString("N0", CultureInfo.CurrentCulture));
			yield return new(CatalogColumn.Date, setlist.DateText);
			yield return new(CatalogColumn.Duration, setlist.DurationText);
		}
	}

	private static string GetSectionKey(string title)
	{
		string result = "#";
		foreach (char character in title.TrimStart().Normalize(NormalizationForm.FormD))
		{
			if (CharUnicodeInfo.GetUnicodeCategory(character) != UnicodeCategory.NonSpacingMark)
			{
				char upper = char.ToUpperInvariant(character);
				result = upper is >= 'A' and <= 'Z' ? upper.ToString() : "#";
				break;
			}
		}

		return result;
	}

	private async void HandleLoaded(object? sender, EventArgs e)
	{
		this.Loaded -= this.HandleLoaded;
		await this.RunUiOperationAsync(async () =>
		{
			if (this.session.Database is null)
			{
				await this.session.InitializeAsync().ConfigureAwait(true);
			}

			this.RefreshSongs(this.IncludeMetadataRefresh("Ready."));
		}).ConfigureAwait(true);
		await this.ProcessPendingFilesAsync().ConfigureAwait(true);
	}

	private async void HandleBookPathTapped(object? sender, TappedEventArgs e)
	{
		if (this.session.DirectoryPath is string path)
		{
			await this.RunUiOperationAsync(async () =>
			{
				await this.picker.OpenFolderAsync(path, CancellationToken.None).ConfigureAwait(true);
				this.Status.Text = "Opened the current book folder in File Explorer.";
			}).ConfigureAwait(true);
		}
	}

	private async void HandleImportClicked(object? sender, EventArgs e)
	{
		await this.RunBookMutationAsync(async () =>
		{
			IReadOnlyList<string> paths = await this.picker.PickFilesAsync(CancellationToken.None).ConfigureAwait(true);
			if (paths.Count == 0)
			{
				this.Status.Text = "Import canceled.";
			}
			else
			{
				ImportReviewPage page = new(this.session, paths);
				await this.Navigation.PushAsync(page).ConfigureAwait(true);
				string? result = await page.Completion.ConfigureAwait(true);
				this.RefreshSongs(result ?? "Import canceled. The book is unchanged.");
			}
		}).ConfigureAwait(true);
	}

	private async void HandleNewBookClicked(object? sender, EventArgs e)
	{
		await this.RunBookMutationAsync(async () =>
		{
			string? name = await this.DisplayPromptAsync(
				"New Book",
				"Enter a name for the new chord book.",
				initialValue: "My ChordBook").ConfigureAwait(true);
			if (string.IsNullOrWhiteSpace(name))
			{
				this.Status.Text = "New Book canceled.";
			}
			else
			{
				await this.session.CreateAsync(name).ConfigureAwait(true);
				this.RefreshSongs(this.IncludeMetadataRefresh("Book created."));
			}
		}).ConfigureAwait(true);
	}

	private async void HandleOpenBookClicked(object? sender, EventArgs e)
	{
		await this.RunBookMutationAsync(async () =>
		{
			string? path = await this.picker.PickFolderAsync(CancellationToken.None).ConfigureAwait(true);
			if (path is null)
			{
				this.Status.Text = "Open Book canceled.";
			}
			else
			{
				await this.session.OpenAsync(path).ConfigureAwait(true);
				this.RefreshSongs(this.IncludeMetadataRefresh("Book opened."));
			}
		}).ConfigureAwait(true);
	}

	private async Task OpenRecentBookAsync(RecentBook book)
	{
		if (!StringComparer.OrdinalIgnoreCase.Equals(book.Path, this.session.DirectoryPath))
		{
			await this.RunBookMutationAsync(async () =>
			{
				await this.session.OpenRecentAsync(book).ConfigureAwait(true);
				this.RefreshSongs(this.IncludeMetadataRefresh("Recent book opened."));
			}).ConfigureAwait(true);
		}
	}

	private async Task RenameCurrentBookAsync()
	{
		string? name = await this.DisplayPromptAsync(
			"Rename Book",
			"Enter the user-facing name for this chord book.",
			initialValue: this.session.Database?.Name).ConfigureAwait(true);
		if (!string.IsNullOrWhiteSpace(name))
		{
			await this.session.RenameAsync(name).ConfigureAwait(true);
			this.RefreshSongs("Book renamed.");
		}
	}

	private void HandleSearchTextChanged(object? sender, TextChangedEventArgs e)
	{
		if (this.session?.Database is not null && this.ManagementTabs.SelectedIndex != SetlistsTabIndex)
		{
			this.ApplyFilter(e.NewTextValue);
		}
	}

	private void HandleShowArchivedChanged(object? sender, CheckedChangedEventArgs e)
	{
		if (this.session?.Database is not null && this.ManagementTabs.SelectedIndex != SetlistsTabIndex)
		{
			this.ApplyFilter(this.SongSearch.Text);
		}
	}

	private async void HandleSongSelectionChanged(object? sender, SelectionChangedEventArgs e)
	{
		if (this.selectingSongs)
		{
			HashSet<SongRow> selected = [.. e.CurrentSelection.OfType<SongRow>()];
			foreach (SongRow row in this.visibleSongs)
			{
				row.IsSelected = selected.Contains(row);
			}

			this.SelectedSongCount.Text = $"{selected.Count:N0} song{(selected.Count == 1 ? string.Empty : "s")} selected";
			this.UpdateSongSelectionActions();
		}
		else if (e.CurrentSelection.Count > 0 && e.CurrentSelection[0] is SongRow song)
		{
			if (WindowsKeyboardState.IsSelectionModifierDown || this.songSelection.HasModifiedPress)
			{
				this.BeginSongSelectionCore(null, preserveSelection: true);
			}
			else
			{
				this.performanceSetlistId = null;
				this.performanceEntryIds = [];
				await this.ShowSongAsync(song, this.visibleSongs, this.FindVisibleSongIndex(song.Id), null).ConfigureAwait(true);
			}
		}
	}

	private void SelectFromModifiedTap(IReadOnlyList<SongRow> rows)
	{
		if (!this.bookMutationInProgress && !this.editingSetlist && this.ManagementSurface.IsVisible)
		{
			if (!this.selectingSongs)
			{
				this.BeginSongSelectionCore(null, preserveSelection: true);
			}

			this.SongList.UpdateSelectedItems([.. rows]);
		}
	}

	private void HandleBackClicked(object? sender, EventArgs e) => this.TryNavigateBack();

	private void HandleSelectSongsClicked(object? sender, EventArgs e) => this.BeginSongSelection(null);

	private async void HandleAddSelectedSongsClicked(object? sender, EventArgs e)
	{
		SongRow[] selected = [.. this.visibleSongs.Where(song => song.IsSelected)];
		if (selected.Length > 0)
		{
			await this.RunBookMutationAsync(async () =>
			{
				SetlistRow? target = this.bulkTargetSetlistId is Guid targetId
					? this.session.GetSetlists().SingleOrDefault(setlist => setlist.Id == targetId)
					: await this.ChooseSetlistAsync().ConfigureAwait(true);
				Guid[] songIds = [.. selected.Select(song => song.Id)];
				SetlistEdit? draft = this.setlistEdit?.Id == target?.Id ? this.setlistEdit : null;
				if (target is not null && await SetlistAddition.ConfirmAsync(this, this.session, target, songIds, draft).ConfigureAwait(true))
				{
					if (draft is not null)
					{
						draft.AddSongs(songIds);
					}
					else
					{
						_ = await this.session.AddSongsToSetlistAsync(target.Id, songIds).ConfigureAwait(true);
					}

					this.EndSongSelection();
					this.RefreshSetlists(target.Id);
					this.ShowManagementTab(showSetlists: true);
					this.OpenSetlist(target.Id);
					this.Status.Text = $"Added {selected.Length:N0} song(s) to {target.Name}.";
				}
				else
				{
					this.Status.Text = "Add to Setlist canceled.";
				}
			}).ConfigureAwait(true);
		}
	}

	private void HandleSongsTabClicked(object? sender, EventArgs e) => this.ShowManagementTab(showSetlists: false);

	private void HandleSetlistsTabClicked(object? sender, EventArgs e)
	{
		if (this.selectingSongs)
		{
			this.EndSongSelection();
		}

		this.ShowManagementTab(showSetlists: true);
	}

	private void HandleSetlistSearchTextChanged(object? sender, TextChangedEventArgs e)
	{
		if (this.session?.Database is not null && this.ManagementTabs.SelectedIndex == SetlistsTabIndex && this.SetlistOverview.IsVisible)
		{
			this.ApplySetlistFilter(e.NewTextValue);
		}
	}

	private void HandleShowArchivedSetlistsChanged(object? sender, CheckedChangedEventArgs e)
		=> this.RefreshSetlists();

	private async void HandleArchiveSetlistClicked(object? sender, EventArgs e)
		=> await this.RunBookMutationAsync(() =>
		{
			if (this.setlistEdit is SetlistEdit draft)
			{
				draft.Value.IsArchived = !draft.Value.IsArchived;
				this.RefreshSelectedSetlist();
				this.UpdateSetlistEditorControls();
			}

			return Task.CompletedTask;
		}).ConfigureAwait(true);

	private async void HandleNewSetlistClicked(object? sender, EventArgs e)
	{
		await this.RunBookMutationAsync(async () =>
		{
			string? name = await this.DisplayPromptAsync(
				"New Setlist",
				"Enter a name for the setlist.",
				placeholder: "New Setlist").ConfigureAwait(true);
			if (string.IsNullOrWhiteSpace(name))
			{
				this.Status.Text = "New Setlist canceled.";
			}
			else
			{
				Guid id = await this.session.CreateSetlistAsync(name).ConfigureAwait(true);
				this.RefreshSetlists(id);
				this.OpenSetlist(id);
				this.Status.Text = "Setlist created.";
			}
		}).ConfigureAwait(true);
	}

	private async void HandleRenameSetlistClicked(object? sender, EventArgs e)
	{
		if (this.currentSetlist is SetlistRow setlist)
		{
			await this.RunBookMutationAsync(async () =>
			{
				string? name = await this.DisplayPromptAsync(
					"Rename Setlist",
					"Enter a new name for this setlist.",
					initialValue: this.setlistEdit?.Value.Name ?? setlist.Name).ConfigureAwait(true);
				if (string.IsNullOrWhiteSpace(name))
				{
					this.Status.Text = "Rename Setlist canceled.";
				}
				else
				{
					this.setlistEdit!.Value.Name = name.Trim();
					this.RefreshSelectedSetlist();
					this.Status.Text = "Setlist renamed.";
				}
			}).ConfigureAwait(true);
		}
	}

	private void HandleSetlistSelected(object? sender, SelectionChangedEventArgs e)
	{
		if (e.CurrentSelection.Count > 0 && e.CurrentSelection[0] is SetlistRow setlist)
		{
			this.OpenSetlist(setlist.Id);
		}
	}

	private async void HandleEditSetlistClicked(object? sender, EventArgs e)
		=> await this.RunBookMutationAsync(async () =>
		{
			if (this.editingSetlist)
			{
				await this.SaveSetlistDraftAsync().ConfigureAwait(true);
			}
			else if (this.currentSetlist is SetlistRow list)
			{
				this.setlistEdit = this.session.GetSetlistEdit(list.Id);
				this.editingSetlist = true;
				this.UpdateSetlistEditorControls();
				this.RefreshSelectedSetlist();
			}
		}).ConfigureAwait(true);

	private void HandleAddSetlistSongsClicked(object? sender, EventArgs e)
	{
		if (this.currentSetlist is SetlistRow setlist)
		{
			// Changing tabs ends the previous selection; enter selection after that transition.
			this.ShowManagementTab(showSetlists: false);
			this.BeginSongSelection(setlist.Id);
			this.UpdateSetlistEditorControls();
		}
	}

	private async void HandleSetlistEntrySelected(object? sender, SelectionChangedEventArgs e)
	{
		if (!this.editingSetlist && e.CurrentSelection.Count > 0 && e.CurrentSelection[0] is SetlistEntryRow selected
			&& this.currentSetlist is SetlistRow setlist)
		{
			int index = this.FindSetlistEntryIndex(selected.EntryId);
			this.performanceSetlistId = setlist.Id;
			this.performanceEntryIds = (Guid[])[.. this.selectedSetlistEntries.Select(entry => entry.EntryId)];
			await this.ShowSongAsync(
				selected.Song,
				(SongRow[])[.. this.selectedSetlistEntries.Select(entry => entry.Song)],
				index,
				setlist.Name).ConfigureAwait(true);
		}
	}

	private async void HandleRemoveSetlistEntryClicked(object? sender, EventArgs e)
	{
		if (sender is Button { CommandParameter: SetlistEntryRow entry } && this.setlistEdit is SetlistEdit draft)
		{
			await this.RunBookMutationAsync(() =>
			{
				draft.Value.Entries.RemoveAll(item => item.Id == entry.EntryId);
				this.RefreshSelectedSetlist();
				this.Status.Text = "Song removed from the setlist.";
				return Task.CompletedTask;
			}).ConfigureAwait(true);
		}
	}

	private async void HandleMoveSetlistEntryUpClicked(object? sender, EventArgs e)
		=> await this.MoveSetlistEntryAsync(sender, -1).ConfigureAwait(true);

	private async void HandleMoveSetlistEntryDownClicked(object? sender, EventArgs e)
		=> await this.MoveSetlistEntryAsync(sender, 1).ConfigureAwait(true);

	private async void HandleAddToSetlistClicked(object? sender, EventArgs e)
	{
		if (this.currentSongIndex >= 0 && this.currentSongIndex < this.performanceSongs.Count)
		{
			await this.RunBookMutationAsync(async () =>
			{
				SongRow song = this.performanceSongs[this.currentSongIndex];
				SetlistRow? target = await this.ChooseSetlistAsync().ConfigureAwait(true);
				if (target is not null && await SetlistAddition.ConfirmAsync(this, this.session, target, (Guid[])[song.Id]).ConfigureAwait(true))
				{
					_ = await this.session.AddSongToSetlistAsync(target.Id, song.Id).ConfigureAwait(true);
					this.RefreshSetlists(target.Id);
					this.Status.Text = $"Added {song.Title} to {target.Name}.";
				}
				else
				{
					this.Status.Text = "Add to Setlist canceled.";
				}
			}).ConfigureAwait(true);
		}
	}

	private async void HandleNextSongClicked(object? sender, EventArgs e)
		=> await this.MovePerformanceAsync(1, false).ConfigureAwait(true);

	private async void HandlePreviousSongClicked(object? sender, EventArgs e)
		=> await this.MovePerformanceAsync(-1, false).ConfigureAwait(true);

	private async Task MovePerformanceAsync(int direction, bool fromBoundary)
	{
		int next = this.currentSongIndex + direction;
		if (!this.navigatingSong && this.PerformanceSurface.IsVisible && (!fromBoundary || this.viewerReady)
			&& next >= 0 && next < this.performanceSongs.Count)
		{
			this.navigatingSong = true;
			try
			{
				await this.ShowSongAsync(
					this.performanceSongs[next],
					this.performanceSongs,
					next,
					this.performanceContextName,
					startAtEnd: fromBoundary && direction < 0,
					restorePosition: !fromBoundary).ConfigureAwait(true);
			}
			finally
			{
				this.navigatingSong = false;
			}
		}
	}

	private async Task ExecutePerformanceCommandAsync(PerformanceCommand command)
	{
		if (!this.executingInput && this.viewerReady && this.PerformanceSurface.IsVisible)
		{
			this.executingInput = true;
			try
			{
				await this.RunUiOperationAsync(async () =>
				{
					switch (command)
					{
						case PerformanceCommand.NextViewport:
						case PerformanceCommand.PreviousViewport:
							await this.documentViewer.MoveViewportAsync(command == PerformanceCommand.NextViewport ? 1 : -1).ConfigureAwait(true);
							break;
						case PerformanceCommand.NextSong:
						case PerformanceCommand.PreviousSong:
							await this.MovePerformanceAsync(command == PerformanceCommand.NextSong ? 1 : -1, false).ConfigureAwait(true);
							break;
						case PerformanceCommand.ToggleMetronome:
							await this.TogglePerformanceMetronomeAsync().ConfigureAwait(true);
							break;
					}
				}).ConfigureAwait(true);
			}
			finally
			{
				this.executingInput = false;
			}
		}
	}

	private async void HandleSongViewerNavigating(object? sender, WebNavigatingEventArgs e)
	{
		if (e.Url.StartsWith("chordbook:", StringComparison.OrdinalIgnoreCase))
		{
			e.Cancel = true;
			if (TextViewerBridge.TryReadBoundary(e.Url, this.viewerGeneration, out int direction))
			{
				await this.MovePerformanceAsync(direction, true).ConfigureAwait(true);
			}
			else if (PerformanceInputService.TryReadCommand(e.Url, this.viewerGeneration, out PerformanceCommand command))
			{
				await this.ExecutePerformanceCommandAsync(command).ConfigureAwait(true);
			}
			else if (TextViewerBridge.IsReadyMessage(e.Url, this.viewerGeneration))
			{
				this.viewerReady = true;
				SongBrowserProfile.Mark("chart ready message");
				this.ViewerLoading.IsVisible = false;
				this.FocusSongViewer();
			}
			else if (this.currentPositionKey is not null && this.session.Database is not null
				&& TextViewerBridge.TryReadPosition(e.Url, this.viewerGeneration, out DocumentViewerPosition? position))
			{
				this.positionStore.GetHistory(this.session.Database.Id).Record(this.currentPositionKey, position!);
			}
		}
		else if (this.documentViewer.TryGetExternalLink(e.Url, out Uri? link))
		{
			e.Cancel = true;
			if (this.PerformanceSurface.IsVisible)
			{
				await this.RunUiOperationAsync(async () =>
				{
					if (!await Launcher.Default.TryOpenAsync(link).ConfigureAwait(true))
					{
						this.Status.Text = "The link could not be opened in the default browser.";
					}
				}).ConfigureAwait(true);
			}
		}
		else
		{
			this.viewerReady = false;
		}
	}

	private void HandleSongViewerUnloaded(object? sender, EventArgs e) => this.viewerReady = false;

	private async void HandleSongViewerNavigated(object? sender, WebNavigatedEventArgs e)
	{
		this.ApplyViewerTheme();
		if (this.PerformanceSurface.IsVisible && e.Result == WebNavigationResult.Success)
		{
			int generation = this.viewerGeneration;
			this.viewerReady = this.showingHtmlChart;
			if (this.showingHtmlChart)
			{
				await this.RunUiOperationAsync(this.SyncSongViewerPageHeightAsync).ConfigureAwait(true);
				if (generation == this.viewerGeneration && this.viewerReady)
				{
					SongBrowserProfile.Mark("chart navigation and sizing complete");
					this.ViewerLoading.IsVisible = false;
				}
			}

			this.FocusSongViewer();
		}
		else if (this.ViewerLoading.IsVisible && e.Result == WebNavigationResult.Failure)
		{
			this.ViewerLoading.Text = "The sheet could not be displayed.";
		}
	}

	private async void HandleSongViewerSizeChanged(object? sender, EventArgs e)
	{
		if (this.showingHtmlChart)
		{
			await this.RunUiOperationAsync(this.SyncSongViewerPageHeightAsync).ConfigureAwait(true);
		}
	}

	private void ApplyFilter(string? query) => this.ApplyFilterCore(query, preserveScroll: false);

	private void ApplyFilterCore(string? query, bool preserveScroll, bool clearOnError = false)
	{
		if (!preserveScroll)
		{
			this.songListPosition.Cancel();
		}

		if (this.CurrentCustomTab is { IsSupported: false })
		{
			this.visibleSongs = [];
			this.SongHeader.IsVisible = false;
			SetSongColumns(this.SongHeader, [], this.catalogTextMeasure);
			this.UpdateSongList(this.SongList.IsGrouped, []);
			this.UpdateSongJumps([]);
			this.Status.Text = "This saved tab uses a filter, grouping or sort not yet supported by this client.";
		}
		else
		{
			this.ApplySupportedFilter(query, clearOnError);
		}
	}

	private void ApplySupportedFilter(string? query, bool clearOnError)
	{
		int tab = this.ManagementTabs.SelectedIndex;
		try
		{
			SongBrowserProfile.Mark("filter started");
			IReadOnlyList<SongRow> songs = tab == RecentTabIndex
				? this.session.SearchRecentSongs(query, this.ShowArchived.IsChecked)
				: this.session.SearchSongs(query, this.ShowArchived.IsChecked, this.CurrentCustomTab);
			SongBrowserProfile.Mark("query and row projection complete");
			this.ShowFilteredSongs(songs, tab);
		}
		catch (FormatException error)
		{
			if (clearOnError)
			{
				this.ShowFilteredSongs([], tab);
			}

			this.Status.Text = error.Message;
		}
	}

	private void ShowFilteredSongs(IReadOnlyList<SongRow> songs, int tab)
	{
		string? grouping = this.SongGrouping;
		IReadOnlyList<SongRow> previous = this.visibleSongs;
		this.visibleSongs = songs;
		if (this.CurrentViewSort is { Field: string field } sort)
		{
			this.visibleSongs = this.session.SortSongs(this.visibleSongs, field, sort.Descending);
		}

		SongBrowserProfile.Mark("sort complete");
		SongGroup[] groups = this.CreateSongGroups(tab, grouping);
		if (grouping is not null && tab != RecentTabIndex)
		{
			this.visibleSongs = (SongRow[])[.. groups.SelectMany(group => group).DistinctBy(song => song.Id)];
		}

		SongBrowserProfile.Mark("grouping complete");
		if (previous.SequenceEqual(this.visibleSongs))
		{
			this.visibleSongs = previous;
		}
		else
		{
			SetSongColumns(this.SongHeader, this.visibleSongs.Select(song => (song, song.Indicators)), this.catalogTextMeasure);
		}

		this.SongHeader.IsVisible = this.visibleSongs.Count > 0;
		SongBrowserProfile.Mark("column sizing requested");
		this.UpdateSongList(tab == RecentTabIndex || grouping is not null, groups);
		SongBrowserProfile.Mark("list binding complete");
		this.RefreshJumpLetters();
		this.Status.Text = $"Showing {this.visibleSongs.Count:N0} of {this.allSongs.Count:N0} songs.";
		SongBrowserProfile.Mark("jump controls and status complete");
	}

	private SongGroup[] CreateSongGroups(int tab, string? grouping)
	{
		SongGroup[] groups = [];
		if (tab == RecentTabIndex)
		{
			groups = this.visibleSongs.Count == 0 ? [] : [new SongGroup("Recently opened or imported", this.visibleSongs)];
		}
		else if (grouping == "title")
		{
			groups = [.. this.visibleSongs
				.GroupBy(song => GetSectionKey(song.Title), StringComparer.Ordinal)
				.Select(group => new SongGroup(group.Key, group))
				.OrderBy(group => group.Key == "#" ? 0 : 1).ThenBy(group => group.Key, StringComparer.Ordinal)];
		}
		else if (grouping is not null)
		{
			Dictionary<Guid, SongRow> rows = this.visibleSongs.ToDictionary(song => song.Id);
			Guid[] songIds = [.. this.visibleSongs.Select(song => song.Id)];
			groups = [.. this.session.GroupSongs(songIds, grouping)
				.Select(group => new SongGroup(group.Name, group.SongIds.Select(id => rows[id])))];
		}

		return groups;
	}

	private void UpdateSongList(bool grouped, IReadOnlyList<SongGroup> groups)
	{
		if (this.SongList.IsGrouped != grouped)
		{
			this.SongList.ItemsSource = null;
			this.SongList.IsGrouped = grouped;
		}

		this.songGroups.Update(groups);
		System.Collections.IEnumerable source = grouped ? this.songGroups : this.visibleSongs;
		if (!ReferenceEquals(this.SongList.ItemsSource, source))
		{
			this.SongList.ItemsSource = source;
		}
	}

	private void ApplySetlistFilter(string? query)
	{
		string filter = query?.Trim() ?? string.Empty;
		if (this.appliedSetlistFilter != filter)
		{
			this.UpdateSetlistResults(filter);
			this.appliedSetlistFilter = filter;
		}

		this.Status.Text = $"Showing {this.visibleSetlists.Length:N0} of {this.allSetlists.Count:N0} setlists.";
	}

	private void UpdateSetlistResults(string filter)
	{
		this.visibleSetlists =
		[
			.. this.allSetlists.Where(setlist => string.IsNullOrEmpty(filter)
					|| setlist.SearchText.Contains(filter, StringComparison.CurrentCultureIgnoreCase))
				.OrderBy(setlist => setlist.Name, StringComparer.CurrentCultureIgnoreCase)
				.ThenBy(setlist => setlist.Id),
		];
		this.setlistGroups =
		[
			.. this.visibleSetlists
				.GroupBy(setlist => GetSectionKey(setlist.Name), StringComparer.Ordinal)
				.Select(group => new SetlistGroup(group.Key, group))
				.OrderBy(group => group.Key == "#" ? 0 : 1)
				.ThenBy(group => group.Key, StringComparer.Ordinal),
		];
		CatalogColumn fields = CatalogColumn.Songs;
		if (this.visibleSetlists.Any(setlist => setlist.Date.HasValue))
		{
			fields |= CatalogColumn.Date;
		}

		if (this.visibleSetlists.Any(setlist => setlist.KnownDurationCount > 0))
		{
			fields |= CatalogColumn.Duration;
		}

		this.SetlistHeader.SizeToContent(fields, GetSetlistColumnContent(this.visibleSetlists), this.catalogTextMeasure);
		this.SetlistHeader.IsVisible = this.visibleSetlists.Length > 0;
		this.SetlistList.ItemsSource = this.setlistGroups;
		this.RefreshSetlistJumpLetters();
	}

	private void BeginSongSelection(Guid? targetSetlistId) => this.BeginSongSelectionCore(targetSetlistId, preserveSelection: false);

	private void BeginSongSelectionCore(Guid? targetSetlistId, bool preserveSelection)
	{
		this.bulkTargetSetlistId = targetSetlistId;
		this.selectingSongs = true;
		this.NewSongButton.IsEnabled = false;
		this.SongSearch.IsEnabled = false;
		this.ShowArchived.IsEnabled = false;
		this.SongToolbar.IsVisible = false;
		this.SongSelectionToolbar.IsVisible = true;

		// Keep the native mode and first Shift-click anchor intact while exposing the selection tools.
		this.songSelection.ShowCheckBoxes(true);
		if (!preserveSelection)
		{
			this.SongList.UpdateSelectedItems([]);
		}

		HashSet<SongRow> selected = [.. this.SongList.SelectedItems.OfType<SongRow>()];
		foreach (SongRow song in this.visibleSongs)
		{
			song.IsSelectionMode = true;
			song.IsSelected = selected.Contains(song);
		}

		this.SelectedSongCount.Text = $"{selected.Count:N0} song{(selected.Count == 1 ? string.Empty : "s")} selected";
		this.UpdateSongSelectionActions();
		this.UpdateBackButton();
	}

	private async Task<SetlistRow?> ChooseSetlistAsync()
	{
		IReadOnlyList<SetlistRow> setlists = this.session.GetSetlists();
		const string NewSetlistChoice = "New Setlist…";
		Dictionary<string, SetlistRow> choices = setlists
			.Select((setlist, index) => new KeyValuePair<string, SetlistRow>(
				$"{index + 1}. {setlist.DisplayText}",
				setlist))
			.ToDictionary(pair => pair.Key, pair => pair.Value);
		string? choice = await this.DisplayActionSheetAsync(
			"Add to Setlist",
			"Cancel",
			null,
			[NewSetlistChoice, .. choices.Keys]).ConfigureAwait(true);
		SetlistRow? result = null;
		if (StringComparer.Ordinal.Equals(choice, NewSetlistChoice))
		{
			string? name = await this.DisplayPromptAsync(
				"New Setlist",
				"Enter a name for the new setlist.",
				placeholder: "New Setlist").ConfigureAwait(true);
			if (!string.IsNullOrWhiteSpace(name))
			{
				Guid id = await this.session.CreateSetlistAsync(name).ConfigureAwait(true);
				result = this.session.GetSetlists().Single(setlist => setlist.Id == id);
			}
		}
		else if (choice is not null)
		{
			_ = choices.TryGetValue(choice, out result);
		}

		return result;
	}

	private void LeaveSongSelection()
	{
		Guid? target = this.bulkTargetSetlistId;
		this.EndSongSelection();
		if (target is Guid id && this.allSetlists.Any(list => list.Id == id))
		{
			this.ShowManagementTab(showSetlists: true);
			this.OpenSetlist(id);
		}

		_ = this.ProcessPendingFilesAsync();
	}

	private void EndSongSelection()
	{
		foreach (SongRow song in this.visibleSongs)
		{
			song.IsSelectionMode = false;
			song.IsSelected = false;
		}

		this.SongList.UpdateSelectedItems([]);
		this.songSelection.ShowCheckBoxes(false);
		this.SongSelectionToolbar.IsVisible = false;
		this.SongToolbar.IsVisible = true;
		this.SongSearch.IsEnabled = true;
		this.ShowArchived.IsEnabled = true;
		this.selectingSongs = false;
		this.NewSongButton.IsEnabled = !this.editingSetlist && !this.bookMutationInProgress;
		this.bulkTargetSetlistId = null;
		this.UpdateBackButton();
	}

	private void ExitPerformanceMode()
	{
		this.pausedMetronomeSettings = null;
		this.CloseMetronomePanel();
		this.SetPerformanceLocked(false);
		this.RestoreScreenPolicy();
		this.metronome.Stop();
		this.UpdatePerformanceMetronome();
		this.session.FlushRecentHistory();

		// Hiding the native WebView can raise SizeChanged while its browser is being detached.
		this.viewerGeneration++;
		this.viewerReady = false;
		this.ViewerLoading.IsVisible = false;
		this.documentViewer.Clear();
		this.positionStore.Flush();
		this.currentPositionKey = null;
		this.quickTransposeTarget = null;
		this.showingHtmlChart = false;
		this.UpdatePerformanceToolbar();
		this.PerformanceSurface.IsVisible = false;
		this.metronomeTimer.Stop();
		this.ManagementSurface.IsVisible = true;
		this.SongList.UpdateSelectedItems([]);
		this.SetlistEntries.SelectedItem = null;
		if (this.ManagementTabs.SelectedIndex == RecentTabIndex && this.session.Database is not null)
		{
			this.ApplyFilterCore(this.SongSearch.Text, preserveScroll: true);
		}

		this.songListPosition.Restore(this.SongList);
		this.UpdateBackButton();
		CollectionView browser = this.SetlistSurface.IsVisible
			? (this.SetlistDetail.IsVisible ? this.SetlistEntries : this.SetlistList) : this.SongList;
		WindowsBackNavigation.FocusAfterBack(browser);
	}

	private void FocusSongViewer()
	{
		if (this.PerformanceSurface.IsVisible)
		{
			this.SongViewer.Focus();
		}
	}

	private void RefreshSongs(string status)
	{
		this.ExitPerformanceMode();
		if (this.selectingSongs)
		{
			this.EndSongSelection();
		}

		if (this.filterBookId != this.session.Database?.Id)
		{
			this.filterBookId = this.session.Database?.Id;
			this.SongSearch.Text = string.Empty;
		}

		this.allSongs = this.session.SearchSongs(string.Empty, includeArchived: true);
		this.BookName.Text = this.session.Database?.Name;
		this.RefreshCustomTabs();
		this.BookPath.Text = this.session.DirectoryPath;
		this.RefreshRecentBooks();
		this.RefreshSetlists();
		this.ShowSetlistOverview();
		if (this.ManagementTabs.SelectedIndex != SetlistsTabIndex)
		{
			this.ApplyFilter(this.SongSearch.Text);
		}

		this.Status.Text = $"{status} {this.allSongs.Count:N0} song(s).";
		this.fileOpeningReady = true;
		if (this.allSongs.Count > 0)
		{
			this.documentViewer.QueueBrowserWarmUp();
		}
	}

	private void RefreshSetlists(Guid? selectedId = null)
	{
		Guid? id = selectedId ?? this.currentSetlist?.Id;
		this.allSetlists = this.session.GetSetlists(this.ShowArchivedSetlists.IsChecked);
		this.SetlistHeading.Text = $"Setlists ({this.allSetlists.Count:N0})";

		this.appliedSetlistFilter = null;
		this.ApplySetlistFilter(this.SetlistSearch.Text);
		this.currentSetlist = id is Guid currentId
			? this.allSetlists.FirstOrDefault(setlist => setlist.Id == currentId)
			: null;
		this.RefreshSelectedSetlist();
	}

	private void RefreshSelectedSetlist()
	{
		IReadOnlyList<SetlistEntryRow> entries = [];
		if (this.currentSetlist is SetlistRow setlist)
		{
			entries = this.session.GetSetlistEntries(setlist.Id, this.editingSetlist, this.setlistEdit);
			this.SetlistDetailName.Text = this.setlistEdit?.Value.Name ?? setlist.Name;
			this.SetlistDetailMetadata.Text = this.setlistEdit is SetlistEdit draft ? $"{draft.Value.Entries.Count:N0} songs" : setlist.MetadataText;
			bool archived = this.setlistEdit?.Value.IsArchived ?? setlist.IsArchived;
			this.ArchiveSetlistButton.SetIcon(archived ? "ArchiveArrowBack" : "Archive", archived ? "Restore" : "Archive");
		}
		else
		{
			this.SetlistDetailName.Text = string.Empty;
			this.SetlistDetailMetadata.Text = string.Empty;
		}

		this.selectedSetlistEntries = new(entries);
		SetSongColumns(this.EntrySongHeader, entries.Select(entry => (entry.Song, entry.Details)), this.catalogTextMeasure);
		this.SetlistEntryHeader.IsVisible = this.selectedSetlistEntries.Count > 0;
		this.SetlistEntries.ItemsSource = this.selectedSetlistEntries;
		this.SetlistEntries.CanReorderItems = this.editingSetlist && !this.bookMutationInProgress;
		this.SelectSetlistSongsButton.IsEnabled = this.selectedSetlistEntries.Count > 0;
	}

	private void OpenSetlist(Guid setlistId)
	{
		this.currentSetlist = this.allSetlists.Single(setlist => setlist.Id == setlistId);
		this.editingSetlist = this.setlistEdit?.Id == setlistId;
		this.UpdateSetlistEditorControls();
		this.RefreshSelectedSetlist();
		this.SetlistList.SelectedItem = null;
		this.SetlistOverview.IsVisible = false;
		this.SetlistDetail.IsVisible = true;
		this.UpdateBackButton();
	}

	private void ShowSetlistOverview()
	{
		this.editingSetlist = false;
		this.setlistEdit = null;
		this.UpdateSetlistEditorControls();
		this.SetlistDetail.IsVisible = false;
		this.SetlistOverview.IsVisible = true;
		this.ApplySetlistFilter(this.SetlistSearch.Text);
		this.UpdateBackButton();
	}

	private bool TryNavigateBack()
	{
		bool result = true;
		if (this.PerformanceSurface.IsVisible)
		{
			if (this.performanceLocked)
			{
				_ = this.ConfirmPerformanceExitAsync();
			}
			else
			{
				this.ExitPerformanceMode();
			}
		}
		else if (this.selectingSongs)
		{
			this.LeaveSongSelection();
		}
		else if (this.editingSetlist)
		{
			_ = this.RunUiOperationAsync(this.LeaveSetlistEditorAsync);
		}
		else if (this.SetlistDetail.IsVisible)
		{
			this.ShowSetlistOverview();
		}
		else
		{
			result = false;
		}

		return result;
	}

	private void UpdateBackButton()
	{
		this.ManagementBackButton.IsVisible = this.selectingSongs || (this.SetlistDetail.IsVisible && !this.editingSetlist);
		this.SetlistEditorBackButton.IsVisible = this.editingSetlist && !this.selectingSongs;
	}

	private async Task MoveSetlistEntryAsync(object? sender, int offset)
	{
		if (sender is Button { CommandParameter: SetlistEntryRow entry }
			&& this.currentSetlist is not null)
		{
			await this.SetEntryPositionAsync(entry.EntryId, entry.Position + offset).ConfigureAwait(true);
		}
	}

	private void RefreshRecentBooks() => this.OpenBookButton.RecentBooks = BookSession.GetRecentBooks();

	private void RefreshJumpLetters()
	{
		string? grouping = this.SongGrouping;
		IEnumerable<(string Label, SongRow Song, SongGroup? Group)> jumps = [];
		if (this.ManagementTabs.SelectedIndex != RecentTabIndex)
		{
			if (grouping is not null)
			{
				bool letterJumps = grouping is "artist" or "tag" or "genre";
				jumps = this.songGroups.Select(group => (Label: letterJumps ? GetSectionKey(group.Key) : group.Key, group[0], (SongGroup?)group))
					.DistinctBy(jump => jump.Label);
			}
			else if (this.CurrentViewSort?.Field is "title" or "artist" or "tag" or "genre" or "key")
			{
				jumps = this.visibleSongs.Select(song => (Label: GetSectionKey(song.Title), song, (SongGroup?)null))
					.DistinctBy(jump => jump.Label).OrderBy(jump => jump.Label, StringComparer.Ordinal);
			}
		}

		this.UpdateSongJumps(jumps);
	}

	private void UpdateSongJumps(IEnumerable<(string Label, SongRow Song, SongGroup? Group)> jumps)
	{
		IList<IView> children = this.JumpLetters.Children;
		HashSet<string> active = new(StringComparer.Ordinal);
		List<Button> ordered = [];
		foreach ((string label, SongRow song, SongGroup? group) in jumps)
		{
			if (!this.songJumpButtons.TryGetValue(label, out Button? button))
			{
				button = this.CreateSongJumpButton(label);
				this.songJumpButtons.Add(label, button);
			}

			active.Add(label);
			ordered.Add(button);
			button.CommandParameter = (song, group);
			button.IsVisible = true;
		}

		bool removed = false;
		foreach ((string label, Button button) in this.songJumpButtons)
		{
			if (!active.Contains(label))
			{
				button.CommandParameter = null;
				if (label.Length == 1 && (label[0] is '#' or (>= 'A' and <= 'Z')))
				{
					button.IsVisible = false;
				}
				else
				{
					this.songJumpButtons.Remove(label);
					removed = true;
				}
			}
		}

		if (removed || !children.OfType<Button>().Where(button => button.IsVisible).SequenceEqual(ordered))
		{
			children.Clear();
			foreach (Button button in ordered)
			{
				children.Add(button);
			}

			foreach (Button button in this.songJumpButtons.Values.Where(button => !button.IsVisible))
			{
				children.Add(button);
			}
		}

		this.SongJumps.IsVisible = ordered.Count > 0;
	}

	private Button CreateSongJumpButton(string label)
	{
		Button button = new()
		{
			Text = label, Padding = 0, HeightRequest = JumpButtonHeight, MinimumHeightRequest = JumpButtonHeight,
			FontSize = JumpButtonFontSize, BackgroundColor = Colors.Transparent,
		};
		button.SetDynamicResource(Button.TextColorProperty, "AppText");
		string target = label == "#" ? "titles or groups beginning with a number or symbol" : label;
		SemanticProperties.SetDescription(button, $"Jump to {target}");
		button.Clicked += this.HandleJumpLetterClicked;
		return button;
	}

	private void RefreshSetlistJumpLetters()
	{
		this.SetlistJumpLetters.Children.Clear();
		foreach (SetlistGroup group in this.setlistGroups)
		{
			Button button = new()
			{
				Text = group.Key,
				CommandParameter = group,
				Padding = 0,
				HeightRequest = JumpButtonHeight,
				MinimumHeightRequest = JumpButtonHeight,
				FontSize = JumpButtonFontSize,
				BackgroundColor = Colors.Transparent,
			};
			button.SetDynamicResource(Button.TextColorProperty, "AppText");
			SemanticProperties.SetDescription(button, $"Jump to setlists beginning with {group.Key}");
			button.Clicked += this.HandleSetlistJumpLetterClicked;
			this.SetlistJumpLetters.Children.Add(button);
		}
	}

	private void HandleJumpLetterClicked(object? sender, EventArgs e)
	{
		if (sender is Button { CommandParameter: ValueTuple<SongRow, SongGroup?> target })
		{
			this.songListPosition.Cancel();
			this.SongList.ScrollTo(target.Item1, target.Item2, ScrollToPosition.Start, animate: false);
		}
	}

	private void HandleSetlistJumpLetterClicked(object? sender, EventArgs e)
	{
		if (sender is Button { CommandParameter: SetlistGroup group } && group.Count > 0)
		{
			this.SetlistList.ScrollTo(group[0], group, ScrollToPosition.Start, animate: false);
		}
	}

	private async Task RunUiOperationAsync(Func<Task> operation)
	{
		try
		{
			await operation().ConfigureAwait(true);
		}
#pragma warning disable CA1031 // This is the final UI event boundary; report failures without terminating the app.
		catch (Exception exception)
		{
			this.Status.Text = exception.Message;
		}
#pragma warning restore CA1031
	}

	private async void HandleQuickInstrumentChanged(object? sender, EventArgs e)
	{
		if (!this.performanceLocked && this.currentSongIndex >= 0 && this.currentSongIndex < this.performanceSongs.Count)
		{
			this.instrumentOverride = this.QuickInstrument.SelectedId;
			await this.ShowSongAsync(
				this.performanceSongs[this.currentSongIndex],
				this.performanceSongs,
				this.currentSongIndex,
				this.performanceContextName,
				displayOnly: true).ConfigureAwait(true);
		}
	}

	private async void HandleQuickDisplayChanged(object? sender, EventArgs e)
	{
		if (!this.restoringQuickTranspose && this.PerformanceSurface.IsVisible && this.showingHtmlChart && !this.performanceLocked
			&& this.currentSongIndex >= 0 && this.currentSongIndex < this.performanceSongs.Count)
		{
			if (ReferenceEquals(sender, this.QuickTranspose) && this.quickTransposeTarget is { } target)
			{
				int offset = this.QuickTranspose.Offset;
				if (offset == 0)
				{
					this.quickTransposeOffsets.Remove(target);
				}
				else
				{
					this.quickTransposeOffsets[target] = offset;
				}
			}

			await this.ShowSongAsync(
				this.performanceSongs[this.currentSongIndex],
				this.performanceSongs,
				this.currentSongIndex,
				this.performanceContextName,
				displayOnly: true).ConfigureAwait(true);
		}
	}

	private int GetQuickTransposeOffset((Guid Song, Guid? Instrument) target)
	{
		Guid bookId = this.session.Database!.Id;
		if (this.quickTransposeBookId != bookId)
		{
			this.quickTransposeBookId = bookId;
			this.quickTransposeOffsets.Clear();
		}

		return this.quickTransposeOffsets.GetValueOrDefault(target);
	}

	private void UpdateQuickTranspose((Guid Song, Guid? Instrument) target, string? baseKey, int offset)
	{
		this.quickTransposeTarget = target;
		this.restoringQuickTranspose = true;
		try
		{
			this.QuickTranspose.OriginalKey = baseKey;
			this.QuickTranspose.Offset = offset;
		}
		finally
		{
			this.restoringQuickTranspose = false;
		}
	}

	private async Task ShowSongAsync(
		SongRow song,
		IReadOnlyList<SongRow> context,
		int index,
		string? contextName,
		bool startAtEnd = false,
		bool restorePosition = true,
		bool displayOnly = false,
		Guid? sheetOverride = null)
	{
		if (!displayOnly)
		{
			this.songListPosition.Capture(this.SongList, onlyIfEmpty: this.PerformanceSurface.IsVisible);
			this.openedSheetId = sheetOverride;
			this.CloseMetronomePanel();
		}

		int generation = ++this.viewerGeneration;
		this.viewerReady = false;
		await this.RunUiOperationAsync(async () =>
		{
			Guid? entryId = this.performanceSetlistId.HasValue && index >= 0 && index < this.performanceEntryIds.Count
				? this.performanceEntryIds[index] : null;
			if (entryId.HasValue && this.currentPositionKey?.EntryId is Guid previousEntry && previousEntry != entryId
				&& this.session.Database!.BookSettings.StopMetronomeOnSetlistTransition)
			{
				this.metronome.Stop();
			}

			this.UpdatePerformanceSongContext(song.Id, entryId);

			var assigned = this.session.Instruments.GetAssignedProfiles(song.Id);
			if (this.instrumentOverride.HasValue && !assigned.Any(profile => profile.Id == this.instrumentOverride))
			{
				this.instrumentOverride = null;
			}

			Guid? entryInstrument = this.performanceSetlistId is Guid setlist && entryId is Guid entry
				? this.session.GetSetlistEntrySettings(setlist, entry).InstrumentProfileId : null;
			Guid? effectiveInstrument = this.instrumentOverride ?? entryInstrument
				?? this.session.Instruments.ResolveInstrument(song.Id, this.session.ActiveInstrumentId);
			var transposeTarget = (song.Id, effectiveInstrument);
			int transposeOffset = this.GetQuickTransposeOffset(transposeTarget);
			this.QuickInstrument.Update(assigned, this.session.Instruments.GetProfiles().FirstOrDefault(profile => profile.Id == effectiveInstrument));
			this.QuickInstrument.IsEnabled = !this.performanceLocked;
			SongBrowserProfile.Mark("presentation requested");
			SongPresentation presentation = await this.session.GetPresentationAsync(
				song.Id,
				setlistId: this.performanceSetlistId,
				entryId: entryId,
				notationOverride: this.QuickNotation.SelectedIndex > 0 ? (string)this.QuickNotation.SelectedItem : null,
				transposeOffset: transposeOffset,
				instrumentOverride: this.instrumentOverride,
				sheetOverride: this.openedSheetId).ConfigureAwait(true);
			SongBrowserProfile.Mark("presentation returned");
			if (generation == this.viewerGeneration)
			{
				this.viewerReady = false;
				this.performanceSongs = context;
				this.currentSongIndex = index;
				this.performanceContextName = contextName;
				this.PerformanceTitle.Text = presentation.Title;
				this.UpdateQuickTranspose(transposeTarget, presentation.OriginalKey, transposeOffset);
				this.PerformanceContext.Text = contextName is null ? string.Empty : contextName + " ·";
				this.PerformanceContext.IsVisible = contextName is not null;
				this.PerformancePosition.Text = this.currentSongIndex >= 0 ? $"{this.currentSongIndex + 1:N0} / {context.Count:N0}" : string.Empty;
				this.PreviousSongButton.IsEnabled = this.currentSongIndex > 0;
				this.NextSongButton.IsEnabled = this.currentSongIndex >= 0 && this.currentSongIndex + 1 < context.Count;
				this.ManagementSurface.IsVisible = false;
				this.ViewerLoading.Text = "Opening sheet…";
				this.ViewerLoading.IsVisible = true;
				this.PerformanceSurface.IsVisible = true;
				this.metronomeTimer.Start();
				this.UpdateScreenPolicy();
				await Task.Yield();
				if (generation == this.viewerGeneration)
				{
					this.showingHtmlChart = presentation.PdfPath is null;
					this.UpdatePerformanceToolbar();
					this.QuickNotation.IsEnabled = this.showingHtmlChart && !this.performanceLocked;
					this.QuickTranspose.IsEnabled = this.QuickNotation.IsEnabled;
					Func<Stream>? openPdf = presentation.PdfPath is string path
						? () => new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 1, FileOptions.SequentialScan) : null;
					this.currentPositionKey = new(song.Id, entryId, presentation.FileId);
					DocumentViewerPosition? savedPosition = restorePosition
						? this.positionStore.GetHistory(this.session.Database!.Id).Find(this.currentPositionKey) : null;
					DocumentViewerContent content = new(presentation.Html, openPdf, savedPosition, this.session.Database!.BookSettings.InputBindings);
					await this.LoadPerformanceSheetAsync(content, generation, startAtEnd).ConfigureAwait(true);
					if (generation == this.viewerGeneration)
					{
						this.Status.Text = "Showing the selected sheet.";
						this.FocusSongViewer();
						if (!displayOnly)
						{
							this.session.RecordSongAccess(song.Id);
						}

						try
						{
							if (!displayOnly)
							{
								await this.performanceStore.RecordAsync(
									this.session.Database!.Id, this.performanceSetlistId, context, index, entryId, contextName)
									.ConfigureAwait(true);
							}
						}
						catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
						{
							this.Status.Text = "Showing the sheet. The last performance could not be saved on this device.";
						}

						if (!displayOnly && generation == this.viewerGeneration && this.metronome.IsRunning)
						{
							await this.metronome.StartAsync(this.session.GetMetronomeSettings(song.Id)).ConfigureAwait(true);
						}
					}
				}
			}
		}).ConfigureAwait(true);
	}

	private async Task LoadPerformanceSheetAsync(DocumentViewerContent content, int generation, bool startAtEnd)
	{
		try
		{
			SongBrowserProfile.Mark("document load requested");
			await this.documentViewer.LoadAsync(content, generation, startAtEnd).ConfigureAwait(true);
		}
		catch (Exception error) when (generation == this.viewerGeneration)
		{
			this.ViewerLoading.Text = error.Message;
			throw;
		}
	}

	private int FindSetlistEntryIndex(Guid entryId)
	{
		int result = -1;
		for (int index = 0; index < this.selectedSetlistEntries.Count; index++)
		{
			if (this.selectedSetlistEntries[index].EntryId == entryId)
			{
				result = index;
				break;
			}
		}

		return result;
	}

	private int FindVisibleSongIndex(Guid songId)
	{
		int result = -1;
		for (int index = 0; index < this.visibleSongs.Count; index++)
		{
			if (this.visibleSongs[index].Id == songId)
			{
				result = index;
				break;
			}
		}

		return result;
	}

	private string IncludeMetadataRefresh(string status)
	{
		int updatedSongCount = this.session.LastMetadataRefresh?.UpdatedSongCount ?? 0;
		string result = updatedSongCount > 0 ? $"{status} Refreshed directive metadata for {updatedSongCount:N0} song(s)." : status;
		IReadOnlyList<ExternalBookProblem> problems = this.session.LastMetadataRefresh?.Problems ?? [];
		return problems.Count == 0 ? result
			: $"{result} Metadata refresh skipped {problems.Count:N0} sheet(s); existing catalog data retained. See Options > Validate Book.";
	}

	private async Task RunBookMutationAsync(Func<Task> operation)
	{
		if (this.bookMutationInProgress)
		{
			this.Status.Text = "Another book operation is still running.";
		}
		else
		{
			this.bookMutationInProgress = true;
			this.UpdateSetlistEditorControls();
			this.SetlistEntries.CanReorderItems = false;
			this.ImportButton.IsEnabled = false;
			this.NewBookButton.IsEnabled = false;
			this.OpenBookButton.IsEnabled = false;
			this.RenameBookButton.IsEnabled = false;
			try
			{
				await this.RunUiOperationAsync(operation).ConfigureAwait(true);
			}
			finally
			{
				this.OpenBookButton.IsEnabled = true;
				this.RenameBookButton.IsEnabled = true;
				this.NewBookButton.IsEnabled = true;
				this.ImportButton.IsEnabled = true;
				this.bookMutationInProgress = false;
				this.SetlistEntries.CanReorderItems = this.editingSetlist;
				this.UpdateSetlistEditorControls();
				_ = this.ProcessPendingFilesAsync();
			}
		}
	}

	private async Task SyncSongViewerPageHeightAsync()
	{
		if (!this.viewerReady || !this.showingHtmlChart || !this.PerformanceSurface.IsVisible
			|| this.SongViewer.Handler is null)
		{
			return;
		}

		int generation = this.viewerGeneration;
		int pageHeight = (int)Math.Round(this.SongViewer.Height, MidpointRounding.AwayFromZero);
		if (pageHeight > 0)
		{
			string height = pageHeight.ToString(CultureInfo.InvariantCulture);
			string script = $$"""
				(() => {
					document.documentElement.style.setProperty('--page-block-size', '{{height}}px');
					document.querySelector('.chord-sheet')?.dispatchEvent(new Event('menees-chords-repaginate'));
				})();
				""";
			try
			{
				_ = await this.SongViewer.EvaluateJavaScriptAsync(script).ConfigureAwait(true);
			}
			catch (InvalidOperationException) when (generation != this.viewerGeneration || !this.PerformanceSurface.IsVisible)
			{
				// A pending resize belongs to a viewer that has since been closed or replaced.
			}
			catch (System.Runtime.InteropServices.COMException) when (generation != this.viewerGeneration || !this.viewerReady)
			{
				// Windows may report native browser teardown after the resize was dispatched.
			}
		}
	}

	private void ShowManagementTab(bool showSetlists, bool preserveSongTab = false)
	{
		this.SongToolbar.IsVisible = !showSetlists && !this.selectingSongs;
		this.SongSelectionToolbar.IsVisible = !showSetlists && this.selectingSongs;
		this.SongSurface.IsVisible = !showSetlists;
		this.SetlistSurface.IsVisible = showSetlists;
		if (showSetlists || !preserveSongTab)
		{
			this.ManagementTabs.SelectedIndex = showSetlists ? SetlistsTabIndex : 0;
		}
	}

	#endregion
}
