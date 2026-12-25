#region Using Directives

using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Menees.Chords.Db;
using Menees.Chords.Transformers;

#endregion

namespace Menees.Chords.Book.Application;

/// <summary>Coordinates portable use cases for the currently active chord book.</summary>
public sealed partial class BookApplicationSession
{
	#region Private Constants

	private const int CapoMetadataOrder = 0;
	private const int TempoMetadataOrder = 1;
	private const int KeyMetadataOrder = 2;
	private const int OtherMetadataOrder = 3;

	#endregion

	#region Private Data

	private static readonly HashSet<string> AdditionalCatalogFields =
	[
		with(StringComparer.OrdinalIgnoreCase),
		"subtitle", "st", "album", "time", "year", "duration", "composer", "lyricist", "copyright", "genre", "sorttitle", "sortartist",
	];

	private readonly SemaphoreSlim mutationLock = new(1, 1);
	private readonly RenderedSongCache renderedSongs = new();
	private Dictionary<Guid, Dictionary<Guid, SongInstrumentSetting>> instrumentSettings = [];
	private string? committedJson;
	private IBookStore? store;
	private BookLocation? location;
	private BookSearchIndex? searchIndex;
	private ParsedSavedSearch? parsedSavedSearch;
	private BookMetadataValueIndex? metadataValueIndex;
	private BookGroupingIndex? groupingIndex;
	private Dictionary<Guid, SongCatalogItem>? catalogItems;

	#endregion

	#region Public API

	/// <summary>Gets the active mutable database. Session operations preserve object identity on successful saves.</summary>
	public ChordDatabase? Database { get; private set; }

	/// <summary>Activates an already opened book.</summary>
	public async Task ActivateAsync(
		IBookStore store,
		BookLocation location,
		CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(store);
		ArgumentNullException.ThrowIfNull(location);
		string json = await store.ReadDatabaseJsonAsync(location, cancellationToken).ConfigureAwait(false);
		ChordDatabase database = DatabaseJson.Deserialize(json);
		this.committedJson = json;
		this.store = store;
		this.location = location;
		this.SetDatabase(database);
	}

	/// <summary>Reloads the active database after an external use case commits changes.</summary>
	public async Task ReloadAsync(CancellationToken cancellationToken = default)
	{
		(IBookStore activeStore, BookLocation activeLocation) = this.GetActiveBook();
		string json = await activeStore.ReadDatabaseJsonAsync(activeLocation, cancellationToken).ConfigureAwait(false);
		this.SetDatabase(DatabaseJson.Deserialize(json));
		this.committedJson = json;
	}

	/// <summary>Changes the user-facing name of the active book.</summary>
	public async Task RenameAsync(string name, Guid deviceId, CancellationToken cancellationToken = default)
	{
		ArgumentException.ThrowIfNullOrWhiteSpace(name);
		await this.MutateMetadataAsync(
			(database, now) => database.Name = name.Trim(), deviceId, cancellationToken).ConfigureAwait(false);
	}

	/// <summary>Streams a validated backup while serializing application mutations.</summary>
	public async Task CreateBackupAsync(string outputPath, CancellationToken cancellationToken = default)
	{
		await this.mutationLock.WaitAsync(cancellationToken).ConfigureAwait(false);
		try
		{
			var (activeStore, activeLocation) = this.GetActiveBook();
			await BookBackup.CreateFileAsync(activeStore, activeLocation, outputPath, cancellationToken).ConfigureAwait(false);
		}
		finally
		{
			this.mutationLock.Release();
		}
	}

	/// <summary>Replaces a reviewed filesystem book, then refreshes all derived application state.</summary>
	public async Task ReplaceFromBackupAsync(
		BookBackupReview review, long expectedRevision, string safetyBackupPath, Guid deviceId, CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(review);
		await this.mutationLock.WaitAsync(cancellationToken).ConfigureAwait(false);
		try
		{
			var (activeStore, activeLocation) = this.GetActiveBook();
			if (activeStore is not FileSystemBookStore fileStore)
			{
				throw new NotSupportedException("Book replacement requires a filesystem recovery transaction.");
			}

			if (this.Database!.Id != review.BookId || this.Database.Revision.Revision != expectedRevision)
			{
				throw new BookStoreConcurrencyException();
			}

			await BookBackup.ReplaceCurrentAsync(
				fileStore, activeLocation, review, this.committedJson!, safetyBackupPath, deviceId, cancellationToken).ConfigureAwait(false);

			// Replacement is committed. Finish rebuilding catalog/render state even if cancellation arrives now.
			await this.ReloadAsync(CancellationToken.None).ConfigureAwait(false);
		}
		finally
		{
			this.mutationLock.Release();
		}
	}

	/// <summary>Gets cached catalog-only suggestions; catalog replacement explicitly invalidates this snapshot.</summary>
	public BookMetadataValueIndex GetMetadataValueSuggestions()
		=> this.metadataValueIndex ??= new(this.Database ?? throw new InvalidOperationException("No book is open."));

	/// <summary>Searches the current catalog using the shared normalized metadata index.</summary>
	public IReadOnlyList<SongCatalogItem> Search(string? query, bool includeArchived = false)
		=> this.Search(query, includeArchived, useLegacySyntax: false);

	/// <summary>Searches the current catalog, optionally using the original saved-search grammar.</summary>
	public IReadOnlyList<SongCatalogItem> Search(string? query, bool includeArchived, bool useLegacySyntax)
		=> this.SearchCatalog(ParseSearch(query, useLegacySyntax), includeArchived);

