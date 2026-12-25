#region Using Directives

using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Menees.Chords.Db;

#endregion

namespace Menees.Chords.Sync.Tests;

[TestClass]
public sealed class BookSyncCoordinatorTests
{
	#region Private Data

	private static readonly JsonSerializerOptions VerboseCatalogOptions = new()
	{
		PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
		WriteIndented = true,
		Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
	};

	private readonly string root = Path.Combine(Path.GetTempPath(), "ChordCoordinator-" + Guid.NewGuid().ToString("N"));
	private readonly Guid deviceA = Guid.NewGuid();
	private readonly Guid deviceB = Guid.NewGuid();
	private readonly FaultingCloudReplica cloud = new();
	private FileSystemBookStore storeA = null!;
	private FileSystemBookStore storeB = null!;
	private BookLocation bookA = null!;
	private BookLocation bookB = null!;

	#endregion

	#region Public Properties

	public TestContext TestContext { get; set; } = null!;

	#endregion

	#region Public Methods

	public async Task InitializeAsync(CancellationToken token)
	{
		this.storeA = new(Path.Combine(this.root, "a"));
		this.storeB = new(Path.Combine(this.root, "b"));
		this.bookA = await this.storeA.CreateBookAsync("Disposable", this.deviceA, token);
		using MemoryStream source = new(Encoding.UTF8.GetBytes("{title: Original}\r\n[C]Original bytes\r\n"));
		await BookImportService.ImportAsync(this.storeA, this.bookA, "song.cho", source, this.deviceA, token);
		await this.cloud.AuthenticateAsync(token);
	}

	[TestCleanup]
	public void Cleanup()
	{
		this.storeA?.Dispose();
		this.storeB?.Dispose();
		if (Directory.Exists(this.root))
		{
			Directory.Delete(this.root, recursive: true);
		}
	}

	[TestMethod]
	public async Task LockedSyncMigratesOldNamesThenOverwritesTheStableNameAndPurgesSupersededAssets()
	{
		CancellationToken token = this.TestContext.CancellationToken;
		await this.InitializeAsync(token);
		await this.SyncAsync(this.storeA, this.bookA, this.deviceA);
		SongFile old = (await this.ReadAsync(this.storeA, this.bookA)).SongFiles.Single();
		string clean = PortableManagedFileName.WithoutLegacySyncToken(old.RelativePath, old.Id);
		clean.ShouldNotBe(old.RelativePath);
		await this.cloud.SeedAsync("README.md", new MemoryStream([1, 2, 3]), token);
		string older = PortableManagedFileName.Create("Older 0123456789abcdef", old.Id, ".cho");
		await this.cloud.SeedAsync(older, new MemoryStream([4, 5, 6]), token);
		(await LegacySheetNames.CleanAsync(this.storeA, this.bookA, token)).ShouldBe(1);

		RecordingSyncProgress progress = new();
		(await this.SyncLockedAsync(this.storeA, this.bookA, this.deviceA, progress: progress)).UploadedSheets.ShouldBe(1);
		BookSyncProgress[] cleanup = [.. progress.Values.Where(value => value.Message.StartsWith("Removing obsolete cloud sheets:", StringComparison.Ordinal))];
		cleanup.Select(value => value.CompletedSheets).ShouldBe([0, 1, 2]);
		cleanup.ShouldAllBe(value => value.TotalSheets == 2 && value.Phase == BookSyncPhase.CleaningCloud);
		string[] messages = [.. progress.Values.Select(value => value.Message)];
		int saving = Array.IndexOf(messages, "Saving the cloud book…");
		saving.ShouldBeGreaterThanOrEqualTo(0);
		progress.Values[saving].Phase.ShouldBe(BookSyncPhase.SavingCloud);
		progress.Values.FindIndex(value => value.Phase == BookSyncPhase.SavingState)
			.ShouldBeGreaterThan(Array.IndexOf(messages, cleanup[^1].Message));
		saving.ShouldBeLessThan(Array.IndexOf(messages, cleanup[0].Message));
		CloudBookSnapshot migrated = (await CloudBookReader.ReadAsync(this.cloud, token))!;
		migrated.Database.SongFiles.Single().RelativePath.ShouldBe(clean);
		migrated.FolderItems.ContainsKey(old.RelativePath).ShouldBeFalse();
		migrated.FolderItems.ContainsKey("README.md").ShouldBeTrue();
		await this.EditAsync(this.storeA, this.bookA, this.deviceA, "new stable bytes");
		(await this.SyncLockedAsync(this.storeA, this.bookA, this.deviceA)).UploadedSheets.ShouldBe(1);
		CloudBookSnapshot updated = (await CloudBookReader.ReadAsync(this.cloud, token))!;
		updated.ManagedItems[old.Id].Id.ShouldBe(migrated.ManagedItems[old.Id].Id);
		updated.Database.SongFiles.Single().RelativePath.ShouldBe(clean);
		updated.FolderItems.Keys.ShouldBe(["database.json", clean, "README.md"], ignoreOrder: true);
	}

	[TestMethod]
	[DataRow(false)]
	[DataRow(true)]
	public async Task InterruptedOverwriteCanResumeOrBeReconciledByAStaleLockTakeover(bool takeOver)
	{
		CancellationToken token = this.TestContext.CancellationToken;
		await this.InitializeAsync(token);
		using MemoryStream extra = new("{title: Second}\n[C]Second original"u8.ToArray());
		await BookImportService.ImportAsync(this.storeA, this.bookA, "second.cho", extra, this.deviceA, token);
		await this.SyncLockedAsync(this.storeA, this.bookA, this.deviceA);
		this.bookB = await this.DownloadAsync();
		CloudBookSnapshot before = (await CloudBookReader.ReadAsync(this.cloud, token))!;
		SongFile[] originals = [.. before.Database.SongFiles.OrderBy(file => file.Id)];
		SongFile file = originals[0];
		await this.EditAsync(this.storeA, this.bookA, this.deviceA, "partially uploaded", file.Id);
		await this.EditAsync(this.storeA, this.bookA, this.deviceA, "not yet uploaded", originals[1].Id);
		string catalog = before.DatabaseJson;
		this.cloud.AfterMutation = operation =>
		{
			if (operation == "Replace:" + file.RelativePath)
			{
				throw new IOException("Lost overwrite response.");
			}
		};

		await Should.ThrowAsync<IOException>(() => this.SyncLockedAsync(this.storeA, this.bookA, this.deviceA));
		this.cloud.AfterMutation = null;
		(await this.cloud.ReadCatalogAsync(token)).ShouldBe(catalog);
		CloudBookLockedException locked = await Should.ThrowAsync<CloudBookLockedException>(
			() => this.SyncLockedAsync(this.storeB, this.bookB, this.deviceB, takeOver: true));
		locked.CanTakeOver.ShouldBeFalse();

		if (takeOver)
		{
			await this.AgeCloudLockAsync(token);

			await this.SyncLockedAsync(this.storeB, this.bookB, this.deviceB, takeOver: true);
			(await this.TextAsync(this.storeB, this.bookB, file.Id)).ShouldBe("partially uploaded");
			(await this.ReadAsync(this.storeB, this.bookB)).SongFiles.Single(sheet => sheet.Id == originals[1].Id).ContentHash
				.ShouldBe(originals[1].ContentHash);
			await this.SyncLockedAsync(this.storeA, this.bookA, this.deviceA);
		}
		else
		{
			await this.SyncLockedAsync(this.storeA, this.bookA, this.deviceA);
		}

		CloudBookSnapshot after = (await CloudBookReader.ReadAsync(this.cloud, token))!;
		after.Database.SongFiles.Single(sheet => sheet.Id == file.Id).ContentHash
			.ShouldBe(SongFileAnalyzer.Hash("partially uploaded"u8));
		after.Database.SongFiles.Count.ShouldBe(2);
		after.Database.SongFiles.Single(sheet => sheet.Id == originals[1].Id).ContentHash.ShouldBe(SongFileAnalyzer.Hash("not yet uploaded"u8));
		this.cloud.Mutations.Count(operation => operation == "Replace:" + file.RelativePath).ShouldBe(1);
		after.FolderItems.Keys.ShouldNotContain("chordbook-sync-lock.json");
		after.FolderItems.Keys.ShouldNotContain("chordbook-sync-intent.json");
	}

	[TestMethod]
	public async Task TakeoverFinishesSupersededFilenameCleanupAfterCatalogWasPublished()
	{
		CancellationToken token = this.TestContext.CancellationToken;
		await this.InitializeAsync(token);
		await this.SyncAsync(this.storeA, this.bookA, this.deviceA);
		this.bookB = await this.DownloadAsync();
		SongFile old = (await this.ReadAsync(this.storeA, this.bookA)).SongFiles.Single();
		await LegacySheetNames.CleanAsync(this.storeA, this.bookA, token);
		this.cloud.AfterMutation = operation =>
		{
			if (operation == "Replace:database.json")
			{
				throw new IOException("Lost catalog response.");
			}
		};

		await Should.ThrowAsync<IOException>(() => this.SyncLockedAsync(this.storeA, this.bookA, this.deviceA));
		this.cloud.AfterMutation = null;
		CloudBookSnapshot interrupted = (await CloudBookReader.ReadAsync(this.cloud, token))!;
		interrupted.FolderItems.ContainsKey(old.RelativePath).ShouldBeTrue();
		interrupted.Database.SongFiles.Single().RelativePath.ShouldNotBe(old.RelativePath);

		await this.AgeCloudLockAsync(token);
		RecordingSyncProgress progress = new();
		await this.SyncLockedAsync(this.storeB, this.bookB, this.deviceB, takeOver: true, progress: progress);
		progress.Values.Where(value => value.Message.StartsWith("Removing obsolete cloud sheets:", StringComparison.Ordinal))
			.Select(value => value.CompletedSheets).ShouldBe([0, 1]);
		CloudBookSnapshot finished = (await CloudBookReader.ReadAsync(this.cloud, token))!;
		finished.FolderItems.ContainsKey(old.RelativePath).ShouldBeFalse();
		finished.FolderItems.ContainsKey("chordbook-sync-intent.json").ShouldBeFalse();
		finished.Database.SongFiles.Single().RelativePath.ShouldBe(interrupted.Database.SongFiles.Single().RelativePath);
	}

