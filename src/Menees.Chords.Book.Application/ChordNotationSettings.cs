using Menees.Chords.Formatters;

namespace Menees.Chords.Book.Application;

/// <summary>Defines the notation choices and availability rules for ChordBook charts.</summary>
public static class ChordNotationSettings
{
	private static readonly Dictionary<string, ChordNotationOptions> Options = new(StringComparer.Ordinal)
	{
		["Letter"] = new(Notation.Name),
		["Nashville"] = new(Notation.Nashville),
		["Roman"] = new(Notation.Roman),
		["Letter (Nashville)"] = new(Notation.Name, Notation.Nashville),
		["Nashville (Letter)"] = new(Notation.Nashville, Notation.Name),
		["Letter (Roman)"] = new(Notation.Name, Notation.Roman),
		["Roman (Letter)"] = new(Notation.Roman, Notation.Name),
		["Nashville (Roman)"] = new(Notation.Nashville, Notation.Roman),
		["Roman (Nashville)"] = new(Notation.Roman, Notation.Nashville),
	};

	/// <summary>Gets all supported notation choices in picker order.</summary>
	public static IReadOnlyList<string> Choices { get; } = Array.AsReadOnly(Options.Keys.ToArray());

	/// <summary>Gets the choices enabled before the user configures availability.</summary>
	public static IReadOnlyList<string> EnabledByDefault { get; } =
		Array.AsReadOnly<string>(["Letter", "Nashville", "Roman", "Letter (Nashville)", "Nashville (Letter)"]);

	/// <summary>Gets whether the choice is a supported notation.</summary>
	public static bool IsSupported(string? choice) => choice is not null && Options.ContainsKey(choice);

	/// <summary>Uses the book default when the requested notation is disabled.</summary>
	public static string Resolve(string choice, string bookDefault, IReadOnlySet<string>? enabled)
		=> enabled is null || enabled.Contains(choice) ? choice : bookDefault;

	internal static ChordNotationOptions GetOptions(string choice) => Options[choice];
}
