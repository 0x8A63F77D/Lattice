using Lattice.PerfHarness;
using Lattice.App.Infrastructure;
using Xunit;

namespace Lattice.App.Tests;

public class LoginRegistrationPathsTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData("relative/config")]
    public void Invalid_XDG_home_falls_back_exactly_like_the_product(string? xdg)
    {
        string home = Path.GetFullPath("test-home");
        Assert.Equal(LoginItemPolicy.ConfigHome(xdg, home), LoginRegistrationPaths.ConfigHome(xdg, home));
        Assert.Equal(Path.Combine(home, ".config"), LoginRegistrationPaths.ConfigHome(xdg, home));
    }

    [Fact]
    public void Absolute_XDG_home_is_kept_exactly_like_the_product()
    {
        string xdg = Path.GetFullPath("custom-config");
        Assert.Equal(LoginItemPolicy.ConfigHome(xdg, "home"), LoginRegistrationPaths.ConfigHome(xdg, "home"));
    }
}
