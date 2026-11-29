using System;
using System.Linq;
using Lattice.App.Aggregation;
using Lattice.App.Views;
using Microsoft.FSharp.Reflection;
using Xunit;

namespace Lattice.App.Tests;

public class BandLabelRoleTotalityTests
{
    [Fact]
    public void Declared_roles_biject_with_every_label_class_union_case()
    {
        var cases = FSharpType.GetUnionCases(typeof(LabelBand.LabelClass), null)
            .Select(c => (LabelBand.LabelClass)FSharpValue.MakeUnion(c, [], null)).ToArray();
        var mapped = Enum.GetValues<BandLabelRole>().Where(role => role != BandLabelRole.Undeclared)
            .Select(role =>
            {
                var labelClass = BandLabelRoles.ToClass(role);
                Assert.NotNull(labelClass);
                return labelClass;
            }).ToArray();
        Assert.Null(BandLabelRoles.ToClass(BandLabelRole.Undeclared));
        Assert.Equal(cases.Length, mapped.Length);
        Assert.Equal(cases.Length, mapped.Distinct().Count());
        Assert.All(cases, c => Assert.Contains(c, mapped));
    }
}
