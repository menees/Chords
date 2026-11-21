namespace Menees.Chords.Parsers;

#region Using Directives

using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Linq;
using System.Text;
using System.Xml.Linq;

#endregion

/// <summary>
/// Parses text to create <see cref="Section"/>s for a new <see cref="Document"/>.
/// </summary>
public sealed class DocumentParser
{
	#region Public Constants

	/// <summary>
	/// Gets the default number of spaces to use when expanding a tab character.
	/// </summary>
	public const int DefaultTabWidth = 4;

	#endregion

	#region Private Data Members

	private readonly Func<LineContext, Entry?>[] lineParsers;
	private readonly Func<GroupContext, IReadOnlyList<Entry>>[] groupers;
	private readonly Func<StructuredContext, IReadOnlyList<Entry>?>[] structuredParsers;
	private readonly bool parseTablature;

	#endregion

	#region Constructors

	/// <summary>
	/// Creates a new instance with the specified options.
	/// </summary>
	/// <param name="lineParsers">An ordered array of line parsers to use. This allows you to customize the parsing
	/// for known input scenarios. For example, you can use a subset of ChordPro-compatible parsers if you know you're
	/// only reading ChordPro input, or you can omit <see cref="HeaderLine.TryParse"/> if you're not using
	/// "Ultimate Guitar"-style headers lines.
	/// <para/>
	/// If this parameter is null, then a default set of line parsers is used that tries to handle everything in a reasonable
	/// precendence order.</param>
	/// <param name="groupers">An ordered array of grouping logic to use. This allows you to customize the way
	/// entries are grouped together (e.g., into <see cref="Section"/> and <see cref="ChordLyricPair"/>) entries.
	/// <para />
	/// If this is null, then a default set of groupers is used.</param>
	/// <param name="tabWidth">An optional tab width to use if tabs need to be converted to spaces. Pass null to
	/// skip converting tabs to spaces.</param>
	/// <param name="structuredParsers">An ordered collection of parsers for structured document representations.
	/// If this is null, then <see cref="DefaultStructuredParsers"/> is used. Pass an empty collection to disable
	/// structured document parsing.</param>
	public DocumentParser(
		IEnumerable<Func<LineContext, Entry?>>? lineParsers = null,
		IEnumerable<Func<GroupContext, IReadOnlyList<Entry>>>? groupers = null,
		int? tabWidth = DefaultTabWidth,
		IEnumerable<Func<StructuredContext, IReadOnlyList<Entry>?>>? structuredParsers = null)
	{
		this.lineParsers = lineParsers != null ? [.. lineParsers] : DefaultLineParsers;
		this.groupers = groupers != null ? [.. groupers] : DefaultGroupers;
		this.structuredParsers = structuredParsers != null ? [.. structuredParsers] : DefaultStructuredParsers;
		this.TabWidth = tabWidth;

		this.TryChordDefinitions = this.lineParsers.Contains(ChordDefinitions.TryParse);
		this.TryParseComment = this.lineParsers.Contains(Comment.TryParse);
		this.parseTablature = this.lineParsers.Contains(TablatureLine.TryParse);
	}

	#endregion

	#region Public Properties

	/// <summary>
	/// Gets a collection of line parsers to use when processing input that's known to be in ChordPro format.
	/// </summary>
	public static IEnumerable<Func<LineContext, Entry?>> ChordProLineParsers { get; }
		= [
			ChordProDelegateLine.TryParse,
			ChordProRemarkLine.TryParse,
			ChordProDirectiveLine.TryParse,
			ChordProGridLine.TryParse,
			ChordProLyricLine.TryParse,
			TablatureLine.TryParse,
			LyricLine.Parse,
		];

	/// <summary>
	/// Gets the default collection of line parsers.
	/// </summary>
	/// <remarks>
	/// These are designed to process input that's in human-friendly formats like
	/// "chords over text" or "Ultimate Guitar" format, but they can also process
	/// ChordPro format.
	/// </remarks>
	public static Func<LineContext, Entry?>[] DefaultLineParsers { get; } =
		[
			/* Add line parsers in order from most specific syntax to least specific syntax. */
			ChordProDelegateLine.TryParse,
			UriLine.TryParse,
			HeaderLine.TryParse,
			ChordProRemarkLine.TryParse, // This will parse #-prefixed lines before Comment.TryParse gets them.
			Comment.TryParse,
			ChordDefinitions.TryParse,
			ChordProDirectiveLine.TryParse,
			ChordProGridLine.TryParse,
			ChordProLyricLine.TryParse,
			TablatureLine.TryParse,
			ChordLine.TryParse,
			MetadataEntry.TryParse,
			TitleLine.TryParse,
			LyricLine.Parse,
		];

	/// <summary>
	/// Gets the default collection of <see cref="Entry"/> groupers.
	/// </summary>
	/// <remarks>
	/// These are used to group <see cref="Entry"/>s into <see cref="Section"/>s
	/// or other <see cref="IEntryContainer"/>s (e.g.., <see cref="ChordLyricPair"/>s)
	/// after the line parsers (e.g., <see cref="DefaultLineParsers"/> or <see cref="ChordProLineParsers"/>)
	/// convert the lines into <see cref="Entry"/>s.
	/// </remarks>
	public static Func<GroupContext, IReadOnlyList<Entry>>[] DefaultGroupers { get; }
		=
		[
			Parsers.GroupEntries.ByChordLinePair,
			Parsers.GroupEntries.ByChordProEnvironment,
			Parsers.GroupEntries.ByHeaderLine,
			Parsers.GroupEntries.ByBlankLine,
		];

