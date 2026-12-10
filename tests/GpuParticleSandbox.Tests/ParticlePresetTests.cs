using System.IO;
using GpuParticleSandbox;
using OpenTK.Mathematics;
using Xunit;

namespace GpuParticleSandbox.Tests;

public sealed class ParticlePresetTests : IDisposable
{
    private readonly string _tempPath = Path.Combine(Path.GetTempPath(), $"preset-{Guid.NewGuid():N}.json");

    public void Dispose()
    {
        if (File.Exists(_tempPath))
        {
            File.Delete(_tempPath);
        }
    }

    [Fact]
    public void SaveLoad_RoundTripPreservesEveryField()
    {
        var original = new ParticlePreset
        {
            ParticleCount = 4096,
            ColorMode = 1,
            Shape = ParticleSystem.EmitterShape.Ring,
            EmitterParams = new Vector2(0.25f, -0.75f),
            SimulationSpeed = 2.5f,
            WellStrength = 0.6f,
            WellRadius = 0.3f,
            IsPaused = true,
        };

        ParticlePreset.Save(original, _tempPath);
        bool ok = ParticlePreset.TryLoad(_tempPath, out ParticlePreset loaded, out string? error);

        Assert.True(ok, error);
        Assert.Null(error);
        Assert.Equal(original, loaded);
        Assert.Equal(new Vector2(0.25f, -0.75f), loaded.EmitterParams);
    }

    [Fact]
    public void SaveLoad_DefaultPreset_IsAcceptedAsValid()
    {
        ParticlePreset.Save(ParticlePreset.Default, _tempPath);

        bool ok = ParticlePreset.TryLoad(_tempPath, out ParticlePreset loaded, out string? error);

        Assert.True(ok, error);
        Assert.Equal(ParticlePreset.Default, loaded);
    }

    [Fact]
    public void TryLoad_MalformedJson_ReturnsFalseWithError()
    {
        File.WriteAllText(_tempPath, "{ \"particleCount\": 12, ");

        bool ok = ParticlePreset.TryLoad(_tempPath, out ParticlePreset preset, out string? error);

        Assert.False(ok);
        Assert.False(string.IsNullOrEmpty(error));
        Assert.Equal(ParticlePreset.Default, preset);
    }

    [Fact]
    public void TryLoad_NonObjectJson_ReturnsFalseWithError()
    {
        File.WriteAllText(_tempPath, "null");

        bool ok = ParticlePreset.TryLoad(_tempPath, out ParticlePreset preset, out string? error);

        Assert.False(ok);
        Assert.NotNull(error);
        Assert.Equal(ParticlePreset.Default, preset);
    }

    [Fact]
    public void TryLoad_MissingFile_ReturnsDefaultAndError()
    {
        bool ok = ParticlePreset.TryLoad(_tempPath, out ParticlePreset preset, out string? error);

        Assert.False(ok);
        Assert.NotNull(error);
        Assert.Equal(ParticlePreset.Default, preset);
    }

    [Fact]
    public void Load_MissingFile_ReturnsDefault()
    {
        Assert.Equal(ParticlePreset.Default, ParticlePreset.Load(_tempPath));
    }

    [Fact]
    public void Load_MalformedJson_ReturnsDefault()
    {
        File.WriteAllText(_tempPath, "not json");

        Assert.Equal(ParticlePreset.Default, ParticlePreset.Load(_tempPath));
    }

    [Theory]
    [InlineData(0.0f, 0.1f)]
    [InlineData(-3.0f, 0.1f)]
    [InlineData(1e9f, 5.0f)]
    [InlineData(2.0f, 2.0f)]
    public void TryNormalizeSimulationSpeed_ClampsToSupportedRange(float input, float expected)
    {
        bool ok = SandboxWindow.TryNormalizeSimulationSpeed(input, out float speed);

        Assert.True(ok);
        Assert.Equal(expected, speed);
    }

    [Theory]
    [InlineData(float.NaN)]
    [InlineData(float.PositiveInfinity)]
    [InlineData(float.NegativeInfinity)]
    public void TryNormalizeSimulationSpeed_RejectsNonFinite(float input)
    {
        bool ok = SandboxWindow.TryNormalizeSimulationSpeed(input, out _);

        Assert.False(ok);
    }
}
