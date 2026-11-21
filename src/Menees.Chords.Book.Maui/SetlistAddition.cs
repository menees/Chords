#region Using Directives

using Menees.Chords.Book.Application;
using Menees.Chords.Db;

#endregion

namespace Menees.Chords.Book.Maui;

internal static class SetlistAddition
{
	#region Public Methods

	public static async Task<bool> ConfirmAsync(
		Page owner,
		BookSession session,
		SetlistRow target,
		IReadOnlyList<Guid> songIds,
		SetlistEdit? draft = null,
		CancellationToken cancellationToken = default)
	{
		cancellationToken.ThrowIfCancellationRequested();
		IReadOnlyList<SetlistEntry> entries = draft?.Value.Entries
			?? session.Database!.Setlists.Single(setlist => setlist.Id == target.Id).Entries;
		HashSet<Guid> selected = [.. songIds];
		int total = selected.Count;
		foreach (SetlistEntry entry in entries)
		{
			if (selected.Remove(entry.SongId) && selected.Count == 0)
			{
				break;
			}
		}

		int repeats = total - selected.Count;
		bool confirmed = true;
		if (repeats > 0)
		{
			string message = total == 1
				? $"This song is already in {target.Name}. Add it again?"
				: $"{repeats:N0} of the selected songs are already in {target.Name}. Add all {total:N0} selected songs?";
			confirmed = await owner.DisplayAlertAsync("Add duplicate songs?", message, "Add Anyway", "Cancel").ConfigureAwait(true);
		}

		cancellationToken.ThrowIfCancellationRequested();
		return confirmed;
	}

	#endregion
}