	[TestMethod]
	[DataRow(false, 1, 12)]
	[DataRow(false, 4, 12)]
	[DataRow(true, 4, 12)]
	[DataRow(false, 4, 531)]
	public async Task TransfersOverlapWithinLimitAndCommitLast(bool download, int concurrency, int addedSheets)
	{
		CancellationToken token = this.TestContext.CancellationToken;
		await this.InitializeAsync(token);
		await this.SyncAsync(this.storeA, this.bookA, this.deviceA);
		this.bookB = await this.DownloadAsync();
		for (int index = 0; index < addedSheets; index++)
		{
			using MemoryStream source = new(Encoding.UTF8.GetBytes($"[G]Sheet {index}"));
			await BookImportService.ImportAsync(this.storeA, this.bookA, $"sheet{index}.cho", source, this.deviceA, token);
		}

		if (download)
		{
			await this.SyncAsync(this.storeA, this.bookA, this.deviceA);
		}

		FileSystemBookStore store = download ? this.storeB : this.storeA;
		BookLocation book = download ? this.bookB : this.bookA;
		Guid device = download ? this.deviceB : this.deviceA;
		ChordDatabase database = await this.ReadAsync(store, book);
		using ConcurrentTransferReplica replica = new(this.cloud);
		TaskCompletionSource ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
		TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
		int entered = 0;
		replica.BeforeTransfer = async (_, cancellation) =>
		{
			if (Interlocked.Increment(ref entered) == concurrency)
			{
				ready.TrySetResult();
			}

			await release.Task.WaitAsync(cancellation);
		};
		using ReplicaStateLease lease = this.States(device).Acquire(new(database.Id, device, replica.Identity));
		BookSyncPreview review = await BookSyncCoordinator.PrepareAsync(
			store, book, replica, lease, download ? SyncDirection.UpdateThisDevice : SyncDirection.TwoWay, Guid.Empty, token);
		RecordingSyncProgress progress = new();
		System.Diagnostics.Stopwatch elapsed = System.Diagnostics.Stopwatch.StartNew();
		Task<BookSyncResult> execution = BookSyncCoordinator.ExecuteWithProgressAsync(
			store, book, replica, lease, review, progress, concurrency, token);
		try
		{
			await ready.Task.WaitAsync(TimeSpan.FromSeconds(10), token);
			replica.Active.ShouldBe(concurrency);
		}
		finally
		{
			release.TrySetResult();
		}

		BookSyncResult result = await execution;
		this.TestContext.WriteLine($"{addedSheets} sheets, concurrency {concurrency}, download {download}: {elapsed.ElapsedMilliseconds} ms.");
		replica.MaximumActive.ShouldBe(concurrency);
		replica.Active.ShouldBe(0);
		(download ? result.DownloadedSheets : result.UploadedSheets).ShouldBe(addedSheets);
		string phase = download ? "Preparing changed sheets:" : "Uploading:";
		progress.Values.Where(value => value.Message.StartsWith(phase, StringComparison.Ordinal))
			.Select(value => value.CompletedSheets).ShouldBe(Enumerable.Range(0, addedSheets + 1).Select(value => (int?)value));
		ChordDatabase actual = await this.ReadAsync(store, book);
		actual.SongFiles.Count.ShouldBe(addedSheets + 1);
		foreach (SongFile file in actual.SongFiles)
		{
			(await this.TextAsync(store, book, file.Id)).ShouldNotBeEmpty();
		}
	}

	[TestMethod]
	public async Task ParallelLostUploadResponseResumesWithoutDuplicates()
	{
		CancellationToken token = this.TestContext.CancellationToken;
		await this.InitializeAsync(token);
		const int ExtraSheets = 7;
		const int Concurrency = 4;
		for (int index = 0; index < ExtraSheets; index++)
		{
			using MemoryStream source = new(Encoding.UTF8.GetBytes($"[C]Resume {index}"));
			await BookImportService.ImportAsync(this.storeA, this.bookA, $"resume{index}.cho", source, this.deviceA, token);
		}

		ChordDatabase database = await this.ReadAsync(this.storeA, this.bookA);
		using ConcurrentTransferReplica replica = new(this.cloud);
		using ReplicaStateLease lease = this.States(this.deviceA).Acquire(new(database.Id, this.deviceA, replica.Identity));
		BookSyncPreview review = await BookSyncCoordinator.PrepareAsync(
			this.storeA, this.bookA, replica, lease, SyncDirection.TwoWay, Guid.Empty, token);
		int mutations = 0;
		this.cloud.AfterMutation = _ =>
		{
			if (Interlocked.Increment(ref mutations) == 1)
			{
				throw new OperationCanceledException();
			}
		};
		await Should.ThrowAsync<OperationCanceledException>(() => BookSyncCoordinator.ExecuteAsync(
			this.storeA, this.bookA, replica, lease, review, null, Concurrency, token));
		replica.Active.ShouldBe(0);
		this.cloud.Mutations.ShouldNotContain("Create:database.json");
		this.cloud.AfterMutation = null;
		review = await BookSyncCoordinator.PrepareAsync(
			this.storeA, this.bookA, replica, lease, SyncDirection.TwoWay, Guid.Empty, token);
		review.IsResuming.ShouldBeTrue();
		await BookSyncCoordinator.ExecuteAsync(this.storeA, this.bookA, replica, lease, review, null, Concurrency, token);
		this.cloud.Mutations.Count(action => action.StartsWith("Create:", StringComparison.Ordinal)).ShouldBe(ExtraSheets + 2);
		this.cloud.Mutations.Distinct().Count().ShouldBe(this.cloud.Mutations.Count);
		(await this.storeA.ReadDatabaseJsonAsync(this.bookA, token)).ShouldBe(await this.cloud.ReadCatalogAsync(token));
		Directory.EnumerateFiles(this.root, "transfer.json", SearchOption.AllDirectories).ShouldBeEmpty();
	}

	[TestMethod]
	public async Task StructuredProgressCountsSuccessfulSheetsAndResumeWithoutDoubleCounting()
	{
		CancellationToken token = this.TestContext.CancellationToken;
		await this.InitializeAsync(token);
		using MemoryStream source = new(Encoding.UTF8.GetBytes("{title: Second}\n[G]Second"));
		await BookImportService.ImportAsync(this.storeA, this.bookA, "second.cho", source, this.deviceA, token);
		ChordDatabase database = await this.ReadAsync(this.storeA, this.bookA);
		ReplicaStateStore states = new(Path.Combine(this.root, "states"));
		using ReplicaStateLease lease = states.Acquire(new(database.Id, this.deviceA, this.cloud.Identity));
		BookSyncPreview review = await BookSyncCoordinator.PrepareAsync(
			this.storeA, this.bookA, this.cloud, lease, SyncDirection.TwoWay, Guid.Empty, token);
		RecordingSyncProgress progress = new();
		this.cloud.AfterMutation = action =>
		{
			if (action.StartsWith("Create:", StringComparison.Ordinal) && action != "Create:database.json")
			{
				throw new OperationCanceledException();
			}
		};
		await Should.ThrowAsync<OperationCanceledException>(() => BookSyncCoordinator.ExecuteWithProgressAsync(
			this.storeA, this.bookA, this.cloud, lease, review, progress, token));
		progress.Values.Where(value => value.Message.StartsWith("Uploading:", StringComparison.Ordinal))
			.Select(value => value.CompletedSheets).ShouldBe((int?[])[0]);
		this.cloud.AfterMutation = null;
		progress.Values.Clear();
		review = await BookSyncCoordinator.PrepareAsync(
			this.storeA, this.bookA, this.cloud, lease, SyncDirection.TwoWay, Guid.Empty, token);
		await BookSyncCoordinator.ExecuteWithProgressAsync(this.storeA, this.bookA, this.cloud, lease, review, progress, token);
		BookSyncProgress[] uploads = [.. progress.Values.Where(value => value.Message.StartsWith("Uploading:", StringComparison.Ordinal))];
		uploads.Select(value => value.CompletedSheets).ShouldBe((int?[])[0, 1, 2]);
		uploads.All(value => value.TotalSheets == 2 && value.Phase == BookSyncPhase.UploadingSheets).ShouldBeTrue();
		this.cloud.Mutations.Count(action => action.StartsWith("Create:", StringComparison.Ordinal)).ShouldBe(3);
		progress.Values.Last().Message.ShouldBe("Sync completed.");
		progress.Values.Clear();
		review = await BookSyncCoordinator.PrepareAsync(
			this.storeA, this.bookA, this.cloud, lease, SyncDirection.TwoWay, Guid.Empty, token);
		await BookSyncCoordinator.ExecuteWithProgressAsync(this.storeA, this.bookA, this.cloud, lease, review, progress, token);
		progress.Values.Any(value => value.TotalSheets is > 0).ShouldBeFalse();
	}

