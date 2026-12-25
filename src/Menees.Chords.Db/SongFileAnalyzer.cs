#region Using Directives

using System.IO;
using System.Security.Cryptography;
using System.Text;
using Menees.Chords.Parsers;

#endregion

namespace Menees.Chords.Db;

/// <summary>Detects supported song formats, encodings, and metadata while preserving source bytes.</summary>
public static class SongFileAnalyzer
{
	#region Public Data

	/// <summary>Gets the current persisted metadata-analysis version.</summary>
	public const int CurrentAnalysisVersion = 4;

	#endregion

	#region Private Data

	private static readonly UTF8Encoding StrictUtf8 = new(false, true);
	private static readonly byte[] Utf32BigEndianPreamble = [0x00, 0x00, 0xFE, 0xFF];
	private static readonly byte[] Utf32LittleEndianPreamble = [0xFF, 0xFE, 0x00, 0x00];
	private static readonly byte[] Utf8Preamble = [0xEF, 0xBB, 0xBF];
	private static readonly byte[] Utf16BigEndianPreamble = [0xFE, 0xFF];
	private static readonly byte[] Utf16LittleEndianPreamble = [0xFF, 0xFE];

	#endregion

	#region Public API

	/// <summary>Computes a lowercase SHA-256 content hash.</summary>
	public static string Hash(ReadOnlySpan<byte> content)
		=> Convert.ToHexString(SHA256.HashData(content)).ToLowerInvariant();

	/// <summary>Analyzes a complete source file held in memory.</summary>
	public static SongFileAnalysis Analyze(ReadOnlyMemory<byte> content, string sourceName)
		=> Analyze(content, sourceName, out _);

	#endregion

	#region Internal Methods

	/// <summary>Analyzes a source and reports whether it contains ChordPro syntax for naming newly authored sheets.</summary>
	internal static SongFileAnalysis Analyze(ReadOnlyMemory<byte> content, string sourceName, out bool hasChordProSyntax)
	{
		ArgumentException.ThrowIfNullOrWhiteSpace(sourceName);
		hasChordProSyntax = false;
		SongFileAnalysis result;
		if (content.Span.StartsWith("%PDF-"u8))
		{
			result = new()
			{
				MediaKind = MediaKind.Pdf,
				SourceFormat = SourceFormat.Unknown,
				Title = GetFallbackTitle(sourceName),
			};
		}
		else
		{
			(Encoding encoding, ByteOrderMarkKind bom) = DetectEncoding(content.Span);
			int preambleLength = GetPreambleLength(bom);
			string text = encoding.GetString(content.Span[preambleLength..]);
			ValidateTextCharacters(text);
			using StringReader reader = new(text);
			Document document = Document.Load(reader);
			bool openSong = OpenSongParser.LooksLikeOpenSong(text);
			List<MetadataEntry> entries = [.. GetMetadata(document)];
			SortedDictionary<string, IReadOnlyList<SourceMetadataValue>> metadata = [with(StringComparer.Ordinal)];
			foreach (IGrouping<string, MetadataEntry> group in entries
				.Where(entry => !entry.Name.Equals("capo", StringComparison.OrdinalIgnoreCase) || SongMetadata.TryParseCapo(entry.Argument, out _))
				.GroupBy(entry => entry.Name, StringComparer.OrdinalIgnoreCase))
			{
				metadata[group.Key.ToLowerInvariant()] =
				[
					.. group.Select(entry => new SourceMetadataValue { Value = entry.Argument, SourceName = entry.Name }),
				];
			}

			string title = entries.FirstOrDefault(entry => entry.Name is "title" or "t")?.Argument
				?? GetFallbackTitle(sourceName);
			IReadOnlyList<string> artists =
			[
				.. entries
					.Where(entry => entry.Name is "artist" or "author")
					.Select(entry => entry.Argument)
					.Where(value => !string.IsNullOrWhiteSpace(value))
					.Distinct(StringComparer.OrdinalIgnoreCase),
			];
			result = new()
			{
				MediaKind = MediaKind.Text,
				SourceFormat = openSong ? SourceFormat.OpenSongXml : DetectTextFormat(document, out hasChordProSyntax),
				TextEncoding = encoding.WebName,
				ByteOrderMark = bom,
				Title = title,
				Artists = artists,
				Metadata = metadata,
			};
		}

		return result;
	}

	/// <summary>Rejects binary controls in a bounded prefix without rejecting a partial final Unicode character.</summary>
	internal static void ValidateTextPrefix(ReadOnlySpan<byte> content)
	{
		(Encoding encoding, ByteOrderMarkKind bom) = DetectEncoding(content, finalBlock: false);
		Span<char> text = stackalloc char[content.Length];
		int count = encoding.GetDecoder().GetChars(content[GetPreambleLength(bom)..], text, flush: false);
		ValidateTextCharacters(text[..count]);
	}

	/// <summary>Reads the first valid capo directive from the parsed source without reloading the sheet.</summary>
	internal static int? GetSourceCapo(Document document)
	{
		int? result = null;
		foreach (MetadataEntry metadata in GetMetadata(document))
		{
			if (metadata.Name.Equals("capo", StringComparison.OrdinalIgnoreCase) && SongMetadata.TryParseCapo(metadata.Argument, out int fret))
			{
				result = fret;
				break;
			}
		}

		return result;
	}

	#endregion

	#region Private Methods

