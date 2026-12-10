using GpuParticleSandbox;
using Xunit;

namespace GpuParticleSandbox.Tests;

public sealed class ShaderSourcePreprocessorTests
{
    private static readonly string Root = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "shader-root"));

    private static string Full(string relative) => Path.GetFullPath(Path.Combine(Root, relative));

    private static string? Read(Dictionary<string, string> files, string fullPath) =>
        files.TryGetValue(fullPath, out string? content) ? content : null;

    [Fact]
    public void ProcessIncludes_ResolvesNestedIncludeRelativeToIncludingFile()
    {
        var files = new Dictionary<string, string>
        {
            [Full("sub/b.glsl")] = "#include \"c.glsl\"\nvoid b() {}",
            [Full("sub/c.glsl")] = "void c() {}",
        };
        const string source = "#include \"sub/b.glsl\"\nvoid main() {}";

        string result = ShaderSourcePreprocessor.ProcessIncludes(
            source, Full("main.comp"), Root, p => Read(files, p));

        Assert.Contains("void c() {}", result);
        Assert.Contains("void b() {}", result);
        Assert.Contains("void main() {}", result);
        Assert.DoesNotContain("#include", result);
    }

    [Fact]
    public void ProcessIncludes_CycleThrowsWithIncludeChain()
    {
        var files = new Dictionary<string, string>
        {
            [Full("a.glsl")] = "#include \"b.glsl\"",
            [Full("b.glsl")] = "#include \"a.glsl\"",
        };
        const string source = "#include \"a.glsl\"";

        var ex = Assert.Throws<InvalidOperationException>(() =>
            ShaderSourcePreprocessor.ProcessIncludes(source, Full("main.comp"), Root, p => Read(files, p)));

        Assert.Contains("cycle", ex.Message);
        Assert.Contains(Full("a.glsl"), ex.Message);
        Assert.Contains(Full("b.glsl"), ex.Message);
    }

    [Fact]
    public void ProcessIncludes_MissingIncludeThrowsDescriptiveException()
    {
        var files = new Dictionary<string, string>();
        const string source = "#include \"missing.glsl\"";

        var ex = Assert.Throws<InvalidOperationException>(() =>
            ShaderSourcePreprocessor.ProcessIncludes(source, Full("main.comp"), Root, p => Read(files, p)));

        Assert.Contains("missing.glsl", ex.Message);
        Assert.Contains("not found", ex.Message);
        Assert.Contains(Full("main.comp"), ex.Message);
    }

    [Fact]
    public void ProcessIncludes_ParentEscapeOutsideRootIsRejected()
    {
        // The resolver would happily return this file, so only the root check can stop it.
        string outside = Path.GetFullPath(Path.Combine(Root, "..", "secret.glsl"));
        var files = new Dictionary<string, string> { [outside] = "void secret() {}" };
        const string source = "#include \"../secret.glsl\"";

        var ex = Assert.Throws<InvalidOperationException>(() =>
            ShaderSourcePreprocessor.ProcessIncludes(source, Full("main.comp"), Root, p => Read(files, p)));

        Assert.Contains("outside the shader root", ex.Message);
        Assert.DoesNotContain("void secret() {}", ex.Message);
    }

    [Fact]
    public void ProcessIncludes_SourceWithoutIncludesIsUnchanged()
    {
        const string source = "#version 430 core\nvoid main() {}\n";

        string result = ShaderSourcePreprocessor.ProcessIncludes(
            source, Full("main.comp"), Root, _ => throw new InvalidOperationException("resolver must not be called"));

        Assert.Equal(source, result);
    }
}
