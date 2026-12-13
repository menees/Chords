#region Using Directives

using System.Diagnostics;
using System.Runtime.InteropServices;
using Menees.Chords.Book.Maui.Services;
using Microsoft.Maui.Platform;
using Windows.Storage.Pickers;
using WinRT.Interop;

#endregion

namespace Menees.Chords.Book.Maui.Platforms.Windows;

public sealed partial class WindowsPicker : IWindowsPicker
{
	#region Public API

	public async Task<IReadOnlyList<string>> PickFilesAsync(CancellationToken cancellationToken)
	{
		FileOpenPicker picker = new()
		{
			SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
			ViewMode = PickerViewMode.List,
		};
		picker.FileTypeFilter.Add("*");
		InitializeWithWindow.Initialize(picker, GetWindowHandle());
		IReadOnlyList<global::Windows.Storage.StorageFile> files = await picker.PickMultipleFilesAsync()
			.AsTask(cancellationToken).ConfigureAwait(true);
		return (string[])[.. files.Select(file => file.Path)];
	}

	public Task<string?> PickFolderAsync(CancellationToken cancellationToken)
		=> Task.FromResult(WindowsBookFolderDialog.Show(GetWindowHandle(), cancellationToken));

	public async Task<string?> PickFileAsync(string extension, CancellationToken cancellationToken)
	{
		FileOpenPicker picker = new() { SuggestedStartLocation = PickerLocationId.DocumentsLibrary, ViewMode = PickerViewMode.List };
		picker.FileTypeFilter.Add(extension);
		InitializeWithWindow.Initialize(picker, GetWindowHandle());
		global::Windows.Storage.StorageFile? file = await picker.PickSingleFileAsync().AsTask(cancellationToken).ConfigureAwait(true);
		return file?.Path;
	}

	public async Task<string?> SaveFileAsync(string suggestedName, string extension, string description, CancellationToken cancellationToken)
	{
		FileSavePicker picker = new() { SuggestedStartLocation = PickerLocationId.DocumentsLibrary, SuggestedFileName = suggestedName };
		picker.FileTypeChoices.Add(description, [extension]);
		InitializeWithWindow.Initialize(picker, GetWindowHandle());
		global::Windows.Storage.StorageFile? file = await picker.PickSaveFileAsync().AsTask(cancellationToken).ConfigureAwait(true);
		return file?.Path;
	}

	public Task OpenFolderAsync(string path, CancellationToken cancellationToken)
	{
		ArgumentException.ThrowIfNullOrWhiteSpace(path);
		cancellationToken.ThrowIfCancellationRequested();
		if (!Directory.Exists(path))
		{
			throw new DirectoryNotFoundException($"The book folder does not exist: {path}");
		}

		using Process? process = Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
		return Task.CompletedTask;
	}

	public Task ShowFileInExplorerAsync(string path, CancellationToken cancellationToken)
	{
		ArgumentException.ThrowIfNullOrWhiteSpace(path);
		return Task.Run(() => ShowFileInExplorer(path, cancellationToken), cancellationToken);
	}

	#endregion

	#region Private Methods

	private static IntPtr GetWindowHandle()
	{
		MauiWinUIWindow window = global::Microsoft.Maui.Controls.Application.Current?.Windows[0].Handler?.PlatformView as MauiWinUIWindow
			?? throw new InvalidOperationException("The MAUI WinUI window is not available.");
		return WindowNative.GetWindowHandle(window);
	}

	private static void ShowFileInExplorer(string path, CancellationToken cancellationToken)
	{
		if (!File.Exists(path))
		{
			throw new FileNotFoundException("The selected sheet is missing from the book folder.", path);
		}

		// Shell parsing can block on filesystem providers. Initialize COM on the worker thread.
		const uint Multithreaded = 0;
		Marshal.ThrowExceptionForHR(CoInitializeEx(IntPtr.Zero, Multithreaded));
		try
		{
			Marshal.ThrowExceptionForHR(SHParseDisplayName(path, IntPtr.Zero, out IntPtr item, 0, IntPtr.Zero));
			try
			{
				cancellationToken.ThrowIfCancellationRequested();

				// A zero item count tells the shell to reveal this single item in its parent folder.
				Marshal.ThrowExceptionForHR(SHOpenFolderAndSelectItems(item, 0, IntPtr.Zero, 0));
			}
			finally
			{
				Marshal.FreeCoTaskMem(item);
			}
		}
		finally
		{
			CoUninitialize();
		}
	}

	[LibraryImport("ole32.dll")]
	private static partial int CoInitializeEx(IntPtr reserved, uint apartment);

	[LibraryImport("ole32.dll")]
	private static partial void CoUninitialize();

	[LibraryImport("shell32.dll", StringMarshalling = StringMarshalling.Utf16)]
	private static partial int SHParseDisplayName(string name, IntPtr bind, out IntPtr item, uint attributes, IntPtr resultAttributes);

	[LibraryImport("shell32.dll")]
	private static partial int SHOpenFolderAndSelectItems(IntPtr parent, uint count, IntPtr items, uint flags);

	#endregion
}
