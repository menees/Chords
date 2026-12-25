#region Using Directives

using System.Text;
using Menees.Chords.Book.Application;
using Menees.Chords.Book.Maui.Platforms.Windows;
using Menees.Chords.Db;
using Menees.Chords.Parsers;

#endregion

namespace Menees.Chords.Book.Maui;

public sealed partial class SongEditorPage : ContentPage
{
	#region Private Data

	private readonly SongEditDocument original;
	private readonly BookSession session;
	private readonly WindowsSongTextEditor editor;
	private readonly WindowsSaveShortcut saveShortcut;
	private readonly IDispatcherTimer previewTimer;
	private readonly CancellationTokenSource lifetime = new();
	private readonly TaskCompletionSource<bool> completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
	private readonly Dictionary<Guid, string> selectedSetlists = [];
	private bool selectorsLoaded;
	private bool saving;
	private bool loading;
	private bool ready;
	private bool closed;
	private bool previewRunning;
	private bool previewPending;
	private int editVersion;
	private DisplayProfile? previewProfile;

	#endregion

	#region Public API

	public SongEditorPage(BookSession session)
		: this(new SongEditDocument(Guid.Empty, 0, string.Empty, [], [], null, null, string.Empty), session)
	{
		this.Title = "New Song";
		this.heading.Text = this.Title;
		this.saveButton.SetIcon("Save", "Save and Open Song (Ctrl+S)");
		this.editingHint.Text = "Paste or type a song. Enter a title or include a title directive.";
		this.editingHint.IsVisible = true;
	}

	public SongEditorPage(SongEditDocument original, BookSession session)
	{
		this.original = original;
		this.session = session;
		this.InitializeComponent();
		this.metadataEditor.Load(original);
		this.songDetails.IsVisible = original.SongId != Guid.Empty;
		FluentMenuItem[] conversionItems =
		[
			new("Convert To ChordPro", () => this.HandleConvertChordPro(this, EventArgs.Empty)),
			new("Convert To Chords Over Text", () => this.HandleConvertChordsOverText(this, EventArgs.Empty)),
		];
		this.convertButton.MenuItems = conversionItems;
		this.Loaded += async (_, _) => await this.LoadSelectorsAsync().ConfigureAwait(true);
		this.editorArea.IsVisible = original.Text is not null;
		this.showPreview.IsEnabled = original.Text is not null;
		this.revertButton.IsVisible = original.Text is not null;
		this.text.IsEnabled = false;
		this.editingHint.Text = original.Text is null
			? "Metadata editing only. PDF and OpenSong source files are preserved."
			: string.Empty;
		this.editingHint.IsVisible = original.Text is null;
		this.editor = new WindowsSongTextEditor(this.text);
		this.editor.SaveRequested += this.HandleSave;
		this.editor.OpenLinkRequested += this.HandleOpenLink;
		this.saveShortcut = new(this, () => this.HandleSave(this, EventArgs.Empty));
		this.editor.PreviewChanged += (_, _) => this.QueuePreview();
		this.previewTimer = this.Dispatcher.CreateTimer();
		this.previewTimer.Interval = TimeSpan.FromMilliseconds(350);
		this.previewTimer.IsRepeating = false;
		this.previewTimer.Tick += async (_, _) => await this.RefreshPreviewAsync().ConfigureAwait(true);
		this.text.Loaded += this.HandleEditorLoaded;
	}

	public Task<bool> Completion => this.completion.Task;

	public Guid? SavedSongId { get; private set; }

	#endregion

	#region Protected Methods

	protected override bool OnBackButtonPressed()
	{
		this.HandleCancel(this, EventArgs.Empty);
		return true;
	}

	#endregion

	#region Private Methods

	private async Task LoadSelectorsAsync()
	{
		if (!this.selectorsLoaded)
		{
			this.selectorsLoaded = true;
			try
			{
				BookMetadataValueIndex suggestions = await Task.Run(this.session.GetMetadataValueSuggestions, this.lifetime.Token).ConfigureAwait(true);
				if (!this.closed)
				{
					this.metadataEditor.LoadSuggestions(suggestions);
				}
			}
			catch (OperationCanceledException)
			{
				// Closing an editor cancels background suggestions.
			}
#pragma warning disable CA1031 // Suggestions must not prevent editing or discard the buffer.
			catch (Exception exception)
			{
				this.status.Text = exception.Message;
			}
#pragma warning restore CA1031
		}
	}