	[TestMethod]
	public async Task FirstPublicationDownloadAndAlternatingEditsConverge()
	{
		await this.InitializeAsync(this.TestContext.CancellationToken);
		await this.SyncAsync(this.storeA, this.bookA, this.deviceA);
		this.bookB = await this.DownloadAsync();
		ChordDatabase a = await this.ReadAsync(this.storeA, this.bookA);
		ChordDatabase b = await this.ReadAsync(this.storeB, this.bookB);
		b.Id.ShouldBe(a.Id);
		(await this.TextAsync(this.storeB, this.bookB, b.SongFiles.Single().Id)).ShouldBe(
			"{title: Original}\r\n[C]Original bytes\r\n");
		await this.EditAsync(this.storeB, this.bookB, this.deviceB, "music room bytes");
		await this.SyncAsync(this.storeB, this.bookB, this.deviceB);
		await this.SyncAsync(this.storeA, this.bookA, this.deviceA);
		(await this.TextAsync(this.storeA, this.bookA, a.SongFiles.Single().Id)).ShouldBe("music room bytes");
		await this.EditAsync(this.storeA, this.bookA, this.deviceA, "office bytes");
		await this.SyncAsync(this.storeA, this.bookA, this.deviceA);
		await this.SyncAsync(this.storeB, this.bookB, this.deviceB);
		(await this.TextAsync(this.storeB, this.bookB, b.SongFiles.Single().Id)).ShouldBe("office bytes");
	}

	[TestMethod]
	public async Task UploadedVersionsUseShortIdsWithoutRenamingUnchangedSheets()
	{
		await this.InitializeAsync(this.TestContext.CancellationToken);
		CancellationToken token = this.TestContext.CancellationToken;
		using MemoryStream source = new(Encoding.UTF8.GetBytes("[G]Second song"));
		await BookImportService.ImportAsync(this.storeA, this.bookA, "second.cho", source, this.deviceA, token);
		await this.SyncAsync(this.storeA, this.bookA, this.deviceA);
		ChordDatabase original = await this.ReadAsync(this.storeA, this.bookA);
		List<string> versions = [];
		foreach (SongFile file in original.SongFiles)
		{
			PortableManagedFileName.TryGetSongFileId(file.RelativePath, out Guid id).ShouldBeTrue();
			id.ShouldBe(file.Id);
			string description = file.RelativePath[..file.RelativePath.LastIndexOf(" [", StringComparison.Ordinal)];
			string version = description[(description.LastIndexOf(' ') + 1)..];
			version.Length.ShouldBe(16);
			version.ShouldAllBe(character => char.IsAsciiHexDigitLower(character));
			versions.Add(version);
		}

		versions.Distinct().Count().ShouldBe(1);
		SongFile changed = original.SongFiles[0];
		SongFile untouched = original.SongFiles[1];
		await this.EditAsync(this.storeA, this.bookA, this.deviceA, "[D]Updated first song", changed.Id);
		await this.SyncAsync(this.storeA, this.bookA, this.deviceA);
		ChordDatabase updated = await this.ReadAsync(this.storeA, this.bookA);
		updated.SongFiles.Single(file => file.Id == changed.Id).RelativePath.ShouldNotBe(changed.RelativePath);
		updated.SongFiles.Single(file => file.Id == untouched.Id).RelativePath.ShouldBe(untouched.RelativePath);
		CloudChangeSet listing = await this.cloud.ListOrGetChangesAsync(null, token);
		listing.Items.ShouldContain(item => item.Name == changed.RelativePath);
		this.bookB = await this.DownloadAsync();
		DatabaseJson.Serialize(await this.ReadAsync(this.storeB, this.bookB)).ShouldBe(DatabaseJson.Serialize(updated));
	}

	[TestMethod]
	public async Task ConcurrentTextEditsRetainBothExactVersions()
	{
		await this.InitializeAsync(this.TestContext.CancellationToken);
		await this.SyncAsync(this.storeA, this.bookA, this.deviceA);
		this.bookB = await this.DownloadAsync();
		await this.EditAsync(this.storeA, this.bookA, this.deviceA, "office concurrent");
		await this.EditAsync(this.storeB, this.bookB, this.deviceB, "music concurrent");
		await this.SyncAsync(this.storeA, this.bookA, this.deviceA);
		BookSyncResult result = await this.SyncAsync(this.storeB, this.bookB, this.deviceB);
		result.RecoveredSheets.ShouldBe(1);
		await this.SyncAsync(this.storeA, this.bookA, this.deviceA);
		foreach ((FileSystemBookStore store, BookLocation location) in new[] { (this.storeA, this.bookA), (this.storeB, this.bookB) })
		{
			ChordDatabase database = await this.ReadAsync(store, location);
			database.SongFiles.Count.ShouldBe(2);
			database.SongFiles.Count(file => file.IsArchived && file.RecoveryVersion is not null).ShouldBe(1);
			List<string> versions = [];
			foreach (SongFile file in database.SongFiles)
			{
				versions.Add(await this.TextAsync(store, location, file.Id));
			}

			versions.ShouldContain("office concurrent");
			versions.ShouldContain("music concurrent");
		}
	}

	[TestMethod]
	public async Task UploadWithLostResponseIsVerifiedInsteadOfDuplicated()
	{
		await this.InitializeAsync(this.TestContext.CancellationToken);
		bool failed = false;
		this.cloud.AfterMutation = action =>
		{
			if (!failed && action.StartsWith("Create:", StringComparison.Ordinal) && action != "Create:database.json")
			{
				failed = true;
				throw new CloudRequestException(503, TimeSpan.Zero);
			}
		};
		await this.SyncAsync(this.storeA, this.bookA, this.deviceA);
		failed.ShouldBeTrue();
		this.cloud.Mutations.Count(action => action.StartsWith("Create:", StringComparison.Ordinal)).ShouldBe(2);
		this.cloud.AssetDownloads.ShouldBe(1);
	}

	[TestMethod]
	public async Task CatalogWithLostResponseIsReconciledWithoutSecondCommit()
	{
		await this.InitializeAsync(this.TestContext.CancellationToken);
		await this.SyncAsync(this.storeA, this.bookA, this.deviceA);
		await this.EditAsync(this.storeA, this.bookA, this.deviceA, "changed");
		bool failed = false;
		this.cloud.AfterMutation = action =>
		{
			if (!failed && action == "Replace:database.json")
			{
				failed = true;
				throw new CloudRequestException(503, TimeSpan.Zero);
			}
		};
		await this.SyncAsync(this.storeA, this.bookA, this.deviceA);
		failed.ShouldBeTrue();
		this.cloud.Mutations.Count(action => action == "Replace:database.json").ShouldBe(1);
	}

	[TestMethod]
	public async Task CancellationAfterCatalogCommitResumesAfterLeaseReopen()
	{
		await this.InitializeAsync(this.TestContext.CancellationToken);
		this.cloud.AfterMutation = action =>
		{
			if (action == "Create:database.json")
			{
				throw new OperationCanceledException();
			}
		};
		await Should.ThrowAsync<OperationCanceledException>(() => this.SyncAsync(this.storeA, this.bookA, this.deviceA));
		int mutations = this.cloud.Mutations.Count;
		this.cloud.AfterMutation = null;
		BookSyncPreview pending = await this.PreviewAsync();
		pending.IsResuming.ShouldBeTrue();
		pending.HasChanges.ShouldBeTrue();
		await this.SyncAsync(this.storeA, this.bookA, this.deviceA);
		this.cloud.Mutations.Count.ShouldBe(mutations);
		(await this.storeA.ReadDatabaseJsonAsync(this.bookA, this.TestContext.CancellationToken))
			.ShouldBe(await this.cloud.ReadCatalogAsync(this.TestContext.CancellationToken));
	}

	[TestMethod]
	public async Task MetadataOnlySyncLeavesLockedLocalSheetAndCloudBytesUntouched()
	{
		await this.InitializeAsync(this.TestContext.CancellationToken);
		await this.SyncAsync(this.storeA, this.bookA, this.deviceA);
		ChordDatabase database = await this.ReadAsync(this.storeA, this.bookA);
		string original = await this.storeA.ReadDatabaseJsonAsync(this.bookA, this.TestContext.CancellationToken);
		database.Songs[0].Title = "Catalog title";
		database.Songs[0].Revision = RevisionStamp.Initial(this.deviceA);
		database.Songs[0].Revision.Revision++;
		await this.storeA.CommitMetadataAsync(this.bookA, original, database, this.TestContext.CancellationToken);
		string assetPath = Path.Combine(this.storeA.GetDirectory(this.bookA), database.SongFiles.Single().RelativePath);
		using FileStream locked = new(assetPath, FileMode.Open, FileAccess.Read, FileShare.None);
		int before = this.cloud.Mutations.Count;
		int downloads = this.cloud.AssetDownloads;
		BookSyncPreview preview = await this.PreviewAsync();
		preview.HasChanges.ShouldBeTrue();
		preview.UploadCount.ShouldBe(0);
		preview.DownloadCount.ShouldBe(0);
		await this.SyncAsync(this.storeA, this.bookA, this.deviceA);
		this.cloud.Mutations.Count.ShouldBe(before + 1);
		this.cloud.AssetDownloads.ShouldBe(downloads);
	}

