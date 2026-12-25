#region Using Directives

using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using MauiCollectionView = Microsoft.Maui.Controls.CollectionView;
using MauiElement = Microsoft.Maui.Controls.Element;

#endregion

namespace Menees.Chords.Book.Maui.Platforms.Windows;

/// <summary>Retains a browser viewport through hidden item-source refreshes without restoring into a newer view.</summary>
internal sealed class WindowsSongListPosition
{
	#region Private Data

	private const int MaximumAttempts = 60;
	private const int StableSamples = 3;
	private const double OffsetTolerance = 0.5;
	private (Guid? SongId, double Y, double Offset)? position;
	private DispatcherQueueTimer? restoreTimer;

	#endregion

	#region Public Methods

	public void Capture(MauiCollectionView view, bool onlyIfEmpty = false)
	{
		if (!onlyIfEmpty || this.position is null)
		{
			this.Cancel();
			if (IsVisible(view) && view.Handler?.PlatformView is FrameworkElement root && FindScrollViewer(root) is ScrollViewer scroll)
			{
				(SongRow? row, double y) = GetVisibleRow(root, scroll);
				this.position = (row?.Id, y, scroll.VerticalOffset);
			}
		}
	}

	public void Cancel(bool forgetPosition = true)
	{
		this.restoreTimer?.Stop();
		this.restoreTimer = null;
		if (forgetPosition)
		{
			this.position = null;
		}
	}

	public void Restore(MauiCollectionView view, bool scrollToTop = false, Action? completed = null)
	{
		(Guid? SongId, double Y, double Offset)? targetPosition = scrollToTop ? (null, 0, 0) : this.position;
		this.Cancel();
		if (targetPosition is { } saved && view.Handler?.PlatformView is FrameworkElement root)
		{
			this.position = saved;
			(SongRow? item, SongGroup? group) = FindSong(view, saved.SongId);
			DispatcherQueueTimer timer = root.DispatcherQueue.CreateTimer();
			timer.Interval = TimeSpan.FromMilliseconds(16);
			this.restoreTimer = timer;
			int attempts = 0;
			int stable = 0;
			timer.Tick += (_, _) =>
			{
				if (this.restoreTimer == timer)
				{
					bool done = ++attempts >= MaximumAttempts;

					// WinUI can report the old offset while the returning list is still measuring its new rows.
					if (IsVisible(view) && root is { IsLoaded: true, ActualWidth: > 0, ActualHeight: > 0 }
						&& FindScrollViewer(root) is ScrollViewer { ViewportHeight: > 0 } scroll
						&& (scroll.ExtentHeight > 0 || saved.Offset == 0))
					{
						(SongRow? row, double y) = item is null ? default : GetVisibleRow(root, scroll, item.Id);
						if (row is null && item is not null)
						{
							stable = 0;
							view.ScrollTo(item, group, ScrollToPosition.Start, animate: false);
						}
						else
						{
							double target = Math.Clamp(row is null ? saved.Offset : scroll.VerticalOffset + y - saved.Y, 0, scroll.ScrollableHeight);
							if (Math.Abs(scroll.VerticalOffset - target) > OffsetTolerance)
							{
								stable = 0;
								_ = scroll.ChangeView(null, target, null, disableAnimation: true);
							}
							else if (++stable >= StableSamples)
							{
								done = true;
							}
						}
					}
					else
					{
						stable = 0;
					}

					if (done)
					{
						this.Cancel();
						completed?.Invoke();
					}
				}
			};
			timer.Start();
		}
		else
		{
			completed?.Invoke();
		}
	}

	#endregion

	#region Private Methods

	private static (SongRow? Song, SongGroup? Group) FindSong(MauiCollectionView view, Guid? id)
	{
		SongRow? song = null;
		SongGroup? group = null;
		if (view.ItemsSource is IEnumerable<SongGroup> groups)
		{
			foreach (SongGroup candidate in groups)
			{
				song = candidate.FirstOrDefault(row => row.Id == id);
				if (song is not null)
				{
					group = candidate;
					break;
				}
			}
		}
		else if (view.ItemsSource is IEnumerable<SongRow> rows)
		{
			song = rows.FirstOrDefault(row => row.Id == id);
		}

		return (song, group);
	}

	private static (SongRow? Row, double Y) GetVisibleRow(FrameworkElement root, ScrollViewer scroll, Guid? songId = null)
	{
		SongRow? result = null;
		double y = 0;
		foreach (ListViewItem container in Rows(root))
		{
			// WinUI keeps recycled rows in the visual tree at an off-screen position during layout.
			if (container is { IsLoaded: true, ActualHeight: > 0 }
				&& container.Content is Microsoft.Maui.Controls.Platform.ItemTemplateContext { Item: SongRow row }
				&& (songId is null || row.Id == songId))
			{
				double top = container.TransformToVisual(scroll).TransformPoint(new(0, 0)).Y;
				if (top + container.ActualHeight > 0 && top < scroll.ViewportHeight && (result is null || top < y))
				{
					result = row;
					y = top;
				}
			}
		}

		return (result, y);
	}

	private static IEnumerable<ListViewItem> Rows(DependencyObject parent)
	{
		if (parent is ListViewItem row)
		{
			yield return row;
		}
		else
		{
			for (int index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index++)
			{
				foreach (ListViewItem child in Rows(VisualTreeHelper.GetChild(parent, index)))
				{
					yield return child;
				}
			}
		}
	}

	private static bool IsVisible(MauiCollectionView view)
	{
		bool result = true;
		for (MauiElement? element = view; result && element is not null; element = element.Parent)
		{
			result = element is not VisualElement { IsVisible: false }
				&& !(element is ContentPage page && page.Navigation.NavigationStack is { Count: > 0 } stack && stack[^1] != page);
		}

		return result;
	}

	private static ScrollViewer? FindScrollViewer(DependencyObject parent)
	{
		ScrollViewer? result = parent as ScrollViewer;
		for (int index = 0; result is null && index < VisualTreeHelper.GetChildrenCount(parent); index++)
		{
			result = FindScrollViewer(VisualTreeHelper.GetChild(parent, index));
		}

		return result;
	}

	#endregion
}
