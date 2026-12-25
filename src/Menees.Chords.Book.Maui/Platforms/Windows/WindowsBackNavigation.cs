#region Using Directives

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;
using Page = Microsoft.Maui.Controls.Page;

#endregion

namespace Menees.Chords.Book.Maui.Platforms.Windows;

/// <summary>Routes Back gestures through each screen's guarded Back button.</summary>
internal sealed class WindowsBackNavigation
{
	#region Private Data

	private readonly NavigationPage navigation;
	private FrameworkElement? element;

	#endregion

	#region Constructors

	public WindowsBackNavigation(NavigationPage navigation)
	{
		this.navigation = navigation;
		navigation.Loaded += (_, _) => this.Attach();
		navigation.Unloaded += (_, _) => this.Detach();
		this.Attach();
	}

	#endregion

	#region Public Methods

	public static bool TryClickBack(VisualElement source)
	{
		bool result = false;
		if (GetActivePage(source) is Page page && FindBack(page) is FluentIconButton back)
		{
			((IButtonController)back).SendClicked();
			result = true;
		}

		return result;
	}

	public static void FocusAfterBack(VisualElement target)
	{
		if (target.Handler?.PlatformView is FrameworkElement native)
		{
			native.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
			{
				if (GetActivePage(target) is Page page && target.Handler?.PlatformView is Control { IsLoaded: true } control)
				{
					Control focus = control is ListViewBase list ? FindFocusRow(list, list) ?? control : control;
					if (!focus.Focus(FocusState.Programmatic) && FindBack(page)?.Handler?.PlatformView is Control back)
					{
						back.Focus(FocusState.Programmatic);
					}
				}
			});
		}
	}

	#endregion

	#region Private Methods

	private static Control? FindFocusRow(DependencyObject root, ListViewBase list)
	{
		Control? result = null;
		if (root is ListViewItem { IsLoaded: true, ActualHeight: > 0 } item)
		{
			double top = item.TransformToVisual(list).TransformPoint(new(0, 0)).Y;

			// Focusing a partially visible row can scroll it into view and undo the restored viewport.
			if (top >= 0 && top + item.ActualHeight <= list.ActualHeight)
			{
				result = item;
			}
		}

		for (int index = 0; result is null && index < VisualTreeHelper.GetChildrenCount(root); index++)
		{
			result = FindFocusRow(VisualTreeHelper.GetChild(root, index), list);
		}

		return result;
	}

	private static Page? GetActivePage(VisualElement source)
	{
		Page? page = null;
		for (Element? current = source; current is not null; current = current.Parent)
		{
			if (current is VisualElement { IsVisible: false } or VisualElement { IsEnabled: false })
			{
				break;
			}

			if (current is Page owner)
			{
				page = owner;
				break;
			}
		}

		if (page is not null)
		{
			IReadOnlyList<Page> stack = page.Navigation.NavigationStack;
			if (page.Navigation.ModalStack.Count > 0 || stack.Count == 0 || stack[^1] != page)
			{
				page = null;
			}
		}

		return page;
	}

	private static bool IsWebViewInput(object source)
	{
		bool result = false;
		for (DependencyObject? current = source as DependencyObject; current is not null; current = VisualTreeHelper.GetParent(current))
		{
			if (current is WebView2)
			{
				result = true;
				break;
			}
		}

		return result;
	}

	private static bool IsListInput(object source)
	{
		bool result = false;
		for (DependencyObject? current = source as DependencyObject; current is not null; current = VisualTreeHelper.GetParent(current))
		{
			if (current is TextBox or RichEditBox or PasswordBox or ComboBox or WebView2)
			{
				break;
			}

			if (current is ListViewBase)
			{
				result = true;
				break;
			}
		}

		return result;
	}

	private static FluentIconButton? FindBack(Microsoft.Maui.IVisualTreeElement root)
	{
		FluentIconButton? result = null;
		if (root is not VisualElement view || (view.IsVisible && view.IsEnabled))
		{
			result = root as FluentIconButton;
			if (result is not { Icon: "ArrowLeft", Description: "Back" })
			{
				result = null;
				foreach (Microsoft.Maui.IVisualTreeElement child in root.GetVisualChildren())
				{
					result = FindBack(child);
					if (result is not null)
					{
						break;
					}
				}
			}
		}

		return result;
	}

	private void Attach()
	{
		this.Detach();
		this.element = this.navigation.Handler?.PlatformView as FrameworkElement;

		// Lists consume arrow keys even with Alt held; other controls retain handled gestures.
		this.element?.AddHandler(UIElement.KeyDownEvent, new KeyEventHandler(this.HandleKeyDown), true);
	}

	private void Detach()
	{
		this.element?.RemoveHandler(UIElement.KeyDownEvent, new KeyEventHandler(this.HandleKeyDown));
		this.element = null;
	}

	private void HandleKeyDown(object sender, KeyRoutedEventArgs args)
	{
		if (args.Key == VirtualKey.Left && !IsWebViewInput(args.OriginalSource)
			&& (!args.Handled || IsListInput(args.OriginalSource)) && WindowsKeyboardState.IsDown(VirtualKey.Menu)
			&& !WindowsKeyboardState.IsSelectionModifierDown && !WindowsKeyboardState.IsDown(VirtualKey.LeftWindows)
			&& !WindowsKeyboardState.IsDown(VirtualKey.RightWindows) && !args.KeyStatus.WasKeyDown
			&& this.navigation.Navigation.ModalStack.Count == 0
			&& this.navigation.CurrentPage is Page page && TryClickBack(page))
		{
			args.Handled = true;
		}
	}

	#endregion
}
