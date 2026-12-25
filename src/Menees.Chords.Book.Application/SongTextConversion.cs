#region Using Directives

using System.Threading;
using Menees.Chords.Db;
using Menees.Chords.Formatters;
using Menees.Chords.Transformers;

#endregion

namespace Menees.Chords.Book.Application;

/// <summary>Explicit conversion of an editor buffer using the shared musical transformers.</summary>
public static class SongTextConversion
{
	#region Public Methods

	public static string Convert(string source, SourceFormat target, CancellationToken cancellationToken = default)
		=> Convert(source, target, null, cancellationToken);

	public static string Convert(string source, SourceFormat target, bool? preferLongNames, CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(source);
		if (target is not (SourceFormat.ChordPro or SourceFormat.ChordOverText))
		{
			throw new ArgumentException("Choose ChordPro or chords over text.", nameof(target));
		}

		cancellationToken.ThrowIfCancellationRequested();
		string result = source;
		if (!string.IsNullOrWhiteSpace(source))
		{
			Document document = Document.Parse(source);
			cancellationToken.ThrowIfCancellationRequested();
			DocumentTransformer transformer = target == SourceFormat.ChordPro
				? new ChordProTransformer(document, preferLongNames)
				: new ChordOverLyricTransformer(document);
			result = new TextFormatter(transformer.Transform().Document).ToString();
			cancellationToken.ThrowIfCancellationRequested();
		}

		return result;
	}

	/// <summary>Projects the editor buffer to plain lyrics with a single blank line between stanzas.</summary>
	public static string ExtractLyrics(string source, CancellationToken cancellationToken = default)
		=> ExtractLyrics(source, null, null, cancellationToken);

	/// <summary>Projects the editor buffer to plain lyrics headed by the supplied title and artists.</summary>
	public static string ExtractLyrics(string source, string? title, string? artists, CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(source);
		cancellationToken.ThrowIfCancellationRequested();
		string lyrics = string.Empty;
		if (!string.IsNullOrWhiteSpace(source))
		{
			ChordOverLyricTransformer transformer = new(Document.Parse(source));
			transformer.Flatten();

			// Keep source metadata and grid notation from becoming lyric lines during conversion.
			transformer.SetEntries([.. transformer.Document.Entries.Where(entry => entry is ChordProLyricLine or LyricLine or ChordLine or BlankLine)]);
			IReadOnlyList<Entry> entries = transformer.Transform().Document.Entries;
			cancellationToken.ThrowIfCancellationRequested();
			List<string> lines = [];
			if (!string.IsNullOrWhiteSpace(title))
			{
				lines.Add(title.Trim());
			}

			if (!string.IsNullOrWhiteSpace(artists))
			{
				lines.Add(artists.Trim());
			}

			int headingLines = lines.Count;
			bool blankPending = headingLines > 0;
			foreach (Entry entry in entries)
			{
				if (entry is LyricLine lyric)
				{
					if (blankPending)
					{
						lines.Add(string.Empty);
					}

					lines.Add(lyric.Text.Trim());
					blankPending = false;
				}
				else if (entry is BlankLine && lines.Count > 0)
				{
					blankPending = true;
				}
			}

			if (lines.Count > headingLines)
			{
				lyrics = string.Join(Environment.NewLine, lines);
			}
		}

		return lyrics;
	}

	#endregion
}