	private static (Encoding Encoding, ByteOrderMarkKind Bom) DetectEncoding(ReadOnlySpan<byte> content, bool finalBlock = true)
	{
		(Encoding Encoding, ByteOrderMarkKind Bom) result;
		if (content.StartsWith(Utf32BigEndianPreamble))
		{
			result = (new UTF32Encoding(bigEndian: true, byteOrderMark: true, throwOnInvalidCharacters: true), ByteOrderMarkKind.Utf32BigEndian);
		}
		else if (content.StartsWith(Utf32LittleEndianPreamble))
		{
			result = (new UTF32Encoding(bigEndian: false, byteOrderMark: true, throwOnInvalidCharacters: true), ByteOrderMarkKind.Utf32LittleEndian);
		}
		else if (content.StartsWith(Utf8Preamble))
		{
			result = (new UTF8Encoding(encoderShouldEmitUTF8Identifier: true, throwOnInvalidBytes: true), ByteOrderMarkKind.Utf8);
		}
		else if (content.StartsWith(Utf16BigEndianPreamble))
		{
			result = (new UnicodeEncoding(bigEndian: true, byteOrderMark: true, throwOnInvalidBytes: true), ByteOrderMarkKind.Utf16BigEndian);
		}
		else if (content.StartsWith(Utf16LittleEndianPreamble))
		{
			result = (new UnicodeEncoding(bigEndian: false, byteOrderMark: true, throwOnInvalidBytes: true), ByteOrderMarkKind.Utf16LittleEndian);
		}
		else
		{
			try
			{
				_ = StrictUtf8.GetDecoder().GetCharCount(content, flush: finalBlock);
				result = (StrictUtf8, ByteOrderMarkKind.None);
			}
			catch (DecoderFallbackException)
			{
				result = (Encoding.Latin1, ByteOrderMarkKind.None);
			}
		}

		return result;
	}

	private static void ValidateTextCharacters(ReadOnlySpan<char> text)
	{
		for (int index = 0; index < text.Length; index++)
		{
			char character = text[index];

			// Preserve C1 characters from legacy text or already-garbled punctuation so users can edit them.
			if (character <= '\u007f'
				&& char.IsControl(character) && character is not ('\t' or '\r' or '\n' or '\f'))
			{
				// Locate the problem only on failure; ordinary validation does not track line/column state.
				int line = 1, column = 1;
				for (int previous = 0; previous < index; previous++)
				{
					char value = text[previous];
					if (value is '\r' or '\n')
					{
						if (value == '\r' || previous == 0 || text[previous - 1] != '\r')
						{
							line++;
						}

						column = 1;
					}
					else
					{
						column++;
					}
				}

				throw new BookStoreValidationException($"The source contains binary control characters. Found U+{(int)character:X4}"
					+ $" at line {line}, column {column}. Correct the text encoding or remove the unintended character.");
			}
		}
	}

	private static SourceFormat DetectTextFormat(IEntryContainer container, out bool hasChordProSyntax)
	{
		hasChordProSyntax = false;
		bool chordPro = false;
		bool chordOverText = false;
		foreach (Entry entry in container.Entries)
		{
			chordPro |= entry is ChordProDirectiveLine or ChordProLyricLine;
			chordOverText |= entry is ChordLine or ChordLyricPair;

			// Remarks and standalone grids qualify for a ChordPro filename without changing the detected format of the lyrics.
			hasChordProSyntax |= entry is ChordProRemarkLine or ChordProGridLine;
			if (entry is IEntryContainer child && entry is not ChordLyricPair)
			{
				SourceFormat format = DetectTextFormat(child, out bool childHasChordProSyntax);
				hasChordProSyntax |= childHasChordProSyntax;
				chordPro |= format is SourceFormat.ChordPro or SourceFormat.Mixed;
				chordOverText |= format is SourceFormat.ChordOverText or SourceFormat.Mixed;
			}

			if (chordPro && chordOverText)
			{
				break;
			}
		}

		hasChordProSyntax |= chordPro;
		return (chordPro, chordOverText) switch
		{
			(true, true) => SourceFormat.Mixed,
			(true, false) => SourceFormat.ChordPro,
			(false, true) => SourceFormat.ChordOverText,
			_ => SourceFormat.Unknown,
		};
	}

	private static string GetFallbackTitle(string sourceName)
	{
		string fileName = Path.GetFileName(sourceName);
		string result = Path.HasExtension(fileName) ? Path.GetFileNameWithoutExtension(fileName) : fileName;
		return string.IsNullOrWhiteSpace(result) ? "Untitled" : result;
	}

	private static int GetPreambleLength(ByteOrderMarkKind bom) => bom switch
	{
		ByteOrderMarkKind.Utf8 => Utf8Preamble.Length,
		ByteOrderMarkKind.Utf16LittleEndian => Utf16LittleEndianPreamble.Length,
		ByteOrderMarkKind.Utf16BigEndian => Utf16BigEndianPreamble.Length,
		ByteOrderMarkKind.Utf32LittleEndian => Utf32LittleEndianPreamble.Length,
		ByteOrderMarkKind.Utf32BigEndian => Utf32BigEndianPreamble.Length,
		_ => 0,
	};

	private static IEnumerable<MetadataEntry> GetMetadata(IEntryContainer container)
	{
		foreach (Entry entry in container.Entries)
		{
			if (entry is MetadataEntry metadata)
			{
				yield return metadata;
			}
			else if (entry is TitleLine title)
			{
				foreach (MetadataEntry item in title.Metadata)
				{
					yield return item;
				}
			}
			else if (entry is ChordProDirectiveLine directive && MetadataEntry.TryParse(directive) is MetadataEntry parsed)
			{
				yield return parsed;
			}

			if (entry is IEntryContainer child)
			{
				foreach (MetadataEntry descendant in GetMetadata(child))
				{
					yield return descendant;
				}
			}
		}
	}

	#endregion
}
