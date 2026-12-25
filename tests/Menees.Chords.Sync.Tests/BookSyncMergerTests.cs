#region Using Directives

using System.Diagnostics;
using System.Text.Json;
using Menees.Chords.Db;

#endregion

namespace Menees.Chords.Sync.Tests;

[TestClass]
public sealed class BookSyncMergerTests
{
	#region Private Data

	private static readonly DateTimeOffset Now = new(2026, 9, 18, 12, 0, 0, TimeSpan.Zero);
	private static readonly Guid Device = Guid.NewGuid();

	#endregion

	#region Public Properties

	public TestContext TestContext { get; set; } = null!;

	#endregion

	#region Public Methods

	[TestMethod]
	public void IndependentEditsCombineWithoutMutatingInputs()
	{
		ChordDatabase local = CreateBook();
		ChordDatabase cloud = Copy(local);
		BookMergeBase baseline = BookSyncMerger.CreateBase(local);
		local.Songs[0].Title = "Local title";
		cloud.Songs[1].Title = "Cloud title";
		string beforeLocal = JsonSerializer.Serialize(local), beforeCloud = JsonSerializer.Serialize(cloud);
		BookMergeResult result = Merge(local, cloud, baseline);
		result.Database.Songs.Single(song => song.Id == local.Songs[0].Id).Title.ShouldBe("Local title");
		result.Database.Songs.Single(song => song.Id == local.Songs[1].Id).Title.ShouldBe("Cloud title");
		result.Conflicts.ShouldBeEmpty();
		JsonSerializer.Serialize(local).ShouldBe(beforeLocal);
		JsonSerializer.Serialize(cloud).ShouldBe(beforeCloud);
		result.Database.Songs[0].Title = "Detached";
		JsonSerializer.Serialize(local).ShouldBe(beforeLocal);
	}

	[TestMethod]
	public void SetlistConflictSelectsTheWholeOrderedCollection()
	{
		ChordDatabase local = CreateBook();
		local.Setlists.Add(new()
		{
			Id = Guid.NewGuid(),
			Name = "Show",
			Entries = [.. local.Songs.Select(song => new SetlistEntry { Id = Guid.NewGuid(), SongId = song.Id })],
		});
		ChordDatabase cloud = Copy(local);
		BookMergeBase baseline = BookSyncMerger.CreateBase(local);
		local.Setlists[0].Entries.Reverse();
		local.Setlists[0].Revision.ModifiedUtc = Now.AddMinutes(-10);
		cloud.Setlists[0].Entries.RemoveAt(1);
		cloud.Setlists[0].Revision.ModifiedUtc = Now;
		BookMergeResult result = Merge(local, cloud, baseline);
		result.Database.Setlists[0].Entries.Select(entry => entry.Id).ShouldBe(cloud.Setlists[0].Entries.Select(entry => entry.Id));
		result.Conflicts.Single().Unit.ShouldBe(SyncConflictUnit.WholeOrderedSetlist);
		result.Conflicts.Single().Winner.ShouldBe(SyncSide.Cloud);
	}

	[TestMethod]
	public void AmbiguousClocksChooseTheSameEntityWhenSidesAreReversed()
	{
		ChordDatabase local = CreateBook(), cloud = Copy(local);
		BookMergeBase baseline = BookSyncMerger.CreateBase(local);
		local.Songs[0].Title = "Left";
		cloud.Songs[0].Title = "Right";
		local.Songs[0].Revision.ModifiedUtc = Now.AddDays(10);
		cloud.Songs[0].Revision.ModifiedUtc = Now;
		Merge(local, cloud, baseline).Database.Songs.Select(song => song.Title)
			.ShouldBe(Merge(cloud, local, baseline).Database.Songs.Select(song => song.Title));
	}

	[TestMethod]
	public void DivergentContentPreservesLoserAsArchivedRecoveryWithStableIdentity()
	{
		ChordDatabase local = CreateBook(), cloud = Copy(local);
		BookMergeBase baseline = BookSyncMerger.CreateBase(local);
		local.SongFiles[0].ContentHash = new string('A', 64);
		cloud.SongFiles[0].ContentHash = new string('B', 64);
		local.SongFiles[0].Revision.ModifiedUtc = Now;
		cloud.SongFiles[0].Revision.ModifiedUtc = Now.AddMinutes(-10);
		BookMergeResult result = Merge(local, cloud, baseline);
		SongFile recovery = result.Database.SongFiles.Single(file => file.IsArchived);
		recovery.ContentHash.ShouldBe(cloud.SongFiles[0].ContentHash);
		recovery.SongId.ShouldBe(local.Songs[0].Id);
		recovery.RecoveryVersion!.WinningFileId.ShouldBe(local.SongFiles[0].Id);
		result.Recoveries.Single().Side.ShouldBe(SyncSide.Cloud);
		result.Database.SongFiles.Single(file => !file.IsArchived).Id.ShouldBe(local.SongFiles[0].Id);
		Merge(cloud, local, baseline).Database.SongFiles.Single(file => file.IsArchived).Id.ShouldBe(recovery.Id);
		DatabaseValidation.Validate(result.Database).ShouldBeEmpty();
	}