	/// <summary>
	/// Gets an empty collection of groupers to use when processing input where grouping isn't desired.
	/// </summary>
	public static IEnumerable<Func<GroupContext, IReadOnlyList<Entry>>> Ungrouped { get; }
		= [];

	/// <summary>
	/// Gets the default collection of parsers for structured document representations.
	/// </summary>
	public static Func<StructuredContext, IReadOnlyList<Entry>?>[] DefaultStructuredParsers { get; }
		= [OpenSongParser.TryParse];

	/// <summary>
	/// Gets an empty collection that disables parsing structured document representations.
	/// </summary>
	public static IEnumerable<Func<StructuredContext, IReadOnlyList<Entry>?>> Unstructured { get; }
		= [];

	#endregion

	#region Internal Properties

	internal int? TabWidth { get; }

	internal bool TryChordDefinitions { get; }

	internal bool TryParseComment { get; }

	internal bool HasStructuredParsers => this.structuredParsers.Length > 0;

	#endregion

	#region Public Methods

	/// <summary>
	/// Converts tabs to spaces in the specified <paramref name="text"/>.
	/// </summary>
	/// <param name="text">The text to expand tabs in.</param>
	/// <param name="tabWidth">The number of spaces for a single tab character. If width is 0, then tabs are removed.</param>
	/// <returns><paramref name="text"/> with tabs expanded as spaces.</returns>
	/// <exception cref="ArgumentOutOfRangeException">Tab width is negative</exception>
	[return: NotNullIfNotNull(nameof(text))]
	public static string? ConvertTabsToSpaces(string? text, int tabWidth)
	{
		if (tabWidth < 0)
		{
			throw new ArgumentOutOfRangeException(nameof(tabWidth), "Tab width must be non-negative.");
		}

		string? result = text;

		if (text != null && text.Contains('\t'))
		{
			StringBuilder sb = new(text.Length);
			foreach (char ch in text)
			{
				if (ch != '\t')
				{
					sb.Append(ch);
				}
				else if (tabWidth > 0)
				{
					// A tab should expand to at least one character.
					sb.Append(' ');

					// And it may expand up to TabWidth characters.
					while (sb.Length % tabWidth != 0)
					{
						sb.Append(' ');
					}
				}
			}

			result = sb.ToString();
		}

		return result;
	}

	#endregion

	#region Internal Methods

	internal IReadOnlyList<Entry> Parse(TextReader reader)
	{
		IReadOnlyList<Entry> lineEntries = this.ParseLines(reader);
		IReadOnlyList<Entry> result = this.GroupEntries(lineEntries);
		return result;
	}

	internal IReadOnlyList<Entry>? Parse(XDocument document)
	{
		StructuredContext<XDocument> context = new(this, document);
		IReadOnlyList<Entry>? result = null;
		foreach (Func<StructuredContext, IReadOnlyList<Entry>?> tryParse in this.structuredParsers)
		{
			result = tryParse(context);
			if (result != null)
			{
				break;
			}
		}

		return result;
	}

	internal IReadOnlyList<Entry> GroupEntries(IReadOnlyList<Entry> entries)
	{
		IReadOnlyList<Entry> result = entries;

		GroupContext groupContext = new(this);
		foreach (Func<GroupContext, IReadOnlyList<Entry>> grouper in this.groupers)
		{
			groupContext.Entries = result;
			result = grouper(groupContext);
		}

		return result;
	}

	#endregion

	#region Private Methods

	private List<Entry> ParseLines(TextReader reader)
	{
		List<Entry> result = [];
		LineContext context = new(this);

		string? rawLineText;
		while ((rawLineText = reader.ReadLine()) != null)
		{
			bool inTab = this.parseTablature && context.State.ContainsKey(ChordProDirectiveLine.TabStateKey);
			string convertedLineText = this.TabWidth == null || inTab ? rawLineText : ConvertTabsToSpaces(rawLineText, this.TabWidth.Value);
			context.SetLine(convertedLineText);

			if (inTab && TablatureLine.TryParseEnvironment(context) is TablatureLine tablature)
			{
				result.Add(tablature);
			}
			else if (string.IsNullOrWhiteSpace(context.LineText))
			{
				Entry blank = context.State.TryGetValue(ChordProDirectiveLine.DelegateStateKey, out object? delegateState)
					&& delegateState is string
						? new ChordProDelegateLine(context.LineText)
						: BlankLine.Instance;
				result.Add(blank);
			}
			else
			{
				bool parsed = false;
				foreach (Func<LineContext, Entry?> tryParse in this.lineParsers)
				{
					Entry? entry = tryParse(context);
					if (entry != null)
					{
						parsed = true;
						result.Add(entry);
						break;
					}
				}

				if (!parsed)
				{
					// We should only get here if TextLine.Parse wasn't used (since it accepts everything).
					throw new FormatException($"Line {context.LineNumber} could not be parsed: {context.LineText}");
				}
			}
		}

		return result;
	}

	#endregion
}
