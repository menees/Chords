namespace Menees.Chords.Sync;

public enum SyncSide
{
	Local,
	Cloud,

	/// <summary>Neither side won or was discarded. Both versions were retained.</summary>
	Neither,
}
