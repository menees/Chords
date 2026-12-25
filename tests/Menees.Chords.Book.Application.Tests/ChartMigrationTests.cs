#region Using Directives

using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Menees.Chords.Db;

#endregion

namespace Menees.Chords.Book.Application.Tests;

[TestClass]
public sealed class ChartMigrationTests
{
	#region Public Properties

	public TestContext TestContext { get; set; } = null!;

	#endregion

	#region Public Methods

	[TestMethod]
	public async Task SplitPreservesSourceAndEntryIdentityAndUsesOnlyTheSelectedChartsCapo()
	{
		CancellationToken token = this.TestContext.CancellationToken;
		Guid device = Guid.NewGuid();
		InMemoryBookStore store = new();
		BookLocation location = await store.CreateLegacyBookAsync("Legacy", device, token);
		BookApplicationSession app = new();
		await app.ActivateAsync(store, location, token);
		const string Guitar = "{key: Bb}\r\n{capo: 3}\r\n[G]Guitar";
		const string Bass = "{key: G}\n[G]Bass";
		Guid song = await app.CreateSongAsync("Example", ["Artist"], ["Tag"], Guitar, device, token);
		string path = Path.Combine(Path.GetTempPath(), "Example (Bass).cho");
		string root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
		Directory.CreateDirectory(root);
		try
		{
			path = Path.Combine(root, Path.GetFileName(path));
			await File.WriteAllTextAsync(path, Bass, token);
			await app.ImportSongFilesAsync(song, [path], device, token);
		}
		finally
		{
			Directory.Delete(root, recursive: true);
		}

		Guid file = app.GetSongFiles(song).Single(item => !item.IsDefault).Id;
		Guid list = await app.CreateSetlistAsync("Test", device, token);
		var ids = await app.AddSongsToSetlistAsync(list, [song, song], device, token);
		await app.SaveSetlistEntrySettingsAsync(app.GetSetlistEntrySettings(list, ids[1]), file, null, device, token);
		var profiles = new InstrumentSettingsService(app);
		Guid bass = await profiles.SaveProfileAsync(null, "Bass Guitar", device, token);
		SongInstrumentOptions options = new(CapoBehavior: CapoBehavior.RaiseShownChords, PreferredSongFileId: file);
		await profiles.SaveSongSettingsAsync(profiles.GetSongSettings(song, bass), options, device, cancellationToken: token);
		Guid guitar = await profiles.SaveProfileAsync(null, "Acoustic Guitar", device, token);
		await profiles.SaveDefaultAsync(app.Database!.Id, app.Database.BookSettings.Revision.Revision, guitar, device, token);
		await profiles.SaveSongSettingsAsync(profiles.GetSongSettings(song, guitar), new(), device, cancellationToken: token);

		(await BookChartMigration.UpgradeAsync(store, location, device, token)).ShouldBeTrue();
		(await BookChartMigration.UpgradeAsync(store, location, device, token)).ShouldBeFalse();
		await app.ReloadAsync(token);
		Song alternate = app.Database!.Songs.Single(item => item.Id != song);
		alternate.Title.ShouldBe("Example (Bass)");
		SongMetadata.GetValues(alternate, "capo").ShouldBeEmpty();
		alternate.Tags.ShouldBe(["Tag"]);
		app.Database.SongInstrumentSettings.ShouldBeEmpty();
		app.Database.Setlists.Single().Entries.Select(item => item.Id).ShouldBe(ids);
		app.Database.Setlists.Single().Entries.Select(item => item.SongId).ShouldBe([song, alternate.Id]);
		(await app.GetSongEditAsync(song, token)).Text.ShouldBe(Guitar);
		(await app.GetSongEditAsync(alternate.Id, token)).Text.ShouldBe(Bass);
		BookSongPresentation view = await app.GetPresentationAsync(alternate.Id, list, ids[1], cancellationToken: token);
		view.SongFileId.ShouldBe(file);
		view.OriginalKey.ShouldBe("G");
		view.Html!.ShouldContain(">G</span>");
		view.PerformanceDescription.ShouldBeNull();
		(await BookValidator.ValidateAsync(store, location, token)).IsValid.ShouldBeTrue();
	}

	[TestMethod]
	public async Task BassPresetIsScopedToTheSetlistAndCanBeOverriddenPerOccurrence()
	{
		CancellationToken token = this.TestContext.CancellationToken;
		Guid device = Guid.NewGuid();
		InMemoryBookStore store = new();
		BookLocation location = await store.CreateBookAsync("Presets", device, token);
		BookApplicationSession app = new();
		await app.ActivateAsync(store, location, token);
		const string Source = "{key: Bb}\n{capo: 3}\n[G]Shapes";
		Guid song = await app.CreateSongAsync("Song", [], [], Source, device, token);
		Guid list = await app.CreateSetlistAsync("Bass", device, token);
		var ids = await app.AddSongsToSetlistAsync(list, [song, song], device, token);
		SetlistEdit draft = app.GetSetlistEdit(list);
		draft.Value.PerformancePreset = PerformancePreset.Bass;
		draft.SetEntryPreset(ids[1], PerformancePreset.Song);
		draft.HasChanges.ShouldBeTrue();
		await app.SaveSetlistEditAsync(draft, device, token);
		await app.ReloadAsync(token);
		BookSongPresentation normal = await app.GetPresentationAsync(song, cancellationToken: token);
		BookSongPresentation bass = await app.GetPresentationAsync(song, list, ids[0], cancellationToken: token);
		BookSongPresentation exception = await app.GetPresentationAsync(song, list, ids[1], cancellationToken: token);
		normal.Html!.ShouldContain(">G</span>");
		normal.PerformanceDescription.ShouldBe("Capo 3");
		bass.OriginalKey.ShouldBe("Bb");
		bass.PerformanceDescription.ShouldBe("Bass");
		bass.Html!.ShouldContain(">Bb</span>");
		exception.ShouldBe(normal);
		(await app.GetPresentationAsync(song, cancellationToken: token)).ShouldBe(normal);
		(await app.GetSongEditAsync(song, token)).Text.ShouldBe(Source);
		app.Database!.Songs.Single().Performance.ShouldBe(new SongPerformance());
	}

	[TestMethod]
	public async Task ASecondActiveChartIsRejectedAndArchivedVersionsRemainAvailable()
	{
		CancellationToken token = this.TestContext.CancellationToken;
		Guid device = Guid.NewGuid();
		InMemoryBookStore store = new();
		BookLocation location = await store.CreateBookAsync("One chart", device, token);
		BookApplicationSession app = new();
		await app.ActivateAsync(store, location, token);
		Guid song = await app.CreateSongAsync("Song", [], [], "[C]Words", device, token);
		Guid file = app.GetSongFiles(song).Single().Id;
		Guid history = await app.DuplicateSongFileAsync(song, file, device, token);
		string saved = await store.ReadDatabaseJsonAsync(location, token);
		await Should.ThrowAsync<InvalidOperationException>(() => app.SetSongFileArchivedAsync(song, history, false, device, token));
		(await store.ReadDatabaseJsonAsync(location, token)).ShouldBe(saved);
		(await app.GetSongEditAsync(song, token)).FileId.ShouldBe(file);
		(await app.GetPresentationAsync(song, cancellationToken: token)).SongFileId.ShouldBe(file);
		ChordDatabase database = DatabaseJson.Deserialize(saved);
		database.SongFiles.Single(item => item.Id == history).IsArchived = false;
		Should.Throw<DatabaseValidationException>(() => DatabaseJson.Serialize(database));
	}

	#endregion
}
