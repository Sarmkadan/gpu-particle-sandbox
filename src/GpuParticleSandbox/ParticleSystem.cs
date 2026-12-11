using OpenTK.Graphics.OpenGL4;
using OpenTK.Mathematics;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace GpuParticleSandbox;

/// <summary>
/// Owns the particle SSBO and drives it: seed on the CPU once, then let the
/// compute shader integrate it every frame. Rendering reads the same buffer,
/// so the data never leaves VRAM after the initial upload.
/// Represents a particle system that manages GPU-accelerated particle simulation and rendering.
/// </summary>
public sealed class ParticleSystem : IDisposable
{
    private const int LocalSize = 256; // must match layout(local_size_x) in the .comp

    /// <summary>
    /// Defines the shape used for particle emission.
    /// </summary>
    public enum EmitterShape
    {
        /// <summary>All particles spawn at the origin.</summary>
        Point,

        /// <summary>Particles spawn on a filled circle.</summary>
        Circle,

        /// <summary>Particles spawn along the X axis between -1 and 1.</summary>
        Line,

        /// <summary>Particles spawn on the circumference of a circle.</summary>
        Ring
    }

    /// <summary>
    /// Structure representing a gravity well used for particle attraction.
    /// Position: world coordinates
    /// Strength: attraction force multiplier
    /// Radius: distance at which attraction starts (inverse-square law)
    /// </summary>
    public readonly struct GravityWell
    {
        /// <summary>World coordinates of the well's center.</summary>
        public readonly Vector2 Position;

        /// <summary>Attraction force multiplier.</summary>
        public readonly float Strength;

        /// <summary>Distance at which attraction starts; values below 0.01 are clamped up to 0.01.</summary>
        public readonly float Radius;

        /// <summary>
        /// Creates a gravity well.
        /// </summary>
        /// <param name="position">World coordinates of the well's center.</param>
        /// <param name="strength">Attraction force multiplier.</param>
        /// <param name="radius">Distance at which attraction starts.</param>
        public GravityWell(Vector2 position, float strength, float radius = 0.0f)
        {
            Position = position;
            Strength = strength;
            Radius = radius;
        }
    }

    private int _count;
    private readonly int _ssbo;
    private readonly int _vao;
    private readonly int _wellBuffer;
    private int _wellCapacity = 1; // in wells; the SSBO holds at least this many
    private Vector4[] _wellScratch = new Vector4[1];
    private readonly GravityWell[] _singleWell = new GravityWell[1];
    private GravityWell[] _cpuWells = Array.Empty<GravityWell>(); // reused by UpdateCpu; grows, never shrinks
    private readonly EmitterShape _shape;
    private int _colorMode = 0;
    private Vector2 _viewScale = Vector2.One;
    private bool _disposed;

    private readonly string _shaderDir;
    private ShaderProgram _compute;
    private ShaderProgram _render;
    private readonly ILogger<ParticleSystem> _logger;

    // LoggerMessage definitions for structured logging without allocations
    private static readonly Action<ILogger<ParticleSystem>, int, Exception?> _logInitialized =
        LoggerMessage.Define<int>(LogLevel.Information, new EventId(1, "Initialized"), "Particle system initialized with {Count} particles");

    private static readonly Action<ILogger<ParticleSystem>, int, int, Exception?> _logBufferResized =
        LoggerMessage.Define<int, int>(LogLevel.Debug, new EventId(2, "BufferResized"), "Particle buffer resized from {OldCount} to {NewCount}");

    private static readonly Action<ILogger<ParticleSystem>, int, Exception?> _logParticleCountChanged =
        LoggerMessage.Define<int>(LogLevel.Debug, new EventId(3, "ParticleCountChanged"), "Particle count changed to {Count}");

    private static readonly Action<ILogger<ParticleSystem>, Exception?> _logDisposed =
        LoggerMessage.Define(LogLevel.Debug, new EventId(4, "Disposed"), "Particle system disposed");

