#region Using Directives

using Menees.Chords.Book.Application;
using Menees.Chords.Db;

#endregion

namespace Menees.Chords.Book.Maui;

public sealed partial class InstrumentSettingsPage : ContentPage
{
	#region Private Data

	private const int PagePadding = 16;
	private const int ControlSpacing = 8;
	private readonly BookSession session;
	private readonly Guid bookId;
	private readonly long settingsRevision;
	private readonly Guid? initialInstrument;
	private readonly Dictionary<Guid, InstrumentCapoMode> pendingCapoModes = [];
	private readonly Picker profiles = new() { Title = "Instrument to configure" };
	private readonly Picker bookDefault = new() { Title = "Book default instrument" };
	private readonly Picker defaultCapo = new()
	{
		Title = "Default capo for new song assignments",
		ItemsSource = (string[])[
			"Use song capo, keep written chords",
			"Use song capo, lower chords",
			"Use song capo, raise chords",
			"Capo-free, match sounding pitch",
		],
	};

	private readonly Label profileHeading = new() { FontAttributes = FontAttributes.Bold };
	private readonly Label capoHelp = new();
	private readonly VerticalStackLayout profileDefaults;
	private readonly Label status = new();
	private readonly TaskCompletionSource<bool> completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
	private InstrumentProfileInfo[] instruments = [];
	private Guid? configurationId;
	private bool loadingProfiles;
	private bool busy;
	private bool changed;
	private bool leaving;

	#endregion

	#region Constructors

	public InstrumentSettingsPage(BookSession session)
	{
		this.session = session;
		this.bookId = session.Database!.Id;
		this.settingsRevision = session.Database.BookSettings.Revision.Revision;
		this.initialInstrument = session.Database.BookSettings.DefaultInstrumentId;
		this.Title = "Book Instruments";
		this.profiles.SelectedIndexChanged += (_, _) =>
		{
			if (!this.loadingProfiles)
			{
				this.CaptureCapoMode();
				this.LoadCapoMode();
			}
		};
		this.defaultCapo.SelectedIndexChanged += (_, _) => this.UpdateCapoHelp();

		FluentIconButton create = new() { Icon = "Add", Description = "New Book Instrument…" };
		create.Clicked += async (_, _) => await this.EditProfileAsync(true).ConfigureAwait(true);
		FluentIconButton rename = new() { Icon = "Rename", Description = "Rename Book Instrument…" };
		rename.Clicked += async (_, _) => await this.EditProfileAsync(false).ConfigureAwait(true);
		FluentIconButton delete = new() { Icon = "Delete", Description = "Delete Book Instrument…" };
		delete.Clicked += async (_, _) => await this.DeleteProfileAsync().ConfigureAwait(true);
		FluentIconButton save = new() { Icon = "Save", Description = "Save" };
		save.Clicked += async (_, _) => await this.SaveAsync().ConfigureAwait(true);
		FluentIconButton back = new() { Icon = "ArrowLeft", Description = "Back" };
		back.Clicked += async (_, _) => await this.CloseAsync().ConfigureAwait(true);
		SemanticProperties.SetHeadingLevel(this.profileHeading, SemanticHeadingLevel.Level3);
		this.profileDefaults = new()
		{
			Margin = new Thickness(PagePadding, ControlSpacing, 0, 0),
			Spacing = ControlSpacing,
			Children = { this.profileHeading, this.defaultCapo, this.capoHelp },
		};
		Label instrumentHeading = new()
		{
			Text = "Instrument defaults",
			FontAttributes = FontAttributes.Bold,
			Margin = new Thickness(0, PagePadding, 0, 0),
		};
		SemanticProperties.SetHeadingLevel(instrumentHeading, SemanticHeadingLevel.Level2);
		ScrollView body = new()
		{
			Content = new VerticalStackLayout
			{
				Padding = PagePadding,
				Spacing = ControlSpacing,
				Children =
				{
					this.bookDefault, instrumentHeading, this.profiles, this.profileDefaults,
					new Label { Text = "Creating, renaming, or deleting a book instrument takes effect immediately." },
					this.status,
				},
			},
		};
		this.Content = ScreenLayout.Create(this.Title, body, back, save, create, rename, delete);
		this.RefreshProfiles(this.initialInstrument);
	}

	#endregion

	#region Public Properties

	public Task<bool> Completion => this.completion.Task;

	internal bool RenamedInstrument { get; private set; }

	#endregion

	#region Protected Methods

	protected override bool OnBackButtonPressed()
	{
		_ = this.CloseAsync();
		return true;
	}

	#endregion

	#region Private Methods

	private InstrumentProfileInfo? GetProfile(int index)
		=> index >= 0 && index < this.instruments.Length ? this.instruments[index] : null;

	private void RefreshProfiles(Guid? selected)
	{
		this.loadingProfiles = true;
		Guid? selectedDefault = this.GetProfile(this.bookDefault.SelectedIndex)?.Id ?? this.initialInstrument;
		this.instruments = [.. this.session.Instruments.GetProfiles()];
		foreach (Guid deleted in this.pendingCapoModes.Keys.Except(this.instruments.Select(item => item.Id)).ToArray())
		{
			this.pendingCapoModes.Remove(deleted);
		}

		string[] names = [.. this.instruments.Select(item => item.Name)];
		this.profiles.ItemsSource = names;
		this.bookDefault.ItemsSource = names;
		this.bookDefault.SelectedIndex = Array.FindIndex(this.instruments, item => item.Id == selectedDefault);
		int selectedIndex = Array.FindIndex(this.instruments, item => item.Id == selected);
		this.profiles.SelectedIndex = names.Length > 0 ? Math.Max(0, selectedIndex) : -1;
		this.loadingProfiles = false;
		this.LoadCapoMode();
	}

