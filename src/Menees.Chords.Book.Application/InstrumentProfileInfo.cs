using Menees.Chords.Db;

namespace Menees.Chords.Book.Application;

public sealed record InstrumentProfileInfo(Guid BookId, Guid Id, string Name, long Revision)
{
	public InstrumentCapoMode CapoMode { get; init; }

	public bool CanReferenceCapo { get; init; }
}
