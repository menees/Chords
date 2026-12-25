#region Using Directives

using System.IO;
using System.Security.Cryptography;
using System.Text;
using Menees.Chords.Db;

#endregion

namespace Menees.Chords.Sync;

/// <summary>Pure, provider-neutral, whole-entity comparison. Does not read assets or mutate either input.</summary>
public sealed class BookSyncMerger
{
	#region Private Data

	private const string KeptAssignmentEdit = "kept this device’s edited assignment after a deletion on the other replica.";
	private static readonly TimeSpan ClockSkewTolerance = TimeSpan.FromMinutes(2);
	private static readonly TimeSpan FutureTolerance = TimeSpan.FromMinutes(5);
	private readonly BookMergeBase baseline;
	private readonly SyncDirection direction;
	private readonly DateTimeOffset now;
	private readonly Guid deviceId;
	private readonly List<SyncConflict> conflicts = [];
	private readonly List<SyncRecoverySource> recoveries = [];
	private readonly Dictionary<string, Tombstone> tombstones = [with(StringComparer.Ordinal)];
	private readonly List<SongFile> recoveryFiles = [];
	private List<(object Entity, string Reason)>? blockers;
	private HashSet<Guid>? deferredAssignments;

	#endregion

	#region Constructors

	private BookSyncMerger(BookMergeBase baseline, SyncDirection direction, Guid deviceId, DateTimeOffset now)
	{
		this.baseline = baseline;
		this.direction = direction;
		this.deviceId = deviceId;
		this.now = now;
	}

	#endregion

	#region Public Methods

	public static BookMergeResult Merge(
		ChordDatabase local, ChordDatabase cloud, BookMergeBase? baseline, SyncDirection direction, Guid deviceId, DateTimeOffset now)
	{
		ArgumentNullException.ThrowIfNull(local);
		ArgumentNullException.ThrowIfNull(cloud);
		if (!Enum.IsDefined(direction) || deviceId == Guid.Empty)
		{
			throw new ArgumentException("Choose a valid sync direction and device identity.");
		}

		DatabaseValidation.ThrowIfInvalid(local);
		DatabaseValidation.ThrowIfInvalid(cloud);
		if (local.Id != cloud.Id || (baseline is not null && baseline.BookId != local.Id))
		{
			throw new SyncMergeException("The local book, cloud book and merge base must have the same book identity.");
		}

		if (local.SchemaVersion != cloud.SchemaVersion
			&& (direction == SyncDirection.TwoWay
				|| (direction == SyncDirection.UpdateCloud ? local.SchemaVersion : cloud.SchemaVersion) != ChordDatabase.CurrentSchemaVersion))
		{
			throw new SyncMergeException("The books use different chart formats. Choose the direction that copies the converted book.");
		}

		BookSyncMerger merger = new(baseline ?? new() { BookId = local.Id }, direction, deviceId, now);
		return merger.MergeCore(local, cloud);
	}

	public static BookMergeBase CreateBase(ChordDatabase database)
	{
		ArgumentNullException.ThrowIfNull(database);
		BookMergeBase result = new() { BookId = database.Id };
		void Add<T>(IEnumerable<T> values, Func<T, Guid> id)
		{
			foreach (T value in values)
			{
				result.Entities.Add(Key<T>(id(value)), SyncEntityFingerprint.Create(value));
			}
		}

		Add(database.Songs, value => value.Id);
		Add(database.SongFiles, value => value.Id);
		Add(database.Setlists, value => value.Id);
		Add(database.InstrumentProfiles, value => value.Id);
		Add(database.SongInstrumentSettings, value => value.Id);
		Add(database.CustomTabs, value => value.Id);
		result.Entities[Key<BookSettings>(database.Id)] = SyncEntityFingerprint.Create(database.BookSettings);
		result.Entities[Key<BookName>(database.Id)] = SyncEntityFingerprint.Create(new BookName(database.Name, database.Revision));
		result.FileHashes = database.SongFiles.ToDictionary(file => file.Id, file => file.ContentHash.ToLowerInvariant());
		return result;
	}

	#endregion

	#region Private Methods

	private static string Key<T>(Guid id) => typeof(T).Name + ":" + id.ToString("D");

