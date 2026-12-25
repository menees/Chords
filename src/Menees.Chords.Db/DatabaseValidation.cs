#region Using Directives

using System.Text;

#endregion

namespace Menees.Chords.Db;

/// <summary>Validates schema-v1 identities, relationships, and managed paths.</summary>
public static class DatabaseValidation
{
	#region Public Methods

	/// <summary>Returns every detected validation problem without modifying the database.</summary>
	public static IReadOnlyList<ValidationProblem> Validate(ChordDatabase database)
	{
		List<ValidationProblem> problems = [];
		if (database.BookSettings is null || database.BookSettings.InputBindings is null || database.Songs is null || database.SongFiles is null
			|| database.InstrumentProfiles is null || database.SongInstrumentSettings is null
			|| database.Setlists is null || database.CustomTabs is null || database.Tombstones is null)
		{
			problems.Add(new("$", "Required schema-v1 objects and collections cannot be null."));
		}
		else
		{
			const int MaximumSemitones = 24;
			bool singleChart = database.SchemaVersion == ChordDatabase.CurrentSchemaVersion;
			if (!singleChart && database.SchemaVersion != ChordDatabase.LegacySchemaVersion)
			{
				problems.Add(new("schemaVersion", $"Expected {ChordDatabase.CurrentSchemaVersion}."));
			}

			RequireId(database.Id, "id", problems);
			if (string.IsNullOrWhiteSpace(database.Name))
			{
				problems.Add(new("name", "A book name is required."));
			}

			ValidateUniqueIds(database.Songs.Select(item => item.Id), "songs", problems);
			ValidateUniqueIds(database.SongFiles.Select(item => item.Id), "songFiles", problems);
			ValidateUniqueIds(database.InstrumentProfiles.Select(item => item.Id), "instrumentProfiles", problems);
			ValidateUniqueIds(database.SongInstrumentSettings.Select(item => item.Id), "songInstrumentSettings", problems);
			ValidateUniqueIds(database.Setlists.Select(item => item.Id), "setlists", problems);
			ValidateUniqueIds(database.CustomTabs.Select(item => item.Id), "customTabs", problems);

			if (singleChart && database.SongInstrumentSettings.Count > 0)
			{
				problems.Add(new("songInstrumentSettings", "Save one set of performance settings on each song."));
			}

			foreach (Song song in database.Songs)
			{
				if (song.Performance is null || song.Performance.CapoFret is < 0 or > MaximumSemitones
					|| song.Performance.TransposeSemitones is < -MaximumSemitones or > MaximumSemitones
					|| song.Performance.WrittenToSoundingSemitones is < 0 or > MaximumSemitones)
				{
					problems.Add(new($"songs[{song.Id}].performance", "Choose a capo from 0 to 24 and a transpose from -24 to +24."));
				}

				if (song.MetadataOverrides is null || song.MetadataOverrides.Any(pair => !IsCanonicalMetadataName(pair.Key)
					|| pair.Value is null || pair.Value.Any(value => value is null)))
				{
					problems.Add(new($"songs[{song.Id}].metadataOverrides", "Catalog metadata requires normalized names and non-null value lists."));
				}
			}

			HashSet<Guid> songIds = [.. database.Songs.Select(item => item.Id)];
			Dictionary<Guid, SongFile> filesById = database.SongFiles.DistinctBy(file => file.Id).ToDictionary(file => file.Id);
			HashSet<Guid> profileIds = [.. database.InstrumentProfiles.Select(item => item.Id)];
			ValidateInstrumentDefaults(database, profileIds, problems);

			HashSet<Guid> activeSongs = [];
			HashSet<string> paths = [with(PortableManagedFileName.Comparer)];
			for (int index = 0; index < database.SongFiles.Count; index++)
			{
				SongFile file = database.SongFiles[index];
				string path = $"songFiles[{index}]";
				RequireId(file.Id, path + ".id", problems);
				if (singleChart && !file.IsArchived && file.RecoveryVersion is null && !activeSongs.Add(file.SongId))
				{
					problems.Add(new(path, "A song can have only one active chart. Import another arrangement as a separate song."));
				}

				if (!songIds.Contains(file.SongId))
				{
					problems.Add(new(path + ".songId", "The referenced song does not exist."));
				}

				foreach (string error in PortableManagedFileName.Validate(file.RelativePath))
				{
					problems.Add(new(path + ".relativePath", error));
				}

				if (!paths.Add(file.RelativePath.Normalize(NormalizationForm.FormC)))
				{
					problems.Add(new(path + ".relativePath", "The managed filename is not portably unique."));
				}
			}

			HashSet<(Guid Song, Guid Instrument)> settingPairs = [];
			for (int index = 0; index < database.SongInstrumentSettings.Count; index++)
			{
				SongInstrumentSetting setting = database.SongInstrumentSettings[index];
				string path = $"songInstrumentSettings[{index}]";
				if (!settingPairs.Add((setting.SongId, setting.InstrumentProfileId)))
				{
					problems.Add(new(path, "A song can have only one setting for each instrument."));
				}

				if (!songIds.Contains(setting.SongId))
				{
					problems.Add(new(path + ".songId", "The referenced song does not exist."));
				}

				if (!profileIds.Contains(setting.InstrumentProfileId))
				{
					problems.Add(new(path + ".instrumentProfileId", "The referenced instrument profile does not exist."));
				}

				ValidateOptionalFile(setting.PreferredSongFileId, setting.SongId, filesById, path, problems);
			}

			ValidateSetlists(database, songIds, profileIds, filesById, singleChart, problems);
		}

		return problems;
	}

