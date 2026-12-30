const status = document.querySelector("#status");
const canvas = document.querySelector("canvas");
const closed = -1n;

let closing = false;
let frame, finish, previous;

function sampleSize() {
    if (!finish) return;
    const hidden = document.hidden;
    const ratio = devicePixelRatio;
    const width = hidden ? 0 : Math.round(canvas.clientWidth * ratio);
    const height = hidden ? 0 : Math.round(canvas.clientHeight * ratio);
    if (width === previous?.width && height === previous.height) {
        // A DPR change can occur without a CSS resize.
        if (!hidden) frame = requestAnimationFrame(sampleSize);
        return;
    }
    previous = { width, height };
    finish((BigInt(width) << 32n) | BigInt(height));
    finish = undefined;
}

function nextSize() {
    if (closing) return Promise.resolve(closed);
    return new Promise(resolve => {
        finish = resolve;
        sampleSize();
    });
}

function onVisibility() {
    cancelAnimationFrame(frame);
    sampleSize();
}

function stopSampling() {
    cancelAnimationFrame(frame);
    finish?.(closed);
    finish = undefined;
    previous = undefined;
}

function close(event) {
    if (event?.persisted) return;
    closing = true;
    stopSampling();
}

addEventListener("pagehide", close);
document.addEventListener("visibilitychange", onVisibility);

try {
    if (!navigator.gpu) throw new Error("Open this page over HTTPS or localhost in a WebGPU browser.");
    const { dotnet } = await import("./_framework/dotnet.js");
    const { setModuleImports, runMain } = await dotnet.create();
    setModuleImports("main.js", {
        nextSize,
        stopSampling,
        isClosing: () => closing,
        isReactive: () => new URLSearchParams(location.search).has("reactive"),
        ready: () => { status.hidden = true; }
    });
    if (!closing && await runMain() !== 0)
        throw new Error("Rendering failed. See the console for details.");
} catch (error) {
    status.hidden = false;
    status.textContent = error.message;
    console.error(error);
} finally {
    removeEventListener("pagehide", close);
    document.removeEventListener("visibilitychange", onVisibility);
    close();
}
