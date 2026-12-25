#region Using Directives

using System.Collections.ObjectModel;
using Menees.Chords.Db;

#endregion

namespace Menees.Chords.Sync;

/// <summary>Detached descriptions of transferred assets and changed whole setlists. Never reads sheet bytes.</summary>
public sealed class BookSyncChanges
{
	#region Constructors

	internal BookSyncChanges(SyncTransferDocument document, ChordDatabase target, ChordDatabase local, ChordDatabase? cloud)
	{
		Dictionary<Guid, Song> songs = target.Songs.ToDictionary(song => song.Id);
		Dictionary<Guid, SongFile> files = target.SongFiles.ToDictionary(file => file.Id);
		Dictionary<Guid, IReadOnlyList<string>> artists = [];
		List<SyncSheetDetail> uploads = [], downloads = [];
		foreach (SyncTransferAsset asset in document.Assets)
		{
			bool download = asset.SourceItem is not null && asset.Stage;
			if (asset.Upload || download)
			{
				SongFile file = files[asset.FileId];
				Song song = songs[file.SongId];
				SyncSheetDetail detail = CreateSheetDetail(file, song, artists);
				if (asset.Upload)
				{
					uploads.Add(detail);
				}

				if (download)
				{
					downloads.Add(detail);
				}
			}
		}

		this.UploadedSheets = uploads.AsReadOnly();
		this.DownloadedSheets = downloads.AsReadOnly();
		this.UploadedSetlists = document.Direction == SyncDirection.UpdateThisDevice
			? []
			: ChangedSetlists(target.Setlists, cloud?.Setlists ?? []);
		this.DownloadedSetlists = ChangedSetlists(target.Setlists, local.Setlists);
		List<SongInstrumentSetting>? changedIds = document.Direction == SyncDirection.TwoWay ? [] : null;
		ChordDatabase cloudTarget = document.GetCloudTargetDatabase();
		this.UploadedInstruments = document.Direction == SyncDirection.UpdateThisDevice
			? []
			: ChangedInstruments(cloudTarget, cloud, songs, this.UploadedSetlists, changedIds);
		this.DownloadedInstruments = ChangedInstruments(target, local, songs, this.DownloadedSetlists, changedIds);
		this.ConsolidatedAssignments = changedIds is { Count: > 0 } && cloud is not null
			? DescribeConsolidatedAssignments(changedIds, target, local, cloud, songs)
			: [];
		HashSet<Guid> retained = [.. target.Setlists.Select(list => list.Id)];
		this.RemovedLocalSetlists = Array.AsReadOnly(local.Setlists.Where(list => !retained.Contains(list.Id))
			.Select(list => new SyncSetlistDetail(list.Id, list.Name)).ToArray());
		this.RemovedCloudSetlists = document.Direction == SyncDirection.UpdateThisDevice || cloud is null
			? []
			: Array.AsReadOnly(cloud.Setlists.Where(list => !retained.Contains(list.Id))
				.Select(list => new SyncSetlistDetail(list.Id, list.Name)).ToArray());
	}

	private BookSyncChanges(ChordDatabase downloaded)
	{
		Dictionary<Guid, Song> songs = downloaded.Songs.ToDictionary(song => song.Id);
		Dictionary<Guid, IReadOnlyList<string>> artists = [];
		this.UploadedSheets = [];
		this.UploadedSetlists = [];
		this.RemovedLocalSetlists = [];
		this.RemovedCloudSetlists = [];
		this.UploadedInstruments = [];
		this.ConsolidatedAssignments = [];
		this.DownloadedSheets = Array.AsReadOnly(downloaded.SongFiles.Select(file => CreateSheetDetail(file, songs[file.SongId], artists)).ToArray());
		this.DownloadedSetlists = Array.AsReadOnly(downloaded.Setlists.Select(list => new SyncSetlistDetail(list.Id, list.Name)).ToArray());
		this.DownloadedInstruments = ChangedInstruments(downloaded, null, songs, this.DownloadedSetlists);
	}

	#endregion

	#region Public Properties

	public IReadOnlyList<SyncSheetDetail> UploadedSheets { get; }

	public IReadOnlyList<SyncSheetDetail> DownloadedSheets { get; }

	public IReadOnlyList<SyncSetlistDetail> UploadedSetlists { get; }

