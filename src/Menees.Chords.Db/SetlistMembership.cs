namespace Menees.Chords.Db;

/// <summary>Appends song occurrences to a setlist inside the caller's catalog transaction.</summary>
public static class SetlistMembership
{
	/// <summary>Appends the same songs to each distinct target setlist in the caller's transaction.</summary>
	public static void AddToSetlists(
		ChordDatabase database, IReadOnlyList<Guid> setlistIds, IReadOnlyList<Guid> songIds, Guid deviceId, DateTimeOffset now)
	{
		ArgumentNullException.ThrowIfNull(setlistIds);
		foreach (Guid setlistId in setlistIds.Distinct())
		{
			if (database.Setlists.Any(setlist => setlist.Id == setlistId && setlist.IsArchived))
			{
				throw new InvalidOperationException("Restore the selected setlist before adding songs.");
			}

			_ = AddSongs(database, setlistId, songIds, deviceId, now);
		}
	}

	/// <summary>Validates the target and adds songs without writing catalog or source files.</summary>
	public static IReadOnlyList<Guid> AddSongs(
		ChordDatabase database, Guid setlistId, IReadOnlyList<Guid> songIds, Guid deviceId, DateTimeOffset now)
	{
		ArgumentNullException.ThrowIfNull(database);
		ArgumentNullException.ThrowIfNull(songIds);
		HashSet<Guid> knownSongs = [.. database.Songs.Select(song => song.Id)];
		if (songIds.Any(songId => !knownSongs.Contains(songId)))
		{
			throw new KeyNotFoundException("One or more songs no longer exist.");
		}

		Setlist setlist = database.Setlists.SingleOrDefault(item => item.Id == setlistId)
			?? throw new InvalidOperationException("The selected setlist no longer exists. Reopen the editor to select another setlist.");
		List<Guid> result = [];
		foreach (Guid songId in songIds)
		{
			Guid id = Guid.CreateVersion7();
			setlist.Entries.Add(new() { Id = id, SongId = songId });
			result.Add(id);
		}

		if (result.Count > 0)
		{
			setlist.Revision = new()
			{
				Revision = checked(setlist.Revision.Revision + 1), DeviceId = deviceId, ModifiedUtc = now,
			};
		}

		return result;
	}
}
