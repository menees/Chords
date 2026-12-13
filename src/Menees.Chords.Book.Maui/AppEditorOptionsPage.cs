namespace Menees.Chords.Book.Maui;

internal sealed partial class AppEditorOptionsPage : OptionsGroupPage
{
	#region Private Data

	private static readonly (AppTheme Theme, string Name)[] Themes =
	[
		(AppTheme.Unspecified, "System"),
		(AppTheme.Light, "Light"),
		(AppTheme.Dark, "Dark"),
	];

	private readonly BookSession session;
	private readonly Guid bookId;
	private readonly Picker theme = new();
	private readonly CheckBox longNames = new();
	private AppTheme savedTheme;
	private bool savedLongNames;

	#endregion

	#region Constructors

	internal AppEditorOptionsPage(BookSession session)
		: this(session, new() { Icon = "Save", Description = "Save" })
	{
	}

	private AppEditorOptionsPage(BookSession session, FluentIconButton save)
		: base("App and Editor", save)
	{
		this.session = session;
		this.bookId = session.Database!.Id;
		this.savedLongNames = session.Database.BookSettings.UseLongChordProDirectiveNames;
		this.savedTheme = global::Microsoft.Maui.Controls.Application.Current?.UserAppTheme ?? AppTheme.Unspecified;
		this.theme.ItemsSource = Array.ConvertAll(Themes, choice => choice.Name);
		this.theme.SelectedIndex = Array.FindIndex(Themes, choice => choice.Theme == this.savedTheme);
		this.longNames.IsChecked = this.savedLongNames;
		save.Clicked += async (_, _) => await this.RunActionAsync(() => this.SaveAsync(CancellationToken.None)).ConfigureAwait(true);

		this.AddSection("App Appearance on This Device");
		this.AddContent(ScreenLayout.LabeledControl("Theme", this.theme));

		this.AddSection("Editor Defaults for This Book");
		const string DirectiveLabel = "Use Long ChordPro Directive Names";
		SemanticProperties.SetDescription(this.longNames, DirectiveLabel);
		Grid editor = new()
		{
			ColumnDefinitions = [new(GridLength.Auto), new(GridLength.Star)],
		};
		editor.Add(this.longNames);
		editor.Add(new Label { Text = DirectiveLabel, VerticalOptions = LayoutOptions.Center }, 1);
		this.AddContent(editor);
		this.AddContent(new Label
		{
			Text = "Convert To ChordPro uses long names such as {title:} and {start_of_chorus:}. "
				+ "Turn this off to use short names such as {t:} and {soc:}. Applies to all songs in this book and syncs with the book.",
		});
	}

	#endregion

	#region Navigation

	private AppTheme SelectedTheme => Themes[Math.Max(0, this.theme.SelectedIndex)].Theme;

	protected override Task LeaveAsync(CancellationToken cancellationToken)
		=> ScreenNavigation.LeaveEditorAsync(
			this,
			this.longNames.IsChecked != this.savedLongNames || this.SelectedTheme != this.savedTheme,
			() => this.SaveAsync(cancellationToken),
			() => this.PopAsync(cancellationToken),
			cancellationToken);

	private async Task SaveAsync(CancellationToken cancellationToken)
	{
		bool useLongNames = this.longNames.IsChecked;
		if (useLongNames != this.savedLongNames)
		{
			await this.session.SaveEditorDirectiveNamesAsync(this.bookId, this.savedLongNames, useLongNames, cancellationToken).ConfigureAwait(true);
			this.savedLongNames = useLongNames;
		}

		AppTheme selected = this.SelectedTheme;
		if (selected != this.savedTheme && global::Microsoft.Maui.Controls.Application.Current is App app)
		{
			app.SetTheme(selected);
			this.savedTheme = selected;
		}

		await this.PopAsync(cancellationToken).ConfigureAwait(true);
	}

	#endregion
}
