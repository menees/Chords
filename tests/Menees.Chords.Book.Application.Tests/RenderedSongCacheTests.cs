#region Using Directives

using System.IO;
using System.Threading.Tasks;
using Menees.Chords.Db;

#endregion

namespace Menees.Chords.Book.Application.Tests;

[TestClass]
public sealed class RenderedSongCacheTests
{
	#region Public Properties

	public TestContext TestContext { get; set; } = null!;

	#endregion

	#region Public Methods

	[TestMethod]
	public async Task RevisitAvoidsAssetReadsAndDisplayChangesInvalidateTheCachedRender()
	{
		var token = this.TestContext.CancellationToken;
		string root = Path.Combine(Path.GetTempPath(), nameof(RenderedSongCacheTests), Guid.NewGuid().ToString("N"));
		try
		{
			using FileSystemBookStore store = new(root);
			Guid device = Guid.NewGuid();
			BookLocation location = await store.CreateBookAsync("Cache", device, token);
			BookApplicationSession session = new();
			await session.ActivateAsync(store, location, token);
			Guid song = await session.CreateSongAsync("Song", [], [], "[C]Words", device, token);
			BookSongPresentation original = await session.GetPresentationAsync(song, cancellationToken: token);
			original.OriginalKey.ShouldBe("C");
			string? first = original.Html;
			SongFile file = session.Database!.SongFiles.Single();
			using (FileStream held = File.Open(Path.Combine(store.GetDirectory(location), file.RelativePath), FileMode.Open, FileAccess.Read, FileShare.None))
			{
				BookSongPresentation cached = await session.GetPresentationAsync(song, cancellationToken: token);
				cached.Html.ShouldBeSameAs(first);
				cached.OriginalKey.ShouldBe("C");
				await session.SaveDisplaySettingsAsync(song, new() { FontSize = 24 }, device, token);
				await Should.ThrowAsync<IOException>(() => session.GetPresentationAsync(song, cancellationToken: token));
			}

			(await session.GetPresentationAsync(song, cancellationToken: token)).Html!.ShouldContain("font-size: 24px");
		}
		finally
		{
			Directory.Delete(root, recursive: true);
		}
	}

	[TestMethod]
	public async Task DeviceDisplayUsesTheEffectiveProfileWithoutChangingPortableSettings()
	{
		var token = this.TestContext.CancellationToken;
		string root = Path.Combine(Path.GetTempPath(), nameof(RenderedSongCacheTests), Guid.NewGuid().ToString("N"));
		try
		{
			using FileSystemBookStore store = new(root);
			Guid device = Guid.NewGuid();
			BookLocation location = await store.CreateBookAsync("Device display", device, token);
			BookApplicationSession session = new();
			await session.ActivateAsync(store, location, token);
			Guid song = await session.CreateSongAsync("Song", [], [], "{key: C}\n[C]Words", device, token);
			await session.SaveDisplaySettingsAsync(null, new() { Theme = "Dark", FontSize = 20 }, device, token);
			await session.SaveDisplaySettingsAsync(song, new() { Theme = "Dark", FontSize = 22, LineSpacing = 1.5 }, device, token);
			string directory = store.GetDirectory(location);
			string catalogPath = Path.Combine(directory, "database.json");
			byte[] catalog = await File.ReadAllBytesAsync(catalogPath, token);
			DateTime catalogWriteTime = File.GetLastWriteTimeUtc(catalogPath);
			SettingsTransferService transfer = new(session);
			string portable = transfer.Export();
			DeviceSettingsOverride deviceOverride = new()
			{
				Display = new() { FontSize = 30, NotationSystem = "Nashville", FontFamily = DisplayFontFamily.Monospace },
			};
			DisplayOverride songDeviceOverride = new() { FontFamily = DisplayFontFamily.Serif };

			DisplayProfile effective = session.GetDisplaySettings(song, deviceOverride);
			effective.Theme.ShouldBe("Dark");
			effective.LineSpacing.ShouldBe(1.5);
			effective.FontSize.ShouldBe(22);
			effective.FontFamily.ShouldBe(DisplayFontFamily.Monospace);
			session.GetDisplaySettings(song, deviceOverride, songDeviceOverride).FontFamily.ShouldBe(DisplayFontFamily.Serif);
			session.GetDisplaySettings(song).FontSize.ShouldBe(22);
			session.GetDisplaySettings(null, deviceOverride).LineSpacing.ShouldBe(1);

			string baseline = (await session.GetPresentationAsync(song, cancellationToken: token)).Html!;
			baseline.ShouldContain("font-size: 22px");
			baseline.ShouldContain(">C</span>");
			Task<BookSongPresentation> RenderDeviceAsync(DisplayOverride? songDevice = null, string? quickNotation = null)
				=> session.GetPresentationAsync(song, null, null, null, quickNotation, 0, null, null, deviceOverride, songDevice, token);
			string local = (await RenderDeviceAsync()).Html!;
			local.ShouldContain("font-size: 22px");
			local.ShouldContain(".chord-sheet {" + Environment.NewLine + "\tfont-family: var(--monospace-font-family);");
			local.ShouldContain(">1</span>");
			string songLocal = (await RenderDeviceAsync(songDeviceOverride)).Html!;
			songLocal.ShouldContain("font-family: serif;");
			(await RenderDeviceAsync(quickNotation: "Roman")).Html!.ShouldContain(">I</span>");

			string sheetPath = Path.Combine(directory, session.Database!.SongFiles.Single().RelativePath);
			using (FileStream held = File.Open(sheetPath, FileMode.Open, FileAccess.Read, FileShare.None))
			{
				(await RenderDeviceAsync()).Html.ShouldBeSameAs(local);
				(await RenderDeviceAsync(songDeviceOverride)).Html.ShouldBeSameAs(songLocal);
				(await session.GetPresentationAsync(song, cancellationToken: token)).Html.ShouldBeSameAs(baseline);
			}

			transfer.Export().ShouldBe(portable);
			(await File.ReadAllBytesAsync(catalogPath, token)).ShouldBe(catalog);
			File.GetLastWriteTimeUtc(catalogPath).ShouldBe(catalogWriteTime);
		}
		finally
		{
			Directory.Delete(root, recursive: true);
		}
	}

	#endregion
}
