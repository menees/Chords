#region Using Directives

using System.IO;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Menees.Chords.Book.Application;
using Menees.Chords.Db;

#endregion

namespace Menees.Chords.Book.Maui;

/// <summary>Owns the currently open native filesystem book.</summary>
public sealed partial class BookSession : IDisposable
{
	#region Private Data

	private const string DefaultBookName = "My ChordBook";
	private const string CurrentBookPreference = "ChordBook.CurrentBookPath";
	private const string DeviceIdPreference = "ChordBook.DeviceId";
	private const string RecentBooksPreference = "ChordBook.RecentBooks";
	private const int MaximumRecentBooks = 10;
	private const string DatabaseFileName = "database.json";
	private const string LegacyCompanyDirectory = "Bill Menees";
	private const string LegacyProductDirectory = "Menees.Chords.Book.Maui";
	private const string ManagedCompanyDirectory = "Menees";
	private const string ManagedProductDirectory = "ChordBook";
	private const string StagePattern = ".*.chordbook-stage-*";
	private const double AbandonedStageMinutes = 1;
	private readonly BookApplicationSession application;
	private readonly ConditionalWeakTable<SongCatalogItem, SongRow> songRows = [];
	private FileSystemBookStore? store;
	private BookLocation? location;
	private string? booksRoot;

	#endregion

	#region Public API

	public BookSession(BookApplicationSession application, Guid? deviceId = null)
	{
		this.application = application;
		this.historyJson.Converters.Add(new OffsetDateTimeJsonConverter(() => this.historyNeedsUpgrade = true));
		this.DeviceId = deviceId ?? GetOrCreateDeviceId();
		this.deviceSettings = LoadDeviceSettings(this.DeviceSettingsKey);
		this.EnabledNotations = this.LoadEnabledNotations();
		this.Input = new(application);
		this.SettingsTransfer = new(application);
	}

	public PerformanceInputService Input { get; }

	public SettingsTransferService SettingsTransfer { get; }

	public ChordDatabase? Database => this.application.Database;

	public string? DirectoryPath { get; private set; }

	public BookMetadataRefreshResult? LastMetadataRefresh { get; private set; }

	public Guid DeviceId { get; }

	public static IReadOnlyList<RecentBook> GetRecentBooks()
		=> (RecentBook[])[.. LoadRecentBooks().Where(book => File.Exists(Path.Combine(book.Path, DatabaseFileName)))];

	public void Dispose() => this.store?.Dispose();

	public async Task InitializeAsync(CancellationToken cancellationToken = default)
	{
		string nextBooksRoot = GetManagedBooksRoot();
		await Task.Run(() => PrepareManagedBooksRoot(nextBooksRoot, cancellationToken), cancellationToken).ConfigureAwait(false);
		this.booksRoot = nextBooksRoot;
		string? existing = GetInitialBookDirectory(nextBooksRoot);
		FileSystemBookStore nextStore = new(nextBooksRoot);
		BookLocation nextLocation = existing is null
			? await nextStore.CreateBookAsync(DefaultBookName, this.DeviceId, cancellationToken).ConfigureAwait(false)
			: await nextStore.OpenBookAsync(existing, cancellationToken).ConfigureAwait(false);
		await this.SwitchAsync(nextStore, nextLocation, cancellationToken).ConfigureAwait(false);
	}

	public async Task CreateAsync(string name, CancellationToken cancellationToken = default)
	{
		ArgumentException.ThrowIfNullOrWhiteSpace(name);
		string activeBooksRoot = this.booksRoot ?? throw new InvalidOperationException("ChordBook has not been initialized.");
		FileSystemBookStore nextStore = new(activeBooksRoot);
		BookLocation nextLocation;
		try
		{
			nextLocation = await nextStore.CreateBookAsync(name.Trim(), this.DeviceId, cancellationToken).ConfigureAwait(false);
		}
		catch
		{
			nextStore.Dispose();
			throw;
		}

		await this.SwitchAsync(nextStore, nextLocation, cancellationToken).ConfigureAwait(false);
	}

