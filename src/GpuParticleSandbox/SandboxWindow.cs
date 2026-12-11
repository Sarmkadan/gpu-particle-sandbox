using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using OpenTK.Graphics.OpenGL4;
using OpenTK.Mathematics;
using OpenTK.Windowing.Common;
using OpenTK.Windowing.Desktop;
using OpenTK.Windowing.GraphicsLibraryFramework;
using GpuParticleSandbox.Exceptions;

namespace GpuParticleSandbox;

/// <summary>
/// The one and only window. Spins up an OpenGL 4.3 context (needed for compute
/// shaders), steps the particle system, and draws it. The gravity well tracks
/// the mouse so there's at least something to poke at.
/// </summary>
public sealed class SandboxWindow : GameWindow
{
    private const int ParticleCount = 100_000;
    private const float DefaultWellStrength = 0.15f;
    private const float WellStrengthStep = 0.01f;
    private const float WellStrengthMin = 0.01f;
    private const float WellStrengthMax = 1.0f;
    private const float SimSpeedStep = 0.1f;
    private const float SimSpeedMin = 0.1f;
    private const float SimSpeedMax = 5.0f;
    private const double FpsSmoothing = 0.1;
    private const int WindowSize = 1024;
    // Maximum number of wells placed with the mouse; the mouse-following well is not counted.
    private const int MaxPlacedWells = 16;
    // Radius of placed wells in clip space. Keeps particles that reach a centre finite.
    private const float PlacedWellRadius = 0.03f;
    private const string PresetFileName = "presets.json";
    // When true, editing any file in the Shaders directory reloads the shaders on the next frame.
    private const bool WatchShadersForChanges = true;
    internal const ColorMode DefaultColorMode = ColorMode.Velocity;
    private static readonly Color4 ClearColor = new(0.02f, 0.02f, 0.04f, 1.0f);
    private static readonly Version OpenGlVersion = new(4, 3);

    private ParticleSystem _particles = null!;
    private Vector2 _well = Vector2.Zero;
    // Wells placed by left/right click. Attractors have positive strength, repellers negative.
    private readonly List<ParticleSystem.GravityWell> _placedWells = new(MaxPlacedWells);
    // Per-frame list passed to Update: placed wells plus the mouse-following well. Refilled each frame, never reallocated.
    private readonly List<ParticleSystem.GravityWell> _frameWells = new(MaxPlacedWells + 1);
    private bool _isPaused = false;
    private bool _singleStepQueued = false;
    private float _simulationSpeed = 1.0f;
    private float _wellStrength = DefaultWellStrength;
    private ColorMode _colorMode = DefaultColorMode;
    private FpsCounter _fpsCounter = new FpsCounter(FpsSmoothing);
    private FileSystemWatcher? _shaderWatcher;
    private int _shaderChangePending; // set by the watcher thread, consumed on the GL thread in OnUpdateFrame

    // Input handling maps
    private readonly Dictionary<Keys, Action> _keyPressActions = new();
    private readonly Dictionary<Keys, Action> _keyDownActions = new();

    /// <summary>
    /// Initializes a new instance of the <see cref="SandboxWindow"/> class.
    /// Configures the window size, title, and requests an OpenGL 4.3 Core profile context.
    /// </summary>
    public SandboxWindow()
        : base(
            GameWindowSettings.Default,
            new NativeWindowSettings
            {
                ClientSize = new Vector2i(WindowSize, WindowSize),
                Title = "GPU Particle Sandbox",
                APIVersion = OpenGlVersion,
                Profile = ContextProfile.Core,
            })
    {
        InitializeInputMaps();
    }