	[TestMethod]
	public void UnilateralContentChangeDoesNotCreateARecoveryOfTheUnchangedBase()
	{
		ChordDatabase local = CreateBook(), cloud = Copy(local);
		BookMergeBase baseline = BookSyncMerger.CreateBase(local);
		cloud.SongFiles[0].ContentHash = new string('C', 64);
		BookMergeResult result = Merge(local, cloud, baseline);
		result.Recoveries.ShouldBeEmpty();
		result.Database.SongFiles.Single().ContentHash.ShouldBe(cloud.SongFiles[0].ContentHash);
	}

	[TestMethod]
	[DataRow(SyncDirection.UpdateCloud, SyncSide.Local)]
	[DataRow(SyncDirection.UpdateThisDevice, SyncSide.Cloud)]
	public void DirectionalReplacementPreservesDivergentContentAndReportsMetadata(SyncDirection direction, SyncSide winner)
	{
		ChordDatabase local = CreateBook(), cloud = Copy(local);
		BookMergeBase baseline = BookSyncMerger.CreateBase(local);
		local.SongFiles[0].ContentHash = new string('A', 64);
		cloud.SongFiles[0].ContentHash = new string('B', 64);
		local.Songs[0].Title = "Left";
		cloud.Songs[0].Title = "Right";
		BookMergeResult result = BookSyncMerger.Merge(local, cloud, baseline, direction, Device, Now);
		result.Conflicts.Count.ShouldBe(2);
		result.Conflicts.All(conflict => conflict.Winner == winner).ShouldBeTrue();
		result.Recoveries.Count.ShouldBe(1);
	}

	[TestMethod]
	public void TombstoneRemovesAnUnchangedEntityAndIsRetained()
	{
		ChordDatabase local = CreateBook(), cloud = Copy(local);
		BookMergeBase baseline = BookSyncMerger.CreateBase(local);
		DeleteSheet(cloud);
		BookMergeResult result = Merge(local, cloud, baseline);
		result.Database.SongFiles.ShouldBeEmpty();
		result.Database.Tombstones.Count.ShouldBe(1);
	}

	[TestMethod]
	public void DeletionCannotSilentlyDiscardAnEditOrAnUnknownBase()
	{
		ChordDatabase local = CreateBook(), cloud = Copy(local);
		BookMergeBase baseline = BookSyncMerger.CreateBase(local);
		DeleteSheet(cloud);
		local.SongFiles[0].ContentHash = new string('E', 64);
		Should.Throw<SyncMergeException>(() => Merge(local, cloud, baseline)).Details.Single().ShouldContain("Sheet “One.txt” · Song “One”");
		Should.Throw<SyncMergeException>(() => Merge(local, cloud, null));
	}

	[TestMethod]
	public void DisappearanceWithoutATombstoneAndCrossBookBasesAreRejected()
	{
		ChordDatabase local = CreateBook(), cloud = Copy(local);
		BookMergeBase baseline = BookSyncMerger.CreateBase(local);
		cloud.SongFiles.Clear();
		Should.Throw<SyncMergeException>(() => Merge(local, cloud, baseline));
		baseline.BookId = Guid.NewGuid();
		Should.Throw<SyncMergeException>(() => Merge(local, cloud, baseline));
	}

