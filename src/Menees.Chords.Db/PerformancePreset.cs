namespace Menees.Chords.Db;

/// <summary>Chooses the performance view for a setlist.</summary>
public enum PerformancePreset
{
	/// <summary>Use each song's saved settings.</summary>
	Song,

	/// <summary>Show concert chords at the song's sounding pitch without a capo.</summary>
	Bass,

	/// <summary>Show concert chords at the song's sounding pitch without a capo.</summary>
	Piano,
}