	public async Task OpenAsync(string directory, CancellationToken cancellationToken = default)
	{
		ArgumentException.ThrowIfNullOrWhiteSpace(directory);
		string fullPath = Path.GetFullPath(directory);
		FileSystemBookStore nextStore = new(Path.GetDirectoryName(fullPath)!);
		BookLocation nextLocation;
		try
		{
			nextLocation = await nextStore.OpenBookAsync(fullPath, cancellationToken).ConfigureAwait(false);
		}
		catch
		{
			nextStore.Dispose();
			throw;
		}

		await this.SwitchAsync(nextStore, nextLocation, cancellationToken).ConfigureAwait(false);
	}

	public Task CreateBackupAsync(string outputPath, CancellationToken cancellationToken = default)
	{
		if (!string.Equals(Path.GetExtension(outputPath), ".mcbbak", StringComparison.OrdinalIgnoreCase))
		{
			throw new ArgumentException("Choose a .mcbbak file for the backup.", nameof(outputPath));
		}

		return Task.Run(() => this.application.CreateBackupAsync(outputPath, cancellationToken), cancellationToken);
	}

	public async Task RestoreBackupAsNewAsync(string path, string name, CancellationToken cancellationToken = default)
	{
		ArgumentException.ThrowIfNullOrWhiteSpace(name);
		FileSystemBookStore nextStore = new(this.booksRoot ?? throw new InvalidOperationException("ChordBook has not been initialized."));
		BookLocation nextLocation;
		try
		{
			nextLocation = await Task.Run(
				async () =>
				{
					await using FileStream input = new(path, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 1, FileOptions.SequentialScan);
					return await BookBackup.RestoreAsNewAsync(nextStore, input, this.DeviceId, name.Trim(), cancellationToken).ConfigureAwait(false);
				},
				cancellationToken).ConfigureAwait(false);
		}
		catch
		{
			nextStore.Dispose();
			throw;
		}

		// The clone is now committed. Finish activating it even if cancellation arrives afterwards.
		await this.SwitchAsync(nextStore, nextLocation, CancellationToken.None).ConfigureAwait(false);
	}

	public async Task<string> ReplaceFromBackupAsync(BookBackupReview review, long expectedRevision, CancellationToken cancellationToken = default)
	{
		string directory = Path.Combine(
			Path.GetDirectoryName(this.booksRoot ?? throw new InvalidOperationException("ChordBook has not been initialized."))!,
			"Backups",
			review.BookId.ToString("D"));
		string safetyBackup = Path.Combine(directory, $"BeforeRestore-{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}.mcbbak");
		await Task.Run(
			async () =>
			{
				Directory.CreateDirectory(directory);
				await this.application.ReplaceFromBackupAsync(review, expectedRevision, safetyBackup, this.DeviceId, cancellationToken).ConfigureAwait(false);
				await this.UpgradeRestoredBookAsync(CancellationToken.None).ConfigureAwait(false);
			},
			cancellationToken).ConfigureAwait(false);
		this.RememberCurrentBook();
		return safetyBackup;
	}

	public async Task<int> ImportAsync(IReadOnlyList<string> sourcePaths, CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(sourcePaths);
		(FileSystemBookStore activeStore, BookLocation activeLocation) = this.GetActiveBook();
		Guid bookId = this.Database!.Id;
		IReadOnlyList<BookImportResult> results = await BookImportService.ImportFilesAsync(
			activeStore,
			activeLocation,
			sourcePaths,
			this.DeviceId,
			cancellationToken).ConfigureAwait(true);
		await this.application.ReloadAsync(CancellationToken.None).ConfigureAwait(true);
		this.RecordImportedSongs(bookId, results.Select(result => result.SongId));
		return results.Count;
	}

	public IReadOnlyList<SongRow> SearchSongs(string? query, bool includeArchived, CustomTabCatalogItem? savedTab = null)
	{
		IReadOnlyList<SongCatalogItem> matches = savedTab is null
			? this.application.Search(query, includeArchived)
			: this.application.SearchSavedTab(savedTab, query, includeArchived);
		return (SongRow[])[.. matches.Select(song => this.songRows.GetValue(song, static item => new(item)))];
	}

