using PhoneBox.Agent;
using Xunit;

namespace PhoneBox.Agent.Tests;

/// <summary>This copy (with NANDI AI) must not install the original project's releases, which have no NANDI AI.</summary>
public class ForkUpdatesTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData("ersinkoc/phonebox")]
    [InlineData(" ErsinKoc/PhoneBox ")]
    public void TheOriginalProjectOrNothingBecomesThisCopy(string? repo) =>
        Assert.Equal("masterdevrishi/phonebox", UpdateConfig.CleanRepo(repo));

    [Fact]
    public void AnotherRepositoryIsKept() => Assert.Equal("someone/phonebox", UpdateConfig.CleanRepo(" someone/phonebox "));

    [Fact]
    public void ANewConfigUsesThisCopy() => Assert.Equal(UpdateConfig.ForkRepo, new UpdateConfig().Repo);
}
