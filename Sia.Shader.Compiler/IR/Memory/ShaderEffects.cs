namespace Sia.Shader.Compiler.Translation.IR;

[Flags]
internal enum ShaderEffects
{
    None = 0, ReadMemory = 1, WriteMemory = 2, UnknownCall = 4, Atomic = 8,
    Synchronization = 16, Convergent = 32, MemoryOrdering = 64, Volatile = 128, Resource = 256, InvocationTermination = 512, HelperDemotion = 1024,
    ReadInvocationState = 2048
}
