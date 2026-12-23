const status = document.querySelector("#status");
const canvas = document.querySelector("canvas");

let closing = false;
let finish;
addEventListener("pagehide", event => {
    if (event.persisted) return;
    closing = true;
    finish?.(false);
});

function nextFrame() {
    if (closing) return Promise.resolve(false);
    return new Promise(resolve => {
        finish = resolve;
        requestAnimationFrame(() => {
            finish = undefined;
            resolve(!closing);
        });
    });
}

try {
    if (!navigator.gpu) throw new Error("Open this page over HTTPS or localhost in a WebGPU browser.");
    const { dotnet } = await import("./_framework/dotnet.js");
    const { setModuleImports, runMain } = await dotnet.create();
    setModuleImports("main.js", {
        nextFrame,
        width: () => Math.round(canvas.clientWidth * devicePixelRatio),
        height: () => Math.round(canvas.clientHeight * devicePixelRatio),
        isReactive: () => new URLSearchParams(location.search).has("reactive"),
        ready: () => { status.hidden = true; }
    });
    const result = await runMain();
    if (result !== 0) throw new Error("Rendering failed. See the console for details.");
} catch (error) {
    status.hidden = false;
    status.textContent = error.message;
    console.error(error);
}
