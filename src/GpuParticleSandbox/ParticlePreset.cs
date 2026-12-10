using System.Text.Json;
using System.Text.Json.Serialization;
using OpenTK.Mathematics;

namespace GpuParticleSandbox;

/// <summary>
/// Represents a saved preset for particle system configuration.
/// </summary>
public readonly record struct ParticlePreset
{
    /// <summary>
    /// Particle count in the system
    /// </summary>
    public int ParticleCount { get; init; }

    /// <summary>
    /// <see cref="ColorMode"/> enum value: 0 = Velocity, 1 = Age, 2 = Uniform. This is not the shader index.
    /// </summary>
    public int ColorMode { get; init; }

    /// <summary>
    /// Emitter shape type
    /// </summary>
    public ParticleSystem.EmitterShape Shape { get; init; }

    /// <summary>
    /// Emitter parameters (shape-specific)
    /// </summary>
    [JsonConverter(typeof(Vector2JsonConverter))]
    public Vector2 EmitterParams { get; init; }

    /// <summary>
    /// Simulation speed multiplier
    /// </summary>
    public float SimulationSpeed { get; init; }

    /// <summary>
    /// Gravity well strength
    /// </summary>
    public float WellStrength { get; init; }

    /// <summary>
    /// Gravity well radius
    /// </summary>
    public float WellRadius { get; init; }

    /// <summary>
    /// Whether the simulation is paused
    /// </summary>
    public bool IsPaused { get; init; }

    /// <summary>
    /// Default preset with reasonable values
    /// </summary>
    public static ParticlePreset Default => new ParticlePreset
    {
        ParticleCount = 100_000,
        ColorMode = 0,
        Shape = ParticleSystem.EmitterShape.Point,
        EmitterParams = Vector2.Zero,
        SimulationSpeed = 1.0f,
        WellStrength = 0.15f,
        WellRadius = 0.0f,
        IsPaused = false
    };

    /// <summary>
    /// Shared by <see cref="Save"/> and <see cref="TryParse"/> so the file format is symmetric.
    /// Property names are camelCase on write and matched case-insensitively on read.
    /// </summary>
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    /// <summary>
    /// Saves the preset to a JSON file
    /// </summary>
    /// <param name="preset">The preset to save</param>
    /// <param name="filePath">Path to the presets file</param>
    public static void Save(ParticlePreset preset, string filePath)
    {
        var json = JsonSerializer.Serialize(preset, SerializerOptions);
        File.WriteAllText(filePath, json);
    }

    /// <summary>
    /// Loads a preset from a JSON file. Use <see cref="TryLoad"/> to find out why a load failed.
    /// </summary>
    /// <param name="filePath">Path to the presets file</param>
    /// <returns>The loaded preset, or <see cref="Default"/> if the file is missing or invalid.</returns>
    public static ParticlePreset Load(string filePath)
    {
        TryLoad(filePath, out ParticlePreset preset, out _);
        return preset;
    }

    /// <summary>
    /// Tries to load a preset from a JSON file.
    /// </summary>
    /// <param name="filePath">Path to the presets file</param>
    /// <param name="preset">The loaded preset on success; <see cref="Default"/> when the file is missing, unreadable or malformed.</param>
    /// <param name="error">A message describing the failure, or null on success.</param>
    /// <returns>true if the file was read and parsed; otherwise false.</returns>
    public static bool TryLoad(string filePath, out ParticlePreset preset, out string? error)
    {
        if (!File.Exists(filePath))
        {
            preset = Default;
            error = $"Preset file not found: {filePath}";
            return false;
        }

        try
        {
            return TryParse(File.ReadAllText(filePath), out preset, out error);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            preset = Default;
            error = ex.Message;
            return false;
        }
    }

    /// <summary>
    /// Parses preset JSON text without touching the file system.
    /// </summary>
    /// <param name="json">A JSON object in the format written by <see cref="Save"/>.</param>
    /// <param name="preset">The parsed preset on success; <see cref="Default"/> otherwise.</param>
    /// <param name="error">A message describing the parse failure, or null on success.</param>
    /// <returns>true if <paramref name="json"/> is a JSON object that deserializes; otherwise false.</returns>
    internal static bool TryParse(string json, out ParticlePreset preset, out string? error)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            // "null" deserializes to a zeroed struct, which is indistinguishable from a real preset, so reject it here.
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                preset = Default;
                error = "Preset JSON must be an object.";
                return false;
            }

            preset = document.RootElement.Deserialize<ParticlePreset>(SerializerOptions);
            error = null;
            return true;
        }
        catch (JsonException ex)
        {
            preset = Default;
            error = ex.Message;
            return false;
        }
    }

    /// <summary>
    /// Creates a preset from the current system state
    /// </summary>
    public static ParticlePreset FromSystem(
        int particleCount,
        int colorMode,
        ParticleSystem.EmitterShape shape,
        Vector2 emitterParams,
        float simulationSpeed,
        float wellStrength,
        float wellRadius,
        bool isPaused)
    {
        return new ParticlePreset
        {
            ParticleCount = particleCount,
            ColorMode = colorMode,
            Shape = shape,
            EmitterParams = emitterParams,
            SimulationSpeed = simulationSpeed,
            WellStrength = wellStrength,
            WellRadius = wellRadius,
            IsPaused = isPaused
        };
    }

    /// <summary>
    /// Serializes <see cref="Vector2"/> as <c>{"x": ..., "y": ...}</c>. System.Text.Json ignores
    /// the public fields <c>X</c>/<c>Y</c> that OpenTK uses, so without this the value is lost.
    /// </summary>
    private sealed class Vector2JsonConverter : JsonConverter<Vector2>
    {
        private readonly record struct Components(float X, float Y);

        public override Vector2 Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            var components = JsonSerializer.Deserialize<Components>(ref reader, options);
            return new Vector2(components.X, components.Y);
        }

        public override void Write(Utf8JsonWriter writer, Vector2 value, JsonSerializerOptions options)
        {
            JsonSerializer.Serialize(writer, new Components(value.X, value.Y), options);
        }
    }
}