#region Using Directives

using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Menees.Chords.Db;

#endregion

namespace Menees.Chords.Book.Application;

public sealed partial class BookApplicationSession
{
	#region Public API

	/// <summary>Captures an import review off the UI thread; catalog/source changes are checked before apply.</summary>
	public Task<BookImportReview> ReviewImportAsync(IReadOnlyList<string> paths, CancellationToken cancellationToken = default)
	{
		var (activeStore, activeLocation) = this.GetActiveBook();
		return BookImportService.ReviewFilesAsync(activeStore, activeLocation, paths, cancellationToken);
	}

	/// <summary>Commits only the reviewed actions, then reloads derived catalog state after success.</summary>
	public async Task<IReadOnlyList<BookImportResult>> ApplyImportAsync(
		BookImportReview review, IReadOnlyList<BookImportDecision> decisions, Guid deviceId, CancellationToken cancellationToken = default)
	{
		await this.mutationLock.WaitAsync(cancellationToken).ConfigureAwait(false);
		try
		{
			var (activeStore, activeLocation) = this.GetActiveBook();
			IReadOnlyList<BookImportResult> result = await BookImportService.ApplyReviewAsync(
				activeStore, activeLocation, review, decisions, deviceId, cancellationToken).ConfigureAwait(false);
			await this.ReloadAsync(CancellationToken.None).ConfigureAwait(false);
			return result;
		}
		finally
		{
			this.mutationLock.Release();
		}
	}

	/// <summary>Loads a read-only comparison without importing or resolving either source.</summary>
	public async Task<SongVersionComparison> CompareImportAsync(
		BookImportReview review, Guid itemId, Guid candidateSheetId, CancellationToken cancellationToken = default)
	{
		var (activeStore, activeLocation) = this.GetActiveBook();
		string currentJson = await activeStore.ReadDatabaseJsonAsync(activeLocation, cancellationToken).ConfigureAwait(false);
		if (this.Database!.Id != review.BookId || currentJson != review.ExpectedCatalog)
		{
			throw new BookStoreConcurrencyException();
		}

		ChordDatabase reviewed = DatabaseJson.Deserialize(review.ExpectedCatalog);
		BookImportItem item = review.Items.Single(value => value.Id == itemId);
		BookImportCandidate candidate = item.Candidates.Single(value => value.SheetId == candidateSheetId);
		if (!candidate.CanCompare)
		{
			throw new InvalidOperationException("This song has no sheet to compare. You can still add the incoming sheet.");
		}

		SongVersionSide left = candidate.IsIncoming
			? await ReadIncomingSideAsync(review, review.Items.Single(value => value.Id == candidate.SheetId), cancellationToken).ConfigureAwait(false)
			: await SongVersionComparisonService.ReadSideAsync(
				activeStore,
				activeLocation,
				reviewed.SongFiles.Single(file => file.Id == candidate.SheetId),
				cancellationToken).ConfigureAwait(false);
		SongVersionSide right = await ReadIncomingSideAsync(review, item, cancellationToken).ConfigureAwait(false);
		return new(review.BookId, candidate.SongId, review.ExpectedCatalog, left, right, canResolve: false);
	}

	/// <summary>Creates a song through the shared atomic import pipeline, then refreshes the active catalog.</summary>
	public Task<Guid> CreateSongAsync(
		string title,
		IReadOnlyList<string> artists,
		IReadOnlyList<string> tags,
		string text,
		Guid deviceId,
		CancellationToken cancellationToken = default)
		=> this.CreateSongAsync(new SongEditMetadata(title, artists, tags), text, deviceId, cancellationToken);

	/// <summary>Creates text and explicitly edited catalog metadata in a single import transaction.</summary>
	public async Task<Guid> CreateSongAsync(
		SongEditMetadata metadata, string text, Guid deviceId, CancellationToken cancellationToken = default)
	{
		SongMetadataValidation.Validate(metadata.Scalars);
		await this.mutationLock.WaitAsync(cancellationToken).ConfigureAwait(false);
		try
		{
			(IBookStore activeStore, BookLocation activeLocation) = this.GetActiveBook();
			BookImportResult result = await BookImportService.CreateSongAsync(
				activeStore,
				activeLocation,
				metadata.Title,
				metadata.Artists,
				metadata.Tags,
				text,
				deviceId,
				metadata.Scalars,
				metadata.AddToSetlists,
				cancellationToken)
				.ConfigureAwait(false);
			await this.ReloadAsync(CancellationToken.None).ConfigureAwait(false);
			return result.SongId;
		}
		finally
		{
			this.mutationLock.Release();
		}
	}

