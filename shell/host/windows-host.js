(function (root) {
  const POWER_KEY = "tomorrowos.windows.powerSchedule";
  let powerTimer = null;

  function callHost(method, params, onProgress) {
    return root.TomorrowOSWindows.callHost(method, params, onProgress);
  }

  function minutesOfDay(value) {
    const match = /^(\d{2}):(\d{2})$/.exec(typeof value === "string" ? value : "");
    if (!match) return null;
    const hours = Number(match[1]);
    const minutes = Number(match[2]);
    if (hours > 23 || minutes > 59) return null;
    return hours * 60 + minutes;
  }

  function screenShouldBeOn(schedule, now) {
    const on = minutesOfDay(schedule.turnOnAt);
    const off = minutesOfDay(schedule.turnOffAt);
    if (on == null || off == null) return true;
    const current = now.getHours() * 60 + now.getMinutes();
    if (on === off) return true;
    if (on < off) return current >= on && current < off;
    return current >= on || current < off;
  }

  function readSchedule() {
    try {
      const parsed = JSON.parse(root.localStorage.getItem(POWER_KEY) || "null");
      if (!parsed || parsed.clear) return null;
      return parsed;
    } catch {
      return null;
    }
  }

  async function applySchedule() {
    const schedule = readSchedule();
    const muted = !!(schedule && !screenShouldBeOn(schedule, new Date()));
    await callHost("display.setMuted", { muted });
    return { muted, schedule: schedule || { clear: true } };
  }

  function watchSchedule() {
    if (powerTimer) return;
    powerTimer = root.setInterval(() => {
      applySchedule().catch(() => {});
    }, 30000);
  }

  // The runtime reads getInfo() synchronously (pairing handshake, CMS get-info,
  // device identity), as it does on every other host. The native call is async,
  // so the answer is fetched once at load and served from memory.
  let bootInfo = null;
  let bootFetchedAt = 0;
  let cacheBase = "https://tomorrowos.cache/";

  const ready = callHost("host.getBootstrap", {})
    .then((boot) => {
      bootInfo = (boot && boot.deviceInfo) || {};
      bootFetchedAt = Date.now();
      if (boot && typeof boot.cacheVirtualHost === "string" && boot.cacheVirtualHost) {
        cacheBase = boot.cacheVirtualHost.endsWith("/") ? boot.cacheVirtualHost : boot.cacheVirtualHost + "/";
      }
    })
    .catch(() => { /* getInfo() reports nulls until the host answers */ });

  function encodePath(path) {
    return String(path || "").split("/").map(encodeURIComponent).join("/");
  }

  function fileUrlFor(storagePath) {
    return cacheBase + encodePath(storagePath);
  }

  // Apps keep the fullPath a download returned and pass it back later, so a
  // tomorrowos.cache URL must map back to its storage-relative path.
  function toStoragePath(path) {
    const value = String(path || "");
    if (!value.toLowerCase().startsWith(cacheBase.toLowerCase())) return value;
    try {
      return decodeURIComponent(value.slice(cacheBase.length).split(/[?#]/)[0]);
    } catch {
      return value.slice(cacheBase.length);
    }
  }

  root.TomorrowOSHost = {
    id: "windows",
    ready,
    getInfo() {
      const info = bootInfo || {};
      const uptime = Number(info.bootUptimeSec);
      return {
        uptimeSec: Number.isFinite(uptime) ? uptime + (Date.now() - bootFetchedAt) / 1000 : null,
        deviceId: info.deviceId || null,
        model: info.model || null,
        firmware: info.firmware || null,
        serialNumber: info.serialNumber || null,
        platform: "windows",
        system: "Windows"
      };
    },
    getCapabilities() {
      return {
        platform: "windows",
        reboot: true,
        captureScreen: true,
        panelMute: true,
        powerSchedule: true,
        playback: false,
        download: true,
        files: true,
        archive: true,
        remoteKeys: false
      };
    },
    // CMS requests made by the host, because WebView2 applies CORS to the page's own.
    httpProbe(url) {
      return callHost("http.probe", { url: String(url || "") }).then((result) => result?.ok === true);
    },
    httpGetJson(url) {
      return callHost("http.getJson", { url: String(url || "") }).then((result) => result?.json);
    },
    reboot() { return callHost("device.reboot", {}); },
    captureScreen() { return callHost("device.captureScreenshot", {}); },
    setPanelMute(muted) { return callHost("display.setMuted", { muted: !!muted }); },
    async setPowerSchedule(schedule) {
      const clear = !schedule || schedule.clear === true || !schedule.turnOnAt || !schedule.turnOffAt;
      if (clear) root.localStorage.removeItem(POWER_KEY);
      else root.localStorage.setItem(POWER_KEY, JSON.stringify({
        turnOnAt: schedule.turnOnAt,
        turnOffAt: schedule.turnOffAt
      }));
      watchSchedule();
      return applySchedule();
    },
    restorePowerSchedule() {
      watchSchedule();
      return applySchedule();
    },
    play() { return Promise.reject(new Error("The Windows host plays media inside the application page.")); },
    stop() { return Promise.resolve({ stopped: true }); },
    getPlaybackState() { return Promise.resolve({ state: "idle" }); },
    onPlayback() { return function () {}; },
    downloadFile(args, onProgress) {
      return callHost("download.start", {
        id: `guest-${Date.now()}`,
        url: args?.url,
        destination: "downloads/tomorrowos/guest",
        fileName: args?.fileName || "download.bin"
      }).then((result) => {
        if (typeof onProgress === "function") onProgress({ done: true });
        // Same shape as the Tizen host: apps play `fullPath` directly, and a
        // storage-relative path would resolve against the app's own origin.
        const path = String(result?.fullPath || "");
        const fileUrl = fileUrlFor(path);
        return { path, fullPath: fileUrl, fileUrl, fileName: path.split("/").pop() };
      });
    },
    cancelDownload() { return callHost("download.cancel", { id: "" }); },
    // Guest pages run on https://tomorrowos.packages, which cannot open file://
    // URLs. Files under the storage root are served by the tomorrowos.cache host.
    statFile(args) {
      return callHost("fs.resolve", { path: toStoragePath(args?.path), mode: "r" }).then((entry) => {
        if (entry && entry.exists !== false && !entry.isDirectory && typeof entry.fullPath === "string") {
          return { ...entry, path: entry.fullPath, fileUrl: fileUrlFor(entry.fullPath) };
        }
        return entry;
      });
    },
    extractArchive(args) {
      return callHost("archive.extract", {
        zipPath: toStoragePath(args?.path),
        targetDir: toStoragePath(args?.folder) || "downloads/tomorrowos/guest",
        entry: args?.entry || "index.html"
      }).then((result) => ({
        // Same shape as the Tizen host. Guest pages cannot open file:// URLs, so the
        // entry is addressed through the tomorrowos.cache host.
        rootPath: result.rootPath,
        entryPath: result.entryPath,
        entryUrl: fileUrlFor(result.entryPath)
      }));
    },
    readFile(args) { return callHost("fs.read", { path: toStoragePath(args?.path) }); },
    writeFile(args) { return callHost("fs.write", { path: toStoragePath(args?.path), text: args?.text || "" }); },
    removeFile(args) { return callHost("fs.remove", { path: toStoragePath(args?.path) }); },
    onRemoteKey() { return function () {}; },
    createAppPlatform() { return root.TomorrowOSRuntime.createWindowsPlatform(); },
    builtinFiles: (() => {
      const BUILTIN_ROOT = "downloads/tomorrowos";
      const BUILTIN_MEDIA_DIR = `${BUILTIN_ROOT}/staging`;
      const BUILTIN_WIDGET_ROOT = `${BUILTIN_ROOT}/current/widgets`;
      const activeDownloadIds = new Set();
      let downloadCounter = 0;

      function safeBuiltinPath(input) {
        const raw = toStoragePath(input).trim().replace(/\\/g, "/");
        if (!raw || raw.includes("..")) throw new Error("Builtin file path is not allowed");
        const relative = raw.replace(/^\/+/, "");
        const full = relative.startsWith(`${BUILTIN_ROOT}/`) || relative === BUILTIN_ROOT
          ? relative
          : `${BUILTIN_ROOT}/${relative}`;
        if (full !== BUILTIN_ROOT && !full.startsWith(`${BUILTIN_ROOT}/`)) {
          throw new Error("Builtin file path is not allowed");
        }
        return full;
      }

      function builtinToPlayableUri(localPath) {
        const value = String(localPath || "");
        if (/^(file|https?|blob|data):/i.test(value)) return value;
        const cleaned = value.trim().replace(/\\/g, "/").replace(/^\/+/, "");
        if (!cleaned) return value;
        return fileUrlFor(cleaned);
      }

      return {
        mediaDir: BUILTIN_MEDIA_DIR,
        widgetRoot: BUILTIN_WIDGET_ROOT,

        async ensureDir(path) {
          await callHost("fs.mkdir", { path: safeBuiltinPath(path) });
        },

        async exists(path) {
          if (typeof path !== "string" || !path.trim()) return false;
          try {
            const entry = await callHost("fs.resolve", { path: safeBuiltinPath(path), mode: "r" });
            return entry?.exists === true;
          } catch {
            return false;
          }
        },

        async stat(path) {
          try {
            const safe = safeBuiltinPath(path);
            const entry = await callHost("fs.resolve", { path: safe, mode: "r" });
            const exists = entry?.exists === true;
            const resolvedPath = exists && typeof entry?.fullPath === "string" ? entry.fullPath : safe;
            return {
              exists,
              isDirectory: entry?.isDirectory === true,
              size: Number(entry?.size) || 0,
              fullPath: exists ? resolvedPath : null,
              fileUrl: exists ? builtinToPlayableUri(resolvedPath) : null
            };
          } catch {
            return { exists: false, isDirectory: false, size: 0, fullPath: null, fileUrl: null };
          }
        },

        findFile(rootPath, name, maxDepth) {
          return callHost("fs.findFile", {
            root: safeBuiltinPath(rootPath),
            name: String(name || ""),
            depth: Number.isFinite(maxDepth) ? maxDepth : 4
          }).then((found) => found || null).catch(() => null);
        },

        async toUrl(path) {
          return builtinToPlayableUri(safeBuiltinPath(path));
        },

        toPlayableUri: builtinToPlayableUri,

        async download(args, onProgress) {
          const url = typeof args?.url === "string" ? args.url.trim() : "";
          if (!/^https?:\/\//i.test(url)) throw new Error("Download URL must be http(s)");
          const destination = safeBuiltinPath(args?.destination || BUILTIN_MEDIA_DIR);
          const fileName = String(args?.fileName || "").trim() || "download.bin";
          downloadCounter += 1;
          const id = `builtin_${Date.now()}_${downloadCounter}`;
          activeDownloadIds.add(id);
          try {
            const result = await callHost("download.start", { id, url, destination, fileName }, (progress) => {
              if (typeof onProgress === "function") {
                onProgress(Number(progress?.receivedSize) || 0, Number(progress?.totalSize) || 0);
              }
            });
            if (!result?.fullPath) throw new Error("Download finished without a file");
            return result.fullPath;
          } finally {
            activeDownloadIds.delete(id);
          }
        },

        cancelDownload() {
          const ids = Array.from(activeDownloadIds);
          activeDownloadIds.clear();
          ids.forEach((id) => {
            callHost("download.cancel", { id }).catch(() => {});
          });
        },

        async extract(archivePath, targetDir) {
          const safeTarget = safeBuiltinPath(targetDir);
          await callHost("archive.extract", {
            zipPath: safeBuiltinPath(archivePath),
            targetDir: safeTarget,
            entry: ""
          });
          return safeTarget;
        },

        async readMagicHex() {
          return null;
        }
      };
    })(),
    openBuiltin() { root.location.replace("builtin/index.html"); }
  };
})(window);
