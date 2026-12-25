#region Using Directives

using System.Buffers;
using System.Globalization;
using System.IO;
using System.Text;

#endregion

namespace Menees.Chords.Db;

/// <summary>Creates and validates flat, cross-platform managed asset filenames.</summary>
public static class PortableManagedFileName
{
	#region Private Data

	/// <summary>The maximum filename length measured in UTF-16 code units.</summary>
	public const int MaxUtf16Length = 200;

	/// <summary>The maximum filename length measured in UTF-8 bytes.</summary>
	public const int MaxUtf8Length = 240;

	private const int GuidTextLength = 36;
	private const int BracketedGuidTextLength = 37;
	private const int HighestNumberedDevice = 9;
	private static readonly SearchValues<char> InvalidCharacters = SearchValues.Create("<>:\"/\\|?*");
	private static readonly SearchValues<char> HexDigits = SearchValues.Create("0123456789abcdefABCDEF");
	private static readonly HashSet<string> ReservedBaseNames = CreateReservedBaseNames();
	private static readonly string[] ReservedCloudSuffixes =
		["desktop.ini", "thumbs.db", ".ds_store", ".dropbox", ".dropbox.attr", ".tmp", ".nosync", ".icloud"];

	#endregion

	#region Public API

	/// <summary>Gets the comparer used for portable filename uniqueness.</summary>
	public static StringComparer Comparer { get; } = StringComparer.OrdinalIgnoreCase;

	/// <summary>Creates a normalized filename containing a permanent song-file GUID suffix.</summary>
	public static string Create(string description, Guid songFileId, string? extension)
		=> CreateCore(description, songFileId, extension, string.Empty);

	/// <summary>Gets a sheet caption without its managed identity or legacy sync token.</summary>
	public static string GetDisplayName(string filename, Guid songFileId)
		=> WithoutLegacySyncToken(filename, songFileId).Replace($" [{songFileId:D}]", string.Empty, StringComparison.OrdinalIgnoreCase);

	/// <summary>Uses the proposed name if free, or finds the first free numbered name for the sheet.</summary>
	public static string ChooseAvailable(string filename, Guid songFileId, Func<string, bool> isOccupied)
	{
		ArgumentNullException.ThrowIfNull(isOccupied);
		string result = filename;
		if (isOccupied(result))
		{
			string extension = Path.GetExtension(filename);
			string caption = Path.GetFileNameWithoutExtension(filename).Replace($" [{songFileId:D}]", string.Empty, StringComparison.OrdinalIgnoreCase);
			for (int slot = 2; isOccupied(result); slot = checked(slot + 1))
			{
				result = CreateCore(caption, songFileId, extension, " (" + slot.ToString(CultureInfo.InvariantCulture) + ")");
			}
		}

		return result;
	}

	/// <summary>Returns all violations of the portable managed-filename rules.</summary>
	public static IReadOnlyList<string> Validate(string relativePath)
	{
		List<string> errors = [];
		if (string.IsNullOrWhiteSpace(relativePath))
		{
			errors.Add("A managed filename is required.");
		}
		else
		{
			if (Path.IsPathRooted(relativePath) || relativePath.Contains('/') || relativePath.Contains('\\')
				|| relativePath is "." or "..")
			{
				errors.Add("A managed path must be exactly one unrooted top-level filename.");
			}

			if (!relativePath.IsNormalized(NormalizationForm.FormC))
			{
				errors.Add("A managed filename must use Unicode normalization form C.");
			}

			if (relativePath.AsSpan().IndexOfAny(InvalidCharacters) >= 0 || relativePath.Any(char.IsControl))
			{
				errors.Add("A managed filename contains a non-portable character.");
			}

			if (relativePath.StartsWith(' ') || relativePath.EndsWith(' ') || relativePath.EndsWith('.'))
			{
				errors.Add("A managed filename cannot start with a space or end with a space or period.");
			}

			string baseName = relativePath;
			int period = baseName.IndexOf('.');
			if (period >= 0)
			{
				baseName = baseName[..period];
			}

			if (ReservedBaseNames.Contains(baseName.TrimEnd(' ', '.')))
			{
				errors.Add("A managed filename cannot use a reserved Windows basename.");
			}

			if (HasReservedCloudName(relativePath))
			{
				errors.Add("A managed filename uses a reserved cloud name.");
			}

			if (relativePath.Length > MaxUtf16Length)
			{
				errors.Add($"A managed filename cannot exceed {MaxUtf16Length} UTF-16 code units.");
			}

			if (Encoding.UTF8.GetByteCount(relativePath) > MaxUtf8Length)
			{
				errors.Add($"A managed filename cannot exceed {MaxUtf8Length} UTF-8 bytes.");
			}
		}

		return errors;
	}