	/// <summary>Suggests a distinct name across active and archived setlists.</summary>
	public string GetDuplicateSetlistName(Guid setlistId)
	{
		ChordDatabase database = this.Database ?? throw new InvalidOperationException("No book is open.");
		string prefix = "Copy of " + database.Setlists.Single(item => item.Id == setlistId).Name;
		HashSet<string> names = new(database.Setlists.Select(item => item.Name), StringComparer.OrdinalIgnoreCase);
		string name = prefix;
		for (int number = 2; names.Contains(name); number++)
		{
			name = $"{prefix} ({number})";
		}

		return name;
	}

	/// <summary>Creates an independent active setlist with new occurrence identities and the same songs.</summary>
	public async Task<Guid> DuplicateSetlistAsync(
		Guid setlistId, string name, Guid deviceId, CancellationToken cancellationToken = default)
	{
		ArgumentException.ThrowIfNullOrWhiteSpace(name);
		Guid id = Guid.Empty;
		await this.MutateMetadataAsync(
			(database, now) =>
			{
				Setlist source = database.Setlists.Single(item => item.Id == setlistId);
				Setlist copy = SetlistEdit.Duplicate(source, name, deviceId, now);
				database.Setlists.Add(copy);
				id = copy.Id;
			},
			deviceId,
			cancellationToken).ConfigureAwait(false);
		return id;
	}

	public SetlistEdit GetSetlistEdit(Guid setlistId)
	{
		ChordDatabase database = this.Database ?? throw new InvalidOperationException("No book is open.");
		return new(database.Id, database.Setlists.Single(item => item.Id == setlistId));
	}

	public Task SaveSetlistEditAsync(SetlistEdit draft, Guid deviceId, CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(draft);
		cancellationToken.ThrowIfCancellationRequested();
		Task result;
		if (!draft.HasChanges)
		{
			_ = draft.Validate(this.Database ?? throw new InvalidOperationException("No book is open."));
			result = Task.CompletedTask;
		}
		else
		{
			result = this.MutateMetadataAsync(
				(database, now) =>
				{
					Setlist current = draft.Validate(database);
					if (draft.DeleteRequested)
					{
						database.Setlists.Remove(current);
						AddTombstone(database, current.Id, nameof(Setlist), current.Revision, deviceId, now);
					}
					else
					{
						draft.Apply(current, deviceId, now);
					}
				},
				deviceId,
				cancellationToken);
		}

		return result;
	}

	/// <summary>Moves an occurrence to an absolute one-based position, preserving every entry identity.</summary>
	public Task SetSetlistEntryPositionAsync(Guid setlistId, Guid entryId, int position, Guid deviceId, CancellationToken cancellationToken = default)
		=> this.MutateMetadataAsync(
			(database, now) =>
			{
				Setlist setlist = database.Setlists.Single(item => item.Id == setlistId);
				if (position < 1 || position > setlist.Entries.Count)
				{
					throw new ArgumentOutOfRangeException(nameof(position), $"Enter a position from 1 to {setlist.Entries.Count}.");
				}

				SetlistEntry entry = setlist.Entries.Single(item => item.Id == entryId);
				setlist.Entries.Remove(entry);
				setlist.Entries.Insert(position - 1, entry);
				setlist.Revision = NextRevision(setlist.Revision, deviceId, now);
			},
			deviceId,
			cancellationToken,
			refreshSongs: false);

	/// <summary>Saves a permutation of the existing entry IDs after native drag-and-drop reordering.</summary>
	public Task SetSetlistOrderAsync(Guid setlistId, IReadOnlyList<Guid> entryIds, Guid deviceId, CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(entryIds);
		return this.MutateMetadataAsync(
			(database, now) =>
			{
				Setlist setlist = database.Setlists.Single(item => item.Id == setlistId);
				Dictionary<Guid, SetlistEntry> entries = setlist.Entries.ToDictionary(entry => entry.Id);
				if (entryIds.Count != entries.Count || entryIds.Distinct().Count() != entries.Count || !entryIds.ToHashSet().SetEquals(entries.Keys))
				{
					throw new InvalidOperationException("The setlist entries changed. Reopen the setlist before reordering it.");
				}

				setlist.Entries.Clear();
				setlist.Entries.AddRange(entryIds.Select(id => entries[id]));
				setlist.Revision = NextRevision(setlist.Revision, deviceId, now);
			},
			deviceId,
			cancellationToken,
			refreshSongs: false);
	}

