namespace Menees.Chords;

using Menees.Chords.Parsers;

[TestClass]
public class TablatureLineTests
{
	[TestMethod]
	public void TryParseFormatTest()
	{
		Test("e|--1--", "e");
		Test("B|--1--|", "B");
		Test("F#:--1--:---2h3---:", "F#");

		Test("Note: This is a comment", null);
		Test("X|Y", null);

		static void Test(string text, string? expectedNote)
		{
			LineContext context = LineContextTests.Create(text);
			TablatureLine? line = TablatureLine.TryParse(context);
			if (expectedNote == null)
			{
				line.ShouldBeNull();
			}
			else
			{
				line.ShouldNotBeNull();
				line.NoteLength.ShouldBe(expectedNote.Length);
				line.Text[0..line.NoteLength].ShouldBe(expectedNote);
				line.Text.ShouldBe(text);
				line.ToString().ShouldBe(text);
			}
		}
	}

	[TestMethod]
	[DataRow("{sot}", "{eot}")]
	[DataRow("{start_of_tab}", "  { end_of_tab }  ")]
	[DataRow("{SOT}", "{EOT}")]
	public void ExplicitTabPreservesAllLiteralWhitespaceAndSyntax(string start, string end)
	{
		string[] expected =
		[
			"       C   F   Gs  G   Am  ",
			"\tE--|---3---3---3---3---0--     X=Mute ",
			"[C] is literal tab text",
			"(Literal tab instructions)  ",
			"{title: Literal tab text}",
			string.Empty,
			" \t ",
			"  <marker> & text  ",
		];
		foreach (DocumentParser parser in new[] { new DocumentParser(), new(DocumentParser.ChordProLineParsers) })
		{
			Document doc = Document.Parse(string.Join("\n", new[] { start }.Concat(expected).Concat([end, "Outside tab"])), parser);
			Section tab = doc.Entries[0].ShouldBeOfType<Section>();
			tab.Entries.OfType<TablatureLine>().Select(line => line.Text).ShouldBe(expected);
			tab.Entries.Count.ShouldBe(expected.Length + 2);
			tab.Entries[^1].ShouldBeOfType<ChordProDirectiveLine>().ShortName.Equals("eot", StringComparison.OrdinalIgnoreCase).ShouldBeTrue();
			doc.Entries[^1].ShouldBeOfType<LyricLine>().Text.ShouldBe("Outside tab");
		}
	}

	[TestMethod]
	public void ImplicitTabPreservesLeadingAndTrailingSpaces()
	{
		LineContext context = LineContextTests.Create("   e|--1--   ");
		TablatureLine.TryParse(context).ShouldNotBeNull().Text.ShouldBe("   e|--1--   ");
	}

	[TestMethod]
	public void TryParseEnvironmentTest()
	{
		Document doc = Document.Parse("{start_of_tab}\n|--1-2-3---|\n{end_of_tab}\nNot tab");
		doc.Entries.Count.ShouldBe(2);

		Section tab = doc.Entries[0].ShouldBeOfType<Section>();
		tab.Entries[0].ShouldBeOfType<ChordProDirectiveLine>().Name.ShouldBe("start_of_tab");
		tab.Entries[1].ShouldBeOfType<TablatureLine>().Text.ShouldBe("|--1-2-3---|");
		tab.Entries[2].ShouldBeOfType<ChordProDirectiveLine>().Name.ShouldBe("end_of_tab");

		doc.Entries[1].ShouldBeOfType<LyricLine>().Text.ShouldBe("Not tab");
	}
}