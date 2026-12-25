#region Using Directives

using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using Menees.Chords.Db;

#endregion

namespace Menees.Chords.Book.Application;

public sealed partial class BookApplicationSession
{
	#region Private Data

	private const int MinimumMetronomeTempo = 1;
	private const int MaximumMetronomeTempo = 300;

	#endregion

	#region Public Methods

	public static bool MetronomeSettingsEqual(MetronomeSettings left, MetronomeSettings right)
		=> left.BeatsPerMinute == right.BeatsPerMinute && left.BeatsPerMeasure == right.BeatsPerMeasure && left.BeatUnit == right.BeatUnit
			&& left.Subdivision == right.Subdivision && left.Sound == right.Sound && left.Volume == right.Volume
			&& left.AccentFirstBeat == right.AccentFirstBeat && left.AudioEnabled == right.AudioEnabled && left.VisualEnabled == right.VisualEnabled;

	/// <summary>Validates the supported metronome settings.</summary>
	public static void ValidateMetronome(MetronomeSettings settings)
	{
		ArgumentNullException.ThrowIfNull(settings);
		const int MaximumBeats = 16;
		const int MaximumSubdivision = 4;
		const int QuarterNote = 4;
		const int EighthNote = 8;
		const int SixteenthNote = 16;
		if (settings.BeatsPerMinute is < MinimumMetronomeTempo or > MaximumMetronomeTempo || settings.BeatsPerMeasure is < 1 or > MaximumBeats
			|| settings.BeatUnit is not (2 or QuarterNote or EighthNote or SixteenthNote) || !double.IsFinite(settings.Volume) || settings.Volume is < 0 or > 1
			|| (!settings.AudioEnabled && !settings.VisualEnabled) || settings.Subdivision is < 1 or > MaximumSubdivision
			|| settings.Sound is not ("Click" or "KickHiHat" or "Kick" or "HiHat" or "Woodblock" or "Cowbell"))
		{
			throw new ArgumentException(
				"Use 1–300 BPM, 1–16 beats, a beat unit of 2, 4, 8, or 16, and audio or visual feedback. "
					+ "Choose 1–4 clicks per beat and a supported percussion sound.",
				nameof(settings));
		}
	}

	public Task SaveBookMetronomeAsync(MetronomeSettings settings, Guid deviceId, CancellationToken cancellationToken = default)
	{
		return this.SaveBookMetronomeAsync(settings, null, deviceId, cancellationToken);
	}

	public Task SaveBookMetronomeAsync(
		MetronomeSettings settings, bool? stopOnSetlistTransition, Guid deviceId, CancellationToken cancellationToken = default)
	{
		ValidateMetronome(settings);
		MetronomeSettings snapshot = ResolveMetronome(settings, null);
		return this.MutateMetadataAsync(
			(database, now) =>
			{
				database.BookSettings.DefaultMetronome = snapshot;
				if (stopOnSetlistTransition is bool stop)
				{
					database.BookSettings.StopMetronomeOnSetlistTransition = stop;
				}

				database.BookSettings.Revision = NextRevision(database.BookSettings.Revision, deviceId, now);
			},
			deviceId,
			cancellationToken);
	}

	/// <summary>Resolves explicit song overrides, catalog tempo, and book defaults.</summary>
	public MetronomeSettings GetMetronomeSettings(Guid? songId = null)
	{
		ChordDatabase database = this.Database ?? throw new InvalidOperationException("No book is open.");
		MetronomeSettings defaults = database.BookSettings.DefaultMetronome;
		Song? song = songId is Guid id ? database.Songs.Single(song => song.Id == id) : null;
		SongMetronomeOverride? patch = song?.MetronomeOverride;
		int? catalogTempo = song is not null && patch?.BeatsPerMinute is null ? GetCatalogMetronomeTempo(song) : null;
		return ResolveMetronome(defaults, patch, catalogTempo);
	}

	/// <summary>Saves metronome controls as explicit song settings, or resets the song to its inherited settings.</summary>
	public Task SaveSongMetronomeAsync(Guid songId, MetronomeSettings? settings, Guid deviceId, CancellationToken cancellationToken = default)
	{
		if (settings is not null)
		{
			ValidateMetronome(settings);
		}

		return this.MutateMetadataAsync(
			(database, now) =>
			{
				Song song = database.Songs.Single(item => item.Id == songId);
				song.MetronomeOverride = null;
				if (settings is not null)
				{
					song.MetronomeOverride = new()
					{
						BeatsPerMinute = settings.BeatsPerMinute, BeatsPerMeasure = settings.BeatsPerMeasure, BeatUnit = settings.BeatUnit,
						Subdivision = settings.Subdivision, Sound = settings.Sound, Volume = settings.Volume,
						AccentFirstBeat = settings.AccentFirstBeat, AudioEnabled = settings.AudioEnabled, VisualEnabled = settings.VisualEnabled,
					};
				}

				song.Revision = NextRevision(song.Revision, deviceId, now);
			},
			deviceId,
			cancellationToken,
			refreshPredicatesFor: songId);
	}

	#endregion

	#region Private Methods

	private static int? GetCatalogMetronomeTempo(Song song)
	{
		int? result = null;
		foreach (string value in GetCatalogColumnValues(song, "tempo", "tempos", "bpm"))
		{
			if (int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int bpm)
				&& bpm is >= MinimumMetronomeTempo and <= MaximumMetronomeTempo)
			{
				result = bpm;
				break;
			}
		}

		return result;
	}

	private static MetronomeSettings ResolveMetronome(MetronomeSettings defaults, SongMetronomeOverride? patch, int? catalogTempo = null) => new()
	{
		BeatsPerMinute = patch?.BeatsPerMinute ?? catalogTempo ?? defaults.BeatsPerMinute,
		BeatsPerMeasure = patch?.BeatsPerMeasure ?? defaults.BeatsPerMeasure,
		BeatUnit = patch?.BeatUnit ?? defaults.BeatUnit,
		Subdivision = patch?.Subdivision ?? defaults.Subdivision,
		Sound = patch?.Sound ?? defaults.Sound,
		Volume = patch?.Volume ?? defaults.Volume,
		AccentFirstBeat = patch?.AccentFirstBeat ?? defaults.AccentFirstBeat,
		AudioEnabled = patch?.AudioEnabled ?? defaults.AudioEnabled,
		VisualEnabled = patch?.VisualEnabled ?? defaults.VisualEnabled,
	};

	#endregion
}