	/// <summary>Captures the selected songs' tag union as a detached edit draft using catalog data only.</summary>
	public CatalogValueSelection GetSongTagSelection(IReadOnlyList<Guid> songIds)
	{
		ArgumentNullException.ThrowIfNull(songIds);
		Song[] songs = this.GetSelectedSongs(songIds);
		return new(this.GetMetadataValueSuggestions().GetValues("tag"), songs.SelectMany(song => song.Tags), multiple: true);
	}

	/// <summary>Sets the same tag set on distinct selected songs in one catalog-only commit, preserving source bytes.</summary>
	public async Task<int> SetSongTagsAsync(
		IReadOnlyList<Guid> songIds, IReadOnlyList<string> tags, Guid deviceId, CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(songIds);
		ArgumentNullException.ThrowIfNull(tags);
		CatalogValueSelection values = new([], tags.Select(value => value.Trim().Normalize()), multiple: true);
		await this.mutationLock.WaitAsync(cancellationToken).ConfigureAwait(false);
		try
		{
			var (activeStore, activeLocation) = this.GetActiveBook();
			ChordDatabase database = this.Database!;
			string expectedJson = this.committedJson!;
			try
			{
				Song[] selected = this.GetSelectedSongs(songIds);

				List<Song> changed = [];
				DateTimeOffset now = DateTimeOffset.UtcNow;
				foreach (Song song in selected)
				{
					HashSet<string> current = new(song.Tags.Select(value => value.Trim().Normalize()), StringComparer.OrdinalIgnoreCase);
					if (song.Tags.Count != values.Values.Count || !current.SetEquals(values.Values))
					{
						song.Tags = [.. values.Values];
						song.Revision = NextRevision(song.Revision, deviceId, now);
						changed.Add(song);
					}
				}

				if (changed.Count > 0)
				{
					database.Revision = NextRevision(database.Revision, deviceId, now);
					this.committedJson = await activeStore.CommitMetadataAsync(activeLocation, expectedJson, database, cancellationToken)
						.ConfigureAwait(false);
					HashSet<Guid> changedIds = [.. changed.Select(song => song.Id)];
					ILookup<Guid, SongFile> files = database.SongFiles.Where(file => changedIds.Contains(file.SongId)).ToLookup(file => file.SongId);
					foreach (Song song in changed)
					{
						this.RefreshSongCatalog(song, files[song.Id]);
					}
				}

				return changed.Count;
			}
			catch
			{
				this.SetDatabase(DatabaseJson.Deserialize(expectedJson));
				throw;
			}
		}
		finally
		{
			this.mutationLock.Release();
		}
	}

	/// <summary>Archives or restores a selection of songs without modifying their files or setlist occurrences.</summary>
	public Task SetSongsArchivedAsync(IReadOnlyList<Guid> songIds, bool archived, Guid deviceId, CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(songIds);
		return this.MutateMetadataAsync(
			(database, now) =>
			{
				Dictionary<Guid, Song> songs = database.Songs.ToDictionary(song => song.Id);
				foreach (Guid id in songIds.Distinct())
				{
					Song song = songs[id];
					song.IsArchived = archived;
					song.Revision = NextRevision(song.Revision, deviceId, now);
				}
			},
			deviceId,
			cancellationToken,
			refreshSongs: true);
	}

	/// <summary>Permanently deletes an archived setlist, retaining a synchronization tombstone.</summary>
	public Task DeleteArchivedSetlistAsync(Guid setlistId, Guid deviceId, CancellationToken cancellationToken = default)
		=> this.MutateMetadataAsync(
			(database, now) =>
			{
				Setlist setlist = database.Setlists.Single(item => item.Id == setlistId);
				if (!setlist.IsArchived)
				{
					throw new InvalidOperationException("Archive the setlist before permanently deleting it.");
				}

				database.Setlists.Remove(setlist);
				AddTombstone(database, setlist.Id, nameof(Setlist), setlist.Revision, deviceId, now);
			},
			deviceId,
			cancellationToken);