    /// <summary>
    /// Sets up dictionaries that map keys to actions.
    /// </summary>
    /// <remarks>
    /// <list type="table">
    ///   <listheader><term>Key</term><th>Action</th></listheader>
    ///   <item><term>Escape</term><th>Closes the application.</th></item>
    ///   <item><term>Space</term><th>Toggles simulation pause/resume.</th></item>
    ///   <item><term>Period (.)</term><th>Queues a single simulation step while paused.</th></item>
    ///   <item><term>C</term><th>Cycles through color visualization modes.</th></item>
    ///   <item><term>F5</term><th>Saves the current simulation state to a preset file.</th></item>
    ///   <item><term>F6</term><th>Recompiles the shaders from the output Shaders directory; on failure the previous shaders stay active.</th></item>
    ///   <item><term>F9</term><th>Loads the most recently saved preset file.</th></item>
    ///   <item><term>Backspace</term><th>Removes the most recently placed well.</th></item>
    ///   <item><term>Delete</term><th>Removes all placed wells.</th></item>
    ///   <item><term>= / Numpad +</term><th>Increases simulation speed.</th></item>
    ///   <item><term>- / Numpad -</term><th>Decreases simulation speed.</th></item>
    /// </list>
    /// </remarks>
    private void InitializeInputMaps()
    {
        // Actions that should fire once per key press
        _keyPressActions[Keys.Escape] = () => Close();

        _keyPressActions[Keys.Space] = () => _isPaused = !_isPaused;

        _keyPressActions[Keys.Period] = () => _singleStepQueued = true;

        _keyPressActions[Keys.Backspace] = () =>
        {
            if (_placedWells.Count > 0)
                _placedWells.RemoveAt(_placedWells.Count - 1);
        };

        _keyPressActions[Keys.Delete] = () => _placedWells.Clear();

        _keyPressActions[Keys.C] = () =>
        {
            _colorMode = _colorMode.Next();
            _particles.SetColorMode(_colorMode);
            Console.WriteLine($"Color mode: {_colorMode.DisplayName()}");
        };

        _keyPressActions[Keys.F5] = () => SavePreset(PresetFileName);

        _keyPressActions[Keys.F6] = () => ReloadShaders();

        _keyPressActions[Keys.F9] = () => LoadPreset(PresetFileName);

        // Actions that should fire while the key is held down
        _keyDownActions[Keys.Equal] = () => _simulationSpeed = Math.Clamp(_simulationSpeed + SimSpeedStep, SimSpeedMin, SimSpeedMax);
        _keyDownActions[Keys.KeyPadAdd] = () => _simulationSpeed = Math.Clamp(_simulationSpeed + SimSpeedStep, SimSpeedMin, SimSpeedMax);
        _keyDownActions[Keys.Minus] = () => _simulationSpeed = Math.Clamp(_simulationSpeed - SimSpeedStep, SimSpeedMin, SimSpeedMax);
        _keyDownActions[Keys.KeyPadSubtract] = () => _simulationSpeed = Math.Clamp(_simulationSpeed - SimSpeedStep, SimSpeedMin, SimSpeedMax);
    }

    /// <summary>
    /// Called when the window is loaded and the OpenGL context is ready.
    /// </summary>
    /// <remarks>
    /// <para>Thread: Main render thread.</para>
    /// <para>GL State Assumptions: Assumes a valid OpenGL 4.3 Core context is current. Initializes the particle system and OpenGL state via <see cref="Initialize"/>.</para>
    /// </remarks>
    protected override void OnLoad()
    {
        base.OnLoad();
        try
        {
            Initialize();
        }
        catch (SandboxInitializationException ex)
        {
            Console.Error.WriteLine($"Sandbox initialization failed at stage '{ex.Stage}': {ex.Message}");
            if (ex.InnerException != null)
            {
                Console.Error.WriteLine($"  Inner: {ex.InnerException.Message}");
            }
            throw;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Unexpected initialization failure: {ex.Message}");
            throw new SandboxInitializationException(InitializationStage.ResourceInitialization, "Failed to initialize sandbox resources", ex);
        }
    }