	/// <summary>Searches within a saved tab using its stored filter and the current browser filter.</summary>
	public IReadOnlyList<SongCatalogItem> SearchSavedTab(CustomTabCatalogItem tab, string? query, bool includeArchived = false)
	{
		ArgumentNullException.ThrowIfNull(tab);
		ParsedSavedSearch? cached = this.parsedSavedSearch;
		if (cached is null || cached.Text != tab.Search || cached.UseLegacySyntax != tab.UseLegacySearchSyntax)
		{
			cached = new(tab.Search, tab.UseLegacySearchSyntax, ParseSearch(tab.Search, tab.UseLegacySearchSyntax));
			this.parsedSavedSearch = cached;
		}

		BookSearchQuery.Expression? saved = cached.Expression;
		BookSearchQuery.Expression? current = !tab.UseLegacySearchSyntax && query == tab.Search
			? null
			: ParseSearch(query, useLegacySyntax: false);
		BookSearchQuery.Expression? combined = saved is null
			? current
			: current is null ? saved : new BookSearchQuery.Group([saved, current], Any: false);
		return this.SearchCatalog(combined, includeArchived);
	}

	/// <summary>Gets the current book's setlists in user-facing order.</summary>
	public IReadOnlyList<SetlistCatalogItem> GetSetlists(bool includeArchived = false)
	{
		ChordDatabase database = this.Database ?? throw new InvalidOperationException("No book is open.");
		Dictionary<Guid, int?> durations = database.Songs.ToDictionary(song => song.Id, song => song.DurationSeconds);
		return
		[
			.. database.Setlists
				.Where(setlist => includeArchived || !setlist.IsArchived)
				.OrderByDescending(setlist => setlist.Date)
				.ThenBy(setlist => setlist.Name, StringComparer.OrdinalIgnoreCase)
				.ThenBy(setlist => setlist.Id)
				.Select(setlist => new SetlistCatalogItem(
					setlist.Id,
					setlist.Name,
					setlist.Date,
					setlist.Notes,
					setlist.IsArchived,
					setlist.Entries.Count,
					setlist.Entries.Count(entry => durations[entry.SongId].HasValue),
					setlist.Entries.Sum(entry => durations[entry.SongId] ?? 0))),
		];
	}

	/// <summary>Gets the ordered song occurrences in a setlist.</summary>
	public IReadOnlyList<SetlistEntryCatalogItem> GetSetlistEntries(Guid setlistId, SetlistEdit? draft = null)
	{
		ChordDatabase database = this.Database ?? throw new InvalidOperationException("No book is open.");
		Dictionary<Guid, SongCatalogItem> items = this.catalogItems
			?? throw new InvalidOperationException("The catalog is unavailable.");
		Setlist setlist = draft?.Value ?? database.Setlists.Single(item => item.Id == setlistId);
		Dictionary<Guid, string> instruments = database.InstrumentProfiles.ToDictionary(profile => profile.Id, profile => profile.Name);
		return
		[
			.. setlist.Entries.Select(entry =>
			{
				SongCatalogItem song = items[entry.SongId];
				List<string> details = [];
				if (entry.PerformancePreset is PerformancePreset preset)
				{
					details.Add(preset == PerformancePreset.Song ? "Use Song Settings" : preset.ToString());
				}

				if (entry.InstrumentProfileId is Guid profileId && instruments.TryGetValue(profileId, out string? name))
				{
					details.Add(name);
				}

				if (entry.PreferredSongFileId is not null)
				{
					details.Add("Sheet override");
				}

				if (entry.TransposeSemitones is int transpose)
				{
					details.Add(FormattableString.Invariant($"Transpose {transpose:+0;-0;0}"));
				}

				return new SetlistEntryCatalogItem(entry.Id, song, string.Join(" · ", details));
			}),
		];
	}

	/// <summary>Creates an empty setlist.</summary>
	public async Task<Guid> CreateSetlistAsync(
		string name,
		Guid deviceId,
		CancellationToken cancellationToken = default)
	{
		ArgumentException.ThrowIfNullOrWhiteSpace(name);
		Guid id = Guid.CreateVersion7();
		await this.MutateMetadataAsync(
			(database, now) => database.Setlists.Add(new Setlist
			{
				Id = id,
				Name = name.Trim(),
				Revision = RevisionStamp.Initial(deviceId, now),
			}),
			deviceId,
			cancellationToken).ConfigureAwait(false);
		return id;
	}

	/// <summary>Renames a setlist.</summary>
	public Task RenameSetlistAsync(
		Guid setlistId,
		string name,
		Guid deviceId,
		CancellationToken cancellationToken = default)
	{
		ArgumentException.ThrowIfNullOrWhiteSpace(name);
		return this.MutateMetadataAsync(
			(database, now) =>
			{
				Setlist setlist = database.Setlists.Single(item => item.Id == setlistId);
				setlist.Name = name.Trim();
				setlist.Revision = NextRevision(setlist.Revision, deviceId, now);
			},
			deviceId,
			cancellationToken);
	}

	/// <summary>Archives or restores a setlist while retaining its ordered entries.</summary>
	public Task SetSetlistArchivedAsync(
		Guid setlistId,
		bool isArchived,
		Guid deviceId,
		CancellationToken cancellationToken = default)
		=> this.MutateMetadataAsync(
			(database, now) =>
			{
				Setlist setlist = database.Setlists.Single(item => item.Id == setlistId);
				setlist.IsArchived = isArchived;
				setlist.Revision = NextRevision(setlist.Revision, deviceId, now);
			},
			deviceId,
			cancellationToken);

	/// <summary>Adds another occurrence of a song to the end of a setlist.</summary>
	public async Task<Guid> AddSongToSetlistAsync(
		Guid setlistId,
		Guid songId,
		Guid deviceId,
		CancellationToken cancellationToken = default)
	{
		IReadOnlyList<Guid> entryIds = await this.AddSongsToSetlistAsync(
			setlistId,
			[songId],
			deviceId,
			cancellationToken).ConfigureAwait(false);
		return entryIds[0];
	}