	[TestMethod]
	public async Task AssignmentConflictsKeepThisDevicesOptionsAndOtherSheetsStillSync()
	{
		CancellationToken token = this.TestContext.CancellationToken;
		await this.InitializeAsync(token);
		string original = await this.storeA.ReadDatabaseJsonAsync(this.bookA, token);
		ChordDatabase database = DatabaseJson.Deserialize(original);
		Guid song = database.Songs.Single().Id, acoustic = Guid.NewGuid(), bass = Guid.NewGuid();
		database.SchemaVersion = ChordDatabase.LegacySchemaVersion;
		database.InstrumentProfiles = [new() { Id = acoustic, Name = "Acoustic Guitar" }, new() { Id = bass, Name = "Bass Guitar" }];
		await this.storeA.CommitMetadataAsync(this.bookA, original, database, token);
		await this.SyncAsync(this.storeA, this.bookA, this.deviceA);
		this.bookB = await this.DownloadAsync();

		async Task<Guid> AddAssignmentsAsync(FileSystemBookStore store, BookLocation book, int transpose)
		{
			string expected = await store.ReadDatabaseJsonAsync(book, token);
			ChordDatabase catalog = DatabaseJson.Deserialize(expected);
			Guid bassAssignment = Guid.NewGuid();
			catalog.SongInstrumentSettings.Add(new() { Id = Guid.NewGuid(), SongId = song, InstrumentProfileId = acoustic });
			catalog.SongInstrumentSettings.Add(new() { Id = bassAssignment, SongId = song, InstrumentProfileId = bass, TransposeSemitones = transpose });
			await store.CommitMetadataAsync(book, expected, catalog, token);
			return bassAssignment;
		}

		Guid localBass = await AddAssignmentsAsync(this.storeA, this.bookA, 3);
		Guid cloudBass = await AddAssignmentsAsync(this.storeB, this.bookB, 5);
		using MemoryStream other = new(Encoding.UTF8.GetBytes("{title: Unrelated addition}\n[G]Other sheet\n"));
		await BookImportService.ImportAsync(this.storeB, this.bookB, "other.cho", other, this.deviceB, token);
		await this.SyncAsync(this.storeB, this.bookB, this.deviceB);

		SongFile existing = (await this.ReadAsync(this.storeA, this.bookA)).SongFiles.Single();
		string assetPath = Path.Combine(this.storeA.GetDirectory(this.bookA), existing.RelativePath);
		using (FileStream held = File.Open(assetPath, FileMode.Open, FileAccess.Read, FileShare.None))
		{
			BookSyncPreview preview = await this.PreviewAsync();
			preview.UploadCount.ShouldBe(0);
			preview.DownloadCount.ShouldBe(1);
			preview.ConflictDescriptions.Single().ShouldContain("Song “Original” · Bass Guitar — use this device.");
			preview.Changes.ConsolidatedAssignments.Single().Instrument.ShouldBe("Acoustic Guitar");
			(await this.SyncAsync(this.storeA, this.bookA, this.deviceA)).DownloadedSheets.ShouldBe(1);
		}

		ChordDatabase synced = await this.ReadAsync(this.storeA, this.bookA);
		synced.Songs.ShouldContain(item => item.Title == "Unrelated addition");
		synced.SongInstrumentSettings.Count.ShouldBe(2);
		synced.SongInstrumentSettings.Single(setting => setting.Id == localBass).TransposeSemitones.ShouldBe(3);
		synced.Tombstones.ShouldContain(deletion => deletion.EntityId == cloudBass && deletion.EntityType == nameof(SongInstrumentSetting));
		(await this.PreviewAsync()).HasChanges.ShouldBeFalse();

		await this.SyncAsync(this.storeB, this.bookB, this.deviceB);
		(await this.storeB.ReadDatabaseJsonAsync(this.bookB, token)).ShouldBe(await this.cloud.ReadCatalogAsync(token));
	}

	[TestMethod]
	[DataRow(false, false)]
	[DataRow(true, false)]
	[DataRow(true, true)]
	public async Task AssignmentDeletionConflictsWithUnrelatedSheetTransfers(bool missingBaseline, bool publishChanges)
	{
		CancellationToken token = this.TestContext.CancellationToken;
		await this.InitializeAsync(token);
		string initial = await this.storeA.ReadDatabaseJsonAsync(this.bookA, token);
		ChordDatabase initialCatalog = DatabaseJson.Deserialize(initial);
		Guid song = initialCatalog.Songs.Single().Id, acoustic = Guid.NewGuid(), bass = Guid.NewGuid();
		Guid acousticAssignment = Guid.NewGuid(), bassAssignment = Guid.NewGuid();
		initialCatalog.SchemaVersion = ChordDatabase.LegacySchemaVersion;
		initialCatalog.InstrumentProfiles = [new() { Id = acoustic, Name = "Acoustic Guitar" }, new() { Id = bass, Name = "Bass Guitar" }];
		initialCatalog.SongInstrumentSettings =
		[
			new() { Id = acousticAssignment, SongId = song, InstrumentProfileId = acoustic },
			new() { Id = bassAssignment, SongId = song, InstrumentProfileId = bass },
		];
		await this.storeA.CommitMetadataAsync(this.bookA, initial, initialCatalog, token);
		await this.SyncAsync(this.storeA, this.bookA, this.deviceA);
		this.bookB = await this.DownloadAsync();

		await this.EditAssignmentsAsync(this.storeA, this.bookA, acousticAssignment, bassAssignment, 3);
		await this.EditAssignmentsAsync(this.storeB, this.bookB, bassAssignment, acousticAssignment, 5);
		using MemoryStream other = new(Encoding.UTF8.GetBytes("{title: Unrelated addition}\n[G]Other sheet\n"));
		await BookImportService.ImportAsync(this.storeB, this.bookB, "other.cho", other, this.deviceB, token);
		await this.SyncAsync(this.storeB, this.bookB, this.deviceB);

		Guid syncingDevice = missingBaseline ? Guid.NewGuid() : this.deviceA;
		string originalCloud = await this.cloud.ReadCatalogAsync(token);
		int mutations = this.cloud.Mutations.Count;
		if (publishChanges)
		{
			using MemoryStream outgoing = new(Encoding.UTF8.GetBytes("{title: Local addition}\n[D]Outgoing\n"));
			await BookImportService.ImportAsync(this.storeA, this.bookA, "outgoing.cho", outgoing, syncingDevice, token);
		}

		BookSyncPreview preview = await this.PreviewAsync(syncingDevice);
		if (missingBaseline)
		{
			preview.DeferredConflictCount.ShouldBe(2);
			preview.ConflictDescriptions.ShouldContain(line => line.Contains("Acoustic Guitar — skipped this assignment", StringComparison.Ordinal));
			preview.ConflictDescriptions.ShouldContain(line => line.Contains("Bass Guitar — skipped this assignment", StringComparison.Ordinal));
			preview.Changes.UploadedInstruments.ShouldBeEmpty();
			preview.Changes.DownloadedInstruments.ShouldBeEmpty();
			preview.DownloadCount.ShouldBe(1);
			preview.UploadCount.ShouldBe(publishChanges ? 1 : 0);
			if (publishChanges)
			{
				this.cloud.AfterMutation = action =>
				{
					if (action == "Replace:database.json")
					{
						throw new OperationCanceledException();
					}
				};
				await Should.ThrowAsync<OperationCanceledException>(() => this.SyncAsync(this.storeA, this.bookA, syncingDevice));
				this.cloud.AfterMutation = null;
				BookSyncPreview pending = await this.PreviewAsync(syncingDevice);
				pending.IsResuming.ShouldBeTrue();
				pending.ConflictDescriptions.ShouldBe(preview.ConflictDescriptions);
				mutations = this.cloud.Mutations.Count;
			}

			(await this.SyncAsync(this.storeA, this.bookA, syncingDevice)).DownloadedSheets.ShouldBe(1);
			this.cloud.Mutations.Count.ShouldBe(mutations);
			ChordDatabase local = await this.ReadAsync(this.storeA, this.bookA);
			local.Songs.ShouldContain(item => item.Title == "Unrelated addition");
			SongFile incoming = local.SongFiles.Single(file => file.SongId == local.Songs.Single(item => item.Title == "Unrelated addition").Id);
			(await this.TextAsync(this.storeA, this.bookA, incoming.Id)).ShouldContain("[G]Other sheet");
			local.SongInstrumentSettings.Single().Id.ShouldBe(bassAssignment);
			local.SongInstrumentSettings.Single().TransposeSemitones.ShouldBe(3);
			local.Tombstones.Single().EntityId.ShouldBe(acousticAssignment);
			string cloudJson = await this.cloud.ReadCatalogAsync(token);
			ChordDatabase cloud = DatabaseJson.Deserialize(cloudJson);
			cloud.SongInstrumentSettings.Single().Id.ShouldBe(acousticAssignment);
			cloud.SongInstrumentSettings.Single().TransposeSemitones.ShouldBe(5);
			cloud.Tombstones.Single().EntityId.ShouldBe(bassAssignment);
			if (publishChanges)
			{
				cloud.Songs.ShouldContain(item => item.Title == "Local addition");
			}
			else
			{
				cloudJson.ShouldBe(originalCloud);
			}

			await this.VerifyDeferredAssignmentRetryAsync(syncingDevice, cloudJson, mutations);
			return;
		}

		preview.ConflictDescriptions.Count.ShouldBe(2);
		preview.ConflictDescriptions.ShouldContain(line => line.Contains("Acoustic Guitar — kept this device’s removal", StringComparison.Ordinal));
		preview.ConflictDescriptions.ShouldContain(line => line.Contains("Bass Guitar — kept this device’s edited assignment", StringComparison.Ordinal));
		preview.Changes.ConsolidatedAssignments.ShouldBeEmpty();
		preview.UploadCount.ShouldBe(0);
		preview.DownloadCount.ShouldBe(1);

		SongFile existing = (await this.ReadAsync(this.storeA, this.bookA)).SongFiles.Single();
		string existingPath = Path.Combine(this.storeA.GetDirectory(this.bookA), existing.RelativePath);
		using (FileStream held = File.Open(existingPath, FileMode.Open, FileAccess.Read, FileShare.None))
		{
			(await this.SyncAsync(this.storeA, this.bookA, this.deviceA)).DownloadedSheets.ShouldBe(1);
		}

		ChordDatabase synced = await this.ReadAsync(this.storeA, this.bookA);
		synced.Songs.ShouldContain(item => item.Title == "Unrelated addition");
		SongInstrumentSetting kept = synced.SongInstrumentSettings.Single();
		kept.InstrumentProfileId.ShouldBe(bass);
		kept.TransposeSemitones.ShouldBe(3);
		kept.Id.ShouldNotBe(bassAssignment);
		synced.Tombstones.Select(deletion => deletion.EntityId).Order().ShouldBe(new[] { acousticAssignment, bassAssignment }.Order());
		(await this.PreviewAsync()).HasChanges.ShouldBeFalse();

		await this.SyncAsync(this.storeB, this.bookB, this.deviceB);
		(await this.storeB.ReadDatabaseJsonAsync(this.bookB, token)).ShouldBe(await this.cloud.ReadCatalogAsync(token));
	}

