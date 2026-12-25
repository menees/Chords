#region Using Directives

using System.Threading.Tasks;
using Menees.Chords.Db;

#endregion

namespace Menees.Chords.Book.Application.Tests;

[TestClass]
public sealed class DisplaySettingsTests
{
	#region Public Properties

	public TestContext TestContext { get; set; } = null!;

	#endregion

	#region Public Methods

	[TestMethod]
	public void PreviewIncludesSectionAndLinesUsingTheSelectedDisplaySettings()
	{
		string html = SongDisplaySettings.RenderPreview(new() { FontSize = 28, LineSpacing = 1.8, Theme = "Dark", NotationSystem = "Roman" });
		html.ShouldContain("section-header");
		html.ShouldContain("Verse");
		html.ShouldContain("Sample");
		html.ShouldContain("Second line");
		html.ShouldContain("28px");
		html.ShouldContain("1.8");
		html.ShouldContain("color-scheme:dark");
		html.ShouldContain(">I</span>");
	}

	[TestMethod]
	public void LegacyProfilesUseAutomaticColumnsUntilAnExplicitLimitIsSelected()
	{
		DisplayProfile legacy = System.Text.Json.JsonSerializer.Deserialize<DisplayProfile>("{\"Columns\":1}")!;
		legacy.AutoColumns.ShouldBeTrue();
		Document document = Document.Parse("[C]Words");
		SongDisplaySettings.Render(document, legacy).ShouldContain("--maximum-columns:0");
		DisplayProfile limited = SongDisplaySettings.Resolve(legacy, new() { AutoColumns = false, Columns = 2 });
		SongDisplaySettings.Render(document, limited).ShouldContain("--maximum-columns:2");
		SongDisplaySettings.CreatePatch(limited, legacy).AutoColumns.ShouldBe(false);
		new DisplayOverride { AutoColumns = false }.HasValues.ShouldBeTrue();
	}

	[TestMethod]
	public async Task DisplaySettingsPersistSparseOverridesAndRenderWithoutChangingSource()
	{
		var token = this.TestContext.CancellationToken;
		Guid device = Guid.NewGuid();
		InMemoryBookStore store = new();
		BookLocation location = await store.CreateBookAsync("Display", device, token);
		BookApplicationSession session = new();
		await session.ActivateAsync(store, location, token);
		Guid id = await session.CreateSongAsync("Song", [], [], "[C]Words", device, token);
		SongFile file = session.Database!.SongFiles.Single();
		string hash = file.ContentHash;
		DisplayProfile profile = session.GetDisplaySettings(id);
		profile.FontSize = 24;
		profile.Theme = "Dark";
		profile.ShowChords = false;
		await session.SaveDisplaySettingsAsync(id, profile, device, token);
		session.Search("display:true").Single().HasDisplayOverride.ShouldBeTrue();
		session.Database.Songs.Single().DisplayOverride!.Columns.ShouldBeNull();
		BookSongPresentation presentation = await session.GetPresentationAsync(id, cancellationToken: token);
		presentation.Html!.ShouldContain("font-size: 24px");
		presentation.Html!.ShouldContain("color-scheme:dark");
		presentation.Html!.ShouldContain(">C</span>");
		presentation.Html!.ShouldNotContain("display:none !important");
		DisplayProfile defaults = session.GetDisplaySettings();
		defaults.Columns = 2;
		await session.SaveDisplaySettingsAsync(null, defaults, device, token);
		await session.ReloadAsync(token);
		session.GetDisplaySettings(id).Columns.ShouldBe(2);
		session.GetDisplaySettings(id).FontSize.ShouldBe(24);
		await session.SaveDisplaySettingsAsync(id, null, device, token);
		session.Search("display:true").ShouldBeEmpty();
		session.GetDisplaySettings(id).FontSize.ShouldBe(defaults.FontSize);
		session.Database!.SongFiles.Single().ContentHash.ShouldBe(hash);
		(await session.GetSongEditAsync(id, token)).Text.ShouldBe("[C]Words");
	}

	[TestMethod]
	public async Task ExplicitSongDefaultFontSurvivesRoundTripAndClearingRestoresInheritance()
	{
		var token = this.TestContext.CancellationToken;
		Guid device = Guid.NewGuid();
		InMemoryBookStore store = new();
		BookLocation location = await store.CreateBookAsync("Fonts", device, token);
		BookApplicationSession session = new();
		await session.ActivateAsync(store, location, token);
		Guid song = await session.CreateSongAsync("Song", [], [], "[C]Words", device, token);
		DatabaseJson.Serialize(session.Database!).ShouldNotContain("fontFamily");
		new SettingsTransferService(session).Export().ShouldNotContain("fontFamily");
		await session.SaveDisplaySettingsAsync(null, new() { FontFamily = DisplayFontFamily.Serif }, device, token);
		await session.SaveSongDisplayOverrideAsync(song, new() { FontFamily = DisplayFontFamily.Default }, device, token);
		await session.ReloadAsync(token);

		session.Database!.Songs.Single().DisplayOverride!.FontFamily.ShouldBe(DisplayFontFamily.Default);
		session.GetDisplaySettings(song).FontFamily.ShouldBe(DisplayFontFamily.Default);
		session.Search("display:true").Single().HasDisplayOverride.ShouldBeTrue();
		string backup = new SettingsTransferService(session).Export();
		SettingsTransferService.Read(backup).Display.FontFamily.ShouldBe(DisplayFontFamily.Serif);
		await session.SaveSongDisplayOverrideAsync(song, new(), device, token);
		session.GetDisplaySettings(song).FontFamily.ShouldBe(DisplayFontFamily.Serif);
		session.Search("display:true").ShouldBeEmpty();
	}

