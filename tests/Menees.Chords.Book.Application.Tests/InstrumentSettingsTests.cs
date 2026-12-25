#region Using Directives

using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Menees.Chords.Db;

#endregion

namespace Menees.Chords.Book.Application.Tests;

[TestClass]
public sealed class InstrumentSettingsTests
{
	#region Public Properties

	public TestContext TestContext { get; set; } = null!;

	#endregion

	#region Public Methods

	[TestMethod]
	public async Task StandardChoicesPersistWithoutReaddingRenamedOrDeletedProfiles()
	{
		var token = this.TestContext.CancellationToken;
		var (session, service, store, location, device, _, _) = await CreateAsync(token);
		await service.EnsureDefaultsAsync(device, token);
		service.GetProfiles().Count.ShouldBe(8);
		session.Database!.BookSettings.DefaultInstrumentId.ShouldBe(StandardInstruments.All[0].Id);
		string initialized = await store.ReadDatabaseJsonAsync(location, token);
		await service.EnsureDefaultsAsync(device, token);
		(await store.ReadDatabaseJsonAsync(location, token)).ShouldBe(initialized);
		InstrumentProfileInfo banjo = service.GetProfiles().Single(profile => profile.Name == "Banjo");
		await service.DeleteProfileAsync(banjo, device, token);
		InstrumentProfileInfo piano = service.GetProfiles().Single(profile => profile.Name == "Piano");
		await service.SaveProfileAsync(piano, "Keyboard", device, token);
		await session.ReloadAsync(token);
		await service.EnsureDefaultsAsync(device, token);
		service.GetProfiles().Count.ShouldBe(7);
		service.GetProfiles().ShouldNotContain(profile => profile.Name == "Banjo" || profile.Name == "Piano");
		service.GetProfiles().ShouldContain(profile => profile.Name == "Keyboard" && profile.Id == piano.Id);
		InstrumentProfileInfo acoustic = service.GetProfiles().Single(profile => profile.Name == "Acoustic Guitar");
		await Should.ThrowAsync<InvalidOperationException>(() => service.DeleteProfileAsync(acoustic, device, token));
	}

	[TestMethod]
	public async Task AssignmentsAndBookDefaultResolveAndQuickChoiceDoesNotPersist()
	{
		var token = this.TestContext.CancellationToken;
		var (session, service, store, location, device, song, _) = await CreateAsync(token);
		await service.EnsureDefaultsAsync(device, token);
		Guid acoustic = StandardInstruments.All[0].Id;
		Guid electric = StandardInstruments.All.Single(item => item.Name == "Electric Guitar").Id;
		service.ResolveInstrument(song).ShouldBe(acoustic);
		(await session.GetPresentationAsync(song, cancellationToken: token)).PerformanceDescription.ShouldBeNull();
		await service.SaveSongSettingsBatchAsync(
			[(service.GetSongSettings(song, acoustic), new()), (service.GetSongSettings(song, electric), new(2))],
			device,
			cancellationToken: token);
		service.GetAssignedProfiles(song).Count.ShouldBe(2);
		long revision = session.Database!.BookSettings.Revision.Revision;
		await service.SaveDefaultAsync(session.Database.Id, revision, electric, device, token);
		await Should.ThrowAsync<InvalidOperationException>(() => service.SaveDefaultAsync(session.Database.Id, revision, acoustic, device, token));
		await session.ReloadAsync(token);
		service.ResolveInstrument(song).ShouldBe(electric);
		(await session.GetPresentationAsync(song, cancellationToken: token)).PerformanceDescription.ShouldBe("Transpose +2");
		(await session.GetPresentationAsync(song, cancellationToken: token)).Html!.ShouldContain(">D</span>");
		Guid list = await session.CreateSetlistAsync("Set", device, token);
		Guid entry = await session.AddSongToSetlistAsync(list, song, device, token);
		await session.SaveSetlistEntrySettingsAsync(session.GetSetlistEntrySettings(list, entry), null, null, acoustic, device, token);
		(await session.GetPresentationAsync(song, list, entry, cancellationToken: token)).Html!.ShouldContain(">C</span>");
		string before = await store.ReadDatabaseJsonAsync(location, token);
		(await session.GetPresentationAsync(song, list, entry, instrumentOverride: electric, cancellationToken: token)).Html!.ShouldContain(">D</span>");
		(await store.ReadDatabaseJsonAsync(location, token)).ShouldBe(before);
		await service.SaveSongSettingsAsync(service.GetSongSettings(song, electric), null, device, cancellationToken: token);
		service.ResolveInstrument(song, electric).ShouldBe(acoustic);
		service.GetAssignedProfiles(song).Count.ShouldBe(1);
		(await session.GetSongEditAsync(song, token)).Text.ShouldBe("{key: C}\r\n[C]Words");
	}

