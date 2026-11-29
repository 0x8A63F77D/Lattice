using System;
using Lattice.App.Views;
using Xunit;

namespace Lattice.App.Tests;

public class BandFaceTests
{
    [Theory]
    [InlineData("$Default", "Default Face")]
    [InlineData("fonts:Inter#Inter", "Inter")]
    [InlineData("avares://Lattice/Assets/Fonts#Inter", "Inter")]
    [InlineData("Plain Face", "Plain Face")]
    public void Stack_expansion_preserves_legitimate_family_names(string name, string expected) =>
        Assert.Equal(new[] { expected }, BandFace.ExpandFamilies([name], ["Default Face"]));

    [Fact]
    public void Stack_expansion_includes_every_default_and_explicit_member() =>
        Assert.Equal(new[] { "Default One", "Default Two", "Inter", "Other" },
            BandFace.ExpandFamilies(["$Default", "fonts:Inter#Inter", "Other", "Inter"], ["Default One", "Default Two"]));
}