	[TestMethod]
	public async Task CorruptLocalBytesPreventAllCloudMutation()
	{
		await this.InitializeAsync(this.TestContext.CancellationToken);
		ChordDatabase database = await this.ReadAsync(this.storeA, this.bookA);
		string path = Path.Combine(this.storeA.GetDirectory(this.bookA), database.SongFiles.Single().RelativePath);
		await File.WriteAllTextAsync(path, "corrupt external bytes", this.TestContext.CancellationToken);
		await Should.ThrowAsync<InvalidDataException>(() => this.SyncAsync(this.storeA, this.bookA, this.deviceA));
		this.cloud.Mutations.ShouldBeEmpty();
	}

	[TestMethod]
	public async Task StaleCloudReviewCannotOverwriteConcurrentCatalog()
	{
		await this.InitializeAsync(this.TestContext.CancellationToken);
		CancellationToken token = this.TestContext.CancellationToken;
		await this.SyncAsync(this.storeA, this.bookA, this.deviceA);
		this.bookB = await this.DownloadAsync();
		ChordDatabase a = await this.ReadAsync(this.storeA, this.bookA);
		using ReplicaStateLease lease = this.States(this.deviceA).Acquire(new(a.Id, this.deviceA, this.cloud.Identity));
		BookSyncPreview review = await BookSyncCoordinator.PreviewAsync(this.storeA, this.bookA, this.cloud, lease, SyncDirection.TwoWay, Guid.Empty, token);
		await this.EditAsync(this.storeB, this.bookB, this.deviceB, "concurrent cloud");
		await this.SyncAsync(this.storeB, this.bookB, this.deviceB);
		string cloudJson = await this.cloud.ReadCatalogAsync(token);
		int mutations = this.cloud.Mutations.Count;
		await Should.ThrowAsync<SyncMergeException>(() => BookSyncCoordinator.ExecuteAsync(
			this.storeA, this.bookA, this.cloud, lease, review, cancellationToken: token));
		this.cloud.Mutations.Count.ShouldBe(mutations);
		(await this.cloud.ReadCatalogAsync(token)).ShouldBe(cloudJson);
	}

	[TestMethod]
	public async Task StaleReviewCanBeRetiredAndComparedAgain()
	{
		await this.InitializeAsync(this.TestContext.CancellationToken);
		CancellationToken token = this.TestContext.CancellationToken;
		await this.SyncAsync(this.storeA, this.bookA, this.deviceA);
		this.bookB = await this.DownloadAsync();
		ChordDatabase a = await this.ReadAsync(this.storeA, this.bookA);
		using ReplicaStateLease lease = this.States(this.deviceA).Acquire(new(a.Id, this.deviceA, this.cloud.Identity));
		BookSyncPreview review = await BookSyncCoordinator.PreviewAsync(
			this.storeA, this.bookA, this.cloud, lease, SyncDirection.TwoWay, Guid.Empty, token);
		await this.EditAsync(this.storeB, this.bookB, this.deviceB, "new cloud");
		await this.SyncAsync(this.storeB, this.bookB, this.deviceB);
		await Should.ThrowAsync<SyncMergeException>(() => BookSyncCoordinator.ExecuteAsync(
			this.storeA, this.bookA, this.cloud, lease, review, cancellationToken: token));
		(await BookSyncRecovery.RefreshReviewAsync(this.storeA, this.bookA, this.cloud, lease, token)).ShouldBe(0);
		BookSyncPreview refreshed = await BookSyncCoordinator.PreviewAsync(
			this.storeA, this.bookA, this.cloud, lease, SyncDirection.TwoWay, Guid.Empty, token);
		refreshed.IsResuming.ShouldBeFalse();
		await BookSyncCoordinator.ExecuteAsync(this.storeA, this.bookA, this.cloud, lease, refreshed, cancellationToken: token);
		(await this.TextAsync(this.storeA, this.bookA, a.SongFiles.Single().Id)).ShouldBe("new cloud");
	}

	[TestMethod]
	public async Task RefreshAfterLocalEditPreservesPreviouslyCapturedBytes()
	{
		await this.InitializeAsync(this.TestContext.CancellationToken);
		CancellationToken token = this.TestContext.CancellationToken;
		this.cloud.AfterMutation = action =>
		{
			if (action.StartsWith("Create:", StringComparison.Ordinal))
			{
				throw new OperationCanceledException();
			}
		};
		await Should.ThrowAsync<OperationCanceledException>(() => this.SyncAsync(this.storeA, this.bookA, this.deviceA));
		this.cloud.AfterMutation = null;
		await this.EditAsync(this.storeA, this.bookA, this.deviceA, "new local after interruption");
		ChordDatabase a = await this.ReadAsync(this.storeA, this.bookA);
		using (ReplicaStateLease lease = this.States(this.deviceA).Acquire(new(a.Id, this.deviceA, this.cloud.Identity)))
		{
			(await BookSyncRecovery.RefreshReviewAsync(this.storeA, this.bookA, this.cloud, lease, token)).ShouldBe(1);
			(await BookSyncRecovery.RefreshReviewAsync(this.storeA, this.bookA, this.cloud, lease, token)).ShouldBe(0);
		}

		await this.SyncAsync(this.storeA, this.bookA, this.deviceA);
		ChordDatabase result = await this.ReadAsync(this.storeA, this.bookA);
		result.SongFiles.Count.ShouldBe(2);
		SongFile recovered = result.SongFiles.Single(file => file.RecoveryVersion is not null);
		(await this.TextAsync(this.storeA, this.bookA, recovered.Id)).ShouldBe("{title: Original}\r\n[C]Original bytes\r\n");
		(await this.TextAsync(this.storeA, this.bookA, result.SongFiles.Single(file => !file.IsArchived).Id))
			.ShouldBe("new local after interruption");
	}

	[TestMethod]
	public async Task InterruptedSyncAutomaticallyPreservesCapturedBytesAfterLocalEdit()
	{
		await this.InitializeAsync(this.TestContext.CancellationToken);
		this.cloud.AfterMutation = _ => throw new OperationCanceledException();
		await Should.ThrowAsync<OperationCanceledException>(() => this.SyncAsync(this.storeA, this.bookA, this.deviceA));
		this.cloud.AfterMutation = null;
		await this.EditAsync(this.storeA, this.bookA, this.deviceA, "edited after interruption");
		await this.SyncAsync(this.storeA, this.bookA, this.deviceA);
		ChordDatabase result = await this.ReadAsync(this.storeA, this.bookA);
		SongFile recovery = result.SongFiles.Single(file => file.RecoveryVersion is not null);
		(await this.TextAsync(this.storeA, this.bookA, recovery.Id)).ShouldBe("{title: Original}\r\n[C]Original bytes\r\n");
		(await this.TextAsync(this.storeA, this.bookA, result.SongFiles.Single(file => !file.IsArchived).Id))
			.ShouldBe("edited after interruption");
		Directory.EnumerateFiles(this.root, "transfer.json", SearchOption.AllDirectories).ShouldBeEmpty();
	}

	[TestMethod]
	public async Task InterruptedCommittedSyncAutomaticallyMergesNewerCloudEdits()
	{
		await this.InitializeAsync(this.TestContext.CancellationToken);
		await this.SyncAsync(this.storeA, this.bookA, this.deviceA);
		this.bookB = await this.DownloadAsync();
		await this.EditAsync(this.storeA, this.bookA, this.deviceA, "interrupted office edit");
		this.cloud.AfterMutation = action =>
		{
			if (action == "Replace:database.json")
			{
				throw new OperationCanceledException();
			}
		};
		await Should.ThrowAsync<OperationCanceledException>(() => this.SyncAsync(this.storeA, this.bookA, this.deviceA));
		this.cloud.AfterMutation = null;
		await this.SyncAsync(this.storeB, this.bookB, this.deviceB);
		await this.EditAsync(this.storeB, this.bookB, this.deviceB, "newer music room edit");
		await this.SyncAsync(this.storeB, this.bookB, this.deviceB);
		await this.SyncAsync(this.storeA, this.bookA, this.deviceA);
		ChordDatabase result = await this.ReadAsync(this.storeA, this.bookA);
		List<string> versions = [];
		foreach (SongFile file in result.SongFiles)
		{
			versions.Add(await this.TextAsync(this.storeA, this.bookA, file.Id));
		}

		versions.ShouldContain("interrupted office edit");
		versions.ShouldContain("newer music room edit");
		DatabaseJson.Serialize(result).ShouldBe(DatabaseJson.Serialize(DatabaseJson.Deserialize(
			await this.cloud.ReadCatalogAsync(this.TestContext.CancellationToken))));
	}

	[TestMethod]
	public async Task InterruptedSyncAutomaticallyHonorsNewDirectionAndRecoveryEpoch()
	{
		await this.InitializeAsync(this.TestContext.CancellationToken);
		CancellationToken token = this.TestContext.CancellationToken;
		await this.SyncAsync(this.storeA, this.bookA, this.deviceA);
		await this.EditAsync(this.storeA, this.bookA, this.deviceA, "captured local edit");
		this.cloud.AfterMutation = _ => throw new OperationCanceledException();
		await Should.ThrowAsync<OperationCanceledException>(() => this.SyncAsync(this.storeA, this.bookA, this.deviceA));
		this.cloud.AfterMutation = null;
		int mutations = this.cloud.Mutations.Count;
		ChordDatabase database = await this.ReadAsync(this.storeA, this.bookA);
		using ReplicaStateLease lease = this.States(this.deviceA).Acquire(new(database.Id, this.deviceA, this.cloud.Identity));
		Guid epoch = Guid.NewGuid();
		BookSyncPreview prepared = await BookSyncCoordinator.PrepareAsync(
			this.storeA, this.bookA, this.cloud, lease, SyncDirection.UpdateCloud, epoch, token);
		prepared.IsResuming.ShouldBeFalse();
		prepared.Direction.ShouldBe(SyncDirection.UpdateCloud);
		prepared.RecoveryEpoch.ShouldBe(epoch);
		await BookSyncCoordinator.ExecuteAsync(this.storeA, this.bookA, this.cloud, lease, prepared, cancellationToken: token);
		this.cloud.Mutations.Count.ShouldBeGreaterThan(mutations);
		(await this.ReadAsync(this.storeA, this.bookA)).SongFiles.ShouldContain(file => file.IsArchived);
	}

