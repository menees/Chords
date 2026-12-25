#region Using Directives

using Menees.Chords.Db;
using Menees.Chords.Formatters;
using Menees.Chords.Formatters.Html;
using Menees.Chords.Transformers;

#endregion

namespace Menees.Chords.Book.Application;

public static class SongDisplaySettings
{
	#region Private Data

	private static readonly CssFontFamily Monospace = CssFontFamily.Parse("var(--monospace-font-family)");
	private static readonly CssFontFamily Serif = CssFontFamily.FromName("serif");

	#endregion

	#region Public Methods

	public static DisplayProfile Resolve(DisplayProfile defaults, DisplayOverride? patch) => DisplaySettingsResolver.Resolve(defaults, patch);

	public static void Validate(DisplayProfile profile)
	{
		ArgumentNullException.ThrowIfNull(profile);
		const int MinimumSize = 8;
		const int MaximumSize = 72;
		const int MaximumColumns = 4;
		const double MinimumSpacing = 0.5;
		const double MaximumSpacing = 3;
		if (!double.IsFinite(profile.FontSize) || profile.FontSize is < MinimumSize or > MaximumSize
			|| !double.IsFinite(profile.LineSpacing) || profile.LineSpacing is < MinimumSpacing or > MaximumSpacing
			|| profile.Columns is < 1 or > MaximumColumns || profile.Theme is not ("Default" or "Light" or "Dark")
			|| !Enum.IsDefined(profile.FontFamily) || !ChordNotationSettings.IsSupported(profile.NotationSystem))
		{
			throw new ArgumentException("Use 8–72 px text, 0.5–3 spacing, 1–4 columns and a listed theme, font and notation.");
		}
	}

	public static void ValidateOverride(DisplayOverride? patch) => Validate(Resolve(new(), patch));

	public static DisplayOverride CreatePatch(DisplayProfile profile, DisplayProfile defaults) => new()
	{
		Theme = profile.Theme == defaults.Theme ? null : profile.Theme,
		FontFamily = profile.FontFamily == defaults.FontFamily ? null : profile.FontFamily,
		FontSize = profile.FontSize == defaults.FontSize ? null : profile.FontSize,
		LineSpacing = profile.LineSpacing == defaults.LineSpacing ? null : profile.LineSpacing,
		Columns = profile.Columns == defaults.Columns ? null : profile.Columns,
		AutoColumns = profile.AutoColumns == defaults.AutoColumns ? null : profile.AutoColumns,
		ShowChords = profile.ShowChords == defaults.ShowChords ? null : profile.ShowChords,
		NotationSystem = profile.NotationSystem == defaults.NotationSystem ? null : profile.NotationSystem,
	};

	public static string RenderPreview(DisplayProfile profile)
	{
		const string Sample = "{key: C}\n{start_of_verse: Verse}\n[C]Sample [Am7]minor seventh with [F]chords above\n"
			+ "[G7]Second line shows [Cmaj7]major seventh\n{end_of_verse}\n{define: C frets x 3 2 0 1 0}";
		return Render(Document.Parse(Sample), profile);
	}

	public static string Render(Document document, DisplayProfile profile, bool responsivePages = true)
	{
		Validate(profile);
		ChordNotationOptions notation = ChordNotationSettings.GetOptions(profile.NotationSystem);
		if (notation.Secondary is null && notation.Primary != Notation.Name)
		{
			document = new NotationTransformer(document, notation.Primary).Transform().Document;
		}

		HtmlFormatterOptions options = new()
		{
			ChordNotation = notation.Secondary.HasValue ? notation : null,
			LineSpacing = profile.LineSpacing,
			ResponsivePages = responsivePages,
			FretDiagramMode = profile.ShowChords ? ChordDiagramMode.Image : ChordDiagramMode.None,
			KeyboardDiagramMode = profile.ShowChords ? ChordDiagramMode.Image : ChordDiagramMode.None,
		};
		options.DefaultTextStyle.FontSize = CssSize.Parse(FormattableString.Invariant($"{profile.FontSize}px"));
		options.DefaultTextStyle.FontFamily = profile.FontFamily switch
		{
			DisplayFontFamily.Monospace => Monospace,
			DisplayFontFamily.Serif => Serif,
			_ => null,
		};
		string theme = profile.Theme switch { "Light" => "light", "Dark" => "dark", _ => "light dark" };
		int maximumColumns = profile.AutoColumns ? 0 : profile.Columns;
		string css = FormattableString.Invariant($"<style>:root {{color-scheme:{theme}; --maximum-columns:{maximumColumns};}}");
		css += "</style>";
		return new HtmlFormatter(document, options).ToString().Replace("</head>", css + "</head>", StringComparison.Ordinal);
	}

	#endregion
}
