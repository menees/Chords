#region Using Directives

using System.Globalization;
using Microsoft.Maui.Layouts;

#endregion

namespace Menees.Chords.Book.Maui;

/// <summary>Hosts a group of book or app options and returns to it after a child screen closes.</summary>
internal partial class OptionsGroupPage : ContentPage
{
	#region Private Data

	private const int ControlSpacing = 8;
	private const int SectionSpacing = 12;
	private readonly VerticalStackLayout body = new() { Spacing = ControlSpacing };
	private readonly Label status = new() { IsVisible = false };
	private readonly TaskCompletionSource completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
	private FlexLayout? actionRow;
	private bool busy;

	#endregion

	#region Constructors and Options

	internal OptionsGroupPage(string title, FluentIconButton? save = null)
	{
		const int PagePadding = 16;
		const int Width = 560;
		this.Title = title;
		FluentIconButton back = new() { Icon = "ArrowLeft", Description = "Back" };
		back.Clicked += async (_, _) => await this.RunActionAsync(() => this.LeaveAsync(CancellationToken.None)).ConfigureAwait(true);
		this.body.Children.Add(this.status);
		this.body.Padding = PagePadding;
		this.body.MaximumWidthRequest = Width;
		this.body.HorizontalOptions = LayoutOptions.Start;
		this.Content = ScreenLayout.Create(title, new ScrollView { Content = this.body }, back, save is null ? [] : [save]);
	}

	internal Task Completion => this.completion.Task;

	internal void AddSection(string heading) => this.AddHeading(heading, SemanticHeadingLevel.Level2, SectionSpacing);

	internal void AddSubsection(string heading) => this.AddHeading(heading, SemanticHeadingLevel.Level3, 0);

	internal void AddAbout()
	{
		const int MajorMinorBuild = 3;
		var assembly = typeof(App).Assembly;
		Version? version = ReflectionUtility.GetVersion(assembly);
		string? versionText = version is { Revision: 0 } ? version.ToString(MajorMinorBuild) : version?.ToString();
		DateTimeOffset? built = ReflectionUtility.GetBuildTime(assembly);

		this.AddSection("About");
		this.AddContent(new Label { Text = $"Menees ChordBook {versionText ?? "version unavailable"}" });
		this.AddContent(new Label
		{
			Text = built is { } time
				? "Built " + time.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture)
				: "Build time unavailable",
		});
		this.AddContent(new Label { Text = ReflectionUtility.GetCopyright(assembly) });
	}

	internal void AddAction(string label, Func<Task> action)
	{
		if (this.actionRow is null)
		{
			this.actionRow = new() { Wrap = FlexWrap.Wrap, AlignItems = FlexAlignItems.Start };
			this.body.Children.Add(this.actionRow);
		}

		Button button = new() { Text = label, Margin = new Thickness(0, 0, ControlSpacing, ControlSpacing) };
		button.Clicked += async (_, _) => await this.RunActionAsync(action).ConfigureAwait(true);
		this.actionRow.Children.Add(button);
	}

	internal void SetStatus(string text)
	{
		this.status.Text = text;
		this.status.IsVisible = text.Length > 0;
	}

	internal async Task PopAsync(CancellationToken cancellationToken)
	{
		cancellationToken.ThrowIfCancellationRequested();
		await this.Navigation.PopAsync().ConfigureAwait(true);
		this.completion.TrySetResult();
	}

	#endregion

	#region Navigation

	protected override bool OnBackButtonPressed()
	{
		_ = this.RunActionAsync(() => this.LeaveAsync(CancellationToken.None));
		return true;
	}

	protected virtual Task LeaveAsync(CancellationToken cancellationToken) => this.PopAsync(cancellationToken);

	protected void AddContent(View view)
	{
		this.actionRow = null;
		this.body.Children.Add(view);
	}

	protected async Task RunActionAsync(Func<Task> operation, CancellationToken cancellationToken = default)
	{
		if (!this.busy && !cancellationToken.IsCancellationRequested)
		{
			this.busy = true;
			this.body.IsEnabled = false;
			this.SetStatus(string.Empty);
			try
			{
				await operation().ConfigureAwait(true);
			}
#pragma warning disable CA1031 // This is the final UI event boundary for the option and its dialogs.
			catch (Exception exception)
			{
				this.SetStatus(exception.Message);
			}
#pragma warning restore CA1031
			finally
			{
				this.body.IsEnabled = true;
				this.busy = false;
			}
		}
	}

	private void AddHeading(string heading, SemanticHeadingLevel level, int topSpacing)
	{
		const int SectionFontSize = 16;
		const int SubsectionFontSize = 13;
		Label label = new()
		{
			Text = heading,
			FontAttributes = FontAttributes.Bold,
			FontSize = level == SemanticHeadingLevel.Level2 ? SectionFontSize : SubsectionFontSize,
			Margin = new Thickness(0, topSpacing, 0, 0),
		};
		SemanticProperties.SetHeadingLevel(label, level);
		this.AddContent(label);
	}

	#endregion
}
