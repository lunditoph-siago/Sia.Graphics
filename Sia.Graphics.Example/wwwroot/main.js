const status = document.querySelector("#status");
const canvas = document.querySelector("canvas");

function present(rgba, width, height) {
    canvas.width = width;
    canvas.height = height;
    const image = new ImageData(width, height);
    rgba.copyTo(new Uint8Array(image.data.buffer));
    canvas.getContext("2d").putImageData(image, 0, 0);
    status.hidden = true;
}

try {
    if (!navigator.gpu) throw new Error("Open this page over HTTPS or localhost in a WebGPU browser.");
    const { dotnet } = await import("./_framework/dotnet.js");
    const { setModuleImports, runMain } = await dotnet.create();
    setModuleImports("main.js", { present });
    const result = await runMain();
    if (result !== 0) throw new Error("Rendering failed. See the console for details.");
} catch (error) {
    status.hidden = false;
    status.textContent = error.message;
    console.error(error);
}
