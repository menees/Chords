#region Using Directives

using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Menees.Chords.Db;

#endregion

namespace Menees.Chords.Book.Application;

public sealed partial class BookApplicationSession
{
	#region Public API

	/// <summary>Lists sheets in display order without opening their content.</summary>
	public IReadOnlyList<SongFileCatalogItem> GetSongFiles(Guid songId)
	{
		SongFile[] files = [.. this.GetOrderedSongFiles(songId)];
		Guid? defaultId = files.FirstOrDefault(file => !file.IsArchived && file.RecoveryVersion is null)?.Id;
		SongFileCatalogItem[] result =
		[
			.. files.Select(file => new SongFileCatalogItem(
				file.Id,
				file.RelativePath,
				file.MediaKind,
				file.SourceFormat,
				file.IsArchived,
				file.RecoveryVersion is not null,
				file.Id == defaultId)),
		];
		if (result.Length > 1)
		{
			var names = result.ToLookup(file => file.DisplayName, PortableManagedFileName.Comparer);
			for (int index = 0; index < result.Length; index++)
			{
				SongFileCatalogItem file = result[index];
				if (names[file.DisplayName].Count() > 1)
				{
					result[index] = file with { DisplayName = file.Name };
				}
			}
		}

		return result;
	}

	/// <summary>Captures a read-only comparison of two sheets belonging to the same song.</summary>
	public Task<SongVersionComparison> CompareSongVersionsAsync(
		Guid songId, Guid leftId, Guid rightId, CancellationToken cancellationToken = default)
	{
		(IBookStore activeStore, BookLocation activeLocation) = this.GetActiveBook();
		return SongVersionComparisonService.ReadAsync(activeStore, activeLocation, songId, leftId, rightId, cancellationToken);
	}

	/// <summary>Commits one confirmed keep-left/right/both resolution and reloads the affected catalog.</summary>
	public async Task ResolveSongVersionsAsync(
		SongVersionComparison comparison, SongVersionChoice choice, Guid deviceId, CancellationToken cancellationToken = default)
	{
		await this.mutationLock.WaitAsync(cancellationToken).ConfigureAwait(false);
		try
		{
			(IBookStore activeStore, BookLocation activeLocation) = this.GetActiveBook();
			string json = await SongVersionComparisonService.ResolveAsync(
				activeStore, activeLocation, comparison, choice, deviceId, cancellationToken).ConfigureAwait(false);
			this.SetDatabase(DatabaseJson.Deserialize(json));
			this.committedJson = json;
		}
		finally
		{
			this.mutationLock.Release();
		}
	}

	/// <summary>Adds related local sheets in one byte-preserving import transaction.</summary>
	public async Task<int> ImportSongFilesAsync(Guid songId, IReadOnlyList<string> sourcePaths, Guid deviceId, CancellationToken cancellationToken = default)
	{
		await this.mutationLock.WaitAsync(cancellationToken).ConfigureAwait(false);
		try
		{
			(IBookStore activeStore, BookLocation activeLocation) = this.GetActiveBook();
			IReadOnlyList<BookImportResult> results = await BookImportService.ImportSongFilesAsync(
				activeStore, activeLocation, songId, sourcePaths, deviceId, cancellationToken).ConfigureAwait(false);
			await this.ReloadAsync(CancellationToken.None).ConfigureAwait(false);
			return results.Count;
		}
		finally
		{
			this.mutationLock.Release();
		}
	}

	/// <summary>Creates an independent active sheet from the selected sheet's exact bytes.</summary>
	public Task<Guid> DuplicateSongFileAsync(
		Guid songId, Guid fileId, Guid deviceId, CancellationToken cancellationToken = default)
		=> this.CopySongFileAsync(songId, fileId, songId, deviceId, cancellationToken);

