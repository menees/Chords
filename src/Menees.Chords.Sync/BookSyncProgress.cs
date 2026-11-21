namespace Menees.Chords.Sync;

/// <summary>A sync phase with optional completed and total sheet counts, not a byte/time estimate.</summary>
public sealed record BookSyncProgress(string Message, int? CompletedSheets = null, int? TotalSheets = null)
{
	/// <summary>Gets the work represented by the message and counts.</summary>
	public BookSyncPhase Phase { get; init; }
}