    /// <summary>
    /// Loads the default preset and initializes the particle system and OpenGL state.
    /// </summary>
    /// <remarks>
    /// <para>Thread: Main render thread (invoked from <see cref="OnLoad"/>).</para>
    /// <para>GL State Assumptions: Assumes the OpenGL context is current and valid. Configures clear color, enables point size program control, and sets up additive blending.</para>
    /// </remarks>
    private void Initialize()
    {
        try
        {
            // OpenGL context & state setup
            GL.ClearColor(ClearColor);
            GL.Enable(EnableCap.ProgramPointSize);
            GL.Enable(EnableCap.Blend);
            GL.BlendFunc(BlendingFactor.SrcAlpha, BlendingFactor.One); // additive glow
        }
        catch (Exception ex)
        {
            throw new SandboxInitializationException(InitializationStage.ContextCreation, "Failed to configure OpenGL context/state", ex);
        }

        try
        {
            // ParticleSystem compiles and owns its own compute/render programs.
            string shaderDir = Path.Combine(AppContext.BaseDirectory, "Shaders");
            _particles = new ParticleSystemBuilder()
                .WithParticleCount(ParticleCount)
                .WithShaderDirectory(shaderDir)
                .WithEmitterShape(ParticleSystem.EmitterShape.Point)
                .WithColorMode(ColorMode.Velocity)
                .Build();
            _particles.SetViewport(ClientSize.X, ClientSize.Y);
        }
        catch (Exception ex)
        {
            DisposePartialResources();
            throw new SandboxInitializationException(InitializationStage.ResourceInitialization, "Failed to load shaders or initialize particle system", ex);
        }

        // Load default preset on startup
        LoadPreset(PresetFileName);

        if (WatchShadersForChanges)
            StartShaderWatcher();
    }

    private void DisposePartialResources()
    {
        _particles?.Dispose();
        _particles = null!;
    }

    private void StartShaderWatcher()
    {
        // The watcher thread only sets a flag; OnUpdateFrame does the GL work.
        _shaderWatcher = new FileSystemWatcher(Path.Combine(AppContext.BaseDirectory, "Shaders"))
        {
            NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName,
            EnableRaisingEvents = true,
        };
        FileSystemEventHandler markChanged = (_, _) => Interlocked.Exchange(ref _shaderChangePending, 1);
        _shaderWatcher.Changed += markChanged;
        _shaderWatcher.Created += markChanged;
        _shaderWatcher.Renamed += (_, _) => Interlocked.Exchange(ref _shaderChangePending, 1);
    }

    private void ReloadShaders()
    {
        if (_particles.TryReloadShaders(out string? error))
            Console.WriteLine("Shaders reloaded.");
        else
            Console.Error.WriteLine($"Shader reload failed; keeping the previous shaders:\n{error}");
    }

    /// <summary>
    /// Called every frame to process input and update the simulation state.
    /// </summary>
    /// <param name="args">Frame timing information.</param>
    /// <remarks>
    /// <para>Thread: Main render thread.</para>
    /// <para>GL State Assumptions: Does not make direct OpenGL calls. Delegates rendering state updates to <see cref="ParticleSystem"/>.</para>
    /// <para>Processes keyboard input maps and updates the gravity well position based on mouse coordinates.</para>
    /// </remarks>
    protected override void OnUpdateFrame(FrameEventArgs args)
    {
        base.OnUpdateFrame(args);

        var kb = KeyboardState;

        // Process key‑press actions (fires once per press)
        foreach (var kvp in _keyPressActions)
        {
            if (kb.IsKeyPressed(kvp.Key))
                kvp.Value();
        }

        // Shader edits seen by the watcher; the reload runs here so the GL calls stay on this thread
        if (Interlocked.Exchange(ref _shaderChangePending, 0) == 1)
            ReloadShaders();

        // Process key‑down actions (fires while held)
        foreach (var kvp in _keyDownActions)
        {
            if (kb.IsKeyDown(kvp.Key))
                kvp.Value();
        }

        _well = CursorToClip();
    }

