#region Using Directives

using System.Collections.ObjectModel;
using Menees.Chords.Db;

#endregion

namespace Menees.Chords.Sync;

/// <summary>A detached comparison used by explicit sync and exceptional confirmation workflows.</summary>
public sealed class BookSyncPreview
{
	#region Constructors

	internal BookSyncPreview(
		SyncTransferDocument document,
		bool resumed,
		string? canonicalLocal = null,
		string? canonicalCloud = null,
		bool upgradeLocal = false,
		bool upgradeCloud = false)
	{
		this.Document = document;
		this.IsResuming = resumed;
		ChordDatabase target = document.GetTargetDatabase();
		ChordDatabase local = document.GetLocalDatabase();
		ChordDatabase? cloud = document.GetCloudDatabase();
		this.SongCount = target.Songs.Count;
		this.Changes = new(document, target, local, cloud);
		HashSet<Guid> targetSongs = [.. target.Songs.Select(song => song.Id)];
		this.LocalRemovedSongCount = local.Songs.Count(song => !targetSongs.Contains(song.Id));
		this.CloudRemovedSongCount = document.Direction == SyncDirection.UpdateThisDevice
			? 0
			: cloud?.Songs.Count(song => !targetSongs.Contains(song.Id)) ?? 0;
		HashSet<Guid> targetFiles = [.. target.SongFiles.Select(file => file.Id)];
		this.LocalRemovedSheetCount = local.SongFiles.Count(file => !targetFiles.Contains(file.Id));
		this.CloudRemovedSheetCount = document.Direction == SyncDirection.UpdateThisDevice
			? 0
			: cloud?.SongFiles.Count(file => !targetFiles.Contains(file.Id)) ?? 0;
		this.ConflictDescriptions = document.Conflicts.Count == 0
			? Array.Empty<string>()
			: DescribeConflicts(document.Conflicts, target, local, cloud);
		bool localChanged = document.TargetJson != document.LocalJson
			&& document.TargetJson != (canonicalLocal ??= DatabaseJson.Serialize(local));
		bool cloudChanged = cloud is null || (document.Direction != SyncDirection.UpdateThisDevice
			&& document.CloudCommitJson != document.CloudJson
			&& document.CloudCommitJson != (document.CloudJson == document.LocalJson
				? canonicalLocal ?? DatabaseJson.Serialize(local)
				: canonicalCloud ?? DatabaseJson.Serialize(cloud)));
		this.HasChanges = resumed || upgradeLocal || localChanged || cloudChanged
			|| (upgradeCloud && document.Direction != SyncDirection.UpdateThisDevice) || document.Assets.Any(asset => asset.Stage || asset.Upload);
	}

	#endregion

	#region Properties

	public CloudReplicaIdentity Target => this.Document.Target!;

	public SyncDirection Direction => this.Document.Direction;

	public Guid RecoveryEpoch => this.Document.RecoveryEpoch;

	public bool IsInitialPublication => this.Document.CloudCatalog is null;

	public bool IsResuming { get; }

	/// <summary>Includes metadata-only changes and pending completion, not just asset transfer counts.</summary>
	public bool HasChanges { get; }

	public int UploadCount => this.Document.Assets.Count(asset => asset.Upload);

	public int DownloadCount => this.Document.Assets.Count(asset => asset.SourceItem is not null && asset.Stage);

	public long EstimatedBytes => this.Document.Assets.Where(asset => asset.Stage).Sum(asset => asset.Length);

	public IReadOnlyList<SyncConflict> Conflicts => this.Document.Conflicts.AsReadOnly();

	/// <summary>Gets the number of conflicts left for both replicas to retain.</summary>
	public int DeferredConflictCount => this.Document.Conflicts.Count(conflict => conflict.Winner == SyncSide.Neither);

	public int RecoveryCount => this.Document.RecoveryCount;

	public int SongCount { get; }

	public BookSyncChanges Changes { get; }

	public int LocalRemovedSongCount { get; }

	public int CloudRemovedSongCount { get; }

	public int LocalRemovedSheetCount { get; }

	public int CloudRemovedSheetCount { get; }

	public IReadOnlyList<string> ConflictDescriptions { get; }

	internal SyncTransferDocument Document { get; }

	#endregion

	#region Private Methods

	private static ReadOnlyCollection<string> DescribeConflicts(
		IReadOnlyList<SyncConflict> conflicts, ChordDatabase target, ChordDatabase local, ChordDatabase? cloud)
	{
		Dictionary<string, string> names = [with(StringComparer.Ordinal)];
		foreach (ChordDatabase database in new[] { target, local, cloud }.OfType<ChordDatabase>())
		{
			Dictionary<Guid, string> songs = database.Songs.ToDictionary(song => song.Id, song => song.Title);
			foreach (Song song in database.Songs)
			{
				names.TryAdd("Song:" + song.Id, "Song: " + song.Title);
			}

			foreach (SongFile file in database.SongFiles)
			{
				names.TryAdd("SongFile:" + file.Id, "Sheet: " + songs[file.SongId]);
			}

			foreach (Setlist setlist in database.Setlists)
			{
				names.TryAdd("Setlist:" + setlist.Id, "Setlist: " + setlist.Name);
			}

			Dictionary<Guid, InstrumentProfile> instruments = database.InstrumentProfiles.ToDictionary(profile => profile.Id);
			foreach (SongInstrumentSetting setting in database.SongInstrumentSettings)
			{
				names.TryAdd("SongInstrumentSetting:" + setting.Id, $"Song “{songs[setting.SongId]}” · {instruments[setting.InstrumentProfileId].Name}");
			}

			names.TryAdd("BookName:" + database.Id, "Book name");
			names.TryAdd("BookSettings:" + database.Id, "Book settings");
		}

		return Array.AsReadOnly(conflicts.Select(conflict =>
		{
			string name = names.GetValueOrDefault(conflict.EntityId, "Book item");
			string winner = conflict.Winner == SyncSide.Local ? "this device" : "OneDrive";
			return name + " — " + (conflict.Resolution ?? $"use {winner}.");
		}).ToArray());
	}

	#endregion
}