	[TestMethod]
	public async Task UpdateThisDevicePreservesLocalLoserWithoutCloudWrites()
	{
		await this.InitializeAsync(this.TestContext.CancellationToken);
		CancellationToken token = this.TestContext.CancellationToken;
		await this.SyncAsync(this.storeA, this.bookA, this.deviceA);
		this.bookB = await this.DownloadAsync();
		await this.EditAsync(this.storeA, this.bookA, this.deviceA, "local loser");
		await this.EditAsync(this.storeB, this.bookB, this.deviceB, "cloud winner");
		await this.SyncAsync(this.storeB, this.bookB, this.deviceB);
		int mutations = this.cloud.Mutations.Count;
		string cloudJson = await this.cloud.ReadCatalogAsync(token);
		ChordDatabase a = await this.ReadAsync(this.storeA, this.bookA);
		using (ReplicaStateLease lease = this.States(this.deviceA).Acquire(new(a.Id, this.deviceA, this.cloud.Identity)))
		{
			BookSyncPreview review = await BookSyncCoordinator.PreviewAsync(
				this.storeA, this.bookA, this.cloud, lease, SyncDirection.UpdateThisDevice, Guid.Empty, token);
			review.UploadCount.ShouldBe(0);
			await BookSyncCoordinator.ExecuteAsync(this.storeA, this.bookA, this.cloud, lease, review, cancellationToken: token);
		}

		this.cloud.Mutations.Count.ShouldBe(mutations);
		(await this.cloud.ReadCatalogAsync(token)).ShouldBe(cloudJson);
		ChordDatabase result = await this.ReadAsync(this.storeA, this.bookA);
		(await this.TextAsync(this.storeA, this.bookA, a.SongFiles.Single().Id)).ShouldBe("cloud winner");
		(await this.TextAsync(this.storeA, this.bookA, result.SongFiles.Single(file => file.RecoveryVersion is not null).Id)).ShouldBe("local loser");
		await this.SyncAsync(this.storeA, this.bookA, this.deviceA);
		await this.SyncAsync(this.storeB, this.bookB, this.deviceB);
		(await this.ReadAsync(this.storeB, this.bookB)).SongFiles.Count.ShouldBe(2);
	}

	[TestMethod]
	public async Task UpdateCloudPreservesRemoteLoserBeforeReplacingCatalog()
	{
		await this.InitializeAsync(this.TestContext.CancellationToken);
		CancellationToken token = this.TestContext.CancellationToken;
		await this.SyncAsync(this.storeA, this.bookA, this.deviceA);
		this.bookB = await this.DownloadAsync();
		await this.EditAsync(this.storeA, this.bookA, this.deviceA, "local winner");
		await this.EditAsync(this.storeB, this.bookB, this.deviceB, "cloud loser");
		await this.SyncAsync(this.storeB, this.bookB, this.deviceB);
		ChordDatabase a = await this.ReadAsync(this.storeA, this.bookA);
		using ReplicaStateLease lease = this.States(this.deviceA).Acquire(new(a.Id, this.deviceA, this.cloud.Identity));
		BookSyncPreview review = await BookSyncCoordinator.PreviewAsync(
			this.storeA, this.bookA, this.cloud, lease, SyncDirection.UpdateCloud, Guid.Empty, token);
		review.RecoveryCount.ShouldBe(1);
		await BookSyncCoordinator.ExecuteAsync(this.storeA, this.bookA, this.cloud, lease, review, cancellationToken: token);
		ChordDatabase result = await this.ReadAsync(this.storeA, this.bookA);
		(await this.TextAsync(this.storeA, this.bookA, a.SongFiles.Single().Id)).ShouldBe("local winner");
		(await this.TextAsync(this.storeA, this.bookA, result.SongFiles.Single(file => file.RecoveryVersion is not null).Id)).ShouldBe("cloud loser");
	}

	[TestMethod]
	public async Task CorruptCapturedCatalogStopsResumeWithoutCloudMutation()
	{
		await this.InitializeAsync(this.TestContext.CancellationToken);
		CancellationToken token = this.TestContext.CancellationToken;
		this.cloud.AfterMutation = _ => throw new OperationCanceledException();
		await Should.ThrowAsync<OperationCanceledException>(() => this.SyncAsync(this.storeA, this.bookA, this.deviceA));
		this.cloud.AfterMutation = null;
		int mutations = this.cloud.Mutations.Count;
		string captured = Directory.EnumerateFiles(this.root, "*.catalog", SearchOption.AllDirectories).First();
		await File.WriteAllTextAsync(captured, "{}", token);
		await Should.ThrowAsync<InvalidDataException>(() => this.SyncAsync(this.storeA, this.bookA, this.deviceA));
		this.cloud.Mutations.Count.ShouldBe(mutations);
		File.Exists(captured).ShouldBeTrue();
		Directory.EnumerateFiles(this.root, "transfer.json", SearchOption.AllDirectories).Count().ShouldBe(1);
	}

	[TestMethod]
	public async Task UnchangedBookSyncDoesNotUploadOrReadSheets()
	{
		await this.InitializeAsync(this.TestContext.CancellationToken);
		CancellationToken token = this.TestContext.CancellationToken;
		await this.SyncAsync(this.storeA, this.bookA, this.deviceA);
		int mutations = this.cloud.Mutations.Count;
		int downloads = this.cloud.AssetDownloads;
		string original = await this.storeA.ReadDatabaseJsonAsync(this.bookA, token);
		(await this.PreviewAsync()).HasChanges.ShouldBeFalse();
		BookSyncResult result = await this.SyncAsync(this.storeA, this.bookA, this.deviceA);
		result.UploadedSheets.ShouldBe(0);
		result.DownloadedSheets.ShouldBe(0);
		this.cloud.Mutations.Count.ShouldBe(mutations);
		this.cloud.AssetDownloads.ShouldBe(downloads);
		(await this.storeA.ReadDatabaseJsonAsync(this.bookA, token)).ShouldBe(original);
	}

	[TestMethod]
	[DataRow(false)]
	[DataRow(true)]
	public async Task VerboseCatalogFormattingDoesNotCountAsAChange(bool cloudFormatting)
	{
		await this.InitializeAsync(this.TestContext.CancellationToken);
		CancellationToken token = this.TestContext.CancellationToken;
		await this.SyncAsync(this.storeA, this.bookA, this.deviceA);
		ChordDatabase database = await this.ReadAsync(this.storeA, this.bookA);
		string json = JsonSerializer.Serialize(database, VerboseCatalogOptions);
		if (cloudFormatting)
		{
			CloudBookSnapshot snapshot = (await CloudBookReader.ReadAsync(this.cloud, token))!;
			using MemoryStream bytes = new(Encoding.UTF8.GetBytes(json));
			await this.cloud.ReplaceAsync(snapshot.DatabaseItem.Id, snapshot.DatabaseItem.Version, bytes, token);
		}
		else
		{
			await File.WriteAllTextAsync(Path.Combine(this.storeA.GetDirectory(this.bookA), "database.json"), json, token);
		}

		int mutations = this.cloud.Mutations.Count;
		int downloads = this.cloud.AssetDownloads;
		BookSyncPreview preview = await this.PreviewAsync();
		preview.HasChanges.ShouldBeFalse();
		preview.UploadCount.ShouldBe(0);
		preview.DownloadCount.ShouldBe(0);
		await this.SyncAsync(this.storeA, this.bookA, this.deviceA);
		this.cloud.Mutations.Count.ShouldBe(mutations);
		this.cloud.AssetDownloads.ShouldBe(downloads);
	}

	[TestMethod]
	public async Task MutatedUploadedSheetCannotBeCommitted()
	{
		await this.InitializeAsync(this.TestContext.CancellationToken);
		CancellationToken token = this.TestContext.CancellationToken;
		string original = await this.storeA.ReadDatabaseJsonAsync(this.bookA, token);
		this.cloud.AfterMutation = action =>
		{
			if (action.StartsWith("Create:", StringComparison.Ordinal) && action != "Create:database.json")
			{
				this.cloud.AfterMutation = null;
				CloudChangeSet items = this.cloud.ListOrGetChangesAsync(null, token).GetAwaiter().GetResult();
				CloudReplicaItem item = items.Items.Single();
				using MemoryStream changed = new(Encoding.UTF8.GetBytes("unexpected external edit"));
				this.cloud.ReplaceAsync(item.Id, item.Version, changed, token).GetAwaiter().GetResult();
			}
		};
		await Should.ThrowAsync<SyncMergeException>(() => this.SyncAsync(this.storeA, this.bookA, this.deviceA));
		CloudChangeSet remaining = await this.cloud.ListOrGetChangesAsync(null, token);
		remaining.Items.Any(item => item.Name == "database.json").ShouldBeFalse();
		(await this.storeA.ReadDatabaseJsonAsync(this.bookA, token)).ShouldBe(original);
	}

