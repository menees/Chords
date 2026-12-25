namespace Menees.Chords.Sync;

/// <summary>A comparison that cannot safely converge automatically; no replica should be mutated.</summary>
public sealed class SyncMergeException(string message) : Exception(message)
{
	/// <summary>Gets the affected objects and the problems that blocked sync, when known.</summary>
	public IReadOnlyList<string> Details { get; init; } = [];
}