	/// <summary>Adds songs to the end of a setlist in the supplied order.</summary>
	public async Task<IReadOnlyList<Guid>> AddSongsToSetlistAsync(
		Guid setlistId,
		IReadOnlyList<Guid> songIds,
		Guid deviceId,
		CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(songIds);
		Guid[] entryIds = [];
		if (songIds.Count > 0)
		{
			await this.MutateMetadataAsync(
				(database, now) =>
				{
					entryIds = [.. SetlistMembership.AddSongs(database, setlistId, songIds, deviceId, now)];
				},
				deviceId,
				cancellationToken).ConfigureAwait(false);
		}

		return entryIds;
	}

	/// <summary>Removes one song occurrence from a setlist.</summary>
	public Task RemoveSetlistEntryAsync(
		Guid setlistId,
		Guid entryId,
		Guid deviceId,
		CancellationToken cancellationToken = default)
		=> this.MutateMetadataAsync(
			(database, now) =>
			{
				Setlist setlist = database.Setlists.Single(item => item.Id == setlistId);
				int removed = setlist.Entries.RemoveAll(entry => entry.Id == entryId);
				if (removed == 0)
				{
					throw new KeyNotFoundException("The setlist entry no longer exists.");
				}

				setlist.Revision = NextRevision(setlist.Revision, deviceId, now);
			},
			deviceId,
			cancellationToken);

	/// <summary>Moves one setlist entry by one position.</summary>
	public Task MoveSetlistEntryAsync(
		Guid setlistId,
		Guid entryId,
		int offset,
		Guid deviceId,
		CancellationToken cancellationToken = default)
	{
		if (offset is not (-1 or 1))
		{
			throw new ArgumentOutOfRangeException(nameof(offset), "The offset must be -1 or 1.");
		}

		return this.MutateMetadataAsync(
			(database, now) =>
			{
				Setlist setlist = database.Setlists.Single(item => item.Id == setlistId);
				int oldIndex = setlist.Entries.FindIndex(entry => entry.Id == entryId);
				if (oldIndex < 0)
				{
					throw new KeyNotFoundException("The setlist entry no longer exists.");
				}

				int newIndex = oldIndex + offset;
				if (newIndex >= 0 && newIndex < setlist.Entries.Count)
				{
					SetlistEntry entry = setlist.Entries[oldIndex];
					setlist.Entries.RemoveAt(oldIndex);
					setlist.Entries.Insert(newIndex, entry);
					setlist.Revision = NextRevision(setlist.Revision, deviceId, now);
				}
				else
				{
					throw new ArgumentOutOfRangeException(nameof(offset), "The entry cannot move beyond the setlist boundary.");
				}
			},
			deviceId,
			cancellationToken,
			refreshSongs: false);
	}

	/// <summary>Gets an entry settings snapshot for an optimistic concurrency checked edit.</summary>
	public SetlistEntrySettings GetSetlistEntrySettings(Guid setlistId, Guid entryId)
	{
		Setlist setlist = this.Database!.Setlists.Single(item => item.Id == setlistId);
		SetlistEntry entry = setlist.Entries.Single(item => item.Id == entryId);
		return new(setlistId, entryId, entry.SongId, setlist.Revision.Revision, entry.PreferredSongFileId, entry.TransposeSemitones, entry.InstrumentProfileId);
	}

	public Task SaveSetlistEntrySettingsAsync(
		SetlistEntrySettings original, Guid? preferredFileId, int? transpose, Guid deviceId, CancellationToken cancellationToken = default)
		=> this.SaveSetlistEntrySettingsAsync(original, preferredFileId, transpose, original.InstrumentProfileId, deviceId, cancellationToken);

	public Task SaveSetlistEntrySettingsAsync(
		SetlistEntrySettings original,
		Guid? preferredFileId,
		int? transpose,
		Guid? instrumentId,
		Guid deviceId,
		CancellationToken cancellationToken = default)
	{
		const int MaximumTranspose = 24;
		if (transpose is < -MaximumTranspose or > MaximumTranspose)
		{
			throw new ArgumentOutOfRangeException(nameof(transpose), "Use a transposition from -24 to +24 semitones.");
		}

		return this.MutateMetadataAsync(
			(database, now) =>
			{
				Setlist setlist = database.Setlists.Single(item => item.Id == original.SetlistId);
				if (setlist.Revision.Revision != original.SetlistRevision)
				{
					throw new InvalidOperationException("This setlist changed. Reopen its entry settings before saving.");
				}

				SetlistEntry entry = setlist.Entries.Single(item => item.Id == original.EntryId);
				SetlistEntrySettings.Validate(database, entry.SongId, preferredFileId, transpose, instrumentId);

				entry.InstrumentProfileId = instrumentId;
				entry.PreferredSongFileId = preferredFileId;
				entry.TransposeSemitones = transpose;
				setlist.Revision = NextRevision(setlist.Revision, deviceId, now);
			},
			deviceId,
			cancellationToken);
	}

	/// <summary>Resolves song overrides over book display defaults.</summary>
	public DisplayProfile GetDisplaySettings(Guid? songId = null) => this.GetDisplaySettings(songId, null);

	/// <summary>Resolves book, song, and app-local device display settings.</summary>
	public DisplayProfile GetDisplaySettings(
		Guid? songId, DeviceSettingsOverride? deviceOverride, DisplayOverride? songDeviceOverride = null, IReadOnlySet<string>? enabledNotations = null)
	{
		ChordDatabase database = this.Database ?? throw new InvalidOperationException("No book is open.");
		DisplayOverride? patch = songId is Guid id ? database.Songs.Single(song => song.Id == id).DisplayOverride : null;
		DisplayProfile defaults = database.BookSettings.DefaultDisplayProfile;
		DisplayProfile result = DisplaySettingsResolver.Resolve(defaults, deviceOverride?.Display, patch, songDeviceOverride);
		result.NotationSystem = ChordNotationSettings.Resolve(result.NotationSystem, defaults.NotationSystem, enabledNotations);
		return result;
	}

