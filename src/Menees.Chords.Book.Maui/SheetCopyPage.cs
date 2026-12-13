#region Using Directives

using System.Globalization;
using Menees.Chords.Db;

#endregion

namespace Menees.Chords.Book.Maui;

/// <summary>Chooses a destination song without changing the book during selection.</summary>
internal sealed partial class SheetCopyPage : ContentPage
{
	#region Private Data

	private const int Spacing = 8;
	private const int DetailFontSize = 12;
	private readonly TaskCompletionSource<Destination?> completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
	private readonly CollectionView songs = new() { SelectionMode = SelectionMode.Single, AutomationId = "SheetCopyDestinations" };
	private readonly Destination[] destinations;
	private bool leaving;

	#endregion

	#region Constructors

	private SheetCopyPage(string sheetName, Destination[] destinations)
	{
		this.destinations = destinations;
		this.Title = "Copy Sheet to Another Song";
		FluentIconButton back = new() { Icon = "ArrowLeft", Description = "Back" };
		back.Clicked += async (_, _) => await this.CloseAsync(null).ConfigureAwait(true);
		FluentIconButton copy = new() { Icon = "Copy", Description = "Copy Sheet", IsEnabled = false };
		copy.Clicked += async (_, _) =>
		{
			if (this.songs.SelectedItem is Destination destination)
			{
				await this.CloseAsync(destination).ConfigureAwait(true);
			}
		};

		SearchBar search = new() { Placeholder = "Search title, artist, or sheet", AutomationId = "SheetCopySearch" };
		SemanticProperties.SetDescription(search, search.Placeholder);
		search.TextChanged += (_, args) => this.Filter(args.NewTextValue);
		this.songs.ItemsSource = destinations;
		this.songs.EmptyView = new Label { Text = "No matching songs." };
		this.songs.ItemTemplate = new DataTemplate(() =>
		{
			Label title = new() { FontAttributes = FontAttributes.Bold, LineBreakMode = LineBreakMode.WordWrap };
			title.SetBinding(Label.TextProperty, static (Destination item) => item.Title);
			Label details = new() { FontSize = DetailFontSize, LineBreakMode = LineBreakMode.WordWrap };
			details.SetDynamicResource(Label.TextColorProperty, "AppMuted");
			details.SetBinding(Label.TextProperty, static (Destination item) => item.Details);
			return new VerticalStackLayout { Padding = Spacing, Spacing = 2, Children = { title, details } };
		});
		this.songs.SelectionChanged += (_, _) => copy.IsEnabled = this.songs.SelectedItem is Destination;

		Grid body = new()
		{
			Padding = Spacing,
			RowSpacing = Spacing,
			RowDefinitions = [new(GridLength.Auto), new(GridLength.Auto), new(GridLength.Star)],
		};
		body.Add(new Label { Text = $"Choose a song for the copy of {sheetName}." });
		body.Add(search, 0, 1);
		body.Add(this.songs, 0, 2);
		this.Content = ScreenLayout.Create(this.Title, body, back, copy);
	}

	#endregion

	#region Internal Methods

	internal static async Task<Destination?> ChooseAsync(
		Page owner, BookSession session, Guid sourceId, string sheetName, CancellationToken cancellationToken = default)
	{
		Destination[] destinations = await Task.Run(() => GetDestinations(session, sourceId), cancellationToken).ConfigureAwait(true);
		SheetCopyPage page = new(sheetName, destinations);
		await ScreenNavigation.PushAsync(owner, page, cancellationToken).ConfigureAwait(true);
		return await page.completion.Task.ConfigureAwait(true);
	}

	#endregion

	#region Protected Methods

	protected override bool OnBackButtonPressed()
	{
		_ = this.CloseAsync(null);
		return true;
	}

	#endregion

	#region Private Methods

	private static Destination[] GetDestinations(BookSession session, Guid sourceId)
	{
		ChordDatabase database = session.Database ?? throw new InvalidOperationException("No book is open.");
		Dictionary<Guid, string> defaultSheets = database.SongFiles.Where(file => !file.IsArchived && file.RecoveryVersion is null)
			.GroupBy(file => file.SongId)
			.ToDictionary(group => group.Key, group =>
			{
				SongFile sheet = group.MinBy(file => (-(long)file.DisplayPriority, file.MediaKind, file.Id))!;
				return PortableManagedFileName.GetDisplayName(sheet.RelativePath, sheet.Id);
			});
		return
		[
			.. session.SearchSongs(null, includeArchived: false).Where(song => song.Id != sourceId)
				.Select(song => new Destination(song.Id, song.Title, string.Join(" · ", new[]
				{
					song.Artist,
					string.IsNullOrWhiteSpace(song.Key) ? string.Empty : $"Key {song.Key}",
					defaultSheets.GetValueOrDefault(song.Id) ?? "No active sheets",
				}.Where(value => value.Length != 0)))),
		];
	}

	private void Filter(string? text)
	{
		this.songs.SelectedItem = null;
		if (string.IsNullOrWhiteSpace(text))
		{
			this.songs.ItemsSource = this.destinations;
		}
		else
		{
			string[] terms = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
			CompareInfo comparison = CultureInfo.CurrentCulture.CompareInfo;
			const CompareOptions Options = CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace;
			this.songs.ItemsSource = Array.FindAll(this.destinations, song => terms.All(term =>
				comparison.IndexOf(song.Title, term, Options) >= 0 || comparison.IndexOf(song.Details, term, Options) >= 0));
		}
	}

	private async Task CloseAsync(Destination? destination)
	{
		if (!this.leaving)
		{
			this.leaving = true;
			await this.Navigation.PopAsync().ConfigureAwait(true);
			this.completion.TrySetResult(destination);
		}
	}

	#endregion

	#region Internal Types

	internal sealed record Destination(Guid Id, string Title, string Details);

	#endregion
}
