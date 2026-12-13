#region Using Directives

using Menees.Chords.Book.Application;
using Menees.Chords.Db;

#endregion

namespace Menees.Chords.Book.Maui;

public sealed partial class BookSession
{
	#region Public Methods

	public Task<SongFileOpenResult> OpenSongFileAsync(string path, CancellationToken cancellationToken = default)
		=> Task.Run(() => SongFileOpening.OpenAsync(this.application, path, this.DeviceId, cancellationToken), cancellationToken);

	public Task<BookImportReview> ReviewImportAsync(IReadOnlyList<string> paths, CancellationToken cancellationToken = default)
		=> Task.Run(() => this.application.ReviewImportAsync(paths, cancellationToken), cancellationToken);

	public async Task<IReadOnlyList<BookImportResult>> ApplyImportAsync(
		BookImportReview review, IReadOnlyList<BookImportDecision> decisions, CancellationToken cancellationToken = default)
	{
		IReadOnlyList<BookImportResult> results = await Task.Run(
			() => this.application.ApplyImportAsync(review, decisions, this.DeviceId, cancellationToken), cancellationToken).ConfigureAwait(true);
		this.RecordImportedSongs(review.BookId, results.Select(result => result.SongId));
		return results;
	}

	public Task<SongVersionComparison> CompareImportAsync(
		BookImportReview review, Guid itemId, Guid candidateId, CancellationToken cancellationToken = default)
		=> Task.Run(() => this.application.CompareImportAsync(review, itemId, candidateId, cancellationToken), cancellationToken);

	public Task<string> CreateIntegrityReportAsync(CancellationToken cancellationToken = default)
	{
		(FileSystemBookStore activeStore, BookLocation activeLocation) = this.GetActiveBook();
		string? directory = this.DirectoryPath;
		return Task.Run(
			async () =>
			{
				BookValidationReport report = await BookValidator.ValidateFolderAsync(activeStore, activeLocation, cancellationToken).ConfigureAwait(false);
				return BookIntegrityReport.Format(report, directory);
			},
			cancellationToken);
	}

	public SetlistEdit GetSetlistEdit(Guid setlistId) => this.application.GetSetlistEdit(setlistId);

	public Task SaveSetlistEditAsync(SetlistEdit draft, CancellationToken cancellationToken = default)
		=> Task.Run(() => this.application.SaveSetlistEditAsync(draft, this.DeviceId, cancellationToken), cancellationToken);

	public SetlistEntrySettings GetSetlistEntrySettings(Guid setlistId, Guid entryId)
		=> this.application.GetSetlistEntrySettings(setlistId, entryId);

	public Task SaveSetlistEntrySettingsAsync(
		SetlistEntrySettings original, Guid? fileId, int? transpose, Guid? instrumentId, CancellationToken cancellationToken = default)
		=> Task.Run(
			() => this.application.SaveSetlistEntrySettingsAsync(original, fileId, transpose, instrumentId, this.DeviceId, cancellationToken),
			cancellationToken);

	public IReadOnlyList<BookSongGroup> GroupSongs(IReadOnlyList<Guid> songIds, string field)
		=> this.application.GroupSongs(songIds, field);

	public IReadOnlyList<SongRow> SortSongs(IReadOnlyList<SongRow> songs, string field, bool descending)
	{
		IReadOnlyDictionary<Guid, DateTimeOffset>? accessTimes = null;
		if (field == "accessed")
		{
			this.EnsureRecentHistory();
			accessTimes = this.history.AccessedUtc;
		}

		Dictionary<Guid, SongRow> rows = songs.ToDictionary(song => song.Id);
		Guid[] songIds = [.. songs.Select(song => song.Id)];
		return (SongRow[])[.. this.application.SortSongs(songIds, field, descending, accessTimes).Select(id => rows[id])];
	}

	public IReadOnlyList<CustomTabCatalogItem> GetCustomTabs() => this.application.GetCustomTabs();

	public Task<Guid> SaveCustomTabAsync(CustomTabEdit draft, CancellationToken cancellationToken = default)
		=> Task.Run(
			() => this.application.SaveCustomTabAsync(
				draft.Id,
				draft.Name,
				draft.Search,
				draft.GroupBy,
				draft.SortBy,
				draft.SortDescending,
				this.DeviceId,
				cancellationToken),
			cancellationToken);

