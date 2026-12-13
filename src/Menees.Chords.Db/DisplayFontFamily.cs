using System.Text.Json.Serialization;

namespace Menees.Chords.Db;

/// <summary>Identifies the font family used to display a text sheet.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<DisplayFontFamily>))]
public enum DisplayFontFamily
{
	/// <summary>Uses the formatter's standard sans-serif font.</summary>
	Default,

	/// <summary>Uses a fixed-width font.</summary>
	Monospace,

	/// <summary>Uses the system serif font.</summary>
	Serif,
}