	/// <summary>Copies a sheet into another active song in the same book, retaining both songs and their current sheet preferences.</summary>
	public Task<Guid> CopySongFileToSongAsync(
		Guid songId, Guid fileId, Guid destinationId, Guid deviceId, CancellationToken cancellationToken = default)
	{
		if (songId == destinationId)
		{
			throw new ArgumentException("Choose another song for the copy.", nameof(destinationId));
		}

		return this.CopySongFileAsync(songId, fileId, destinationId, deviceId, cancellationToken);
	}

	/// <summary>Moves a sheet to a one-based display position using only a metadata commit.</summary>
	public Task SetSongFilePositionAsync(Guid songId, Guid fileId, int position, Guid deviceId, CancellationToken cancellationToken = default)
		=> this.MutateMetadataAsync(
			(database, now) =>
			{
				List<SongFile> files = [.. this.GetOrderedSongFiles(songId)];
				ArgumentOutOfRangeException.ThrowIfLessThan(position, 1);
				ArgumentOutOfRangeException.ThrowIfGreaterThan(position, files.Count);
				SongFile moved = files.Single(file => file.Id == fileId);
				files.Remove(moved);
				files.Insert(position - 1, moved);
				for (int index = 0; index < files.Count; index++)
				{
					SongFile file = files[index];
					int priority = files.Count - index;
					if (file.DisplayPriority != priority)
					{
						file.DisplayPriority = priority;
						file.Revision = NextRevision(file.Revision, deviceId, now);
					}
				}
			},
			deviceId,
			cancellationToken);

	/// <summary>Archives or restores a sheet without changing its bytes or explicit references.</summary>
	public Task SetSongFileArchivedAsync(Guid songId, Guid fileId, bool archived, Guid deviceId, CancellationToken cancellationToken = default)
		=> this.MutateMetadataAsync(
			(database, now) =>
			{
				SongFile file = database.SongFiles.Single(item => item.SongId == songId && item.Id == fileId);
				if (!archived && database.SchemaVersion == ChordDatabase.CurrentSchemaVersion
					&& database.SongFiles.Any(other => other.SongId == songId && other.Id != fileId && !other.IsArchived && other.RecoveryVersion is null))
				{
					throw new InvalidOperationException("Use Compare Sheets to choose which chart to keep.");
				}

				file.IsArchived = archived;
				if (!archived)
				{
					file.SavedVersion = null;
				}

				file.Revision = NextRevision(file.Revision, deviceId, now);
			},
			deviceId,
			cancellationToken,
			refreshSongs: true);

	/// <summary>Restores a recovery sheet when no active chart exists, preserving its identity and authored bytes.</summary>
	public Task RestoreRecoverySheetAsync(Guid songId, Guid fileId, Guid deviceId, CancellationToken cancellationToken = default)
		=> this.MutateAssetsAsync(
			async (database, write, now) =>
			{
				List<SongFile> sheets = [.. database.SongFiles.Where(file => file.SongId == songId)];
				SongFile file = sheets.Single(item => item.Id == fileId);
				if (file.RecoveryVersion is not { } recovery || sheets.Any(item => !item.IsArchived && item.RecoveryVersion is null))
				{
					throw new InvalidOperationException("Only a song without an active chart can restore a recovery sheet directly.");
				}

				var (store, location) = this.GetActiveBook();
				await using Stream source = await store.OpenManagedAssetAsync(location, fileId, cancellationToken).ConfigureAwait(false);
				var (hash, analysis, problem) = await SongFileContentReader.ReadAsync(
					source, file.RelativePath, computeHash: true, cancellationToken).ConfigureAwait(false);
				if (analysis is null || !StringComparer.OrdinalIgnoreCase.Equals(hash, file.ContentHash))
				{
					throw new BookStoreValidationException(problem ?? "The recovery sheet changed. Review Folder Changes before restoring it.");
				}

				if (file.RelativePath.StartsWith(RecoveryVersionProvenance.FileNamePrefix, StringComparison.Ordinal))
				{
					file.RelativePath = SongVersionComparisonService.GetRetainedPath(file, recovery, sheets, deleted: null);
					write.VerifyOriginalAssets = true;
					await write.RenameManagedAssetAsync(fileId, file.RelativePath, cancellationToken).ConfigureAwait(false);
				}

				file.IsArchived = false;
				file.RecoveryVersion = null;
				file.SavedVersion = null;
				file.Revision = NextRevision(file.Revision, deviceId, now);
				SongVersionComparisonService.UpdateActiveChart(database, file, analysis, deviceId, now);
			},
			deviceId,
			cancellationToken,
			refreshSongId: songId);