	public IReadOnlyList<SetlistRow> GetSetlists(bool includeArchived = false)
	{
		SetlistRow[] rows =
		[
			.. this.application.GetSetlists(includeArchived).Select(setlist => new SetlistRow(
				setlist.Id,
				setlist.Name,
				setlist.Date,
				setlist.Notes,
				setlist.EntryCount,
				setlist.KnownDurationCount,
				setlist.TotalDurationSeconds,
				setlist.IsArchived)),
		];
		return rows;
	}

	public IReadOnlyList<SetlistEntryRow> GetSetlistEntries(Guid setlistId, bool isEditing = false, SetlistEdit? draft = null)
	{
		IReadOnlyList<SetlistEntryCatalogItem> entries = this.application.GetSetlistEntries(setlistId, draft);
		SetlistEntryRow[] rows =
		[
			.. entries.Select((entry, index) => new SetlistEntryRow(
				entry.EntryId,
				new SongRow(entry.Song),
				index + 1,
				isEditing,
				index > 0,
				index + 1 < entries.Count,
				entry.Details)),
		];
		return rows;
	}

	public Task<Guid> CreateSetlistAsync(string name, CancellationToken cancellationToken = default)
		=> this.application.CreateSetlistAsync(name, this.DeviceId, cancellationToken);

	public Task RenameSetlistAsync(Guid setlistId, string name, CancellationToken cancellationToken = default)
		=> this.application.RenameSetlistAsync(setlistId, name, this.DeviceId, cancellationToken);

	public Task SetSetlistArchivedAsync(Guid setlistId, bool isArchived, CancellationToken cancellationToken = default)
		=> this.application.SetSetlistArchivedAsync(setlistId, isArchived, this.DeviceId, cancellationToken);

	public Task<Guid> AddSongToSetlistAsync(
		Guid setlistId,
		Guid songId,
		CancellationToken cancellationToken = default)
		=> this.application.AddSongToSetlistAsync(setlistId, songId, this.DeviceId, cancellationToken);

	public Task<IReadOnlyList<Guid>> AddSongsToSetlistAsync(
		Guid setlistId,
		IReadOnlyList<Guid> songIds,
		CancellationToken cancellationToken = default)
		=> this.application.AddSongsToSetlistAsync(setlistId, songIds, this.DeviceId, cancellationToken);

	public Task RemoveSetlistEntryAsync(
		Guid setlistId,
		Guid entryId,
		CancellationToken cancellationToken = default)
		=> this.application.RemoveSetlistEntryAsync(setlistId, entryId, this.DeviceId, cancellationToken);

	public Task MoveSetlistEntryAsync(
		Guid setlistId,
		Guid entryId,
		int offset,
		CancellationToken cancellationToken = default)
		=> this.application.MoveSetlistEntryAsync(setlistId, entryId, offset, this.DeviceId, cancellationToken);

	public Task OpenRecentAsync(RecentBook book, CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(book);
		return this.OpenAsync(book.Path, cancellationToken);
	}

	public async Task RenameAsync(string name, CancellationToken cancellationToken = default)
	{
		await this.application.RenameAsync(name, this.DeviceId, cancellationToken).ConfigureAwait(false);
		this.RememberCurrentBook();
	}

