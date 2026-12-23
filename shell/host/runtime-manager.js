(function (root) {
  const SOURCE_KEY = "tomorrowos.runtimeSource";
  const OPEN_SETUP_KEY = "tomorrowos.openRuntimeSetup";
  const APP_SOURCE_KEY = "tomorrowos.appSource";
  const FILES = [
    "runtime-config.js",
    "runtime/version.js",
    "runtime/manifest.js",
    "runtime/state.js",
    "runtime/zip-extract.js",
    "runtime/update-manager.js",
    "runtime/pairing-session.js",
    "runtime/cms-commands.js",
    "runtime/platform-bridge.js",
    "runtime/source-setup.js",
    "runtime/bootstrap.js"
  ];

  const RT = root.TomorrowOSRuntime || {};
  let busy = false;

  function config() {
    return root.TOMORROWOS_HOST_CONFIG || {};
  }

  function defaultRuntimeUrl() {
    return String(config().defaultRuntimeUrl || "https://tmr.sh/runtime").trim();
  }

  function bundledVersion() {
    return String(config().bundledRuntimeVersion || "1.2.3").trim();
  }

  function readJson(key) {
    try {
      const parsed = JSON.parse(localStorage.getItem(key) || "null");
      return parsed && typeof parsed === "object" ? parsed : null;
    } catch {
      return null;
    }
  }

  function writeJson(key, value) {
    localStorage.setItem(key, JSON.stringify(value));
  }

  function readSource() {
    const parsed = readJson(SOURCE_KEY);
    return {
      decided: parsed?.decided === true,
      sourceUrl: typeof parsed?.sourceUrl === "string" ? parsed.sourceUrl.trim() : ""
    };
  }

  function writeSource(sourceUrl) {
    const next = { decided: true, sourceUrl: String(sourceUrl || "").trim() };
    writeJson(SOURCE_KEY, next);
    return next;
  }

  function readInstall() {
    const parsed = readJson("tomorrowos.runtimeInstall");
    if (!parsed || typeof parsed.rootUrl !== "string" || typeof parsed.bootstrapPath !== "string") return null;
    return parsed;
  }

  function writeInstall(record) {
    writeJson("tomorrowos.runtimeInstall", record);
  }

  function parseSemver(value) {
    const match = String(value || "").trim().replace(/^v/i, "").match(/^(\d+)\.(\d+)\.(\d+)$/);
    if (!match) return null;
    return [Number(match[1]), Number(match[2]), Number(match[3])];
  }

  function isNewerVersion(remoteVersion, localVersion) {
    const remote = String(remoteVersion || "").trim();
    const local = String(localVersion || "").trim();
    if (!remote) return false;
    if (!local) return true;
    if (remote === local) return false;
    const remoteSemver = parseSemver(remote);
    const localSemver = parseSemver(local);
    if (remoteSemver && localSemver) {
      for (let i = 0; i < 3; i += 1) {
        if (remoteSemver[i] !== localSemver[i]) return remoteSemver[i] > localSemver[i];
      }
      return false;
    }
    return true;
  }

  function resolveManifestUrl(raw) {
    const value = String(raw || "").trim();
    if (!value) return null;
    let url;
    try { url = new URL(value); } catch { return null; }
    if (url.protocol !== "http:" && url.protocol !== "https:") return null;
    if (/\.json$/i.test(url.pathname)) return url.href;
    if (!url.pathname.endsWith("/")) url.pathname += "/";
    return new URL("manifest.json", url).href;
  }

  function uncachedUrl(url) {
    const next = new URL(url);
    next.searchParams.set("tomorrowos", String(Date.now()));
    return next.href;
  }

  function normalizeManifest(data, manifestUrl) {
    if (!data || typeof data !== "object" || Array.isArray(data)) throw new Error("Runtime manifest must be a JSON object");
    const version = String(data.version || "").trim();
    const packageValue = String(data.packageUrl || "").trim();
    if (!version || version.length > 64 || /[\\/\s]/.test(version)) throw new Error("Runtime manifest version is missing or invalid");
    if (!packageValue) throw new Error("Runtime manifest packageUrl is missing");
    let packageUrl;
    try { packageUrl = new URL(packageValue, manifestUrl).href; } catch {
      throw new Error("Runtime manifest packageUrl is not a valid URL");
    }
    if (!/^https?:/i.test(packageUrl)) throw new Error("Runtime manifest packageUrl must be an http(s) URL");
    if (!/\.(zip|wgt)(\?|#|$)/i.test(packageUrl)) throw new Error("Runtime manifest packageUrl must point to a .zip or .wgt package");
    return { appId: String(data.appId || "runtime").trim() || "runtime", version, packageUrl, manifestUrl };
  }

  async function fetchManifestOnce(sourceUrl, timeoutMs) {
    const manifestUrl = resolveManifestUrl(sourceUrl);
    if (!manifestUrl) throw new Error("Runtime address must be an http(s) URL");
    const controller = typeof AbortController === "function" ? new AbortController() : null;
    const timer = setTimeout(() => { try { controller?.abort(); } catch { /* ignore */ } }, timeoutMs);
    try {
      const response = await fetch(uncachedUrl(manifestUrl), {
        cache: "no-store",
        headers: { "Cache-Control": "no-cache", Pragma: "no-cache" },
        signal: controller ? controller.signal : undefined
      });
      if (!response || !response.ok) throw new Error(`Runtime manifest request failed (${response ? response.status : "no response"})`);
      return normalizeManifest(await response.json(), manifestUrl);
    } catch (err) {
      if (err && (err.name === "AbortError" || /abort/i.test(String(err.message || "")))) {
        throw new Error("Runtime manifest request timed out");
      }
      throw err;
    } finally {
      clearTimeout(timer);
    }
  }

  function wait(ms) {
    return new Promise((resolve) => setTimeout(resolve, ms));
  }

  function installRecord(sourceUrl, record, retireRoot) {
    return {
      sourceUrl,
      version: record.version,
      rootPath: record.rootPath,
      bootstrapPath: record.bootstrapPath,
      rootUrl: record.rootUrl,
      retireRoot: retireRoot && retireRoot !== record.rootPath ? retireRoot : ""
    };
  }

  function brandingOf(launcher) {
    return (launcher && launcher.branding) || {};
  }

  function paintBranding(launcher) {
    const branding = brandingOf(launcher);
    const name = branding.appName || "TomorrowOS";
    const title = document.getElementById("runtimeStatusTitle");
    if (title && document.documentElement.dataset.runtime === "status") title.textContent = name;
    const support = document.getElementById("bootSupport");
    const pairing = document.getElementById("bootPairing");
    const logo = document.getElementById("bootLogo");
    if (support) support.textContent = branding.supportText || "";
    if (pairing) {
      pairing.textContent = [branding.pairingHeadline, branding.pairingInstructions].filter(Boolean).join(" — ");
    }
    if (logo) {
      if (branding.logoUrl) {
        logo.hidden = false;
        logo.src = branding.logoUrl;
        logo.alt = name;
      } else {
        logo.hidden = true;
        logo.removeAttribute("src");
      }
    }
  }

  function setStatus(message, detail) {
    const launcher = root.TOMORROWOS_LAUNCHER || {};
    const title = document.getElementById("runtimeStatusTitle");
    const body = document.getElementById("runtimeStatusMessage");
    const extra = document.getElementById("runtimeStatusDetail");
    if (title) title.textContent = brandingOf(launcher).appName || "TomorrowOS";
    if (body) body.textContent = message || "";
    if (extra) extra.textContent = detail || "";
    paintBranding(launcher);
  }

  function showStatus(message, detail) {
    document.documentElement.dataset.runtime = "status";
    document.documentElement.removeAttribute("data-host-setup");
    setStatus(message, detail);
  }

  function canDownloadRuntime() {
    return !!(root.chrome && root.chrome.webview && typeof RT.installRuntimePackage === "function");
  }

  function applyRuntimeBranding() {
    const branding = brandingOf(root.TOMORROWOS_LAUNCHER);
    const cfg = root.TOMORROWOS_RUNTIME_CONFIG;
    if (cfg && branding.appName) cfg.shellName = branding.appName;
  }

  function patchAppSourcePersistence() {
    if (typeof RT.writeAppSource !== "function" || RT.writeAppSource.__windowsHost) return;
    const original = RT.writeAppSource;
    function wrapped(source) {
      const next = original(source);
      const runtimeUrl = readSource().sourceUrl || "";
      root.TomorrowOSWindows.callHost("host.setLauncher", {
        runtimeUrl,
        appSourceUrl: next.sourceUrl || "",
        useBuiltinApp: !next.sourceUrl,
        replaceBranding: false
      }).catch(() => {});
      return next;
    }
    wrapped.__windowsHost = true;
    RT.writeAppSource = wrapped;
  }

  function unbindHostSetup() {
    for (const id of ["sourceSaveBtn", "sourceBuiltinBtn"]) {
      const el = document.getElementById(id);
      if (!el || !el.parentNode) continue;
      const fresh = el.cloneNode(true);
      fresh.disabled = false;
      delete fresh.dataset.bound;
      el.parentNode.replaceChild(fresh, el);
    }
  }

  function loadScripts(base) {
    unbindHostSetup();
    const normalized = String(base || "").endsWith("/") ? String(base || "") : `${base}/`;
    const link = document.createElement("link");
    link.rel = "stylesheet";
    link.href = `${normalized}runtime/shell.css`;
    document.head.appendChild(link);
    let index = 0;
    const next = () => {
      if (index >= FILES.length) return;
      const script = document.createElement("script");
      script.src = normalized + FILES[index];
      index += 1;
      script.onload = () => {
        if (script.src.indexOf("runtime-config.js") >= 0) applyRuntimeBranding();
        if (script.src.indexOf("/state.js") >= 0) patchAppSourcePersistence();
        next();
      };
      script.onerror = () => showStatus("The runtime could not be loaded.", script.src);
      document.body.appendChild(script);
    };
    next();
  }

  async function installedRecord(sourceUrl) {
    const record = readInstall();
    if (!record || record.sourceUrl !== sourceUrl) return null;
    if (typeof RT.runtimePathExists !== "function") return record;
    return (await RT.runtimePathExists(record.bootstrapPath)) ? record : null;
  }

  async function retireStaleRuntime(installed) {
    const stale = installed?.retireRoot;
    if (!stale || stale === installed.rootPath || typeof RT.removeRuntimeTree !== "function") return installed;
    try { await RT.removeRuntimeTree(stale); } catch { return installed; }
    const next = { ...installed, retireRoot: "" };
    writeInstall(next);
    return next;
  }

  function startInstalledRuntime(installed, sourceUrl) {
    showStatus("Starting the installed runtime…", `${sourceUrl} · ${installed.version || ""}`.trim());
    loadScripts(installed.rootUrl);
  }

  function startBundledRuntime(detail) {
    showStatus("Starting the built-in runtime…", `runtime ${bundledVersion()}${detail ? " · " + detail : ""}`);
    loadScripts(config().runtimeBase || "./bundled-runtime/");
  }

  async function backgroundRuntimeUpdate(sourceUrl, installed) {
    const deadline = Date.now() + 60000;
    while (Date.now() < deadline) {
      await wait(5000);
      let manifest = null;
      try { manifest = await fetchManifestOnce(sourceUrl, 8000); } catch { continue; }
      if (!isNewerVersion(manifest.version, installed.version)) return;
      try {
        const record = await RT.installRuntimePackage(manifest, function () {});
        writeInstall(installRecord(sourceUrl, record, installed.rootPath || ""));
        return;
      } catch (err) {
        console.warn("[TomorrowOS][host] background runtime update failed:", err?.message || err);
      }
    }
  }

  async function updateAndLoad(sourceUrl) {
    let installed = await installedRecord(sourceUrl);
    if (installed?.retireRoot) installed = await retireStaleRuntime(installed);
    const baselineVersion = installed?.version || bundledVersion();
    showStatus(installed ? "Checking for runtime updates…" : "Reading the runtime manifest…", sourceUrl);

    let manifest = null;
    let manifestError = null;
    try {
      manifest = await fetchManifestOnce(sourceUrl, installed ? 8000 : 15000);
    } catch (err) {
      manifestError = err;
    }

    if (!manifest) {
      if (installed) {
        startInstalledRuntime(installed, sourceUrl);
        void backgroundRuntimeUpdate(sourceUrl, installed);
        return;
      }
      startBundledRuntime(manifestError?.message || "The runtime address could not be reached.");
      void backgroundRuntimeUpdate(sourceUrl, { version: bundledVersion(), rootPath: "" });
      return;
    }

    if (!isNewerVersion(manifest.version, baselineVersion)) {
      if (installed && !isNewerVersion(bundledVersion(), installed.version)) {
        startInstalledRuntime(installed, sourceUrl);
        return;
      }
      startBundledRuntime("");
      void backgroundRuntimeUpdate(sourceUrl, { version: baselineVersion, rootPath: installed?.rootPath || "" });
      return;
    }

    showStatus(`Downloading runtime ${manifest.version}…`, sourceUrl);
    try {
      const record = await RT.installRuntimePackage(manifest, (message) => showStatus(message, sourceUrl));
      writeInstall(installRecord(sourceUrl, record, installed?.rootPath || ""));
      if (installed?.rootPath && installed.rootPath !== record.rootPath) {
        try { await RT.removeRuntimeTree(installed.rootPath); } catch { /* keep the new copy either way */ }
      }
      showStatus("Starting the runtime…", `${sourceUrl} · ${record.version}`);
      loadScripts(record.rootUrl);
    } catch (err) {
      if (installed) {
        showStatus("Update failed. Starting the last installed runtime…", err?.message || "");
        loadScripts(installed.rootUrl);
        return;
      }
      startBundledRuntime(err?.message || "Runtime download failed.");
    }
  }

  function seedAppSource(launcher) {
    if (!launcher || launcher.configured !== true) return;
    writeJson(APP_SOURCE_KEY, {
      decided: true,
      sourceUrl: launcher.useBuiltinApp ? "" : String(launcher.appSourceUrl || "").trim(),
      locked: false
    });
  }

  async function persistChoice(runtimeUrl, appSourceUrl, useBuiltin) {
    const saved = await root.TomorrowOSWindows.callHost("host.setLauncher", {
      runtimeUrl,
      appSourceUrl: useBuiltin ? "" : appSourceUrl,
      useBuiltinApp: useBuiltin,
      replaceBranding: false
    });
    root.TOMORROWOS_LAUNCHER = saved;
    writeSource(runtimeUrl);
    seedAppSource(saved);
    return saved;
  }

  function inputEl() { return document.getElementById("sourceUrlInput"); }
  function appInputEl() { return document.getElementById("appSourceInput"); }
  function saveBtn() { return document.getElementById("sourceSaveBtn"); }
  function builtinBtn() { return document.getElementById("sourceBuiltinBtn"); }
  function errorEl() { return document.getElementById("sourceError"); }

  function setError(message) {
    const el = errorEl();
    if (el) el.textContent = message || "";
  }

  function effectiveRuntimeUrl() {
    return String(inputEl()?.value || "").trim();
  }

  async function saveChoice(useBuiltin) {
    if (busy) return;
    const runtimeUrl = effectiveRuntimeUrl();
    const appSourceUrl = String(appInputEl()?.value || "").trim();
    if (runtimeUrl && !resolveManifestUrl(runtimeUrl)) {
      setError("Enter an http:// or https:// runtime address, or leave it empty to use https://tmr.sh/runtime.");
      return;
    }
    if (!useBuiltin && !resolveManifestUrl(appSourceUrl)) {
      setError("Enter an http:// or https:// application source, or choose the built-in player.");
      return;
    }
    busy = true;
    if (saveBtn()) saveBtn().disabled = true;
    if (builtinBtn()) builtinBtn().disabled = true;
    setError("");
    try { localStorage.removeItem(OPEN_SETUP_KEY); } catch { /* ignore */ }
    try {
      await persistChoice(runtimeUrl, appSourceUrl, useBuiltin);
      document.documentElement.removeAttribute("data-host-setup");
      await updateAndLoad(runtimeUrl || defaultRuntimeUrl());
    } catch (err) {
      busy = false;
      if (saveBtn()) saveBtn().disabled = false;
      if (builtinBtn()) builtinBtn().disabled = false;
      document.documentElement.dataset.runtime = "setup";
      document.documentElement.dataset.hostSetup = "1";
      setError(err?.message || "The runtime could not be downloaded.");
    }
  }

  function showSetup(launcher) {
    document.documentElement.dataset.runtime = "setup";
    document.documentElement.dataset.hostSetup = "1";
    const intro = document.getElementById("runtimeIntro");
    if (intro) {
      intro.textContent = `Choose the runtime and the application for this screen. Leave the runtime address empty to download ${defaultRuntimeUrl()} and check it for updates on every start. If the download fails, runtime ${bundledVersion()} included with this host is used.`;
    }
    if (inputEl()) {
      inputEl().readOnly = false;
      inputEl().value = launcher?.runtimeUrl || readSource().sourceUrl || "";
      inputEl().placeholder = defaultRuntimeUrl();
    }
    if (appInputEl()) appInputEl().value = launcher?.useBuiltinApp ? "" : (launcher?.appSourceUrl || "");
    if (builtinBtn()) builtinBtn().hidden = false;
    if (saveBtn() && saveBtn().dataset.bound !== "1") {
      saveBtn().dataset.bound = "1";
      saveBtn().addEventListener("click", (event) => {
        event.preventDefault();
        void saveChoice(false);
      });
    }
    if (builtinBtn() && builtinBtn().dataset.bound !== "1") {
      builtinBtn().dataset.bound = "1";
      builtinBtn().addEventListener("click", (event) => {
        event.preventDefault();
        void saveChoice(true);
      });
    }
    if (saveBtn()) saveBtn().disabled = false;
    if (builtinBtn()) builtinBtn().disabled = false;
    inputEl()?.focus();
  }

  function wantsSetup() {
    const params = new URLSearchParams(root.location.search);
    let reopen = false;
    try { reopen = localStorage.getItem(OPEN_SETUP_KEY) === "1"; } catch { reopen = false; }
    return params.get("runtimeSetup") === "1" || params.get("setup") === "1" || reopen;
  }

  async function loadLauncher() {
    try {
      return await root.TomorrowOSWindows.callHost("host.getLauncher", {});
    } catch {
      return { configured: false, runtimeUrl: "", appSourceUrl: "", useBuiltinApp: true, branding: {} };
    }
  }

  async function start() {
    // The runtime reads device info synchronously; let the host finish loading it first.
    try { await root.TomorrowOSHost?.ready; } catch { /* getInfo() falls back to nulls */ }
    const launcher = await loadLauncher();
    root.TOMORROWOS_LAUNCHER = launcher;
    paintBranding(launcher);
    if (!canDownloadRuntime()) {
      seedAppSource(launcher);
      startBundledRuntime("WebView2 package install is not available.");
      return;
    }
    if (launcher.configured === true && !wantsSetup()) {
      writeSource(launcher.runtimeUrl || "");
      seedAppSource(launcher);
      try {
        await updateAndLoad(launcher.runtimeUrl || defaultRuntimeUrl());
      } catch (err) {
        showSetup(launcher);
        setError(err?.message || "The runtime could not be downloaded.");
      }
      return;
    }
    showSetup(launcher);
  }

  if (document.readyState === "loading") {
    document.addEventListener("DOMContentLoaded", () => void start(), { once: true });
  } else {
    void start();
  }
})(window);