	public IReadOnlyList<SyncSetlistDetail> DownloadedSetlists { get; }

	public IReadOnlyList<SyncSetlistDetail> RemovedLocalSetlists { get; }

	public IReadOnlyList<SyncSetlistDetail> RemovedCloudSetlists { get; }

	/// <summary>Gets instrument catalog changes to apply to the cloud book.</summary>
	public IReadOnlyList<SyncInstrumentDetail> UploadedInstruments { get; }

	/// <summary>Gets instrument catalog changes to apply to the local book.</summary>
	public IReadOnlyList<SyncInstrumentDetail> DownloadedInstruments { get; }

	/// <summary>Gets equivalent song assignments consolidated under one ID during Two-Way sync.</summary>
	public IReadOnlyList<SyncInstrumentDetail> ConsolidatedAssignments { get; }

	#endregion

	#region Public Methods

	/// <summary>Describes every managed sheet and setlist in a successfully downloaded/adopted book.</summary>
	public static BookSyncChanges FromDownloadedBook(ChordDatabase downloaded)
	{
		ArgumentNullException.ThrowIfNull(downloaded);
		return new(downloaded);
	}

	#endregion

	#region Internal Methods

	internal static bool AssignmentOptionsEqual(SongInstrumentSetting left, SongInstrumentSetting right)
		=> left.TransposeSemitones == right.TransposeSemitones && left.CapoFret == right.CapoFret && left.CapoBehavior == right.CapoBehavior
			&& (left.ChordSpellingPreference ?? "Default") == (right.ChordSpellingPreference ?? "Default")
			&& left.PreferredSongFileId == right.PreferredSongFileId;

	internal static string SheetName(SongFile file)
	{
		string name = PortableManagedFileName.WithoutLegacySyncToken(file.RelativePath, file.Id);
		return name.Replace($" [{file.Id:D}]", string.Empty, StringComparison.OrdinalIgnoreCase);
	}

	#endregion

	#region Private Methods

	private static SyncSheetDetail CreateSheetDetail(SongFile file, Song song, Dictionary<Guid, IReadOnlyList<string>> artists)
	{
		if (!artists.TryGetValue(song.Id, out IReadOnlyList<string>? capturedArtists))
		{
			capturedArtists = Array.AsReadOnly(song.Artists.ToArray());
			artists.Add(song.Id, capturedArtists);
		}

		string kind = file.RecoveryVersion is not null
			? "Recovery version"
			: file.IsArchived ? "Archived sheet" : "Current sheet";
		return new(file.Id, song.Id, song.Title, capturedArtists, SheetName(file), kind);
	}

	private static ReadOnlyCollection<SyncSetlistDetail> ChangedSetlists(IReadOnlyList<Setlist> target, IReadOnlyList<Setlist> baseline)
	{
		Dictionary<Guid, Setlist> previous = baseline.ToDictionary(list => list.Id);
		return Array.AsReadOnly(target.Where(list => !previous.TryGetValue(list.Id, out Setlist? old) || !SetlistContent.AreEqual(list, old))
			.Select(list => new SyncSetlistDetail(list.Id, list.Name)).ToArray());
	}

