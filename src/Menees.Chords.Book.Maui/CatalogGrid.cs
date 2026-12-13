#region Using Directives

using System.Diagnostics;
using Menees.Chords.Book.Maui.Platforms.Windows;

#endregion

namespace Menees.Chords.Book.Maui;

/// <summary>Shares column sizing between the header and the realized rows of a catalog list.</summary>
public sealed partial class CatalogGrid : Grid
{
	#region Data

	public static readonly BindableProperty ColumnLayoutProperty = BindableProperty.Create(
		nameof(ColumnLayout),
		typeof(CatalogColumnLayout),
		typeof(CatalogGrid),
		CatalogColumnLayout.Empty,
		propertyChanged: (bindable, previous, _) => ((CatalogGrid)bindable).UpdateColumns((CatalogColumnLayout)previous));

	public static readonly BindableProperty SongProperty = BindableProperty.Create(
		nameof(Song),
		typeof(SongRow),
		typeof(CatalogGrid),
		propertyChanged: (bindable, _, _) => ((CatalogGrid)bindable).UpdateSongText());

	public static readonly BindableProperty FieldProperty = BindableProperty.CreateAttached(
		"Field", typeof(CatalogColumn), typeof(CatalogGrid), CatalogColumn.None);

	private static readonly CatalogColumn[] SetlistColumns = [CatalogColumn.Songs, CatalogColumn.Date, CatalogColumn.Duration];

	private Dictionary<SongColumn, CatalogCell>? songCells;
	private CatalogColumn[] requestedOrder = SetlistColumns;
	private CatalogColumn requestedFields;
	private CatalogColumn bylineCandidates;
	private double[]? headerWidths;
	private double[]? naturalWidths;
	private double compactTitleWidth;
	private CancellationTokenSource? measurement;

	#endregion

	#region Constructors

	public CatalogGrid()
	{
		const int CellInset = 4;
		this.Padding = new(CellInset);
		this.ColumnDefinitions.Add(new(new GridLength(0)));
		this.RowDefinitions = [new(GridLength.Auto), new(GridLength.Auto), new(GridLength.Auto)];
	}

	#endregion

	#region Public Members

	public CatalogColumnLayout ColumnLayout
	{
		get => (CatalogColumnLayout)this.GetValue(ColumnLayoutProperty);
		set => this.SetValue(ColumnLayoutProperty, value);
	}

	public CatalogColumn Fields => this.ColumnLayout.Fields;

	public SongRow? Song
	{
		get => (SongRow?)this.GetValue(SongProperty);
		set => this.SetValue(SongProperty, value);
	}

	public bool IsSongGrid { get; set; }

	public bool IsHeader { get; set; }

	public bool CompactOnNarrow { get; set; }

	public static CatalogColumn GetField(BindableObject view) => (CatalogColumn)view.GetValue(FieldProperty);

	public static void SetField(BindableObject view, CatalogColumn value) => view.SetValue(FieldProperty, value);

	#endregion

	#region Sizing

	internal void SizeToContent(
		CatalogColumn fields,
		IEnumerable<CatalogCellContent> content,
		WindowsCatalogTextMeasure measure,
		CatalogColumn always = CatalogColumn.None,
		CatalogColumn[]? columnOrder = null)
	{
		this.measurement?.Cancel();
		this.measurement?.Dispose();
		this.measurement = new();
		this.requestedFields = fields;
		this.requestedOrder = columnOrder ?? SetlistColumns;
		this.bylineCandidates = this.CompactOnNarrow ? fields & CatalogColumnLayout.BylineCandidates & ~always : CatalogColumn.None;
		_ = this.MeasureContentAsync(content, measure, this.measurement.Token);
	}

	internal void ReorderColumns(CatalogColumn[] columnOrder)
	{
		this.requestedOrder = columnOrder;
		this.UpdateHeaderLayout();
	}

	internal void UpdateHeaderLayout()
	{
		const double CompactWidth = 640;
		if (this.headerWidths is not null)
		{
			CatalogColumn fields = this.requestedFields;
			if (this.CompactOnNarrow && this.Width is > 0 and < CompactWidth)
			{
				fields |= CatalogColumn.Compact;
			}

			double available = this.Width > 0 ? Math.Max(0, this.Width - this.Padding.HorizontalThickness) : double.PositiveInfinity;
			CatalogColumn bylines = (fields & CatalogColumn.Compact) != 0 ? this.bylineCandidates : CatalogColumn.None;
			CatalogColumnLayout layout = CatalogColumnLayout.Create(
				fields, bylines, this.requestedOrder, this.naturalWidths ?? this.headerWidths, this.headerWidths, this.compactTitleWidth, available);
			if (!this.ColumnLayout.HasSamePlacement(layout) || !this.ColumnLayout.Widths.AsSpan().SequenceEqual(layout.Widths))
			{
				this.ColumnLayout = layout;
			}
		}
	}

	#endregion

	#region Layout

	protected override void OnChildAdded(Element child)
	{
		base.OnChildAdded(child);
		if (child is CatalogCell cell)
		{
			this.PlaceCell(cell);
		}
	}

