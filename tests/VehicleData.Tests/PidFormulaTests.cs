using VehicleData;

namespace VehicleData.Tests;

public sealed class PidFormulaTests
{
    [Theory]
    [InlineData("A-40", "7B", 83.0)]
    [InlineData("(256*A+B)/4", "1AF8", 1726.0)]
    [InlineData("(A-128)*100/128", "80", 0.0)]
    [InlineData("A*100/255", "FF", 100.0)]
    [InlineData("(256*A+B)/1000", "3A98", 15.0)]
    [InlineData(" A + 1 ", "0A", 11.0)]
    [InlineData("-A", "05", -5.0)]
    [InlineData("2*(A+B)", "0102", 6.0)]
    [InlineData("A*0.5", "0A", 5.0)]
    [InlineData("A+B+C+D", "01020304", 10.0)]
    public void Formulas_are_evaluated_for_the_response_bytes(string formula, string hex, double expected)
    {
        Assert.True(PidFormula.TryEvaluate(formula, Convert.FromHexString(hex), out var value));
        Assert.Equal(expected, value, 6);
    }

    [Theory]
    [InlineData("A+", "01")] // incomplete
    [InlineData("C", "01")] // a byte the response does not have
    [InlineData("A/0", "01")] // division by zero
    [InlineData("A/(B-B)", "0101")] // division by a zero result
    [InlineData("", "01")]
    [InlineData("   ", "01")]
    [InlineData("A$", "01")] // character outside the whitelist
    [InlineData("E", "01")] // only A to D exist
    [InlineData("1.2.3", "01")]
    [InlineData("A)", "01")] // unmatched parenthesis
    [InlineData("(A", "01")]
    [InlineData("A B", "0102")] // no implicit multiplication
    public void Anything_that_is_not_a_clean_formula_for_these_bytes_is_refused(string formula, string hex)
    {
        Assert.False(PidFormula.TryEvaluate(formula, Convert.FromHexString(hex), out var value));
        Assert.Equal(0, value);
    }

    [Fact]
    public void Deep_nesting_is_refused_instead_of_overflowing_the_stack()
    {
        var formula = new string('(', 500) + "A" + new string(')', 500);

        Assert.False(PidFormula.TryEvaluate(formula, new byte[] { 1 }, out _));
    }

    [Fact]
    public void Missing_or_oversized_data_is_refused()
    {
        Assert.False(PidFormula.TryEvaluate("A", null, out _));
        Assert.False(PidFormula.TryEvaluate("A", Array.Empty<byte>(), out _));
        Assert.False(PidFormula.TryEvaluate("A", new byte[5], out _));
        Assert.False(PidFormula.TryEvaluate(null, new byte[] { 1 }, out _));
    }
}
