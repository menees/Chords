#region Using Directives

using System.Globalization;
using Menees.Chords.Db;
using Menees.Chords.Transformers;

#endregion

namespace Menees.Chords.Book.Maui;

/// <summary>Edits the saved settings of the current arrangement. Presets fill in the draft once.</summary>
internal sealed partial class SongPerformancePage : ContentPage
{
	#region Private Data

	private const int MaximumFret = 24;
	private const int MaximumTranspose = 24;
	private readonly BookSession session;
	private readonly Guid bookId;
	private readonly Guid songId;
	private readonly long revision;
	private readonly SongPerformance original;
	private readonly Picker capo = new();
	private readonly Picker transpose = new();
	private readonly Picker spelling = new();
	private readonly Picker written = new();
	private readonly Label status = new();
	private readonly TaskCompletionSource<bool> completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
	private bool busy;

	#endregion

	#region Constructors

	public SongPerformancePage(BookSession session, Guid songId)
	{
		this.Title = "Performance Settings";
		this.session = session;
		this.bookId = session.Database!.Id;
		this.songId = songId;
		Song song = session.Database.Songs.Single(item => item.Id == songId);
		this.original = song.Performance;
		this.revision = song.Revision.Revision;
		IReadOnlyList<string> capos = SongMetadata.GetValues(song, "capo");
		string? sourceCapo = capos.Count > 0 ? capos[0] : null;
		string source = sourceCapo is null ? "No capo" : "Capo " + sourceCapo;
		this.capo.ItemsSource = new[] { "Use chart settings (" + source + ")", "No capo" }
			.Concat(Enumerable.Range(1, MaximumFret).Select(fret => $"Capo {fret}")).ToArray();
		this.transpose.ItemsSource = Enumerable.Range(-MaximumTranspose, (MaximumTranspose * 2) + 1)
			.Select(offset => offset.ToString("+0;-0;0", CultureInfo.CurrentCulture)).ToArray();
		this.spelling.ItemsSource = Enum.GetNames<AccidentalPreference>();
		this.written.ItemsSource = new[] { "Capo shapes", "Concert chords" };
		Grid writtenRow = ScreenLayout.LabeledControl("Written Chords", this.written);
		writtenRow.IsVisible = sourceCapo is not null;
		this.capo.SelectedIndex = (this.original.CapoFret ?? -1) + 1;
		this.transpose.SelectedIndex = this.original.TransposeSemitones + MaximumTranspose;
		this.spelling.SelectedItem = this.original.ChordSpellingPreference ?? nameof(AccidentalPreference.Default);
		this.written.SelectedIndex = this.original.WrittenToSoundingSemitones == 0 ? 1 : 0;

		Picker preset = new() { Title = "Choose a preset", ItemsSource = new[] { "Acoustic Guitar", "Bass", "Piano" } };
		preset.SelectedIndexChanged += (_, _) =>
		{
			if (preset.SelectedIndex >= 0)
			{
				this.capo.SelectedIndex = preset.SelectedIndex == 0 ? 0 : 1;
				this.transpose.SelectedIndex = MaximumTranspose;
				this.spelling.SelectedItem = nameof(AccidentalPreference.Default);
			}
		};

		FluentIconButton back = new() { Icon = "ArrowLeft", Description = "Back" };
		back.Clicked += async (_, _) => await this.CloseAsync().ConfigureAwait(true);
		FluentIconButton save = new() { Icon = "Save", Description = "Save" };
		save.Clicked += async (_, _) => await this.SaveAsync().ConfigureAwait(true);
		const int PagePadding = 16;
		const int RowSpacing = 12;
		VerticalStackLayout body = new()
		{
			Padding = PagePadding,
			Spacing = RowSpacing,
			Children =
			{
				new Label { Text = song.Title, FontAttributes = FontAttributes.Bold },
				ScreenLayout.LabeledControl("Apply Preset", preset),
				writtenRow,
				ScreenLayout.LabeledControl("Playing Capo", this.capo),
				ScreenLayout.LabeledControl("Transpose", this.transpose),
				ScreenLayout.LabeledControl("Chord Spelling", this.spelling),
				this.status,
			},
		};
		this.Content = ScreenLayout.Create(this.Title, new ScrollView { Content = body }, back, save);
	}

	#endregion

	#region Public Properties

	public Task<bool> Completion => this.completion.Task;

	#endregion

	#region Protected Methods

	protected override bool OnBackButtonPressed()
	{
		_ = this.CloseAsync();
		return true;
	}

	#endregion

	#region Private Methods

	private SongPerformance GetDraft() => this.original with
	{
		CapoFret = this.capo.SelectedIndex == 0 ? null : this.capo.SelectedIndex - 1,
		TransposeSemitones = this.transpose.SelectedIndex - MaximumTranspose,
		ChordSpellingPreference = this.spelling.SelectedIndex == 0 ? null : (string)this.spelling.SelectedItem,
		WrittenToSoundingSemitones = this.written.SelectedIndex == 1 ? 0 : null,
	};

	private Task CloseAsync() => this.busy
		? Task.CompletedTask
		: ScreenNavigation.LeaveEditorAsync(this, this.original != this.GetDraft(), this.SaveAsync, () => this.LeaveAsync(false));

	private async Task SaveAsync()
	{
		if (!this.busy)
		{
			this.busy = true;
			try
			{
				SongPerformance draft = this.GetDraft();
				if (draft != this.original)
				{
					await this.session.SaveSongPerformanceAsync(this.bookId, this.songId, this.revision, draft).ConfigureAwait(true);
				}

				await this.LeaveAsync(draft != this.original).ConfigureAwait(true);
			}
#pragma warning disable CA1031 // Preserve the draft on a failed save at the UI boundary.
			catch (Exception exception)
			{
				this.status.Text = exception.Message;
			}
#pragma warning restore CA1031
			finally
			{
				this.busy = false;
			}
		}
	}

	private async Task LeaveAsync(bool saved)
	{
		await this.Navigation.PopAsync().ConfigureAwait(true);
		this.completion.TrySetResult(saved);
	}

	#endregion
}
