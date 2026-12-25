namespace Menees.Chords.Book.Maui;

/// <summary>Shared screen headers and content, outside scrolling areas.</summary>
internal static class ScreenLayout
{
	public static Grid LabeledControl(string label, View control)
	{
		const int LabelWidth = 150;
		const int LabelGap = 8;
		SemanticProperties.SetDescription(control, label);
		Grid row = new()
		{
			ColumnSpacing = LabelGap,
			ColumnDefinitions = [new(new GridLength(LabelWidth)), new(GridLength.Star)],
		};
		row.Add(new Label { Text = label, VerticalOptions = LayoutOptions.Center });
		row.Add(control, 1);
		return row;
	}

	public static ScreenHeader Header(string title, FluentIconButton back, params View[] actions)
	{
		const int HeadingSize = 22;
		ScreenHeader header = [with(back)];
		header.Actions.Add(new Label { Text = title, FontSize = HeadingSize, VerticalOptions = LayoutOptions.Center });
		foreach (View action in actions)
		{
			header.Actions.Add(action);
		}

		return header;
	}

	public static View Create(string title, View content, FluentIconButton back, params View[] actions)
	{
		const int PaddingSize = 8;
		Grid layout = new() { RowDefinitions = { new(GridLength.Auto), new(GridLength.Star) } };
		View header = Header(title, back, actions);
		header.Margin = new Thickness(PaddingSize, PaddingSize, PaddingSize, 0);
		layout.Add(header);
		layout.Add(content, 0, 1);
		return layout;
	}
}