	public async Task<SongPresentation> GetPresentationAsync(
		Guid songId,
		Guid? setlistId = null,
		Guid? entryId = null,
		string? notationOverride = null,
		int transposeOffset = 0,
		Guid? instrumentOverride = null,
		Guid? sheetOverride = null,
		CancellationToken cancellationToken = default)
	{
		DeviceSettingsOverride? deviceOverride = this.deviceSettings;
		IReadOnlySet<string> enabledNotations = this.EnabledNotations;
		BookSongPresentation presentation = await Task.Run(
			() => this.application.GetPresentationAsync(
				songId,
				setlistId,
				entryId,
				null,
				notationOverride,
				transposeOffset,
				instrumentOverride,
				sheetOverride,
				deviceOverride,
				this.GetDeviceDisplayOverride(songId),
				cancellationToken,
				enabledNotations),
			cancellationToken).ConfigureAwait(false);
		string? pdfPath = null;
		if (presentation.MediaKind == MediaKind.Pdf && presentation.SongFileId is Guid fileId)
		{
			(FileSystemBookStore activeStore, BookLocation activeLocation) = this.GetActiveBook();
			SongFile file = this.Database!.SongFiles.Single(item => item.Id == fileId);
			pdfPath = Path.Combine(activeStore.GetDirectory(activeLocation), file.RelativePath);
		}

		string title = presentation.PerformanceDescription is null ? presentation.Title : presentation.Title + " · " + presentation.PerformanceDescription;
		return new(title, presentation.Html, pdfPath, presentation.SongFileId) { OriginalKey = presentation.OriginalKey };
	}

	#endregion

	#region Internal API

	internal (FileSystemBookStore Store, BookLocation Location) GetSyncBook() => this.GetActiveBook();

	internal async Task ReloadAfterSyncAsync(CancellationToken cancellationToken)
	{
		var (activeStore, activeLocation) = this.GetActiveBook();
		await LegacySheetNames.CleanAsync(activeStore, activeLocation, cancellationToken).ConfigureAwait(false);
		await this.application.ReloadAsync(cancellationToken).ConfigureAwait(false);
	}

	internal async Task DownloadCloudBookAsync(
		Sync.ICloudReplica replica,
		Guid expectedBookId,
		Sync.ReplicaStateStore states,
		string stagingDirectory,
		IProgress<Sync.BookSyncProgress> progress,
		bool replaceEmptyBook,
		int maximumConcurrentTransfers,
		CancellationToken cancellationToken)
	{
		string root = this.booksRoot ?? throw new InvalidOperationException("Open a book before downloading.");
		await Task.Run(() => RequireNewReplicaAsync(root, expectedBookId, cancellationToken), cancellationToken).ConfigureAwait(false);
		(FileSystemBookStore currentStore, BookLocation currentLocation) = this.GetActiveBook();
		string directory = currentStore.GetDirectory(currentLocation);
		string? expectedJson = replaceEmptyBook
			? await currentStore.ReadDatabaseJsonAsync(currentLocation, cancellationToken).ConfigureAwait(false)
			: null;
		FileSystemBookStore nextStore = new(root);
		BookLocation nextLocation;
		try
		{
			BookLocation? empty = replaceEmptyBook ? await nextStore.OpenBookAsync(directory, cancellationToken).ConfigureAwait(false) : null;
			nextLocation = await Task.Run(
				() => Sync.CloudBookDownloader.DownloadWithProgressAsync(
					nextStore,
					replica,
					this.DeviceId,
					states,
					stagingDirectory,
					progress,
					expectedBookId,
					maximumConcurrentTransfers,
					empty,
					expectedJson,
					cancellationToken),
				cancellationToken).ConfigureAwait(false);
		}
		catch
		{
			if (replaceEmptyBook)
			{
				BookLocation reopened = await nextStore.OpenBookAsync(directory, CancellationToken.None).ConfigureAwait(false);
				ChordDatabase actual = DatabaseJson.Deserialize(await nextStore.ReadDatabaseJsonAsync(reopened, CancellationToken.None).ConfigureAwait(false));
				if (actual.Id == expectedBookId)
				{
					await this.SwitchAsync(nextStore, reopened, CancellationToken.None).ConfigureAwait(false);
					throw;
				}
			}

			nextStore.Dispose();
			throw;
		}

		progress.Report(new("Opening the downloaded book…") { Phase = Sync.BookSyncPhase.Finishing });
		await this.SwitchAsync(nextStore, nextLocation, CancellationToken.None).ConfigureAwait(false);
	}

	#endregion

	#region Private Methods

