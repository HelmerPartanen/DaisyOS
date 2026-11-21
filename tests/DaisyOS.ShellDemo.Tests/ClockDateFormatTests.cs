using System;
using System.Globalization;
using DaisyOS.Shell.Views.Components.SystemBar;
using Xunit;

namespace DaisyOS.ShellDemo.Tests;

public sealed class ClockDateFormatTests
{
    [Theory]
    [InlineData("Sat 11/21", "Sat 11/21", false)]
    [InlineData("Sat 11/21", "11/21", true)]
    [InlineData("21.11", "21.11", false)]
    [InlineData("21.11", "21.11", true)]
    public void ExplicitFormatsAreIndependentOfRegionalSettings(string preference, string expected, bool vertical)
    {
        Assert.Equal(expected, SystemBarView.FormatClockDate(new DateTime(2026, 11, 21),
            CultureInfo.GetCultureInfo("fi-FI"), preference, vertical));
    }
}
