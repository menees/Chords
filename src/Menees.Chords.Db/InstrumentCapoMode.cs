namespace Menees.Chords.Db;

/// <summary>Identifies the capo default for an instrument's new song settings.</summary>
public enum InstrumentCapoMode
{
	/// <summary>Keeps the chords as authored and shows the song's capo.</summary>
	None,

	/// <summary>Lowers the chords by the song's capo fret.</summary>
	Down,

	/// <summary>Raises the chords by the song's capo fret.</summary>
	Up,

	/// <summary>Matches the capoed reference instrument at sounding pitch without a physical capo.</summary>
	ConcertPitch,
}