	public Task SaveDisplaySettingsAsync(Guid? songId, DisplayProfile? profile, Guid deviceId, CancellationToken cancellationToken = default)
	{
		if (profile is not null)
		{
			SongDisplaySettings.Validate(profile);
		}

		if (songId is null && profile is null)
		{
			throw new ArgumentException("Book defaults require a display profile.", nameof(profile));
		}

		return this.MutateMetadataAsync(
			(database, now) =>
			{
				if (songId is Guid id)
				{
					DisplayOverride? patch = profile is null ? null : SongDisplaySettings.CreatePatch(profile, database.BookSettings.DefaultDisplayProfile);
					SetSongDisplayOverride(database, id, patch, deviceId, now);
				}
				else
				{
					database.BookSettings.DefaultDisplayProfile = SongDisplaySettings.Resolve(profile!, null);
					database.BookSettings.Revision = NextRevision(database.BookSettings.Revision, deviceId, now);
				}
			},
			deviceId,
			cancellationToken,
			refreshPredicatesFor: songId);
	}

	/// <summary>Saves one song's performance settings independently of its source and setlists.</summary>
	public Task SaveSongPerformanceAsync(
		Guid bookId, Guid songId, long revision, SongPerformance settings, Guid deviceId, CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(settings);
		_ = InstrumentSettingsService.ParseSpelling(settings.ChordSpellingPreference);
		return this.MutateMetadataAsync(
			(database, now) =>
			{
				Song song = database.Songs.Single(item => item.Id == songId);
				if (database.Id != bookId || song.Revision.Revision != revision)
				{
					throw new InvalidOperationException("This song changed. Reopen its performance settings before saving.");
				}

				song.Performance = settings;
				song.Revision = NextRevision(song.Revision, deviceId, now);
			},
			deviceId,
			cancellationToken,
			refreshPredicatesFor: songId);
	}

	public Task SaveSongDisplayOverrideAsync(Guid songId, DisplayOverride? patch, Guid deviceId, CancellationToken cancellationToken = default)
	{
		SongDisplaySettings.ValidateOverride(patch);
		return this.MutateMetadataAsync(
			(database, now) => SetSongDisplayOverride(database, songId, patch, deviceId, now),
			deviceId,
			cancellationToken,
			refreshPredicatesFor: songId);
	}

	/// <summary>Saves the book editor's directive name preference alongside the current display and performance defaults.</summary>
	public Task SaveEditorDirectiveNamesAsync(
		Guid bookId, bool previous, bool useLongNames, Guid deviceId, CancellationToken cancellationToken = default)
		=> this.MutateMetadataAsync(
			(database, now) =>
			{
				if (database.Id != bookId || database.BookSettings.UseLongChordProDirectiveNames != previous)
				{
					throw new InvalidOperationException("The editor default changed. Reopen App and Editor before saving.");
				}

				database.BookSettings.UseLongChordProDirectiveNames = useLongNames;
				database.BookSettings.Revision = NextRevision(database.BookSettings.Revision, deviceId, now);
			},
			deviceId,
			cancellationToken);

	public Task<BookSongPresentation> GetPresentationAsync(
		Guid songId, Guid? setlistId, Guid? entryId, Guid? activeInstrumentId, CancellationToken cancellationToken)
		=> this.GetPresentationAsync(songId, setlistId, entryId, activeInstrumentId, null, 0, null, cancellationToken);

	public Task<BookSongPresentation> GetPresentationAsync(
		Guid songId,
		Guid? setlistId,
		Guid? entryId,
		Guid? activeInstrumentId,
		string? notationOverride,
		int transposeOffset,
		Guid? instrumentOverride,
		CancellationToken cancellationToken)
		=> this.GetPresentationAsync(
			songId, setlistId, entryId, activeInstrumentId, notationOverride, transposeOffset, instrumentOverride, null, cancellationToken);

	/// <summary>Resolves and renders the preferred active file for a song.</summary>
	public Task<BookSongPresentation> GetPresentationAsync(
		Guid songId,
		Guid? setlistId = null,
		Guid? entryId = null,
		Guid? activeInstrumentId = null,
		string? notationOverride = null,
		int transposeOffset = 0,
		Guid? instrumentOverride = null,
		Guid? sheetOverride = null,
		CancellationToken cancellationToken = default)
		=> this.GetPresentationAsync(
			songId,
			setlistId,
			entryId,
			activeInstrumentId,
			notationOverride,
			transposeOffset,
			instrumentOverride,
			sheetOverride,
			null,
			null,
			cancellationToken);