	[TestMethod]
	[DataRow("Nashville", ">1</span>")]
	[DataRow("Roman", ">I</span>")]
	public void NumberedNotationUsesSharedMusicalProjection(string notation, string expected)
	{
		Document document = Document.Parse("{key: C}\r\n[C]Words");
		string html = SongDisplaySettings.Render(document, new() { NotationSystem = notation });
		html.ShouldContain(expected);
	}

	[TestMethod]
	[DataRow(true)]
	[DataRow(false)]
	public void DiagramToggleKeepsEveryChordLineAndPreviewIncludesMinorAndMajorSeventh(bool showDiagrams)
	{
		Document document = Document.Parse(
			"{key: C}\n{define: C frets x 3 2 0 1 0}\n{define: Am keys 0 3 7}\n"
			+ "[C]Words with [Am]minor\n\nC G7\n\n{start_of_grid}\n| C . | G7 . |\n{end_of_grid}");
		DisplayProfile profile = new() { ShowChords = showDiagrams };
		string html = SongDisplaySettings.Render(document, profile);
		html.ShouldContain("class=\"chord\"");
		html.ShouldContain("class=\"chord-only-line\"");
		html.ShouldContain("class=\"grid-chord\"");
		html.ShouldNotContain("display:none !important");
		html.Contains("class=\"chord-diagram fret-diagram\"", StringComparison.Ordinal).ShouldBe(showDiagrams);
		html.Contains("class=\"chord-diagram keyboard-diagram\"", StringComparison.Ordinal).ShouldBe(showDiagrams);
		string preview = SongDisplaySettings.RenderPreview(profile);
		preview.ShouldContain(">Am7</span>");
		preview.ShouldContain(">Cmaj7</span>");
		preview.Contains("class=\"chord-diagram fret-diagram\"", StringComparison.Ordinal).ShouldBe(showDiagrams);
		string numbered = SongDisplaySettings.RenderPreview(new() { ShowChords = showDiagrams, NotationSystem = "Nashville" });
		numbered.ShouldContain(">6-7</span>");
		numbered.ShouldContain("5<sup class=\"chord-extension\">7</sup>");
		numbered.ShouldContain(">1△</span>");
		numbered.ShouldNotContain("<sup class=\"chord-extension\">△</sup>");
		numbered.ShouldNotContain("<sup class=\"chord-extension\">-7</sup>");
	}

	[TestMethod]
	public async Task DisabledNotationUsesTheBookDefaultAndKeepsTheSavedSongChoice()
	{
		var token = this.TestContext.CancellationToken;
		Guid device = Guid.NewGuid();
		InMemoryBookStore store = new();
		BookLocation location = await store.CreateBookAsync("Notation availability", device, token);
		BookApplicationSession session = new();
		await session.ActivateAsync(store, location, token);
		const string Source = "{key: C}\n[G7]Words";
		Guid song = await session.CreateSongAsync("Song", [], [], Source, device, token);
		const string BookDefault = "Letter (Roman)";
		const string SongNotation = "Nashville (Letter)";
		await session.SaveDisplaySettingsAsync(null, new() { NotationSystem = BookDefault }, device, token);
		await session.SaveSongDisplayOverrideAsync(song, new() { NotationSystem = SongNotation, FontSize = 24 }, device, token);
		await session.ReloadAsync(token);

		DeviceSettingsOverride deviceOverride = new() { Display = new() { NotationSystem = "Nashville" } };
		HashSet<string> enabled = [with(StringComparer.Ordinal), "Nashville", "Roman"];
		Task<BookSongPresentation> RenderAsync(string? quick = null)
			=> session.GetPresentationAsync(song, null, null, null, quick, 0, null, null, deviceOverride, null, token, enabled);

		DisplayProfile profile = session.GetDisplaySettings(song, deviceOverride, enabledNotations: enabled);
		profile.NotationSystem.ShouldBe(BookDefault);
		profile.FontSize.ShouldBe(24);
		string fallback = (await RenderAsync()).Html!;
		fallback.ShouldContain("G7<span class=\"chord-secondary\"> (V7)");
		(await RenderAsync(BookDefault)).Html.ShouldBeSameAs(fallback);
		(await RenderAsync("Roman")).Html!.ShouldContain(">V7</span>");

		enabled.Add(SongNotation);
		(await RenderAsync()).Html!.ShouldContain("5<sup class=\"chord-extension\">7</sup><span class=\"chord-secondary\"> (G7)");
		session.Database!.Songs.Single().DisplayOverride!.NotationSystem.ShouldBe(SongNotation);
		SettingsTransferService.Read(new SettingsTransferService(session).Export()).Display.NotationSystem.ShouldBe(BookDefault);
		(await session.GetSongEditAsync(song, token)).Text.ShouldBe(Source);
	}

	[TestMethod]
	public void InvalidDisplayValuesAreRejected()
	{
		Should.Throw<ArgumentException>(() => SongDisplaySettings.Validate(new() { FontSize = double.NaN }));
		Should.Throw<ArgumentException>(() => SongDisplaySettings.Validate(new() { LineSpacing = double.PositiveInfinity }));
		Should.Throw<ArgumentException>(() => SongDisplaySettings.Validate(new() { Columns = 0 }));
		Should.Throw<ArgumentException>(() => SongDisplaySettings.Validate(new() { Theme = "</style>" }));
		Should.Throw<ArgumentException>(() => SongDisplaySettings.Validate(new() { NotationSystem = "Unsupported" }));
	}

	#endregion
}