	private static IReadOnlyList<SongFile> WithoutRetired(List<SongFile> files, Dictionary<Guid, SongFile> retired)
		=> retired.Count == 0 ? files : files.Where(file => !retired.ContainsKey(file.Id)).ToArray();

	private static ChordDatabase WithDeferredAssignments(ChordDatabase merged, ChordDatabase source, HashSet<Guid> deferred) => new()
	{
		SchemaVersion = merged.SchemaVersion,
		Id = merged.Id,
		Name = merged.Name,
		Revision = merged.Revision,
		BookSettings = merged.BookSettings,
		Songs = merged.Songs,
		SongFiles = merged.SongFiles,
		Setlists = merged.Setlists,
		InstrumentProfiles = merged.InstrumentProfiles,
		CustomTabs = merged.CustomTabs,
		SongInstrumentSettings =
		[
			.. merged.SongInstrumentSettings.Concat(source.SongInstrumentSettings
				.Where(item => deferred.Contains(item.Id)).Select(SyncEntityFingerprint.Clone)).OrderBy(item => item.Id),
		],
		Tombstones =
		[
			.. merged.Tombstones.Concat(source.Tombstones
				.Where(item => item.EntityType == nameof(SongInstrumentSetting) && deferred.Contains(item.EntityId))
				.Select(SyncEntityFingerprint.Clone)).OrderBy(item => item.EntityType, StringComparer.Ordinal).ThenBy(item => item.EntityId),
		],
	};

	private static void ValidateTarget(ChordDatabase merged, ChordDatabase local, ChordDatabase cloud)
	{
		IReadOnlyList<ValidationProblem> problems = DatabaseValidation.Validate(merged);
		if (problems.Count > 0)
		{
			SyncFailureDetails details = new(merged, local, cloud);
			throw new SyncMergeException("The books could not be combined safely. See the report for the affected items.")
			{
				Details = [.. problems.Select(problem => details.Explain(merged, problem))],
			};
		}
	}

	private BookMergeResult MergeCore(ChordDatabase local, ChordDatabase cloud)
	{
		foreach (Tombstone deletion in local.Tombstones.Concat(cloud.Tombstones))
		{
			string key = deletion.EntityType + ":" + deletion.EntityId.ToString("D");
			if (!this.tombstones.TryGetValue(key, out Tombstone? existing) || deletion.Revision.ModifiedUtc > existing.Revision.ModifiedUtc)
			{
				this.tombstones[key] = SyncEntityFingerprint.Clone(deletion);
			}
		}

		SongFile[] automaticCopies = [.. local.SongFiles.Concat(cloud.SongFiles).Where(LegacyPreviousSaves.IsAutomaticCopy)];
		Dictionary<Guid, SongFile> retired = [];
		if (automaticCopies.Length > 0)
		{
			// A copy explicitly restored by a peer is an ordinary sheet and follows normal conflict rules.
			HashSet<Guid> retained =
			[
				.. local.SongFiles.Concat(cloud.SongFiles)
					.Where(file => !LegacyPreviousSaves.IsAutomaticCopy(file)).Select(file => file.Id),
			];
			foreach (SongFile file in automaticCopies.OrderByDescending(file => file.Revision.Revision))
			{
				if (!retained.Contains(file.Id))
				{
					retired.TryAdd(file.Id, file);
				}
			}
		}

		ChordDatabase merged = new()
		{
			SchemaVersion = Math.Max(local.SchemaVersion, cloud.SchemaVersion),
			Id = local.Id,
			Name = this.Select(
				Key<BookName>(local.Id),
				new BookName(local.Name, local.Revision),
				new BookName(cloud.Name, cloud.Revision),
				value => value.Revision).Name,
			BookSettings = this.Select(Key<BookSettings>(local.Id), local.BookSettings, cloud.BookSettings, value => value.Revision),
			Songs = this.MergeEntities(local.Songs, cloud.Songs, value => value.Id, value => value.Revision),
			SongFiles = this.MergeEntities(
				WithoutRetired(local.SongFiles, retired), WithoutRetired(cloud.SongFiles, retired), value => value.Id, value => value.Revision),
			Setlists = this.MergeEntities(local.Setlists, cloud.Setlists, value => value.Id, value => value.Revision),
			InstrumentProfiles = this.MergeEntities(local.InstrumentProfiles, cloud.InstrumentProfiles, value => value.Id, value => value.Revision),
			SongInstrumentSettings = this.MergeInstrumentAssignments(local, cloud),
			CustomTabs = this.MergeEntities(local.CustomTabs, cloud.CustomTabs, value => value.Id, value => value.Revision),
			Tombstones = [.. this.tombstones.OrderBy(pair => pair.Key, StringComparer.Ordinal).Select(pair => pair.Value)],
			Revision = new()
			{
				Revision = checked(Math.Max(local.Revision.Revision, cloud.Revision.Revision) + 1),
				DeviceId = this.deviceId,
				ModifiedUtc = this.now,
			},
		};
		if (this.blockers is { } blockers)
		{
			SyncFailureDetails details = new(merged, local, cloud);
			throw new SyncMergeException("Sync stopped while comparing the books. See the report for the affected items.")
			{
				Details = [.. blockers.Select(item => $"{details.Describe(item.Entity)} — {item.Reason}").Distinct(StringComparer.Ordinal)],
			};
		}

		HashSet<Guid> fileIds = [.. merged.SongFiles.Select(file => file.Id)];
		foreach (SongFile recovery in this.recoveryFiles)
		{
			if (fileIds.Add(recovery.Id))
			{
				merged.SongFiles.Add(recovery);
			}
		}

		LegacyPreviousSaves.Retire(merged, retired, this.deviceId, this.now);
		ChordDatabase? cloudTarget = null;
		if (this.deferredAssignments is { } deferred)
		{
			merged.Tombstones.RemoveAll(item => item.EntityType == nameof(SongInstrumentSetting) && deferred.Contains(item.EntityId));
			cloudTarget = WithDeferredAssignments(merged, cloud, deferred);
			merged = WithDeferredAssignments(merged, local, deferred);
			ValidateTarget(cloudTarget, local, cloud);
		}

		ValidateTarget(merged, local, cloud);
		return new(merged, this.conflicts, this.recoveries) { CloudTarget = cloudTarget };
	}