	/// <summary>Removes the old cloud version token from a managed filename with the expected sheet ID.</summary>
	public static string WithoutLegacySyncToken(string filename, Guid songFileId)
	{
		string stem = Path.GetFileNameWithoutExtension(filename);
		string suffix = $" [{songFileId:D}]";
		string result = filename;
		if (stem.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
		{
			ReadOnlySpan<char> caption = stem.AsSpan(0, stem.Length - suffix.Length);
			int space = caption.LastIndexOf(' ');
			const int ShortTokenLength = 16, LongTokenLength = 32;
			if (space > 0 && caption[(space + 1)..] is var token && token.Length is ShortTokenLength or LongTokenLength
				&& token.IndexOfAnyExcept(HexDigits) < 0)
			{
				result = string.Concat(caption[..space], suffix, Path.GetExtension(filename));
			}
		}

		return result;
	}

	/// <summary>Extracts a recognizable song-file GUID suffix from a filename.</summary>
	public static bool TryGetSongFileId(string filename, out Guid songFileId)
	{
		songFileId = Guid.Empty;
		int closeBracket = filename.LastIndexOf(']');
		int openBracket = closeBracket >= 0 ? filename.LastIndexOf('[', closeBracket) : -1;
		bool result = openBracket >= 0
			&& closeBracket - openBracket == BracketedGuidTextLength
			&& Guid.TryParseExact(filename.AsSpan(openBracket + 1, GuidTextLength), "D", out songFileId);
		return result;
	}

	#endregion

	#region Private Methods

	private static string CreateCore(string description, Guid songFileId, string? extension, string slot)
	{
		if (songFileId == Guid.Empty)
		{
			throw new ArgumentException("A non-empty song-file ID is required.", nameof(songFileId));
		}

		string safeExtension = NormalizeExtension(extension);
		string prefix = Sanitize(description);
		string suffix = $"{slot} [{songFileId:D}]{safeExtension}";
		if (suffix.Length > MaxUtf16Length || Encoding.UTF8.GetByteCount(suffix) > MaxUtf8Length)
		{
			throw new ArgumentException("The extension is too long for a portable managed filename.", nameof(extension));
		}

		int utf16Available = MaxUtf16Length - suffix.Length;
		int utf8Available = MaxUtf8Length - Encoding.UTF8.GetByteCount(suffix);
		prefix = TruncateAtTextElement(prefix, utf16Available, utf8Available).TrimEnd(' ', '.');
		if (prefix.Length == 0)
		{
			prefix = "Song";
		}

		string result = (prefix + suffix).Normalize(NormalizationForm.FormC);
		IReadOnlyList<string> errors = Validate(result);
		if (errors.Count != 0)
		{
			throw new ArgumentException(string.Join(" ", errors), nameof(description));
		}

		return result;
	}

	private static string Sanitize(string description)
	{
		StringBuilder result = new(description.Length);
		foreach (char character in description.Normalize(NormalizationForm.FormC))
		{
			result.Append(char.IsControl(character) || InvalidCharacters.Contains(character) ? '_' : character);
		}

		string prefix = result.ToString().Trim().TrimEnd('.').TrimStart('.');
		prefix = prefix.Replace("_vti_", "_vti-", StringComparison.OrdinalIgnoreCase);
		if (prefix.StartsWith("~$", StringComparison.Ordinal))
		{
			prefix = "_" + prefix[1..];
		}

		// The permanent GUID usually avoids device names, except before the first period.
		int period = prefix.IndexOf('.');
		string baseName = period >= 0 ? prefix[..period] : prefix;
		if (ReservedBaseNames.Contains(baseName.TrimEnd(' ', '.')))
		{
			prefix = "_" + prefix;
		}

		return prefix;
	}

	private static bool HasReservedCloudName(string value)
		=> value.StartsWith("~$", StringComparison.Ordinal)
			|| value.Contains("_vti_", StringComparison.OrdinalIgnoreCase)
			|| value.Equals(".lock", StringComparison.OrdinalIgnoreCase)
			|| value.StartsWith('.')
			|| ReservedCloudSuffixes.Any(suffix => value.EndsWith(suffix, StringComparison.OrdinalIgnoreCase));

	private static string NormalizeExtension(string? extension)
	{
		string result = string.Empty;
		if (!string.IsNullOrEmpty(extension))
		{
			result = extension.StartsWith('.') ? extension : "." + extension;
			result = result.Normalize(NormalizationForm.FormC);
			if (result.Length == 1 || result.AsSpan().IndexOfAny(InvalidCharacters) >= 0 || result.Any(char.IsControl)
				|| result.EndsWith(' ') || result.EndsWith('.')
				|| result.Contains("_vti_", StringComparison.OrdinalIgnoreCase)
				|| ReservedCloudSuffixes.Any(suffix => result.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)))
			{
				throw new ArgumentException("The extension is not portable.", nameof(extension));
			}
		}

		return result;
	}

	private static string TruncateAtTextElement(string value, int maxUtf16, int maxUtf8)
	{
		StringBuilder result = new();
		TextElementEnumerator elements = StringInfo.GetTextElementEnumerator(value);
		while (elements.MoveNext())
		{
			string element = elements.GetTextElement();
			if (result.Length + element.Length > maxUtf16
				|| Encoding.UTF8.GetByteCount(result.ToString()) + Encoding.UTF8.GetByteCount(element) > maxUtf8)
			{
				break;
			}

			result.Append(element);
		}

		return result.ToString();
	}

	private static HashSet<string> CreateReservedBaseNames()
	{
		HashSet<string> result = [with(StringComparer.OrdinalIgnoreCase), "CON", "PRN", "AUX", "NUL"];
		for (int index = 0; index <= HighestNumberedDevice; index++)
		{
			result.Add("COM" + index.ToString(CultureInfo.InvariantCulture));
			result.Add("LPT" + index.ToString(CultureInfo.InvariantCulture));
		}

		foreach (string digit in new[] { "¹", "²", "³" })
		{
			result.Add("COM" + digit);
			result.Add("LPT" + digit);
		}

		return result;
	}

	#endregion
}
