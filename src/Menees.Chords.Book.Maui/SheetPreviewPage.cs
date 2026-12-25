#region Using Directives

using Menees.Chords.Book.Application;
using Menees.Chords.Book.Maui.Platforms.Windows;

#endregion

namespace Menees.Chords.Book.Maui;

internal sealed partial class SheetPreviewPage : ContentPage
{
	#region Private Data

	private const int PaddingSize = 8;
	private const int HeadingSize = 22;
	private readonly WebView view = new();
	private readonly Label status = new() { Text = "Opening sheet…", Margin = PaddingSize };
	private readonly WindowsDocumentViewer viewer;
	private CancellationTokenSource? opening;
	private bool closing;

	#endregion

	#region Constructors

	public SheetPreviewPage(BookSession session, Guid songId, Guid fileId, string name)
	{
		this.Title = "Preview Sheet";
		this.viewer = new(this.view);
		ScreenHeader header = new() { Padding = PaddingSize };
		header.Actions.Add(new Label { Text = name, FontSize = HeadingSize, VerticalOptions = LayoutOptions.Center });
		header.BackRequested += this.HandleClose;
		Grid layout = new() { RowDefinitions = [new(GridLength.Auto), new(GridLength.Star)] };
		layout.Add(header);
		layout.Add(this.view, row: 1);
		layout.Add(this.status, row: 1);
		this.Content = layout;
		this.view.Navigated += (_, args) =>
		{
			if (args.Result == WebNavigationResult.Success)
			{
				this.viewer.ApplyTheme();
				this.status.IsVisible = false;
			}
			else if (args.Result == WebNavigationResult.Failure && this.status.IsVisible)
			{
				this.status.Text = "The sheet could not be displayed.";
			}
		};
		this.view.Navigating += async (_, args) =>
		{
			if (this.viewer.TryGetExternalLink(args.Url, out Uri? link))
			{
				args.Cancel = true;
				await this.RunAsync(async () => { _ = await Launcher.Default.TryOpenAsync(link).ConfigureAwait(true); }).ConfigureAwait(true);
			}
		};
		this.Loaded += async (_, _) => await this.RunAsync(async () =>
		{
			using CancellationTokenSource source = new();
			this.opening = source;
			try
			{
				SongPresentation presentation = await session.GetPresentationAsync(songId, sheetOverride: fileId, cancellationToken: source.Token)
					.ConfigureAwait(true);
				if (presentation.PdfPath is string path)
				{
					await this.viewer.LoadAsync(new DocumentViewerContent(null, () => File.OpenRead(path)), 1, false, source.Token).ConfigureAwait(true);
				}
				else
				{
					await this.viewer.LoadReadOnlyHtmlAsync(presentation.Html ?? string.Empty, source.Token).ConfigureAwait(true);
				}
			}
			finally
			{
				this.opening = null;
			}
		}).ConfigureAwait(true);
		this.Unloaded += (_, _) =>
		{
			this.opening?.Cancel();
			this.viewer.Dispose();
		};
	}

	#endregion

	#region Protected Methods

	protected override bool OnBackButtonPressed()
	{
		this.HandleClose(this, EventArgs.Empty);
		return true;
	}

	#endregion

	#region Private Methods

	private async void HandleClose(object? sender, EventArgs e)
	{
		if (!this.closing)
		{
			this.closing = true;
			await this.Navigation.PopAsync().ConfigureAwait(true);
		}
	}

	private async Task RunAsync(Func<Task> operation)
	{
		try
		{
			await operation().ConfigureAwait(true);
		}
#pragma warning disable CA1031 // Report preview errors while keeping Back available.
		catch (Exception error)
		{
			if (!this.closing)
			{
				this.status.Text = error.Message;
				this.status.IsVisible = true;
			}
		}
#pragma warning restore CA1031
	}

	#endregion
}