    // Maps the pixel-space cursor to simulation space. The render pass multiplies simulation
    // space by the view scale set in ParticleSystem.SetViewport, so apply its inverse here.
    private Vector2 CursorToClip()
    {
        float x = (MouseState.X / ClientSize.X) * 2f - 1f;
        float y = 1f - (MouseState.Y / ClientSize.Y) * 2f;
        float aspect = ClientSize.X / (float)ClientSize.Y;
        Vector2 inverseViewScale = ClientSize.X > ClientSize.Y
            ? new Vector2(aspect, 1f)
            : new Vector2(1f, 1f / aspect);
        return new Vector2(x, y) * inverseViewScale;
    }

    /// <summary>
    /// Called every frame to render the particle simulation to the screen.
    /// </summary>
    /// <param name="args">Frame timing information.</param>
    /// <remarks>
    /// <para>Thread: Main render thread.</para>
    /// <para>GL State Assumptions: Assumes the OpenGL context is current and the particle system is fully initialized. Clears the color buffer, dispatches the particle render pass, and swaps the back/front buffers.</para>
    /// </remarks>
    protected override void OnRenderFrame(FrameEventArgs args)
    {
        base.OnRenderFrame(args);
        _fpsCounter.Tick();

        if (!_isPaused || _singleStepQueued)
        {
            float dt = (float)args.Time * _simulationSpeed;

            _frameWells.Clear();
            for (int i = 0; i < _placedWells.Count; i++)
                _frameWells.Add(_placedWells[i]);
            _frameWells.Add(new ParticleSystem.GravityWell(_well, _wellStrength));

            _particles.Update(dt, _frameWells);
            if (_singleStepQueued)
                _singleStepQueued = false;
        }

        Title = $"GPU Particle Sandbox - {_fpsCounter.GetDisplayString()} - Wells: {_placedWells.Count}/{MaxPlacedWells} - Well: {_wellStrength:F2}";
        GL.Clear(ClearBufferMask.ColorBufferBit);
        _particles.Render();

        SwapBuffers();
    }

    /// <summary>
    /// Called when the window is resized.
    /// </summary>
    /// <param name="e">Event data containing the new client area dimensions.</param>
    /// <remarks>
    /// <para>Thread: Main render thread.</para>
    /// <para>GL State Assumptions: Assumes the OpenGL context is current. Updates the OpenGL viewport to match the new window dimensions. Guards against zero-width or zero-height dimensions (e.g., minimized windows).</para>
    /// </remarks>
    protected override void OnResize(ResizeEventArgs e)
    {
        base.OnResize(e);

        // Guard against zero‑size dimensions (e.g., when the window is minimized)
        if (e.Width == 0 || e.Height == 0)
            return;

        // Update the OpenGL viewport to match the new window size
        GL.Viewport(0, 0, e.Width, e.Height);
        _particles?.SetViewport(e.Width, e.Height);
    }

    /// <summary>
    /// Called when a mouse button is pressed. Places a well at the cursor.
    /// </summary>
    /// <param name="e">Event data containing the pressed button.</param>
    /// <remarks>
    /// <para>Thread: Main render thread.</para>
    /// <para>GL State Assumptions: Does not make direct OpenGL calls. Left click adds an attractor with the current well strength; right click adds a repeller with the negated strength. Clicks are ignored once <see cref="MaxPlacedWells"/> wells exist.</para>
    /// </remarks>
    protected override void OnMouseDown(MouseButtonEventArgs e)
    {
        base.OnMouseDown(e);

        if (e.Button != MouseButton.Left && e.Button != MouseButton.Right)
            return;

        if (_placedWells.Count >= MaxPlacedWells)
        {
            Console.WriteLine($"Well limit reached ({MaxPlacedWells}); remove one with Backspace first.");
            return;
        }

        float strength = e.Button == MouseButton.Left ? _wellStrength : -_wellStrength;
        _placedWells.Add(new ParticleSystem.GravityWell(CursorToClip(), strength, PlacedWellRadius));
    }

