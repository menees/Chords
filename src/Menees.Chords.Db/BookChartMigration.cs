#region Using Directives

using System.IO;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

#endregion

namespace Menees.Chords.Db;

/// <summary>Converts a legacy book to one playable chart per song in a single catalog transaction.</summary>
public static class BookChartMigration
{
	#region Public Methods

	/// <summary>Reads only charts being separated. Retains all file identities, paths and bytes.</summary>
	public static async Task<bool> UpgradeAsync(
		IBookStore store, BookLocation location, Guid deviceId, CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(store);
		string expected = await store.ReadDatabaseJsonAsync(location, cancellationToken).ConfigureAwait(false);
		ChordDatabase book = DatabaseJson.Deserialize(expected);
		bool upgrade = book.SchemaVersion != ChordDatabase.CurrentSchemaVersion;
		if (upgrade)
		{
			await ConvertAsync(book, store, location, deviceId, cancellationToken).ConfigureAwait(false);
			string updated = DatabaseJson.Serialize(book);
			await using IStagedBookWrite write = await store.StageWriteAsync(location, expected, cancellationToken).ConfigureAwait(false);
			await write.WriteDatabaseJsonAsync(updated, cancellationToken).ConfigureAwait(false);
			await write.CommitAsync(cancellationToken).ConfigureAwait(false);
		}

		return upgrade;
	}

	#endregion

	#region Private Methods

	private static async Task ConvertAsync(
		ChordDatabase book, IBookStore store, BookLocation location, Guid deviceId, CancellationToken cancellationToken)
	{
		DateTimeOffset now = DateTimeOffset.UtcNow;
		var assignments = book.SongInstrumentSettings.ToLookup(setting => setting.SongId);
		var profiles = book.InstrumentProfiles.ToDictionary(profile => profile.Id);
		var charts = book.SongFiles.Where(file => !file.IsArchived && file.RecoveryVersion is null).ToLookup(file => file.SongId);
		List<Song> additions = [];
		foreach (Song song in book.Songs)
		{
			cancellationToken.ThrowIfCancellationRequested();
			var settings = assignments[song.Id].OrderByDescending(setting => setting.InstrumentProfileId == book.BookSettings.DefaultInstrumentId)
				.ThenBy(setting => profiles[setting.InstrumentProfileId].Name, StringComparer.OrdinalIgnoreCase).ThenBy(setting => setting.Id).ToArray();
			SongFile[] files = [.. charts[song.Id].OrderByDescending(file => file.DisplayPriority).ThenBy(file => file.MediaKind).ThenBy(file => file.Id)];
			SongInstrumentSetting? primary = settings.FirstOrDefault();
			if (files.Length > 1)
			{
				SongFile preferred = files.FirstOrDefault(file => file.Id == primary?.PreferredSongFileId) ?? files[0];
				await SplitAsync(store, location, song, files, preferred, settings, additions, deviceId, now, cancellationToken).ConfigureAwait(false);
			}
			else if (primary is not null)
			{
				song.Performance = ConvertSetting(primary);
				song.Revision = Next(song.Revision, deviceId, now);
			}
		}

		book.Songs.AddRange(additions);
		Dictionary<Guid, Guid> destinations = book.SongFiles.Where(file => !file.IsArchived && file.RecoveryVersion is null)
			.ToDictionary(file => file.Id, file => file.SongId);
		foreach (Setlist list in book.Setlists)
		{
			bool changed = false;
			foreach (SetlistEntry entry in list.Entries)
			{
				if (entry.PreferredSongFileId is null && entry.InstrumentProfileId is null)
				{
					continue;
				}

				SongInstrumentSetting? setting = assignments[entry.SongId].FirstOrDefault(item => item.InstrumentProfileId == entry.InstrumentProfileId);
				Guid? fileId = entry.PreferredSongFileId ?? setting?.PreferredSongFileId;
				if (fileId is Guid id && destinations.TryGetValue(id, out Guid destination))
				{
					entry.SongId = destination;
				}

				if (entry.InstrumentProfileId is Guid profileId && setting?.PreferredSongFileId is null)
				{
					entry.PerformancePreset = profiles[profileId].Name.ToUpperInvariant() switch
					{
						"BASS GUITAR" => PerformancePreset.Bass,
						"PIANO" => PerformancePreset.Piano,
						_ => PerformancePreset.Song,
					};
				}

				entry.PreferredSongFileId = null;
				entry.InstrumentProfileId = null;
				changed = true;
			}

			if (changed)
			{
				list.Revision = Next(list.Revision, deviceId, now);
			}
		}

		foreach (SongInstrumentSetting setting in book.SongInstrumentSettings)
		{
			book.Tombstones.Add(new()
			{
				EntityId = setting.Id, EntityType = nameof(SongInstrumentSetting), Revision = Next(setting.Revision, deviceId, now),
			});
		}

		book.SongInstrumentSettings.Clear();
		book.SchemaVersion = ChordDatabase.CurrentSchemaVersion;
		book.Revision = Next(book.Revision, deviceId, now);
	}

