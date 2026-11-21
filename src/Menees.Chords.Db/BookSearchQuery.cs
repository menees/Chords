#region Using Directives

using System.Text.RegularExpressions;

#endregion

namespace Menees.Chords.Db;

internal static partial class BookSearchQuery
{
	#region Public Methods

	public static bool UsesBooleanSyntax(string query) => BooleanCharacters().IsMatch(query)
		&& Tokens().Matches(query).Any(token => BooleanStart().IsMatch(token.ValueSpan));

	public static Expression? Parse(string query)
	{
		MatchCollection tokens = Tokens().Matches(BookSearchIndex.Normalize(query));
		return tokens.Count switch
		{
			0 => null,
			1 => ParseTerm(tokens[0].Value),
			_ => new Group([.. tokens.Select(token => ParseTerm(token.Value))], Any: false),
		};
	}

	public static Term ParseTerm(string value)
	{
		Match prefix = FieldPrefix().Match(value);
		string? field = prefix.Success ? prefix.Groups["field"].Value : null;
		bool excluded = prefix.Success && prefix.Groups["excluded"].Success;
		return new(field, new(value[prefix.Length..], contains: field is null), excluded);
	}

	#endregion

	#region Private Methods

	// Quotes group whitespace; escapes keep quotes/whitespace in a token. An unfinished quote/backslash remains editable.
	[GeneratedRegex("(?:\\\\[\\s\\S]|\"(?:\\\\[\\s\\S]|[^\"\\\\])*\"?|[^\\s\"\\\\]|\\\\)+", RegexOptions.CultureInvariant)]
	private static partial Regex Tokens();

	[GeneratedRegex(@"\A(?:\(|(?:AND|OR|NOT)(?:[()]|\z))", RegexOptions.CultureInvariant)]
	private static partial Regex BooleanStart();

	[GeneratedRegex("[AON(]", RegexOptions.CultureInvariant)]
	private static partial Regex BooleanCharacters();

	[GeneratedRegex(@"\A(?<field>title|artist|tag|key|genre|capo|duration|album|time|archived|display|metronome|"
		+ @"multiple|recovery|archivedfiles):(?<excluded>!)?", RegexOptions.CultureInvariant)]
	private static partial Regex FieldPrefix();

	#endregion

	#region Internal Types

	internal abstract record Expression;

	internal sealed record Term(string? Field, BookSearchPattern Pattern, bool Excluded) : Expression;

	internal sealed record Group(Expression[] Children, bool Any) : Expression;

	internal sealed record Negation(Expression Operand) : Expression;

	#endregion
}
