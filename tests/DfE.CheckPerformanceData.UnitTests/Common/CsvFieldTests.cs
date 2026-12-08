using System.Text;
using DfE.CheckPerformanceData.Application.Common;

namespace DfE.CheckPerformanceData.Application.UnitTests.Common;

// Two problems, tested separately because they have different fixes and different consequences.
// Getting the quoting wrong produces a file that reads back with the wrong columns; getting the
// formula neutralisation wrong means a downloaded export can exfiltrate its own contents the
// moment somebody double-clicks it.
public class CsvFieldTests
{
    [Theory]
    [InlineData("=HYPERLINK(\"http://evil.test\",\"Click\")")]
    [InlineData("+1234+A1")]
    [InlineData("-1+1")]
    [InlineData("@SUM(A1:A9)")]
    [InlineData("\tleading tab")]
    [InlineData("\rleading cr")]
    [InlineData("\nleading lf")]
    [InlineData("＝SUM(A1:A9)")]   // full-width =
    [InlineData("＋1+1")]          // full-width +
    [InlineData("－1+1")]          // full-width -
    [InlineData("＠SUM(A1)")]      // full-width @
    public void AValueThatWouldBecomeAFormula_IsNeutralised(string hostile)
    {
        var escaped = CsvField.Escape(hostile);

        // The apostrophe must be the first character a spreadsheet sees. Inside the quotes it would
        // be stripped along with them and the formula would evaluate.
        var firstVisible = escaped.StartsWith('"') ? escaped[1] : escaped[0];
        Assert.Equal('\'', firstVisible);
    }

    [Theory]
    [InlineData("=1+1")]
    [InlineData("\nleading lf")]
    [InlineData("＝1+1")]
    [InlineData("-1.00")]
    [InlineData("plain")]
    public void BothEscapes_FollowTheRepositoryFormulaRule(string value)
    {
        var expected = SpreadsheetFormula.Neutralise(value);

        Assert.Equal("\"" + expected.Replace("\"", "\"\"") + "\"", CsvField.EscapeQuoted(value));
        var escaped = CsvField.Escape(value);
        Assert.Equal(expected, escaped.StartsWith('"') ? escaped[1..^1] : escaped);
    }

    [Theory]
    [InlineData("-1.00")]
    [InlineData("+5%")]
    [InlineData("-1.10 (-2.35 to 0.15)")]
    public void ASignedNumber_IsLeftAlone(string number)
    {
        Assert.Equal(number, CsvField.Escape(number));
    }

    [Fact]
    public void NeutralisationHappensBeforeQuoting()
    {
        var escaped = CsvField.Escape("=1,2");

        Assert.StartsWith("\"'", escaped);
    }

    [Theory]
    [InlineData("plain")]
    [InlineData("head@school.test")]        // an @ that is not leading is harmless
    [InlineData("Key Stage 4")]
    public void OrdinaryValuesAreLeftAlone(string ordinary)
    {
        Assert.Equal(ordinary, CsvField.Escape(ordinary));
    }

    [Theory]
    [InlineData("a,b", "\"a,b\"")]
    [InlineData("say \"hi\"", "\"say \"\"hi\"\"\"")]
    [InlineData("line\nbreak", "\"line\nbreak\"")]
    public void SeparatorsAndQuotesAreEscapedPerRfc4180(string value, string expected)
    {
        Assert.Equal(expected, CsvField.Escape(value));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void NullAndEmptyBecomeAnEmptyField(string? value)
    {
        Assert.Equal(string.Empty, CsvField.Escape(value));
    }

    [Fact]
    public void RowJoinsEscapedFields()
    {
        Assert.Equal("a,\"b,c\",'=d", CsvField.Row("a", "b,c", "=d"));
    }

    [Fact]
    public void EscapeQuoted_AlwaysQuotes_ButStillNeutralisesFormulas()
    {
        // For writers whose established output is unconditionally quoted: adding the formula guard
        // to one of those must not also change the bytes it produces.
        Assert.Equal("\"plain\"", CsvField.EscapeQuoted("plain"));
        Assert.Equal("\"'=danger\"", CsvField.EscapeQuoted("=danger"));
        Assert.Equal("\"say \"\"hi\"\"\"", CsvField.EscapeQuoted("say \"hi\""));
        Assert.Equal("\"\"", CsvField.EscapeQuoted(null));
    }

    [Fact]
    public void AppendRowTerminatesWithCrLf()
    {
        var builder = new StringBuilder();
        CsvField.AppendRow(builder, "a", "b");

        Assert.Equal("a,b\r\n", builder.ToString());
    }
}
