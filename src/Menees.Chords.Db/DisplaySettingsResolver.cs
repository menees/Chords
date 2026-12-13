namespace Menees.Chords.Db;

/// <summary>Resolves portable book and song display settings with app-local device overrides.</summary>
public static class DisplaySettingsResolver
{
	/// <summary>Creates the effective display profile.</summary>
	/// <param name="bookSettings">The synchronized book settings.</param>
	/// <param name="songOverride">The optional synchronized song override.</param>
	/// <param name="deviceOverride">The optional app-local device override.</param>
	/// <returns>A new, independently mutable display profile.</returns>
	/// <remarks>Precedence is book, then device, then song.</remarks>
	public static DisplayProfile Resolve(
		BookSettings bookSettings,
		DisplayOverride? songOverride = null,
		DeviceSettingsOverride? deviceOverride = null)
	{
		ArgumentNullException.ThrowIfNull(bookSettings);
		return Resolve(bookSettings.DefaultDisplayProfile, deviceOverride?.Display, songOverride);
	}

	/// <summary>Combines a book profile and optional device and song patches in order of increasing precedence.</summary>
	public static DisplayProfile Resolve(
		DisplayProfile defaults,
		DisplayOverride? deviceOverride,
		DisplayOverride? songOverride = null,
		DisplayOverride? songDeviceOverride = null)
	{
		ArgumentNullException.ThrowIfNull(defaults);
		DisplayProfile result = new()
		{
			Theme = defaults.Theme,
			FontFamily = defaults.FontFamily,
			FontSize = defaults.FontSize,
			LineSpacing = defaults.LineSpacing,
			Columns = defaults.Columns,
			AutoColumns = defaults.AutoColumns,
			ShowChords = defaults.ShowChords,
			NotationSystem = defaults.NotationSystem,
		};
		Apply(result, deviceOverride);
		Apply(result, songOverride);
		Apply(result, songDeviceOverride);
		return result;
	}

	private static void Apply(DisplayProfile profile, DisplayOverride? patch)
	{
		if (patch is not null)
		{
			profile.Theme = patch.Theme ?? profile.Theme;
			profile.FontFamily = patch.FontFamily ?? profile.FontFamily;
			profile.FontSize = patch.FontSize ?? profile.FontSize;
			profile.LineSpacing = patch.LineSpacing ?? profile.LineSpacing;
			profile.Columns = patch.Columns ?? profile.Columns;
			profile.AutoColumns = patch.AutoColumns ?? profile.AutoColumns;
			profile.ShowChords = patch.ShowChords ?? profile.ShowChords;
			profile.NotationSystem = patch.NotationSystem ?? profile.NotationSystem;
		}
	}
}