	private async void HandleEditorLoaded(object? sender, EventArgs e)
	{
		if (!this.loading && !this.ready && !this.closed && this.original.Text is not null)
		{
			this.loading = true;
			try
			{
				await this.editor.LoadAsync(this.original.Text, this.lifetime.Token).ConfigureAwait(true);
				if (!this.closed)
				{
					await this.editor.MatchUiFontAsync(this.metadataEditor.TitleEntry, this.lifetime.Token).ConfigureAwait(true);

					this.ready = true;
					this.editorToolbar.IsEnabled = true;
					this.text.IsEnabled = true;
					new WindowsDocumentViewer(this.text).ApplyTheme();
					this.QueuePreview();
				}
			}
#pragma warning disable CA1031 // Report initialization failures without losing the original source or preventing Cancel.
			catch (Exception exception)
			{
				if (!this.closed)
				{
					this.status.Text = "Could not load the song editor: " + exception.Message;
				}
			}
#pragma warning restore CA1031
			finally
			{
				this.loading = false;
			}
		}
	}

	private async void HandlePreviewChanged(object? sender, CheckedChangedEventArgs e)
	{
		this.preview.IsVisible = e.Value;
		Grid.SetColumnSpan(this.text, e.Value ? 1 : 2);
		this.QueuePreview();
		try
		{
			await this.editor.SetPreviewEnabledAsync(e.Value, this.lifetime.Token).ConfigureAwait(true);
		}
#pragma warning disable CA1031 // Report browser failures at the final UI boundary without losing edits.
		catch (Exception exception)
		{
			if (!this.closed)
			{
				this.status.Text = "Preview: " + exception.Message;
			}
		}
#pragma warning restore CA1031
	}

	private void QueuePreview()
	{
		this.editVersion++;
		this.previewTimer.Stop();
		if (this.ready && !this.closed && this.showPreview.IsChecked)
		{
			this.previewPending = true;
			this.previewTimer.Start();
		}
	}

	private async Task RefreshPreviewAsync()
	{
		if (!this.previewRunning && this.ready && !this.closed && this.showPreview.IsChecked)
		{
			this.previewRunning = true;
			try
			{
				if (this.previewPending && !this.closed && this.showPreview.IsChecked)
				{
					this.previewPending = false;
					int version = this.editVersion;
					string source = await this.editor.GetPreviewTextAsync(this.lifetime.Token).ConfigureAwait(true);
					DisplayProfile profile = this.previewProfile ??= this.session.GetEffectiveDisplaySettings(
						this.original.SongId == Guid.Empty ? null : this.original.SongId);
					string html = await Task.Run(() => SongDisplaySettings.Render(Document.Parse(source), profile, responsivePages: false), this.lifetime.Token)
						.ConfigureAwait(true);
					if (!this.closed && version == this.editVersion && this.showPreview.IsChecked)
					{
						this.preview.Source = new HtmlWebViewSource { Html = html };
					}
				}
			}
#pragma warning disable CA1031 // Preview errors never replace or save the editor buffer.
			catch (Exception exception)
			{
				if (!this.closed)
				{
					this.status.Text = "Preview: " + exception.Message;
				}
			}
#pragma warning restore CA1031
			finally
			{
				this.previewRunning = false;
				if (this.previewPending && !this.closed && this.showPreview.IsChecked)
				{
					this.previewTimer.Start();
				}
			}
		}
	}

	private async void HandleConvertChordPro(object? sender, EventArgs e)
		=> await this.ConvertTextAsync(SourceFormat.ChordPro).ConfigureAwait(true);

	private async void HandleConvertChordsOverText(object? sender, EventArgs e)
		=> await this.ConvertTextAsync(SourceFormat.ChordOverText).ConfigureAwait(true);

	private async void HandleClean(object? sender, EventArgs e)
		=> await this.TransformTextAsync(source => new Cleaner(source).CleanText).ConfigureAwait(true);

	private Task ConvertTextAsync(SourceFormat target)
	{
		bool longNames = this.session.Database!.BookSettings.UseLongChordProDirectiveNames;
		return this.TransformTextAsync(source => SongTextConversion.Convert(source, target, longNames, this.lifetime.Token));
	}

	private Task TransformTextAsync(Func<string, string> transform)
		=> this.RunOperationAsync(async () =>
		{
			string source = await this.editor.GetTextAsync(this.lifetime.Token).ConfigureAwait(true);
			string updated = await Task.Run(() => transform(source), this.lifetime.Token).ConfigureAwait(true);
			if (source != await this.editor.GetTextAsync(this.lifetime.Token).ConfigureAwait(true))
			{
				throw new InvalidOperationException("The editor text changed. Run the command again for the current text.");
			}

			if (updated != source)
			{
				await this.editor.ReplaceTextAsync(updated, this.lifetime.Token).ConfigureAwait(true);
			}
		});

