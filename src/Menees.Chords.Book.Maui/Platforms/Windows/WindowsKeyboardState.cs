using Microsoft.UI.Input;
using Windows.System;
using Windows.UI.Core;

namespace Menees.Chords.Book.Maui.Platforms.Windows;

/// <summary>Reads modifiers from the current Windows UI input queue.</summary>
internal static class WindowsKeyboardState
{
	public static bool IsSelectionModifierDown => IsDown(VirtualKey.Control) || IsDown(VirtualKey.Shift);

	public static bool IsDown(VirtualKey key)
		=> (InputKeyboardSource.GetKeyStateForCurrentThread(key) & CoreVirtualKeyStates.Down) != 0;
}