	/// <summary>Renames a sheet while retaining its permanent ID, extension, and source bytes.</summary>
	public Task RenameSongFileAsync(Guid songId, Guid fileId, string name, Guid deviceId, CancellationToken cancellationToken = default)
	{
		ArgumentException.ThrowIfNullOrWhiteSpace(name);
		return this.MutateAssetsAsync(
			async (database, write, now) =>
			{
				SongFile file = database.SongFiles.Single(item => item.SongId == songId && item.Id == fileId);
				string path = PortableManagedFileName.Create(name, file.Id, Path.GetExtension(file.RelativePath));
				await write.RenameManagedAssetAsync(file.Id, path, cancellationToken).ConfigureAwait(false);
				file.RelativePath = path;
				file.Revision = NextRevision(file.Revision, deviceId, now);
			},
			deviceId,
			cancellationToken);
	}

	/// <summary>Deletes an archived sheet and clears explicit preferences that referenced it.</summary>
	public Task DeleteArchivedSongFileAsync(Guid songId, Guid fileId, Guid deviceId, CancellationToken cancellationToken = default)
		=> this.MutateAssetsAsync(
			async (database, write, now) =>
			{
				SongFile file = database.SongFiles.Single(item => item.SongId == songId && item.Id == fileId);
				if (!file.IsArchived)
				{
					throw new InvalidOperationException("Archive the sheet before permanently deleting it.");
				}

				await write.DeleteManagedAssetAsync(file.Id, cancellationToken).ConfigureAwait(false);
				database.SongFiles.Remove(file);
				AddTombstone(database, file.Id, nameof(SongFile), file.Revision, deviceId, now);
				foreach (SongInstrumentSetting setting in database.SongInstrumentSettings.Where(item => item.PreferredSongFileId == fileId))
				{
					setting.PreferredSongFileId = null;
					setting.Revision = NextRevision(setting.Revision, deviceId, now);
				}

				foreach (Setlist setlist in database.Setlists)
				{
					bool changed = false;
					foreach (SetlistEntry entry in setlist.Entries.Where(item => item.PreferredSongFileId == fileId))
					{
						entry.PreferredSongFileId = null;
						changed = true;
					}

					if (changed)
					{
						setlist.Revision = NextRevision(setlist.Revision, deviceId, now);
					}
				}
			},
			deviceId,
			cancellationToken);

	#endregion

	#region Private Methods

