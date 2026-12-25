#region Using Directives

using System.Globalization;

#endregion

namespace Menees.Chords.Book.Maui;

internal sealed class SongColumnSettings(CatalogColumn always, CatalogColumn ifPopulated, IReadOnlyList<SongColumn> columns)
{
	#region Members

	internal const int ModeMaskBits = 32;
	internal const char OrderSeparator = ':';

	internal static readonly SongColumnSettings Default = new(
		CatalogColumn.None, SongColumns.DefaultFields, (SongColumn[])[.. SongColumns.All.OrderBy(column => column.Field)]);

	internal CatalogColumn Always { get; } = always;

	internal CatalogColumn IfPopulated { get; } = ifPopulated;

	internal IReadOnlyList<SongColumn> Columns { get; } = columns;

	internal CatalogColumn[] Order { get; } = [.. columns.Select(column => column.Field)];

	internal static SongColumnSettings Load(Guid deviceId)
	{
		const long Missing = -1;
		string? layout = Preferences.Default.Get<string?>(PreferenceKey(deviceId), null);
		int separator = layout?.IndexOf(OrderSeparator) ?? -1;
		SongColumnSettings settings;
		if (separator >= 0 && long.TryParse(layout.AsSpan(0, separator), NumberStyles.None, CultureInfo.InvariantCulture, out long modes))
		{
			settings = FromModes(modes, ParseColumns(layout![(separator + 1)..]));
		}
		else
		{
			long legacy = Preferences.Default.Get("ChordBook.SongColumns." + deviceId.ToString("D"), Missing);
			settings = legacy == Missing ? Default : FromModes(legacy, Default.Columns);
		}

		return settings;
	}

	internal bool Matches(SongColumnSettings other)
		=> this.HasSameVisibility(other) && this.Order.AsSpan().SequenceEqual(other.Order);

	internal bool HasSameVisibility(SongColumnSettings other)
		=> this.Always == other.Always && this.IfPopulated == other.IfPopulated;

	internal void Save(Guid deviceId)
	{
		long modes = ((long)this.IfPopulated << ModeMaskBits) | (uint)this.Always;
		string order = string.Join(',', this.Order);
		Preferences.Default.Set(PreferenceKey(deviceId), string.Create(CultureInfo.InvariantCulture, $"{modes}{OrderSeparator}{order}"));
	}

	internal SongColumnMode GetMode(CatalogColumn column)
		=> (this.Always & column) != 0
			? SongColumnMode.Always
			: (this.IfPopulated & column) != 0 ? SongColumnMode.IfPopulated : SongColumnMode.Never;

	private static SongColumnSettings FromModes(long modes, IReadOnlyList<SongColumn> columns)
	{
		CatalogColumn fields = SongColumns.All.Aggregate(CatalogColumn.None, (fields, column) => fields | column.Field);
		return new((CatalogColumn)(uint)modes & fields, (CatalogColumn)(modes >> ModeMaskBits) & fields, columns);
	}

	private static List<SongColumn> ParseColumns(string order)
	{
		List<SongColumn> result = [with(SongColumns.All.Length)];
		CatalogColumn seen = CatalogColumn.None;
		foreach (string name in order.Split(',', StringSplitOptions.RemoveEmptyEntries))
		{
			if (Enum.TryParse(name, out CatalogColumn field) && (seen & field) == 0
				&& SongColumns.All.FirstOrDefault(column => column.Field == field) is SongColumn column)
			{
				result.Add(column);
				seen |= field;
			}
		}

		// Append fields introduced after the order was saved.
		result.AddRange(Default.Columns.Where(column => (seen & column.Field) == 0));
		return result;
	}

	private static string PreferenceKey(Guid deviceId) => "ChordBook.SongColumnLayout." + deviceId.ToString("D");

	#endregion
}
