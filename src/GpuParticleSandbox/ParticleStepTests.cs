using System;
using OpenTK.Mathematics;

namespace GpuParticleSandbox;

/// <summary>
/// Hand-rolled unit tests for <see cref="ParticleSystem"/>'s CPU step. They call the pure
/// per-particle step directly, so they run without a GL context.
/// </summary>
public static class ParticleStepTests
{
    private static void Assert(bool condition, string message)
    {
        if (!condition) throw new Exception($"Assertion failed: {message}");
    }

    /// <summary>Checks that one strong well and two identical half-strength wells move a particle the same distance.</summary>
    public static void TestSingleWellMatchesTwoHalfStrengthWells()
    {
        var start = new Particle { Position = new Vector2(1.0f, 0.5f), Velocity = new Vector2(0.2f, 0.0f), Life = 10.0f };
        var center = new Vector2(-0.3f, 0.0f);

        Particle single = start;
        ParticleSystem.StepParticle(ref single, 0, 0.1f, new[] { new ParticleSystem.GravityWell(center, 1.0f) });

        Particle split = start;
        ParticleSystem.StepParticle(ref split, 0, 0.1f, new[]
        {
            new ParticleSystem.GravityWell(center, 0.5f),
            new ParticleSystem.GravityWell(center, 0.5f),
        });

        Assert(Math.Abs(single.Position.X - split.Position.X) < 1e-5f, "X position should match for split wells.");
        Assert(Math.Abs(single.Position.Y - split.Position.Y) < 1e-5f, "Y position should match for split wells.");
        Assert(Math.Abs(single.Velocity.X - split.Velocity.X) < 1e-5f, "X velocity should match for split wells.");
        Assert(Math.Abs(single.Velocity.Y - split.Velocity.Y) < 1e-5f, "Y velocity should match for split wells.");
    }

    /// <summary>Checks that a particle exactly on a well's centre keeps finite state, including through a respawn.</summary>
    public static void TestParticleOnWellCentreStaysFinite()
    {
        var center = new Vector2(0.5f, -0.25f);
        var wells = new[] { new ParticleSystem.GravityWell(center, 1.0f, 0.0f) };

        Particle p = new Particle { Position = center, Velocity = Vector2.Zero, Life = 1.0f };
        ParticleSystem.StepParticle(ref p, 7, 0.016f, wells);
        Assert(float.IsFinite(p.Position.X) && float.IsFinite(p.Position.Y), "Position must stay finite on the well centre.");
        Assert(float.IsFinite(p.Velocity.X) && float.IsFinite(p.Velocity.Y), "Velocity must stay finite on the well centre.");

        Particle dying = new Particle { Position = center, Velocity = Vector2.Zero, Life = 0.001f };
        ParticleSystem.StepParticle(ref dying, 7, 0.016f, wells);
        Assert(float.IsFinite(dying.Position.X) && float.IsFinite(dying.Position.Y), "Respawned position must be finite.");
        Assert(dying.Life > 0.0f, "Respawn must restore a positive lifetime.");
    }

    /// <summary>Checks that drag scales velocity by 0.995 exactly once per step, with no wells.</summary>
    public static void TestDragAppliedOnce()
    {
        Particle p = new Particle { Position = Vector2.Zero, Velocity = new Vector2(1.0f, 0.0f), Life = 10.0f };
        ParticleSystem.StepParticle(ref p, 0, 1.0f, ReadOnlySpan<ParticleSystem.GravityWell>.Empty);

        Assert(Math.Abs(p.Velocity.X - 0.995f) < 1e-6f, "Velocity should be damped exactly once (0.995).");
        Assert(Math.Abs(p.Position.X - 0.995f) < 1e-6f, "Position should advance by the damped velocity exactly once.");
        Assert(Math.Abs(p.Life - 9.0f) < 1e-6f, "Life should decrease by deltaTime exactly once.");
    }

    /// <summary>Checks that a dead particle respawns on the [0.8, 1.0] annulus, at rest, with a fresh lifetime.</summary>
    public static void TestRespawnPlacement()
    {
        Particle p = new Particle { Position = new Vector2(5.0f, 5.0f), Velocity = new Vector2(3.0f, 3.0f), Life = 0.0f };
        ParticleSystem.StepParticle(ref p, 42, 0.016f, ReadOnlySpan<ParticleSystem.GravityWell>.Empty);

        float r = p.Position.Length;
        Assert(r >= 0.8f - 1e-5f && r <= 1.0f + 1e-5f, "Respawned radius should lie in [0.8, 1.0].");
        Assert(p.Velocity == Vector2.Zero, "Respawned velocity should be zero.");
        Assert(p.Life >= 1.5f && p.Life <= 4.0f, "Respawned life should lie in [1.5, 4.0].");
    }
}