	public Task DeleteCustomTabAsync(Guid id, CancellationToken cancellationToken = default)
		=> Task.Run(() => this.application.DeleteCustomTabAsync(id, this.DeviceId, cancellationToken), cancellationToken);

	public Task<BookReconcilePreview> PreviewReconcileAsync(CancellationToken cancellationToken = default)
		=> Task.Run(
		() =>
		{
			(FileSystemBookStore activeStore, BookLocation activeLocation) = this.GetActiveBook();
			return activeStore.PreviewReconcileAsync(activeLocation, this.DeviceId, cancellationToken);
		},
		cancellationToken);

	public Task<BookReconcileResult> ApplyReconcileAsync(
		BookReconcilePreview preview,
		IReadOnlySet<string> useSourceValues,
		CancellationToken cancellationToken = default)
		=> Task.Run(
		async () =>
		{
			(FileSystemBookStore activeStore, _) = this.GetActiveBook();
			BookReconcileResult result = await activeStore.ApplyReconcileAsync(preview, useSourceValues, cancellationToken).ConfigureAwait(false);
			await this.application.ReloadAsync(CancellationToken.None).ConfigureAwait(false);
			return result;
		},
		cancellationToken);

	public Task<Guid> CreateSongAsync(
		string title,
		IReadOnlyList<string> artists,
		IReadOnlyList<string> tags,
		string text,
		CancellationToken cancellationToken = default)
		=> Task.Run(() => this.application.CreateSongAsync(title, artists, tags, text, this.DeviceId, cancellationToken), cancellationToken);

	public IReadOnlyList<SongFileCatalogItem> GetSongFiles(Guid songId)
		=> this.application.GetSongFiles(songId);

	public CatalogValueSelection GetSongTagSelection(IReadOnlyList<Guid> songIds) => this.application.GetSongTagSelection(songIds);

	public Task<int> SetSongTagsAsync(IReadOnlyList<Guid> songIds, IReadOnlyList<string> tags, CancellationToken cancellationToken = default)
		=> Task.Run(() => this.application.SetSongTagsAsync(songIds, tags, this.DeviceId, cancellationToken), cancellationToken);

	public BookMetadataValueIndex GetMetadataValueSuggestions() => this.application.GetMetadataValueSuggestions();

	public Task<SongVersionComparison> CompareSongVersionsAsync(
		Guid songId, Guid leftId, Guid rightId, CancellationToken cancellationToken = default)
		=> Task.Run(() => this.application.CompareSongVersionsAsync(songId, leftId, rightId, cancellationToken), cancellationToken);

	public Task ResolveSongVersionsAsync(
		SongVersionComparison comparison, SongVersionChoice choice, CancellationToken cancellationToken = default)
		=> Task.Run(() => this.application.ResolveSongVersionsAsync(comparison, choice, this.DeviceId, cancellationToken), cancellationToken);

	public async Task<int> ImportSongFilesAsync(Guid songId, IReadOnlyList<string> paths, CancellationToken cancellationToken = default)
	{
		Guid bookId = this.Database!.Id;
		int count = await Task.Run(
			() => this.application.ImportSongFilesAsync(songId, paths, this.DeviceId, cancellationToken), cancellationToken).ConfigureAwait(true);
		if (count > 0)
		{
			this.RecordImportedSongs(bookId, (Guid[])[songId]);
		}

		return count;
	}

	public Task<Guid> DuplicateSongFileAsync(Guid songId, Guid fileId, CancellationToken cancellationToken = default)
		=> Task.Run(() => this.application.DuplicateSongFileAsync(songId, fileId, this.DeviceId, cancellationToken), cancellationToken);

	public Task<Guid> CopySongFileToSongAsync(Guid songId, Guid fileId, Guid destinationId, CancellationToken cancellationToken = default)
		=> Task.Run(() => this.application.CopySongFileToSongAsync(songId, fileId, destinationId, this.DeviceId, cancellationToken), cancellationToken);

	public Task SetSongFilePositionAsync(Guid songId, Guid fileId, int position, CancellationToken cancellationToken = default)
		=> Task.Run(() => this.application.SetSongFilePositionAsync(songId, fileId, position, this.DeviceId, cancellationToken), cancellationToken);

	public Task SetSongFileArchivedAsync(Guid songId, Guid fileId, bool archived, CancellationToken cancellationToken = default)
		=> Task.Run(() => this.application.SetSongFileArchivedAsync(songId, fileId, archived, this.DeviceId, cancellationToken), cancellationToken);