	/// <summary>Throws when the database contains any validation problem.</summary>
	public static void ThrowIfInvalid(ChordDatabase database)
	{
		IReadOnlyList<ValidationProblem> problems = Validate(database);
		if (problems.Count != 0)
		{
			throw new DatabaseValidationException(problems);
		}
	}

	#endregion

	#region Private Methods

	private static void ValidateSetlists(
		ChordDatabase database,
		HashSet<Guid> songIds,
		HashSet<Guid> profileIds,
		Dictionary<Guid, SongFile> filesById,
		bool singleChart,
		List<ValidationProblem> problems)
	{
		foreach ((Setlist setlist, int setlistIndex) in database.Setlists.Select((value, index) => (value, index)))
		{
			if (!Enum.IsDefined(setlist.PerformancePreset))
			{
				problems.Add(new($"setlists[{setlistIndex}].performancePreset", "Choose a supported performance preset."));
			}

			if (setlist.Entries is null)
			{
				problems.Add(new($"setlists[{setlistIndex}].entries", "The ordered entries collection cannot be null."));
				continue;
			}

			ValidateUniqueIds(setlist.Entries.Select(item => item.Id), $"setlists[{setlistIndex}].entries", problems);
			foreach ((SetlistEntry entry, int entryIndex) in setlist.Entries.Select((value, index) => (value, index)))
			{
				string path = $"setlists[{setlistIndex}].entries[{entryIndex}]";
				if (!songIds.Contains(entry.SongId))
				{
					problems.Add(new(path + ".songId", "The referenced song does not exist."));
				}

				if (entry.PerformancePreset is PerformancePreset preset && !Enum.IsDefined(preset))
				{
					problems.Add(new(path, "Choose a supported performance preset."));
				}

				if (singleChart && (entry.PreferredSongFileId is not null || entry.InstrumentProfileId is not null))
				{
					problems.Add(new(path, "Choose the song arrangement directly and use the setlist performance preset."));
				}

				if (entry.InstrumentProfileId is Guid profileId && !profileIds.Contains(profileId))
				{
					problems.Add(new(path + ".instrumentProfileId", "The referenced instrument profile does not exist."));
				}

				ValidateOptionalFile(entry.PreferredSongFileId, entry.SongId, filesById, path, problems);
			}
		}
	}

	private static void ValidateInstrumentDefaults(ChordDatabase database, HashSet<Guid> profileIds, List<ValidationProblem> problems)
	{
		if (database.BookSettings.DefaultInstrumentId is Guid defaultInstrument && !profileIds.Contains(defaultInstrument))
		{
			problems.Add(new("bookSettings.defaultInstrumentId", "The referenced instrument profile does not exist."));
		}

		foreach (InstrumentProfile profile in database.InstrumentProfiles)
		{
			if (profile.DefaultCapoMode is InstrumentCapoMode mode && !Enum.IsDefined(mode))
			{
				problems.Add(new($"instrumentProfiles[{profile.Id}].defaultCapoMode", "Choose a supported instrument capo mode."));
			}
		}
	}

	private static bool IsCanonicalMetadataName(string name)
		=> !string.IsNullOrWhiteSpace(name) && name.Equals(name.Trim().ToLowerInvariant(), StringComparison.Ordinal);

	private static void RequireId(Guid id, string path, List<ValidationProblem> problems)
	{
		if (id == Guid.Empty)
		{
			problems.Add(new(path, "A non-empty ID is required."));
		}
	}

	private static void ValidateUniqueIds(IEnumerable<Guid> ids, string path, List<ValidationProblem> problems)
	{
		HashSet<Guid> found = [];
		foreach (Guid id in ids)
		{
			RequireId(id, path, problems);
			if (!found.Add(id))
			{
				problems.Add(new(path, $"ID {id:D} is duplicated."));
			}
		}
	}

	private static void ValidateOptionalFile(
		Guid? preferredFileId,
		Guid songId,
		Dictionary<Guid, SongFile> files,
		string path,
		List<ValidationProblem> problems)
	{
		if (preferredFileId is Guid fileId)
		{
			if (!files.TryGetValue(fileId, out SongFile? file))
			{
				problems.Add(new(path + ".preferredSongFileId", "The referenced song file does not exist."));
			}
			else if (file.SongId != songId)
			{
				problems.Add(new(path + ".preferredSongFileId", "The referenced file belongs to a different song."));
			}
		}
	}

	#endregion
}
