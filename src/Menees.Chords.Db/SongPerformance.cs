namespace Menees.Chords.Db;

/// <summary>Saved performance settings for one arrangement. A missing fret follows the catalog capo.</summary>
public sealed record SongPerformance
{
	/// <summary>Gets the change in sounding pitch, in semitones.</summary>
	public int TransposeSemitones { get; init; }

	/// <summary>Gets the playing capo. Zero explicitly selects concert chords.</summary>
	public int? CapoFret { get; init; }

	/// <summary>Gets the offset from written chords to source pitch when the chart uses concert chords despite a capo.</summary>
	public int? WrittenToSoundingSemitones { get; init; }

	/// <summary>Gets the optional spelling preference.</summary>
	public string? ChordSpellingPreference { get; init; }
}
