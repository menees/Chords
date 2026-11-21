using System.Runtime.InteropServices;
using Microsoft.Maui.Handlers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Web.WebView2.Core;
using Windows.Foundation;

namespace Menees.Chords.Book.Maui.Platforms.Windows;

/// <summary>Routes browser Back to the owning screen while preserving page movement and editor shortcuts.</summary>
public sealed class WindowsWebViewHandler : WebViewHandler
{
	private const string BackMessage = "ChordBook.Back";
	private const string BackScript = """
		(() => {
			if (window.chordBookBackInstalled) return;
			window.chordBookBackInstalled = true;
			window.addEventListener('keydown', event => {
				if (event.defaultPrevented || event.key !== 'ArrowLeft' || !event.altKey
					|| event.ctrlKey || event.shiftKey || event.metaKey || event.repeat
					|| event.target?.closest?.('.cm-editor,[contenteditable="true"]')) return;
				event.preventDefault();
				window.chrome.webview.postMessage('ChordBook.Back');
			});
		})()
		""";

	private CoreWebView2? core;
	private TypedEventHandler<CoreWebView2, CoreWebView2WebMessageReceivedEventArgs>? messageHandler;

	protected override void ConnectHandler(WebView2 platformView)
	{
		platformView.CoreWebView2Initialized += this.HandleInitialized;
		base.ConnectHandler(platformView);
		this.ConfigureCore();
	}

	protected override void DisconnectHandler(WebView2 platformView)
	{
		platformView.CoreWebView2Initialized -= this.HandleInitialized;
		this.DisconnectCore();
		base.DisconnectHandler(platformView);
	}

	private void HandleInitialized(WebView2 sender, CoreWebView2InitializedEventArgs args) => this.ConfigureCore();

	private async void ConfigureCore()
	{
		if (this.PlatformView.CoreWebView2 is CoreWebView2 next && this.core != next)
		{
			this.DisconnectCore();
			this.core = next;

			// Disables browser history/reload shortcuts, retaining editing and Page Up/Down.
			next.Settings.AreBrowserAcceleratorKeysEnabled = false;

			// WinRT event senders can be different managed wrappers for the registered core.
			this.messageHandler = (_, args) => this.HandleMessage(next, args);
			next.WebMessageReceived += this.messageHandler;
			try
			{
				await next.AddScriptToExecuteOnDocumentCreatedAsync(BackScript).AsTask().ConfigureAwait(true);
				if (this.core == next)
				{
					// Also covers the first document if it was created before registration completed.
					await next.ExecuteScriptAsync(BackScript).AsTask().ConfigureAwait(true);
				}
			}
			catch (COMException exception)
			{
				// A browser can close while registration crosses the process boundary.
				System.Diagnostics.Debug.WriteLine(exception);
			}
		}
	}

	private void DisconnectCore()
	{
		this.core?.WebMessageReceived -= this.messageHandler;
		this.messageHandler = null;
		this.core = null;
	}

	private void HandleMessage(CoreWebView2 registeredCore, CoreWebView2WebMessageReceivedEventArgs args)
	{
		if (this.core == registeredCore && args.WebMessageAsJson == "\"" + BackMessage + "\""
			&& this.VirtualView is VisualElement view)
		{
			WindowsBackNavigation.TryClickBack(view);
		}
	}
}