	/// <summary>Deletes only archived songs, their managed files, and all references in one staged commit.</summary>
	public async Task DeleteArchivedSongsAsync(IReadOnlyList<Guid> songIds, Guid deviceId, CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(songIds);
		HashSet<Guid> ids = [.. songIds];
		await this.mutationLock.WaitAsync(cancellationToken).ConfigureAwait(false);
		string expectedJson = this.committedJson!;
		try
		{
			(IBookStore activeStore, BookLocation activeLocation) = this.GetActiveBook();
			ChordDatabase database = this.Database!;
			Dictionary<Guid, Song> songsById = database.Songs.ToDictionary(song => song.Id);
			Song[] songs = [.. ids.Select(id => songsById[id])];
			if (songs.Any(song => !song.IsArchived))
			{
				throw new InvalidOperationException("Every selected song must be archived before permanent deletion.");
			}

			DateTimeOffset now = DateTimeOffset.UtcNow;
			await using IStagedBookWrite write = await activeStore.StageWriteAsync(activeLocation, expectedJson, cancellationToken).ConfigureAwait(false);
			foreach (SongFile file in database.SongFiles.Where(file => ids.Contains(file.SongId)))
			{
				await write.DeleteManagedAssetAsync(file.Id, cancellationToken).ConfigureAwait(false);
				AddTombstone(database, file.Id, nameof(SongFile), file.Revision, deviceId, now);
			}

			foreach (SongInstrumentSetting setting in database.SongInstrumentSettings.Where(item => ids.Contains(item.SongId)))
			{
				AddTombstone(database, setting.Id, nameof(SongInstrumentSetting), setting.Revision, deviceId, now);
			}

			foreach (Setlist setlist in database.Setlists)
			{
				if (setlist.Entries.RemoveAll(entry => ids.Contains(entry.SongId)) > 0)
				{
					setlist.Revision = NextRevision(setlist.Revision, deviceId, now);
				}
			}

			foreach (Song song in songs)
			{
				AddTombstone(database, song.Id, nameof(Song), song.Revision, deviceId, now);
			}

			database.SongFiles.RemoveAll(file => ids.Contains(file.SongId));
			database.SongInstrumentSettings.RemoveAll(setting => ids.Contains(setting.SongId));
			database.Songs.RemoveAll(song => ids.Contains(song.Id));
			database.Revision = NextRevision(database.Revision, deviceId, now);
			string updatedJson = DatabaseJson.Serialize(database);
			await write.WriteDatabaseJsonAsync(updatedJson, cancellationToken).ConfigureAwait(false);
			await write.CommitAsync(cancellationToken).ConfigureAwait(false);

			this.SetDatabase(database);
			this.committedJson = updatedJson;
		}
		catch
		{
			if (expectedJson is not null)
			{
				this.SetDatabase(DatabaseJson.Deserialize(expectedJson));
			}

			throw;
		}
		finally
		{
			this.mutationLock.Release();
		}
	}

	/// <summary>Loads song metadata and an optional editable text file with an optimistic concurrency revision.</summary>
	public Task<SongEditDocument> GetSongEditAsync(Guid songId, CancellationToken cancellationToken = default)
		=> this.GetSongEditCoreAsync(songId, null, cancellationToken);

	/// <summary>Loads a selected active sheet without changing the song's default display order.</summary>
	public Task<SongEditDocument> GetSongFileEditAsync(Guid songId, Guid fileId, CancellationToken cancellationToken = default)
		=> this.GetSongEditCoreAsync(songId, fileId, cancellationToken);

	/// <summary>Saves explicit catalog edits and changed text together, refusing to overwrite a newer edit.</summary>
	public Task SaveSongEditAsync(
		SongEditDocument original,
		string title,
		IReadOnlyList<string> artists,
		IReadOnlyList<string> tags,
		string? text,
		Guid deviceId,
		CancellationToken cancellationToken = default)
		=> this.SaveSongEditAsync(original, new SongEditMetadata(title, artists, tags), text, deviceId, cancellationToken);

