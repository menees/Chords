using System.Numerics;

namespace Menees.Chords.Book.Maui;

/// <summary>Column positions and widths shared by a catalog header and all realized rows.</summary>
public sealed class CatalogColumnLayout
{
	internal const CatalogColumn BylineCandidates = CatalogColumn.Artist | CatalogColumn.Tags | CatalogColumn.Instruments;

	internal static readonly int MeasurementCount = IndexOf(CatalogColumn.Compact);

	internal static readonly CatalogColumnLayout Empty = new(CatalogColumn.None, [new(0)], new int[MeasurementCount]);

	private readonly int[] positions;

	private CatalogColumnLayout(CatalogColumn fields, GridLength[] widths, int[] positions)
	{
		this.Fields = fields;
		this.Widths = widths;
		this.positions = positions;
	}

	internal CatalogColumn Fields { get; }

	internal GridLength[] Widths { get; }

	internal static int IndexOf(CatalogColumn field)
		=> field == CatalogColumn.None ? 0 : BitOperations.TrailingZeroCount((uint)field) + 1;

	internal static CatalogColumnLayout Create(
		CatalogColumn fields,
		CatalogColumn bylines,
		ReadOnlySpan<CatalogColumn> order,
		ReadOnlySpan<double> natural,
		ReadOnlySpan<double> headers,
		double compactTitle,
		double available)
	{
		CatalogColumn gridFields = fields & ~(CatalogColumn.Compact | bylines);
		int columnCount = 1 + BitOperations.PopCount((uint)gridFields);
		GridLength[] widths = new GridLength[columnCount];
		int[] positions = new int[MeasurementCount];
		Span<double> headingWidths = stackalloc double[columnCount];

		double titleWidth = (fields & CatalogColumn.Compact) != 0 ? Math.Max(natural[0], compactTitle) : natural[0];
		double preferred = Math.Max(headers[0], titleWidth);
		double minimum = headers[0];
		widths[0] = new(preferred);
		headingWidths[0] = minimum;

		int column = 1;
		int byline = 1;
		foreach (CatalogColumn field in order)
		{
			int index = IndexOf(field);
			if ((gridFields & field) != 0)
			{
				double heading = headers[index];
				double width = Math.Max(heading, natural[index]);
				positions[index] = column;
				widths[column] = new(width);
				headingWidths[column] = heading;
				preferred += width;
				minimum += heading;
				column++;
			}
			else if ((bylines & field) != 0)
			{
				positions[index] = -byline++;
			}
		}

		if (preferred > available)
		{
			double compression = preferred > minimum ? Math.Max(0, (available - minimum) / (preferred - minimum)) : 0;
			double headerScale = minimum > available ? available / minimum : 1;
			for (int index = 0; index < widths.Length; index++)
			{
				double heading = headingWidths[index];
				widths[index] = new((heading * headerScale) + ((widths[index].Value - heading) * compression));
			}
		}

		return new(fields, widths, positions);
	}

	internal bool HasSamePlacement(CatalogColumnLayout other)
		=> this.Fields == other.Fields && this.positions.AsSpan().SequenceEqual(other.positions);

	// Negative positions identify the stacked rows beneath Title.
	internal int PositionOf(CatalogColumn field) => this.positions[IndexOf(field)];
}
