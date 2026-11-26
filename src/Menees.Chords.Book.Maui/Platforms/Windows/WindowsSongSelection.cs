#region Using Directives

using Microsoft.Maui.Controls.Platform;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;

#endregion

namespace Menees.Chords.Book.Maui.Platforms.Windows;

/// <summary>Handles modified row taps even when the native list does not change its selection.</summary>
internal sealed class WindowsSongSelection
{
	#region Private Data

	private readonly CollectionView view;
	private readonly Action<IReadOnlyList<SongRow>> choose;
	private ListViewBase? list;
	private object? anchor;
	private VirtualKeyModifiers pressModifiers;
	private bool selecting;

	#endregion

	#region Constructors

	public WindowsSongSelection(CollectionView view, Action<IReadOnlyList<SongRow>> choose)
	{
		this.view = view;
		this.choose = choose;
		view.HandlerChanged += (_, _) => this.Attach();
		view.Loaded += (_, _) => this.Attach();
		view.Unloaded += (_, _) => this.Detach();
		this.Attach();
	}

	#endregion

	#region Public Properties

	public bool HasModifiedPress => (this.pressModifiers & (VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift)) != 0;

	#endregion

	#region Public Methods

	public void ShowCheckBoxes(bool show)
	{
		this.selecting = show;
		if (!show)
		{
			this.anchor = null;
			this.pressModifiers = VirtualKeyModifiers.None;
		}

		if (this.list is ListViewBase listView)
		{
			listView.IsMultiSelectCheckBoxEnabled = show;
		}
	}

	#endregion

	#region Private Methods

	private static object? FindItem(DependencyObject? source)
	{
		object? result = null;
		for (DependencyObject? current = source; current is not null; current = VisualTreeHelper.GetParent(current))
		{
			if (current is ListViewItem { Content: ItemTemplateContext { Item: SongRow } } item)
			{
				result = item.Content;
				break;
			}
		}

		return result;
	}

	private void Attach()
	{
		this.Detach();
		this.list = this.view.Handler?.PlatformView as ListViewBase;
		this.list?.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler(this.HandlePointerPressed), true);
		this.list?.AddHandler(UIElement.TappedEvent, new TappedEventHandler(this.HandleTapped), true);
		this.ShowCheckBoxes(this.selecting);
	}

	private void Detach()
	{
		this.list?.RemoveHandler(UIElement.PointerPressedEvent, new PointerEventHandler(this.HandlePointerPressed));
		this.list?.RemoveHandler(UIElement.TappedEvent, new TappedEventHandler(this.HandleTapped));
		this.list = null;
		this.pressModifiers = VirtualKeyModifiers.None;
	}

	private void HandlePointerPressed(object sender, PointerRoutedEventArgs args)
		=> this.pressModifiers = args.GetCurrentPoint(this.list).Properties.IsLeftButtonPressed ? args.KeyModifiers : VirtualKeyModifiers.None;

	private void HandleTapped(object sender, TappedRoutedEventArgs args)
	{
		this.ProcessTap(args.OriginalSource as DependencyObject, this.pressModifiers);
		this.pressModifiers = VirtualKeyModifiers.None;
	}

	private void ProcessTap(DependencyObject? source, VirtualKeyModifiers modifiers)
	{
		if (this.list is ListViewBase listView && FindItem(source) is ItemTemplateContext { Item: SongRow song } item)
		{
			if ((modifiers & VirtualKeyModifiers.Shift) != 0)
			{
				int end = listView.Items.IndexOf(item);
				if (end >= 0)
				{
					int start = this.anchor is null ? -1 : listView.Items.IndexOf(this.anchor);
					if (start < 0)
					{
						this.anchor = item;
						start = end;
					}

					List<SongRow> rows = [];
					HashSet<Guid> ids = [];
					for (int index = Math.Min(start, end); index <= Math.Max(start, end); index++)
					{
						if (listView.Items[index] is ItemTemplateContext { Item: SongRow row } && ids.Add(row.Id))
						{
							rows.Add(row);
						}
					}

					this.choose(rows);
				}
			}
			else
			{
				if ((modifiers & VirtualKeyModifiers.Control) != 0 && !this.selecting)
				{
					this.choose((SongRow[])[song]);
				}

				this.anchor = this.selecting ? item : null;
			}
		}
	}

	#endregion
}