	private async void HandleCopyLyrics(object? sender, EventArgs e)
		=> await this.RunOperationAsync(async () =>
		{
			CancellationToken token = this.lifetime.Token;
			string source = await this.editor.GetTextAsync(token).ConfigureAwait(true);
			string? title = this.metadataEditor.TitleEntry.Text;
			string artists = string.Join(", ", this.metadataEditor.Artists);
			string lyrics = await Task.Run(() => SongTextConversion.ExtractLyrics(source, title, artists, token), token).ConfigureAwait(true);
			if (lyrics.Length == 0)
			{
				this.status.Text = "There are no lyrics to copy.";
			}
			else
			{
				await Clipboard.Default.SetTextAsync(lyrics).ConfigureAwait(true);
				this.status.Text = "Lyrics copied.";
			}
		}).ConfigureAwait(true);

	private async void HandleOpenLink(object? sender, Uri uri)
		=> await this.RunOperationAsync(
			async () =>
			{
				if (!await Launcher.Default.TryOpenAsync(uri).ConfigureAwait(true))
				{
					this.status.Text = "The link could not be opened.";
				}
			},
			disablePage: false).ConfigureAwait(true);

	private async void HandleFind(object? sender, EventArgs e)
		=> await this.RunOperationAsync(() => this.editor.FindAsync(false, this.lifetime.Token), disablePage: false).ConfigureAwait(true);

	private async void HandleRedo(object? sender, EventArgs e)
		=> await this.RunOperationAsync(() => this.editor.RedoAsync(this.lifetime.Token), disablePage: false).ConfigureAwait(true);

	private async void HandleUndo(object? sender, EventArgs e)
		=> await this.RunOperationAsync(() => this.editor.UndoAsync(this.lifetime.Token), disablePage: false).ConfigureAwait(true);

	private async void HandleSongDetails(object? sender, EventArgs e)
		=> await this.RunOperationAsync(
			() => ScreenNavigation.PushAsync(this, new SongDetailsPage(this.session, this.original.SongId, this.original.FileId)),
			requireEditor: false,
			disablePage: false).ConfigureAwait(true);

	private async void HandleImportMetadata(object? sender, EventArgs e)
		=> await this.RunOperationAsync(async () =>
		{
			string source = await this.editor.GetTextAsync(this.lifetime.Token).ConfigureAwait(true);
			SongFileAnalysis analysis = await Task.Run(
				() => SongFileAnalyzer.Analyze(Encoding.UTF8.GetBytes(source), "Song.txt"), this.lifetime.Token).ConfigureAwait(true);
			if (analysis.MediaKind != MediaKind.Text || analysis.SourceFormat == SourceFormat.OpenSongXml)
			{
				throw new InvalidOperationException("Import requires ChordPro, chord-over-text, or mixed song text.");
			}

			if (source != await this.editor.GetTextAsync(this.lifetime.Token).ConfigureAwait(true))
			{
				throw new InvalidOperationException("The editor text changed. Read song details from the current text again.");
			}

			this.metadataEditor.ApplySourceMetadata(analysis);
		}).ConfigureAwait(true);

	private async void HandleRevert(object? sender, EventArgs e)
		=> await this.RunOperationAsync(async () =>
		{
			if (await this.DisplayAlertAsync("Revert song text?", "Replace the buffer with the saved text? You can undo this change.", "Revert", "Cancel")
				.ConfigureAwait(true))
			{
				await this.editor.ReplaceTextAsync(this.original.Text!, this.lifetime.Token).ConfigureAwait(true);
			}
		}).ConfigureAwait(true);

	private async void HandleAddToSetlist(object? sender, EventArgs e)
		=> await this.RunOperationAsync(
		async () =>
		{
			IReadOnlyList<SetlistRow> setlists = this.session.GetSetlists();
			if (setlists.Count == 0)
			{
				await this.DisplayAlertAsync("Add to Setlist", "Create a setlist from the Setlists tab, then select it here.", "OK").ConfigureAwait(true);
			}
			else
			{
				string[] choices =
				[
					.. setlists.Select((setlist, index) =>
						$"{index + 1}. {(this.selectedSetlists.ContainsKey(setlist.Id) ? "✓ " : string.Empty)}{setlist.Name}"),
				];
				string? choice = await this.DisplayActionSheetAsync("Add to Setlist on Save", "Cancel", null, choices).ConfigureAwait(true);
				int selected = Array.IndexOf(choices, choice);
				if (selected >= 0)
				{
					SetlistRow setlist = setlists[selected];
					if (!this.selectedSetlists.Remove(setlist.Id)
						&& await SetlistAddition.ConfirmAsync(
						this, this.session, setlist, (Guid[])[this.original.SongId], cancellationToken: this.lifetime.Token)
							.ConfigureAwait(true))
					{
						this.selectedSetlists.Add(setlist.Id, setlist.Name);
					}

					this.pendingSetlists.Text = "Add on Save · " + string.Join(", ", this.selectedSetlists.Values);
					this.pendingSetlists.IsVisible = this.selectedSetlists.Count > 0;
				}
			}
		},
		requireEditor: false).ConfigureAwait(true);