	private List<SongInstrumentSetting> MergeInstrumentAssignments(ChordDatabase localBook, ChordDatabase cloudBook)
	{
		List<SongInstrumentSetting> local = localBook.SongInstrumentSettings, cloud = cloudBook.SongInstrumentSettings;
		HashSet<Guid>? consolidatedIds = null;
		List<SongInstrumentSetting> consolidated = [];
		if (this.direction == SyncDirection.TwoWay && local.Count > 0 && cloud.Count > 0)
		{
			var cloudAssignments = cloud.ToDictionary(setting => (setting.SongId, setting.InstrumentProfileId));
			HashSet<Guid>? localIds = null, cloudIds = null;
			foreach (SongInstrumentSetting left in local)
			{
				if (cloudAssignments.TryGetValue((left.SongId, left.InstrumentProfileId), out SongInstrumentSetting? right) && right.Id != left.Id)
				{
					localIds ??= [.. local.Select(setting => setting.Id)];
					cloudIds ??= [.. cloud.Select(setting => setting.Id)];

					// An ID used for a different pair still needs ordinary identity and reference checks.
					if (!localIds.Contains(right.Id) && !cloudIds.Contains(left.Id)
						&& this.ConsolidateAssignment(left, right) is SongInstrumentSetting winner)
					{
						consolidated.Add(SyncEntityFingerprint.Clone(winner));
						(consolidatedIds ??= []).Add(left.Id);
						consolidatedIds.Add(right.Id);
					}
				}
			}
		}

		if (this.direction == SyncDirection.TwoWay && this.tombstones.Count > 0)
		{
			consolidatedIds = this.ResolveAssignmentDeletions(localBook, cloudBook, consolidated, consolidatedIds);
		}

		List<SongInstrumentSetting> merged = this.MergeEntities(local, cloud, setting => setting.Id, setting => setting.Revision, consolidatedIds);
		if (consolidated.Count > 0)
		{
			merged.AddRange(consolidated);
			merged.Sort((left, right) => left.Id.CompareTo(right.Id));
		}

		return merged;
	}

