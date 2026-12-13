#region Using Directives

using System.Globalization;
using Menees.Chords.Book.Application;
using Menees.Chords.Db;
using Microsoft.Maui.Layouts;

#endregion

namespace Menees.Chords.Book.Maui;

public sealed partial class SongInstrumentSettingsPage : ContentPage
{
	#region Private Data

	private const int PagePadding = 16;
	private const int ControlSpacing = 8;
	private const int MaximumSemitones = 24;
	private readonly BookSession session;
	private readonly Guid songId;
	private readonly SetlistEntrySettings? entry;
	private readonly InstrumentProfileInfo[] profiles;
	private readonly SongFileCatalogItem[] sheets;
	private readonly Dictionary<Guid, InstrumentDraft> drafts = [];
	private readonly TaskCompletionSource<bool> completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
	private readonly Picker entryInstrument = new();
	private readonly Label entryTranspose = new() { VerticalOptions = LayoutOptions.Center };
	private readonly Button clearTranspose = new();
	private readonly Picker instrument = new() { ItemDisplayBinding = new Binding(nameof(InstrumentProfileInfo.Name)) };
	private readonly Button add = new() { Text = "Add to Song" };
	private readonly Button remove = new() { Text = "Remove from Song" };
	private readonly Button reset = new() { Text = "Use Instrument Defaults" };
	private readonly Label settingsHeading = new() { FontAttributes = FontAttributes.Bold, VerticalOptions = LayoutOptions.Center };
	private readonly Label empty = new();
	private readonly Label status = new() { IsVisible = false };
	private readonly Microsoft.Maui.Controls.Entry transpose = new() { Placeholder = "-24 to +24" };
	private readonly Microsoft.Maui.Controls.Entry capo = new() { Keyboard = Keyboard.Numeric, Placeholder = "Use song capo" };
	private readonly Picker behavior = new()
	{
		ItemsSource = (string[])["Keep written chords", "Lower chords by capo fret", "Raise chords by capo fret"],
	};

	private readonly Picker spelling = new() { ItemsSource = Enum.GetNames<AccidentalPreference>() };
	private readonly Picker files = new();
	private readonly Grid instrumentRow;
	private readonly FlexLayout settingsHeader;
	private readonly VerticalStackLayout options;
	private InstrumentProfileInfo? selected;
	private bool loadingSelection;
	private bool clearEntryTranspose;
	private bool busy;
	private bool leaving;

	#endregion

	#region Constructors