	private static async Task RequireNewReplicaAsync(string root, Guid bookId, CancellationToken cancellationToken)
	{
		IEnumerable<string> directories = Directory.EnumerateDirectories(root)
			.Concat(GetRecentBooks().Select(book => book.Path)).Distinct(StringComparer.OrdinalIgnoreCase);
		foreach (string directory in directories)
		{
			cancellationToken.ThrowIfCancellationRequested();
			string catalog = Path.Combine(directory, DatabaseFileName);
			if (File.Exists(catalog))
			{
				ChordDatabase database = DatabaseJson.Deserialize(await File.ReadAllTextAsync(catalog, cancellationToken).ConfigureAwait(false));
				if (database.Id == bookId)
				{
					throw new InvalidOperationException($"This book already has a local copy. Open {directory} and use Sync Now to update it.");
				}
			}
		}
	}

	private static void CleanupAbandonedStages(string rootDirectory)
	{
		if (Directory.Exists(rootDirectory))
		{
			DateTime oldestActiveWrite = DateTime.UtcNow - TimeSpan.FromMinutes(AbandonedStageMinutes);
			foreach (string directory in Directory.EnumerateDirectories(rootDirectory, StagePattern, SearchOption.TopDirectoryOnly))
			{
				if (Directory.GetLastWriteTimeUtc(directory) < oldestActiveWrite && !File.Exists(Path.Combine(directory, ".moves")))
				{
					Directory.Delete(directory, recursive: true);
				}
			}
		}
	}