	[TestMethod]
	public void IdenticalAssignmentsConsolidateInEitherDirectionAndAnUnchangedReplicaCanCatchUp()
	{
		ChordDatabase local = CreateBook();
		Guid profile = Guid.NewGuid();
		local.InstrumentProfiles.Add(new() { Id = profile, Name = "Bass Guitar" });
		ChordDatabase cloud = Copy(local);
		BookMergeBase baseline = BookSyncMerger.CreateBase(local);
		local.SongInstrumentSettings.Add(new() { Id = Guid.NewGuid(), SongId = local.Songs[0].Id, InstrumentProfileId = profile, CapoFret = 2 });
		cloud.SongInstrumentSettings.Add(new() { Id = Guid.NewGuid(), SongId = cloud.Songs[0].Id, InstrumentProfileId = profile, CapoFret = 2 });
		string beforeLocal = DatabaseJson.Serialize(local), beforeCloud = DatabaseJson.Serialize(cloud);
		Guid[] ids = [.. local.SongInstrumentSettings.Concat(cloud.SongInstrumentSettings).Select(setting => setting.Id).Order()];

		BookMergeResult merged = Merge(local, cloud, baseline);
		merged.Database.SongInstrumentSettings.Single().Id.ShouldBe(ids[0]);
		merged.Database.Tombstones.Single().EntityId.ShouldBe(ids[1]);
		merged.Conflicts.ShouldBeEmpty();
		Merge(cloud, local, baseline).Database.SongInstrumentSettings.Single().Id.ShouldBe(ids[0]);
		DatabaseJson.Serialize(local).ShouldBe(beforeLocal);
		DatabaseJson.Serialize(cloud).ShouldBe(beforeCloud);

		ChordDatabase stale = local.SongInstrumentSettings.Single().Id == ids[1] ? local : cloud;
		BookMergeBase staleBase = BookSyncMerger.CreateBase(stale);
		merged.Database.SongInstrumentSettings.Single().CapoFret = 3;
		BookMergeResult caughtUp = Merge(stale, merged.Database, staleBase);
		caughtUp.Database.SongInstrumentSettings.Single().CapoFret.ShouldBe(3);
		caughtUp.Database.Tombstones.Single().EntityId.ShouldBe(ids[1]);
		caughtUp.Conflicts.ShouldBeEmpty();

		stale.SongInstrumentSettings.Single().CapoFret = 4;
		BookMergeResult keptEdit = Merge(stale, merged.Database, staleBase);
		keptEdit.Database.SongInstrumentSettings.Single().Id.ShouldBe(ids[0]);
		keptEdit.Database.SongInstrumentSettings.Single().CapoFret.ShouldBe(4);
		keptEdit.Conflicts.Single().Resolution.ShouldNotBeNull().ShouldContain("edited assignment");
		keptEdit.Database.Tombstones.Single().EntityId.ShouldBe(ids[1]);
		BookMergeResult keptReplacement = Merge(merged.Database, stale, staleBase);
		keptReplacement.Database.SongInstrumentSettings.Single().CapoFret.ShouldBe(3);
		keptReplacement.Conflicts.Single().Resolution.ShouldNotBeNull().ShouldContain("replacement assignment");
	}

	[TestMethod]
	[DataRow(true)]
	[DataRow(false)]
	public void TwoWayKeepsLocalEditOrRemovalAcrossAnAssignmentDeletion(bool localEdited)
	{
		ChordDatabase local = CreateBook();
		Guid profile = Guid.NewGuid(), assignment = Guid.NewGuid(), song = local.Songs[0].Id;
		local.InstrumentProfiles.Add(new() { Id = profile, Name = "Bass Guitar" });
		local.SongInstrumentSettings.Add(new() { Id = assignment, SongId = song, InstrumentProfileId = profile });
		ChordDatabase cloud = Copy(local);
		BookMergeBase baseline = BookSyncMerger.CreateBase(local);
		ChordDatabase editor = localEdited ? local : cloud, remover = localEdited ? cloud : local;
		editor.SongInstrumentSettings.Single().TransposeSemitones = 3;
		remover.SongInstrumentSettings.Clear();
		remover.Tombstones.Add(new() { EntityId = assignment, EntityType = nameof(SongInstrumentSetting) });
		cloud.Songs[1].Title = "Unrelated cloud edit";
		cloud.Songs[1].Revision = RevisionStamp.Initial(Device, Now.AddMinutes(-1));
		local.Songs[1].Revision = RevisionStamp.Initial(Device, Now.AddMinutes(-5));

		BookMergeResult result = Merge(local, cloud, baseline);
		result.Database.Songs.Single(item => item.Id == cloud.Songs[1].Id).Title.ShouldBe("Unrelated cloud edit");
		result.Database.Tombstones.Single().EntityId.ShouldBe(assignment);
		result.Conflicts.Single().Winner.ShouldBe(SyncSide.Local);
		if (localEdited)
		{
			SongInstrumentSetting kept = result.Database.SongInstrumentSettings.Single();
			kept.Id.ShouldNotBe(assignment);
			kept.TransposeSemitones.ShouldBe(3);
			Merge(local, cloud, baseline).Database.SongInstrumentSettings.Single().Id.ShouldBe(kept.Id);
			result.Conflicts.Single().Resolution.ShouldNotBeNull().ShouldContain("edited assignment");
		}
		else
		{
			result.Database.SongInstrumentSettings.ShouldBeEmpty();
			result.Conflicts.Single().Resolution.ShouldNotBeNull().ShouldContain("removal of the assignment");
		}

		BookMergeResult deferred = Merge(local, cloud, null);
		ChordDatabase cloudTarget = deferred.CloudTarget.ShouldNotBeNull();
		deferred.Database.Songs.Single(item => item.Id == cloud.Songs[1].Id).Title.ShouldBe("Unrelated cloud edit");
		cloudTarget.Songs.Single(item => item.Id == cloud.Songs[1].Id).Title.ShouldBe("Unrelated cloud edit");
		ChordDatabase keptSide = localEdited ? deferred.Database : cloudTarget;
		ChordDatabase removedSide = localEdited ? cloudTarget : deferred.Database;
		keptSide.SongInstrumentSettings.Single().Id.ShouldBe(assignment);
		keptSide.SongInstrumentSettings.Single().TransposeSemitones.ShouldBe(3);
		keptSide.Tombstones.ShouldBeEmpty();
		removedSide.SongInstrumentSettings.ShouldBeEmpty();
		removedSide.Tombstones.Single().EntityId.ShouldBe(assignment);
		SyncConflict skipped = deferred.Conflicts.Single(conflict => conflict.Winner == SyncSide.Neither);
		skipped.EntityId.ShouldBe($"SongInstrumentSetting:{assignment:D}");
		skipped.Discarded.ShouldBe(SyncSide.Neither);
		Should.Throw<SyncMergeException>(() => BookSyncMerger.Merge(local, cloud, baseline, SyncDirection.UpdateCloud, Device, Now));
	}