	[TestMethod]
	public async Task CatalogListsOnlyExplicitAssignmentsAndRefreshesAffectedSongs()
	{
		var token = this.TestContext.CancellationToken;
		var (session, service, _, _, device, song, guitar) = await CreateAsync(token);
		Guid other = await session.CreateSongAsync("Other", [], [], "{album: Source Album}\n{duration: 3905}\n[C]Other", device, token);
		Guid bass = await service.SaveProfileAsync(null, "Bass Guitar", device, token);
		await service.SaveDefaultAsync(session.Database!.Id, session.Database.BookSettings.Revision.Revision, guitar, device, token);

		SongCatalogItem Row(Guid songId) => session.Search(null).Single(row => row.Id == songId);

		SongCatalogItem otherRow = Row(other);
		otherRow.AdditionalMetadata!["album"].ShouldBe("Source Album");
		otherRow.AdditionalMetadata["duration"].ShouldBe("65:05");
		Row(song).Instruments.ShouldBeEmpty();
		Guid list = await session.CreateSetlistAsync("Test", device, token);
		Guid entry = await session.AddSongToSetlistAsync(list, song, device, token);
		await session.SaveSetlistEntrySettingsAsync(session.GetSetlistEntrySettings(list, entry), null, null, bass, device, token);
		session.GetSetlistEntries(list).Single().Song.Instruments.ShouldBeEmpty();

		await service.SaveSongSettingsBatchAsync(
			[(service.GetSongSettings(song, guitar), new()), (service.GetSongSettings(song, bass), new())], device, cancellationToken: token);
		Row(song).Instruments.ShouldBe("Bass Guitar, Guitar");
		SongCatalogItem assignedRow = Row(song);
		await service.SaveSongSettingsAsync(service.GetSongSettings(song, guitar), new(2), device, cancellationToken: token);
		Row(song).ShouldBeSameAs(assignedRow);

		InstrumentProfileInfo profile = service.GetProfiles().Single(item => item.Id == guitar);
		await service.SaveProfileAsync(profile, "Acoustic Guitar", device, token);
		session.GetSetlistEntries(list).Single().Song.Instruments.ShouldBe("Acoustic Guitar, Bass Guitar");
		await service.SaveSongSettingsBatchAsync(
			[(service.GetSongSettings(song, guitar), null), (service.GetSongSettings(song, bass), null)], device, cancellationToken: token);
		Row(song).Instruments.ShouldBeEmpty();
		Row(other).ShouldBeSameAs(otherRow);

		SongEditDocument edit = await session.GetSongEditAsync(other, token);
		SongEditMetadata metadata = new(edit.Title, edit.Artists, edit.Tags)
		{
			Scalars = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal)
			{
				["album"] = ["Catalog Album"],
				["duration"] = [],
			},
		};
		await session.SaveSongEditAsync(edit, metadata, null, device, token);
		await session.ReloadAsync(token);
		Row(other).AdditionalMetadata!["album"].ShouldBe("Catalog Album");
		Row(other).AdditionalMetadata!.ContainsKey("duration").ShouldBeFalse();
		(await session.GetSongEditAsync(other, token)).Text.ShouldBe(edit.Text);
		session.GetSetlistEntries(list).Single().Song.Instruments.ShouldBeEmpty();
	}

	[TestMethod]
	public async Task AssignmentBatchRollsBackAllChangesWhenAnySnapshotIsStale()
	{
		var token = this.TestContext.CancellationToken;
		var (session, service, store, location, device, song, guitar) = await CreateAsync(token);
		Guid piano = await service.SaveProfileAsync(null, "Piano", device, token);
		SongInstrumentSnapshot stale = service.GetSongSettings(song, piano);
		await service.SaveSongSettingsAsync(stale, new(2), device, cancellationToken: token);
		string before = await store.ReadDatabaseJsonAsync(location, token);
		await Should.ThrowAsync<InvalidOperationException>(() => service.SaveSongSettingsBatchAsync(
			[(service.GetSongSettings(song, guitar), new(1)), (stale, new(3))], device, cancellationToken: token));
		service.GetSongSettings(song, guitar).SettingId.ShouldBeNull();
		service.GetSongSettings(song, piano).Options.TransposeSemitones.ShouldBe(2);
		session.Search(null).Single().Instruments.ShouldBe("Piano");
		(await store.ReadDatabaseJsonAsync(location, token)).ShouldBe(before);
		session.Database!.BookSettings.DefaultInstrumentId = Guid.NewGuid();
		DatabaseValidation.Validate(session.Database).ShouldContain(problem => problem.Path == "bookSettings.defaultInstrumentId");
	}

	[TestMethod]
	public async Task QuickDisplayAdjustmentsDoNotChangeSourceOrPersistedSettings()
	{
		var token = this.TestContext.CancellationToken;
		var (session, _, store, location, _, song, _) = await CreateAsync(token);
		string before = await store.ReadDatabaseJsonAsync(location, token);
		BookSongPresentation original = await session.GetPresentationAsync(song, cancellationToken: token);
		BookSongPresentation transposed = await session.GetPresentationAsync(song, transposeOffset: 2, cancellationToken: token);
		transposed.Html!.ShouldContain(">D</span>");
		BookSongPresentation numbered = await session.GetPresentationAsync(song, notationOverride: "Roman", cancellationToken: token);
		numbered.Html!.ShouldContain(">I</span>");
		(await session.GetPresentationAsync(song, cancellationToken: token)).Html.ShouldBe(original.Html);
		(await store.ReadDatabaseJsonAsync(location, token)).ShouldBe(before);
		(await session.GetSongEditAsync(song, token)).Text.ShouldBe("{key: C}\r\n[C]Words");
	}

	[TestMethod]
	[DataRow(CapoBehavior.DisplayOnly)]
	[DataRow(CapoBehavior.AffectsShownChords)]
	[DataRow(CapoBehavior.RaiseShownChords)]
	public async Task NumberedChordsUseTheDisplayedKeyWhileTheTransposePickerUsesTheSoundingKey(CapoBehavior behavior)
	{
		var token = this.TestContext.CancellationToken;
		var (session, service, _, _, device, _, guitar) = await CreateAsync(token);
		const string Source = "{key: Bb}\r\n{capo: 3}\r\n[G]Start [C]Change";
		Guid song = await session.CreateSongAsync("Capo shapes", [], [], Source, device, token);
		Guid alternate = await service.SaveProfileAsync(null, "Electric Guitar", device, token);
		await service.SaveSongSettingsAsync(service.GetSongSettings(song, guitar), new(), device, cancellationToken: token);
		await service.SaveSongSettingsAsync(
			service.GetSongSettings(song, alternate), new(CapoBehavior: behavior), device, cancellationToken: token);
		BookSongPresentation number = await session.GetPresentationAsync(
			song, activeInstrumentId: alternate, notationOverride: "Nashville", cancellationToken: token);
		number.Html!.ShouldContain(">1</span>");
		number.Html!.ShouldContain(">4</span>");
		number.OriginalKey.ShouldBe("Bb");
		BookSongPresentation roman = await session.GetPresentationAsync(
			song, activeInstrumentId: alternate, notationOverride: "Roman", transposeOffset: 2, cancellationToken: token);
		roman.Html!.ShouldContain(">I</span>");
		roman.Html!.ShouldContain(">IV</span>");
		roman.OriginalKey.ShouldBe("Bb");
		(await session.GetSongEditAsync(song, token)).Text.ShouldBe(Source);
	}

	[TestMethod]
	public async Task PreferredCapoSheetNumbersWrittenShapesInItsOwnKey()
	{
		var token = this.TestContext.CancellationToken;
		var (session, service, _, _, device, _, guitar) = await CreateAsync(token);
		Guid song = await session.CreateSongAsync("Two arrangements", [], [], "{key: B}\r\n[B]Concert [E]Change", device, token);
		const string Shapes = "{key: B}\r\n{capo: 4}\r\n[G]Shapes [C]Change [D/F#]Bass";
		string source = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".cho");
		try
		{
			await File.WriteAllTextAsync(source, Shapes, token);
			await session.ImportSongFilesAsync(song, [source], device, token);
			var sheets = session.GetSongFiles(song);
			Guid alternate = sheets.Single(file => !file.IsDefault).Id;
			await service.SaveSongSettingsAsync(
				service.GetSongSettings(song, guitar), new(CapoFret: 0, PreferredSongFileId: alternate), device, cancellationToken: token);

			var chart = await session.GetPresentationAsync(song, activeInstrumentId: guitar, notationOverride: "Letter (Nashville)", cancellationToken: token);
			chart.SongFileId.ShouldBe(alternate);
			chart.OriginalKey.ShouldBe("B");
			chart.Html!.ShouldContain(">G<span class=\"chord-secondary\"> (1)</span>");
			chart.Html!.ShouldContain(">C<span class=\"chord-secondary\"> (4)</span>");
			chart.Html!.ShouldContain(">D/F#<span class=\"chord-secondary\"> (5/7)</span>");
			var shifted = await session.GetPresentationAsync(
				song, activeInstrumentId: guitar, notationOverride: "Nashville", transposeOffset: 2, cancellationToken: token);
			shifted.Html!.ShouldContain(">1</span>");
			shifted.Html!.ShouldContain(">4</span>");
			Guid defaultSheet = sheets.Single(file => file.IsDefault).Id;
			var concert = await session.GetPresentationAsync(
				song, activeInstrumentId: guitar, notationOverride: "Nashville", sheetOverride: defaultSheet, cancellationToken: token);
			concert.Html!.ShouldContain(">1</span>");
			(await session.GetSongFileEditAsync(song, alternate, token)).Text.ShouldBe(Shapes);
		}
		finally
		{
			File.Delete(source);
		}
	}

	[TestMethod]
	public async Task BassDefaultsToRaisingByTheInheritedCapoAndEntryChoiceLeavesOtherOccurrencesIntact()
	{
		var token = this.TestContext.CancellationToken;
		var (session, service, _, _, device, _, guitar) = await CreateAsync(token);
		Guid song = await session.CreateSongAsync("Capo shapes", [], [], "{key: Bb}\n{capo: 3}\n[G]Start [C]Change", device, token);
		Guid bass = await service.SaveProfileAsync(null, "Bass Guitar", device, token);
		SongInstrumentSnapshot acoustic = service.GetSongSettings(song, guitar);
		acoustic.Options.ShouldBe(new SongInstrumentOptions());
		await service.SaveSongSettingsAsync(acoustic, acoustic.Options, device, cancellationToken: token);
		service.GetNewAssignmentOptions(song, bass).ShouldBe(new(0, null, CapoBehavior.RaiseShownChords));
		Guid list = await session.CreateSetlistAsync("Practice", device, token);
		IReadOnlyList<Guid> entries = await session.AddSongsToSetlistAsync(list, [song, song], device, token);
		SetlistEntrySettings entry = session.GetSetlistEntrySettings(list, entries[0]);
		await service.SaveSongAndEntrySettingsAsync([], device, entry, bass, cancellationToken: token);
		await session.ReloadAsync(token);

		service.GetAssignedProfiles(song).Single().Id.ShouldBe(guitar);
		service.GetAssignedProfiles(song, bass).Count.ShouldBe(2);
		session.GetSetlistEntrySettings(list, entries[1]).InstrumentProfileId.ShouldBeNull();
		BookSongPresentation bassChart = await session.GetPresentationAsync(song, list, entries[0], cancellationToken: token);
		bassChart.Html!.ShouldContain(">Bb</span>");
		bassChart.Html!.ShouldContain(">Eb</span>");
		bassChart.OriginalKey.ShouldBe("Bb");
		bassChart.PerformanceDescription.ShouldBe("Capo 3 (Up)");
		(await session.GetPresentationAsync(song, list, entries[1], cancellationToken: token)).Html!.ShouldContain(">G</span>");
		await Should.ThrowAsync<InvalidOperationException>(
			() => service.SaveSongAndEntrySettingsAsync([], device, entry, null, cancellationToken: token));

		InstrumentProfileInfo profile = service.GetProfiles().Single(item => item.Id == bass);
		await service.SaveDefaultsAsync(profile.BookId, 0, null, [(profile, InstrumentCapoMode.Down)], device, token);
		await session.ReloadAsync(token);
		service.GetNewAssignmentOptions(song, bass).ShouldBe(new(0, null, CapoBehavior.AffectsShownChords));
		service.GetSongSettings(song, guitar).Options.ShouldBe(new SongInstrumentOptions());
	}

	[TestMethod]
	[DataRow("Bass Guitar")]
	[DataRow("Piano")]
	public async Task InheritedFretTracksCatalogChangesAndExistingCapoFreeArrangementKeepsItsKey(string instrument)
	{
		var token = this.TestContext.CancellationToken;
		var (session, service, _, _, device, _, guitar) = await CreateAsync(token);
		const string Source = "{key: C}\r\n{capo: 5}\r\n[G]Start";
		Guid song = await session.CreateSongAsync("Inherited capo", [], [], Source, device, token);
		Guid profile = await service.SaveProfileAsync(null, instrument, device, token);
		Guid capoFree = await CreateCapoFreeProfileAsync(service, "Capo-free instrument", device, token);
		SongInstrumentSnapshot seed = service.GetSongSettings(song, profile);
		await service.SaveSongSettingsAsync(seed, new(5, 0), device, cancellationToken: token);
		BookSongPresentation legacy = await session.GetPresentationAsync(song, activeInstrumentId: profile, cancellationToken: token);
		legacy.OriginalKey.ShouldBe("C");
		legacy.Html!.ShouldContain(">C</span>");

		SongInstrumentOptions defaults = service.GetNewAssignmentOptions(song, profile);
		await service.SaveSongSettingsAsync(service.GetSongSettings(song, profile), defaults, device, cancellationToken: token);
		service.GetNewAssignmentOptions(song, capoFree).ShouldBe(new(5, 0));
		SongEditDocument edit = await session.GetSongEditAsync(song, token);
		SongEditMetadata metadata = new(edit.Title, edit.Artists, edit.Tags)
		{
			Scalars = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal) { ["capo"] = ["4"] },
		};
		await session.SaveSongEditAsync(edit, metadata, null, device, token);
		await session.ReloadAsync(token);
		service.GetSongSettings(song, profile).Options.ShouldBe(new(0, null, CapoBehavior.RaiseShownChords));
		BookSongPresentation chart = await session.GetPresentationAsync(song, activeInstrumentId: profile, cancellationToken: token);
		chart.Html!.ShouldContain(">B</span>");
		chart.PerformanceDescription.ShouldBe("Capo 4 (Up)");
		service.GetNewAssignmentOptions(song, guitar).ShouldBe(new SongInstrumentOptions());
	}

	[TestMethod]
	public async Task SourceCapoShapesSeedPianoAtSoundingPitch()
	{
		var token = this.TestContext.CancellationToken;
		var (session, service, _, _, device, _, guitar) = await CreateAsync(token);
		const string Source = "{key: Db}\r\n{capo: 1}\r\n[C]Words [F]more [G/B]end";
		Guid song = await session.CreateSongAsync("Capo shapes", [], [], Source, device, token);
		Guid piano = await service.SaveProfileAsync(null, "Piano", device, token);
		await service.SaveSongSettingsBatchAsync(
			[
				(service.GetSongSettings(song, guitar), new()),
				(service.GetSongSettings(song, piano), service.GetSongSettings(song, piano).Options),
			],
			device,
			cancellationToken: token);
		BookSongPresentation acoustic = await session.GetPresentationAsync(song, activeInstrumentId: guitar, cancellationToken: token);
		service.GetSongSettings(song, piano).Options.ShouldBe(new(0, null, CapoBehavior.RaiseShownChords));
		BookSongPresentation keyboard = await session.GetPresentationAsync(song, activeInstrumentId: piano, cancellationToken: token);
		keyboard.OriginalKey.ShouldBe("Db");
		keyboard.Html!.ShouldContain("class=\"metadata-value\">Db</span>");
		keyboard.Html!.ShouldContain(">Db</span>");
		keyboard.Html!.ShouldContain(">Gb</span>");
		keyboard.Html!.ShouldContain(">Ab/C</span>");
		keyboard.Html!.ShouldNotContain(">C#</span>");
		acoustic.OriginalKey.ShouldBe("Db");
		acoustic.Html!.ShouldContain("class=\"metadata-value\">Db</span>");
		BookSongPresentation raised = await session.GetPresentationAsync(song, activeInstrumentId: piano, transposeOffset: 2, cancellationToken: token);
		raised.OriginalKey.ShouldBe("Db");
		raised.Html!.ShouldContain("class=\"metadata-value\">D#</span>");
		raised.Html!.ShouldContain(">D#</span>");
		(await session.GetPresentationAsync(song, activeInstrumentId: guitar, cancellationToken: token)).Html.ShouldBe(acoustic.Html);
		(await session.GetSongEditAsync(song, token)).Text.ShouldBe(Source);
	}

	[TestMethod]
	[DataRow(CapoBehavior.DisplayOnly, "C", 1)]
	[DataRow(CapoBehavior.AffectsShownChords, "Db", 0)]
	[DataRow(CapoBehavior.RaiseShownChords, "B", 2)]
	public async Task PianoCapoCompensationPreservesConcertKey(CapoBehavior behavior, string chord, int pianoOffset)
	{
		var token = this.TestContext.CancellationToken;
		var (session, service, _, _, device, _, guitar) = await CreateAsync(token);
		Guid song = await session.CreateSongAsync("Concert key", [], [], "{key: Db}\r\n{capo: 1}\r\n[" + chord + "]Words [F#]color", device, token);
		await service.SaveDefaultAsync(session.Database!.Id, session.Database.BookSettings.Revision.Revision, guitar, device, token);
		await service.SaveSongSettingsAsync(service.GetSongSettings(song, guitar), new(CapoBehavior: behavior), device, cancellationToken: token);
		Guid piano = await CreateCapoFreeProfileAsync(service, "Piano", device, token);
		SongInstrumentSnapshot seed = service.GetSongSettings(song, piano);
		seed.Options.TransposeSemitones.ShouldBe(pianoOffset);
		await service.SaveSongSettingsAsync(seed, seed.Options, device, cancellationToken: token);

		BookSongPresentation keyboard = await session.GetPresentationAsync(song, activeInstrumentId: piano, cancellationToken: token);
		keyboard.OriginalKey.ShouldBe("Db");
		keyboard.Html!.ShouldContain("class=\"metadata-value\">Db</span>");
		keyboard.Html!.ShouldContain(">Db</span>");
		Guid list = await session.CreateSetlistAsync("Set", device, token);
		Guid entry = await session.AddSongToSetlistAsync(list, song, device, token);
		await session.SaveSetlistEntrySettingsAsync(
			session.GetSetlistEntrySettings(list, entry), null, pianoOffset + 2, piano, device, token);
		BookSongPresentation changed = await session.GetPresentationAsync(song, list, entry, cancellationToken: token);
		changed.OriginalKey.ShouldBe("Eb");
		changed.Html!.ShouldContain("class=\"metadata-value\">Eb</span>");
		changed.Html!.ShouldContain(">Eb</span>");

		await service.SaveSongSettingsAsync(
			service.GetSongSettings(song, piano), seed.Options with { Spelling = AccidentalPreference.Sharps }, device, cancellationToken: token);
		BookSongPresentation sharps = await session.GetPresentationAsync(song, activeInstrumentId: piano, cancellationToken: token);
		sharps.Html!.ShouldContain("class=\"metadata-value\">Db</span>");
		sharps.Html!.ShouldContain(">C#</span>");

		(await session.GetSongEditAsync(song, token)).Text!.ShouldContain("[" + chord + "]Words");
	}

	[TestMethod]
	[DataRow("{capo: 1}\r\n[C]Words", "C#")]
	[DataRow("[C]Words", "C")]
	public async Task PianoWithoutDeclaredKeyUsesDisplayedChordKey(string text, string expectedKey)
	{
		var token = this.TestContext.CancellationToken;
		var (session, service, _, _, device, _, _) = await CreateAsync(token);
		Guid song = await session.CreateSongAsync("No key", [], [], text, device, token);
		Guid piano = await service.SaveProfileAsync(null, "Piano", device, token);

		BookSongPresentation keyboard = await session.GetPresentationAsync(song, activeInstrumentId: piano, cancellationToken: token);
		keyboard.OriginalKey.ShouldBe(expectedKey);
		keyboard.Html!.ShouldContain($">{expectedKey}</span>");
	}

	[TestMethod]
	public async Task FlatKeyRespellsChordsWithoutChangingPitch()
	{
		var token = this.TestContext.CancellationToken;
		var (session, _, _, _, device, _, guitar) = await CreateAsync(token);
		Guid song = await session.CreateSongAsync("Spelling", [], [], "{key: Db}\r\n[C#]Words [F#]more [G#/C]end", device, token);

		BookSongPresentation chart = await session.GetPresentationAsync(song, activeInstrumentId: guitar, cancellationToken: token);
		chart.OriginalKey.ShouldBe("Db");
		chart.Html!.ShouldContain(">Db</span>");
		chart.Html!.ShouldContain(">Gb</span>");
		chart.Html!.ShouldContain(">Ab/C</span>");
	}

	[TestMethod]
	[DataRow(8, "F#", "F♯ (+8)")]
	[DataRow(-4, "Gb", "G♭ (-4)")]
	[DataRow(0, "Bb", "B♭ (0)")]
	public async Task QuickTransposeUsesDirectionalSpellingForTheSamePitch(int offset, string chord, string label)
	{
		var token = this.TestContext.CancellationToken;
		var (session, service, _, _, device, _, guitar) = await CreateAsync(token);
		Guid song = await session.CreateSongAsync("Quick spelling", [], [], "{key: Bb}\r\n[Bb]Words", device, token);
		await service.SaveSongSettingsAsync(
			service.GetSongSettings(song, guitar), new(Spelling: AccidentalPreference.Flats), device, cancellationToken: token);
		BookSongPresentation chart = await session.GetPresentationAsync(
			song, activeInstrumentId: guitar, transposeOffset: offset, cancellationToken: token);
		chart.OriginalKey.ShouldBe("Bb");
		chart.Html!.ShouldContain($">{chord}</span>");
		TransposeChoice.GetLabel(chart.OriginalKey, offset).ShouldBe(label);
	}

	[TestMethod]
	[DataRow(CapoBehavior.DisplayOnly, 4, "E")]
	[DataRow(CapoBehavior.AffectsShownChords, 2, "D")]
	[DataRow(CapoBehavior.RaiseShownChords, 6, "F#")]
	public async Task CapoFreePresetMatchesCapoedDefaultInstrument(
		CapoBehavior behavior, int pianoTranspose, string pianoChord)
	{
		var token = this.TestContext.CancellationToken;
		var (session, service, store, location, device, song, guitar) = await CreateAsync(token);
		await service.SaveDefaultAsync(session.Database!.Id, session.Database.BookSettings.Revision.Revision, guitar, device, token);
		await service.SaveSongSettingsAsync(service.GetSongSettings(song, guitar), new(2, 2, behavior), device, cancellationToken: token);
		Guid piano = await CreateCapoFreeProfileAsync(service, "Piano", device, token);
		SongInstrumentSnapshot seed = service.GetSongSettings(song, piano);
		seed.Options.TransposeSemitones.ShouldBe(pianoTranspose);
		seed.Options.CapoFret.ShouldBe(0);
		seed.Options.CapoBehavior.ShouldBe(CapoBehavior.DisplayOnly);
		await service.SaveSongSettingsAsync(seed, seed.Options, device, cancellationToken: token);
		(await session.GetPresentationAsync(song, activeInstrumentId: piano, cancellationToken: token)).Html!.ShouldContain(">" + pianoChord + "</span>");
		string before = await store.ReadDatabaseJsonAsync(location, token);
		service.GetSongSettings(song, piano).Options.TransposeSemitones.ShouldBe(pianoTranspose);
		(await store.ReadDatabaseJsonAsync(location, token)).ShouldBe(before);
		(await session.GetSongEditAsync(song, token)).Text.ShouldBe("{key: C}\r\n[C]Words");
	}

	[TestMethod]
	[DataRow(CapoBehavior.DisplayOnly, 3, "D")]
	[DataRow(CapoBehavior.AffectsShownChords, 3, "B")]
	[DataRow(CapoBehavior.RaiseShownChords, 3, "F")]
	[DataRow(CapoBehavior.RaiseShownChords, 0, "D")]
	public async Task CapoModesApplyAfterIndependentTransposeAndRoundTrip(CapoBehavior behavior, int capo, string expectedChord)
	{
		var token = this.TestContext.CancellationToken;
		var (session, service, store, location, device, song, guitar) = await CreateAsync(token);
		await service.SaveSongSettingsAsync(service.GetSongSettings(song, guitar), new(2, capo, behavior), device, cancellationToken: token);
		(await session.GetPresentationAsync(song, activeInstrumentId: guitar, cancellationToken: token)).Html!.ShouldContain(">" + expectedChord + "</span>");
		ChordDatabase saved = DatabaseJson.Deserialize(await store.ReadDatabaseJsonAsync(location, token));
		saved.SongInstrumentSettings.Single().CapoBehavior.ShouldBe(behavior);
		await Should.ThrowAsync<ArgumentOutOfRangeException>(() => service.SaveSongSettingsAsync(
			service.GetSongSettings(song, guitar), new(0, 2, (CapoBehavior)99), device, cancellationToken: token));
	}

	[TestMethod]
	public async Task CapoFreePresetUsesPendingReferenceWithoutOverwritingSavedSettings()
	{
		var token = this.TestContext.CancellationToken;
		var (session, service, _, _, device, _, guitar) = await CreateAsync(token);
		Guid song = await session.CreateSongAsync("Inherited capo", [], [], "{capo: 3}\r\n[C]Words", device, token);
		Guid piano = await CreateCapoFreeProfileAsync(service, "Piano", device, token);
		await service.SaveDefaultAsync(session.Database!.Id, session.Database.BookSettings.Revision.Revision, guitar, device, token);
		await service.SaveSongSettingsAsync(
			service.GetSongSettings(song, guitar), new(1, null, CapoBehavior.AffectsShownChords), device, cancellationToken: token);
		SongInstrumentSnapshot seed = service.GetSongSettings(song, piano);
		seed.Options.TransposeSemitones.ShouldBe(1);
		service.GetNewAssignmentOptions(song, piano, new(1, null, CapoBehavior.RaiseShownChords)).TransposeSemitones.ShouldBe(7);
		await service.SaveSongSettingsAsync(seed, seed.Options, device, cancellationToken: token);
		await service.SaveSongSettingsAsync(
			service.GetSongSettings(song, guitar), new(1, null, CapoBehavior.RaiseShownChords), device, cancellationToken: token);
		service.GetSongSettings(song, piano).Options.TransposeSemitones.ShouldBe(1);
		await service.SaveDefaultAsync(session.Database.Id, session.Database.BookSettings.Revision.Revision, piano, device, token);
		await service.SaveSongSettingsAsync(service.GetSongSettings(song, piano), null, device, cancellationToken: token);
		service.GetSongSettings(song, piano).Options.TransposeSemitones.ShouldBe(7);
	}

	[TestMethod]
	public async Task EntryTransposeReplacesSongOffsetAndCapoOnlyChangesShapesWhenRequested()
	{
		var token = this.TestContext.CancellationToken;
		var (session, service, store, location, device, song, guitar) = await CreateAsync(token);
		SongInstrumentSnapshot original = service.GetSongSettings(song, guitar);
		await service.SaveSongSettingsAsync(original, new(2, 2, CapoBehavior.DisplayOnly), device, cancellationToken: token);
		BookSongPresentation sounding = await session.GetPresentationAsync(song, activeInstrumentId: guitar, cancellationToken: token);
		sounding.Html!.ShouldContain(">D</span>");
		sounding.PerformanceDescription.ShouldBe("Transpose +2 · Capo 2");
		await service.SaveSongSettingsAsync(
			service.GetSongSettings(song, guitar), new(2, 2, CapoBehavior.AffectsShownChords), device, cancellationToken: token);
		(await session.GetPresentationAsync(song, activeInstrumentId: guitar, cancellationToken: token)).Html!.ShouldContain(">C</span>");
		Guid list = await session.CreateSetlistAsync("Set", device, token);
		Guid entry = await session.AddSongToSetlistAsync(list, song, device, token);
		Guid repeat = await session.AddSongToSetlistAsync(list, song, device, token);
		await session.SaveSetlistEntrySettingsAsync(session.GetSetlistEntrySettings(list, entry), null, 5, guitar, device, token);
		(await session.GetPresentationAsync(song, list, entry, cancellationToken: token)).Html!.ShouldContain(">D#</span>");
		(await session.GetPresentationAsync(song, list, repeat, guitar, token)).Html!.ShouldContain(">C</span>");
		await session.ReloadAsync(token);
		service.GetSongSettings(song, guitar).Options.CapoBehavior.ShouldBe(CapoBehavior.AffectsShownChords);
		(await session.GetSongEditAsync(song, token)).Text.ShouldBe("{key: C}\r\n[C]Words");
		(await store.ReadDatabaseJsonAsync(location, token)).ShouldContain("Guitar");
	}

	[TestMethod]
	public async Task PromotionClearsOnlySelectedEntryAndRejectsStaleAtomicSave()
	{
		var token = this.TestContext.CancellationToken;
		var (session, service, _, _, device, song, guitar) = await CreateAsync(token);
		Guid list = await session.CreateSetlistAsync("Set", device, token);
		Guid entry = await session.AddSongToSetlistAsync(list, song, device, token);
		Guid repeat = await session.AddSongToSetlistAsync(list, song, device, token);
		await session.SaveSetlistEntrySettingsAsync(session.GetSetlistEntrySettings(list, entry), null, 5, guitar, device, token);
		SetlistEntrySettings stale = session.GetSetlistEntrySettings(list, entry);
		await session.SaveSetlistEntrySettingsAsync(session.GetSetlistEntrySettings(list, repeat), null, -3, guitar, device, token);
		SongInstrumentSnapshot original = service.GetSongSettings(song, guitar);
		await Should.ThrowAsync<InvalidOperationException>(() => service.SaveSongSettingsAsync(original, new(2), device, stale, token));
		service.GetSongSettings(song, guitar).SettingId.ShouldBeNull();
		await service.SaveSongSettingsAsync(service.GetSongSettings(song, guitar), new(2), device, session.GetSetlistEntrySettings(list, entry), token);
		session.GetSetlistEntrySettings(list, entry).TransposeSemitones.ShouldBeNull();
		session.GetSetlistEntrySettings(list, repeat).TransposeSemitones.ShouldBe(-3);
		service.GetSongSettings(song, guitar).Options.TransposeSemitones.ShouldBe(2);
		await Should.ThrowAsync<InvalidOperationException>(() => service.SaveSongSettingsAsync(original, new(4), device, cancellationToken: token));
	}

	[TestMethod]
	public async Task ProfileAndSettingDeletionUseTombstonesAndRejectReferences()
	{
		var token = this.TestContext.CancellationToken;
		var (session, service, _, _, device, song, guitar) = await CreateAsync(token);
		InstrumentProfileInfo profile = service.GetProfiles().Single();
		await service.SaveProfileAsync(profile, "Acoustic", device, token);
		await Should.ThrowAsync<InvalidOperationException>(() => service.SaveProfileAsync(profile, "Stale", device, token));
		await Should.ThrowAsync<ArgumentException>(() => service.SaveProfileAsync(null, "acoustic", device, token));
		await service.SaveSongSettingsAsync(service.GetSongSettings(song, guitar), new(1), device, cancellationToken: token);
		Guid settingId = service.GetSongSettings(song, guitar).SettingId!.Value;
		await Should.ThrowAsync<InvalidOperationException>(() => service.DeleteProfileAsync(service.GetProfiles().Single(), device, token));
		await service.SaveSongSettingsAsync(service.GetSongSettings(song, guitar), null, device, cancellationToken: token);
		await service.DeleteProfileAsync(service.GetProfiles().Single(), device, token);
		service.GetProfiles().ShouldBeEmpty();
		session.Database!.Tombstones.Any(item => item.EntityId == settingId && item.EntityType == nameof(SongInstrumentSetting)).ShouldBeTrue();
		session.Database.Tombstones.Any(item => item.EntityId == guitar && item.EntityType == nameof(InstrumentProfile)).ShouldBeTrue();
	}

	[TestMethod]
	public async Task InstrumentEditsAvoidAssetIOAndInvalidateOnlyEffectiveRender()
	{
		var token = this.TestContext.CancellationToken;
		string root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
		Directory.CreateDirectory(root);
		try
		{
			Guid device = Guid.NewGuid();
			using FileSystemBookStore store = new(root);
			BookLocation location = await store.CreateLegacyBookAsync("Locked", device, token);
			BookApplicationSession session = new();
			await session.ActivateAsync(store, location, token);
			Guid song = await session.CreateSongAsync("Song", [], [], "{key: C}\r\n[C]Words", device, token);
			Guid other = await session.CreateSongAsync("Other", [], [], "[G]Words", device, token);
			InstrumentSettingsService service = new(session);
			Guid guitar = await service.SaveProfileAsync(null, "Guitar", device, token);
			string? html = (await session.GetPresentationAsync(song, activeInstrumentId: guitar, cancellationToken: token)).Html;
			SongCatalogItem row = session.Search("Other").Single();
			List<FileStream> locks = [];
			try
			{
				foreach (SongFile file in session.Database!.SongFiles)
				{
					locks.Add(new FileStream(Path.Combine(store.GetDirectory(location), file.RelativePath), FileMode.Open, FileAccess.Read, FileShare.None));
				}

				await service.EnsureDefaultsAsync(device, token);
				await service.SaveDefaultAsync(session.Database!.Id, session.Database.BookSettings.Revision.Revision, guitar, device, token);
				await service.SaveSongSettingsAsync(
					service.GetSongSettings(song, guitar), new(0, 4, CapoBehavior.DisplayOnly), device, cancellationToken: token);
				(await session.GetPresentationAsync(song, activeInstrumentId: guitar, cancellationToken: token)).Html.ShouldBeSameAs(html);
				session.Search("Other").Single().ShouldBeSameAs(row);
				await service.SaveSongSettingsAsync(service.GetSongSettings(song, guitar), new(1), device, cancellationToken: token);
				await Should.ThrowAsync<IOException>(() => session.GetPresentationAsync(song, activeInstrumentId: guitar, cancellationToken: token));
			}
			finally
			{
				foreach (FileStream stream in locks)
				{
					stream.Dispose();
				}
			}

			(await session.GetPresentationAsync(song, activeInstrumentId: guitar, cancellationToken: token)).Html!.ShouldContain(">C#</span>");
			(await session.GetSongEditAsync(other, token)).Text.ShouldBe("[G]Words");
		}
		finally
		{
			Directory.Delete(root, recursive: true);
		}
	}

	[TestMethod]
	public async Task InvalidSettingsAreRejectedBeforeMutatingAndDuplicatesAreInvalid()
	{
		var token = this.TestContext.CancellationToken;
		var (session, service, _, _, device, song, guitar) = await CreateAsync(token);
		SongInstrumentSnapshot original = service.GetSongSettings(song, guitar);
		await Should.ThrowAsync<ArgumentOutOfRangeException>(() => service.SaveSongSettingsAsync(original, new(25), device, cancellationToken: token));
		await Should.ThrowAsync<ArgumentOutOfRangeException>(() => service.SaveSongSettingsAsync(original, new(0, -1), device, cancellationToken: token));
		await Should.ThrowAsync<ArgumentException>(
			() => service.SaveSongSettingsAsync(original, new(PreferredSongFileId: Guid.NewGuid()), device, cancellationToken: token));
		service.GetSongSettings(song, guitar).SettingId.ShouldBeNull();
		await service.SaveSongSettingsAsync(service.GetSongSettings(song, guitar), new(), device, cancellationToken: token);
		session.Database!.SongInstrumentSettings.Add(new() { Id = Guid.NewGuid(), SongId = song, InstrumentProfileId = guitar });
		DatabaseValidation.Validate(session.Database).Any(problem => problem.Message.Contains("only one setting")).ShouldBeTrue();
	}

	[TestMethod]
	public async Task SpellingAndLyricOnlyProjectionAreSafeAndExplicit()
	{
		var token = this.TestContext.CancellationToken;
		var (session, service, _, _, device, song, guitar) = await CreateAsync(token);
		await service.SaveSongSettingsAsync(
			service.GetSongSettings(song, guitar), new(1, Spelling: AccidentalPreference.Flats), device, cancellationToken: token);
		(await session.GetPresentationAsync(song, activeInstrumentId: guitar, cancellationToken: token)).Html!.ShouldContain(">Db</span>");
		Guid lyrics = await session.CreateSongAsync("Lyrics", [], [], "Words without chords", device, token);
		await service.SaveSongSettingsAsync(
			service.GetSongSettings(lyrics, guitar), new(4, Spelling: AccidentalPreference.Flats), device, cancellationToken: token);
		(await session.GetPresentationAsync(lyrics, activeInstrumentId: guitar, cancellationToken: token)).Html!.ShouldContain("Words without chords");
	}

	[TestMethod]
	public async Task PreferredSheetFallsBackFromArchivedEntryToInstrument()
	{
		var token = this.TestContext.CancellationToken;
		var (session, service, _, _, device, song, guitar) = await CreateAsync(token);
		Guid defaultFile = session.GetSongFiles(song).Single().Id;
		string source = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".cho");
		try
		{
			await File.WriteAllTextAsync(source, "[G]Alternate", token);
			await session.ImportSongFilesAsync(song, [source], device, token);
			Guid alternate = session.GetSongFiles(song).Single(file => file.Id != defaultFile).Id;
			await service.SaveSongSettingsAsync(
				service.GetSongSettings(song, guitar), new(PreferredSongFileId: alternate), device, cancellationToken: token);
			Guid list = await session.CreateSetlistAsync("Set", device, token);
			Guid entry = await session.AddSongToSetlistAsync(list, song, device, token);
			await session.SaveSetlistEntrySettingsAsync(session.GetSetlistEntrySettings(list, entry), defaultFile, null, guitar, device, token);
			(await session.GetPresentationAsync(song, list, entry, cancellationToken: token)).SongFileId.ShouldBe(defaultFile);
			await session.SetSongFileArchivedAsync(song, defaultFile, true, device, token);
			(await session.GetPresentationAsync(song, list, entry, cancellationToken: token)).SongFileId.ShouldBe(alternate);
		}
		finally
		{
			File.Delete(source);
		}
	}
	#endregion

	#region Private Methods

	private static async Task<Guid> CreateCapoFreeProfileAsync(InstrumentSettingsService service, string name, Guid device, CancellationToken token)
	{
		Guid id = await service.SaveProfileAsync(null, name, device, token);
		InstrumentProfileInfo profile = service.GetProfiles().Single(item => item.Id == id);
		await service.SaveDefaultsAsync(profile.BookId, 0, null, [(profile, InstrumentCapoMode.ConcertPitch)], device, token);
		return id;
	}

	private static async Task<(BookApplicationSession Session, InstrumentSettingsService Service, InMemoryBookStore Store,
		BookLocation Location, Guid Device, Guid Song, Guid Guitar)> CreateAsync(CancellationToken token)
	{
		Guid device = Guid.NewGuid();
		InMemoryBookStore store = new();
		BookLocation location = await store.CreateLegacyBookAsync("Instruments", device, token);
		BookApplicationSession session = new();
		await session.ActivateAsync(store, location, token);
		Guid song = await session.CreateSongAsync("Song", [], [], "{key: C}\r\n[C]Words", device, token);
		InstrumentSettingsService service = new(session);
		Guid guitar = await service.SaveProfileAsync(null, "Guitar", device, token);
		return (session, service, store, location, device, song, guitar);
	}

	#endregion
}