	public SongInstrumentSettingsPage(BookSession session, Guid songId, SetlistEntrySettings? entry = null, Guid? preferred = null)
	{
		this.session = session;
		this.songId = songId;
		this.entry = entry;
		this.Title = "Song Instruments";
		this.profiles = [.. session.Instruments.GetProfiles()];
		this.sheets = [.. session.GetSongFiles(songId).Where(file => !file.IsArchived && !file.IsRecoveryVersion)];
		foreach (InstrumentProfileInfo profile in session.Instruments.GetAssignedProfiles(songId))
		{
			SongInstrumentSnapshot snapshot = session.Instruments.GetSongSettings(songId, profile.Id);
			this.drafts.Add(profile.Id, new(snapshot, snapshot.Options, Assigned: true));
		}

		this.files.ItemsSource = (string[])["Default sheet", .. this.sheets.Select(file => file.Name)];
		this.instrumentRow = ScreenLayout.LabeledControl("Assigned instrument", this.instrument);
		SemanticProperties.SetHeadingLevel(this.settingsHeading, SemanticHeadingLevel.Level3);
		this.settingsHeader = new()
		{
			Margin = new Thickness(PagePadding, ControlSpacing, 0, 0),
			Wrap = FlexWrap.Wrap,
			Children = { this.settingsHeading, this.reset },
		};
		this.options = this.CreateOptions();
		this.instrument.SelectedIndexChanged += (_, _) => this.SelectInstrument();
		this.add.Clicked += async (_, _) => await this.AddAsync().ConfigureAwait(true);
		this.remove.Clicked += (_, _) => this.RemoveSelected();
		this.reset.Clicked += (_, _) => this.ResetSelected();
		ToolTipProperties.SetText(this.add, "Choose a book instrument and assign it to this song");
		ToolTipProperties.SetText(this.remove, "Remove the selected instrument from this song");
		ToolTipProperties.SetText(this.reset, "Restore the selected instrument's defaults for this song");

		FluentIconButton back = new() { Icon = "ArrowLeft", Description = "Back" };
		back.Clicked += async (_, _) => await this.CloseAsync().ConfigureAwait(true);
		FluentIconButton save = new() { Icon = "Save", Description = "Save" };
		save.Clicked += async (_, _) => await this.SaveAsync().ConfigureAwait(true);
		this.Content = ScreenLayout.Create(this.Title, this.CreateBody(), back, save);
		this.RefreshAssigned(preferred ?? entry?.InstrumentProfileId ?? session.Instruments.ResolveInstrument(songId, session.ActiveInstrumentId));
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

	private Grid CreateBody()
	{
		VerticalStackLayout controls = new() { Padding = new Thickness(PagePadding, PagePadding, PagePadding, 0), Spacing = ControlSpacing };
		if (this.entry is not null)
		{
			string list = this.session.Database!.Setlists.Single(item => item.Id == this.entry.SetlistId).Name;
			controls.Children.Add(new Label { Text = $"{list} · This Setlist Entry", FontAttributes = FontAttributes.Bold });
			this.entryInstrument.ItemsSource = (string[])["Use song instrument", .. this.profiles.Select(item => item.Name)];
			this.entryInstrument.SelectedIndex = 1 + Array.FindIndex(this.profiles, item => item.Id == this.entry.InstrumentProfileId);
			controls.Children.Add(ScreenLayout.LabeledControl("Instrument", this.entryInstrument));
			if (this.entry.TransposeSemitones.HasValue)
			{
				this.clearTranspose.Clicked += (_, _) =>
				{
					this.clearEntryTranspose = !this.clearEntryTranspose;
					this.UpdateEntryTranspose();
				};
				this.UpdateEntryTranspose();
				controls.Children.Add(new HorizontalStackLayout { Spacing = ControlSpacing, Children = { this.entryTranspose, this.clearTranspose } });
			}
		}

		Label songHeading = new() { Text = "Song in This Book", FontAttributes = FontAttributes.Bold };
		SemanticProperties.SetHeadingLevel(songHeading, SemanticHeadingLevel.Level2);
		controls.Children.Add(songHeading);
		FlexLayout actions = new()
		{
			Wrap = FlexWrap.Wrap,
			Children = { this.add, this.remove },
		};
		this.add.Margin = new Thickness(0, 0, ControlSpacing, ControlSpacing);
		this.remove.Margin = new Thickness(0, 0, ControlSpacing, ControlSpacing);
		this.settingsHeading.Margin = new Thickness(0, ControlSpacing, ControlSpacing, ControlSpacing);
		this.reset.Margin = new Thickness(0, 0, 0, ControlSpacing);
		controls.Children.Add(actions);
		controls.Children.Add(this.instrumentRow);
		controls.Children.Add(this.settingsHeader);
		controls.Children.Add(this.empty);
		controls.Children.Add(this.status);
		Grid body = new() { RowDefinitions = [new(GridLength.Auto), new(GridLength.Star)] };
		body.Add(controls);
		body.Add(new ScrollView { Content = this.options }, 0, 1);
		return body;
	}

	private VerticalStackLayout CreateOptions() => new()
	{
		Padding = new Thickness(2 * PagePadding, ControlSpacing, PagePadding, PagePadding),
		Spacing = ControlSpacing,
		Children =
		{
			ScreenLayout.LabeledControl("Transpose (semitones)", this.transpose),
			ScreenLayout.LabeledControl("Capo fret (0–24)", this.capo),
			new Label { Text = "Leave the fret blank to use the song's capo. Enter 0 for no physical capo." },
			ScreenLayout.LabeledControl("Capo effect", this.behavior),
			ScreenLayout.LabeledControl("Chord spelling", this.spelling),
			ScreenLayout.LabeledControl("Preferred sheet", this.files),
		},
	};

	private void UpdateEntryTranspose()
	{
		this.entryTranspose.Text = this.clearEntryTranspose ? "Using song transpose"
			: $"Entry transpose {this.entry!.TransposeSemitones:+0;-0;0}";
		this.clearTranspose.Text = this.clearEntryTranspose ? "Restore Entry Transpose" : "Use Song Transpose";
	}

	private void RefreshAssigned(Guid? preferred)
	{
		InstrumentProfileInfo[] assigned = [.. this.profiles.Where(profile => this.drafts.GetValueOrDefault(profile.Id)?.Assigned == true)];
		this.loadingSelection = true;
		this.instrument.ItemsSource = assigned;
		int index = Array.FindIndex(assigned, profile => profile.Id == preferred);
		this.instrument.SelectedIndex = assigned.Length > 0 ? Math.Max(0, index) : -1;
		this.loadingSelection = false;
		this.LoadSelection();
		this.add.IsEnabled = assigned.Length < this.profiles.Length;
		this.empty.IsVisible = assigned.Length == 0;
		this.empty.Text = this.profiles.Length == 0 ? "Create a book instrument in Options → Instruments."
			: "Add an instrument to save settings for this song.";
	}

	private void SelectInstrument()
	{
		if (!this.loadingSelection)
		{
			try
			{
				this.CaptureSelection();
				this.LoadSelection();
				this.ShowError(string.Empty);
			}
			catch (Exception exception) when (exception is ArgumentException or FormatException or OverflowException)
			{
				this.ShowError(exception.Message);
				this.loadingSelection = true;
				this.instrument.SelectedItem = this.selected;
				this.loadingSelection = false;
			}
		}
	}

	private void LoadSelection()
	{
		this.selected = this.instrument.SelectedItem as InstrumentProfileInfo;
		bool hasSelection = this.selected is not null;
		this.instrumentRow.IsVisible = hasSelection;
		this.settingsHeader.IsVisible = hasSelection;
		this.settingsHeading.Text = this.selected is null ? string.Empty : $"Settings for {this.selected.Name}";
		this.options.IsVisible = hasSelection;
		this.remove.IsEnabled = hasSelection;
		this.reset.IsEnabled = hasSelection;
		if (this.selected is InstrumentProfileInfo profile)
		{
			this.LoadOptions(this.drafts[profile.Id].Options);
		}
	}

	private void LoadOptions(SongInstrumentOptions options)
	{
		this.transpose.Text = options.TransposeSemitones.ToString(CultureInfo.CurrentCulture);
		this.capo.Text = options.CapoFret?.ToString(CultureInfo.CurrentCulture) ?? string.Empty;
		this.behavior.SelectedIndex = (int)options.CapoBehavior;
		this.spelling.SelectedIndex = (int)options.Spelling;
		this.files.SelectedIndex = 1 + Array.FindIndex(this.sheets, file => file.Id == options.PreferredSongFileId);
	}

	private void CaptureSelection()
	{
		if (this.selected is InstrumentProfileInfo profile)
		{
			int shift = int.Parse(this.transpose.Text, CultureInfo.CurrentCulture);
			int? fret = string.IsNullOrWhiteSpace(this.capo.Text) ? null : int.Parse(this.capo.Text, CultureInfo.CurrentCulture);
			if (shift is < -MaximumSemitones or > MaximumSemitones || fret is < 0 or > MaximumSemitones)
			{
				throw new ArgumentException("Transpose must be -24 to +24. Use a blank capo fret or a number from 0 to 24.");
			}

			SongInstrumentOptions options = new(
				shift,
				fret,
				(CapoBehavior)this.behavior.SelectedIndex,
				(AccidentalPreference)this.spelling.SelectedIndex,
				this.files.SelectedIndex > 0 ? this.sheets[this.files.SelectedIndex - 1].Id : null);
			this.drafts[profile.Id] = this.drafts[profile.Id] with { Options = options };
		}
	}

	private async Task AddAsync()
		=> await this.RunAsync(async () =>
		{
			this.CaptureSelection();
			InstrumentProfileInfo[] available = [.. this.profiles.Where(profile => this.drafts.GetValueOrDefault(profile.Id)?.Assigned != true)];
			string[] names = [.. available.Select((profile, index) => $"{index + 1}. {profile.Name}")];
			string? picked = await this.DisplayActionSheetAsync("Add Instrument to Song", "Cancel", null, names).ConfigureAwait(true);
			int index = Array.IndexOf(names, picked);
			if (index >= 0)
			{
				InstrumentProfileInfo profile = available[index];
				if (this.drafts.TryGetValue(profile.Id, out InstrumentDraft? draft))
				{
					this.drafts[profile.Id] = draft with { Assigned = true };
				}
				else
				{
					SongInstrumentSnapshot snapshot = this.session.Instruments.GetSongSettings(this.songId, profile.Id);
					SongInstrumentOptions? reference = this.FindDraftReference(profile.Id);
					SongInstrumentOptions options = reference is null ? snapshot.Options
						: this.session.Instruments.GetNewAssignmentOptions(this.songId, profile.Id, reference);
					this.drafts.Add(profile.Id, new(snapshot, options, Assigned: true));
				}

				this.RefreshAssigned(profile.Id);
			}
		}).ConfigureAwait(true);

	private SongInstrumentOptions? FindDraftReference(Guid excluded)
	{
		Guid? referenceId = this.session.Instruments.ResolveInstrument(this.songId);
		bool CanReference(InstrumentDraft? draft) => draft?.Assigned == true && draft.Original.InstrumentId != excluded
			&& this.profiles.Any(profile => profile.Id == draft.Original.InstrumentId && profile.CanReferenceCapo);
		InstrumentDraft? reference = referenceId is Guid id ? this.drafts.GetValueOrDefault(id) : null;
		if (!CanReference(reference))
		{
			reference = this.drafts.Values.FirstOrDefault(CanReference);
		}

		return reference is not null && (!reference.Original.SettingId.HasValue || reference.Options != reference.Original.Options)
			? reference.Options : null;
	}

	private void RemoveSelected()
	{
		if (this.selected is InstrumentProfileInfo profile && !this.busy)
		{
			try
			{
				this.CaptureSelection();
				this.drafts[profile.Id] = this.drafts[profile.Id] with { Assigned = false };
				this.RefreshAssigned(null);
				this.ShowError(string.Empty);
			}
			catch (Exception exception) when (exception is ArgumentException or FormatException or OverflowException)
			{
				this.ShowError(exception.Message);
			}
		}
	}

	private void ResetSelected()
	{
		if (this.selected is InstrumentProfileInfo profile && !this.busy)
		{
			SongInstrumentOptions options = this.session.Instruments.GetNewAssignmentOptions(this.songId, profile.Id, this.FindDraftReference(profile.Id));
			this.drafts[profile.Id] = this.drafts[profile.Id] with { Options = options };
			this.LoadOptions(options);
			this.ShowError(string.Empty);
		}
	}

	private Guid? GetEntryInstrumentId()
		=> this.entryInstrument.SelectedIndex > 0 ? this.profiles[this.entryInstrument.SelectedIndex - 1].Id : null;

	private async Task SaveAsync()
		=> await this.RunAsync(async () =>
		{
			this.CaptureSelection();
			var updates = this.drafts.Values.Where(draft => draft.HasChanges)
				.Select(draft => (draft.Original, draft.Assigned ? draft.Options : null)).ToArray();
			Guid? entryId = this.GetEntryInstrumentId();
			SetlistEntrySettings? entryUpdate = entryId != this.entry?.InstrumentProfileId || this.clearEntryTranspose ? this.entry : null;
			bool changed = updates.Length > 0 || entryUpdate is not null;
			if (changed)
			{
				bool clearTranspose = this.clearEntryTranspose;
				this.IsEnabled = false;
				try
				{
					await Task.Run(() => this.session.Instruments.SaveSongAndEntrySettingsAsync(
						updates, this.session.DeviceId, entryUpdate, entryId, clearTranspose)).ConfigureAwait(true);
				}
				finally
				{
					this.IsEnabled = true;
				}
			}

			await this.LeaveAsync(changed).ConfigureAwait(true);
		}).ConfigureAwait(true);

	private async Task RunAsync(Func<Task> operation)
	{
		if (!this.busy)
		{
			this.busy = true;
			try
			{
				this.ShowError(string.Empty);
				await operation().ConfigureAwait(true);
			}
			catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or FormatException
				or OverflowException or IOException or UnauthorizedAccessException)
			{
				this.ShowError(exception.Message);
			}
			finally
			{
				this.busy = false;
			}
		}
	}

