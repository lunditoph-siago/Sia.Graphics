using Sia.Shader.Compiler.Tool;

using var stop = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) => {
    e.Cancel = true;
    stop.Cancel();
};
try {
    await ShaderCompilation.RunAsync(BuildRequest.Parse(args), stop.Token);
    return 0;
}
catch (Exception error) {
    Console.Error.WriteLine(error.Message);
    return 1;
}
