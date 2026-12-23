(function (root) {
  const CALL_TIMEOUT_MS = 180000;
  const pending = {};
  let nextId = 1;

  function armTimeout(id) {
    const waiter = pending[id];
    clearTimeout(waiter.timer);
    waiter.timer = setTimeout(() => {
      delete pending[id];
      waiter.reject(new Error("Host call timed out: " + waiter.method));
    }, CALL_TIMEOUT_MS);
  }

  function callHost(method, params, onProgress) {
    if (!(root.chrome && root.chrome.webview && typeof root.chrome.webview.postMessage === "function")) {
      return Promise.reject(new Error("WebView2 host bridge unavailable"));
    }

    const id = String(nextId++);
    return new Promise((resolve, reject) => {
      pending[id] = { resolve, reject, method, onProgress, timer: null };
      armTimeout(id);
      root.chrome.webview.postMessage(JSON.stringify({ id, method, params: params || {} }));
    });
  }

  function onMessage(raw) {
    let data = raw;
    if (typeof raw === "string") {
      try { data = JSON.parse(raw); } catch { return; }
    }
    if (!data || typeof data.id !== "string" || !pending[data.id]) return;
    const waiter = pending[data.id];
    if (data.progress) {
      // A call that still reports progress is alive, however long it takes.
      armTimeout(data.id);
      if (typeof waiter.onProgress === "function") {
        try { waiter.onProgress(data.progress); } catch { /* listeners belong to the caller */ }
      }
      return;
    }
    clearTimeout(waiter.timer);
    delete pending[data.id];
    if (data.ok) waiter.resolve(data.result);
    else waiter.reject(new Error(data.error || "Host call failed"));
  }

  if (root.chrome && root.chrome.webview && typeof root.chrome.webview.addEventListener === "function") {
    root.chrome.webview.addEventListener("message", (event) => onMessage(event.data));
  }

  root.TomorrowOSWindows = { callHost };
})(window);