	private void ShowError(string message)
	{
		this.status.Text = message;
		this.status.IsVisible = message.Length > 0;
	}

	private bool HasChanges()
	{
		bool changed = true;
		try
		{
			this.CaptureSelection();
			changed = this.GetEntryInstrumentId() != this.entry?.InstrumentProfileId || this.clearEntryTranspose
				|| this.drafts.Values.Any(draft => draft.HasChanges);
		}
		catch (Exception exception) when (exception is ArgumentException or FormatException or OverflowException)
		{
			// An invalid edit is still an unsaved change.
		}

		return changed;
	}

	private async Task CloseAsync()
	{
		if (!this.busy && !this.leaving)
		{
			this.leaving = true;
			try
			{
				await ScreenNavigation.LeaveEditorAsync(this, this.HasChanges(), this.SaveAsync, () => this.LeaveAsync(false)).ConfigureAwait(true);
			}
			finally
			{
				this.leaving = false;
			}
		}
	}

	private async Task LeaveAsync(bool changed)
	{
		await this.Navigation.PopAsync().ConfigureAwait(true);
		this.completion.TrySetResult(changed);
	}

	#endregion

	#region Private Types

	private sealed record InstrumentDraft(SongInstrumentSnapshot Original, SongInstrumentOptions Options, bool Assigned)
	{
		public bool HasChanges => this.Assigned != this.Original.SettingId.HasValue || (this.Assigned && this.Options != this.Original.Options);
	}

	#endregion
}