    /// <summary>
    /// Called when the mouse wheel is scrolled.
    /// </summary>
    /// <param name="e">Event data containing the scroll offset.</param>
    /// <remarks>
    /// <para>Thread: Main render thread.</para>
    /// <para>GL State Assumptions: Does not make direct OpenGL calls. Adjusts the gravity well strength based on scroll direction. Clamps the strength to predefined minimum and maximum bounds.</para>
    /// </remarks>
    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        base.OnMouseWheel(e);
        _wellStrength = Math.Clamp(
            _wellStrength + e.OffsetY * WellStrengthStep,
            WellStrengthMin,
            WellStrengthMax);
    }

    private void SavePreset(string filePath)
    {
        _particles.SetColorMode(_colorMode);
        var preset = ParticlePreset.FromSystem(
            ParticleCount,
            (int)_colorMode,
            _particles.Shape,
            Vector2.Zero, // emitter params
            _simulationSpeed,
            _wellStrength, // well strength
            0.0f,  // well radius
            _isPaused
        );

        ParticlePreset.Save(preset, Path.Combine(AppContext.BaseDirectory, filePath));
        Console.WriteLine($"Preset saved to {filePath}");
    }

    private void LoadPreset(string filePath)
    {
        string presetPath = Path.Combine(AppContext.BaseDirectory, filePath);
        if (!File.Exists(presetPath))
        {
            Console.WriteLine($"Preset file not found: {filePath}");
            return;
        }

        try
        {
            // Read once and parse that text, so the validated content is exactly what gets applied.
            string json = File.ReadAllText(presetPath);
            if (!ParticlePreset.TryParse(json, out ParticlePreset preset, out string? error))
            {
                Console.WriteLine($"Could not load preset {filePath}: {error}");
                return;
            }

            if (!TryNormalizeSimulationSpeed(preset.SimulationSpeed, out float simulationSpeed))
            {
                Console.WriteLine($"Could not load preset {filePath}: simulation speed is not a finite number.");
                return;
            }

            // Unknown values from the file fall back to the default mode instead of reaching the shader.
            _colorMode = Enum.IsDefined(typeof(ColorMode), preset.ColorMode)
                ? (ColorMode)preset.ColorMode
                : ColorMode.Velocity;
            _particles.SetColorMode(_colorMode);
            _simulationSpeed = simulationSpeed;
            _wellStrength = Math.Clamp(preset.WellStrength, WellStrengthMin, WellStrengthMax);
            _isPaused = preset.IsPaused;

            Console.WriteLine($"Preset loaded from {filePath}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            Console.WriteLine($"Could not load preset {filePath}: {ex.Message}");
        }
    }

    /// <summary>
    /// Clamps a simulation speed read from a preset file to [<see cref="SimSpeedMin"/>, <see cref="SimSpeedMax"/>].
    /// </summary>
    /// <param name="value">The speed multiplier from the file.</param>
    /// <param name="speed">The clamped speed when the return value is true; otherwise 0.</param>
    /// <returns>false if <paramref name="value"/> is NaN or infinite, so the caller can reject the preset.</returns>
    internal static bool TryNormalizeSimulationSpeed(float value, out float speed)
    {
        if (!float.IsFinite(value))
        {
            speed = 0.0f;
            return false;
        }

        speed = Math.Clamp(value, SimSpeedMin, SimSpeedMax);
        return true;
    }

    /// <summary>
    /// Called when the window is about to be unloaded and the OpenGL context is being destroyed.
    /// </summary>
    /// <remarks>
    /// <para>Thread: Main render thread.</para>
    /// <para>GL State Assumptions: Disposes of the particle system resources if initialization succeeded. Assumes the OpenGL context is still valid for cleanup, but no new GL calls should be made after <c>base.OnUnload()</c>.</para>
    /// </remarks>
    protected override void OnUnload()
    {
        _shaderWatcher?.Dispose();
        _particles?.Dispose();
        base.OnUnload();
    }
}
