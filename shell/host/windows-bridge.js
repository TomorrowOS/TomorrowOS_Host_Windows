(function (root) {
  const pending = {};
  let nextId = 1;

  function callHost(method, params) {
    if (!(root.chrome && root.chrome.webview && typeof root.chrome.webview.postMessage === "function")) {
      return Promise.reject(new Error("WebView2 host bridge unavailable"));
    }

    const id = String(nextId++);
    return new Promise((resolve, reject) => {
      const timer = setTimeout(() => {
        delete pending[id];
        reject(new Error("Host call timed out: " + method));
      }, 180000);
      pending[id] = { resolve, reject, timer };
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
