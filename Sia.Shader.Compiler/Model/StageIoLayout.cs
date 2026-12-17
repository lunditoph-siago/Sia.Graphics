namespace Sia.Shader.Compiler.Model;

public sealed record StageIoLayout(
    string Name,
    IReadOnlyList<StageIoField> Fields);
