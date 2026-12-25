namespace Menees.Chords.Formatters;

#region Using Directives

using System.Diagnostics;
using System.Xml.Linq;

#endregion

[TestClass]
public sealed class ChordNotationTests
{
	#region Public Properties

	public TestContext TestContext { get; set; } = null!;

	#endregion

	#region Public Methods

	[TestMethod]
	[DataRow(Notation.Name, Notation.Nashville, "Am7/C (6-7/1)")]
	[DataRow(Notation.Name, Notation.Roman, "Am7/C (vi7/I)")]
	[DataRow(Notation.Nashville, Notation.Name, "6-7/1 (Am7/C)")]
	[DataRow(Notation.Nashville, Notation.Roman, "6-7/1 (vi7/I)")]
	[DataRow(Notation.Roman, Notation.Name, "vi7/I (Am7/C)")]
	[DataRow(Notation.Roman, Notation.Nashville, "vi7/I (6-7/1)")]
	public void FormatsBothLabelsInOrderAndLeavesSourceIntact(Notation primary, Notation secondary, string expected)
	{
		Document document = Document.Parse("{key: C}\n[Am7/C]Words");
		string before = new TextFormatter(document).ToString();
		HtmlFormatter formatter = new(document, new() { ChordNotation = new(primary, secondary) });
		Pairs(formatter.ToXDocument()).Single().Value.ShouldBe(expected);
		new TextFormatter(document).ToString().ShouldBe(before);
	}

	[TestMethod]
	[DataRow("[G7]Words")]
	[DataRow("G7 C\nWords here")]
	[DataRow("G7 C\n\n")]
	[DataRow("{start_of_grid}\n| G7 . | C . |\n{end_of_grid}")]
	public void PreservesNashvilleTypographyInEveryChordLayout(string source)
	{
		var formatter = Format("{key: C}\n" + source, new(Notation.Name, Notation.Nashville));
		XElement pair = Pairs(formatter).First();
		pair.Value.ShouldBe("G7 (57)");
		pair.Elements("span").Single().Element("sup")!.Value.ShouldBe("7");
	}

	[TestMethod]
	public void UsesEachDeclaredKeyAndTheActiveLocalTranspose()
	{
		const string Source = """
			{key: C}
			[G7/B]One
			{transpose: 2}
			[G7/B]Two
			{transpose}
			{key: E}
			[B7/D#]Three
			""";
		var html = Format(Source, new(Notation.Name, Notation.Nashville));
		Pairs(html).Select(pair => pair.Value).ShouldBe(["G7/B (57/7)", "A7/C# (57/7)", "B7/D# (57/7)"]);
	}

	[TestMethod]
	public void UsesAnExplicitOrInferredKeyAndSupportsKeyFreeRelativePairs()
	{
		Pairs(Format("[C]One [G]Five", new(Notation.Name, Notation.Roman))).Select(pair => pair.Value).ShouldBe(["C (I)", "G (V)"]);
		Pairs(Format("[vi7]Minor", new(Notation.Roman, Notation.Nashville))).Single().Value.ShouldBe("vi7 (6-7)");
		Pairs(Format("[vi7]Minor", new(Notation.Roman, Notation.Name) { InitialKey = Key.Parse("C") })).Single().Value.ShouldBe("vi7 (Am7)");

		XDocument unresolved = Format("[vi7]Minor", new(Notation.Roman, Notation.Name));
		Pairs(unresolved).ShouldBeEmpty();
		unresolved.Descendants("span").Single(span => (string?)span.Attribute("class") == "chord").Value.ShouldBe("vi7");
	}

	[TestMethod]
	public void PreservesOptionalChordParenthesesAndRendersAnAnnotationOnce()
	{
		XElement pair = Pairs(Format("{key: C}\n[*(][G7*][*)]Words", new(Notation.Roman, Notation.Nashville))).Single();
		pair.Value.ShouldBe("(V7 (57)*)");
		pair.Descendants("sup").Single().Value.ShouldBe("7");
	}

	[TestMethod]
	public void LargePairedChartKeepsOnePairPerChordAndRecordsFormattingWork()
	{
		const int Lines = 500;
		Document source = Document.Parse("{key: C}\n" + string.Concat(Enumerable.Repeat("[G7]Dominant [Am]minor [Cmaj7]major [C]root\n", Lines)));
		HtmlFormatterOptions options = new() { ResponsivePages = false, ChordNotation = new(Notation.Nashville, Notation.Name) };
		long before = GC.GetAllocatedBytesForCurrentThread();
		Stopwatch stopwatch = Stopwatch.StartNew();
		XDocument output = new HtmlFormatter(source, options).ToXDocument();
		long elapsed = stopwatch.ElapsedMilliseconds;
		long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
		Pairs(output).Count().ShouldBe(Lines * 4);
		output.Descendants("sup").Count().ShouldBe(Lines);
		this.TestContext.WriteLine($"2,000 paired chords: {elapsed} ms, {allocated:N0} thread bytes.");
	}

	#endregion

	#region Private Methods

	private static XDocument Format(string source, ChordNotationOptions notation)
		=> new HtmlFormatter(Document.Parse(source), new() { ChordNotation = notation }).ToXDocument();

	private static IEnumerable<XElement> Pairs(XDocument html)
		=> html.Descendants("span").Where(span => (string?)span.Attribute("class") == "chord-pair");

	#endregion
}
