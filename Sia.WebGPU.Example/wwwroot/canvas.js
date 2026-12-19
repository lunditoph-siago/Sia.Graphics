const keys = {
    Space: 32,
    Quote: 39,
    Comma: 44,
    Minus: 45,
    Period: 46,
    Slash: 47,
    Semicolon: 59,
    Equal: 61,
    BracketLeft: 91,
    Backslash: 92,
    BracketRight: 93,
    Backquote: 96,
    IntlBackslash: 161,
    IntlRo: 162,
    Escape: 256,
    Enter: 257,
    Tab: 258,
    Backspace: 259,
    Insert: 260,
    Delete: 261,
    ArrowRight: 262,
    ArrowLeft: 263,
    ArrowDown: 264,
    ArrowUp: 265,
    PageUp: 266,
    PageDown: 267,
    Home: 268,
    End: 269,
    CapsLock: 280,
    ScrollLock: 281,
    NumLock: 282,
    PrintScreen: 283,
    Pause: 284,
    NumpadDecimal: 330,
    NumpadDivide: 331,
    NumpadMultiply: 332,
    NumpadSubtract: 333,
    NumpadAdd: 334,
    NumpadEnter: 335,
    NumpadEqual: 336,
    ShiftLeft: 340,
    ControlLeft: 341,
    AltLeft: 342,
    MetaLeft: 343,
    ShiftRight: 344,
    ControlRight: 345,
    AltRight: 346,
    MetaRight: 347,
    ContextMenu: 348,
};
function keyCode(code) {
    if (/^Key[A-Z]$/.test(code)) return code.charCodeAt(3);
    if (/^Digit[0-9]$/.test(code)) return code.charCodeAt(5);
    if (/^Numpad[0-9]$/.test(code)) return 320 + Number(code.slice(6));
    if (/^F\d+$/.test(code)) return 289 + Number(code.slice(1));
    return keys[code] ?? -1;
}
function modifiers(event) {
    return (
        (event.shiftKey ? 1 : 0) |
        (event.ctrlKey ? 2 : 0) |
        (event.altKey ? 4 : 0) |
        (event.metaKey ? 8 : 0) |
        (event.getModifierState?.("CapsLock") ? 16 : 0) |
        (event.getModifierState?.("NumLock") ? 32 : 0)
    );
}
const inputKinds = {
    move: 0,
    wheel: 1,
    enter: 2,
    exit: 3,
    press: 4,
    release: 5,
    keydown: 6,
    repeat: 7,
    keyup: 8,
    text: 9,
    shader: 10,
};
export function createCanvas(renderScale = () => 1) {
    const container = document.getElementById("canvas-host");
    if (!container) throw new Error("Canvas host is missing");
    document.getElementById("canvas")?.remove();
    const canvas = document.createElement("canvas");
    canvas.id = "canvas";
    canvas.tabIndex = 0;
    canvas.setAttribute("aria-label", "Cornell Box canvas");
    container.append(canvas);
    const state = {
        canvas,
        renderScale,
        frame: [0, 0, 0, 1],
        abort: new AbortController(),
        keys: new Set(),
        buttons: new Set(),
        stopped: false,
        raf: 0,
    };
    const send = (kind, x = 0, y = 0, code = 0, mods = 0) => {
        if (!state.stopped) state.frame.push(inputKinds[kind], x, y, code, mods);
    };
    state.shaderChanged = () => send("shader");
    const button = (value) => (value === 1 ? 2 : value === 2 ? 1 : value);
    const release = () => {
        for (const code of state.keys) send("keyup", 0, 0, code);
        for (const code of state.buttons) send("release", 0, 0, code);
        state.keys.clear();
        state.buttons.clear();
    };
    const callbacks = {
        pointermove(event) {
            const box = canvas.getBoundingClientRect();
            send("move", event.clientX - box.left, event.clientY - box.top);
        },
        pointerdown(event) {
            canvas.focus();
            canvas.setPointerCapture(event.pointerId);
            state.buttons.add(button(event.button));
            send("press", 0, 0, button(event.button), modifiers(event));
        },
        pointerup(event) {
            state.buttons.delete(button(event.button));
            send("release", 0, 0, button(event.button), modifiers(event));
        },
        pointerenter: () => send("enter"),
        pointerleave: () => send("exit"),
        contextmenu: (event) => event.preventDefault(),
        wheel(event) {
            event.preventDefault();
            const factor =
                event.deltaMode === 1 ? 16 : event.deltaMode === 2 ? canvas.clientHeight : 1;
            send("wheel", -event.deltaX * factor, -event.deltaY * factor);
        },
        keydown(event) {
            const code = keyCode(event.code);
            state.keys.add(code);
            send(event.repeat ? "repeat" : "keydown", 0, 0, code, modifiers(event));
            if (!event.ctrlKey && !event.metaKey && !event.altKey && [...event.key].length === 1)
                send("text", 0, 0, event.key.codePointAt(0));
            if (event.code === "Space" || event.code.startsWith("Arrow")) event.preventDefault();
        },
        keyup(event) {
            const code = keyCode(event.code);
            state.keys.delete(code);
            send("keyup", 0, 0, code, modifiers(event));
        },
        blur: release,
        pointercancel: release,
    };
    Object.entries(callbacks).forEach(([name, callback]) =>
        canvas.addEventListener(name, callback, { signal: state.abort.signal, passive: false })
    );
    document.addEventListener(
        "visibilitychange",
        () => {
            if (document.hidden) release();
        },
        { signal: state.abort.signal }
    );
    return state;
}
export function nextCanvasFrame(state) {
    return new Promise((resolve, reject) => {
        if (state.stopped) {
            reject(new Error("Pipeline stopped"));
            return;
        }
        if (state.rejectFrame) {
            reject(new Error("A canvas frame is already pending"));
            return;
        }
        state.rejectFrame = reject;
        const tick = (time) => {
            const box = state.canvas.getBoundingClientRect();
            if (document.hidden || box.width <= 0 || box.height <= 0) {
                state.raf = requestAnimationFrame(tick);
                return;
            }
            const frame = state.frame;
            frame[0] = time;
            frame[1] = box.width;
            frame[2] = box.height;
            frame[3] = (window.devicePixelRatio || 1) * state.renderScale();
            const json = JSON.stringify(frame);
            frame.length = 4;
            state.rejectFrame = null;
            resolve(json);
        };
        state.raf = requestAnimationFrame(tick);
    });
}
export function disposeCanvas(state) {
    if (state.stopped) return;
    state.stopped = true;
    cancelAnimationFrame(state.raf);
    state.abort.abort();
    state.canvas.remove();
    state.rejectFrame?.(new Error("Pipeline stopped"));
    state.rejectFrame = null;
    state.frame.length = 4;
    state.keys.clear();
    state.buttons.clear();
}
