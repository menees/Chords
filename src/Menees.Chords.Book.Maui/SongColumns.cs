using Menees.Chords.Book.Application;

namespace Menees.Chords.Book.Maui;

internal static class SongColumns
{
	internal const CatalogColumn DefaultFields = CatalogColumn.Artist | CatalogColumn.Key | CatalogColumn.Tempo
		| CatalogColumn.Capo | CatalogColumn.Tags | CatalogColumn.Instruments;

	internal static readonly SongColumn[] Default =
	[
		new(CatalogColumn.Artist, "Artist", song => song.Artist),
		new(CatalogColumn.Key, "Key", song => song.Key),
		new(CatalogColumn.Tempo, "BPM", song => song.Tempo, AlignEnd: true),
		new(CatalogColumn.Capo, "Capo", song => song.Capo, AlignEnd: true),
		new(CatalogColumn.Tags, "Tags", song => song.Tags),
		new(CatalogColumn.Instruments, "Song Settings", song => song.Instruments),
	];

	internal static readonly SongColumn[] Optional =
	[
		new(CatalogColumn.Subtitle, "Subtitle", song => song.AdditionalMetadata?.GetValueOrDefault("subtitle")
			?? GetMetadata(song, "st")),
		Metadata(CatalogColumn.Album, "Album", "album"),
		Metadata(CatalogColumn.Time, "Time Signature", "time"),
		Metadata(CatalogColumn.Year, "Year", "year", alignEnd: true),
		Metadata(CatalogColumn.Duration, "Duration", "duration", alignEnd: true),
		Metadata(CatalogColumn.Composer, "Composer", "composer"),
		Metadata(CatalogColumn.Lyricist, "Lyricist", "lyricist"),
		Metadata(CatalogColumn.Copyright, "Copyright", "copyright"),
		Metadata(CatalogColumn.Genre, "Genre", "genre"),
		Metadata(CatalogColumn.SortTitle, "Sort Title", "sorttitle"),
		Metadata(CatalogColumn.SortArtist, "Sort Artist", "sortartist"),
	];

	internal static readonly SongColumn[] All = [.. Default, .. Optional];

	internal static CatalogColumn GetPopulatedFields(SongCatalogItem song)
	{
		CatalogColumn fields = CatalogColumn.None;
		foreach (SongColumn column in song.AdditionalMetadata is null ? Default : All)
		{
			if (column.GetText(song).Length > 0)
			{
				fields |= column.Field;
			}
		}

		return fields;
	}

	private static SongColumn Metadata(CatalogColumn field, string heading, string name, bool alignEnd = false)
		=> new(field, heading, song => GetMetadata(song, name), alignEnd);

	private static string GetMetadata(SongCatalogItem song, string name)
		=> song.AdditionalMetadata?.GetValueOrDefault(name) ?? string.Empty;
}