	[TestMethod]
	public void DeferredAssignmentCannotBeRetainedWithItsPreferredSheetDeleted()
	{
		ChordDatabase local = CreateBook();
		Guid profile = Guid.NewGuid(), assignment = Guid.NewGuid();
		local.InstrumentProfiles.Add(new() { Id = profile, Name = "Bass Guitar" });
		BookMergeBase baseline = BookSyncMerger.CreateBase(local);
		ChordDatabase cloud = Copy(local);
		local.SongInstrumentSettings.Add(new()
		{
			Id = assignment, SongId = local.Songs[0].Id, InstrumentProfileId = profile, PreferredSongFileId = local.SongFiles.Single().Id,
		});
		cloud.Tombstones.Add(new() { EntityId = assignment, EntityType = nameof(SongInstrumentSetting) });
		DeleteSheet(cloud);

		SyncMergeException error = Should.Throw<SyncMergeException>(() => Merge(local, cloud, baseline));
		error.Details.ShouldContain(detail => detail.Contains("Bass Guitar", StringComparison.Ordinal)
			&& detail.Contains("One", StringComparison.Ordinal));
	}

	[TestMethod]
	public void TwoWayKeepsLocalConcurrentAssignmentEditsAndTakesUnilateralCloudUpdates()
	{
		ChordDatabase local = CreateBook();
		Guid profile = Guid.NewGuid();
		local.InstrumentProfiles.Add(new() { Id = profile, Name = "Bass Guitar" });
		local.SongInstrumentSettings =
		[
			.. local.Songs.Select(song => new SongInstrumentSetting
			{
				Id = Guid.NewGuid(), SongId = song.Id, InstrumentProfileId = profile,
			}),
		];
		ChordDatabase cloud = Copy(local);
		BookMergeBase baseline = BookSyncMerger.CreateBase(local);
		local.SongInstrumentSettings[0].TransposeSemitones = 3;
		local.SongInstrumentSettings[0].Revision.ModifiedUtc = Now.AddMinutes(-15);
		cloud.SongInstrumentSettings[0].TransposeSemitones = 5;
		cloud.SongInstrumentSettings[0].Revision.ModifiedUtc = Now;
		cloud.SongInstrumentSettings[1].TransposeSemitones = 7;

		BookMergeResult result = Merge(local, cloud, baseline);
		result.Database.SongInstrumentSettings.Single(setting => setting.SongId == local.Songs[0].Id).TransposeSemitones.ShouldBe(3);
		result.Database.SongInstrumentSettings.Single(setting => setting.SongId == local.Songs[1].Id).TransposeSemitones.ShouldBe(7);
		result.Conflicts.Single().Winner.ShouldBe(SyncSide.Local);
	}