	[TestMethod]
	public async Task DownloadRejectsChangedSelectedBookIdentity()
	{
		await this.InitializeAsync(this.TestContext.CancellationToken);
		CancellationToken token = this.TestContext.CancellationToken;
		await this.SyncAsync(this.storeA, this.bookA, this.deviceA);
		await Should.ThrowAsync<SyncMergeException>(() => CloudBookDownloader.DownloadAsync(
			this.storeB,
			this.cloud,
			this.deviceB,
			this.States(this.deviceB),
			Path.Combine(this.root, "download-stage"),
			cancellationToken: token,
			expectedBookId: Guid.NewGuid()));
		Directory.EnumerateDirectories(Path.Combine(this.root, "b")).ShouldBeEmpty();
	}

	[TestMethod]
	[DataRow(false, 13)]
	[DataRow(true, 13)]
	[DataRow(true, 532)]
	public async Task FirstDownloadHasBoundedVerifiedProgressAndCanAdoptEmptyFolder(bool adopt, int sheetCount)
	{
		CancellationToken token = this.TestContext.CancellationToken;
		this.storeB = new(Path.Combine(this.root, "b"));
		ChordDatabase original = await this.SeedDownloadReplicaAsync(sheetCount, token);
		BookLocation empty = await this.storeB.CreateBookAsync("Placeholder", this.deviceB, token);
		string before = await this.storeB.ReadDatabaseJsonAsync(empty, token);
		string directory = this.storeB.GetDirectory(empty);
		string note = Path.Combine(directory, "keep.txt");
		await File.WriteAllTextAsync(note, "Unrelated bytes", token);
		using ConcurrentTransferReplica replica = new(this.cloud);
		TaskCompletionSource ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
		TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
		int entered = 0;
		replica.BeforeTransfer = async (_, cancellation) =>
		{
			if (Interlocked.Increment(ref entered) == 4)
			{
				ready.TrySetResult();
			}

			await release.Task.WaitAsync(cancellation);
		};
		RecordingSyncProgress progress = new();
		int mutations = this.cloud.Mutations.Count;
		System.Diagnostics.Stopwatch elapsed = System.Diagnostics.Stopwatch.StartNew();
		Task<BookLocation> downloading = CloudBookDownloader.DownloadWithProgressAsync(
			this.storeB,
			replica,
			this.deviceB,
			this.States(this.deviceB),
			Path.Combine(this.root, "first-download-stage"),
			progress,
			maximumConcurrentTransfers: 4,
			emptyBook: adopt ? empty : null,
			expectedEmptyJson: adopt ? before : null,
			cancellationToken: token);
		try
		{
			await ready.Task.WaitAsync(TimeSpan.FromSeconds(10), token);
			(await this.storeB.ReadDatabaseJsonAsync(empty, token)).ShouldBe(before);
			replica.Active.ShouldBe(4);
		}
		finally
		{
			release.TrySetResult();
		}

		BookLocation result = await downloading;
		elapsed.Stop();
		replica.Active.ShouldBe(0);
		replica.MaximumActive.ShouldBe(4);
		progress.Values.Where(value => value.TotalSheets.HasValue).Select(value => value.CompletedSheets)
			.ShouldBe(Enumerable.Range(0, sheetCount + 1).Select(value => (int?)value));
		progress.Values.Where(value => value.TotalSheets.HasValue).ShouldAllBe(
			value => value.TotalSheets == sheetCount && value.Phase == BookSyncPhase.PreparingSheets);
		progress.Values.Where(value => value.Phase != BookSyncPhase.Unspecified).Select(value => value.Phase).Distinct()
			.ShouldBe([BookSyncPhase.Comparing, BookSyncPhase.PreparingSheets, BookSyncPhase.SavingDevice, BookSyncPhase.SavingState]);
		ChordDatabase actual = await this.ReadAsync(this.storeB, result);
		actual.Id.ShouldBe(original.Id);
		actual.SongFiles.Count.ShouldBe(sheetCount);
		(await this.TextAsync(this.storeB, result, original.SongFiles[^1].Id)).ShouldBe($"[C]Disposable {sheetCount - 1}\r\n");
		if (adopt)
		{
			this.storeB.GetDirectory(result).ShouldBe(directory);
			Directory.EnumerateDirectories(Path.Combine(this.root, "b")).Count().ShouldBe(1);
			BookLocation reopened = await this.storeB.OpenBookAsync(directory, token);
			(await this.ReadAsync(this.storeB, reopened)).Id.ShouldBe(original.Id);
		}

		(await File.ReadAllTextAsync(note, token)).ShouldBe("Unrelated bytes");
		this.cloud.Mutations.Count.ShouldBe(mutations);
		Directory.EnumerateFileSystemEntries(Path.Combine(this.root, "first-download-stage")).ShouldBeEmpty();
		using ReplicaStateLease lease = this.States(this.deviceB).Acquire(new(original.Id, this.deviceB, this.cloud.Identity));
		(await lease.LoadStateAsync(token)).MergeBase.ShouldNotBeNull();
		this.TestContext.WriteLine($"{sheetCount} sheets, four first-download workers, adopt={adopt}: {elapsed.ElapsedMilliseconds} ms.");
	}

	[TestMethod]
	[DataRow(true)]
	[DataRow(false)]
	public async Task CanceledOrFailedEmptyAdoptionRetainsOriginalAndJoinsAllWorkers(bool cancel)
	{
		CancellationToken token = this.TestContext.CancellationToken;
		await this.InitializeAsync(token);
		for (int index = 0; index < 5; index++)
		{
			using MemoryStream source = new(Encoding.UTF8.GetBytes("[G]Disposable"));
			await BookImportService.ImportAsync(this.storeA, this.bookA, $"sheet{index}.cho", source, this.deviceA, token);
		}

		await this.SyncAsync(this.storeA, this.bookA, this.deviceA);
		BookLocation empty = await this.storeB.CreateBookAsync("Placeholder", this.deviceB, token);
		string before = await this.storeB.ReadDatabaseJsonAsync(empty, token);
		using ConcurrentTransferReplica replica = new(this.cloud);
		using CancellationTokenSource stop = CancellationTokenSource.CreateLinkedTokenSource(token);
		TaskCompletionSource ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
		TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
		int entered = 0;
		replica.BeforeTransfer = async (_, cancellation) =>
		{
			if (Interlocked.Increment(ref entered) == 4)
			{
				ready.TrySetResult();
			}

			await release.Task.WaitAsync(cancellation);
			throw new IOException("Synthetic transfer failure");
		};
		Task<BookLocation> downloading = CloudBookDownloader.DownloadWithProgressAsync(
			this.storeB,
			replica,
			this.deviceB,
			this.States(this.deviceB),
			Path.Combine(this.root, "cancel-stage"),
			new RecordingSyncProgress(),
			maximumConcurrentTransfers: 4,
			emptyBook: empty,
			expectedEmptyJson: before,
			cancellationToken: stop.Token);
		await ready.Task.WaitAsync(TimeSpan.FromSeconds(10), token);
		if (cancel)
		{
			await stop.CancelAsync();
			await Should.ThrowAsync<OperationCanceledException>(() => downloading);
		}
		else
		{
			release.TrySetResult();
			await Should.ThrowAsync<IOException>(() => downloading);
		}

		replica.Active.ShouldBe(0);
		(await this.storeB.ReadDatabaseJsonAsync(empty, token)).ShouldBe(before);
		Directory.EnumerateDirectories(Path.Combine(this.root, "b")).Count().ShouldBe(1);
		Directory.EnumerateFiles(this.storeB.GetDirectory(empty), "*.cho").ShouldBeEmpty();
	}

	[TestMethod]
	public async Task EmptyAdoptionRejectsContentAndConcurrentCatalogEdits()
	{
		CancellationToken token = this.TestContext.CancellationToken;
		await this.InitializeAsync(token);
		await this.SyncAsync(this.storeA, this.bookA, this.deviceA);
		BookLocation empty = await this.storeB.CreateBookAsync("Placeholder", this.deviceB, token);
		string before = await this.storeB.ReadDatabaseJsonAsync(empty, token);
		ChordDatabase changed = DatabaseJson.Deserialize(before);
		changed.Name = "Concurrent edit";
		string updated = DatabaseJson.Serialize(changed);
		await this.storeB.CommitMetadataAsync(empty, before, updated, token);
		await Should.ThrowAsync<BookStoreConcurrencyException>(() => CloudBookDownloader.DownloadWithProgressAsync(
			this.storeB,
			this.cloud,
			this.deviceB,
			this.States(this.deviceB),
			Path.Combine(this.root, "stale-stage"),
			new RecordingSyncProgress(),
			emptyBook: empty,
			expectedEmptyJson: before,
			cancellationToken: token));
		(await this.storeB.ReadDatabaseJsonAsync(empty, token)).ShouldBe(updated);
		using MemoryStream source = new(Encoding.UTF8.GetBytes("[C]Existing local content"));
		await BookImportService.ImportAsync(this.storeB, empty, "keep.cho", source, this.deviceB, token);
		string populated = await this.storeB.ReadDatabaseJsonAsync(empty, token);
		int downloads = this.cloud.AssetDownloads;
		await Should.ThrowAsync<SyncMergeException>(() => CloudBookDownloader.DownloadWithProgressAsync(
			this.storeB,
			this.cloud,
			this.deviceB,
			this.States(this.deviceB),
			Path.Combine(this.root, "stale-stage"),
			new RecordingSyncProgress(),
			emptyBook: empty,
			expectedEmptyJson: populated,
			cancellationToken: token));
		this.cloud.AssetDownloads.ShouldBe(downloads);
		(await this.storeB.ReadDatabaseJsonAsync(empty, token)).ShouldBe(populated);
	}

