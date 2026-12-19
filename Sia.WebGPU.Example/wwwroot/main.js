import { dotnet } from "./_framework/dotnet.js";
import { createCanvas, nextCanvasFrame, disposeCanvas } from "./canvas.js";
import { createUi } from "./ui.js";

const ui = createUi();

async function loadBinary(path) {
    const response = await fetch(path);
    if (!response.ok) {
        throw new Error(`Unable to load "${path}": ${response.status} ${response.statusText}`);
    }
    return new Uint8Array(await response.arrayBuffer());
}

async function loadShaderInputs() {
    const [assembly, intrinsics] = await Promise.all([
        loadBinary("shaders/Sia.WebGPU.Example.Browser.bin"),
        loadBinary("shaders/Sia.Shader.bin"),
    ]);
    return { assembly, intrinsics };
}

function createErrorReporter(onError) {
    const state = { overlay: null };
    return (message) => {
        onError(message);
        if (!state.overlay) {
            state.overlay = document.createElement("pre");
            state.overlay.id = "error-overlay";
            state.overlay.setAttribute("role", "alert");
            state.overlay.setAttribute("aria-live", "assertive");
            document.body.appendChild(state.overlay);
        }

        state.overlay.append(message + "\n\n");
        state.overlay.scrollTop = state.overlay.scrollHeight;
    };
}

function formatErrorValue(value) {
    if (value instanceof Error) {
        return value.stack ?? `${value.name}: ${value.message}`;
    }
    if (typeof value === "string") {
        return value;
    }

    try {
        return JSON.stringify(value, null, 2) ?? String(value);
    } catch {
        return String(value);
    }
}

const originalConsoleError = console.error.bind(console);
const reportError = createErrorReporter(ui.callbacks.onError);
console.error = (...values) => {
    originalConsoleError(...values);
    reportError("[console.error] " + values.map(formatErrorValue).join(" "));
};

window.addEventListener("error", (e) => {
    reportError("[error] " + (e.error?.stack ?? e.message));
});

window.addEventListener("unhandledrejection", (e) => {
    reportError("[unhandledrejection] " + formatErrorValue(e.reason));
});

try {
    if (!navigator.gpu)
        throw new Error("WebGPU is unavailable. Use a browser and device with WebGPU support.");
    dotnet.withConfig({ pthreadPoolInitialSize: 12 });
    dotnet.withModuleConfig({ onDownloadResourceProgress: ui.callbacks.onProgress });
    const { runMain, Module, setModuleImports } = await dotnet.create();

    Module.print = console.log;
    Module.printErr = (line) => console.error("[stderr]", line);
    setModuleImports("main.js", {
        loadShaderInputs,
        createCanvas: () => {
            ui.callbacks.onLoading("creating renderer");
            const canvas = createCanvas(ui.renderScale);
            ui.callbacks.onShaderChange = canvas.shaderChanged;
            return canvas;
        },
        nextCanvasFrame,
        disposeCanvas: (canvas) => {
            ui.callbacks.onShaderChange = undefined;
            disposeCanvas(canvas);
        },
        canvasPresentation: () => ui.state.canvas,
        shaderFormat: () => ui.state.shader,
        setShaderFormat: (value) => ui.callbacks.onModeChange("shader", value),
        setTitle: (title) => {
            document.title = title;
            ui.callbacks.onReady();
        },
    });

    await runMain();
} catch (err) {
    console.error("[startup]", err);
}
