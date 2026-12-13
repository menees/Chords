namespace Menees.Chords.Db.Tests;

[TestClass]
public sealed class DisplaySettingsResolverTests
{
	[TestMethod]
	public void ResolveAppliesAllFourScopesForEachSetting()
	{
		BookSettings settings = new()
		{
			DefaultDisplayProfile = new DisplayProfile
			{
				Theme = "Book",
				FontSize = 18,
				FontFamily = DisplayFontFamily.Serif,
				Columns = 1,
			},
		};
		DisplayOverride song = new() { Theme = "Song", FontSize = 20, NotationSystem = "Nashville" };
		DisplayOverride device = new() { FontSize = 24, Columns = 2, FontFamily = DisplayFontFamily.Monospace };
		DisplayOverride songOnDevice = new() { FontSize = 28, FontFamily = DisplayFontFamily.Default, ShowChords = false };

		DisplayProfile result = DisplaySettingsResolver.Resolve(settings.DefaultDisplayProfile, device, song, songOnDevice);

		result.Theme.ShouldBe("Song");
		result.FontSize.ShouldBe(28);
		result.Columns.ShouldBe(2);
		result.LineSpacing.ShouldBe(1);
		result.FontFamily.ShouldBe(DisplayFontFamily.Default);
		result.NotationSystem.ShouldBe("Nashville");
		result.ShowChords.ShouldBeFalse();
		result.ShouldNotBeSameAs(settings.DefaultDisplayProfile);
		DisplayProfile noLocalSong = DisplaySettingsResolver.Resolve(settings, song, new() { Display = device });
		noLocalSong.FontSize.ShouldBe(20);
		noLocalSong.FontFamily.ShouldBe(DisplayFontFamily.Monospace);
	}

	[TestMethod]
	public void EmptyOverridesReturnAnIndependentCopyOfBookDefaults()
	{
		BookSettings settings = new();

		DisplayProfile result = DisplaySettingsResolver.Resolve(settings, new DisplayOverride(), new DeviceSettingsOverride());

		result.ShouldBeEquivalentTo(settings.DefaultDisplayProfile);
		result.ShouldNotBeSameAs(settings.DefaultDisplayProfile);
	}
}
