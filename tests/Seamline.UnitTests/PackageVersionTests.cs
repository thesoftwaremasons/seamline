namespace Seamline.UnitTests;

public class PackageVersionTests
{
    [Theory]
    [InlineData("10.0.1", "10.0.1")]
    [InlineData("[8.0.0, )", "8.0.0")]
    [InlineData("[1.2.3]", "1.2.3")]
    [InlineData("(2.0.0, 3.0.0]", "2.0.0")]
    public void Uses_the_lower_bound_of_a_version_range(string range, string expected)
    {
        Assert.Equal(expected, Seamline.Analysis.DotNet.PackageVersionRange.LowerBound(range));
    }
}