	private SongEditMetadata GetMetadata()
		=> this.metadataEditor.GetMetadata() with { AddToSetlists = (Guid[])[.. this.selectedSetlists.Keys] };

	private async void HandleExportMetadata(object? sender, EventArgs e)
		=> await this.RunOperationAsync(async () =>
		{
			string source = await this.editor.GetTextAsync(this.lifetime.Token).ConfigureAwait(true);
			SongEditMetadata metadata = this.GetMetadata();
			MetadataDirectiveImport import = await Task.Run(() => new MetadataDirectiveImport(source, metadata), this.lifetime.Token).ConfigureAwait(true);
			if (import.Proposals.Count == 0)
			{
				await this.DisplayAlertAsync("Song Details", "The song text already matches these details.", "OK").ConfigureAwait(true);
			}
			else
			{
				MetadataImportPage page = new(import);
				await ScreenNavigation.PushAsync(this, page).ConfigureAwait(true);
				string? updated = await page.Completion.ConfigureAwait(true);
				if (updated is not null)
				{
					if (source != await this.editor.GetTextAsync(this.lifetime.Token).ConfigureAwait(true))
					{
						throw new InvalidOperationException("The editor text changed during review. Review writing song details to text again.");
					}

					await this.editor.ReplaceTextAsync(updated, this.lifetime.Token).ConfigureAwait(true);
				}
			}
		}).ConfigureAwait(true);

	private async void HandleSave(object? sender, EventArgs e)
		=> await this.RunOperationAsync(this.SaveAndCloseAsync).ConfigureAwait(true);

	private async Task SaveAndCloseAsync()
	{
		string? source = this.original.Text is null ? null : await this.editor.GetTextAsync(this.lifetime.Token).ConfigureAwait(true);
		if (this.original.SongId == Guid.Empty)
		{
			this.SavedSongId = await this.session.CreateSongAsync(
				this.GetMetadata(), source ?? string.Empty).ConfigureAwait(true);
		}
		else
		{
			IReadOnlyList<string> warnings = await this.session.SaveSongEditAsync(this.original, this.GetMetadata(), source)
				.ConfigureAwait(true);
			this.SavedSongId = this.original.SongId;
			if (warnings.Count > 0)
			{
				await this.DisplayAlertAsync("Saved with metadata warnings", string.Join(Environment.NewLine, warnings), "OK").ConfigureAwait(true);
			}
		}

		await this.CloseAsync(true).ConfigureAwait(true);
	}

	private async void HandleCancel(object? sender, EventArgs e)
		=> await this.RunOperationAsync(
		async () =>
		{
			string? source = this.ready ? await this.editor.GetTextAsync(this.lifetime.Token).ConfigureAwait(true) : this.original.Text;
			bool changed = this.selectedSetlists.Count > 0 || this.metadataEditor.HasChanges || source != this.original.Text;
			await ScreenNavigation.LeaveEditorAsync(this, changed, this.SaveAndCloseAsync, () => this.CloseAsync(false)).ConfigureAwait(true);
		},
		requireEditor: false).ConfigureAwait(true);

	private async Task CloseAsync(bool saved)
	{
		this.closed = true;
		this.previewTimer.Stop();
		await this.lifetime.CancelAsync().ConfigureAwait(true);
		this.saveShortcut.Dispose();
		this.editor.Dispose();
		await this.Navigation.PopAsync().ConfigureAwait(true);
		this.completion.TrySetResult(saved);
		this.lifetime.Dispose();
	}

	private async Task RunOperationAsync(Func<Task> operation, bool requireEditor = true, bool disablePage = true)
	{
		if (!this.saving && !this.closed && !this.metadataEditor.IsSelecting)
		{
			if (requireEditor && this.original.Text is not null && !this.ready)
			{
				this.status.Text = "Wait for the song editor to finish loading.";
			}
			else
			{
				this.saving = true;
				this.status.Text = string.Empty;
				this.IsEnabled = !disablePage;
				try
				{
					await operation().ConfigureAwait(true);
				}
#pragma warning disable CA1031 // Keep unsaved buffers and report failures at the final UI boundary.
				catch (Exception exception)
				{
					this.status.Text = exception.Message;
				}
#pragma warning restore CA1031
				finally
				{
					this.saving = false;
					this.IsEnabled = true;
				}
			}
		}
	}

	#endregion
}