	private SongInstrumentSetting? ConsolidateAssignment(SongInstrumentSetting local, SongInstrumentSetting cloud)
	{
		string localKey = Key<SongInstrumentSetting>(local.Id), cloudKey = Key<SongInstrumentSetting>(cloud.Id);
		bool localRetired = this.tombstones.ContainsKey(localKey), cloudRetired = this.tombstones.ContainsKey(cloudKey);
		bool sameOptions = BookSyncChanges.AssignmentOptionsEqual(local, cloud);
		SongInstrumentSetting? winner = null;
		if (!localRetired && !cloudRetired)
		{
			bool keepLocal = !sameOptions || local.Id.CompareTo(cloud.Id) < 0;
			winner = keepLocal ? local : cloud;
			SongInstrumentSetting loser = keepLocal ? cloud : local;
			this.tombstones.Add(keepLocal ? cloudKey : localKey, new()
			{
				EntityType = nameof(SongInstrumentSetting),
				EntityId = loser.Id,
				Revision = new() { Revision = checked(loser.Revision.Revision + 1), ModifiedUtc = this.now, DeviceId = this.deviceId },
			});
			if (!sameOptions)
			{
				this.conflicts.Add(new(localKey, SyncConflictUnit.WholeEntity, SyncSide.Local, SyncSide.Cloud));
			}
		}
		else if (localRetired != cloudRetired)
		{
			// Keep the active identity when a returning replica still uses the retired ID.
			SongInstrumentSetting retired = localRetired ? local : cloud;
			SongInstrumentSetting active = localRetired ? cloud : local;
			if (sameOptions)
			{
				winner = active;
			}
			else if (this.baseline.Entities.TryGetValue(localRetired ? localKey : cloudKey, out string? prior))
			{
				winner = active;
				if (SyncEntityFingerprint.Create(retired) != prior)
				{
					if (localRetired)
					{
						winner = this.KeepAssignmentEdit(local, active.Id, Math.Max(local.Revision.Revision, active.Revision.Revision));
					}

					this.ReportAssignmentDeletion(winner.Id, localRetired ? KeptAssignmentEdit : "kept this device’s replacement assignment.");
				}
			}
		}

		return winner;
	}

	private HashSet<Guid>? ResolveAssignmentDeletions(
		ChordDatabase local, ChordDatabase cloud, List<SongInstrumentSetting> resolved, HashSet<Guid>? handled)
	{
		HashSet<Guid> localDeletions = [.. local.Tombstones.Where(item => item.EntityType == nameof(SongInstrumentSetting)).Select(item => item.EntityId)];
		HashSet<Guid> cloudDeletions = [.. cloud.Tombstones.Where(item => item.EntityType == nameof(SongInstrumentSetting)).Select(item => item.EntityId)];
		HashSet<Guid>? occupied = null;

		void ResolveEdits(ChordDatabase edited, ChordDatabase other, HashSet<Guid> deletedHere, HashSet<Guid> deletedThere, bool keepEdit)
		{
			var otherPairs = other.SongInstrumentSettings.Select(setting => (setting.SongId, setting.InstrumentProfileId)).ToHashSet();
			var otherIds = other.SongInstrumentSettings.Select(setting => setting.Id).ToHashSet();
			foreach (SongInstrumentSetting setting in edited.SongInstrumentSettings)
			{
				string key = Key<SongInstrumentSetting>(setting.Id);
				if (deletedThere.Contains(setting.Id) && !deletedHere.Contains(setting.Id) && handled?.Contains(setting.Id) != true
					&& !otherIds.Contains(setting.Id) && !otherPairs.Contains((setting.SongId, setting.InstrumentProfileId)))
				{
					if (!this.baseline.Entities.TryGetValue(key, out string? prior))
					{
						(handled ??= []).Add(setting.Id);
						(this.deferredAssignments ??= []).Add(setting.Id);
						this.conflicts.Add(new(key, SyncConflictUnit.WholeEntity, SyncSide.Neither, SyncSide.Neither)
						{
							Resolution = "skipped this assignment. One copy has it and the other removed it, with no prior sync record for the assignment.",
						});
						continue;
					}

					if (SyncEntityFingerprint.Create(setting) == prior)
					{
						continue;
					}

					(handled ??= []).Add(setting.Id);
					Guid reportedId = setting.Id;
					if (keepEdit)
					{
						occupied ??= local.SongInstrumentSettings.Concat(cloud.SongInstrumentSettings).Select(item => item.Id).ToHashSet();
						reportedId = this.GetReplacementAssignmentId(setting.Id, occupied);
						resolved.Add(this.KeepAssignmentEdit(setting, reportedId, setting.Revision.Revision));
					}

					this.ReportAssignmentDeletion(reportedId, keepEdit ? KeptAssignmentEdit : "kept this device’s removal of the assignment.");
				}
			}
		}

		if (cloudDeletions.Count > 0)
		{
			ResolveEdits(local, cloud, localDeletions, cloudDeletions, keepEdit: true);
		}

		if (localDeletions.Count > 0)
		{
			ResolveEdits(cloud, local, cloudDeletions, localDeletions, keepEdit: false);
		}

		return handled;
	}

