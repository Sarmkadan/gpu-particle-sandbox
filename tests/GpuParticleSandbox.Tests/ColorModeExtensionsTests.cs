using System;
using Xunit;

namespace GpuParticleSandbox.Tests;

public sealed class ColorModeExtensionsTests
{
    [Theory]
    [InlineData(ColorMode.Velocity, ColorMode.Age)]
    [InlineData(ColorMode.Age, ColorMode.Uniform)]
    [InlineData(ColorMode.Uniform, ColorMode.Velocity)]
    public void Next_AdvancesInDeclarationOrderAndWrapsToFirst(ColorMode mode, ColorMode expected)
    {
        Assert.Equal(expected, mode.Next());
    }

    [Theory]
    [InlineData(ColorMode.Velocity, ColorMode.Uniform)]
    [InlineData(ColorMode.Uniform, ColorMode.Age)]
    [InlineData(ColorMode.Age, ColorMode.Velocity)]
    public void Previous_StepsBackInDeclarationOrderAndWrapsToLast(ColorMode mode, ColorMode expected)
    {
        Assert.Equal(expected, mode.Previous());
    }

    [Theory]
    [InlineData((ColorMode)999)]
    [InlineData((ColorMode)(-1))]
    public void Next_UndefinedValue_ThrowsArgumentOutOfRangeException(ColorMode mode)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => mode.Next());
    }

    [Theory]
    [InlineData((ColorMode)999)]
    [InlineData((ColorMode)(-1))]
    public void Previous_UndefinedValue_ThrowsArgumentOutOfRangeException(ColorMode mode)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => mode.Previous());
    }

    [Theory]
    [InlineData((ColorMode)999)]
    [InlineData((ColorMode)(-1))]
    public void DisplayName_UndefinedValue_ThrowsArgumentOutOfRangeException(ColorMode mode)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => mode.DisplayName());
    }
}
