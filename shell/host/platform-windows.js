(function (root) {
  const RT = root.TomorrowOSRuntime || (root.TomorrowOSRuntime = {});

  function callHost(method, params) {
    return root.TomorrowOSWindows.callHost(method, params);
  }

  function safeSegment(value) {
    const cleaned = String(value || "").replace(/[^A-Za-z0-9._-]/g, "_").replace(/^\.+/, "").slice(0, 80);
    return cleaned || "version";
  }

  function uncached(url, token) {
    const next = new URL(url);
    next.searchParams.set("tomorrowos", String(token || Date.now()));
    return next.href;
  }

  async function installRuntimePackage(manifest, onStatus) {
    const status = typeof onStatus === "function" ? onStatus : function () {};
    status(`Downloading runtime ${manifest.version}…`);
    const result = await callHost("packages.install", {
      packageUrl: uncached(manifest.packageUrl, manifest.version),
      destination: `runtime/versions/${safeSegment(manifest.version)}`,
      entry: "runtime/bootstrap.js"
    });
    if (!result || (!result.bootstrapPath && !result.entryPath)) {
      throw new Error("Runtime package does not contain runtime/bootstrap.js");
    }
    let rootUrl = String(result.rootUrl || "");
    if (rootUrl && !rootUrl.endsWith("/")) rootUrl += "/";
    return {
      version: manifest.version,
      rootPath: result.rootPath,
      bootstrapPath: result.bootstrapPath || result.entryPath,
      rootUrl
    };
  }

  async function runtimePathExists(path) {
    if (!path) return false;
    const result = await callHost("packages.exists", { path });
    return !!(result && result.exists);
  }

  async function removeRuntimeTree(path) {
    if (!path) return;
    await callHost("packages.remove", { path });
  }

  async function install(manifest, options) {
    const onStatus = typeof options.onStatus === "function" ? options.onStatus : function () {};
    const hash = RT.hashString(options.sourceUrl);
    const version = RT.safeSegment(manifest.version, "version");
    onStatus(`Downloading ${manifest.appId} ${manifest.version}…`);
    const result = await callHost("packages.install", {
      packageUrl: RT.uncachedUrl(manifest.packageUrl, manifest.version),
      destination: `apps/${hash}/${version}`,
      entry: manifest.entry
    });
    if (!result?.entryUrl) throw new Error(`Package does not contain ${manifest.entry}`);
    const record = {
      appId: manifest.appId,
      version: manifest.version,
      packageUrl: manifest.packageUrl,
      entry: manifest.entry,
      rootPath: result.rootPath,
      entryPath: result.entryPath,
      entryUrl: result.entryUrl,
      installedAt: new Date().toISOString()
    };
    const obsolete = RT.commitInstalledApp(options.sourceUrl, record);
    if (obsolete?.rootPath && obsolete.rootPath !== record.rootPath) {
      await callHost("packages.remove", { path: obsolete.rootPath });
    }
    return record;
  }

  function createWindowsPlatform() {
    return {
      readSlot: RT.readSourceSlot,
      entryExists(record) {
        return runtimePathExists(record?.entryPath);
      },
      install,
      discard(record) {
        return removeRuntimeTree(record?.rootPath);
      }
    };
  }

  RT.installRuntimePackage = installRuntimePackage;
  RT.runtimePathExists = runtimePathExists;
  RT.removeRuntimeTree = removeRuntimeTree;
  RT.createWindowsPlatform = createWindowsPlatform;
})(window);
