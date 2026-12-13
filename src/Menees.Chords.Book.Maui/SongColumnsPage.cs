namespace Menees.Chords.Book.Maui;

internal sealed partial class SongColumnsPage : ContentPage
{
	#region Private Data

	private const int RowSpacing = 8;

	private static readonly string[] Choices = ["Always", "If Populated", "Never"];

	private readonly SongColumnSettings original;
	private readonly Grid columnRows = new() { RowSpacing = RowSpacing };
	private readonly List<ColumnRow> rows = [];
	private readonly TaskCompletionSource<SongColumnSettings?> completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
	private bool leaving;

	#endregion

	#region Initialization and Completion

	internal SongColumnsPage(SongColumnSettings settings)
	{
		const int PaddingSize = 16;
		const int MaximumFormWidth = 560;
		this.original = settings;
		VerticalStackLayout list = new()
		{
			Padding = PaddingSize,
			Spacing = RowSpacing,
			MaximumWidthRequest = MaximumFormWidth,
			HorizontalOptions = LayoutOptions.Start,
		};
		list.Children.Add(new Label
		{
			Text = "Use the arrows to reorder columns on this device. Title stays first. "
				+ "If Populated shows a column when any song in the current list has a value.",
		});
		foreach (SongColumn column in settings.Columns)
		{
			this.AddColumnRow(column, settings.GetMode(column.Field));
		}

		this.PlaceRows();
		list.Children.Add(this.columnRows);

		FluentIconButton back = new() { Icon = "ArrowLeft", Description = "Back" };
		back.Clicked += async (_, _) => await this.RequestCloseAsync().ConfigureAwait(true);
		FluentIconButton save = new() { Icon = "Save", Description = "Save" };
		save.Clicked += async (_, _) => await this.CloseAsync(this.GetSettings()).ConfigureAwait(true);
		FluentIconButton reset = new() { Icon = "ArrowReset", Description = "Reset to Default Columns" };
		reset.Clicked += (_, _) => this.ResetColumns();

		this.Content = ScreenLayout.Create("Song Columns", new ScrollView { Content = list }, back, save, reset);
	}

	internal Task<SongColumnSettings?> Completion => this.completion.Task;

	protected override bool OnBackButtonPressed()
	{
		_ = this.RequestCloseAsync();
		return true;
	}

	#endregion

	#region Editing

	private void AddColumnRow(SongColumn column, SongColumnMode mode)
	{
		Picker picker = new() { ItemsSource = Choices, SelectedIndex = (int)mode };
		Grid row = ScreenLayout.LabeledControl(column.Heading, picker);
		row.ColumnDefinitions.Add(new(GridLength.Auto));
		row.ColumnDefinitions.Add(new(GridLength.Auto));
		FluentIconButton up = new() { Icon = "ArrowUp", Description = $"Move {column.Heading} Up" };
		FluentIconButton down = new() { Icon = "ArrowDown", Description = $"Move {column.Heading} Down" };
		row.Add(up, 2);
		const int DownColumn = 3;
		row.Add(down, DownColumn);
		ColumnRow controls = new(column, row, picker, up, down);
		up.Clicked += (_, _) => this.MoveColumn(controls, -1);
		down.Clicked += (_, _) => this.MoveColumn(controls, 1);
		this.columnRows.RowDefinitions.Add(new(GridLength.Auto));
		this.columnRows.Add(row, 0, this.rows.Count);
		this.rows.Add(controls);
	}

	private void MoveColumn(ColumnRow controls, int offset)
	{
		int index = this.rows.IndexOf(controls);
		int destination = index + offset;
		if (destination >= 0 && destination < this.rows.Count)
		{
			(this.rows[index], this.rows[destination]) = (this.rows[destination], this.rows[index]);
			this.PlaceRows();
		}
	}

	private void PlaceRows()
	{
		for (int index = 0; index < this.rows.Count; index++)
		{
			ColumnRow row = this.rows[index];
			Grid.SetRow(row.View, index);
			row.Up.IsEnabled = index > 0;
			row.Down.IsEnabled = index < this.rows.Count - 1;
		}
	}

	private void ResetColumns()
	{
		Dictionary<SongColumn, ColumnRow> byColumn = this.rows.ToDictionary(row => row.Column);
		this.rows.Clear();
		foreach (SongColumn column in SongColumnSettings.Default.Columns)
		{
			ColumnRow row = byColumn[column];
			row.Picker.SelectedIndex = (int)SongColumnSettings.Default.GetMode(column.Field);
			this.rows.Add(row);
		}

		this.PlaceRows();
	}

	private SongColumnSettings GetSettings()
	{
		CatalogColumn always = CatalogColumn.None;
		CatalogColumn ifPopulated = CatalogColumn.None;
		foreach (ColumnRow row in this.rows)
		{
			switch ((SongColumnMode)row.Picker.SelectedIndex)
			{
				case SongColumnMode.Always:
					always |= row.Column.Field;
					break;
				case SongColumnMode.IfPopulated:
					ifPopulated |= row.Column.Field;
					break;
			}
		}

		return new(always, ifPopulated, this.rows.ConvertAll(row => row.Column));
	}

	private async Task RequestCloseAsync()
	{
		if (!this.leaving)
		{
			this.leaving = true;
			try
			{
				SongColumnSettings settings = this.GetSettings();
				await ScreenNavigation.LeaveEditorAsync(
					this, !settings.Matches(this.original), () => this.PopAsync(settings), () => this.PopAsync(null)).ConfigureAwait(true);
			}
			finally
			{
				this.leaving = false;
			}
		}
	}

	private async Task CloseAsync(SongColumnSettings settings)
	{
		if (!this.leaving)
		{
			this.leaving = true;
			try
			{
				await this.PopAsync(settings).ConfigureAwait(true);
			}
			finally
			{
				this.leaving = false;
			}
		}
	}

	private async Task PopAsync(SongColumnSettings? settings)
	{
		await this.Navigation.PopAsync().ConfigureAwait(true);
		this.completion.TrySetResult(settings);
	}

	#endregion

	#region Private Types

	private sealed record ColumnRow(SongColumn Column, Grid View, Picker Picker, FluentIconButton Up, FluentIconButton Down);

	#endregion
}
