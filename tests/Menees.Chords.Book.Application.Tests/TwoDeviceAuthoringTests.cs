#region Using Directives

using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Menees.Chords.Db;
using Menees.Chords.Sync;

#endregion

namespace Menees.Chords.Book.Application.Tests;

[TestClass]
public sealed class TwoDeviceAuthoringTests
{
	#region Public Properties

	public TestContext TestContext { get; set; } = null!;

	#endregion

	#region Public Methods

	[TestMethod]
	[DataRow(SongVersionChoice.KeepRight, "Alternate sheet.cho", 1)]
	[DataRow(SongVersionChoice.KeepBoth, "Alternate sheet (2).cho", 0)]
	public async Task ActualEditorSavesRecoveryResolutionAndNextSyncConvergeAcrossTwoFilesystemBooks(
		SongVersionChoice choice, string expectedName, int removed)
	{
		CancellationToken token = this.TestContext.CancellationToken;
		string root = Path.Combine(Path.GetTempPath(), "ChordTwoDevice-" + Guid.NewGuid().ToString("N"));
		try
		{
			using FileSystemBookStore storeA = new(Path.Combine(root, "a"));
			using FileSystemBookStore storeB = new(Path.Combine(root, "b"));
			Guid deviceA = Guid.NewGuid(), deviceB = Guid.NewGuid();
			ReplicaStateStore statesA = new(Path.Combine(root, "states-a")), statesB = new(Path.Combine(root, "states-b"));
			InMemoryCloudReplica cloud = new(new("OneDrive", "disposable-account", "disposable-folder"));
			await cloud.AuthenticateAsync(token);
			BookLocation bookA = await storeA.CreateBookAsync("Two device fixture", deviceA, token);
			BookApplicationSession appA = new(), appB = new();
			await appA.ActivateAsync(storeA, bookA, token);
			Guid song = await appA.CreateSongAsync("Fixture", [], [], "Original\r\n[C]Words\n", deviceA, token);
			await appA.RenameSongFileAsync(song, appA.Database!.SongFiles.Single().Id, "Alternate sheet", deviceA, token);
			await SyncAsync(storeA, bookA, statesA, deviceA, cloud, token);
			BookLocation bookB = await CloudBookDownloader.DownloadAsync(
				storeB, cloud, deviceB, statesB, Path.Combine(root, "download"), cancellationToken: token);
			await appB.ActivateAsync(storeB, bookB, token);
			await appA.ReloadAsync(token);
			await EditAsync(appA, song, "Office\r\n[D]Exact\n", deviceA, token);
			await EditAsync(appB, song, "Music room\n[G]Exact\r\n", deviceB, token);
			SongFile office = appA.Database!.SongFiles.Single();
			SongFile musicRoom = appB.Database!.SongFiles.Single();
			await SyncAsync(storeA, bookA, statesA, deviceA, cloud, token);
			await SyncAsync(storeB, bookB, statesB, deviceB, cloud, token);
			await SyncAsync(storeA, bookA, statesA, deviceA, cloud, token);
			await appB.ReloadAsync(token);
			SongFile active = appB.Database!.SongFiles.Single(file => !file.IsArchived);
			SongFile recovered = appB.Database.SongFiles.Single(file => file.RecoveryVersion is not null);
			SongVersionComparison comparison = await appB.CompareSongVersionsAsync(song, active.Id, recovered.Id, token);
			SongFile original = recovered.ContentHash == office.ContentHash ? office : musicRoom;
			comparison.Right.ModifiedUtc.ShouldBe(original.ObservedWriteUtc);
			comparison.Right.CreatedUtc.ShouldBe(SongDates.CreatedUtc(original.Id));
			comparison.Right.RecoveredUtc.ShouldBe(recovered.RecoveryVersion!.RecoveredFromSyncUtc);
			comparison.WithChronologicalOrder().Left.Id.ShouldBe(recovered.Id);
			comparison.WithChronologicalOrder().Right.Id.ShouldBe(active.Id);
			appB.Search("recovery:true archivedfiles:false").Single().ArchivedFileCount.ShouldBe(0);
			string recoveryPath = Path.Combine(storeB.GetDirectory(bookB), recovered.RelativePath);
			File.GetLastWriteTimeUtc(recoveryPath).ShouldBe(original.ObservedWriteUtc!.Value.UtcDateTime);
			if (OperatingSystem.IsWindows())
			{
				File.GetCreationTimeUtc(recoveryPath).ShouldBe(comparison.Right.CreatedUtc!.Value.UtcDateTime);
			}

			string?[] versions = [comparison.Left.Text, comparison.Right.Text];
			versions.ShouldContain("Office\r\n[D]Exact\n");
			versions.ShouldContain("Music room\n[G]Exact\r\n");
			appB.Database.SongFiles.Count.ShouldBe(2);
			appB.Database.SongFiles.ShouldAllBe(file => file.SavedVersion == null);
			comparison.Right.DisplayName.ShouldBe("Recovered Alternate sheet.cho");
			await appB.ResolveSongVersionsAsync(comparison, choice, deviceB, token);
			SongFile retained = appB.Database.SongFiles.Single(file => file.Id == recovered.Id);
			retained.RecoveryVersion.ShouldBeNull();
			retained.IsArchived.ShouldBe(choice == SongVersionChoice.KeepBoth);
			string retainedPath = Path.Combine(storeB.GetDirectory(bookB), retained.RelativePath);
			File.Exists(recoveryPath).ShouldBeFalse();
			(await File.ReadAllTextAsync(retainedPath, token)).ShouldBe(comparison.Right.Text);
			File.GetLastWriteTimeUtc(retainedPath).ShouldBe(original.ObservedWriteUtc.Value.UtcDateTime);
			appB.GetSongFiles(song).Single(file => file.Id == recovered.Id).IsDefault.ShouldBe(removed == 1);
			retained.RelativePath.Replace($" [{retained.Id:D}]", string.Empty, StringComparison.OrdinalIgnoreCase).ShouldBe(expectedName);
			using (ReplicaStateLease lease = statesB.Acquire(new(appB.Database.Id, deviceB, cloud.Identity)))
			{
				await using CloudBookLease cloudLease = await CloudBookLease.AcquireAsync(cloud, deviceB, "Music room", cancellationToken: token);
				BookSyncPreview preview = await BookSyncCoordinator.PreviewAsync(
					storeB, bookB, cloudLease, lease, SyncDirection.TwoWay, Guid.Empty, token);
				preview.LocalRemovedSheetCount.ShouldBe(0);
				preview.CloudRemovedSheetCount.ShouldBe(removed);
				await BookSyncCoordinator.ExecuteAsync(storeB, bookB, cloudLease, lease, preview, cancellationToken: token);
				cloudLease.Complete();
			}

			await SyncAsync(storeA, bookA, statesA, deviceA, cloud, token);
			await appA.ReloadAsync(token);
			appA.Database!.SongFiles.Single(file => file.Id == recovered.Id).RelativePath.ShouldBe(retained.RelativePath);
			appA.Database.Tombstones.Any(item => item.EntityId == active.Id).ShouldBe(removed == 1);
			(await appA.GetSongEditAsync(song, token)).Text.ShouldBe(removed == 1 ? comparison.Right.Text : comparison.Left.Text);
			(await File.ReadAllTextAsync(Path.Combine(storeA.GetDirectory(bookA), retained.RelativePath), token)).ShouldBe(comparison.Right.Text);
			await SyncAsync(storeA, bookA, statesA, deviceA, cloud, token);
			await SyncAsync(storeB, bookB, statesB, deviceB, cloud, token);
			await appB.ReloadAsync(token);
			appB.Database!.SongFiles.Count.ShouldBe(2 - removed);
		}
		finally
		{
			if (Directory.Exists(root))
			{
				Directory.Delete(root, recursive: true);
			}
		}
	}

	#endregion

	#region Private Methods

	private static async Task EditAsync(BookApplicationSession app, Guid song, string text, Guid device, CancellationToken token)
	{
		SongEditDocument edit = await app.GetSongEditAsync(song, token);
		await app.SaveSongEditAsync(edit, edit.Title, edit.Artists, edit.Tags, text, device, token);
	}

	private static async Task SyncAsync(
		FileSystemBookStore store, BookLocation book, ReplicaStateStore states, Guid device, InMemoryCloudReplica cloud, CancellationToken token)
	{
		ChordDatabase database = DatabaseJson.Deserialize(await store.ReadDatabaseJsonAsync(book, token));
		using ReplicaStateLease lease = states.Acquire(new(database.Id, device, cloud.Identity));
		await using CloudBookLease cloudLease = await CloudBookLease.AcquireAsync(cloud, device, device.ToString(), cancellationToken: token);
		BookSyncPreview preview = await BookSyncCoordinator.PreviewAsync(store, book, cloudLease, lease, SyncDirection.TwoWay, Guid.Empty, token);
		await BookSyncCoordinator.ExecuteAsync(store, book, cloudLease, lease, preview, cancellationToken: token);
		cloudLease.Complete();
	}

	#endregion
}