	/// <summary>Resolves and renders the preferred active file using app-local display overrides.</summary>
	public async Task<BookSongPresentation> GetPresentationAsync(
		Guid songId,
		Guid? setlistId,
		Guid? entryId,
		Guid? activeInstrumentId,
		string? notationOverride,
		int transposeOffset,
		Guid? instrumentOverride,
		Guid? sheetOverride,
		DeviceSettingsOverride? deviceOverride,
		DisplayOverride? songDeviceOverride,
		CancellationToken cancellationToken,
		IReadOnlySet<string>? enabledNotations = null)
	{
		const int MaximumQuickTranspose = 11;
		ArgumentOutOfRangeException.ThrowIfLessThan(transposeOffset, -MaximumQuickTranspose);
		ArgumentOutOfRangeException.ThrowIfGreaterThan(transposeOffset, MaximumQuickTranspose);
		cancellationToken.ThrowIfCancellationRequested();
		(IBookStore activeStore, BookLocation activeLocation) = this.GetActiveBook();
		ChordDatabase database = this.Database ?? throw new InvalidOperationException("No book is open.");
		Song song = database.Songs.Single(item => item.Id == songId);
		Setlist? setlist = setlistId is Guid listId && entryId.HasValue ? database.Setlists.Single(list => list.Id == listId) : null;
		SetlistEntry? entry = setlist?.Entries.Single(item => item.Id == entryId && item.SongId == songId);
		PerformancePreset preset = entry?.PerformancePreset ?? setlist?.PerformancePreset ?? PerformancePreset.Song;
		bool singleChart = database.SchemaVersion == ChordDatabase.CurrentSchemaVersion;
		InstrumentSettingsService instruments = new(this);
		Guid? instrumentId = singleChart ? null : instrumentOverride ?? entry?.InstrumentProfileId ?? instruments.ResolveInstrument(songId, activeInstrumentId);
		InstrumentProfile? instrument = instrumentId is Guid profileId ? database.InstrumentProfiles.Single(item => item.Id == profileId) : null;
		SongInstrumentOptions setting = instrument is not null
			? instruments.GetEffectiveOptions(song, instrument)
			: new(
				song.Performance.TransposeSemitones,
				preset == PerformancePreset.Song ? song.Performance.CapoFret : 0,
				Spelling: InstrumentSettingsService.ParseSpelling(song.Performance.ChordSpellingPreference));
		int? catalogCapo = InstrumentSettingsService.GetCatalogCapo(song);
		int? capoFret = setting.CapoFret ?? catalogCapo;
		SongFile? file = this.SelectPresentationFile(songId, setting.PreferredSongFileId, entry?.PreferredSongFileId, sheetOverride);

		BookSongPresentation result;
		if (file is null)
		{
			result = new(song.Title, null, null, "<html><body><p>This song has no active file.</p></body></html>");
		}
		else if (file.MediaKind == MediaKind.Pdf)
		{
			result = new(song.Title, file.Id, file.MediaKind, null);
		}
		else
		{
			DisplayProfile defaults = database.BookSettings.DefaultDisplayProfile;
			DisplayProfile profile = DisplaySettingsResolver.Resolve(defaults, deviceOverride?.Display, song.DisplayOverride, songDeviceOverride);
			profile.NotationSystem = ChordNotationSettings.Resolve(notationOverride ?? profile.NotationSystem, defaults.NotationSystem, enabledNotations);
			SongDisplaySettings.Validate(profile);
			int baseTranspose = entry?.TransposeSemitones ?? setting.TransposeSemitones;
			int? sourceOffset = singleChart ? song.Performance.WrittenToSoundingSemitones ?? catalogCapo ?? 0 : null;
			int transpose = transposeOffset + (sourceOffset is int writtenOffset
				? baseTranspose + writtenOffset - (capoFret ?? 0)
				: PerformanceTranspose.GetShownSemitones(baseTranspose, capoFret, setting.CapoBehavior));
			bool useShapeKey = profile.NotationSystem != "Letter";
			bool concertPitch = instrument is not null && InstrumentSettingsService.UsesConcertPitch(instrument, setting);
			CapoBehavior sourceCapoBehavior = singleChart ? CapoBehavior.DisplayOnly : instruments.GetSourceCapoBehavior(song.Id, file.Id, catalogCapo);
			string? keyOverride = singleChart ? song.MetadataOverrides.GetValueOrDefault("key")?.FirstOrDefault() : null;
			AccidentalPreference quickSpelling = TransposeChoice.GetSpelling(transposeOffset);
			string cacheKey = System.Text.Json.JsonSerializer.Serialize(new
			{
				Book = database.Id, File = file.Id, file.ContentHash, file.ContentRevision, Profile = profile, Transpose = transpose,
				setting.Spelling, quickSpelling, sourceOffset, keyOverride,
				BaseTranspose = baseTranspose, QuickTranspose = transposeOffset, CatalogCapo = catalogCapo, sourceCapoBehavior, concertPitch,
			});
			RenderedSong? rendered = this.renderedSongs.Get(cacheKey);
			if (rendered is null)
			{
				using Stream stream = await activeStore.OpenManagedAssetAsync(activeLocation, file.Id, cancellationToken).ConfigureAwait(false);
				Document document = Document.Load(stream);
				Key? declaredKey = Key.TryParse(keyOverride, out Key? catalogKey) ? catalogKey : Key.Find(document, DetectKey.MetadataOnly);
				Key? key = declaredKey ?? Key.Find(document, DetectKey.FirstChord);
				int soundingTranspose = baseTranspose + transposeOffset;
				int chartKeyTranspose = declaredKey is null
					? transpose
					: useShapeKey || concertPitch
						? transpose - (sourceOffset ?? PerformanceTranspose.GetSourceSoundingOffset(document, catalogCapo, sourceCapoBehavior))
						: soundingTranspose;
				int labelKeyTranspose = declaredKey is null
					? transpose + (singleChart ? capoFret ?? 0 : 0)
					: concertPitch ? chartKeyTranspose : soundingTranspose;
				string? baseKey = null;
				if (key is not null)
				{
					AccidentalPreference baseSpelling = PerformanceTranspose.ResolveSpelling(key, setting.Spelling);
					AccidentalPreference chartSpelling = quickSpelling == AccidentalPreference.Default ? baseSpelling : quickSpelling;
					document = PerformanceTranspose.Transform(document, key, transpose, chartKeyTranspose, chartSpelling);
					baseKey = Chord.Parse(key.Name).Transpose(checked((sbyte)(labelKeyTranspose - transposeOffset)), baseSpelling).Name;
				}

				cancellationToken.ThrowIfCancellationRequested();
				string html = SongDisplaySettings.Render(document, profile);
				rendered = new(html, baseKey);
				this.renderedSongs.Put(cacheKey, rendered);
			}

			result = new(song.Title, file.Id, file.MediaKind, rendered.Html)
			{
				OriginalKey = rendered.OriginalKey,
			};
		}

		return result with { PerformanceDescription = DescribePerformance(preset, setting, entry, capoFret, instrument is not null || singleChart) };
	}

