#region Using Directives

using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;

#endregion

namespace Menees.Chords.Book.Maui;

/// <summary>Keeps the grouped list bound while applying the latest complete set of results.</summary>
internal sealed partial class SongGroupCollection : ObservableCollection<SongGroup>
{
	#region Private Data

	private static readonly NotifyCollectionChangedEventArgs Reset = new(NotifyCollectionChangedAction.Reset);
	private static readonly PropertyChangedEventArgs CountChanged = new(nameof(Count));
	private static readonly PropertyChangedEventArgs ItemsChanged = new("Item[]");

	#endregion

	#region Public Methods

	public void Update(IReadOnlyList<SongGroup> next)
	{
		int first = 0;
		while (first < this.Count && first < next.Count && Matches(this[first], next[first]))
		{
			first++;
		}

		if (first != this.Count || first != next.Count)
		{
			// WinUI's grouped view handles one reset safely when a group's membership changes.
			this.ReplaceAll(next);
		}
	}

	#endregion

	#region Private Methods

	private static bool Matches(SongGroup previous, SongGroup next)
		=> previous.Key == next.Key && previous.SequenceEqual(next);

	private void ReplaceAll(IReadOnlyList<SongGroup> next)
	{
		this.CheckReentrancy();
		int previousCount = this.Count;
		this.Items.Clear();
		foreach (SongGroup group in next)
		{
			this.Items.Add(group);
		}

		if (previousCount != this.Count)
		{
			this.OnPropertyChanged(CountChanged);
		}

		this.OnPropertyChanged(ItemsChanged);
		this.OnCollectionChanged(Reset);
	}

	#endregion
}
