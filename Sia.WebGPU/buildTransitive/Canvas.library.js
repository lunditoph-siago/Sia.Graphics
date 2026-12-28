addToLibrary({
    $siaGraphicsCanvasBridge__deps: ['$GL'],
    $siaGraphicsCanvasBridge__postset: `
        globalThis.__siaGraphicsNextTurn ??= () => new Promise(resolve => setTimeout(resolve, 0));
#if PTHREADS
        if (typeof document !== 'undefined') addEventListener('pagehide', function onPageHide(event) {
            if (event.persisted) return;
            removeEventListener('pagehide', onPageHide);
            siaGraphicsCanvasBridge.pageClosed = true;
        });
#endif
    `,
    $siaGraphicsCanvasBridge: {
        devices: new Map(), observers: new WeakMap(), hosts: new Map(), nextToken: 0, initialized: false,
#if PTHREADS
        // Transferring a DOM canvas is irreversible. Only the active surface owns the GL selector.
        transfers: new WeakMap(), canvases: new Map(), nextCanvas: 0,
#endif
        release(id, token) {
            const record = this.devices.get(id);
            if (!record || record.token !== token) return;
            record.closed = true;
            record.port?.close();
            if (--record.observer.users === 0) {
                record.device.removeEventListener('uncapturederror', record.observer.listener);
                this.observers.delete(record.device);
            }
            this.devices.delete(id);
#if OFFSCREENCANVAS_SUPPORT
            delete GL.offscreenCanvases[id];
#endif
        },
    },
    siaGraphicsFindCanvas__sig: 'ip',
    siaGraphicsFindCanvas__deps: ['$UTF8ToString'],
    siaGraphicsFindCanvas: (selector) =>
        typeof document !== 'undefined' && document.getElementById(UTF8ToString(selector).slice(1)) instanceof HTMLCanvasElement ? 1 : 0,
    siaGraphicsInitCanvasWorker__sig: 'i',
    siaGraphicsInitCanvasWorker__deps: ['$siaGraphicsCanvasBridge', '$GL'],
    siaGraphicsInitCanvasWorker: () => {
#if PTHREADS
        if (!ENVIRONMENT_IS_PTHREAD) return 0;
        if (siaGraphicsCanvasBridge.initialized) return 1;
        siaGraphicsCanvasBridge.initialized = true;
        self.addEventListener('message', (event) => {
            const { siaGraphicsCanvas: action, id, token, canvas, key, port, error, closed } = event.data;
            if (action !== 'bind' && action !== 'forget') return;
            event.stopImmediatePropagation();
            const canvases = siaGraphicsCanvasBridge.canvases;
            if (action === 'forget') { canvases.delete(key); return; }
            // A cancellation can beat the transfer message. Preserve the canvas for a retry.
            if (canvas) canvases.set(key, canvas);
            const record = siaGraphicsCanvasBridge.devices.get(id);
            if (!record || record.token !== token) { port?.close(); return; }
            if (closed) { record.closed = true; return; }
            if (error) { record.error ||= error; return; }
            record.port = port;
            if (key) {
                const offscreenCanvas = canvases.get(key);
                if (!offscreenCanvas) { record.error = 'Transferred canvas is unavailable'; return; }
                GL.offscreenCanvases[id] = { id, offscreenCanvas };
            } else {
                port.onmessage = event => { record.error ||= event.data.error; };
            }
            record.ready = true;
        }, true);
        return 1;
#else
        return 0;
#endif
    },
    siaGraphicsBindCanvasMain__sig: 'vppii',
    siaGraphicsBindCanvasMain__proxy: 'async',
    siaGraphicsBindCanvasMain__deps: ['$siaGraphicsCanvasBridge', '$UTF8ToString', 'free'
#if PTHREADS
        , '$PThread'
#endif
    ],
    siaGraphicsBindCanvasMain: (selector, thread, readback, token) => {
        const id = UTF8ToString(selector).slice(1);
        const worker =
#if PTHREADS
            PThread.pthreads[thread];
#else
            undefined;
#endif
        let channel;
        try {
            if (!worker) throw new Error('Render Worker is unavailable');
            // The page can close while the asynchronous bind is queued on the main thread.
            if (siaGraphicsCanvasBridge.pageClosed) {
                worker.postMessage({ siaGraphicsCanvas: 'bind', id, token, closed: true });
                return;
            }
            if (siaGraphicsCanvasBridge.hosts.has(id)) throw new Error('Canvas already has a render target');
            const canvas = document.getElementById(id);
            if (!(canvas instanceof HTMLCanvasElement)) throw new Error('Canvas was not found: ' + id);
            channel = new MessageChannel();
            const owner = { token, thread, port: channel.port1, canvas, context: null, image: null };
            if (readback) {
                owner.context = canvas.getContext('2d', { alpha: false });
                if (!owner.context) throw new Error('Ordinary canvas context is unavailable');
                channel.port1.onmessage = (event) => {
                    if (siaGraphicsCanvasBridge.hosts.get(id) !== owner) return;
                    try {
                        const { pixels, width, height } = event.data;
                        if (canvas.width !== width) canvas.width = width;
                        if (canvas.height !== height) canvas.height = height;
                        if (owner.image?.width !== width || owner.image.height !== height)
                            owner.image = new ImageData(width, height);
                        owner.image.data.set(pixels);
                        owner.context.putImageData(owner.image, 0, 0);
                    } catch (error) {
                        owner.port.postMessage({ error: error.message || String(error) });
                    }
                };
                worker.postMessage({ siaGraphicsCanvas: 'bind', id, token, port: channel.port2 }, [channel.port2]);
            } else {
                if (!canvas.transferControlToOffscreen) throw new Error('OffscreenCanvas is unavailable');
                const bridge = siaGraphicsCanvasBridge;
                let transfer = bridge.transfers.get(canvas);
                if (!transfer) {
                    transfer = { worker, key: ++bridge.nextCanvas, canvas: canvas.transferControlToOffscreen() };
                    bridge.transfers.set(canvas, transfer);
                    bridge.cleanup ??= new FinalizationRegistry(({ worker, key }) =>
                        worker.postMessage({ siaGraphicsCanvas: 'forget', key }));
                    bridge.cleanup.register(canvas, { worker, key: transfer.key });
                }
                if (transfer.worker !== worker)
                    throw new Error('Canvas belongs to another Worker. Use a new HTML canvas.');
                const { key, canvas: offscreen } = transfer;
                worker.postMessage({ siaGraphicsCanvas: 'bind', id, token, key, canvas: offscreen, port: channel.port2 },
                    offscreen ? [offscreen, channel.port2] : [channel.port2]);
                transfer.canvas = null;
            }
            siaGraphicsCanvasBridge.hosts.set(id, owner);
        } catch (error) {
            channel?.port1.close(); channel?.port2.close();
            worker?.postMessage({ siaGraphicsCanvas: 'bind', id, token, error: error.message });
        }
        finally { _free(selector); }
    },
    siaGraphicsDetachCanvasMain__sig: 'vppi',
    siaGraphicsDetachCanvasMain__proxy: 'async',
    siaGraphicsDetachCanvasMain__deps: ['$siaGraphicsCanvasBridge', '$UTF8ToString', 'free'],
    siaGraphicsDetachCanvasMain: (selector, thread, token) => {
        try {
            const id = UTF8ToString(selector).slice(1);
            const owner = siaGraphicsCanvasBridge.hosts.get(id);
            if (!owner || owner.token !== token || owner.thread !== thread) return;
            owner.port.close();
            siaGraphicsCanvasBridge.hosts.delete(id);
        }
        finally { _free(selector); }
    },
    siaGraphicsObserveDevice__sig: 'ipp',
    siaGraphicsObserveDevice__deps: ['$siaGraphicsCanvasBridge', '$UTF8ToString', '$WebGPU'],
    siaGraphicsObserveDevice: (selector, handle) => {
        const id = UTF8ToString(selector).slice(1);
        if (siaGraphicsCanvasBridge.devices.has(id)) return 0;
        const device = WebGPU.getJsObject(handle);
        let observer = siaGraphicsCanvasBridge.observers.get(device);
        if (!observer) {
            // Device loss has a separate, persistent native callback. Report a transient
            // diagnostic once per device even when several canvases share that device.
            observer = { users: 0, error: '' };
            observer.listener = (event) => { observer.error ||= event.error.message; };
            device.addEventListener('uncapturederror', observer.listener);
            siaGraphicsCanvasBridge.observers.set(device, observer);
        }
        ++observer.users;
        const record = { device, observer, token: ++siaGraphicsCanvasBridge.nextToken,
            error: '', closed: false, ready: false, pending: false, port: null };
        siaGraphicsCanvasBridge.devices.set(id, record);
        return record.token;
    },
    siaGraphicsCanvasReady__sig: 'ip',
    siaGraphicsCanvasReady__deps: ['$siaGraphicsCanvasBridge', '$UTF8ToString'],
    siaGraphicsCanvasReady: (selector) => {
        const record = siaGraphicsCanvasBridge.devices.get(UTF8ToString(selector).slice(1));
        return record?.closed ? -1 : record?.ready ? 1 : 0;
    },
    siaGraphicsTakeCanvasError__sig: 'pp',
    siaGraphicsTakeCanvasError__deps: ['$siaGraphicsCanvasBridge', '$UTF8ToString', '$stringToNewUTF8'],
    siaGraphicsTakeCanvasError: (selector) => {
        const record = siaGraphicsCanvasBridge.devices.get(UTF8ToString(selector).slice(1));
        if (!record) return 0;
        const source = record.error ? record : record.observer;
        if (!source.error) return 0;
        const error = stringToNewUTF8(source.error);
        source.error = '';
        return error;
    },
    siaGraphicsReadPixels__sig: 'vppiii',
    siaGraphicsReadPixels__deps: ['$siaGraphicsCanvasBridge', '$UTF8ToString', '$WebGPU', '$runtimeKeepalivePush', '$runtimeKeepalivePop'],
    siaGraphicsReadPixels: (selector, buffer, width, height, stride) => {
        const record = siaGraphicsCanvasBridge.devices.get(UTF8ToString(selector).slice(1));
        const source = WebGPU.getJsObject(buffer);
        record.pending = true;
        runtimeKeepalivePush();
        Promise.resolve().then(() => source.mapAsync(GPUMapMode.READ, 0, stride * height)).then(() => {
            try {
                if (record.closed) return;
                const mapped = new Uint8Array(source.getMappedRange(0, stride * height));
                const pixels = new Uint8Array(width * height * 4);
                for (let row = 0; row < height; row++)
                    pixels.set(mapped.subarray(row * stride, row * stride + width * 4), row * width * 4);
                for (let alpha = 3; alpha < pixels.length; alpha += 4) pixels[alpha] = 255;
                record.port.postMessage({ pixels, width, height }, [pixels.buffer]);
            } finally { source.unmap(); }
        }).catch((error) => {
            if (!record.closed) record.error ||= error.message;
        }).finally(() => { record.pending = false; runtimeKeepalivePop(); });
    },
    siaGraphicsPixelsPending__sig: 'ip',
    siaGraphicsPixelsPending__deps: ['$siaGraphicsCanvasBridge', '$UTF8ToString'],
    siaGraphicsPixelsPending: (selector) =>
        siaGraphicsCanvasBridge.devices.get(UTF8ToString(selector).slice(1))?.pending ? 1 : 0,
    siaGraphicsReleaseCanvas__sig: 'vpi',
    siaGraphicsReleaseCanvas__deps: ['$siaGraphicsCanvasBridge', '$UTF8ToString'],
    siaGraphicsReleaseCanvas: (selector, token) =>
        siaGraphicsCanvasBridge.release(UTF8ToString(selector).slice(1), token),
});