	internal static string? DescribePerformance(
		PerformancePreset preset, SongInstrumentOptions setting, SetlistEntry? entry, int? capoFret, bool showSettings)
	{
		List<string> description = [];
		if (preset != PerformancePreset.Song)
		{
			description.Add(preset.ToString());
		}

		if (showSettings)
		{
			int soundingTranspose = entry?.TransposeSemitones ?? setting.TransposeSemitones;
			if (soundingTranspose != 0)
			{
				description.Add(FormattableString.Invariant($"Transpose {soundingTranspose:+0;-0;0}"));
			}

			if (capoFret is int capo && capo > 0)
			{
				string? direction = setting.CapoBehavior switch
				{
					CapoBehavior.AffectsShownChords => "Down", CapoBehavior.RaiseShownChords => "Up", _ => null,
				};
				description.Add(direction is null ? $"Capo {capo}" : $"Capo {capo} ({direction})");
			}
		}

		return description.Count == 0 ? null : string.Join(" · ", description);
	}

	internal static RevisionStamp NextRevision(RevisionStamp current, Guid deviceId, DateTimeOffset now) => new()
	{
		Revision = current.Revision + 1,
		ModifiedUtc = now,
		DeviceId = deviceId,
	};

	internal async Task MutateMetadataAsync(
		Action<ChordDatabase, DateTimeOffset> mutation,
		Guid deviceId,
		CancellationToken cancellationToken,
		bool refreshSongs = false,
		Guid? refreshPredicatesFor = null,
		Action? refreshAfterCommit = null)
	{
		await this.mutationLock.WaitAsync(cancellationToken).ConfigureAwait(false);
		try
		{
			(IBookStore activeStore, BookLocation activeLocation) = this.GetActiveBook();
			ChordDatabase database = this.Database!;
			string expectedJson = this.committedJson!;
			try
			{
				DateTimeOffset now = DateTimeOffset.UtcNow;
				mutation(database, now);
				database.Revision = NextRevision(database.Revision, deviceId, now);
				string updatedJson = await activeStore.CommitMetadataAsync(activeLocation, expectedJson, database, cancellationToken).ConfigureAwait(false);
				this.committedJson = updatedJson;
				if (refreshSongs)
				{
					this.SetDatabase(database);
				}
				else if (refreshPredicatesFor is Guid songId)
				{
					Song song = database.Songs.Single(item => item.Id == songId);
					this.searchIndex!.RefreshSongPredicates(song);
					SongCatalogItem previous = this.catalogItems![songId];
					this.catalogItems[songId] = this.CreateCatalogItem(
						song, previous.ActiveFileCount, previous.ArchivedFileCount, previous.RecoveryFileCount);
				}

				refreshAfterCommit?.Invoke();
			}
			catch
			{
				// Recover the last confirmed commit, including a save that succeeded before a projection refresh failed.
				this.SetDatabase(DatabaseJson.Deserialize(this.committedJson!));
				throw;
			}
		}
		finally
		{
			this.mutationLock.Release();
		}
	}

	internal SongInstrumentSetting? GetInstrumentSetting(Guid songId, Guid instrumentId)
		=> this.instrumentSettings.GetValueOrDefault(songId)?.GetValueOrDefault(instrumentId);

	internal void AddInstrumentSetting(SongInstrumentSetting setting)
	{
		if (!this.instrumentSettings.TryGetValue(setting.SongId, out var assignments))
		{
			assignments = [];
			this.instrumentSettings.Add(setting.SongId, assignments);
		}

		assignments.Add(setting.InstrumentProfileId, setting);
	}

	internal void RemoveInstrumentSetting(SongInstrumentSetting setting)
	{
		Dictionary<Guid, SongInstrumentSetting> assignments = this.instrumentSettings[setting.SongId];
		assignments.Remove(setting.InstrumentProfileId);
		if (assignments.Count == 0)
		{
			this.instrumentSettings.Remove(setting.SongId);
		}
	}

	internal void RefreshSongInstruments(Guid songId)
	{
		SongCatalogItem previous = this.catalogItems![songId];
		string instruments = this.GetInstrumentColumnText(songId);
		if (!string.Equals(previous.Instruments, instruments, StringComparison.Ordinal))
		{
			this.catalogItems[songId] = previous with { Instruments = instruments };
		}
	}

	internal void RefreshRenamedInstrument(Guid instrumentId)
	{
		foreach ((Guid songId, Dictionary<Guid, SongInstrumentSetting> assignments) in this.instrumentSettings)
		{
			if (assignments.ContainsKey(instrumentId))
			{
				this.RefreshSongInstruments(songId);
			}
		}
	}

	#endregion

	#region Private Methods

	private static string DescribeSongPerformance(SongPerformance settings)
	{
		List<string> parts = [];
		if (settings.CapoFret is int fret)
		{
			parts.Add(fret == 0 ? "Concert chords" : $"Capo {fret}");
		}

		if (settings.TransposeSemitones != 0)
		{
			parts.Add(FormattableString.Invariant($"Transpose {settings.TransposeSemitones:+0;-0;0}"));
		}

		return string.Join(" · ", parts);
	}

	private static void SetSongDisplayOverride(ChordDatabase database, Guid songId, DisplayOverride? patch, Guid deviceId, DateTimeOffset now)
	{
		Song song = database.Songs.Single(item => item.Id == songId);
		song.DisplayOverride = patch?.HasValues == true ? patch : null;
		song.Revision = NextRevision(song.Revision, deviceId, now);
	}

	private static BookSearchQuery.Expression? ParseSearch(string? query, bool useLegacySyntax)
	{
		query ??= string.Empty;
		return !useLegacySyntax && BookSearchQuery.UsesBooleanSyntax(query) ? BookBooleanSearch.Parse(query) : BookSearchQuery.Parse(query);
	}