	private async Task<Guid> CopySongFileAsync(
		Guid songId, Guid fileId, Guid destinationId, Guid deviceId, CancellationToken cancellationToken)
	{
		bool duplicate = songId == destinationId;
		Guid id = Guid.NewGuid();
		await this.MutateAssetsAsync(
			async (database, write, now) =>
			{
				SongFile source = database.SongFiles.Single(file => file.SongId == songId && file.Id == fileId);
				Song? destination = database.Songs.SingleOrDefault(song => song.Id == destinationId);
				if (!duplicate && destination is not { IsArchived: false })
				{
					throw new InvalidOperationException("Choose an active song in this book for the copy.");
				}

				SongFile[] destinationFiles = [.. this.GetOrderedSongFiles(destinationId)];
				SongFile? currentDefault = destinationFiles.FirstOrDefault(file => !file.IsArchived && file.RecoveryVersion is null);
				if (currentDefault?.DisplayPriority == int.MinValue)
				{
					currentDefault.DisplayPriority++;
					currentDefault.Revision = NextRevision(currentDefault.Revision, deviceId, now);
				}

				string name = Path.GetFileNameWithoutExtension(PortableManagedFileName.GetDisplayName(source.RelativePath, source.Id));
				string extension = Path.GetExtension(source.RelativePath);
				string path = PortableManagedFileName.Create(duplicate ? "Copy of " + name : name, id, extension);
				if (!duplicate)
				{
					HashSet<string> occupied = new(
						destinationFiles.Select(file => PortableManagedFileName.GetDisplayName(file.RelativePath, file.Id)),
						PortableManagedFileName.Comparer);
					path = PortableManagedFileName.ChooseAvailable(
						path, id, candidate => occupied.Contains(PortableManagedFileName.GetDisplayName(candidate, id)));
				}

				SongFile copy = new()
				{
					Id = id,
					SongId = destinationId,
					RelativePath = path,
					MediaKind = source.MediaKind,
					SourceFormat = source.SourceFormat,
					TextEncoding = source.TextEncoding,
					ByteOrderMark = source.ByteOrderMark,
					IsArchived = duplicate && database.SchemaVersion == ChordDatabase.CurrentSchemaVersion,
					DisplayPriority = int.MinValue,
					ContentHash = source.ContentHash,
					ObservedLength = source.ObservedLength,
					ObservedWriteUtc = now,
					ContentRevision = 1,
					AnalysisVersion = source.AnalysisVersion,
					AnalysisFailure = source.AnalysisFailure,
					Revision = RevisionStamp.Initial(deviceId, now),
				};
				(IBookStore activeStore, BookLocation activeLocation) = this.GetActiveBook();
				using Stream content = await activeStore.OpenManagedAssetAsync(activeLocation, fileId, cancellationToken).ConfigureAwait(false);
				await write.WriteManagedAssetAsync(id, copy.RelativePath, content, cancellationToken).ConfigureAwait(false);
				database.SongFiles.Add(copy);
			},
			deviceId,
			cancellationToken,
			refreshSongId: destinationId).ConfigureAwait(false);
		return id;
	}

	private IOrderedEnumerable<SongFile> GetOrderedSongFiles(Guid songId)
		=> (this.Database ?? throw new InvalidOperationException("No book is open.")).SongFiles
			.Where(file => file.SongId == songId)
			.OrderByDescending(file => file.DisplayPriority).ThenBy(file => file.MediaKind).ThenBy(file => file.Id);

	private async Task MutateAssetsAsync(
		Func<ChordDatabase, IStagedBookWrite, DateTimeOffset, Task> mutation,
		Guid deviceId,
		CancellationToken cancellationToken,
		Guid? refreshSongId = null)
	{
		await this.mutationLock.WaitAsync(cancellationToken).ConfigureAwait(false);
		string? expectedJson = this.committedJson;
		try
		{
			(IBookStore activeStore, BookLocation activeLocation) = this.GetActiveBook();
			ChordDatabase database = this.Database!;
			DateTimeOffset now = DateTimeOffset.UtcNow;
			await using IStagedBookWrite write = await activeStore.StageWriteAsync(activeLocation, expectedJson!, cancellationToken).ConfigureAwait(false);
			await mutation(database, write, now).ConfigureAwait(false);
			database.Revision = NextRevision(database.Revision, deviceId, now);
			string updatedJson = DatabaseJson.Serialize(database);
			await write.WriteDatabaseJsonAsync(updatedJson, cancellationToken).ConfigureAwait(false);
			await write.CommitAsync(cancellationToken).ConfigureAwait(false);
			this.committedJson = updatedJson;
			if (refreshSongId is Guid songId)
			{
				this.RefreshSongCatalog(database.Songs.Single(song => song.Id == songId));
			}
			else
			{
				this.SetDatabase(database);
			}
		}
		catch
		{
			if (this.committedJson is string committed)
			{
				this.SetDatabase(DatabaseJson.Deserialize(committed));
			}

			throw;
		}
		finally
		{
			this.mutationLock.Release();
		}
	}

	#endregion
}
