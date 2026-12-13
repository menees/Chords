using Menees.Chords.Book.Application;

namespace Menees.Chords.Book.Maui;

internal sealed record SongColumn(CatalogColumn Field, string Heading, Func<SongCatalogItem, string> GetText, bool AlignEnd = false);