	private static IEnumerable<string> GetCatalogColumnValues(Song song, params string[] names)
		=> names.SelectMany(name => SongMetadata.GetValues(song, name))
			.Where(value => !string.IsNullOrWhiteSpace(value)).Select(value => value.Trim()).Distinct(StringComparer.OrdinalIgnoreCase);

	private static string CreateDisplayText(Song song, out IReadOnlyDictionary<string, string>? additionalMetadata)
	{
		Dictionary<string, string>? columns = null;
		List<string> segments = [song.Title];
		if (song.Artists.Count > 0)
		{
			segments[0] += " — " + string.Join(", ", song.Artists);
		}

		List<(string Name, string Value)> displayMetadata = [];
		HashSet<string> metadataNames = [with(StringComparer.OrdinalIgnoreCase)];
		foreach ((string name, IReadOnlyList<string> metadata) in SongMetadata.Enumerate(song))
		{
			metadataNames.Add(name);
			if (!IsIdentityMetadata(name) && !name.Equals("tag", StringComparison.OrdinalIgnoreCase)
				&& !name.Equals("tags", StringComparison.OrdinalIgnoreCase))
			{
				string[] values = [.. metadata.Where(value => !string.IsNullOrWhiteSpace(value))];
				if (values.Length > 0)
				{
					string text = string.Join(", ", values);
					displayMetadata.Add((name, text));
					if (AdditionalCatalogFields.Contains(name))
					{
						if (name.Equals("duration", StringComparison.OrdinalIgnoreCase)
							&& values.Length == 1 && SongMetadata.TryParseDuration(values[0], out int seconds))
						{
							text = FormatCatalogDuration(seconds);
						}

						(columns ??= [with(StringComparer.OrdinalIgnoreCase)])[name] = text;
					}
				}
			}
		}

		if (song.Tags.Count > 0)
		{
			displayMetadata.Add(("tags", string.Join(", ", song.Tags)));
		}

		if (song.DurationSeconds is int durationSeconds && !metadataNames.Contains("duration"))
		{
			displayMetadata.Add((
				"duration",
				TimeSpan.FromSeconds(durationSeconds).ToString(@"m\:ss", CultureInfo.InvariantCulture)));
			(columns ??= [with(StringComparer.OrdinalIgnoreCase)]).Add("duration", FormatCatalogDuration(durationSeconds));
		}

		string[] displayNames = [.. displayMetadata.Select(metadata => metadata.Name)];
		foreach ((string name, string value) in displayMetadata
			.OrderBy(metadata => GetMetadataOrder(metadata.Name))
			.ThenBy(metadata => metadata.Name, StringComparer.OrdinalIgnoreCase))
		{
			segments.Add($"{GetCompactMetadataLabel(name, displayNames)}:{value}");
		}

		if (song.IsArchived)
		{
			segments.Add("Archived");
		}

		additionalMetadata = columns is null ? null : new ReadOnlyDictionary<string, string>(columns);
		return string.Join(" · ", segments);
	}

	private static string FormatCatalogDuration(int seconds)
	{
		const int SecondsPerMinute = 60;
		return string.Create(CultureInfo.InvariantCulture, $"{seconds / SecondsPerMinute}:{seconds % SecondsPerMinute:00}");
	}

	private static string GetCompactMetadataLabel(string name, IReadOnlyCollection<string> displayedNames)
	{
		string? commonLabel = GetCommonMetadataLabel(name);
		string result = commonLabel ?? name;
		if (commonLabel is null)
		{
			for (int length = 1; length <= name.Length; length++)
			{
				string candidate = name[..length];
				bool conflictsWithCommonLabel = candidate.Equals("C", StringComparison.OrdinalIgnoreCase)
					|| candidate.Equals("T", StringComparison.OrdinalIgnoreCase)
					|| candidate.Equals("K", StringComparison.OrdinalIgnoreCase)
					|| candidate.Equals("Tg", StringComparison.OrdinalIgnoreCase);
				bool conflictsWithAnotherName = displayedNames.Any(otherName =>
					!otherName.Equals(name, StringComparison.OrdinalIgnoreCase)
					&& otherName.StartsWith(candidate, StringComparison.OrdinalIgnoreCase));
				if (!conflictsWithCommonLabel && !conflictsWithAnotherName)
				{
					result = candidate;
					break;
				}
			}

			result = char.ToUpperInvariant(result[0]) + result[1..].ToLowerInvariant();
		}

		return result;
	}

	private static string? GetCommonMetadataLabel(string name) => name.ToUpperInvariant() switch
	{
		"CAPO" => "C",
		"BPM" or "TEMPO" or "TEMPOS" => "T",
		"KEY" or "KEYS" => "K",
		"TAG" or "TAGS" => "Tg",
		_ => null,
	};

	private static int GetMetadataOrder(string name) => GetCommonMetadataLabel(name) switch
	{
		"C" => CapoMetadataOrder,
		"T" => TempoMetadataOrder,
		"K" => KeyMetadataOrder,
		_ => OtherMetadataOrder,
	};

	private static bool IsIdentityMetadata(string name)
		=> name.Equals("title", StringComparison.OrdinalIgnoreCase)
			|| name.Equals("titles", StringComparison.OrdinalIgnoreCase)
			|| name.Equals("t", StringComparison.OrdinalIgnoreCase)
			|| name.Equals("artist", StringComparison.OrdinalIgnoreCase)
			|| name.Equals("artists", StringComparison.OrdinalIgnoreCase)
			|| name.Equals("author", StringComparison.OrdinalIgnoreCase);

	private static (int Active, int Archived, int Recovery) CountSongFiles(IEnumerable<SongFile> files)
	{
		int active = 0, archived = 0, recovery = 0;
		foreach (SongFile file in files)
		{
			active += !file.IsArchived && file.RecoveryVersion is null ? 1 : 0;
			archived += file.IsArchived && file.RecoveryVersion is null ? 1 : 0;
			recovery += file.RecoveryVersion is not null ? 1 : 0;
		}

		return (active, archived, recovery);
	}

