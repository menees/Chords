namespace Menees.Chords.Book.Maui;

[Flags]
public enum CatalogColumn
{
	None = 0,
	Artist = 1 << 0,
	Key = 1 << 1,
	Tempo = 1 << 2,
	Capo = 1 << 3,
	Tags = 1 << 4,
	Songs = 1 << 5,
	Date = 1 << 6,
	Duration = 1 << 7,
	Instruments = 1 << 8,
	Subtitle = 1 << 9,
	Album = 1 << 10,
	Time = 1 << 11,
	Year = 1 << 12,
	Composer = 1 << 13,
	Lyricist = 1 << 14,
	Copyright = 1 << 15,
	Genre = 1 << 16,
	SortTitle = 1 << 17,
	SortArtist = 1 << 18,
	Compact = 1 << 19,
}
