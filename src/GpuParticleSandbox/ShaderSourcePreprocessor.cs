using System.Text.RegularExpressions;

namespace GpuParticleSandbox;

/// <summary>
/// Handles preprocessing of GLSL shader sources, such as resolving <c>#include</c> directives.
/// </summary>
public static class ShaderSourcePreprocessor
{
    private static readonly Regex IncludeRegex = new(@"#include\s+""([^""]+)""", RegexOptions.Compiled);

    private delegate (string Key, string? Content) IncludeResolver(string requested, string fromKey);

    /// <summary>
    /// Processes <c>#include</c> directives in the shader source. Relative include paths are resolved against
    /// the directory of the file that contains them, and nested includes are expanded recursively.
    /// </summary>
    /// <param name="source">The raw shader source. Null or empty input is returned unchanged.</param>
    /// <param name="sourcePath">Path of the file <paramref name="source"/> was read from. Its directory is the base for
    /// its own relative includes, and the file counts as part of the include chain for cycle detection.</param>
    /// <param name="shaderRoot">Directory that every resolved include must stay inside.</param>
    /// <param name="tryReadFile">Returns the content of a file given its full normalized path, or <c>null</c> if the file does not exist.</param>
    /// <returns>The source with every include inlined.</returns>
    /// <exception cref="ArgumentException">Thrown when <paramref name="sourcePath"/> or <paramref name="shaderRoot"/> is null or empty.</exception>
    /// <exception cref="InvalidOperationException">Thrown when an include resolves outside <paramref name="shaderRoot"/>, is missing,
    /// or forms a cycle. The message names the include chain.</exception>
    public static string ProcessIncludes(string source, string sourcePath, string shaderRoot, Func<string, string?> tryReadFile)
    {
        ArgumentException.ThrowIfNullOrEmpty(sourcePath);
        ArgumentException.ThrowIfNullOrEmpty(shaderRoot);
        ArgumentNullException.ThrowIfNull(tryReadFile);

        if (string.IsNullOrEmpty(source))
            return source;

        string fullSourcePath = Path.GetFullPath(sourcePath);
        string root = Path.GetFullPath(shaderRoot);
        string rootPrefix = root.EndsWith(Path.DirectorySeparatorChar) ? root : root + Path.DirectorySeparatorChar;
        StringComparison comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

        IncludeResolver resolve = (requested, fromKey) =>
        {
            string baseDirectory = Path.GetDirectoryName(fromKey) ?? root;
            string fullPath = Path.GetFullPath(Path.Combine(baseDirectory, requested));
            if (!fullPath.StartsWith(rootPrefix, comparison))
                throw new InvalidOperationException(
                    $"Shader include '{requested}' resolves to '{fullPath}', which is outside the shader root '{root}'. Included from '{fromKey}'.");
            return (fullPath, tryReadFile(fullPath));
        };

        return Expand(source, fullSourcePath, [fullSourcePath], resolve);
    }

    /// <summary>
    /// Processes <c>#include</c> directives in source that was read from <paramref name="sourcePath"/>. The directory
    /// containing that file is used as the shader root, so includes cannot reach outside it.
    /// </summary>
    /// <param name="source">The raw shader source read from <paramref name="sourcePath"/>.</param>
    /// <param name="sourcePath">Path of the file <paramref name="source"/> was read from.</param>
    /// <returns>The source with every include inlined.</returns>
    /// <exception cref="ArgumentException">Thrown when <paramref name="sourcePath"/> is null or empty.</exception>
    /// <exception cref="InvalidOperationException">Thrown when an include is missing, escapes the directory of
    /// <paramref name="sourcePath"/>, or forms a cycle.</exception>
    public static string ProcessIncludesFromFile(string source, string sourcePath)
    {
        ArgumentException.ThrowIfNullOrEmpty(sourcePath);
        string shaderRoot = Path.GetDirectoryName(Path.GetFullPath(sourcePath)) ?? Path.GetFullPath(sourcePath);
        return ProcessIncludes(source, sourcePath, shaderRoot, p => File.Exists(p) ? File.ReadAllText(p) : null);
    }

    /// <summary>
    /// Processes <c>#include</c> directives in the shader source, passing each raw include path to a caller-supplied resolver.
    /// Nested includes are expanded recursively, and their paths are passed to the resolver unchanged, so no base directory is applied.
    /// </summary>
    /// <param name="source">The raw shader source.</param>
    /// <param name="includeResolver">A function that resolves an include path to its source content. Exceptions it throws propagate to the caller.</param>
    /// <returns>The processed shader source with includes inlined.</returns>
    /// <exception cref="InvalidOperationException">Thrown when an include forms a cycle.</exception>
    public static string ProcessIncludes(string source, System.Func<string, string> includeResolver)
    {
        ArgumentNullException.ThrowIfNull(includeResolver);

        if (string.IsNullOrEmpty(source))
            return source;

        IncludeResolver resolve = (requested, _) => (requested, includeResolver(requested));
        return Expand(source, string.Empty, [], resolve);
    }

    private static string Expand(string source, string fromKey, List<string> chain, IncludeResolver resolve)
    {
        return IncludeRegex.Replace(source, match =>
        {
            string requested = match.Groups[1].Value;
            (string key, string? content) = resolve(requested, fromKey);

            if (chain.Contains(key))
                throw new InvalidOperationException($"Shader include cycle: {FormatChain(chain, key)}.");

            if (content is null)
                throw new InvalidOperationException(
                    $"Shader include '{requested}' not found at '{key}'. Include chain: {FormatChain(chain, key)}.");

            chain.Add(key);
            try
            {
                return Expand(content, key, chain, resolve);
            }
            finally
            {
                chain.RemoveAt(chain.Count - 1);
            }
        });
    }

    private static string FormatChain(IEnumerable<string> chain, string next) => string.Join(" -> ", chain.Append(next));
}
