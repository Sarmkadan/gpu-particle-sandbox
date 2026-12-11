using System;
using System.Collections.Generic;
using System.Text;

namespace GpuParticleSandbox;

/// <summary>
/// Provides validation helpers for GLSL shader source strings.
/// </summary>
public static class ShaderSourceValidator
{
	/// <summary>
	/// Validates a GLSL source string for basic correctness.
	/// </summary>
	/// <param name="glslSource">The GLSL source code to validate.</param>
	/// <returns>A list of validation error messages; empty if the source is valid.</returns>
	public static IReadOnlyList<string> ValidateSource(string glslSource)
	{
		var errors = new List<string>();

		if (string.IsNullOrWhiteSpace(glslSource))
		{
			errors.Add("Source is empty.");
			return errors.AsReadOnly();
		}

		// Comments are not code: blank them out so their contents cannot satisfy or break the checks below.
		string code = StripComments(glslSource);

		// Check for a #version directive. GLSL requires it to be the first non-blank line of the code.
		var lines = code.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
		bool hasVersion = false;
		foreach (var line in lines)
		{
			var trimmed = line.Trim();
			if (trimmed.Length == 0)
			{
				continue;
			}
			// Use ordinal comparison to avoid culture‑sensitive behavior
			hasVersion = trimmed.StartsWith("#version", StringComparison.Ordinal);
			break;
		}
		if (!hasVersion)
		{
			errors.Add("Missing #version directive.");
		}

		// Check for a main() function using ordinal comparison
		if (!code.Contains("main(", StringComparison.Ordinal))
		{
			errors.Add("Missing main() function.");
		}

		// Check for balanced braces
		int balance = 0;
		foreach (char c in code)
		{
			if (c == '{')
			{
				balance++;
			}
			else if (c == '}')
			{
				balance--;
				if (balance < 0)
				{
					errors.Add("Unbalanced braces: more closing braces than opening.");
					break;
				}
			}
		}
		if (balance > 0)
		{
			errors.Add("Unbalanced braces: more opening braces than closing.");
		}

		return errors.AsReadOnly();
	}

	// Replaces // and /* */ comments with whitespace. Line breaks are kept so line structure is unchanged.
	private static string StripComments(string source)
	{
		var result = new StringBuilder(source.Length);
		int i = 0;
		while (i < source.Length)
		{
			if (source[i] == '/' && i + 1 < source.Length && source[i + 1] == '/')
			{
				// Line comment: skip up to, but not including, the line break.
				int end = source.IndexOfAny(new[] { '\r', '\n' }, i);
				i = end < 0 ? source.Length : end;
			}
			else if (source[i] == '/' && i + 1 < source.Length && source[i + 1] == '*')
			{
				// Block comment: skip through the closing */ (or to the end if unterminated).
				int close = source.IndexOf("*/", i + 2, StringComparison.Ordinal);
				int stop = close < 0 ? source.Length : close + 2;
				for (; i < stop; i++)
				{
					result.Append((source[i] == '\r' || source[i] == '\n') ? source[i] : ' ');
				}
			}
			else
			{
				result.Append(source[i]);
				i++;
			}
		}
		return result.ToString();
	}
}
