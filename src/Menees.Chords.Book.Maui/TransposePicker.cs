namespace Menees.Chords.Book.Maui;

/// <summary>A key-aware transpose flyout with adjacent semitone controls.</summary>
public sealed partial class TransposePicker : View
{
	public static readonly BindableProperty OriginalKeyProperty = BindableProperty.Create(
		nameof(OriginalKey), typeof(string), typeof(TransposePicker), null);

	public static readonly BindableProperty OffsetProperty = BindableProperty.Create(
		nameof(Offset),
		typeof(int),
		typeof(TransposePicker),
		0,
		coerceValue: (_, value) => Math.Clamp((int)value, -11, 11),
		propertyChanged: (view, _, _) => ((TransposePicker)view).Changed?.Invoke(view, EventArgs.Empty));

	public static readonly BindableProperty ShowStepButtonsProperty = BindableProperty.Create(
		nameof(ShowStepButtons),
		typeof(bool),
		typeof(TransposePicker),
		true,
		propertyChanged: (view, _, value) => ((TransposePicker)view).WidthRequest = (bool)value ? ExpandedWidth : SelectorWidth);

	internal const int SelectorWidth = 108;
	internal const int StepButtonSize = 32;
	internal const int ButtonGap = 4;
	internal const int ExpandedWidth = SelectorWidth + (2 * (StepButtonSize + ButtonGap));

	public TransposePicker()
	{
		this.HeightRequest = StepButtonSize;
		this.WidthRequest = ExpandedWidth;
	}

	public event EventHandler? Changed;

	public string? OriginalKey { get => (string?)this.GetValue(OriginalKeyProperty); set => this.SetValue(OriginalKeyProperty, value); }

	public int Offset { get => (int)this.GetValue(OffsetProperty); set => this.SetValue(OffsetProperty, value); }

	public bool ShowStepButtons { get => (bool)this.GetValue(ShowStepButtonsProperty); set => this.SetValue(ShowStepButtonsProperty, value); }
}
