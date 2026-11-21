#region Using Directives

using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Net;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Menees.Chords.Book.Application;
using Microsoft.UI.Dispatching;
using Microsoft.Web.WebView2.Core;
using Windows.Storage.Streams;
using NativeWebView = Microsoft.UI.Xaml.Controls.WebView2;

#endregion

namespace Menees.Chords.Book.Maui.Platforms.Windows;

/// <summary>Hosts bundled viewer assets and streams only the selected document into WebView2.</summary>
public sealed partial class WindowsDocumentViewer : IDocumentViewer, IDisposable
{
	#region Private Data

	private const string HostName = "chordbook.invalid";
	private const string AssetHostName = "assets.chordbook.invalid";
	private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
	private readonly WebView view;
	private readonly List<IRandomAccessStream> responseStreams = [];
	private CoreWebView2? core;
	private CoreWebView2? displayedCore;
	private DocumentViewerContent? content;
	private string? viewerHtml;
	private string? pdfViewerUrl;
	private NativeWebView? queuedBrowser;
	private NativeWebView? startingBrowser;
	private Task? browserInitialization;
	private int generation;
	private bool startAtEnd;

	#endregion

	#region Constructors

	public WindowsDocumentViewer(WebView view) => this.view = view;

	#endregion

	#region Public Methods

	public void ApplyTheme()
	{
		if (this.view.Handler?.PlatformView is NativeWebView { CoreWebView2: not null } browser)
		{
			AppTheme theme = global::Microsoft.Maui.Controls.Application.Current?.UserAppTheme ?? AppTheme.Unspecified;
			browser.CoreWebView2.Profile.PreferredColorScheme = theme switch
			{
				AppTheme.Dark => CoreWebView2PreferredColorScheme.Dark,
				AppTheme.Light => CoreWebView2PreferredColorScheme.Light,
				_ => CoreWebView2PreferredColorScheme.Auto,
			};
		}
	}

	/// <summary>Initializes the native browser before navigating a standalone read-only HTML view.</summary>
	public async Task LoadReadOnlyHtmlAsync(string html, CancellationToken cancellationToken = default)
	{
		this.ReleaseDocument();
		CoreWebView2? browser = await this.GetReadyCoreAsync(this.generation, cancellationToken).ConfigureAwait(true);
		if (browser is not null)
		{
			this.ShowHtml(browser, html);
		}
	}

	public async Task LoadAsync(
		DocumentViewerContent content,
		int generation,
		bool startAtEnd,
		CancellationToken cancellationToken = default)
	{
		cancellationToken.ThrowIfCancellationRequested();
		this.ReleaseDocument();
		this.generation = generation;
		this.content = content;
		this.startAtEnd = startAtEnd;
		CoreWebView2? browser = await this.GetReadyCoreAsync(generation, cancellationToken).ConfigureAwait(true);
		if (browser is not null && content.OpenPdf is null)
		{
			string html = TextViewerBridge.Attach(content.Html ?? string.Empty, generation, startAtEnd, content.Position, content.InputBindings);
			this.ShowHtml(browser, html);
		}
		else if (browser is not null)
		{
			if (this.core != browser)
			{
				this.Disconnect();
				this.core = browser;
				string assets = Path.Combine(AppContext.BaseDirectory, "Viewer");
				this.core.SetVirtualHostNameToFolderMapping(AssetHostName, assets, CoreWebView2HostResourceAccessKind.Allow);
				this.core.AddWebResourceRequestedFilter($"https://{HostName}/*", CoreWebView2WebResourceContext.All);
				this.core.WebResourceRequested += this.HandleResourceRequested;

				// This small bundled template is read once; assign it before another load can reuse the core.
				this.viewerHtml = File.ReadAllText(Path.Combine(assets, "viewer.html"))
					.Replace("__ASSET_ORIGIN__", $"https://{AssetHostName}", StringComparison.Ordinal);
			}

			this.pdfViewerUrl = $"https://{HostName}/viewer.html?generation={generation}";
			this.displayedCore = browser;
			browser.Navigate(this.pdfViewerUrl);
		}
	}

