#region Using Directives

using System.Globalization;
using Menees.Chords.Db;

#endregion

namespace Menees.Chords.Book.Maui;

internal sealed partial class DisplaySettingsForm : VerticalStackLayout
{
	#region Private Data

	private const string Inherit = "Inherit";
	private const int ControlSpacing = 10;
	private readonly bool sparse;
	private readonly DisplayProfile fallback;
	private readonly string? unavailableNotation;
	private readonly string? unavailableNotationLabel;
	private readonly Picker theme = new();
	private readonly Picker font = new();
	private readonly Microsoft.Maui.Controls.Entry size = new() { Keyboard = Keyboard.Numeric };
	private readonly Microsoft.Maui.Controls.Entry spacing = new() { Keyboard = Keyboard.Numeric };
	private readonly Picker columns = new();
	private readonly Picker diagrams = new();
	private readonly Picker notation = new();
	private DisplayOverride? originalPatch;
	private Values original;

	#endregion

	#region Internal API

	internal DisplaySettingsForm(DisplayOverride? patch, DisplayProfile fallback, bool sparse, string[] availableNotations)
	{
		this.sparse = sparse;
		this.fallback = fallback;
		this.Spacing = ControlSpacing;
		this.SetChoices(this.theme, "Default", "Light", "Dark");
		this.SetChoices(this.font, Enum.GetNames<DisplayFontFamily>());
		this.SetChoices(this.columns, "Automatic (fill width)", "1", "2", "3", "4");
		this.SetChoices(this.diagrams, "Show", "Hide");
		if (sparse && patch?.NotationSystem is string saved && !availableNotations.Contains(saved, StringComparer.Ordinal))
		{
			this.unavailableNotation = saved;
			this.unavailableNotationLabel = $"{saved} (unavailable)";
			availableNotations = [.. availableNotations, this.unavailableNotationLabel];
		}

		this.SetChoices(this.notation, availableNotations);
		this.size.Placeholder = sparse ? Inherit : string.Empty;
		this.spacing.Placeholder = sparse ? Inherit : string.Empty;
		this.LoadValues(patch);
		this.AcceptChanges(patch);

		this.Children.Add(ScreenLayout.LabeledControl("Chart theme", this.theme));
		this.Children.Add(ScreenLayout.LabeledControl("Font", this.font));
		this.Children.Add(ScreenLayout.LabeledControl("Text size (8–72 px)", this.size));
		this.Children.Add(ScreenLayout.LabeledControl("Line spacing (0.5–3)", this.spacing));
		this.Children.Add(ScreenLayout.LabeledControl("Columns", this.columns));
		this.Children.Add(ScreenLayout.LabeledControl("Chord diagrams", this.diagrams));
		this.Children.Add(ScreenLayout.LabeledControl("Chord notation", this.notation));

		this.theme.SelectedIndexChanged += this.HandleChanged;
		this.font.SelectedIndexChanged += this.HandleChanged;
		this.size.TextChanged += this.HandleChanged;
		this.spacing.TextChanged += this.HandleChanged;
		this.columns.SelectedIndexChanged += this.HandleChanged;
		this.diagrams.SelectedIndexChanged += this.HandleChanged;
		this.notation.SelectedIndexChanged += this.HandleChanged;
	}

	internal event EventHandler? Changed;

	internal bool HasChanges => this.ReadValues() != this.original;

	internal DisplayOverride ReadPatch()
	{
		int automatic = this.sparse ? 1 : 0;
		int selected = this.columns.SelectedIndex;
		bool preserveColumns = selected == this.original.Columns;
		string? notationChoice = ReadChoice(this.notation);
		return new()
		{
			Theme = ReadChoice(this.theme),
			FontFamily = Enum.TryParse(ReadChoice(this.font), out DisplayFontFamily fontFamily) ? fontFamily : null,
			FontSize = this.ReadNumber(this.size.Text),
			LineSpacing = this.ReadNumber(this.spacing.Text),
			Columns = preserveColumns ? this.originalPatch?.Columns : selected > automatic ? selected - automatic : null,
			AutoColumns = preserveColumns ? this.originalPatch?.AutoColumns : selected < automatic ? null : selected == automatic,
			ShowChords = ReadChoice(this.diagrams) switch { "Show" => true, "Hide" => false, _ => null },
			NotationSystem = notationChoice == this.unavailableNotationLabel ? this.unavailableNotation : notationChoice,
		};
	}

	internal void AcceptChanges(DisplayOverride? patch)
	{
		this.originalPatch = patch;
		this.original = this.ReadValues();
	}

	internal void ClearOverrides() => this.LoadValues(null);

	#endregion

	#region Private Methods

	private static string? ReadChoice(Picker picker) => picker.SelectedItem is string choice && choice != Inherit ? choice : null;

	private double? ReadNumber(string? text)
		=> this.sparse && string.IsNullOrWhiteSpace(text) ? null : double.Parse(text ?? string.Empty, CultureInfo.CurrentCulture);

	private void SetChoices(Picker picker, params string[] choices)
		=> picker.ItemsSource = this.sparse ? (string[])[Inherit, .. choices] : choices;

	private void LoadValues(DisplayOverride? patch)
	{
		int automatic = this.sparse ? 1 : 0;
		this.theme.SelectedItem = patch?.Theme ?? Inherit;
		this.font.SelectedItem = patch?.FontFamily?.ToString() ?? Inherit;
		this.size.Text = patch?.FontSize?.ToString(CultureInfo.CurrentCulture) ?? string.Empty;
		this.spacing.Text = patch?.LineSpacing?.ToString(CultureInfo.CurrentCulture) ?? string.Empty;
		this.columns.SelectedIndex = patch?.AutoColumns == true
			? automatic
			: patch?.Columns is int count
				? automatic + count
				: patch?.AutoColumns == false ? automatic + this.fallback.Columns : 0;
		this.diagrams.SelectedItem = patch?.ShowChords switch { true => "Show", false => "Hide", _ => Inherit };
		this.notation.SelectedItem = patch?.NotationSystem is string saved
			? saved == this.unavailableNotation ? this.unavailableNotationLabel : saved
			: Inherit;
	}

	private Values ReadValues() => new(
		this.theme.SelectedIndex,
		this.font.SelectedIndex,
		this.size.Text ?? string.Empty,
		this.spacing.Text ?? string.Empty,
		this.columns.SelectedIndex,
		this.diagrams.SelectedIndex,
		this.notation.SelectedIndex);

	private void HandleChanged(object? sender, EventArgs e) => this.Changed?.Invoke(this, EventArgs.Empty);

	#endregion

	#region Private Types

	private readonly record struct Values(int Theme, int Font, string? Size, string? Spacing, int Columns, int Diagrams, int Notation);

	#endregion
}
