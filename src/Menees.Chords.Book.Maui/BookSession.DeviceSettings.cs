#region Using Directives

using System.Collections.Frozen;
using System.Text.Json;
using System.Text.Json.Serialization;
using Menees.Chords.Book.Application;
using Menees.Chords.Db;

#endregion

namespace Menees.Chords.Book.Maui;

public sealed partial class BookSession
{
	#region Private Data

	private static readonly JsonSerializerOptions DeviceSettingsJson = new()
	{
		DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
	};

	private DeviceSettingsOverride? deviceSettings;

	#endregion

	#region Internal API

	internal IReadOnlySet<string> EnabledNotations { get; private set; }

	private string DeviceSettingsKey => "ChordBook.DeviceSettings." + this.DeviceId.ToString("D");

	private string EnabledNotationsKey => "ChordBook.EnabledNotations." + this.DeviceId.ToString("D");

	internal string[] GetAvailableNotations()
	{
		string? bookDefault = this.Database?.BookSettings.DefaultDisplayProfile.NotationSystem;
		return [.. ChordNotationSettings.Choices.Where(choice => choice == bookDefault || this.EnabledNotations.Contains(choice))];
	}

	internal void SaveEnabledNotations(IEnumerable<string> choices)
	{
		var enabled = choices.ToFrozenSet(StringComparer.Ordinal);
		if (!enabled.SetEquals(this.EnabledNotations))
		{
			Preferences.Default.Set(this.EnabledNotationsKey, string.Join('|', ChordNotationSettings.Choices.Where(enabled.Contains)));
			this.EnabledNotations = enabled;
		}
	}

	internal DisplayOverride? GetDeviceDisplayOverride(Guid? songId)
		=> songId is Guid id ? LoadDeviceSettings(this.GetSongDeviceSettingsKey(id))?.Display : this.deviceSettings?.Display;

	internal DisplayProfile GetEffectiveDisplaySettings(Guid? songId)
		=> this.application.GetDisplaySettings(
			songId, this.deviceSettings, songId.HasValue ? this.GetDeviceDisplayOverride(songId) : null, this.EnabledNotations);

	internal Task SaveBookDisplayDefaultsAsync(DisplayProfile profile, CancellationToken cancellationToken = default)
		=> Task.Run(() => this.application.SaveDisplaySettingsAsync(null, profile, this.DeviceId, cancellationToken), cancellationToken);

	internal Task SaveSongDisplayOverrideAsync(Guid songId, DisplayOverride patch, CancellationToken cancellationToken = default)
		=> Task.Run(() => this.application.SaveSongDisplayOverrideAsync(songId, patch, this.DeviceId, cancellationToken), cancellationToken);

	internal void SaveDeviceDisplayOverride(Guid? songId, DisplayOverride patch)
	{
		string key = songId is Guid id ? this.GetSongDeviceSettingsKey(id) : this.DeviceSettingsKey;
		DeviceSettingsOverride? settings = null;
		if (patch.HasValues)
		{
			SongDisplaySettings.ValidateOverride(patch);
			settings = new() { Display = patch };
			Preferences.Default.Set(key, JsonSerializer.Serialize(settings, DeviceSettingsJson));
		}
		else
		{
			Preferences.Default.Remove(key);
		}

		if (!songId.HasValue)
		{
			this.deviceSettings = settings;
		}
	}

	#endregion

	#region Private Methods

	private static DeviceSettingsOverride? LoadDeviceSettings(string key)
	{
		DeviceSettingsOverride? result = null;
		try
		{
			if (Preferences.Default.Get<string?>(key, null) is string json
				&& JsonSerializer.Deserialize<DeviceSettingsOverride>(json, DeviceSettingsJson) is { Display.HasValues: true } settings)
			{
				SongDisplaySettings.ValidateOverride(settings.Display);
				result = settings;
			}
		}
		catch (Exception exception) when (exception is JsonException or ArgumentException)
		{
			// Ignore malformed preferences and use the portable settings.
		}

		return result;
	}

	private FrozenSet<string> LoadEnabledNotations()
	{
		string? saved = Preferences.Default.Get<string?>(this.EnabledNotationsKey, null);
		IEnumerable<string> choices = saved is null
			? ChordNotationSettings.EnabledByDefault
			: saved.Split('|', StringSplitOptions.RemoveEmptyEntries).Where(ChordNotationSettings.IsSupported);
		return choices.ToFrozenSet(StringComparer.Ordinal);
	}

	private string GetSongDeviceSettingsKey(Guid songId) => FormattableString.Invariant($"{this.DeviceSettingsKey}.{this.Database!.Id:N}.{songId:N}");

	#endregion
}