	public async Task<DocumentViewerState?> GetStateAsync(CancellationToken cancellationToken = default)
	{
		string? json = await this.EvaluateAsync("JSON.stringify(window.meneesChordsViewer?.getState() ?? null)", cancellationToken).ConfigureAwait(true);
		DocumentViewerState? result = null;
		if (!string.IsNullOrWhiteSpace(json) && json is not ("null" or "undefined"))
		{
			// MAUI platforms can return the string or its JSON-encoded representation.
			if (json.StartsWith('"'))
			{
				json = JsonSerializer.Deserialize<string>(json) ?? "null";
			}

			result = JsonSerializer.Deserialize<DocumentViewerState>(json, JsonOptions);
		}

		return result;
	}

	public async Task MoveViewportAsync(int direction, CancellationToken cancellationToken = default)
	{
		if (direction is not (-1 or 1))
		{
			throw new ArgumentOutOfRangeException(nameof(direction));
		}

		_ = await this.EvaluateAsync(
			$"window.meneesChordsViewer?.moveViewport({direction.ToString(CultureInfo.InvariantCulture)})",
			cancellationToken).ConfigureAwait(true);
	}

	public async Task RestorePositionAsync(DocumentViewerPosition position, CancellationToken cancellationToken = default)
	{
		string json = JsonSerializer.Serialize(position, JsonOptions);
		_ = await this.EvaluateAsync(
			$"(() => {{ const v = window.meneesChordsViewer; if(v?.restorePosition) v.restorePosition({json}); else v?.goToPage({position.Page}); }})()",
			cancellationToken).ConfigureAwait(true);
	}

	public void Dispose()
	{
		this.Clear();
		this.Disconnect();
	}

	public void Clear()
	{
		this.ReleaseDocument();
		CoreWebView2? displayed = this.displayedCore;
		this.displayedCore = null;
		if (displayed is not null && this.view.Handler?.PlatformView is NativeWebView browser && browser.CoreWebView2 == displayed)
		{
			displayed.Navigate("about:blank");
		}
	}

	#endregion

	#region Internal Methods

	internal bool TryGetExternalLink(string url, [NotNullWhen(true)] out Uri? uri)
		=> Uri.TryCreate(url, UriKind.Absolute, out uri)
			&& uri.Scheme is "http" or "https"
			&& !StringComparer.Ordinal.Equals(this.pdfViewerUrl, url);