	public Task RenameSongFileAsync(Guid songId, Guid fileId, string name, CancellationToken cancellationToken = default)
		=> Task.Run(() => this.application.RenameSongFileAsync(songId, fileId, name, this.DeviceId, cancellationToken), cancellationToken);

	public Task DeleteArchivedSongFileAsync(Guid songId, Guid fileId, CancellationToken cancellationToken = default)
		=> Task.Run(() => this.application.DeleteArchivedSongFileAsync(songId, fileId, this.DeviceId, cancellationToken), cancellationToken);

	public MetronomeSettings GetMetronomeSettings(Guid? id)
		=> this.application.GetMetronomeSettings(id);

	public Task SaveBookMetronomeAsync(MetronomeSettings settings, CancellationToken cancellationToken = default)
		=> Task.Run(() => this.application.SaveBookMetronomeAsync(settings, this.DeviceId, cancellationToken), cancellationToken);

	public Task SaveBookMetronomeAsync(MetronomeSettings settings, bool stopOnTransition, CancellationToken cancellationToken = default)
		=> Task.Run(() => this.application.SaveBookMetronomeAsync(settings, stopOnTransition, this.DeviceId, cancellationToken), cancellationToken);

	public Task SaveSongMetronomeAsync(Guid id, MetronomeSettings? settings, CancellationToken cancellationToken = default)
		=> this.application.SaveSongMetronomeAsync(id, settings, this.DeviceId, cancellationToken);

	public Task SetSetlistEntryPositionAsync(Guid setlistId, Guid entryId, int position, CancellationToken cancellationToken = default)
		=> Task.Run(() => this.application.SetSetlistEntryPositionAsync(setlistId, entryId, position, this.DeviceId, cancellationToken), cancellationToken);

	public Task SetSetlistOrderAsync(Guid setlistId, IReadOnlyList<Guid> entryIds, CancellationToken cancellationToken = default)
		=> Task.Run(() => this.application.SetSetlistOrderAsync(setlistId, entryIds, this.DeviceId, cancellationToken), cancellationToken);

	public Task SetSongsArchivedAsync(IReadOnlyList<Guid> ids, bool archived, CancellationToken cancellationToken = default)
		=> this.application.SetSongsArchivedAsync(ids, archived, this.DeviceId, cancellationToken);

	public Task DeleteArchivedSongsAsync(IReadOnlyList<Guid> ids, CancellationToken cancellationToken = default)
		=> this.application.DeleteArchivedSongsAsync(ids, this.DeviceId, cancellationToken);

	public Task DeleteArchivedSetlistAsync(Guid id, CancellationToken cancellationToken = default)
		=> this.application.DeleteArchivedSetlistAsync(id, this.DeviceId, cancellationToken);

	public Task<SongEditDocument> GetSongEditAsync(Guid id, CancellationToken cancellationToken = default)
		=> this.application.GetSongEditAsync(id, cancellationToken);

	public Task<SongEditDocument> GetSongFileEditAsync(Guid songId, Guid fileId, CancellationToken cancellationToken = default)
		=> Task.Run(() => this.application.GetSongFileEditAsync(songId, fileId, cancellationToken), cancellationToken);

	public Task<Guid> CreateSongAsync(SongEditMetadata metadata, string text, CancellationToken cancellationToken = default)
		=> Task.Run(() => this.application.CreateSongAsync(metadata, text, this.DeviceId, cancellationToken), cancellationToken);

	public Task<IReadOnlyList<string>> SaveSongEditAsync(
		SongEditDocument original, SongEditMetadata metadata, string? text, CancellationToken cancellationToken = default)
		=> Task.Run(() => this.application.SaveSongEditAsync(original, metadata, text, this.DeviceId, cancellationToken), cancellationToken);

	public Task SaveSongEditAsync(
		SongEditDocument original,
		string title,
		IReadOnlyList<string> artists,
		IReadOnlyList<string> tags,
		string? text,
		CancellationToken cancellationToken = default)
		=> this.application.SaveSongEditAsync(original, title, artists, tags, text, this.DeviceId, cancellationToken);
	#endregion

	#region Internal Methods

	internal Task SaveEditorDirectiveNamesAsync(Guid bookId, bool previous, bool useLongNames, CancellationToken cancellationToken = default)
		=> Task.Run(
			() => this.application.SaveEditorDirectiveNamesAsync(bookId, previous, useLongNames, this.DeviceId, cancellationToken),
			cancellationToken);

	#endregion
}
