using System.Runtime.CompilerServices;
using Xunit;

namespace GpuParticleSandbox.Tests;

public class ColorModeShaderIndexTests
{
    [Theory]
    [InlineData(ColorMode.Age, 0)]
    [InlineData(ColorMode.Velocity, 1)]
    [InlineData(ColorMode.Uniform, 2)]
    public void ShaderIndex_ReturnsValueParticleFragmentShaderExpects(ColorMode mode, int expectedIndex)
    {
        Assert.Equal(expectedIndex, mode.ShaderIndex());
    }

    [Fact]
    public void ShaderIndex_ForEveryDefinedMode_CoversZeroToTwoExactlyOnce()
    {
        int[] indices = Enum.GetValues<ColorMode>().Select(mode => mode.ShaderIndex()).OrderBy(i => i).ToArray();

        Assert.Equal(new[] { 0, 1, 2 }, indices);
    }

    [Fact]
    public void ShaderIndex_WithUndefinedValue_ThrowsArgumentOutOfRangeException()
    {
        var invalidMode = (ColorMode)999;

        Assert.Throws<ArgumentOutOfRangeException>(() => invalidMode.ShaderIndex());
    }

    [Fact]
    public void ParticleFragmentShader_BranchesMatchShaderIndexes()
    {
        string frag = File.ReadAllText(ShaderPath("particles.frag"));

        int velocityBranch = frag.IndexOf($"if (uColorMode == {ColorMode.Velocity.ShaderIndex()})", StringComparison.Ordinal);
        int uniformBranch = frag.IndexOf($"else if (uColorMode == {ColorMode.Uniform.ShaderIndex()})", StringComparison.Ordinal);
        int heatCalculation = frag.IndexOf("float heat", StringComparison.Ordinal);

        Assert.True(velocityBranch >= 0, "particles.frag has no branch for the Velocity index.");
        Assert.True(uniformBranch > velocityBranch, "particles.frag has no Uniform branch after the Velocity branch.");
        // Velocity draws the heat gradient, so the heat code must sit inside the Velocity branch.
        Assert.True(heatCalculation > velocityBranch && heatCalculation < uniformBranch,
            "The heat calculation is not inside the Velocity branch of particles.frag.");
        // Age (index 0) is the fall-through else branch, so no explicit test for 0 should exist.
        Assert.DoesNotContain("uColorMode == 0", frag);
    }

    [Fact]
    public void SandboxWindow_DefaultColorMode_DisplayNameMatchesRenderedMode()
    {
        ColorMode mode = SandboxWindow.DefaultColorMode;

        Assert.Equal("Velocity", mode.DisplayName());
        Assert.Equal(ColorMode.Velocity.ShaderIndex(), mode.ShaderIndex());
    }

    private static string ShaderPath(string fileName, [CallerFilePath] string testFile = "")
    {
        string repoRoot = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(testFile)!, "..", ".."));
        return Path.Combine(repoRoot, "src", "GpuParticleSandbox", "Shaders", fileName);
    }
}
