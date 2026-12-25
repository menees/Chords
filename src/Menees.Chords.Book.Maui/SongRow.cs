using System.ComponentModel;
using System.Runtime.CompilerServices;
using Menees.Chords.Book.Application;

namespace Menees.Chords.Book.Maui;

public sealed partial class SongRow : INotifyPropertyChanged
{
	private readonly SongCatalogItem song;
	private bool isSelected;
	private bool isSelectionMode;

	public SongRow(SongCatalogItem song)
	{
		this.Id = song.Id;
		this.Title = song.Title;
		this.IsArchived = song.IsArchived;
		this.song = song;
		this.Indicators = song.Indicators;
		this.Columns = SongColumns.GetPopulatedFields(song);
	}

	public event PropertyChangedEventHandler? PropertyChanged;

	public Guid Id { get; }

	public string Title { get; }

	public string Artist => this.song.Artist;

	public string Key => this.song.Key;

	public string Tempo => this.song.Tempo;

	public string Capo => this.song.Capo;

	public string Tags => this.song.Tags;

	public string Instruments => this.song.Instruments;

	public string Indicators { get; }

	public CatalogColumn Columns { get; }

	public bool IsArchived { get; }

	public FontAttributes RowFontAttributes => this.IsArchived ? FontAttributes.Italic : FontAttributes.None;

	public bool IsSelected
	{
		get => this.isSelected;
		set => this.SetProperty(ref this.isSelected, value);
	}

	public bool IsSelectionMode
	{
		get => this.isSelectionMode;
		set => this.SetProperty(ref this.isSelectionMode, value);
	}

	internal int SheetCount => this.song.ActiveFileCount + this.song.ArchivedFileCount + this.song.RecoveryFileCount;

	internal string GetColumnText(SongColumn column) => column.GetText(this.song);

	private void SetProperty(ref bool field, bool value, [CallerMemberName] string? propertyName = null)
	{
		if (field != value)
		{
			field = value;
			this.PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
		}
	}
}
