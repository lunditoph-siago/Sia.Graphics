using Sia.Shader.Compiler.Model;

namespace Sia.Shader.Compiler.Legalization;

public interface IShaderLayoutEngine
{
    PhysicalStructLayout Legalize(
        ShaderStructType type,
        ShaderAddressSpace addressSpace);
}