	[TestMethod]
	public void SetlistReferenceNamesTheEntryAndTheDeletedSong()
	{
		ChordDatabase local = CreateBook(), cloud = Copy(local);
		BookMergeBase baseline = BookSyncMerger.CreateBase(local);
		Song deleted = cloud.Songs[1];
		cloud.Songs.RemoveAt(1);
		cloud.Tombstones.Add(new() { EntityType = nameof(Song), EntityId = deleted.Id });
		local.Setlists.Add(new() { Id = Guid.NewGuid(), Name = "Rehearsal", Entries = [new() { Id = Guid.NewGuid(), SongId = deleted.Id }] });

		SyncMergeException error = Should.Throw<SyncMergeException>(() => Merge(local, cloud, baseline));
		error.Details.Single().ShouldContain("Setlist “Rehearsal” · Entry 1 · Song “Two”");
	}

	[TestMethod]
	public void DeviceObservationsAndRevisionOnlyChangesDoNotCreateConflicts()
	{
		ChordDatabase local = CreateBook(), cloud = Copy(local);
		BookMergeBase baseline = BookSyncMerger.CreateBase(local);
		cloud.SongFiles[0].ObservedWriteUtc = Now;
		cloud.SongFiles[0].ObservedLength = 200;
		cloud.SongFiles[0].ContentRevision++;
		cloud.SongFiles[0].AnalysisVersion++;
		cloud.SongFiles[0].Revision.ModifiedUtc = Now;
		BookSyncMerger.CreateBase(cloud).Entities.ShouldBe(baseline.Entities);
		Merge(local, cloud, baseline).Conflicts.ShouldBeEmpty();
	}

	[TestMethod]
	public void HexadecimalHashCasingDoesNotCauseAContentConflict()
	{
		ChordDatabase local = CreateBook();
		local.SongFiles[0].ContentHash = new string('a', 64);
		ChordDatabase cloud = Copy(local);
		BookMergeBase baseline = BookSyncMerger.CreateBase(local);
		cloud.SongFiles[0].ContentHash = cloud.SongFiles[0].ContentHash.ToUpperInvariant();
		BookMergeResult result = Merge(local, cloud, baseline);
		result.Conflicts.ShouldBeEmpty();
		result.Recoveries.ShouldBeEmpty();
	}

	[TestMethod]
	public void LargeCatalogComparisonDoesNotRequireAssetAccess()
	{
		ChordDatabase local = CreateBook();
		for (int index = 0; index < 10000; index++)
		{
			local.Songs.Add(new() { Id = Guid.NewGuid(), Title = "Song " + index });
		}

		ChordDatabase cloud = Copy(local);
		BookMergeBase baseline = BookSyncMerger.CreateBase(local);
		cloud.Songs[^1].Title = "Updated";
		Stopwatch timer = Stopwatch.StartNew();
		BookMergeResult result = Merge(local, cloud, baseline);
		this.TestContext.WriteLine($"Compared {local.Songs.Count:N0} songs in {timer.ElapsedMilliseconds:N0} ms without an asset store.");
		result.Database.Songs.Single(song => song.Id == cloud.Songs[^1].Id).Title.ShouldBe("Updated");
		result.Conflicts.ShouldBeEmpty();
	}

	#endregion

	#region Private Methods

	private static BookMergeResult Merge(ChordDatabase local, ChordDatabase cloud, BookMergeBase? baseline)
		=> BookSyncMerger.Merge(local, cloud, baseline, SyncDirection.TwoWay, Device, Now);

	private static ChordDatabase Copy(ChordDatabase value)
		=> JsonSerializer.Deserialize<ChordDatabase>(JsonSerializer.Serialize(value))!;

	private static ChordDatabase CreateBook()
	{
		ChordDatabase result = ChordDatabase.Create("Test", Device, Now);
		result.SchemaVersion = ChordDatabase.LegacySchemaVersion;
		result.Songs = [new() { Id = Guid.NewGuid(), Title = "One" }, new() { Id = Guid.NewGuid(), Title = "Two" }];
		Guid id = Guid.NewGuid();
		result.SongFiles.Add(new()
		{
			Id = id,
			SongId = result.Songs[0].Id,
			RelativePath = PortableManagedFileName.Create("One", id, ".txt"),
			ContentHash = new string('0', 64),
			MediaKind = MediaKind.Text,
		});
		return result;
	}

	private static void DeleteSheet(ChordDatabase database)
	{
		database.Tombstones.Add(new() { EntityId = database.SongFiles[0].Id, EntityType = nameof(SongFile) });
		database.SongFiles.Clear();
	}

	#endregion
}