	private static async Task SplitAsync(
		IBookStore store,
		BookLocation location,
		Song song,
		SongFile[] files,
		SongFile primary,
		SongInstrumentSetting[] settings,
		List<Song> additions,
		Guid deviceId,
		DateTimeOffset now,
		CancellationToken cancellationToken)
	{
		const int GuidSize = 16;
		string originalTitle = song.Title;
		HashSet<string> titles = [with(StringComparer.OrdinalIgnoreCase)];
		foreach (SongFile file in files.OrderByDescending(file => file == primary))
		{
			using Stream source = await store.OpenManagedAssetAsync(location, file.Id, cancellationToken).ConfigureAwait(false);
			var (hash, analysis, problem) = await SongFileContentReader.ReadAsync(
				source, file.RelativePath, computeHash: true, cancellationToken).ConfigureAwait(false);
			if (analysis is null || !StringComparer.OrdinalIgnoreCase.Equals(hash, file.ContentHash))
			{
				throw new BookStoreValidationException(problem ?? $"The chart for {originalTitle} changed. Refresh the book before converting it.");
			}

			Song target = song;
			if (file != primary)
			{
				// Both devices must derive the same song ID from a given split chart.
				target = new()
				{
					Id = new Guid(SHA256.HashData(file.Id.ToByteArray()).AsSpan(0, GuidSize)),
					Title = originalTitle,
					Artists = [.. song.Artists],
					Tags = [.. song.Tags],
					IsArchived = song.IsArchived,
					DisplayOverride = song.DisplayOverride,
					MetronomeOverride = song.MetronomeOverride,
					Revision = RevisionStamp.Initial(deviceId, now),
				};
				foreach ((string field, List<string> values) in song.MetadataOverrides)
				{
					if (field is not ("key" or "keys" or "capo" or "title" or "t"))
					{
						target.MetadataOverrides[field] = [.. values];
					}
				}

				additions.Add(target);
				file.SongId = target.Id;
				file.Revision = Next(file.Revision, deviceId, now);
			}
			else
			{
				target.Revision = Next(target.Revision, deviceId, now);
			}

			_ = SourceMetadataReconciliation.Apply(target, analysis);
			string name = Path.GetFileNameWithoutExtension(PortableManagedFileName.GetDisplayName(file.RelativePath, file.Id));
			string? capo = analysis.GetValues("capo").FirstOrDefault();
			if (name.EndsWith(" (Actual)", StringComparison.OrdinalIgnoreCase) && capo is null)
			{
				name = name[..^" (Actual)".Length] + " (No Capo)";
			}

			if (titles.Contains(name) && capo is not null)
			{
				name += $" (Capo {capo})";
			}

			string title = name;
			for (int number = 2; !titles.Add(title); number++)
			{
				title = $"{name} ({number})";
			}

			target.Title = title;
			int start = name.LastIndexOf('(');
			if (!analysis.Metadata.ContainsKey("key") && !target.MetadataOverrides.ContainsKey("key")
				&& name.EndsWith(')') && start >= 0 && Key.TryParse(name[(start + 1)..^1], out Key? key))
			{
				target.MetadataOverrides["key"] = [key.Name];
			}

			SongInstrumentSetting? setting = settings.FirstOrDefault(item => item.PreferredSongFileId == file.Id)
				?? (file == primary ? settings.FirstOrDefault(item => item.PreferredSongFileId is null) : null);
			if (setting is not null)
			{
				target.Performance = ConvertSetting(setting);
			}
		}
	}

	private static SongPerformance ConvertSetting(SongInstrumentSetting setting) => new()
	{
		TransposeSemitones = setting.TransposeSemitones,
		CapoFret = setting.CapoBehavior == CapoBehavior.RaiseShownChords ? 0 : setting.CapoFret,
		WrittenToSoundingSemitones = setting.CapoBehavior == CapoBehavior.AffectsShownChords ? 0 : null,
		ChordSpellingPreference = setting.ChordSpellingPreference == "Default" ? null : setting.ChordSpellingPreference,
	};

	private static RevisionStamp Next(RevisionStamp current, Guid deviceId, DateTimeOffset now)
		=> new() { Revision = checked(current.Revision + 1), DeviceId = deviceId, ModifiedUtc = now };

	#endregion
}
