using System.Threading;
using Menees.Chords.Db;

namespace Menees.Chords.Book.Application.Tests;

[TestClass]
public sealed class SongTextConversionTests
{
	public TestContext TestContext { get; set; } = null!;

	[TestMethod]
	public void ConvertsBothDirectionsAndMixedSourceWithMetadata()
	{
		const string Source = "{title: Example}\r\nC     G\r\nHello world\r\n[Am]Again\r\n";
		string chordPro = SongTextConversion.Convert(Source, SourceFormat.ChordPro, this.TestContext.CancellationToken);
		chordPro.ShouldContain("{title: Example}");
		chordPro.ShouldContain("[C]Hello");
		chordPro.ShouldContain("[G]world");
		chordPro.ShouldContain("[Am]Again");
		string text = SongTextConversion.Convert(chordPro, SourceFormat.ChordOverText, this.TestContext.CancellationToken);
		text.ShouldContain("Hello world");
		text.ShouldNotContain("[C]");
		text.ShouldContain("Am");
		SongTextConversion.Convert(text, SourceFormat.ChordPro, this.TestContext.CancellationToken).ShouldContain("[Am]Again");
	}

	[TestMethod]
	[DataRow(true, "title", "start_of_chorus", "end_of_chorus")]
	[DataRow(false, "t", "soc", "eoc")]
	public void ConvertsDirectiveAliasesUsingChosenNames(bool longNames, string title, string start, string end)
	{
		const string Source = "{title: Example}\r\n{soc}\r\n[C]Hello\r\n{eoc}\r\n";
		string result = SongTextConversion.Convert(Source, SourceFormat.ChordPro, longNames, this.TestContext.CancellationToken);
		result.ShouldContain("{" + title + ": Example}");
		result.ShouldContain("{" + start + "}");
		result.ShouldContain("{" + end + "}");
		result.ShouldContain("[C]Hello");
		SongTextConversion.Convert(Source, SourceFormat.ChordOverText, longNames, this.TestContext.CancellationToken)
			.ShouldBe(SongTextConversion.Convert(Source, SourceFormat.ChordOverText, this.TestContext.CancellationToken));
	}

	[TestMethod]
	public void ExtractsLyricsFromMixedSourceWithStanzaBreaks()
	{
		const string Source = "{title: Example}\r\n{key: C}\r\n{tempo: 90}\r\n# Remark\r\n"
			+ "C     G\r\nHello world\r\n\r\n{soc}\r\n[Am]Again [F]today\r\n[C][G]\r\n{eoc}\r\n"
			+ "{sot}\r\ne|--0--|\r\n{eot}\r\n{start_of_grid}\r\n| C G |\r\n{end_of_grid}";
		SongTextConversion.ExtractLyrics(Source, this.TestContext.CancellationToken)
			.ShouldBe(string.Join(Environment.NewLine, "Hello world", string.Empty, "Again today"));
		SongTextConversion.ExtractLyrics("{title: Example}\n[C][G]", this.TestContext.CancellationToken).ShouldBeEmpty();
		Should.Throw<OperationCanceledException>(() => SongTextConversion.ExtractLyrics("Text", new CancellationToken(true)));
	}

	[TestMethod]
	[DataRow(" Draft Title ", " Draft Artist, Guest ", "Draft Title|Draft Artist, Guest||First line||Second line")]
	[DataRow("Draft Title", null, "Draft Title||First line||Second line")]
	[DataRow(" ", "Guest", "Guest||First line||Second line")]
	[DataRow(null, null, "First line||Second line")]
	public void AddsHeadingAndCollapsesBlankRuns(string? title, string? artists, string expected)
	{
		const string Source = "\r\n\r\n{t: Source Title}\r\n{artist: Source Artist}\r\n[C]First line\r\n\r\n \r\n[C][G]\r\n"
			+ "\r\n{soc}\r\n[Am]Second line\r\n{eoc}\r\n\r\n\r\n";
		SongTextConversion.ExtractLyrics(Source, title, artists, this.TestContext.CancellationToken)
			.ShouldBe(expected.Replace("|", Environment.NewLine, StringComparison.Ordinal));
		SongTextConversion.ExtractLyrics("[C][G]", title, artists, this.TestContext.CancellationToken).ShouldBeEmpty();
	}

	[TestMethod]
	public void RejectsUnsupportedTargetsAndCancellationAndPreservesBlankBuffer()
	{
		Should.Throw<ArgumentException>(() => SongTextConversion.Convert("Text", SourceFormat.OpenSongXml, this.TestContext.CancellationToken));
		Should.Throw<OperationCanceledException>(() => SongTextConversion.Convert("Text", SourceFormat.ChordPro, new CancellationToken(true)));
		SongTextConversion.Convert(" \r\n\t", SourceFormat.ChordPro, this.TestContext.CancellationToken).ShouldBe(" \r\n\t");
	}
}
