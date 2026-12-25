#region Using Directives

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

#endregion

namespace Menees.Chords.Book.Maui.Platforms.Windows;

/// <summary>Exposes the native search clear button when the pointer enters the filter.</summary>
internal static class WindowsSearchClear
{
	#region Public Methods

	public static void Configure(SearchBar search)
	{
		search.HandlerChanged += static (sender, args) =>
		{
			if (sender is SearchBar { Handler.PlatformView: AutoSuggestBox box } filter)
			{
				bool hovering = false;
				Microsoft.UI.Xaml.Controls.Button? clearButton = null;
				void ClearFilter(object s, RoutedEventArgs e) => filter.Text = string.Empty;

				box.Loaded += (_, _) =>
				{
					box.ApplyTemplate();
					TextBox? input = FindControl<TextBox>(box);
					input?.ApplyTemplate();
					Microsoft.UI.Xaml.Controls.Button? next = input is null
						? null
						: FindControl<Microsoft.UI.Xaml.Controls.Button>(input, "DeleteButton");
					if (!ReferenceEquals(clearButton, next))
					{
						clearButton?.Click -= ClearFilter;
						clearButton = next;

						// Update the MAUI filter even when the native TextBox does not have focus.
						clearButton?.Click += ClearFilter;
					}
				};
				box.PointerEntered += (_, _) =>
				{
					hovering = true;
					UpdateButton(box, hovering);
				};
				box.PointerExited += (_, _) =>
				{
					hovering = false;
					UpdateButton(box, hovering);
				};
				box.TextChanged += (_, _) =>
				{
					if (hovering)
					{
						UpdateButton(box, hovering);
					}
				};
				box.LostFocus += (_, _) =>
				{
					if (hovering)
					{
						_ = box.DispatcherQueue.TryEnqueue(() => UpdateButton(box, hovering));
					}
				};
			}
		};
	}

	#endregion

	#region Private Methods

	private static void UpdateButton(AutoSuggestBox box, bool hovering)
	{
		if (FindControl<TextBox>(box) is TextBox textBox)
		{
			bool show = textBox.Text.Length > 0 && (hovering || textBox.FocusState != Microsoft.UI.Xaml.FocusState.Unfocused);
			_ = Microsoft.UI.Xaml.VisualStateManager.GoToState(textBox, show ? "ButtonVisible" : "ButtonCollapsed", useTransitions: false);
		}
	}

	private static T? FindControl<T>(DependencyObject parent, string? name = null)
		where T : Microsoft.UI.Xaml.FrameworkElement
	{
		T? result = parent is T control && (name is null || control.Name == name) ? control : null;
		for (int index = 0; result is null && index < VisualTreeHelper.GetChildrenCount(parent); index++)
		{
			result = FindControl<T>(VisualTreeHelper.GetChild(parent, index), name);
		}

		return result;
	}

	#endregion
}