	internal void QueueBrowserWarmUp()
	{
		if (this.view.Handler?.PlatformView is NativeWebView { CoreWebView2: null } browser && !ReferenceEquals(this.queuedBrowser, browser)
			&& browser.DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () => _ = this.WarmUpBrowserAsync(browser)))
		{
			this.queuedBrowser = browser;
		}
	}

	#endregion

	#region Private Methods

	private async Task<CoreWebView2?> GetReadyCoreAsync(int expectedGeneration, CancellationToken cancellationToken)
	{
		cancellationToken.ThrowIfCancellationRequested();
		if (this.view.Handler?.PlatformView is not NativeWebView browser)
		{
			throw new InvalidOperationException("The sheet viewer is not available yet.");
		}

		try
		{
			if (browser.CoreWebView2 is null)
			{
				await this.EnsureBrowserAsync(browser).WaitAsync(cancellationToken).ConfigureAwait(true);
			}
		}
		catch (Exception error) when (error is COMException or InvalidOperationException && !this.IsCurrentBrowser(browser, expectedGeneration))
		{
			// WebView2 may close while a superseded load is awaiting initialization.
		}

		cancellationToken.ThrowIfCancellationRequested();
		return this.IsCurrentBrowser(browser, expectedGeneration)
			? browser.CoreWebView2 ?? throw new InvalidOperationException("WebView2 could not start the sheet viewer.")
			: null;
	}

	private bool IsCurrentBrowser(NativeWebView browser, int expectedGeneration)
		=> this.generation == expectedGeneration && ReferenceEquals(this.view.Handler?.PlatformView, browser);

	private Task EnsureBrowserAsync(NativeWebView browser)
	{
		if (!ReferenceEquals(this.startingBrowser, browser) || this.browserInitialization is null or { IsCompleted: true })
		{
			this.startingBrowser = browser;
			this.browserInitialization = browser.EnsureCoreWebView2Async().AsTask();
		}

		return this.browserInitialization;
	}

	private async Task WarmUpBrowserAsync(NativeWebView browser)
	{
		try
		{
			if (ReferenceEquals(this.view.Handler?.PlatformView, browser) && browser.CoreWebView2 is null)
			{
				await this.EnsureBrowserAsync(browser).ConfigureAwait(true);
			}
		}
		catch (Exception error) when (error is COMException or InvalidOperationException)
		{
			// The regular load can retry initialization and report a failure.
			System.Diagnostics.Debug.WriteLine(error);
		}
	}

	private void ShowHtml(CoreWebView2 browser, string html)
	{
		this.ApplyTheme();
		this.displayedCore = browser;

		// The rendered document is self-contained. Navigate through the initialized core so the
		// load stays in the caller's task and an obsolete load cannot navigate a detached view.
		SongBrowserProfile.Mark("WebView2 navigation requested");
		browser.NavigateToString(html);
	}

	private void ReleaseDocument()
	{
		this.generation++;
		this.content = null;
		this.pdfViewerUrl = null;
		foreach (IRandomAccessStream stream in this.responseStreams)
		{
			stream.Dispose();
		}

		this.responseStreams.Clear();
	}

	private void Disconnect()
	{
		this.core?.WebResourceRequested -= this.HandleResourceRequested;
		this.core = null;
	}

	private async Task<string?> EvaluateAsync(string script, CancellationToken cancellationToken)
	{
		cancellationToken.ThrowIfCancellationRequested();
		int version = this.generation;
		string result = await this.view.EvaluateJavaScriptAsync($"window.chordBookGeneration === {version} ? ({script}) : null").ConfigureAwait(true);
		cancellationToken.ThrowIfCancellationRequested();
		return version == this.generation ? result : null;
	}

	private void HandleResourceRequested(CoreWebView2 sender, CoreWebView2WebResourceRequestedEventArgs args)
	{
		Uri uri = new(args.Request.Uri);
		if (uri.AbsolutePath == "/viewer.html" || uri.AbsolutePath.StartsWith("/document/", StringComparison.Ordinal))
		{
			Stream? stream = null;
			string contentType = "application/pdf";
			try
			{
				if (args.Request.Method == "GET" && this.content is not null && this.responseStreams.Count < 2)
				{
					if (uri.AbsolutePath == "/viewer.html" && uri.Query == $"?generation={this.generation}" && this.viewerHtml is not null)
					{
						contentType = "text/html; charset=utf-8";
						string html = TextViewerBridge.Attach(
							this.viewerHtml, this.generation, this.startAtEnd, this.content.Position, this.content.InputBindings);
						stream = new MemoryStream(Encoding.UTF8.GetBytes(html));
					}
					else if (uri.AbsolutePath == $"/document/{this.generation}.pdf" && this.content.OpenPdf is not null)
					{
						stream = this.content.OpenPdf();
					}
				}

				if (stream is not null)
				{
					IRandomAccessStream nativeStream = stream.AsRandomAccessStream();
					this.responseStreams.Add(nativeStream);
					args.Response = sender.Environment.CreateWebResourceResponse(
						nativeStream,
						(int)HttpStatusCode.OK,
						"OK",
						$"Content-Type: {contentType}\r\nCache-Control: no-store\r\nContent-Length: {stream.Length}");
				}
				else
				{
					args.Response = sender.Environment.CreateWebResourceResponse(null, (int)HttpStatusCode.NotFound, "Not Found", string.Empty);
				}
			}
			catch (IOException)
			{
				stream?.Dispose();
				args.Response = sender.Environment.CreateWebResourceResponse(null, (int)HttpStatusCode.NotFound, "Not Found", string.Empty);
			}
			catch (UnauthorizedAccessException)
			{
				stream?.Dispose();
				args.Response = sender.Environment.CreateWebResourceResponse(null, (int)HttpStatusCode.Forbidden, "Forbidden", string.Empty);
			}
		}
		else
		{
			args.Response = sender.Environment.CreateWebResourceResponse(null, (int)HttpStatusCode.NotFound, "Not Found", string.Empty);
		}
	}

	#endregion
}
