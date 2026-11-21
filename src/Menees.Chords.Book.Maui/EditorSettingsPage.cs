#region Using Directives

using Menees.Chords.Book.Application;
using Menees.Chords.Db;

#endregion

namespace Menees.Chords.Book.Maui;

public sealed partial class EditorSettingsPage : ContentPage
{
	#region Private Data

	private const int PagePadding = 16;
	private const int ControlSpacing = 8;
	private readonly BookSession session;
	private readonly PortableBookSettings original;
	private readonly Guid bookId;
	private readonly long revision;
	private readonly CheckBox longNames = new();
	private readonly Label status = new() { TextColor = Colors.DarkRed };
	private readonly TaskCompletionSource<bool> completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
	private bool busy;
	private bool leaving;

	#endregion

	#region Constructors

	public EditorSettingsPage(BookSession session)
	{
		this.session = session;
		this.original = SettingsTransferService.Read(session.SettingsTransfer.Export());
		this.bookId = session.Database!.Id;
		this.revision = session.Database.BookSettings.Revision.Revision;
		this.longNames.IsChecked = this.original.UseLongChordProDirectiveNames;
		SemanticProperties.SetDescription(this.longNames, "Use Long ChordPro Directive Names");
		FluentIconButton save = new() { Icon = "Save", Description = "Save" };
		save.Clicked += async (_, _) => await this.SaveAsync().ConfigureAwait(true);
		FluentIconButton back = new() { Icon = "ArrowLeft", Description = "Back" };
		back.Clicked += async (_, _) => await this.CloseAsync().ConfigureAwait(true);
		this.Title = "Editor Defaults";
		VerticalStackLayout body = new()
		{
			Padding = PagePadding,
			Spacing = ControlSpacing,
			Children =
			{
				new HorizontalStackLayout
				{
					Children =
					{
						this.longNames,
						new Label { Text = "Use Long ChordPro Directive Names", VerticalOptions = LayoutOptions.Center },
					},
				},
				new Label
				{
					Text = "Convert To ChordPro uses long names such as {title:} and {start_of_chorus:}. "
						+ "Turn this off to use short names such as {t:} and {soc:}. Applies to all songs in this book and syncs with the book.",
				},
				this.status,
			},
		};
		this.Content = ScreenLayout.Create(this.Title, body, back, save);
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

	private async Task SaveAsync()
	{
		if (!this.busy)
		{
			this.busy = true;
			this.IsEnabled = false;
			try
			{
				PortableBookSettings settings = SettingsTransferService.Read(this.session.SettingsTransfer.Export());
				settings.UseLongChordProDirectiveNames = this.longNames.IsChecked;
				await Task.Run(() => this.session.SettingsTransfer.ApplyAsync(settings, this.bookId, this.revision, this.session.DeviceId))
					.ConfigureAwait(true);
				await this.Navigation.PopAsync().ConfigureAwait(true);
				this.completion.TrySetResult(true);
			}
			catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or IOException or UnauthorizedAccessException)
			{
				this.status.Text = exception.Message;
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
			try
			{
				await ScreenNavigation.LeaveEditorAsync(
					this,
					this.longNames.IsChecked != this.original.UseLongChordProDirectiveNames,
					this.SaveAsync,
					async () =>
					{
						await this.Navigation.PopAsync().ConfigureAwait(true);
						this.completion.TrySetResult(false);
					}).ConfigureAwait(true);
			}
			finally
			{
				this.leaving = false;
			}
		}
	}

	#endregion
}
