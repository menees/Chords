using Menees.Chords.Db;

namespace Menees.Chords.Sync;

public sealed record BookMergeResult(ChordDatabase Database, IReadOnlyList<SyncConflict> Conflicts, IReadOnlyList<SyncRecoverySource> Recoveries)
{
	/// <summary>Gets the separate cloud target when deferred conflicts leave the catalogs different.</summary>
	public ChordDatabase? CloudTarget { get; internal init; }
}