	/// <summary>Saves explicit catalog fields and the exact editor buffer in one transaction.</summary>
	public async Task<IReadOnlyList<string>> SaveSongEditAsync(
		SongEditDocument original,
		SongEditMetadata metadata,
		string? text,
		Guid deviceId,
		CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(original);
		ArgumentNullException.ThrowIfNull(metadata);
		SongMetadataValidation.Validate(metadata.Scalars, original.Metadata);
		ArgumentException.ThrowIfNullOrWhiteSpace(metadata.Title);
		ArgumentNullException.ThrowIfNull(metadata.Artists);
		ArgumentNullException.ThrowIfNull(metadata.Tags);
		await this.mutationLock.WaitAsync(cancellationToken).ConfigureAwait(false);
		string expectedJson = this.committedJson!;
		try
		{
			(IBookStore activeStore, BookLocation activeLocation) = this.GetActiveBook();
			ChordDatabase database = this.Database!;
			Song song = database.Songs.Single(item => item.Id == original.SongId);
			if (song.Revision.Revision != original.Revision)
			{
				throw new InvalidOperationException("This song changed while the editor was open. Reopen it before saving.");
			}

			DateTimeOffset now = DateTimeOffset.UtcNow;
			List<string> warnings = [];
			SongFile? editedFile = original.Text is not null && text is not null ? database.SongFiles.Single(item => item.Id == original.FileId) : null;
			bool changedText = original.Text is not null && text is not null && !StringComparer.Ordinal.Equals(original.Text, text);
			byte[] bytes = [];
			SongFileAnalysis? analysis = null;
			if (editedFile is not null && changedText)
			{
				Encoding encoding = GetTextEncoding(editedFile);
				byte[] preamble = editedFile.ByteOrderMark == ByteOrderMarkKind.None ? [] : encoding.GetPreamble();
				bytes = [.. preamble, .. encoding.GetBytes(text!)];
				analysis = SongFileAnalyzer.Analyze(bytes, editedFile.RelativePath);
				if (analysis.MediaKind != MediaKind.Text || analysis.SourceFormat == SourceFormat.OpenSongXml)
				{
					throw new InvalidOperationException("The text editor supports ChordPro, chord-over-text, and mixed song text.");
				}

				warnings.AddRange(SongEditorWarnings.Get(analysis));
				warnings.AddRange(SourceMetadataReconciliation.Apply(song, analysis).Select(conflict =>
					$"{conflict.Field}: kept the independent catalog value '{conflict.CatalogValue}'; source contains '{conflict.SourceValue}'."));
			}

			await using IStagedBookWrite? write = changedText
				? await activeStore.StageWriteAsync(activeLocation, expectedJson, cancellationToken).ConfigureAwait(false)
				: null;
			if (write is not null)
			{
				SongFile file = database.SongFiles.Single(item => item.Id == original.FileId);
				using Stream existing = await activeStore.OpenManagedAssetAsync(activeLocation, file.Id, cancellationToken).ConfigureAwait(false);
				string existingHash = Convert.ToHexStringLower(await SHA256.HashDataAsync(existing, cancellationToken).ConfigureAwait(false));
				if (!StringComparer.Ordinal.Equals(existingHash, original.ContentHash))
				{
					throw new InvalidOperationException("The song file changed outside the editor. Reopen it before saving.");
				}

				write.VerifyOriginalAssets = true;
				file.ContentHash = SongFileAnalyzer.Hash(bytes);
				file.ContentRevision++;
				file.SourceFormat = analysis!.SourceFormat;
				file.AnalysisVersion = SongFileAnalyzer.CurrentAnalysisVersion;
				file.AnalysisFailure = null;
				file.ObservedLength = bytes.Length;
				file.ObservedWriteUtc = now;
				file.Revision = NextRevision(file.Revision, deviceId, now);

				using MemoryStream content = new(bytes);
				await write.WriteManagedAssetAsync(file.Id, file.RelativePath, content, cancellationToken).ConfigureAwait(false);
			}

			metadata.ApplyTo(song, original);
			SetlistMembership.AddToSetlists(database, metadata.AddToSetlists, [song.Id], deviceId, now);

			song.Revision = NextRevision(song.Revision, deviceId, now);
			database.Revision = NextRevision(database.Revision, deviceId, now);
			string updatedJson;
			if (write is null)
			{
				updatedJson = await activeStore.CommitMetadataAsync(activeLocation, expectedJson, database, cancellationToken).ConfigureAwait(false);
			}
			else
			{
				updatedJson = DatabaseJson.Serialize(database);
				await write.WriteDatabaseJsonAsync(updatedJson, cancellationToken).ConfigureAwait(false);
				await write.CommitAsync(cancellationToken).ConfigureAwait(false);
			}

			this.RefreshSongCatalog(song);
			this.committedJson = updatedJson;
			return warnings;
		}
		catch
		{
			if (expectedJson is not null)
			{
				this.SetDatabase(DatabaseJson.Deserialize(expectedJson));
			}

			throw;
		}
		finally
		{
			this.mutationLock.Release();
		}
	}

	#endregion

	#region Internal Methods

	internal void ValidateImportReview(BookImportReview review)
	{
		if (this.Database?.Id != review.BookId || this.committedJson != review.ExpectedCatalog)
		{
			throw new BookStoreConcurrencyException();
		}
	}

	#endregion

	#region Private Methods