	private async Task MeasureContentAsync(
		IEnumerable<CatalogCellContent> content, WindowsCatalogTextMeasure measure, CancellationToken cancellationToken)
	{
		const int SliceMilliseconds = 6;
		const int SliceCheckInterval = 32;
		measure.BeginPass();
		int columnCount = CatalogColumnLayout.MeasurementCount;
		this.headerWidths ??= new double[columnCount];
		foreach (CatalogCell header in this.Children.OfType<CatalogCell>())
		{
			this.headerWidths[CatalogColumnLayout.IndexOf(GetField(header))] = measure.Measure(header.Text, header.FontSize, header.FontAttributes);
		}

		if (this.IsSongGrid)
		{
			foreach (SongColumn column in SongColumns.All)
			{
				if ((this.requestedFields & column.Field) != 0)
				{
					this.headerWidths[CatalogColumnLayout.IndexOf(column.Field)] =
						measure.Measure(column.Heading, CatalogCell.DefaultFontSize, FontAttributes.Bold);
				}
			}
		}

		double[] widths = new double[columnCount];
		double bylineWidth = 0;
		int cellsMeasured = 0;
		bool provisionalApplied = false;
		long started = Stopwatch.GetTimestamp();
		foreach (CatalogCellContent cell in content)
		{
			if (!string.IsNullOrWhiteSpace(cell.Text))
			{
				int index = CatalogColumnLayout.IndexOf(cell.Field);
				int fontSize = cell.Secondary ? CatalogCell.BylineFontSize : CatalogCell.DefaultFontSize;
				FontAttributes font = cell.Archived ? FontAttributes.Italic : FontAttributes.None;
				widths[index] = Math.Max(widths[index], measure.Measure(cell.Text, fontSize, font));
				if ((this.bylineCandidates & cell.Field) != 0)
				{
					bylineWidth = Math.Max(bylineWidth, measure.Measure(cell.Text, CatalogCell.BylineFontSize, FontAttributes.None));
				}
			}

			if (++cellsMeasured % SliceCheckInterval == 0 && Stopwatch.GetElapsedTime(started).TotalMilliseconds >= SliceMilliseconds)
			{
				if (!provisionalApplied)
				{
					this.UpdateHeaderLayout();
					provisionalApplied = true;
				}

				await Task.Yield();
				if (cancellationToken.IsCancellationRequested)
				{
					return;
				}

				started = Stopwatch.GetTimestamp();
			}
		}

		this.naturalWidths = widths;
		this.compactTitleWidth = bylineWidth;
		this.UpdateHeaderLayout();
	}

	private void UpdateColumns(CatalogColumnLayout previous)
	{
		GridLength[] widths = this.ColumnLayout.Widths;
		for (int position = 0; position < widths.Length; position++)
		{
			if (position == this.ColumnDefinitions.Count)
			{
				this.ColumnDefinitions.Add(new(widths[position]));
			}
			else
			{
				this.ColumnDefinitions[position].Width = widths[position];
			}
		}

		while (this.ColumnDefinitions.Count > widths.Length)
		{
			this.ColumnDefinitions.RemoveAt(this.ColumnDefinitions.Count - 1);
		}

		CatalogColumn changed = this.Fields ^ previous.Fields;
		if (this.IsSongGrid && (changed & ~CatalogColumn.Compact) != 0)
		{
			this.UpdateSongCells(changed);
		}

		if (!this.ColumnLayout.HasSamePlacement(previous))
		{
			foreach (CatalogCell cell in this.Children.OfType<CatalogCell>())
			{
				this.PlaceCell(cell);
			}
		}
	}

	private void UpdateSongCells(CatalogColumn changed)
	{
		this.songCells ??= [];
		foreach (SongColumn column in SongColumns.All)
		{
			if ((changed & column.Field) == 0)
			{
				continue;
			}

			if ((this.Fields & column.Field) != 0)
			{
				CatalogCell cell = new()
				{
					Text = this.IsHeader ? column.Heading : this.Song?.GetColumnText(column),
					FontAttributes = this.IsHeader ? FontAttributes.Bold : FontAttributes.None,
					HorizontalTextAlignment = column.AlignEnd ? TextAlignment.End : TextAlignment.Start,
				};
				SetField(cell, column.Field);
				this.songCells.Add(column, cell);
				this.Children.Add(cell);
			}
			else if (this.songCells.Remove(column, out CatalogCell? cell))
			{
				this.Children.Remove(cell);
			}
		}
	}

	private void UpdateSongText()
	{
		if (this.songCells is not null && !this.IsHeader)
		{
			foreach ((SongColumn column, CatalogCell cell) in this.songCells)
			{
				cell.Text = this.Song?.GetColumnText(column);
			}
		}
	}

	private void PlaceCell(CatalogCell cell)
	{
		CatalogColumn field = GetField(cell);
		if (field != CatalogColumn.None)
		{
			int position = this.ColumnLayout.PositionOf(field);
			bool byline = position < 0 && !this.IsHeader;
			int row = byline ? -position : 0;
			if (row == this.RowDefinitions.Count)
			{
				this.RowDefinitions.Add(new(GridLength.Auto));
			}

			SetColumn((BindableObject)cell, Math.Max(0, position));
			SetRow((BindableObject)cell, row);
			cell.IsByline = byline;
			cell.ShowColumn = position > 0 || byline;
		}
	}

	#endregion
}
