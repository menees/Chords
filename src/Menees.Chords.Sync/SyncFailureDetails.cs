#region Using Directives

using System.Globalization;
using Menees.Chords.Db;

#endregion

namespace Menees.Chords.Sync;

/// <summary>Names the objects involved in failed comparisons using catalogs already in memory.</summary>
internal sealed class SyncFailureDetails
{
	#region Private Data

	private readonly Dictionary<Guid, Song> songs = [];
	private readonly Dictionary<Guid, SongFile> sheets = [];
	private readonly Dictionary<Guid, InstrumentProfile> instruments = [];

	#endregion

	#region Constructors

	internal SyncFailureDetails(params ChordDatabase[] catalogs)
	{
		foreach (ChordDatabase catalog in catalogs)
		{
			foreach (Song song in catalog.Songs)
			{
				this.songs.TryAdd(song.Id, song);
			}

			foreach (SongFile sheet in catalog.SongFiles)
			{
				this.sheets.TryAdd(sheet.Id, sheet);
			}

			foreach (InstrumentProfile instrument in catalog.InstrumentProfiles)
			{
				this.instruments.TryAdd(instrument.Id, instrument);
			}
		}
	}

	#endregion

	#region Internal Methods

	internal string Describe(object subject) => subject switch
	{
		Song song => $"Song “{song.Title}”",
		SongFile sheet => $"Sheet “{BookSyncChanges.SheetName(sheet)}” · {this.DescribeSong(sheet.SongId)}",
		Setlist setlist => $"Setlist “{setlist.Name}”",
		InstrumentProfile instrument => $"Instrument “{instrument.Name}”",
		SongInstrumentSetting setting => $"{this.DescribeSong(setting.SongId)} · {this.DescribeInstrument(setting.InstrumentProfileId)}",
		CustomTab tab => $"Custom tab “{tab.Name}”",
		_ => subject.ToString() ?? "Book",
	};

	internal string Explain(ChordDatabase database, ValidationProblem problem)
	{
		string[] parts = problem.Path.Split(['[', ']'], StringSplitOptions.RemoveEmptyEntries);
		string subject = problem.Path;
		string reason = problem.Message;
		string? reference = null;
		if (parts.Length > 1 && int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out int index))
		{
			switch (parts[0])
			{
				case "songFiles" when index < database.SongFiles.Count:
					subject = this.Describe(database.SongFiles[index]);
					break;
				case "songInstrumentSettings" when index < database.SongInstrumentSettings.Count:
					SongInstrumentSetting setting = database.SongInstrumentSettings[index];
					subject = this.Describe(setting);
					reference = this.DescribePreferredSheet(problem, setting.PreferredSongFileId);
					if (parts.Length == 2)
					{
						reason += " Compare Song Instruments on both devices and keep the intended assignment on one device before syncing again.";
					}

					break;
				case "setlists" when index < database.Setlists.Count:
					Setlist setlist = database.Setlists[index];
					subject = this.Describe(setlist);
					if (parts is [_, _, ".entries", string position, ..]
						&& int.TryParse(position, NumberStyles.None, CultureInfo.InvariantCulture, out int entryIndex)
						&& setlist.Entries is { } entries && entryIndex < entries.Count)
					{
						SetlistEntry entry = entries[entryIndex];
						subject += $" · Entry {entryIndex + 1} · {this.DescribeSong(entry.SongId)}";
						reference = problem.Path.EndsWith(".instrumentProfileId", StringComparison.Ordinal) && entry.InstrumentProfileId is Guid profileId
							? this.DescribeInstrument(profileId)
							: this.DescribePreferredSheet(problem, entry.PreferredSongFileId);
					}

					break;
			}
		}
		else if (parts.Length > 1 && Guid.TryParse(parts[1], out Guid id))
		{
			subject = parts[0] switch
			{
				"songs" => this.DescribeSong(id),
				"instrumentProfiles" => this.DescribeInstrument(id),
				_ => subject,
			};
		}
		else if (problem.Path == "bookSettings.defaultInstrumentId" && database.BookSettings.DefaultInstrumentId is Guid instrumentId)
		{
			subject = $"Book default · {this.DescribeInstrument(instrumentId)}";
		}

		return reference is null ? $"{subject} — {reason}" : $"{subject} · {reference} — {reason}";
	}

	#endregion

	#region Private Methods

	private string DescribeSong(Guid id) => this.songs.TryGetValue(id, out Song? song) ? this.Describe(song) : $"Song {id:D}";

	private string DescribeInstrument(Guid id)
		=> this.instruments.TryGetValue(id, out InstrumentProfile? instrument) ? this.Describe(instrument) : $"Instrument {id:D}";

	private string? DescribePreferredSheet(ValidationProblem problem, Guid? sheetId)
		=> problem.Path.EndsWith(".preferredSongFileId", StringComparison.Ordinal) && sheetId is Guid id
			? this.sheets.TryGetValue(id, out SongFile? sheet) ? $"Preferred sheet “{BookSyncChanges.SheetName(sheet)}”" : $"Preferred sheet {id:D}"
			: null;

	#endregion
}