	private IReadOnlyList<SongCatalogItem> SearchCatalog(BookSearchQuery.Expression? expression, bool includeArchived)
	{
		BookSearchIndex index = this.searchIndex ?? throw new InvalidOperationException("The search index is unavailable.");
		Dictionary<Guid, SongCatalogItem> items = this.catalogItems
			?? throw new InvalidOperationException("The catalog is unavailable.");
		return
		[
			.. index.Search(expression)
				.Select(hit => items[hit.SongId])
				.Where(song => includeArchived || !song.IsArchived),
		];
	}

	private SongFile? SelectPresentationFile(Guid songId, Guid? instrumentFile, Guid? entryFile, Guid? explicitFile)
	{
		SongFile[] active = [.. this.GetOrderedSongFiles(songId).Where(file => !file.IsArchived && file.RecoveryVersion is null)];
		SongFile? result = active.FirstOrDefault();
		if (instrumentFile is Guid instrument)
		{
			result = active.FirstOrDefault(file => file.Id == instrument) ?? result;
		}

		if (entryFile is Guid entry)
		{
			result = active.FirstOrDefault(file => file.Id == entry) ?? result;
		}

		if (explicitFile is Guid requested)
		{
			result = this.Database!.SongFiles.Single(file => file.Id == requested && file.SongId == songId);
		}

		return result;
	}

	private string GetInstrumentColumnText(Guid songId)
		=> this.instrumentSettings.TryGetValue(songId, out var assignments)
			? string.Join(", ", this.Database!.InstrumentProfiles.Where(profile => assignments.ContainsKey(profile.Id))
				.Select(profile => profile.Name).Order(StringComparer.CurrentCultureIgnoreCase))
			: string.Empty;

	private SongCatalogItem CreateCatalogItem(Song song, int active, int archived, int recovery)
	{
		List<string> parts = [];
		if (active > 1)
		{
			parts.Add($"{active} sheets");
		}

		if (archived > 0)
		{
			parts.Add($"{archived} archived {(archived == 1 ? "sheet" : "sheets")}");
		}

		if (recovery > 0)
		{
			parts.Add($"{recovery} recovery {(recovery == 1 ? "sheet" : "sheets")}");
		}

		bool display = song.DisplayOverride?.HasValues == true;
		bool metronome = song.MetronomeOverride is not null;
		if (display)
		{
			parts.Add("Display override");
		}

		if (metronome)
		{
			parts.Add("Metronome override");
		}

		string displayText = CreateDisplayText(song, out var additionalMetadata);
		string sheetIndicators = string.Join(" · ", parts);
		if (song.IsArchived)
		{
			parts.Insert(0, "Archived");
		}

		return new(
			song.Id,
			song.Title,
			[.. song.Artists],
			sheetIndicators.Length == 0 ? displayText : $"{displayText} · {sheetIndicators}",
			song.IsArchived,
			active,
			song.LastAccessedUtc,
			archived,
			recovery,
			display,
			metronome)
		{
			Artist = string.Join(", ", song.Artists.Where(artist => !string.IsNullOrWhiteSpace(artist))),
			Key = string.Join(", ", GetCatalogColumnValues(song, "key", "keys").Select(KeyDisplay.Format)),
			Tempo = string.Join(", ", GetCatalogColumnValues(song, "tempo", "tempos", "bpm")),
			Capo = string.Join(", ", GetCatalogColumnValues(song, "capo")),
			Tags = string.Join(", ", song.Tags.Where(tag => !string.IsNullOrWhiteSpace(tag))),
			Instruments = this.Database!.SchemaVersion == ChordDatabase.CurrentSchemaVersion
				? DescribeSongPerformance(song.Performance)
				: this.GetInstrumentColumnText(song.Id),
			AdditionalMetadata = additionalMetadata,
			Indicators = song.IsArchived ? string.Join(" · ", parts) : sheetIndicators,
		};
	}

	private (IBookStore Store, BookLocation Location) GetActiveBook()
		=> (this.store ?? throw new InvalidOperationException("No book is open."),
			this.location ?? throw new InvalidOperationException("No book is open."));

	private void RefreshSongCatalog(Song song)
		=> this.RefreshSongCatalog(song, this.Database!.SongFiles.Where(file => file.SongId == song.Id));

	private void RefreshSongCatalog(Song song, IEnumerable<SongFile> songFiles)
	{
		SongFile[] files = [.. songFiles];
		this.searchIndex!.RefreshSong(song, files);
		this.groupingIndex?.RefreshSong(song);
		var (active, archived, recovery) = CountSongFiles(files);
		this.catalogItems![song.Id] = this.CreateCatalogItem(song, active, archived, recovery);
		this.metadataValueIndex = null;
	}

	private void SetDatabase(ChordDatabase database)
	{
		ILookup<Guid, SongFile> files = database.SongFiles.ToLookup(file => file.SongId);
		this.Database = database;
		this.groupingIndex = null;
		this.metadataValueIndex = null;
		this.parsedSavedSearch = null;
		this.instrumentSettings = [];
		foreach (SongInstrumentSetting setting in database.SongInstrumentSettings)
		{
			this.AddInstrumentSetting(setting);
		}

		this.searchIndex = new(database);
		this.catalogItems = database.Songs.ToDictionary(
			song => song.Id,
			song =>
			{
				var (active, archived, recovery) = CountSongFiles(files[song.Id]);
				return this.CreateCatalogItem(song, active, archived, recovery);
			});
	}

	#endregion

	#region Private Types

	private sealed record ParsedSavedSearch(string Text, bool UseLegacySyntax, BookSearchQuery.Expression? Expression);

	#endregion
}
