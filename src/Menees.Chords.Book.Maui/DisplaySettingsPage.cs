#region Using Directives

using Menees.Chords.Book.Application;
using Menees.Chords.Db;

#endregion

namespace Menees.Chords.Book.Maui;

public sealed partial class DisplaySettingsPage : ContentPage
{
	#region Private Data

	private const int PagePadding = 16;
	private const int PreviewHeight = 320;
	private const int ControlSpacing = 10;

	private readonly BookSession session;
	private readonly Guid? songId;
	private readonly DisplayProfile bookDefaults;
	private readonly DisplayOverride? deviceDefaults;
	private readonly DisplaySettingsForm portable;
	private readonly DisplaySettingsForm local;
	private readonly TaskCompletionSource<bool> completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
	private readonly RadioButton bookScope = new() { IsChecked = true };
	private readonly RadioButton deviceScope = new();
	private readonly Label scopeDescription = new();
	private readonly Label status = new() { IsVisible = false };
	private readonly WebView preview = new() { HeightRequest = PreviewHeight };
	private readonly FluentIconButton reset = new() { Icon = "ArrowReset", Description = "Clear Overrides in This Scope" };
	private readonly IDispatcherTimer previewTimer;
	private bool busy;
	private bool leaving;
	private bool localSaved;

	#endregion

	#region Public API

	public DisplaySettingsPage(BookSession session, Guid? songId)
	{
		this.session = session;
		this.songId = songId;
		ChordDatabase database = session.Database ?? throw new InvalidOperationException("No book is open.");
		this.bookDefaults = database.BookSettings.DefaultDisplayProfile;
		DisplayOverride? localPatch = session.GetDeviceDisplayOverride(songId);
		this.deviceDefaults = songId.HasValue ? session.GetDeviceDisplayOverride(null) : null;
		DisplayOverride? portablePatch = songId is Guid id
			? database.Songs.Single(song => song.Id == id).DisplayOverride
			: FromProfile(this.bookDefaults);
		DisplayProfile inheritance = DisplaySettingsResolver.Resolve(this.bookDefaults, this.deviceDefaults);
		string[] available = session.GetAvailableNotations();
		this.portable = new(portablePatch, inheritance, sparse: songId.HasValue, available);
		this.local = new(localPatch, DisplaySettingsResolver.Resolve(inheritance, songId.HasValue ? portablePatch : null), sparse: true, available);
		this.bookScope.Content = songId.HasValue ? "Song in This Book" : "Book Defaults";
		this.bookScope.Margin = new Thickness(0, 0, ControlSpacing, 0);
		this.deviceScope.Content = songId.HasValue ? "Song on This Device" : "This Device";
		FlexLayout scopes = new()
		{
			Margin = new Thickness(PagePadding, 0),
			Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap,
			Children = { this.bookScope, this.deviceScope },
		};
		RadioButtonGroup.SetGroupName(scopes, "DisplaySettingsScope");
		this.UpdateScope();

		FluentIconButton save = new() { Icon = "Save", Description = "Save" };
		save.Clicked += async (_, _) => await this.SaveAsync().ConfigureAwait(true);
		this.reset.Clicked += (_, _) => this.CurrentForm.ClearOverrides();
		FluentIconButton back = new() { Icon = "ArrowLeft", Description = "Back" };
		back.Clicked += async (_, _) => await this.CloseAsync().ConfigureAwait(true);
		VerticalStackLayout form = new()
		{
			Padding = PagePadding,
			Spacing = ControlSpacing,
			Children =
			{
				this.scopeDescription, this.portable, this.local, this.status,
				new Label { Text = "Preview on This Device" }, this.preview,
			},
		};
		string title = songId.HasValue ? "Song Display Settings" : "Display Settings";
		Grid body = new() { RowDefinitions = [new(GridLength.Auto), new(GridLength.Star)] };
		body.Add(scopes);
		body.Add(new ScrollView { Content = form }, 0, 1);
		this.Content = ScreenLayout.Create(title, body, back, save, this.reset);

		this.previewTimer = this.Dispatcher.CreateTimer();
		this.previewTimer.Interval = TimeSpan.FromMilliseconds(200);
		this.previewTimer.IsRepeating = false;
		this.previewTimer.Tick += (_, _) => this.RefreshPreview();
		this.deviceScope.CheckedChanged += (_, _) => this.UpdateScope();
		this.portable.Changed += this.HandlePreviewChanged;
		this.local.Changed += this.HandlePreviewChanged;
		this.Loaded += (_, _) => this.RefreshPreview();
		this.Unloaded += (_, _) => this.previewTimer.Stop();
	}

	public Task<bool> Completion => this.completion.Task;

	#endregion

	#region Internal API

	internal bool PortableSaved { get; private set; }

	#endregion

	#region Private Properties

	private DisplaySettingsForm CurrentForm => this.deviceScope.IsChecked ? this.local : this.portable;

	private bool HasChanges => this.portable.HasChanges || this.local.HasChanges;

	private bool HasSaved => this.PortableSaved || this.localSaved;

	#endregion

	#region Protected Methods