	private void LoadCapoMode()
	{
		InstrumentProfileInfo? profile = this.GetProfile(this.profiles.SelectedIndex);
		this.configurationId = profile?.Id;
		this.profileDefaults.IsVisible = profile is not null;
		this.profileHeading.Text = profile is null ? string.Empty : $"New song assignments for {profile.Name}";
		this.defaultCapo.IsEnabled = profile is not null;
		this.defaultCapo.SelectedIndex = profile is null ? -1 : (int)this.pendingCapoModes.GetValueOrDefault(profile.Id, profile.CapoMode);
		this.UpdateCapoHelp();
	}

	private void UpdateCapoHelp()
		=> this.capoHelp.Text = (InstrumentCapoMode)this.defaultCapo.SelectedIndex switch
		{
			InstrumentCapoMode.None => "Leaves Capo fret blank to follow the song. Keeps the written chords.",
			InstrumentCapoMode.Down => "Leaves Capo fret blank to follow the song. A capo of 5 lowers the written chords by five semitones.",
			InstrumentCapoMode.Up => "Leaves Capo fret blank to follow the song. A capo of 5 raises the written chords by five semitones.",
			InstrumentCapoMode.ConcertPitch => "Useful when the reference instrument has its own transpose or capo override. "
				+ "Sets Capo fret to 0 and saves a fixed transpose when you add or reset the assignment.",
			_ => string.Empty,
		};

	private void CaptureCapoMode()
	{
		if (this.configurationId is Guid id && this.defaultCapo.SelectedIndex >= 0)
		{
			this.pendingCapoModes[id] = (InstrumentCapoMode)this.defaultCapo.SelectedIndex;
		}
	}

	private async Task EditProfileAsync(bool create)
		=> await this.RunAsync(async () =>
		{
			this.CaptureCapoMode();
			InstrumentProfileInfo? profile = create ? null : this.GetProfile(this.profiles.SelectedIndex);
			if (create || profile is not null)
			{
				string? name = await this.DisplayPromptAsync(
					"Book instrument name",
					"Enter a name for this instrument.",
					initialValue: profile?.Name ?? string.Empty).ConfigureAwait(true);
				if (name is not null)
				{
					Guid id = await Task.Run(() => this.session.Instruments.SaveProfileAsync(profile, name, this.session.DeviceId)).ConfigureAwait(true);
					this.changed = true;
					this.RenamedInstrument |= profile is not null && !string.Equals(profile.Name, name.Trim(), StringComparison.Ordinal);
					this.RefreshProfiles(id);
				}
			}
		}).ConfigureAwait(true);

	private async Task DeleteProfileAsync()
		=> await this.RunAsync(async () =>
		{
			this.CaptureCapoMode();
			InstrumentProfileInfo? profile = this.GetProfile(this.profiles.SelectedIndex);
			if (profile is not null && await this.DisplayAlertAsync("Delete this book instrument?", profile.Name, "Delete", "Cancel").ConfigureAwait(true))
			{
				await Task.Run(() => this.session.Instruments.DeleteProfileAsync(profile, this.session.DeviceId)).ConfigureAwait(true);
				this.changed = true;
				this.RefreshProfiles(null);
			}
		}).ConfigureAwait(true);

	private async Task SaveAsync()
		=> await this.RunAsync(async () =>
		{
			this.CaptureCapoMode();
			Guid? selectedDefault = this.GetProfile(this.bookDefault.SelectedIndex)?.Id;
			Guid? newDefault = selectedDefault == this.initialInstrument ? null : selectedDefault;
			var modes = this.instruments.Where(item => this.pendingCapoModes.GetValueOrDefault(item.Id, item.CapoMode) != item.CapoMode)
				.Select(item => (item, this.pendingCapoModes[item.Id])).ToArray();
			if (newDefault.HasValue || modes.Length > 0)
			{
				await Task.Run(() => this.session.Instruments.SaveDefaultsAsync(
					this.bookId, this.settingsRevision, newDefault, modes, this.session.DeviceId)).ConfigureAwait(true);
				if (newDefault.HasValue)
				{
					this.session.ActiveInstrumentId = null;
				}

				this.changed = true;
			}

			await this.LeaveAsync().ConfigureAwait(true);
		}).ConfigureAwait(true);

	private async Task RunAsync(Func<Task> operation)
	{
		if (!this.busy)
		{
			this.busy = true;
			try
			{
				this.status.Text = string.Empty;
				await operation().ConfigureAwait(true);
			}
			catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or IOException or UnauthorizedAccessException)
			{
				this.status.Text = exception.Message;
			}
			finally
			{
				this.busy = false;
			}
		}
	}

	private async Task CloseAsync()
	{
		if (!this.busy && !this.leaving)
		{
			this.leaving = true;
			try
			{
				this.CaptureCapoMode();
				bool pending = this.GetProfile(this.bookDefault.SelectedIndex)?.Id != this.initialInstrument
					|| this.instruments.Any(item => this.pendingCapoModes.GetValueOrDefault(item.Id, item.CapoMode) != item.CapoMode);
				await ScreenNavigation.LeaveEditorAsync(this, pending, this.SaveAsync, this.LeaveAsync).ConfigureAwait(true);
			}
			finally
			{
				this.leaving = false;
			}
		}
	}

	private async Task LeaveAsync()
	{
		await this.Navigation.PopAsync().ConfigureAwait(true);
		this.completion.TrySetResult(this.changed);
	}

	#endregion
}