	private Guid GetReplacementAssignmentId(Guid retiredId, HashSet<Guid> occupied)
	{
		// A new current identity keeps the original deletion effective on older replicas.
		const int GuidByteCount = 16;
		int attempt = 0;
		Guid id;
		do
		{
			string key = FormattableString.Invariant($"instrument-assignment:{retiredId:D}:{attempt++}");
			byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(key));
			id = new(hash.AsSpan(0, GuidByteCount));
		}
		while (this.tombstones.ContainsKey(Key<SongInstrumentSetting>(id)) || !occupied.Add(id));

		return id;
	}

	private SongInstrumentSetting KeepAssignmentEdit(SongInstrumentSetting edited, Guid currentId, long revision)
	{
		SongInstrumentSetting result = SyncEntityFingerprint.Clone(edited);
		result.Id = currentId;
		result.Revision = new() { Revision = checked(revision + 1), ModifiedUtc = this.now, DeviceId = this.deviceId };
		return result;
	}

	private void ReportAssignmentDeletion(Guid settingId, string resolution)
		=> this.conflicts.Add(new(Key<SongInstrumentSetting>(settingId), SyncConflictUnit.WholeEntity, SyncSide.Local, SyncSide.Cloud)
		{
			Resolution = resolution,
		});

	private List<T> MergeEntities<T>(
		IReadOnlyList<T> local, IReadOnlyList<T> cloud, Func<T, Guid> id, Func<T, RevisionStamp> stamp, HashSet<Guid>? consolidatedIds = null)
		where T : class
	{
		Dictionary<Guid, T> left = local.ToDictionary(id);
		Dictionary<Guid, T> right = cloud.ToDictionary(id);
		List<T> result = [];
		foreach (Guid identity in left.Keys.Union(right.Keys).Order())
		{
			if (consolidatedIds?.Contains(identity) == true)
			{
				continue;
			}

			string key = Key<T>(identity);
			left.TryGetValue(identity, out T? localValue);
			right.TryGetValue(identity, out T? cloudValue);
			if (this.tombstones.ContainsKey(key))
			{
				foreach (T value in new[] { localValue, cloudValue }.OfType<T>())
				{
					if (!this.baseline.Entities.TryGetValue(key, out string? prior) || SyncEntityFingerprint.Create(value) != prior)
					{
						(this.blockers ??= []).Add((value, "Deleted on one replica and edited on the other. Resolve the deletion before syncing."));
					}
				}
			}
			else if (localValue is not null && cloudValue is not null)
			{
				if (localValue is SongFile localFile && cloudValue is SongFile cloudFile
					&& LegacyPreviousSaves.IsAutomaticCopy(localFile) != LegacyPreviousSaves.IsAutomaticCopy(cloudFile))
				{
					result.Add(SyncEntityFingerprint.Clone(LegacyPreviousSaves.IsAutomaticCopy(localFile) ? cloudValue : localValue));
				}
				else
				{
					result.Add(this.Select(key, localValue, cloudValue, stamp));
				}
			}
			else
			{
				T value = localValue ?? cloudValue!;
				bool keep = this.direction == SyncDirection.TwoWay
					|| (this.direction == SyncDirection.UpdateCloud ? localValue is not null : cloudValue is not null);
				if (this.baseline.Entities.ContainsKey(key))
				{
					(this.blockers ??= []).Add((value, "Missing from one replica without a deletion record. Reconcile the book before syncing."));
				}
				else if (keep)
				{
					result.Add(SyncEntityFingerprint.Clone(value));
				}
				else
				{
					(this.blockers ??= []).Add((value, "This sync direction would discard this addition. Use Two-Way to keep both books’ additions."));
				}
			}
		}

		return result;
	}

	private T Select<T>(string key, T local, T cloud, Func<T, RevisionStamp> stamp)
	{
		string left = SyncEntityFingerprint.Create(local), right = SyncEntityFingerprint.Create(cloud);
		this.baseline.Entities.TryGetValue(key, out string? prior);
		bool localChanged = left != prior, cloudChanged = right != prior;
		SyncSide winner = this.direction switch
		{
			SyncDirection.UpdateThisDevice => SyncSide.Cloud,
			SyncDirection.UpdateCloud => SyncSide.Local,
			_ => left == right || !cloudChanged
				? SyncSide.Local
				: !localChanged
					? SyncSide.Cloud
					: local is SongInstrumentSetting ? SyncSide.Local : this.Choose(stamp(local), stamp(cloud), left, right),
		};
		if (left != right && ((localChanged && cloudChanged) || this.direction != SyncDirection.TwoWay))
		{
			SyncConflictUnit unit = local switch
			{
				Setlist => SyncConflictUnit.WholeOrderedSetlist,
				SongFile => SyncConflictUnit.WholeFile,
				_ => SyncConflictUnit.WholeEntity,
			};
			this.conflicts.Add(new(key, unit, winner, winner == SyncSide.Local ? SyncSide.Cloud : SyncSide.Local));
		}

		if (local is SongFile localFile && cloud is SongFile cloudFile
			&& !StringComparer.OrdinalIgnoreCase.Equals(localFile.ContentHash, cloudFile.ContentHash))
		{
			SongFile loser = winner == SyncSide.Local ? cloudFile : localFile;
			if (!this.baseline.FileHashes.TryGetValue(loser.Id, out string? oldHash) || !StringComparer.OrdinalIgnoreCase.Equals(oldHash, loser.ContentHash))
			{
				this.Preserve(loser, winner == SyncSide.Local ? localFile : cloudFile, winner == SyncSide.Local ? SyncSide.Cloud : SyncSide.Local);
			}
		}

		return SyncEntityFingerprint.Clone(winner == SyncSide.Local ? local : cloud);
	}

	private SyncSide Choose(RevisionStamp local, RevisionStamp cloud, string left, string right)
	{
		bool plausible = local.ModifiedUtc > DateTimeOffset.UnixEpoch && cloud.ModifiedUtc > DateTimeOffset.UnixEpoch
			&& local.ModifiedUtc <= this.now + FutureTolerance && cloud.ModifiedUtc <= this.now + FutureTolerance;
		SyncSide result = plausible && (local.ModifiedUtc - cloud.ModifiedUtc).Duration() > ClockSkewTolerance
			? (local.ModifiedUtc > cloud.ModifiedUtc ? SyncSide.Local : SyncSide.Cloud)
			: (StringComparer.Ordinal.Compare(left, right) >= 0 ? SyncSide.Local : SyncSide.Cloud);
		return result;
	}

	private void Preserve(SongFile loser, SongFile winner, SyncSide side)
	{
		const int GuidByteCount = 16;
		byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes($"{loser.Id:D}:{winner.ContentHash.ToLowerInvariant()}:{loser.ContentHash.ToLowerInvariant()}"));
		Guid id = new(hash.AsSpan(0, GuidByteCount));
		SongFile recovery = SyncEntityFingerprint.Clone(loser);
		recovery.Id = id;
		recovery.RelativePath = PortableManagedFileName.Create(
			RecoveryVersionProvenance.FileNamePrefix + Path.GetFileNameWithoutExtension(BookSyncChanges.SheetName(loser)),
			id,
			Path.GetExtension(loser.RelativePath));
		recovery.IsArchived = true;
		recovery.DisplayPriority = int.MaxValue;
		recovery.RecoveryVersion = new() { OriginalConflictingFileId = loser.Id, WinningFileId = winner.Id, RecoveredFromSyncUtc = this.now };
		recovery.Revision = RevisionStamp.Initial(this.deviceId, this.now);
		this.recoveryFiles.Add(recovery);
		this.recoveries.Add(new(id, loser.Id, side, loser.ContentHash));
	}

	#endregion

	#region Private Types

	private sealed record BookName(string Name, RevisionStamp Revision);

	#endregion
}
