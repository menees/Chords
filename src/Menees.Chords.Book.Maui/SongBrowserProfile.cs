#region Using Directives

using System.Diagnostics;

#endregion

namespace Menees.Chords.Book.Maui;

internal static class SongBrowserProfile
{
	#region Internal Members

	internal static Action<string, long>? Record { get; set; }

	[Conditional("CHORDBOOK_BROWSE_PROFILE")]
	internal static void Mark(string phase) => Record?.Invoke(phase, Stopwatch.GetTimestamp());

	#endregion
}
