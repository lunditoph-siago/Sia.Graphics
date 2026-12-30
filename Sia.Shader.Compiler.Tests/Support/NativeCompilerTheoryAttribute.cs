namespace Sia.Shader.Compiler.Tests.Support;

public sealed class NativeCompilerTheoryAttribute : TheoryAttribute
{
    public NativeCompilerTheoryAttribute(string environmentVariable)
    {
        // Skip only unconfigured tools. An invalid configured path must fail the test.
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(environmentVariable))) {
            Skip = $"Set {environmentVariable} to the native compiler executable.";
        }
    }
}
