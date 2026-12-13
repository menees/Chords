namespace Menees.Chords.Sync;

/// <summary>Identifies a changed portable instrument profile, song assignment, or setlist entry choice.</summary>
public sealed record SyncInstrumentDetail(string Instrument, string? SongTitle, bool Removed)
{
	/// <summary>Gets the setlist name for entry-level changes.</summary>
	public string? SetlistName { get; init; }
}