	private static void CopyDirectory(string source, string target, CancellationToken cancellationToken)
	{
		Directory.CreateDirectory(target);
		foreach (string sourceDirectory in Directory.EnumerateDirectories(source, "*", SearchOption.AllDirectories))
		{
			cancellationToken.ThrowIfCancellationRequested();
			Directory.CreateDirectory(Path.Combine(target, Path.GetRelativePath(source, sourceDirectory)));
		}

		foreach (string sourceFile in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
		{
			cancellationToken.ThrowIfCancellationRequested();
			string targetFile = Path.Combine(target, Path.GetRelativePath(source, sourceFile));
			File.Copy(sourceFile, targetFile, overwrite: true);
			File.SetLastWriteTimeUtc(targetFile, File.GetLastWriteTimeUtc(sourceFile));
		}
	}

	private static string? GetInitialBookDirectory(string booksRoot)
	{
		string? preferred = Preferences.Default.Get<string?>(CurrentBookPreference, null);
		string? result = preferred is not null && File.Exists(Path.Combine(preferred, DatabaseFileName))
			? preferred
			: Directory.EnumerateDirectories(booksRoot, "*", SearchOption.TopDirectoryOnly)
				.Where(directory => !Path.GetFileName(directory).StartsWith('.'))
				.Where(directory => File.Exists(Path.Combine(directory, DatabaseFileName)))
				.OrderBy(directory => directory, StringComparer.OrdinalIgnoreCase)
				.FirstOrDefault();
		return result;
	}

	private static string GetManagedBooksRoot()
		=> Path.Combine(
			Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
			ManagedCompanyDirectory,
			ManagedProductDirectory,
			"Books");

	private static void PrepareManagedBooksRoot(string booksRoot, CancellationToken cancellationToken)
	{
		string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
		string legacyBooksRoot = Path.Combine(
			localAppData,
			LegacyCompanyDirectory,
			LegacyProductDirectory,
			"Data",
			"Books");
		Directory.CreateDirectory(booksRoot);
		CleanupAbandonedStages(booksRoot);
		if (!StringComparer.OrdinalIgnoreCase.Equals(legacyBooksRoot, booksRoot) && Directory.Exists(legacyBooksRoot))
		{
			CleanupAbandonedStages(legacyBooksRoot);
			foreach (string source in Directory.EnumerateDirectories(legacyBooksRoot, "*", SearchOption.TopDirectoryOnly))
			{
				cancellationToken.ThrowIfCancellationRequested();
				if (File.Exists(Path.Combine(source, DatabaseFileName)))
				{
					string target = Path.Combine(booksRoot, Path.GetFileName(source));
					if (!File.Exists(Path.Combine(target, DatabaseFileName)))
					{
						CopyDirectory(source, target, cancellationToken);
					}
				}
			}
		}
	}

	private static Guid GetOrCreateDeviceId()
	{
		string? saved = Preferences.Default.Get<string?>(DeviceIdPreference, null);
		Guid result;
		if (Guid.TryParse(saved, out Guid parsed))
		{
			result = parsed;
		}
		else
		{
			result = Guid.NewGuid();
			Preferences.Default.Set(DeviceIdPreference, result.ToString("D"));
		}

		return result;
	}

	private static List<RecentBook> LoadRecentBooks()
	{
		string? json = Preferences.Default.Get<string?>(RecentBooksPreference, null);
		List<RecentBook>? result = null;
		if (!string.IsNullOrWhiteSpace(json))
		{
			try
			{
				result = JsonSerializer.Deserialize<List<RecentBook>>(json);
			}
			catch (JsonException)
			{
				// Ignore malformed local UI state. Opening a valid book rebuilds it.
			}
		}

		return result ?? [];
	}

	private (FileSystemBookStore Store, BookLocation Location) GetActiveBook()
		=> (this.store ?? throw new InvalidOperationException("No book is open."),
			this.location ?? throw new InvalidOperationException("No book is open."));

	private void RememberCurrentBook()
	{
		if (this.DirectoryPath is string path && this.Database is ChordDatabase database)
		{
			List<RecentBook> books = LoadRecentBooks();
			books.RemoveAll(book => StringComparer.OrdinalIgnoreCase.Equals(book.Path, path));
			books.Insert(0, new(database.Name, path));
			Preferences.Default.Set(RecentBooksPreference, JsonSerializer.Serialize(books.Take(MaximumRecentBooks)));
		}
	}

	private async Task UpgradeRestoredBookAsync(CancellationToken cancellationToken)
	{
		var (activeStore, activeLocation) = this.GetActiveBook();
		if (this.Database!.SchemaVersion == ChordDatabase.LegacySchemaVersion
			&& await BookChartMigration.UpgradeAsync(activeStore, activeLocation, this.DeviceId, cancellationToken).ConfigureAwait(false))
		{
			await this.application.ReloadAsync(CancellationToken.None).ConfigureAwait(false);
		}
	}

	private async Task SwitchAsync(
		FileSystemBookStore nextStore,
		BookLocation nextLocation,
		CancellationToken cancellationToken)
	{
		FileSystemBookStore? priorStore = this.store;
		BookLocation? priorLocation = this.location;
		BookMetadataRefreshResult? priorMetadataRefresh = this.LastMetadataRefresh;
		this.store = nextStore;
		this.location = nextLocation;
		try
		{
			await BookChartMigration.UpgradeAsync(nextStore, nextLocation, this.DeviceId, cancellationToken).ConfigureAwait(false);
			BookMetadataRefreshResult metadataRefresh = await BookMetadataRefresh.RefreshAsync(
				nextStore, nextLocation, this.DeviceId, cancellationToken).ConfigureAwait(false);
			await this.application.ActivateAsync(nextStore, nextLocation, cancellationToken).ConfigureAwait(false);
			this.DirectoryPath = nextStore.GetDirectory(nextLocation);
			this.LastMetadataRefresh = metadataRefresh;
			Preferences.Default.Set(CurrentBookPreference, this.DirectoryPath);
			this.RememberCurrentBook();
			priorStore?.Dispose();
		}
		catch
		{
			this.store = priorStore;
			this.location = priorLocation;
			this.LastMetadataRefresh = priorMetadataRefresh;
			try
			{
				if (priorStore is not null && priorLocation is not null)
				{
					await this.application.ActivateAsync(priorStore, priorLocation, CancellationToken.None).ConfigureAwait(false);
				}
			}
			finally
			{
				nextStore.Dispose();
			}

			throw;
		}
	}

	#endregion
}
