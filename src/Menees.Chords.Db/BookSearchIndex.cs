#region Using Directives

using System.Globalization;
using System.Text;

#endregion

namespace Menees.Chords.Db;

/// <summary>Provides a case- and diacritic-insensitive in-memory song search.</summary>
public sealed class BookSearchIndex
{
	#region Private Data

	private static readonly string[] SourceFields = ["key", "genre", "capo", "album", "time"];

	private readonly SortedSet<SearchEntry> entries;
	private readonly Dictionary<Guid, SearchEntry> entriesById;

	#endregion

	#region Constructors

	/// <summary>Builds a sorted index over the database's current song metadata.</summary>
	public BookSearchIndex(ChordDatabase database)
	{
		ArgumentNullException.ThrowIfNull(database);
		ILookup<Guid, SongFile> files = database.SongFiles.ToLookup(file => file.SongId);
		StringComparer titles = StringComparer.CurrentCultureIgnoreCase;
		IComparer<SearchEntry> order = Comparer<SearchEntry>.Create((left, right) =>
		{
			int result = titles.Compare(left.Title, right.Title);
			return result == 0 ? left.SongId.CompareTo(right.SongId) : result;
		});
		IEnumerable<SearchEntry> initial = database.Songs.Select(song =>
			new SearchEntry(song.Id, song.Title, [.. song.Artists], CreateSearchText(song), CreateFields(song, files[song.Id])));
		this.entries = new(initial, order);
		this.entriesById = this.entries.ToDictionary(entry => entry.SongId);
	}

	#endregion

	#region Public API

	/// <summary>Replaces one song's indexed metadata and sheets without rebuilding unrelated entries.</summary>
	public void RefreshSong(Song song, IEnumerable<SongFile> files)
	{
		ArgumentNullException.ThrowIfNull(song);
		ArgumentNullException.ThrowIfNull(files);
		if (this.entriesById.TryGetValue(song.Id, out SearchEntry? previous))
		{
			this.entries.Remove(previous);
		}

		SearchEntry updated = new(song.Id, song.Title, [.. song.Artists], CreateSearchText(song), CreateFields(song, files));
		this.entriesById[song.Id] = updated;
		this.entries.Add(updated);
	}

	/// <summary>Refreshes one song's archive and override predicates without rebuilding unrelated search entries.</summary>
	public void RefreshSongPredicates(Song song)
	{
		ArgumentNullException.ThrowIfNull(song);
		Dictionary<string, string[]> fields = this.entriesById[song.Id].Fields;
		fields["archived"] = [song.IsArchived ? "true" : "false"];
		fields["display"] = [song.DisplayOverride?.HasValues == true ? "true" : "false"];
		fields["metronome"] = [song.MetronomeOverride is not null ? "true" : "false"];
	}

	/// <summary>Finds songs matching all free-text terms, quoted phrases, and supported field predicates.</summary>
	public IReadOnlyList<BookSearchHit> Search(string query, int maximumResults = int.MaxValue)
		=> this.Search(BookSearchQuery.Parse(query ?? string.Empty), maximumResults);

	#endregion

	#region Internal Methods

	internal static string Normalize(string value)
	{
		StringBuilder result = new(value.Length);
		foreach (char character in value.Normalize(NormalizationForm.FormD))
		{
			if (CharUnicodeInfo.GetUnicodeCategory(character) != UnicodeCategory.NonSpacingMark)
			{
				result.Append(char.ToLowerInvariant(character));
			}
		}

		return result.ToString().Normalize(NormalizationForm.FormC);
	}

	internal IReadOnlyList<BookSearchHit> Search(BookSearchQuery.Expression? expression, int maximumResults = int.MaxValue)
	{
		ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maximumResults);
		IEnumerable<SearchEntry> matches = expression is null
			? this.entries
			: this.entries.Where(entry => Matches(entry, expression));
		return
		[
			.. matches.Take(maximumResults).Select(entry => new BookSearchHit(entry.SongId, entry.Title, entry.Artists)),
		];
	}

	#endregion

	#region Private Methods

	private static bool Matches(SearchEntry entry, BookSearchQuery.Expression expression) => expression switch
	{
		BookSearchQuery.Term term => !term.Pattern.IsEmpty && Matches(entry, term.Field, term.Pattern) != term.Excluded,
		BookSearchQuery.Negation negation => !Matches(entry, negation.Operand),
		BookSearchQuery.Group group => MatchesGroup(entry, group),
		_ => throw new ArgumentOutOfRangeException(nameof(expression)),
	};

	private static bool MatchesGroup(SearchEntry entry, BookSearchQuery.Group group)
	{
		bool result = !group.Any;
		foreach (BookSearchQuery.Expression child in group.Children)
		{
			if (Matches(entry, child) == group.Any)
			{
				result = group.Any;
				break;
			}
		}

		return result;
	}

	private static bool Matches(SearchEntry entry, string? field, BookSearchPattern pattern)
	{
		bool result;
		if (field is null)
		{
			result = pattern.IsMatch(entry.Text, exact: false);
		}
		else if (!entry.Fields.TryGetValue(field, out string[]? values))
		{
			result = false;
		}
		else
		{
			bool exact = field is "key" or "time" or "capo" or "duration" or "archived" or "display" or "metronome"
				or "multiple" or "recovery" or "archivedfiles";
			result = values.Any(item => pattern.IsMatch(item, exact));
		}

		return result;
	}

	private static Dictionary<string, string[]> CreateFields(Song song, IEnumerable<SongFile> files)
	{
		Dictionary<string, string[]> result = new(StringComparer.Ordinal)
		{
			["title"] = [Normalize(song.Title)],
			["artist"] = [.. song.Artists.Select(Normalize)],
			["tag"] = [.. song.Tags.Select(Normalize)],
			["duration"] = CreateDurationValues(song.DurationSeconds),
			["archived"] = [song.IsArchived ? "true" : "false"],
			["display"] = [song.DisplayOverride?.HasValues == true ? "true" : "false"],
			["metronome"] = [song.MetronomeOverride is not null ? "true" : "false"],
		};
		int activeCount = 0;
		bool recovery = false;
		bool archived = false;
		foreach (SongFile file in files)
		{
			activeCount += file.IsArchived || file.RecoveryVersion is not null ? 0 : 1;
			archived |= file.IsArchived && file.RecoveryVersion is null;
			recovery |= file.RecoveryVersion is not null;
		}

		result["multiple"] = [activeCount > 1 ? "true" : "false"];
		result["recovery"] = [recovery ? "true" : "false"];
		result["archivedfiles"] = [archived ? "true" : "false"];
		foreach (string field in SourceFields)
		{
			result[field] = [.. SongMetadata.GetValues(song, field).Select(Normalize)];
		}

		return result;
	}

	private static string[] CreateDurationValues(int? duration)
	{
		const int SecondsPerMinute = 60;
		return duration is int seconds
			? [seconds.ToString(CultureInfo.InvariantCulture), FormattableString.Invariant($"{seconds / SecondsPerMinute}:{seconds % SecondsPerMinute:D2}")]
			: [];
	}

	private static string CreateSearchText(Song song)
	{
		IEnumerable<string> values =
		[
			song.Title,
			.. song.Artists,
			.. song.Tags,
			.. SongMetadata.Enumerate(song).SelectMany(pair => pair.Value),
		];
		return Normalize(string.Join(' ', values));
	}

	#endregion

	#region Private Types

	private sealed record SearchEntry(
		Guid SongId, string Title, IReadOnlyList<string> Artists, string Text, Dictionary<string, string[]> Fields);

	#endregion
}
