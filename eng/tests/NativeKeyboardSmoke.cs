using System.Reflection;
using System.Runtime.InteropServices;
using Menees.Chords.Book.Maui;
using Microsoft.UI.Xaml;
using static SetlistSmoke.SmokeMauiApp;

namespace SetlistSmoke;

internal static class NativeKeyboardSmoke
{
	internal static void Attach(NavigationPage navigation)
		=> typeof(MainPage).Assembly.GetType("Menees.Chords.Book.Maui.Platforms.Windows.WindowsNavigationChrome")!
			.GetMethod("Attach", BindingFlags.Static | BindingFlags.Public)!.Invoke(null, [navigation]);

	internal static async Task SelectWithModifierAsync(FrameworkElement element, byte modifier)
	{
		byte[] original = new byte[256];
		Check(GetKeyboardState(original), "Cannot capture fixture keyboard state");
		byte[] state = (byte[])original.Clone();
		state[modifier] = 0x80;
		state[modifier == 0x11 ? 0xA2 : 0xA0] = 0x80;
		Check(SetKeyboardState(state), "Cannot set fixture keyboard state");
		try
		{
			var item = (Microsoft.UI.Xaml.Controls.ListViewItem)element;
			item.Focus(FocusState.Programmatic);
			item.IsSelected = true;
		}
		finally
		{
			SetKeyboardState(original);
		}
		await Task.Delay(100);
	}

	internal static async Task ExtendRangeWithShiftAsync(Microsoft.UI.Xaml.Controls.ListViewItem first)
	{
		byte[] original = new byte[256];
		Check(GetKeyboardState(original), "Cannot capture range keyboard state");
		byte[] state = (byte[])original.Clone();
		state[0x10] = state[0xA0] = 0x80;
		first.Focus(FocusState.Programmatic);
		Check(SetKeyboardState(state), "Cannot hold Shift for range selection");
		var target = GetFocus();
		try
		{
			SendMessage(target, 0x100, (nuint)0x10, (nint)1);
			first.IsSelected = true;
			for (int index = 0; index < 2; index++)
			{
				SendMessage(target, 0x100, (nuint)0x28, (nint)1);
				SendMessage(target, 0x101, (nuint)0x28, unchecked((nint)0xC0000001));
				await Task.Delay(100);
			}
		}
		finally
		{
			SetKeyboardState(original);
			SendMessage(target, 0x101, (nuint)0x10, unchecked((nint)0xC0000001));
		}
	}

	internal static string DescribeFocus(Page page)
	{
		var root = (FrameworkElement)page.Handler!.PlatformView!;
		var focused = Microsoft.UI.Xaml.Input.FocusManager.GetFocusedElement(root.XamlRoot);
		var control = focused as Microsoft.UI.Xaml.Controls.Control;
		string item = (focused as Microsoft.UI.Xaml.Controls.ListViewItem)?.Content?.GetType().Name ?? "none";
		return $"{focused?.GetType().Name ?? "none"}, state={control?.FocusState}, enabled={control?.IsEnabled}, item={item}, name={(focused is DependencyObject target ? Microsoft.UI.Xaml.Automation.AutomationProperties.GetName(target) : string.Empty)}";
	}

	internal static bool HasBackTargetFocus(Page page)
	{
		var root = (FrameworkElement)page.Handler!.PlatformView!;
		bool result = false;
		for (DependencyObject? item = Microsoft.UI.Xaml.Input.FocusManager.GetFocusedElement(root.XamlRoot) as DependencyObject;
			item is not null; item = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(item))
		{
			if (item is UIElement { Visibility: Microsoft.UI.Xaml.Visibility.Collapsed })
			{
				result = false;
				break;
			}
			if (item is Microsoft.UI.Xaml.Controls.ListViewItem
				{
					IsLoaded: true, Content: Microsoft.Maui.Controls.Platform.ItemTemplateContext { Item: SetlistEntryRow },
				} || (item is Microsoft.UI.Xaml.Controls.Button { IsLoaded: true }
					&& Microsoft.UI.Xaml.Automation.AutomationProperties.GetName(item) == "Back"))
			{
				result = true;
			}
		}
		return result;
	}

	internal static async Task AltLeftAsync(Page page)
	{
		byte[] original = new byte[256];
		Check(GetKeyboardState(original), "Cannot capture fixture keyboard state");
		byte[] state = (byte[])original.Clone();
		state[0x12] = state[0xA4] = 0x80;
		Check(SetKeyboardState(state), "Cannot set fixture keyboard state");
		try
		{
			var window = (Microsoft.UI.Xaml.Window)page.Window.Handler!.PlatformView!;
			var focused = GetFocus();
			if (focused == IntPtr.Zero) focused = WinRT.Interop.WindowNative.GetWindowHandle(window);
			SendMessage(focused, 0x104, (nuint)0x25, (nint)0x20000001);
			SendMessage(focused, 0x105, (nuint)0x25, unchecked((nint)0xE0000001));
			await Task.Delay(100);
		}
		finally
		{
			SetKeyboardState(original);
		}
		await Task.Delay(100);
	}

	[DllImport("user32.dll")]
	private static extern bool GetKeyboardState([Out] byte[] state);

	[DllImport("user32.dll")]
	private static extern bool SetKeyboardState(byte[] state);

	[DllImport("user32.dll")]
	private static extern IntPtr GetFocus();

	[DllImport("user32.dll")]
	private static extern IntPtr SendMessage(IntPtr window, uint message, nuint wParam, nint lParam);
}
