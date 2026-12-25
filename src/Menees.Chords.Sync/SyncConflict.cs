using System.Text.Json.Serialization;

namespace Menees.Chords.Sync;

public sealed class SyncConflict
{
	public SyncConflict(string entityId, SyncConflictUnit unit, SyncSide winner, SyncSide discarded)
	{
		this.EntityId = entityId;
		this.Unit = unit;
		this.Winner = winner;
		this.Discarded = discarded;
	}

	public string EntityId { get; }

	public SyncConflictUnit Unit { get; }

	public SyncSide Winner { get; }

	public SyncSide Discarded { get; }

	/// <summary>Gets a description when the winner alone does not explain the resolution.</summary>
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public string? Resolution { get; init; }
}
