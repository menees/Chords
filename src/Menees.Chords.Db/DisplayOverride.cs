using System.Text.Json.Serialization;

namespace Menees.Chords.Db;

/// <summary>Represents a sparse set of display overrides.</summary>
public sealed class DisplayOverride
{
	/// <summary>Gets or sets the theme override.</summary>
	public string? Theme { get; set; }

	/// <summary>Gets or sets the text sheet font family override.</summary>
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public DisplayFontFamily? FontFamily { get; set; }

	/// <summary>Gets or sets the font-size override.</summary>
	public double? FontSize { get; set; }

	/// <summary>Gets or sets the line-spacing override.</summary>
	public double? LineSpacing { get; set; }

	/// <summary>Gets or sets the column-count override.</summary>
	public int? Columns { get; set; }

	/// <summary>Gets or sets whether responsive layout automatically fills the available width.</summary>
	public bool? AutoColumns { get; set; }

	/// <summary>Gets or sets whether chord diagrams are shown. Chord symbols and lines always remain visible.</summary>
	/// <remarks>The legacy property name is retained for persisted settings compatibility.</remarks>
	public bool? ShowChords { get; set; }

	/// <summary>Gets or sets the notation-system override.</summary>
	public string? NotationSystem { get; set; }

	/// <summary>Gets whether at least one override has a value.</summary>
	[JsonIgnore]
	public bool HasValues => this.Theme is not null || this.FontFamily is not null || this.FontSize is not null || this.LineSpacing is not null
		|| this.Columns is not null || this.AutoColumns is not null || this.ShowChords is not null || this.NotationSystem is not null;
}
