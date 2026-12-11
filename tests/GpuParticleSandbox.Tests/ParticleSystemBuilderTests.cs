using System;
using Xunit;

namespace GpuParticleSandbox.Tests;

// Only argument validation and the pre-construction check in Build() are covered here.
// Build() with a valid shader directory creates a ParticleSystem and needs an OpenGL context.
public sealed class ParticleSystemBuilderTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(-100)]
    public void WithParticleCount_NonPositive_ThrowsArgumentOutOfRangeException(int count)
    {
        var builder = new ParticleSystemBuilder();

        Assert.Throws<ArgumentOutOfRangeException>(() => builder.WithParticleCount(count));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void WithShaderDirectory_NullOrWhitespace_ThrowsArgumentException(string? shaderDir)
    {
        var builder = new ParticleSystemBuilder();

        Assert.Throws<ArgumentException>(() => builder.WithShaderDirectory(shaderDir!));
    }

    [Fact]
    public void WithSpawnRate_Negative_ThrowsArgumentOutOfRangeException()
    {
        var builder = new ParticleSystemBuilder();

        Assert.Throws<ArgumentOutOfRangeException>(() => builder.WithSpawnRate(-0.1f));
    }

    [Fact]
    public void Build_WithoutShaderDirectory_ThrowsInvalidOperationException()
    {
        var builder = new ParticleSystemBuilder().WithParticleCount(1000);

        Assert.Throws<InvalidOperationException>(() => builder.Build());
    }
}