    /// <summary>
    /// Creates the particle buffer and compiles the compute and render shaders.
    /// Requires a current OpenGL 4.3 context.
    /// </summary>
    /// <param name="count">Number of particles; must be greater than zero.</param>
    /// <param name="shaderDir">Directory containing particles.comp, .vert and .frag.</param>
    /// <param name="shape">Emitter shape used to seed the initial particle positions.</param>
    /// <param name="logger">Optional logger; a null logger is used when omitted.</param>
    public ParticleSystem(int count, string shaderDir, EmitterShape shape = EmitterShape.Point, ILogger<ParticleSystem>? logger = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(count);
        ArgumentException.ThrowIfNullOrEmpty(shaderDir);

        _count = count;
        _shape = shape;
        _shaderDir = shaderDir;
        _logger = logger ?? NullLogger<ParticleSystem>.Instance;

        _compute = ShaderProgram.FromCompute(Path.Combine(shaderDir, "particles.comp"));
        _render = ShaderProgram.FromVertexFragment(
            Path.Combine(shaderDir, "particles.vert"),
            Path.Combine(shaderDir, "particles.frag"));

        Particle[] seed = CreateSeed(count);

        _ssbo = GL.GenBuffer();
        GL.BindBuffer(BufferTarget.ShaderStorageBuffer, _ssbo);
        GL.BufferData(
            BufferTarget.ShaderStorageBuffer,
            count * Particle.SizeInBytes,
            seed,
            BufferUsageHint.DynamicDraw);
        GL.BindBufferBase(BufferRangeTarget.ShaderStorageBuffer, 0, _ssbo);

        // the vertex shader pulls straight from the SSBO by gl_VertexID, so the
        // VAO carries no attributes - it just needs to exist to issue the draw
        _vao = GL.GenVertexArray();

        // gravity wells live in their own SSBO at binding 1, allocated once and grown in UploadWells
        _wellBuffer = GL.GenBuffer();
        GL.BindBuffer(BufferTarget.ShaderStorageBuffer, _wellBuffer);
        GL.BufferData(BufferTarget.ShaderStorageBuffer, _wellCapacity * Vector4.SizeInBytes, IntPtr.Zero, BufferUsageHint.DynamicDraw);
        GL.BindBufferBase(BufferRangeTarget.ShaderStorageBuffer, 1, _wellBuffer);

        _logInitialized(_logger, count, null);
    }

    /// <summary>
    /// Gets the emitter shape used by this particle system.
    /// </summary>
    public EmitterShape Shape => _shape;

    /// <summary>
    /// Sets the color mode for particle rendering.
    /// </summary>
    /// <param name="colorMode">The mode to render with. Takes effect on the next <see cref="Render"/> call.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="colorMode"/> is not a defined <see cref="ColorMode"/> value.</exception>
    public void SetColorMode(ColorMode colorMode) => SetColorMode(colorMode.ShaderIndex());

    /// <summary>
    /// Sets the raw shader index for particle rendering. Prefer <see cref="SetColorMode(ColorMode)"/>.
    /// </summary>
    /// <param name="colorMode">The <c>uColorMode</c> value: 0 = Age, 1 = Velocity, 2 = Uniform. Must be in the range [0, 2].</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="colorMode"/> is outside [0, 2].</exception>
    public void SetColorMode(int colorMode)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(colorMode, 0);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(colorMode, 2);

