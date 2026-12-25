#region Using Directives

using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Lucene.Net.QueryParsers.Flexible.Core;
using Lucene.Net.QueryParsers.Flexible.Core.Builders;
using Lucene.Net.QueryParsers.Flexible.Core.Nodes;
using Lucene.Net.QueryParsers.Flexible.Precedence;
using Lucene.Net.QueryParsers.Flexible.Standard.Config;
using Menees.Chords.Db;
using static Menees.Chords.Db.BookSearchQuery;

#endregion

namespace Menees.Chords.Book.Application;

internal static partial class BookBooleanSearch
{
	#region Public Methods

	public static Expression Parse(string query)
	{
		// Give Lucene opaque clause names so its grammar can group them without analyzing their contents.
		// ChordBook still interprets fields, escapes, wildcards, and field-value exclusions.
		string[] tokens = [.. BooleanTokens().Matches(query).Select(token => token.Value)];
		List<Term> terms = [];
		StringBuilder syntax = new(query.Length);
		bool previousOperand = false;
		int depth = 0;
		const int MaximumGroupDepth = 32;
		for (int index = 0; index < tokens.Length; index++)
		{
			string token = tokens[index];
			if (token == "NOT")
			{
				int firstNot = index;
				while (index + 1 < tokens.Length && tokens[index + 1] == "NOT")
				{
					index++;
				}

				if (index + 1 == tokens.Length || tokens[index + 1] is "AND" or "OR" or ")")
				{
					throw InvalidSearch();
				}

				if ((index - firstNot) % 2 != 0)
				{
					continue;
				}
			}

			if (previousOperand && token is not ("AND" or "OR" or ")"))
			{
				syntax.Append("AND ");
			}

			if (token is "AND" or "OR" or "NOT" or "(" or ")")
			{
				depth += token == "(" ? 1 : token == ")" ? -1 : 0;
				if (depth > MaximumGroupDepth)
				{
					throw new FormatException($"Search supports up to {MaximumGroupDepth} nested groups.");
				}

				syntax.Append(token).Append(' ');
				previousOperand = token == ")";
			}
			else
			{
				Term term = ParseTerm(BookSearchIndex.Normalize(token));
				if (term.Pattern.IsEmpty)
				{
					throw InvalidSearch();
				}

				syntax.Append('t').Append(terms.Count.ToString(CultureInfo.InvariantCulture)).Append(' ');
				terms.Add(term);
				previousOperand = true;
			}
		}

		PrecedenceQueryParser parser = new() { DefaultOperator = StandardQueryConfigHandler.Operator.AND };
		QueryParserHelper<Expression> queryParser = new(
			parser.QueryConfigHandler, parser.SyntaxParser, parser.QueryNodeProcessor, new CatalogQueryBuilder([.. terms]));
		Expression result;
		try
		{
			result = queryParser.Parse(syntax.ToString(), "catalog");
		}
		catch (QueryNodeException error)
		{
			throw InvalidSearch(error);
		}

		return result;
	}

	#endregion

	#region Private Methods

	private static FormatException InvalidSearch(Exception? innerException = null)
		=> new("Complete the search expression and check the parentheses.", innerException);

	[GeneratedRegex("""[()]|(?:\\[\s\S]|"(?:\\[\s\S]|[^"\\])*"?|[^\s"\\()]|\\)+""", RegexOptions.CultureInvariant)]
	private static partial Regex BooleanTokens();

	#endregion

	#region Private Types

	private sealed class CatalogQueryBuilder(Term[] terms) : IQueryBuilder<Expression>
	{
		public Expression Build(IQueryNode queryNode) => queryNode switch
		{
			ModifierQueryNode { Modifier: Modifier.MOD_NOT } modifier => new Negation(this.Build(modifier.GetChild())),
			ModifierQueryNode modifier => this.Build(modifier.GetChild()),
			GroupQueryNode group => this.Build(group.GetChild()),
			BooleanQueryNode group => new BookSearchQuery.Group([.. group.GetChildren().Select(this.Build)], group is OrQueryNode),
			FieldQueryNode field => terms[int.Parse(field.GetTextAsString().AsSpan(1), CultureInfo.InvariantCulture)],
			_ => throw new InvalidOperationException($"Unexpected Lucene query node {queryNode.GetType().Name}."),
		};
	}

	#endregion
}