	protected override bool OnBackButtonPressed()
	{
		_ = this.CloseAsync();
		return true;
	}

	#endregion

	#region Private Methods

	private static DisplayOverride FromProfile(DisplayProfile profile) => new()
	{
		Theme = profile.Theme,
		FontFamily = profile.FontFamily,
		FontSize = profile.FontSize,
		LineSpacing = profile.LineSpacing,
		Columns = profile.Columns,
		AutoColumns = profile.AutoColumns,
		ShowChords = profile.ShowChords,
		NotationSystem = profile.NotationSystem,
	};

	private void UpdateScope()
	{
		bool localScope = this.deviceScope.IsChecked;
		this.portable.IsVisible = !localScope;
		this.local.IsVisible = localScope;
		this.reset.IsVisible = localScope || this.songId.HasValue;
		this.scopeDescription.Text = (this.songId.HasValue, localScope) switch
		{
			(true, true) => "Overrides for this song on this device.",
			(true, false) => "Overrides for this song that sync with the book.",
			(false, true) => "Overrides for the books you open on this device.",
			_ => "Defaults for text sheets that sync with this book.",
		};
	}

	private void HandlePreviewChanged(object? sender, EventArgs e)
	{
		this.previewTimer.Stop();
		this.previewTimer.Start();
	}

	private DisplayProfile ReadBookDefaults(DisplayOverride patch)
	{
		DisplayProfile profile = DisplaySettingsResolver.Resolve(this.bookDefaults, patch);
		SongDisplaySettings.Validate(profile);
		return profile;
	}

	private void RefreshPreview()
	{
		try
		{
			DisplayOverride portablePatch = this.portable.ReadPatch();
			DisplayOverride localPatch = this.local.ReadPatch();
			DisplayProfile defaults = this.songId.HasValue ? this.bookDefaults : this.ReadBookDefaults(portablePatch);
			DisplayProfile profile = this.songId.HasValue
				? DisplaySettingsResolver.Resolve(defaults, this.deviceDefaults, portablePatch, localPatch)
				: DisplaySettingsResolver.Resolve(defaults, localPatch);
			profile.NotationSystem = ChordNotationSettings.Resolve(profile.NotationSystem, defaults.NotationSystem, this.session.EnabledNotations);
			if (profile.Theme == "Default")
			{
				var app = global::Microsoft.Maui.Controls.Application.Current!;
				AppTheme theme = app.UserAppTheme == AppTheme.Unspecified ? app.RequestedTheme : app.UserAppTheme;
				profile.Theme = theme == AppTheme.Dark ? "Dark" : "Light";
			}

			this.preview.Source = new HtmlWebViewSource { Html = SongDisplaySettings.RenderPreview(profile) };
			this.status.IsVisible = false;
		}
		catch (Exception exception) when (exception is ArgumentException or FormatException or OverflowException)
		{
			this.ShowError(exception.Message);
		}
	}

	private void ShowError(string message)
	{
		this.status.Text = message;
		this.status.IsVisible = true;
	}

	private async Task SaveAsync()
	{
		if (!this.busy)
		{
			this.busy = true;
			this.IsEnabled = false;
			this.previewTimer.Stop();
			try
			{
				DisplayOverride portablePatch = this.portable.ReadPatch();
				DisplayOverride localPatch = this.local.ReadPatch();
				SongDisplaySettings.ValidateOverride(localPatch);

				if (this.portable.HasChanges)
				{
					if (this.songId is Guid song)
					{
						await this.session.SaveSongDisplayOverrideAsync(song, portablePatch).ConfigureAwait(true);
					}
					else
					{
						await this.session.SaveBookDisplayDefaultsAsync(this.ReadBookDefaults(portablePatch)).ConfigureAwait(true);
					}

					this.PortableSaved = true;
					this.portable.AcceptChanges(portablePatch);
				}

				if (this.local.HasChanges)
				{
					this.session.SaveDeviceDisplayOverride(this.songId, localPatch);
					this.localSaved = true;
					this.local.AcceptChanges(localPatch);
				}

				await this.LeaveAsync().ConfigureAwait(true);
			}
			catch (Exception exception) when (exception is ArgumentException or FormatException or OverflowException
				or IOException or UnauthorizedAccessException)
			{
				this.ShowError(this.PortableSaved ? "Book settings saved. " + exception.Message : exception.Message);
			}
			finally
			{
				this.IsEnabled = true;
				this.busy = false;
			}
		}
	}

	private async Task CloseAsync()
	{
		if (!this.busy && !this.leaving)
		{
			this.leaving = true;
			this.IsEnabled = false;
			try
			{
				await ScreenNavigation.LeaveEditorAsync(this, this.HasChanges, this.SaveAsync, this.LeaveAsync).ConfigureAwait(true);
			}
			finally
			{
				this.IsEnabled = true;
				this.leaving = false;
			}
		}
	}

	private async Task LeaveAsync()
	{
		await this.Navigation.PopAsync().ConfigureAwait(true);
		this.completion.TrySetResult(this.HasSaved);
	}

	#endregion
}