        _colorMode = colorMode;
    }

    /// <summary>
    /// Sets the window dimensions used to correct the aspect ratio of rendered particles.
    /// </summary>
    /// <param name="width">Viewport width in pixels. Must be greater than zero.</param>
    /// <param name="height">Viewport height in pixels. Must be greater than zero.</param>
    /// <remarks>
    /// Simulation space is square ([-1, 1] on both axes); the render pass scales x or y by the aspect ratio so circles stay circular.
    /// Takes effect on the next <see cref="Render"/> call. Does not touch OpenGL state.
    /// </remarks>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="width"/> or <paramref name="height"/> is zero or negative.</exception>
    public void SetViewport(int width, int height)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);

        float aspect = (float)width / height;
        _viewScale = width > height
            ? new Vector2(1f / aspect, 1f)
            : new Vector2(1f, aspect);
    }

    /// <summary>
    /// Resizes the particle buffer to a new particle count, re-seeding the simulation.
    /// </summary>
    /// <param name="newCount">The new number of particles</param>
    public void Resize(int newCount)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(newCount);

        int oldCount = _count;
        Particle[] seed = CreateSeed(newCount);

        GL.BindBuffer(BufferTarget.ShaderStorageBuffer, _ssbo);
        GL.BufferData(
            BufferTarget.ShaderStorageBuffer,
            newCount * Particle.SizeInBytes,
            seed,
            BufferUsageHint.DynamicDraw);
        GL.BindBufferBase(BufferRangeTarget.ShaderStorageBuffer, 0, _ssbo);
        _count = newCount;

        _logBufferResized(_logger, oldCount, newCount, null);
        _logParticleCountChanged(_logger, newCount, null);
    }

    private const float LifeMin = 0.5f;
    private const float LifeSpread = 3.5f;

    private static float RandomLife(Random rng)
    {
        return LifeMin + (float)rng.NextDouble() * LifeSpread;
    }

    private Particle[] CreateSeed(int count)
    {
        var rng = new Random(1337);
        var particles = new Particle[count];
        for (int i = 0; i < count; i++)
        {
            particles[i] = CreateParticle(rng, count, i);
        }
        return particles;
    }

    private Particle CreateParticle(Random rng, int count, int index)
    {
        float t = index / (float)count;
        Vector2 position;
        switch (_shape)
        {
            case EmitterShape.Point:
                position = Vector2.Zero;
                break;

            case EmitterShape.Circle:
                {
                    double angle = rng.NextDouble() * Math.PI * 2.0;
                    float radius = (float)rng.NextDouble();
                    position = new Vector2(
                        (float)Math.Cos(angle) * radius,
                        (float)Math.Sin(angle) * radius);
                    break;
                }

            case EmitterShape.Line:
                {
                    float x = (float)rng.NextDouble() * 2.0f - 1.0f;
                    position = new Vector2(x, 0.0f);
                    break;
                }

            case EmitterShape.Ring:
                {
                    double angle = rng.NextDouble() * Math.PI * 2.0;
                    position = new Vector2(
                        (float)Math.Cos(angle),
                        (float)Math.Sin(angle));
                    break;
                }

            default:
                position = Vector2.Zero;
                break;
        }

        return new Particle
        {
            Position = position,
            Velocity = Vector2.Zero,
            Life = RandomLife(rng),
        };
    }

    /// <summary>
    /// Updates particle simulation with a single gravity well.
    /// </summary>
    /// <param name="deltaTime">Time step for simulation</param>
    /// <param name="gravityWell">Position of the gravity well</param>
    /// <param name="wellStrength">Attraction force multiplier</param>
    /// <param name="wellRadius">Distance at which attraction starts</param>
    public void Update(float deltaTime, Vector2 gravityWell, float wellStrength, float wellRadius = 0.0f)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!float.IsFinite(deltaTime))
            throw new ArgumentOutOfRangeException(nameof(deltaTime));

        _singleWell[0] = new GravityWell(gravityWell, wellStrength, wellRadius);
        Update(deltaTime, _singleWell);
    }

    /// <summary>
    /// Applies gravity wells on the CPU: maps the particle buffer, integrates every particle
    /// in place with the same steps as the compute shader, and unmaps it.
    /// </summary>
    /// <param name="deltaTime">Time step in seconds; must be finite.</param>
    /// <param name="wells">Gravity wells to apply. An empty list still runs drag, life and respawn.</param>
    /// <exception cref="ObjectDisposedException">The particle system has been disposed.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="deltaTime"/> is NaN or infinite.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="wells"/> is null.</exception>
    public void UpdateCpu(float deltaTime, IReadOnlyList<GravityWell> wells)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!float.IsFinite(deltaTime))
            throw new ArgumentOutOfRangeException(nameof(deltaTime));

        ArgumentNullException.ThrowIfNull(wells);

        if (_cpuWells.Length < wells.Count)
            _cpuWells = new GravityWell[wells.Count];
        for (int w = 0; w < wells.Count; w++)
            _cpuWells[w] = wells[w];
        ReadOnlySpan<GravityWell> wellSpan = new ReadOnlySpan<GravityWell>(_cpuWells, 0, wells.Count);

        GL.BindBuffer(BufferTarget.ShaderStorageBuffer, _ssbo);
        unsafe
        {
            Particle* particlePtr = (Particle*)GL.MapBuffer(BufferTarget.ShaderStorageBuffer, BufferAccess.ReadWrite);
            for (int i = 0; i < _count; i++)
            {
                StepParticle(ref particlePtr[i], (uint)i, deltaTime, wellSpan);
            }
            GL.UnmapBuffer(BufferTarget.ShaderStorageBuffer);
        }
    }

    // Matches the compute shader's per-step damping; applied once per step, not scaled by deltaTime.
    private const float Drag = 0.995f;

    /// <summary>
    /// Advances one particle by one step: sums the attraction of every well, then integrates
    /// velocity, drag, position and life once. A dead particle is respawned the same way
    /// particles.comp does, using <paramref name="index"/> as the hash seed.
    /// </summary>
    /// <param name="p">Particle to advance; modified in place.</param>
    /// <param name="index">Particle index in the SSBO; seeds the respawn hash.</param>
    /// <param name="deltaTime">Time step in seconds.</param>
    /// <param name="wells">Gravity wells; may be empty.</param>
    internal static void StepParticle(ref Particle p, uint index, float deltaTime, ReadOnlySpan<GravityWell> wells)
    {
        Vector2 accel = Vector2.Zero;

        foreach (var well in wells)
        {
            Vector2 toWell = well.Position - p.Position;
            float distSq = toWell.LengthSquared;

            if (distSq > 0.0001f) // Avoid division by zero
            {
                float dist = MathF.Sqrt(distSq);
                float radius = MathF.Max(well.Radius, 0.01f); // Clamp radius to avoid division issues

                // Apply inverse-square law attraction, clamped at min distance
                if (dist > radius)
                {
                    float force = well.Strength / distSq;
                    accel += toWell.Normalized() * force;
                }
                else if (dist > 0.0001f)
                {
                    // Clamped attraction when within radius
                    float t = dist / radius;
                    float force = well.Strength / (radius * radius) * t; // Linear interpolation from radius to center
                    accel += toWell.Normalized() * force;
                }
            }
        }

        p.Velocity += accel * deltaTime;
        p.Velocity *= Drag;
        p.Position += p.Velocity * deltaTime;
        p.Life -= deltaTime;

        if (p.Life <= 0.0f)
            Respawn(ref p, index);
    }

    // Same respawn as particles.comp: a random point on the annulus [0.8, 1.0], at rest, with a fresh lifetime.
    private static void Respawn(ref Particle p, uint index)
    {
        float a = Hash(index * 3u + 1u) * 6.2831853f;
        float r = 0.8f + Hash(index * 7u + 5u) * 0.2f;
        p.Position = new Vector2(MathF.Cos(a), MathF.Sin(a)) * r;
        p.Velocity = Vector2.Zero;
        p.Life = 1.5f + Hash(index) * 2.5f;
    }

    // Port of the shader's hash: uint mixing, then a float in [0, 1).
    private static float Hash(uint x)
    {
        x = (x ^ 61u) ^ (x >> 16);
        x *= 9u;
        x ^= x >> 4;
        x *= 0x27d4eb2du;
        x ^= x >> 15;
        return (x & 0x00ffffffu) / 16777216.0f;
    }

    /// <summary>
    /// Updates particle simulation with multiple gravity wells.
    /// </summary>
    /// <param name="deltaTime">Time step for simulation</param>
    /// <param name="wells">List of gravity wells affecting particles</param>
    public void Update(float deltaTime, IReadOnlyList<GravityWell> wells)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!float.IsFinite(deltaTime))
            throw new ArgumentOutOfRangeException(nameof(deltaTime));

        ArgumentNullException.ThrowIfNull(wells);

        _compute.Use();
        _compute.SetFloat("uDeltaTime", deltaTime);
        _compute.SetUInt("uCount", (uint)_count);
        _compute.SetUInt("uWellCount", (uint)wells.Count);

        // With no wells the shader's loop never reads the SSBO, so there is nothing to upload
        if (wells.Count > 0)
            UploadWells(wells);

        int groups = (_count + LocalSize - 1) / LocalSize;
        GL.DispatchCompute(groups, 1, 1);

        // make the compute writes visible to the subsequent vertex fetch
        GL.MemoryBarrier(MemoryBarrierFlags.ShaderStorageBarrierBit
            | MemoryBarrierFlags.VertexAttribArrayBarrierBit);
    }

    // Copies wells into the persistent SSBO as (x, y, strength, radius), the std430 layout of GravityWell.
    // Reallocates the buffer and scratch array only when the list outgrows the current capacity.
    private void UploadWells(IReadOnlyList<GravityWell> wells)
    {
        if (wells.Count > _wellCapacity)
        {
            _wellCapacity = Math.Max(wells.Count, _wellCapacity * 2);
            _wellScratch = new Vector4[_wellCapacity];
            GL.BindBuffer(BufferTarget.ShaderStorageBuffer, _wellBuffer);
            GL.BufferData(BufferTarget.ShaderStorageBuffer, _wellCapacity * Vector4.SizeInBytes, IntPtr.Zero, BufferUsageHint.DynamicDraw);
        }

        for (int i = 0; i < wells.Count; i++)
        {
            _wellScratch[i] = new Vector4(wells[i].Position.X, wells[i].Position.Y, wells[i].Strength, wells[i].Radius);
        }

        GL.BindBuffer(BufferTarget.ShaderStorageBuffer, _wellBuffer);
        GL.BufferSubData(BufferTarget.ShaderStorageBuffer, IntPtr.Zero, wells.Count * Vector4.SizeInBytes, _wellScratch);
    }

    /// <summary>
    /// Recompiles the compute and render shaders from the shader directory and swaps them in.
    /// </summary>
    /// <param name="error">
    /// When the method returns false, the compile or link log (or file read error) that caused the failure;
    /// otherwise null.
    /// </param>
    /// <returns>
    /// true if both programs built and the new ones are now in use; false if either failed,
    /// in which case the previous programs stay active and nothing is disposed.
    /// </returns>
    /// <remarks>
    /// Requires the OpenGL context to be current. Shader compile and link failures are reported
    /// through <paramref name="error"/>, not thrown.
    /// </remarks>
    /// <exception cref="ObjectDisposedException">The particle system has been disposed.</exception>
    public bool TryReloadShaders(out string? error)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        ShaderProgram? compute = null;
        ShaderProgram? render = null;
        try
        {
            compute = ShaderProgram.FromCompute(Path.Combine(_shaderDir, "particles.comp"));
            render = ShaderProgram.FromVertexFragment(
                Path.Combine(_shaderDir, "particles.vert"),
                Path.Combine(_shaderDir, "particles.frag"));
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            compute?.Dispose();
            render?.Dispose();
            error = ex.Message;
            return false;
        }

        _compute.Dispose();
        _render.Dispose();
        _compute = compute;
        _render = render;
        error = null;
        return true;
    }

    /// <summary>
    /// Renders the particle system using the GPU.
    /// </summary>
    public void Render()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        _render.Use();
        _render.SetInt("uColorMode", _colorMode);
        _render.SetVector2("uViewScale", _viewScale);
        GL.BindVertexArray(_vao);
        GL.DrawArrays(PrimitiveType.Points, 0, _count);
        GL.BindVertexArray(0);
    }

    /// <summary>
    /// Releases all resources used by the particle system.
    /// </summary>
    public void Dispose()
    {
        if (_disposed)
            return;

        GL.DeleteBuffer(_ssbo);
        GL.DeleteBuffer(_wellBuffer);
        GL.DeleteVertexArray(_vao);
        _compute.Dispose();
        _render.Dispose();
        _disposed = true;

        _logDisposed(_logger, null);
    }
}