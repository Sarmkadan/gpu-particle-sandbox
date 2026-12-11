using System.IO;
using System.Runtime.CompilerServices;
using GpuParticleSandbox;
using Xunit;

namespace GpuParticleSandbox.Tests;

public sealed class ShaderSourceValidatorTests
{
    private const string MissingVersion = "Missing #version directive.";
    private const string MissingMain = "Missing main() function.";
    private const string MoreClosing = "Unbalanced braces: more closing braces than opening.";
    private const string MoreOpening = "Unbalanced braces: more opening braces than closing.";

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   \r\n\t  ")]
    public void EmptyOrWhitespaceSource_ReturnsOnlyEmptyError(string? source)
    {
        var errors = ShaderSourceValidator.ValidateSource(source!);

        Assert.Equal(new[] { "Source is empty." }, errors);
    }

    [Theory]
    [InlineData("particles.comp")]
    [InlineData("particles.vert")]
    [InlineData("particles.frag")]
    public void ShippedShader_ValidatesWithoutErrors(string fileName)
    {
        string path = Path.Combine(ShadersDirectory(), fileName);
        string source = File.ReadAllText(path);

        var errors = ShaderSourceValidator.ValidateSource(source);

        Assert.Empty(errors);
    }

    [Fact]
    public void MissingVersion_IsReported()
    {
        var errors = ShaderSourceValidator.ValidateSource("void main() {}");

        Assert.Equal(new[] { MissingVersion }, errors);
    }

    [Theory]
    [InlineData("// #version 430\nvoid main() {}")]
    [InlineData("/* #version 430 */\nvoid main() {}")]
    public void VersionOnlyInsideComment_IsReported(string source)
    {
        var errors = ShaderSourceValidator.ValidateSource(source);

        Assert.Equal(new[] { MissingVersion }, errors);
    }

    [Fact]
    public void VersionAfterCode_IsReported()
    {
        // GLSL requires #version before any other statement, so a late directive is an error.
        var errors = ShaderSourceValidator.ValidateSource("void main() {}\n#version 430");

        Assert.Equal(new[] { MissingVersion }, errors);
    }

    [Fact]
    public void VersionAfterOnlyCommentsAndBlankLines_IsAccepted()
    {
        const string source = "// header\n/* multi\n line */\n\n   \n#version 430 core\nvoid main() {}";

        var errors = ShaderSourceValidator.ValidateSource(source);

        Assert.Empty(errors);
    }

    [Fact]
    public void MissingMain_IsReported()
    {
        var errors = ShaderSourceValidator.ValidateSource("#version 430\nvoid run() {}");

        Assert.Equal(new[] { MissingMain }, errors);
    }

    [Theory]
    [InlineData("// void main() {}")]
    [InlineData("/* void main() {} */")]
    public void MainOnlyInsideComment_IsReported(string commentedMain)
    {
        var errors = ShaderSourceValidator.ValidateSource("#version 430\n" + commentedMain);

        Assert.Equal(new[] { MissingMain }, errors);
    }

    [Fact]
    public void ClosingBraceBeforeOpening_ReportsMoreClosingExactlyOnce()
    {
        var errors = ShaderSourceValidator.ValidateSource("#version 430\nvoid main() }{");

        Assert.Equal(new[] { MoreClosing }, errors);
    }

    [Fact]
    public void UnclosedBrace_ReportsMoreOpening()
    {
        var errors = ShaderSourceValidator.ValidateSource("#version 430\nvoid main() {");

        Assert.Equal(new[] { MoreOpening }, errors);
    }

    [Fact]
    public void BracesInsideComments_DoNotCountTowardBalance()
    {
        const string source = "#version 430\n// }\n/* { */\nvoid main() {}\n// {\n/* } */";

        var errors = ShaderSourceValidator.ValidateSource(source);

        Assert.Empty(errors);
    }

    private static string ShadersDirectory([CallerFilePath] string thisFile = "")
    {
        // This file lives in tests/GpuParticleSandbox.Tests; the shaders live in the main project.
        string testsDir = Path.GetDirectoryName(thisFile)!;
        return Path.GetFullPath(Path.Combine(testsDir, "..", "..", "src", "GpuParticleSandbox", "Shaders"));
    }
}