	private static ReadOnlyCollection<SyncInstrumentDetail> ChangedInstruments(
		ChordDatabase target,
		ChordDatabase? baseline,
		Dictionary<Guid, Song> songs,
		IReadOnlyList<SyncSetlistDetail> changedSetlists,
		List<SongInstrumentSetting>? changedIds = null)
	{
		Dictionary<Guid, InstrumentProfile> profiles = target.InstrumentProfiles.ToDictionary(item => item.Id);
		Dictionary<Guid, InstrumentProfile> previousProfiles = (baseline?.InstrumentProfiles ?? []).ToDictionary(item => item.Id);
		Dictionary<(Guid, Guid), SongInstrumentSetting> previous = (baseline?.SongInstrumentSettings ?? [])
			.ToDictionary(item => (item.SongId, item.InstrumentProfileId));
		List<SyncInstrumentDetail> result = [];
		foreach (InstrumentProfile profile in target.InstrumentProfiles)
		{
			if (!previousProfiles.TryGetValue(profile.Id, out InstrumentProfile? old)
				|| old.Name != profile.Name || old.DefaultCapoMode != profile.DefaultCapoMode)
			{
				result.Add(new(profile.Name, null, false));
			}
		}

		foreach (SongInstrumentSetting setting in target.SongInstrumentSettings)
		{
			if (!previous.Remove((setting.SongId, setting.InstrumentProfileId), out SongInstrumentSetting? old)
				|| !AssignmentOptionsEqual(old, setting))
			{
				result.Add(new(profiles[setting.InstrumentProfileId].Name, songs[setting.SongId].Title, false));
			}
			else if (old.Id != setting.Id)
			{
				changedIds?.Add(setting);
			}
		}

		if (baseline is not null)
		{
			if (previous.Count > 0)
			{
				Dictionary<Guid, Song> previousSongs = baseline.Songs.ToDictionary(item => item.Id);
				foreach (SongInstrumentSetting removed in previous.Values)
				{
					result.Add(new(previousProfiles[removed.InstrumentProfileId].Name, previousSongs[removed.SongId].Title, true));
				}
			}

			foreach (InstrumentProfile removed in baseline.InstrumentProfiles.Where(profile => !profiles.ContainsKey(profile.Id)))
			{
				result.Add(new(removed.Name, null, true));
			}
		}

		if (changedSetlists.Count > 0)
		{
			AddEntryInstrumentChanges(target, baseline, songs, profiles, previousProfiles, changedSetlists, result);
		}

		return result.AsReadOnly();
	}

	private static ReadOnlyCollection<SyncInstrumentDetail> DescribeConsolidatedAssignments(
		List<SongInstrumentSetting> changedIds, ChordDatabase target, ChordDatabase local, ChordDatabase cloud, Dictionary<Guid, Song> songs)
	{
		var localAssignments = local.SongInstrumentSettings.ToDictionary(setting => (setting.SongId, setting.InstrumentProfileId));
		var cloudAssignments = cloud.SongInstrumentSettings.ToDictionary(setting => (setting.SongId, setting.InstrumentProfileId));
		var profiles = target.InstrumentProfiles.ToDictionary(profile => profile.Id);
		List<SyncInstrumentDetail> result = [];
		foreach (SongInstrumentSetting setting in changedIds.DistinctBy(candidate => candidate.Id))
		{
			var pair = (setting.SongId, setting.InstrumentProfileId);
			if (localAssignments.TryGetValue(pair, out SongInstrumentSetting? left)
				&& cloudAssignments.TryGetValue(pair, out SongInstrumentSetting? right) && left.Id != right.Id && AssignmentOptionsEqual(left, right))
			{
				result.Add(new(profiles[setting.InstrumentProfileId].Name, songs[setting.SongId].Title, false));
			}
		}

		return result.AsReadOnly();
	}

	private static void AddEntryInstrumentChanges(
		ChordDatabase target,
		ChordDatabase? baseline,
		Dictionary<Guid, Song> songs,
		Dictionary<Guid, InstrumentProfile> profiles,
		Dictionary<Guid, InstrumentProfile> previousProfiles,
		IReadOnlyList<SyncSetlistDetail> changedSetlists,
		List<SyncInstrumentDetail> result)
	{
		HashSet<Guid> changed = [.. changedSetlists.Select(item => item.Id)];
		Dictionary<Guid, Setlist> previous = (baseline?.Setlists ?? []).ToDictionary(list => list.Id);
		foreach (Setlist list in target.Setlists.Where(item => changed.Contains(item.Id)))
		{
			Dictionary<Guid, Guid?> oldChoices = (previous.GetValueOrDefault(list.Id)?.Entries ?? [])
				.ToDictionary(entry => entry.Id, entry => entry.InstrumentProfileId);
			foreach (SetlistEntry entry in list.Entries)
			{
				Guid? old = oldChoices.GetValueOrDefault(entry.Id);
				if (old != entry.InstrumentProfileId)
				{
					bool removed = !entry.InstrumentProfileId.HasValue;
					InstrumentProfile profile = entry.InstrumentProfileId is Guid id ? profiles[id] : previousProfiles[old!.Value];
					result.Add(new(profile.Name, songs[entry.SongId].Title, removed) { SetlistName = list.Name });
				}
			}
		}
	}

	#endregion
}