	[TestMethod]
	public async Task CorruptFirstDownloadRetainsEmptyBookAndDoesNotCountAnUnverifiedSheet()
	{
		CancellationToken token = this.TestContext.CancellationToken;
		await this.InitializeAsync(token);
		await this.SyncAsync(this.storeA, this.bookA, this.deviceA);
		CloudChangeSet items = await this.cloud.ListOrGetChangesAsync(null, token);
		CloudReplicaItem asset = items.Items.Single(item => item.Name != "database.json");
		using MemoryStream corrupt = new([.. Enumerable.Repeat((byte)'X', (int)asset.Length)]);
		await this.cloud.ReplaceAsync(asset.Id, asset.Version, corrupt, token);
		BookLocation empty = await this.storeB.CreateBookAsync("Placeholder", this.deviceB, token);
		string before = await this.storeB.ReadDatabaseJsonAsync(empty, token);
		RecordingSyncProgress progress = new();
		string staging = Path.Combine(this.root, "corrupt-stage");
		await Should.ThrowAsync<InvalidDataException>(() => CloudBookDownloader.DownloadWithProgressAsync(
			this.storeB,
			this.cloud,
			this.deviceB,
			this.States(this.deviceB),
			staging,
			progress,
			emptyBook: empty,
			expectedEmptyJson: before,
			cancellationToken: token));
		(await this.storeB.ReadDatabaseJsonAsync(empty, token)).ShouldBe(before);
		progress.Values.Where(value => value.TotalSheets.HasValue).Select(value => value.CompletedSheets).ShouldBe([0]);
		Directory.EnumerateFileSystemEntries(staging).ShouldBeEmpty();
		Directory.EnumerateFiles(this.storeB.GetDirectory(empty), "*.cho").ShouldBeEmpty();
	}

	#endregion

	#region Private Methods

	private ReplicaStateStore States(Guid device) => new(Path.Combine(this.root, "state-" + device.ToString("N")));

	private async Task<ChordDatabase> SeedDownloadReplicaAsync(int sheetCount, CancellationToken cancellationToken)
	{
		await this.cloud.AuthenticateAsync(cancellationToken);
		ChordDatabase database = ChordDatabase.Create("Disposable", this.deviceA);
		for (int index = 0; index < sheetCount; index++)
		{
			Song song = new() { Id = Guid.CreateVersion7(), Title = $"Disposable {index}", Revision = RevisionStamp.Initial(this.deviceA) };
			byte[] bytes = Encoding.UTF8.GetBytes($"[C]{song.Title}\r\n");
			Guid fileId = Guid.CreateVersion7();
			SongFile file = new()
			{
				Id = fileId,
				SongId = song.Id,
				RelativePath = PortableManagedFileName.Create(song.Title, fileId, ".cho"),
				MediaKind = MediaKind.Text,
				SourceFormat = SourceFormat.ChordPro,
				TextEncoding = "utf-8",
				ContentHash = SongFileAnalyzer.Hash(bytes),
				ContentRevision = 1,
				ObservedLength = bytes.Length,
				AnalysisVersion = SongFileAnalyzer.CurrentAnalysisVersion,
				Revision = RevisionStamp.Initial(this.deviceA),
			};
			database.Songs.Add(song);
			database.SongFiles.Add(file);
			using MemoryStream sheet = new(bytes);
			await this.cloud.SeedAsync(file.RelativePath, sheet, cancellationToken);
		}

		using MemoryStream catalog = new(Encoding.UTF8.GetBytes(DatabaseJson.Serialize(database)));
		await this.cloud.SeedAsync("database.json", catalog, cancellationToken);
		return database;
	}

	private async Task<BookLocation> DownloadAsync()
		=> await CloudBookDownloader.DownloadAsync(
			this.storeB,
			this.cloud,
			this.deviceB,
			this.States(this.deviceB),
			Path.Combine(this.root, "download-stage"),
			cancellationToken: this.TestContext.CancellationToken);

	private async Task EditAssignmentsAsync(FileSystemBookStore store, BookLocation book, Guid removed, Guid edited, int transpose)
	{
		CancellationToken token = this.TestContext.CancellationToken;
		string expected = await store.ReadDatabaseJsonAsync(book, token);
		ChordDatabase catalog = DatabaseJson.Deserialize(expected);
		catalog.SongInstrumentSettings.RemoveAll(setting => setting.Id == removed);
		catalog.Tombstones.Add(new() { EntityType = nameof(SongInstrumentSetting), EntityId = removed });
		catalog.SongInstrumentSettings.Single(setting => setting.Id == edited).TransposeSemitones = transpose;
		await store.CommitMetadataAsync(book, expected, catalog, token);
	}

	private async Task VerifyDeferredAssignmentRetryAsync(Guid syncingDevice, string cloudJson, int mutations)
	{
		CancellationToken token = this.TestContext.CancellationToken;
		BookSyncPreview retry = await this.PreviewAsync(syncingDevice);
		retry.HasChanges.ShouldBeFalse();
		retry.DeferredConflictCount.ShouldBe(2);
		string localBeforeRetry = await this.storeA.ReadDatabaseJsonAsync(this.bookA, token);
		await this.SyncAsync(this.storeA, this.bookA, syncingDevice);
		(await this.storeA.ReadDatabaseJsonAsync(this.bookA, token)).ShouldBe(localBeforeRetry);
		(await this.cloud.ReadCatalogAsync(token)).ShouldBe(cloudJson);
		this.cloud.Mutations.Count.ShouldBe(mutations);
	}

	private async Task<BookSyncPreview> PreviewAsync(Guid? device = null)
	{
		CancellationToken token = this.TestContext.CancellationToken;
		ChordDatabase database = await this.ReadAsync(this.storeA, this.bookA);
		Guid deviceId = device ?? this.deviceA;
		using ReplicaStateLease lease = this.States(deviceId).Acquire(new(database.Id, deviceId, this.cloud.Identity));
		return await BookSyncCoordinator.PreviewAsync(
			this.storeA, this.bookA, this.cloud, lease, SyncDirection.TwoWay, Guid.Empty, token);
	}

	private async Task<BookSyncResult> SyncAsync(FileSystemBookStore store, BookLocation location, Guid device)
	{
		CancellationToken token = this.TestContext.CancellationToken;
		ChordDatabase database = await this.ReadAsync(store, location);
		using ReplicaStateLease lease = this.States(device).Acquire(new(database.Id, device, this.cloud.Identity));
		BookSyncPreview review = await BookSyncCoordinator.PrepareAsync(store, location, this.cloud, lease, SyncDirection.TwoWay, Guid.Empty, token);
		return await BookSyncCoordinator.ExecuteAsync(store, location, this.cloud, lease, review, cancellationToken: token);
	}

	private async Task AgeCloudLockAsync(CancellationToken token)
	{
		CloudReplicaItem item = (await this.cloud.ListOrGetChangesAsync(null, token)).Items
			.Single(item => item.Name == "chordbook-sync-lock.json");
		using Stream input = await this.cloud.DownloadAsync(item.Id, token);
		var document = (await System.Text.Json.Nodes.JsonNode.ParseAsync(input, cancellationToken: token))!;
		document["RenewedUtc"] = DateTimeOffset.UtcNow.AddMinutes(-11);
		using MemoryStream content = new(Encoding.UTF8.GetBytes(document.ToJsonString()));
		await this.cloud.ReplaceAsync(item.Id, item.Version, content, token);
	}

	private async Task<BookSyncResult> SyncLockedAsync(
		FileSystemBookStore store, BookLocation location, Guid device, bool takeOver = false, RecordingSyncProgress? progress = null)
	{
		CancellationToken token = this.TestContext.CancellationToken;
		ChordDatabase database = await this.ReadAsync(store, location);
		using ReplicaStateLease lease = this.States(device).Acquire(new(database.Id, device, this.cloud.Identity));
		await using CloudBookLease cloudLease = await CloudBookLease.AcquireAsync(this.cloud, device, device.ToString(), takeOver, token);
		progress ??= new();
		BookSyncPreview review = await BookSyncCoordinator.PrepareWithProgressAsync(
			store, location, cloudLease, lease, SyncDirection.TwoWay, Guid.Empty, progress, token);
		BookSyncResult result = await BookSyncCoordinator.ExecuteWithProgressAsync(
			store, location, cloudLease, lease, review, progress, cancellationToken: token);
		cloudLease.Complete();
		return result;
	}

	private async Task<ChordDatabase> ReadAsync(FileSystemBookStore store, BookLocation location)
		=> DatabaseJson.Deserialize(await store.ReadDatabaseJsonAsync(location, this.TestContext.CancellationToken));

	private async Task<string> TextAsync(FileSystemBookStore store, BookLocation location, Guid fileId)
	{
		await using Stream stream = await store.OpenManagedAssetAsync(location, fileId, this.TestContext.CancellationToken);
		using StreamReader reader = new(stream);
		return await reader.ReadToEndAsync(this.TestContext.CancellationToken);
	}

	private async Task EditAsync(FileSystemBookStore store, BookLocation location, Guid device, string text, Guid? fileId = null)
	{
		CancellationToken token = this.TestContext.CancellationToken;
		string original = await store.ReadDatabaseJsonAsync(location, token);
		ChordDatabase database = DatabaseJson.Deserialize(original);
		SongFile file = database.SongFiles.Single(file => fileId.HasValue ? file.Id == fileId : !file.IsArchived);
		byte[] bytes = Encoding.UTF8.GetBytes(text);
		file.ContentHash = SongFileAnalyzer.Hash(bytes);
		file.ObservedLength = bytes.Length;
		file.Revision = new()
		{
			Revision = file.Revision.Revision + 1, ModifiedUtc = DateTimeOffset.UtcNow, DeviceId = device,
		};
		await using IStagedBookWrite write = await store.StageWriteAsync(location, original, token);
		using MemoryStream source = new(bytes);
		await write.WriteManagedAssetAsync(file.Id, file.RelativePath, source, token);
		await write.WriteDatabaseJsonAsync(DatabaseJson.Serialize(database), token);
		await write.CommitAsync(token);
	}

	#endregion
}