	private static async Task<SongVersionSide> ReadIncomingSideAsync(BookImportReview review, BookImportItem item, CancellationToken cancellationToken)
	{
		string? text = null;
		if (item.Analysis.MediaKind == MediaKind.Text)
		{
			await using Stream source = review.OpenCapturedSource(item.Id);
			text = await SongVersionComparisonService.ReadTextAsync(
				source,
				item.Analysis.TextEncoding,
				item.ContentHash,
				cancellationToken).ConfigureAwait(false);
		}

		return new(item.Id, item.Name, item.Analysis.MediaKind, DateTimeOffset.UtcNow, false, null, item.ContentHash, text) { IsIncoming = true };
	}

	private static Encoding GetTextEncoding(SongFile file)
		=> Encoding.GetEncoding(file.TextEncoding ?? "utf-8", EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);

	private static void AddTombstone(ChordDatabase database, Guid id, string type, RevisionStamp revision, Guid deviceId, DateTimeOffset now)
		=> database.Tombstones.Add(new Tombstone { EntityId = id, EntityType = type, Revision = NextRevision(revision, deviceId, now) });

	private async Task<SongEditDocument> GetSongEditCoreAsync(Guid songId, Guid? fileId, CancellationToken cancellationToken)
	{
		(IBookStore activeStore, BookLocation activeLocation) = this.GetActiveBook();
		ChordDatabase database = this.Database ?? throw new InvalidOperationException("No book is open.");
		Song song = database.Songs.Single(item => item.Id == songId);
		SongFile? file = fileId is Guid selectedId
			? database.SongFiles.SingleOrDefault(item => item.Id == selectedId && item.SongId == songId && !item.IsArchived && item.RecoveryVersion is null)
				?? throw new InvalidOperationException("This version is read-only. Open Manage Sheets to view or compare it.")
			: this.GetOrderedSongFiles(songId).FirstOrDefault(item => !item.IsArchived && item.RecoveryVersion is null);
		string? text = null;
		string? hash = null;
		if (file is { MediaKind: MediaKind.Text, RecoveryVersion: null } && file.SourceFormat != SourceFormat.OpenSongXml)
		{
			using Stream stream = await activeStore.OpenManagedAssetAsync(activeLocation, file.Id, cancellationToken).ConfigureAwait(false);
			using MemoryStream bytes = new();
			await stream.CopyToAsync(bytes, cancellationToken).ConfigureAwait(false);
			hash = SongFileAnalyzer.Hash(bytes.ToArray());
			bytes.Position = 0;
			using StreamReader reader = new(bytes, GetTextEncoding(file), detectEncodingFromByteOrderMarks: true);
			text = await reader.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
		}

		Dictionary<string, IReadOnlyList<string>> metadata = SongMetadata.Enumerate(song)
			.ToDictionary(pair => pair.Key, pair => (IReadOnlyList<string>)[.. pair.Value], StringComparer.Ordinal);
		if (!song.MetadataOverrides.ContainsKey("tempo") && song.MetronomeOverride?.BeatsPerMinute is int tempo)
		{
			metadata["tempo"] = [tempo.ToString(System.Globalization.CultureInfo.InvariantCulture)];
		}

		if (!metadata.ContainsKey("tempo"))
		{
			string[] sourceTempo = [.. GetCatalogColumnValues(song, "bpm", "tempos")];
			if (sourceTempo.Length > 0)
			{
				metadata["tempo"] = sourceTempo;
			}
		}

		if (!metadata.ContainsKey("key") && metadata.TryGetValue("keys", out IReadOnlyList<string>? keys))
		{
			metadata["key"] = keys;
		}

		if (song.DurationSeconds is int duration && !metadata.ContainsKey("duration"))
		{
			metadata["duration"] = [duration.ToString(System.Globalization.CultureInfo.InvariantCulture)];
		}

		return new(song.Id, song.Revision.Revision, song.Title, [.. song.Artists], [.. song.Tags], file?.Id, hash, text) { Metadata = metadata };
	}

	private Song[] GetSelectedSongs(IReadOnlyList<Guid> songIds)
	{
		ChordDatabase database = this.Database ?? throw new InvalidOperationException("No book is open.");
		HashSet<Guid> ids = [.. songIds];
		Song[] songs = [.. database.Songs.Where(song => ids.Contains(song.Id))];
		if (songs.Length != ids.Count)
		{
			throw new InvalidOperationException("The selected songs changed. Select the songs again before editing tags.");
		}

		return songs;
	}

	#endregion
}
