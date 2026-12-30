(() => {
  "use strict";

  const isNative = !!(window.chrome && window.chrome.webview);
  const pending = new Map();
  let seq = 0;

  if (isNative) {
    window.chrome.webview.addEventListener("message", (ev) => {
      const msg = typeof ev.data === "string" ? JSON.parse(ev.data) : ev.data;
      if (!msg) return;
      if (msg.event === "clean_progress") {
        handleLiveCleanProgress(msg);
        return;
      }
      if (msg.event === "map_progress") {
        handleLiveMapProgress(msg);
        return;
      }
      if (!msg.id) return;
      const item = pending.get(msg.id);
      if (item) {
        pending.delete(msg.id);
        item.resolve(msg.data);
      }
    });
  }

  function rpc(action, payload = {}) {
    if (!isNative) return Promise.resolve({ ok: false, preview: true });
    return new Promise((resolve, reject) => {
      const id = `cd_${++seq}_${Date.now()}`;
      const longOps = new Set([
        "czkawka_scan", "dism_cleanup", "pick_folder",
        "clean_bloat", "scan_bloat", "scan_space_map",
        "scan_old_installers", "recycle_files"
      ]);
      const timer = longOps.has(action) ? null : setTimeout(() => {
        pending.delete(id);
        reject(new Error("Timeout"));
      }, 30000);
      pending.set(id, { resolve: (d) => { if (timer) clearTimeout(timer); resolve(d); } });
      window.chrome.webview.postMessage({ id, action, payload });
    });
  }

  const $ = (id) => document.getElementById(id);

  const state = {
    overview: null,
    bloatCategories: [],
    customDirs: { dup: "", big: "", image: "" },
    sfxEnabled: true,
    lastReceiptText: "",
    activeDupMode: "dup",
    activeBigMode: "big",
  };

  /* ==================== TACTILE MECHANICAL SOUND FX (WEB AUDIO API — ZERO FILES) ==================== */
  let audioCtx = null;
  function playClickSfx(isChime = false) {
    if (!state.sfxEnabled) return;
    try {
      const AC = window.AudioContext || window.webkitAudioContext;
      if (!AC) return;
      if (!audioCtx) audioCtx = new AC();
      if (audioCtx.state === "suspended") audioCtx.resume();
      const now = audioCtx.currentTime;
      const osc = audioCtx.createOscillator();
      const gain = audioCtx.createGain();
      osc.connect(gain);
      gain.connect(audioCtx.destination);
      if (isChime) {
        osc.type = "triangle";
        osc.frequency.setValueAtTime(660, now);
        osc.frequency.setValueAtTime(880, now + 0.08);
        gain.gain.setValueAtTime(0.06, now);
        gain.gain.exponentialRampToValueAtTime(0.001, now + 0.24);
        osc.start(now);
        osc.stop(now + 0.25);
      } else {
        osc.type = "square";
        osc.frequency.setValueAtTime(220, now);
        osc.frequency.exponentialRampToValueAtTime(95, now + 0.028);
        gain.gain.setValueAtTime(0.035, now);
        gain.gain.exponentialRampToValueAtTime(0.001, now + 0.03);
        osc.start(now);
        osc.stop(now + 0.032);
      }
    } catch {}
  }

  /* ==================== SHORT CLEANING NOTE, REAL LIVE PROGRESS & RECEIPT ==================== */
  function fmtEta(sec) {
    if (sec === null || sec === undefined || sec < 0) return "calculating...";
    if (sec < 1) return "<1s left";
    if (sec < 60) return `~${Math.ceil(sec)}s left`;
    const m = Math.floor(sec / 60);
    const s = Math.ceil(sec % 60);
    return `~${m}m ${s}s left`;
  }

  function handleLiveCleanProgress(ev) {
    // Stop any fallback timer because we now have REAL file-by-file progress from C#!
    if (loaderInterval) { clearInterval(loaderInterval); loaderInterval = null; }
    if (loaderHideTimer) { clearTimeout(loaderHideTimer); loaderHideTimer = null; }

    const box = $("oledLoader");
    const led = $("loaderLed");
    const txt = $("loaderText");
    const meta = $("loaderTimer");
    const fill = $("loaderFill");

    const pct = Math.min(100, Math.max(0, Number(ev.pct || 0)));
    const done = Number(ev.done_files || 0);
    const total = Number(ev.total_files || 0);
    const speed = Number(ev.speed_fps || 0);
    const freed = fmtSize(ev.freed_mb || 0);
    const eta = fmtEta(ev.eta_sec);

    if (box) {
      box.hidden = false;
      box.classList.toggle("is-complete", pct >= 100);
      if (led) led.className = pct >= 100 ? "led led--green" : "led led--amber is-pulsing";
      if (txt) txt.textContent = `Cleaning ${ev.category || "C: caches"} · ${done.toLocaleString()} / ${total.toLocaleString()} files (+${freed})`;
      if (fill) fill.style.width = `${pct}%`;
      if (meta) meta.textContent = `${pct}% · ${eta}${speed > 0 ? ` · ${speed}/s` : ""}`;
    }

    // Stream actual deleted filenames into the Bottom-Right Live Ticker
    const liveBox = $("liveDeleteBox");
    const liveStats = $("liveDeleteStats");
    const liveFill = $("liveDeleteBarFill");
    const ticker = $("liveDeleteTicker");
    if (liveBox && !$("cleanNotePopup").hidden) {
      liveBox.hidden = false;
      $("cleanNoteTitle").textContent = `Cleaning: ${ev.category || "Safe C: Caches"}`;
      if (liveStats) {
        liveStats.textContent = `${done.toLocaleString()} / ${total.toLocaleString()} files (${pct}%) · +${freed} freed · ${eta}${speed > 0 ? ` (${speed} files/s)` : ""}`;
      }
      if (liveFill) liveFill.style.width = `${pct}%`;
      if (ticker && Array.isArray(ev.recent_files) && ev.recent_files.length) {
        ticker.innerHTML = ev.recent_files
          .slice()
          .reverse()
          .map((name) => `<li>✓ Removed: ${escapeHtml(name)}</li>`)
          .join("");
      }
    }
  }

  function showCleaningNote(title, shortNote) {
    const pop = $("cleanNotePopup");
    if (!pop) return;
    pop.hidden = false;
    pop.classList.remove("is-done");
    $("cleanNoteBadge").textContent = "CLEANING NOW";
    $("cleanNoteTitle").textContent = title;
    $("cleanNoteBody").textContent = shortNote;
    $("liveDeleteBox").hidden = false;
    $("liveDeleteStats").textContent = "Counting files & measuring your drive speed...";
    $("liveDeleteBarFill").style.width = "2%";
    $("liveDeleteTicker").innerHTML = "<li>Preparing safe cleanup...</li>";
    $("receiptTape").hidden = true;
  }

  function showRescueReceipt(title, summaryNote, beforeGb, afterGb, freedMb) {
    const pop = $("cleanNotePopup");
    if (!pop) return;
    pop.hidden = false;
    pop.classList.add("is-done");
    $("cleanNoteBadge").textContent = "RESCUE COMPLETE ✓";
    $("cleanNoteTitle").textContent = title;
    $("cleanNoteBody").textContent = summaryNote;
    $("liveDeleteBox").hidden = true;
    $("recBefore").textContent = `${beforeGb} GB`;
    $("recAfter").textContent = `${afterGb} GB`;
    $("recGain").textContent = `+${fmtSize(freedMb)}`;
    $("receiptTape").hidden = false;
    state.lastReceiptText =
      `CLEARDRIVE STORAGE RESCUE RECEIPT\n` +
      `=================================\n` +
      `Date:          ${new Date().toLocaleString()}\n` +
      `Action:        ${title}\n` +
      `What Cleaned:  ${summaryNote}\n` +
      `C: Free Before: ${beforeGb} GB\n` +
      `C: Free After:  ${afterGb} GB\n` +
      `Space Rescued:  +${fmtSize(freedMb)}\n` +
      `Engine Credit:  Czkawka CLI v12.0.2 (MIT · qarmin)\n`;
    playClickSfx(true);
  }

  /* ==================== ANIMATED OLED LOADING BAR CONTROLLER ==================== */
  let loaderInterval = null;
  let loaderHideTimer = null;

  function startActivity(stageMessages) {
    if (loaderInterval) clearInterval(loaderInterval);
    if (loaderHideTimer) clearTimeout(loaderHideTimer);

    const msgs = Array.isArray(stageMessages) ? stageMessages : [String(stageMessages)];
    const box = $("oledLoader");
    const led = $("loaderLed");
    const txt = $("loaderText");
    const meta = $("loaderTimer");
    const fill = $("loaderFill");
    if (!box) return () => {};

    const t0 = Date.now();
    let pct = 6;
    box.hidden = false;
    box.classList.remove("is-complete");
    led.className = "led led--amber is-pulsing";
    txt.textContent = msgs[0];
    fill.style.width = `${pct}%`;
    meta.textContent = `0.0s · ${pct}%`;

    loaderInterval = setInterval(() => {
      const elapsed = (Date.now() - t0) / 1000;
      // Smoothly ease toward 93% while waiting for backend scan to complete
      if (pct < 93) {
        const step = pct < 45 ? 4.2 : (pct < 75 ? 1.8 : 0.45);
        pct = Math.min(93, pct + step);
      }
      const msgIdx = Math.min(msgs.length - 1, Math.floor(elapsed / 2.2));
      txt.textContent = msgs[msgIdx];
      fill.style.width = `${pct.toFixed(0)}%`;
      meta.textContent = `${elapsed.toFixed(1)}s · ${pct.toFixed(0)}%`;
    }, 180);

    return (doneText = "Scan complete ✓") => {
      if (loaderInterval) { clearInterval(loaderInterval); loaderInterval = null; }
      const elapsed = (Date.now() - t0) / 1000;
      box.classList.add("is-complete");
      led.className = "led led--green";
      txt.textContent = doneText;
      fill.style.width = "100%";
      meta.textContent = `${elapsed.toFixed(1)}s · 100%`;
      loaderHideTimer = setTimeout(() => { box.hidden = true; }, 3200);
    };
  }

  function renderPanelLoader(el, title, subtitle) {
    if (!el) return;
    el.innerHTML = `
      <div class="scan-loader-card">
        <div class="platter-spinner" aria-hidden="true"></div>
        <div class="scan-loader-title">${escapeHtml(title)}</div>
        <div class="scan-loader-sub">${escapeHtml(subtitle)}</div>
      </div>
    `;
  }

  function fmtSize(mb) {
    const n = Number(mb || 0);
    if (n >= 1024) return `${(n / 1024).toFixed(2)} GB`;
    return `${n.toFixed(1)} MB`;
  }

  function toast(msg, isError = false) {
    const el = document.createElement("div");
    el.className = `toast ${isError ? "is-error" : ""}`;
    el.textContent = msg;
    $("toastStack").appendChild(el);
    setTimeout(() => { el.style.opacity = "0"; setTimeout(() => el.remove(), 250); }, 4200);
  }

  function analyzeFileRisks(paths) {
    const extSets = {
      media: new Set([".jpg", ".jpeg", ".png", ".heic", ".webp", ".gif", ".bmp", ".mp4", ".mov", ".mkv", ".avi", ".webm", ".mp3", ".wav"]),
      docs: new Set([".pdf", ".doc", ".docx", ".xls", ".xlsx", ".ppt", ".pptx", ".txt", ".csv", ".rtf", ".odt", ".zip", ".rar", ".7z", ".psd", ".ai"]),
      code: new Set([".py", ".js", ".ts", ".cs", ".cpp", ".java", ".html", ".css", ".json", ".sql", ".db", ".sqlite", ".env", ".vhdx", ".vdi"]),
      setup: new Set([".exe", ".msi", ".msix", ".iso", ".cab", ".msp"]),
    };
    const counts = { media: 0, docs: 0, code: 0, setup: 0, other: 0 };
    paths.forEach((p) => {
      const m = String(p).toLowerCase().match(/\.[a-z0-9]+$/);
      const ext = m ? m[0] : "";
      if (extSets.media.has(ext)) counts.media++;
      else if (extSets.docs.has(ext)) counts.docs++;
      else if (extSets.code.has(ext)) counts.code++;
      else if (extSets.setup.has(ext)) counts.setup++;
      else counts.other++;
    });

    const warnings = [];
    if (counts.docs > 0) warnings.push(`IMPORTANT DOCUMENTS / ARCHIVES (${counts.docs}): May contain personal bills, IDs, resumes, college notes, or backups!`);
    if (counts.media > 0) warnings.push(`PERSONAL PHOTOS / VIDEOS (${counts.media}): May contain personal memories, screenshots, or recordings!`);
    if (counts.code > 0) warnings.push(`PROJECT / DATA FILES (${counts.code}): Deleting these could break a coding project or lose important work!`);
    if (counts.setup > 0) warnings.push(`SETUP INSTALLERS (${counts.setup}): Safe if already installed — otherwise you'll need to re-download the installer.`);
    if (counts.other > 0) warnings.push(`OTHER USER FILES (${counts.other}): Double-check you don't need these files.`);

    const hasPersonalRisk = counts.docs > 0 || counts.media > 0 || counts.code > 0 || counts.other > 0;
    return {
      hasPersonalRisk,
      badge: hasPersonalRisk ? "⚠ PERSONAL / IMPORTANT FILE WARNING" : "INSTALLER CLEANUP CHECK",
      warningText: warnings.join("  "),
    };
  }

  function confirmModal(title, body, opts = {}) {
    return new Promise((resolve) => {
      const dlg = $("confirmDialog");
      $("dlgBadge").textContent = opts.badge || "SAFETY CONFIRMATION";
      $("dlgTitle").textContent = title;
      $("dlgBody").textContent = body;

      const warnBox = $("dlgWarningBox");
      if (opts.warningText) {
        warnBox.hidden = false;
        warnBox.className = `dlg-warning-box ${opts.isSafe ? "is-safe" : ""}`;
        warnBox.textContent = opts.warningText;
      } else {
        warnBox.hidden = true;
      }

      const prevList = $("dlgPreviewList");
      if (opts.previewPaths && opts.previewPaths.length) {
        prevList.hidden = false;
        const shown = opts.previewPaths.slice(0, 8).map((p) => {
          const parts = String(p).split("\\");
          return `<li>${escapeHtml(parts[parts.length - 1] || p)}</li>`;
        });
        if (opts.previewPaths.length > 8) shown.push(`<li>...and ${opts.previewPaths.length - 8} more file(s)</li>`);
        prevList.innerHTML = shown.join("");
      } else {
        prevList.hidden = true;
      }

      $("dlgOk").textContent = opts.okLabel || "CONFIRM";

      const done = (val) => {
        $("dlgCancel").removeEventListener("click", onNo);
        $("dlgOk").removeEventListener("click", onYes);
        if (dlg.open) dlg.close();
        resolve(val);
      };
      const onNo = () => done(false);
      const onYes = () => done(true);
      $("dlgCancel").addEventListener("click", onNo);
      $("dlgOk").addEventListener("click", onYes);
      dlg.showModal();
    });
  }

  function renderOverview(ov) {
    if (!ov || !ov.ok) return;
    state.overview = ov;

    const engLed = $("engineLed");
    engLed.className = `led ${ov.czkawka_ready ? "led--green" : "led--red"}`;
    $("engineStatusText").textContent = ov.czkawka_ready ? "ENGINE READY" : "ENGINE MISSING";

    const adminBtn = $("adminBtn");
    adminBtn.textContent = ov.is_admin ? "ADMIN ACTIVE" : "RESTART AS ADMIN";
    adminBtn.disabled = !!ov.is_admin;

    const c = ov.c_drive;
    if (c) {
      $("cFreeVal").textContent = `${c.free_gb} GB`;
      $("cTotalVal").textContent = `${c.total_gb} GB`;
      $("cUsedPctText").textContent = `${c.used_pct}% USED ON C:`;
      // Map 0..100% -> -90deg..+90deg on analog pressure dial
      const deg = -90 + (Math.min(100, Math.max(0, c.used_pct)) / 100) * 180;
      $("gaugeNeedle").setAttribute("transform", `rotate(${deg.toFixed(1)} 120 126)`);
      $("cHealthLed").className = `led ${c.health === "critical" ? "led--red" : (c.health === "warn" ? "led--amber" : "led--green")}`;
    }

    $("lifetimeVal").textContent = fmtSize(ov.total_rescued_mb || 0);
    $("hiberSizeTag").textContent = ov.hiberfil_gb > 0 ? `hiberfil.sys: ${ov.hiberfil_gb} GB` : "hiberfil.sys: OFF (0 GB)";

    // Drives strip
    const strip = $("drivesStrip");
    strip.innerHTML = "";
    (ov.drives || []).forEach((d) => {
      const chip = document.createElement("div");
      chip.className = "drive-chip";
      chip.innerHTML = `
        <div class="drive-chip__top">
          <span>${d.name} (${d.label})</span>
          <span>${d.free_gb} GB free</span>
        </div>
        <div class="drive-bar"><div class="drive-bar__fill ${d.health === "critical" ? "is-critical" : (d.health === "warn" ? "is-warn" : "")}" style="width:${d.used_pct}%"></div></div>
      `;
      strip.appendChild(chip);
    });

    // Auto-Guard state
    $("autoGuardToggle").checked = !!ov.auto_guard_enabled;
    $("thresholdRange").value = String(ov.auto_guard_threshold_gb || 25);
    $("thresholdVal").textContent = `${$("thresholdRange").value} GB FREE`;

    // Cleanup history
    const histEl = $("historyList");
    histEl.innerHTML = "";
    const hist = ov.history || [];
    if (!hist.length) {
      histEl.innerHTML = `<div class="empty-well">No cleanups logged yet.</div>`;
    } else {
      hist.forEach((h) => {
        const row = document.createElement("div");
        row.className = "history-row";
        row.innerHTML = `<span>${h.title} <small style="opacity:.65">(${h.timestamp})</small></span><strong>${fmtSize(h.freed_mb)}</strong>`;
        histEl.appendChild(row);
      });
    }
  }

  async function scanBloat() {
    renderPanelLoader($("bloatList"), "Scanning Windows C: Drive Caches...", "Checking Temp, Windows Update, Browser Caches, GPU Installers & Recycle Bin");
    const finish = startActivity([
      "Measuring Windows & User Temp + Crash Dumps...",
      "Inspecting Windows Update & Browser Image Caches...",
      "Checking GPU Installers, Dev Caches & Recycle Bin...",
    ]);
    const res = await rpc("scan_bloat");
    if (!res || !res.ok) {
      finish("Preview mode");
      $("bloatList").innerHTML = `<div class="empty-well">Open ClearDrive.exe on Windows to scan live C: drive bloat.</div>`;
      return;
    }
    finish(`C: Bloat scan complete — ${fmtSize(res.total_safe_mb || 0)} safe to clean ✓`);
    state.bloatCategories = res.categories || [];
    $("reclaimableVal").textContent = fmtSize(res.total_safe_mb || 0);

    const list = $("bloatList");
    list.innerHTML = "";
    state.bloatCategories.forEach((cat) => {
      const row = document.createElement("label");
      row.className = `bloat-row ${cat.cleanable ? "" : "is-advisor"}`;
      const checkHtml = cat.cleanable
        ? `<input type="checkbox" class="bloat-check" data-bloat-id="${cat.id}" ${cat.selected ? "checked" : ""} />`
        : `<span style="font-family:var(--font-mono);font-size:13px;font-weight:700;color:#8a5600;">i</span>`;
      row.innerHTML = `
        ${checkHtml}
        <div>
          <div class="bloat-row__title">${cat.title} <span class="bloat-tag">${cat.tag}</span></div>
          <div class="bloat-row__desc">${cat.desc}</div>
        </div>
        <div class="bloat-row__size">
          <div class="bloat-mb">${fmtSize(cat.mb)}</div>
          <div class="bloat-files">${cat.files} items</div>
        </div>
      `;
      list.appendChild(row);
    });
  }

  async function cleanSelectedBloat() {
    const ids = Array.from(document.querySelectorAll(".bloat-check:checked")).map((c) => c.dataset.bloatId);
    if (!ids.length) return toast("Select at least one safe category first.", true);
    const selectedCats = state.bloatCategories.filter((c) => ids.includes(c.id));
    const estFiles = selectedCats.reduce((sum, c) => sum + Number(c.files || 0), 0);
    const estMb = selectedCats.reduce((sum, c) => sum + Number(c.mb || 0), 0);
    // Conservative hardware estimate (~800 files/s on SSD; switches to live measured speed once running)
    const estSec = Math.max(2, Math.round(estFiles / 800));
    const estLabel = estSec < 60 ? `~${estSec} seconds` : `~${Math.ceil(estSec / 60)} min`;

    const ok = await confirmModal(
      "Clean Selected C: Drive Caches?",
      `Selected ${ids.length} safe categories (${estFiles.toLocaleString()} files · ${fmtSize(estMb)}). Initial estimated time: ${estLabel} (updates live to your real drive speed while cleaning).`,
      {
        badge: "SAFE SYSTEM CACHE CLEANUP",
        isSafe: true,
        warningText: "SAFE TO CLEAN: Only temporary caches, logs, GPU setup leftovers, and/or Recycle Bin are cleaned. All personal files, Windows system files, browser logins, and bookmarks stay 100% intact.",
        okLabel: "YES, CLEAN SAFE CACHES",
      }
    );
    if (!ok) return;
    const beforeFreeGb = state.overview && state.overview.c_drive ? state.overview.c_drive.free_gb : "--";
    const labels = state.bloatCategories.filter((c) => ids.includes(c.id)).map((c) => c.title);
    const shortWhat = `Cleaning: ${labels.join(", ")}. Keeps all logins, bookmarks & personal files untouched.`;

    $("cleanBloatBtn").disabled = true;
    $("cleanBloatBtn").textContent = "CLEANING...";
    showCleaningNote("Cleaning Safe C: Caches...", shortWhat);
    const finish = startActivity([
      "Cleaning selected safe Windows caches...",
      "Skipping active/locked files & protecting personal data...",
      "Updating C: drive telemetry...",
    ]);
    try {
      const res = await rpc("clean_bloat", { ids });
      finish(res.ok ? `Cleaned ${fmtSize(res.freed_mb || 0)} safely ✓` : "Cleanup stopped");
      toast(res.ok ? res.message : (res.error || "Cleanup failed."), !res.ok);
      await refreshAll();
      const afterFreeGb = state.overview && state.overview.c_drive ? state.overview.c_drive.free_gb : "--";
      if (res.ok) {
        showRescueReceipt(
          "Safe C: Drive Clean Done",
          `Cleaned ${labels.join(", ")} (${res.deleted_files} items removed; ${res.skipped_locked} in-use skipped).`,
          beforeFreeGb,
          afterFreeGb,
          res.freed_mb || 0
        );
      }
    } catch (err) {
      finish("Cleanup finished in background — click RE-SCAN");
      toast("Cleanup took longer than expected — refreshing C: drive...", true);
      await refreshAll();
    } finally {
      $("cleanBloatBtn").disabled = false;
      $("cleanBloatBtn").textContent = "CLEAN SELECTED";
    }
  }

  /* ==================== CZKAWKA RUST SCANNERS ==================== */
  async function runRustScan(mode, containerId, recycleBtnId, scopeBarId) {
    const box = $(containerId);
    const btn = $(recycleBtnId);
    btn.disabled = true;
    const modeTitle = mode === "dup"
      ? "Czkawka Rust Engine: Scanning Exact Duplicates..."
      : (mode === "video"
        ? "Czkawka Rust Engine: Scanning Duplicate Videos..."
        : (mode === "image"
          ? "Czkawka Rust Engine: Comparing Similar Photos..."
          : (mode === "empty"
            ? "Czkawka Rust Engine: Finding Empty Folders..."
            : (mode === "empty_files" ? "Czkawka Rust Engine: Finding 0-Byte Files..." : "Czkawka Rust Engine: Finding Largest Files..."))));
    renderPanelLoader(box, modeTitle, "Scanning personal folders only (C:\\Windows, Program Files & AppData protected)");
    const finish = startActivity([
      `${modeTitle}`,
      "Hashing & grouping files with multithreaded Rust engine...",
      "Filtering protected system paths & preparing safe results...",
    ]);

    const res = await rpc("czkawka_scan", { mode, custom_dir: state.customDirs[mode] || "" });
    if (!res || !res.ok) {
      finish("Scan unavailable");
      box.innerHTML = `<div class="empty-well">${(res && res.error) || "Scan unavailable in browser preview."}</div>`;
      return;
    }
    finish(`Rust ${mode.toUpperCase()} scan complete — ${(res.items || []).length} results (${fmtSize(res.total_wasted_mb)}) ✓`);

    if (res.scanned_dirs && $(scopeBarId)) {
      $(scopeBarId).textContent = `Scanned: ${res.scanned_dirs.join(" · ")}  |  Found: ${fmtSize(res.total_wasted_mb)}`;
    }

    const items = res.items || [];
    box.innerHTML = "";
    if (!items.length) {
      box.innerHTML = `<div class="empty-well">Clean! No ${mode === "dup" ? "duplicate files" : (mode === "image" ? "similar photos" : "large files")} found in scanned folders.</div>`;
      return;
    }

    if (mode === "dup" || mode === "image" || mode === "video") {
      items.forEach((grp, idx) => {
        const card = document.createElement("div");
        card.className = "dup-group";
        let rowsHtml = "";
        const cbMode = mode === "video" ? "dup" : mode;
        (grp.files || []).forEach((f, fIdx) => {
          const check = f.keep
            ? `<span class="keep-pill">KEEP</span>`
            : `<input type="checkbox" class="bloat-check rust-file-cb" data-mode="${cbMode}" data-path="${escapeAttr(f.path)}" checked />`;
          const thumbId = `thumb_${idx}_${fIdx}`;
          const thumbHtml = mode === "image" ? `<img class="file-thumb" id="${thumbId}" alt="Preview" data-thumb-path="${escapeAttr(f.path)}" />` : "";
          rowsHtml += `
            <div class="file-row ${mode === "image" ? "file-row--with-thumb" : ""}">
              ${check}
              ${thumbHtml}
              <div>
                <div class="file-row__name">${escapeHtml(f.name)} ${f.dims ? `<small style="opacity:.65">(${f.dims})</small>` : ""}</div>
                <div class="file-row__dir">${escapeHtml(f.dir)}</div>
              </div>
              <div class="bloat-mb" style="font-size:12px;">${fmtSize(f.mb)}</div>
              <button type="button" class="hw-btn hw-btn--metal hw-btn--sm" data-reveal="${escapeAttr(f.path)}">OPEN</button>
            </div>
          `;
        });
        card.innerHTML = `
          <div class="dup-group__head">
            <span>GROUP #${idx + 1} · ${grp.count} FILES</span>
            <span>RECLAIMABLE: ${fmtSize(grp.waste_mb)}</span>
          </div>
          ${rowsHtml}
        `;
        box.appendChild(card);
      });
      if (mode === "image") loadThumbnails(box);
      btn.disabled = false;
    } else if (mode === "big" || mode === "empty" || mode === "empty_files") {
      items.forEach((f) => {
        const card = document.createElement("div");
        card.className = "dup-group";
        const autoCheck = (mode === "empty" || mode === "empty_files") ? "checked" : "";
        card.innerHTML = `
          <div class="file-row">
            <input type="checkbox" class="bloat-check rust-file-cb" data-mode="big" data-path="${escapeAttr(f.path)}" ${autoCheck} />
            <div>
              <div class="file-row__name">${escapeHtml(f.name || f.path)}</div>
              <div class="file-row__dir">${escapeHtml(f.dir || f.path)}</div>
            </div>
            <div class="bloat-mb" style="font-size:13px;">${mode === "empty" ? "EMPTY DIR" : (mode === "empty_files" ? "0 B" : fmtSize(f.mb))}</div>
            <button type="button" class="hw-btn hw-btn--metal hw-btn--sm" data-reveal="${escapeAttr(f.path)}">OPEN</button>
          </div>
        `;
        box.appendChild(card);
      });
      btn.disabled = false;
    }
    playClickSfx(true);
    toast(`Czkawka scan complete — ${items.length} results (${fmtSize(res.total_wasted_mb)}).`);
  }

  async function loadThumbnails(container) {
    const imgs = Array.from(container.querySelectorAll("img[data-thumb-path]")).slice(0, 40);
    for (const img of imgs) {
      try {
        const res = await rpc("get_thumb", { path: img.dataset.thumbPath });
        if (res && res.ok && res.data_url) img.src = res.data_url;
      } catch {}
    }
  }

  let liveMapFolders = [];
  let mapClockInterval = null;
  let mapStartMs = 0;
  let mapLastPct = 0;

  function stopMapClock() {
    if (mapClockInterval) {
      clearInterval(mapClockInterval);
      mapClockInterval = null;
    }
  }

  function renderSpaceMapRows(folders) {
    const mapEl = $("spaceMapList");
    if (!mapEl) return;
    mapEl.innerHTML = "";
    const sorted = folders.slice().sort((a, b) => Number(b.gb || 0) - Number(a.gb || 0));
    const maxGb = Math.max(0.1, ...sorted.map((x) => Number(x.gb || 0)));
    sorted.forEach((f) => {
      const pct = Math.min(100, Math.round((Number(f.gb || 0) / maxGb) * 100));
      const row = document.createElement("div");
      row.className = "map-row";
      row.innerHTML = `
        <div class="map-row__top">
          <div>
            <div class="file-row__name">${escapeHtml(f.label)} <span class="bloat-tag">${f.kind}</span></div>
            <div class="file-row__dir">${escapeHtml(f.hint)}</div>
          </div>
          <div style="display:flex;align-items:center;gap:8px;">
            <strong style="font-family:var(--font-mono);font-size:13px;">${f.gb >= 1 ? `${f.gb} GB` : `${f.mb} MB`}</strong>
            <button type="button" class="hw-btn hw-btn--metal hw-btn--sm" data-reveal="${escapeAttr(f.path)}">OPEN</button>
          </div>
        </div>
        <div class="map-bar"><div class="map-bar__fill" style="width:${pct}%"></div></div>
      `;
      mapEl.appendChild(row);
    });
  }

  function handleLiveMapProgress(ev) {
    if (loaderInterval) { clearInterval(loaderInterval); loaderInterval = null; }
    if (loaderHideTimer) { clearTimeout(loaderHideTimer); loaderHideTimer = null; }

    if (ev.folder) {
      liveMapFolders.push(ev.folder);
      renderSpaceMapRows(liveMapFolders);
    }

    const box = $("oledLoader");
    const led = $("loaderLed");
    const txt = $("loaderText");
    const meta = $("loaderTimer");
    const fill = $("loaderFill");
    const pct = Math.min(100, Math.max(0, Number(ev.pct || 0)));
    mapLastPct = pct;
    if (box) {
      box.hidden = false;
      box.classList.toggle("is-complete", pct >= 100);
      if (led) led.className = pct >= 100 ? "led led--green" : "led led--amber is-pulsing";
      if (txt) {
        txt.textContent = pct >= 100
          ? `Space Map complete (${ev.total} / ${ev.total} folders) ✓`
          : `Space Map: ${ev.done} / ${ev.total} folders done — finishing remaining large folder(s)...`;
      }
      if (fill) fill.style.width = `${pct}%`;
      if (meta) meta.textContent = `${ev.elapsed_sec}s · ${pct}%`;
      if (pct >= 100) {
        stopMapClock();
        loaderHideTimer = setTimeout(() => { box.hidden = true; }, 3200);
      }
    }
  }

  async function scanSpaceMapAndApps() {
    liveMapFolders = [];
    mapLastPct = 0;
    mapStartMs = Date.now();
    stopMapClock();
    if (loaderInterval) { clearInterval(loaderInterval); loaderInterval = null; }
    if (loaderHideTimer) { clearTimeout(loaderHideTimer); loaderHideTimer = null; }

    // Smooth 100ms live stopwatch so the timer NEVER freezes while waiting on C:\Windows
    const box = $("oledLoader");
    if (box) {
      box.hidden = false;
      box.classList.remove("is-complete");
      $("loaderLed").className = "led led--amber is-pulsing";
      $("loaderText").textContent = "Parallel Win32 scan running across C: folders...";
      $("loaderFill").style.width = "4%";
      $("loaderTimer").textContent = "0.0s · 0%";
    }
    mapClockInterval = setInterval(() => {
      const sec = ((Date.now() - mapStartMs) / 1000).toFixed(1);
      if ($("loaderTimer")) $("loaderTimer").textContent = `${sec}s · ${mapLastPct}%`;
    }, 100);

    renderPanelLoader($("spaceMapList"), "Parallel Win32 Space Scan...", "Measuring folders across CPU cores — results appear live as each finishes");
    renderPanelLoader($("heavyAppsList"), "Reading Installed Apps on C:...", "Loading instantly from Windows Registry...");

    // 1. Fire the 3 FAST panels immediately so they render in <0.5s without waiting on C:\Windows!
    rpc("list_heavy_apps").then((appsRes) => {
      const appsEl = $("heavyAppsList");
      appsEl.innerHTML = "";
      if (appsRes && appsRes.ok && appsRes.apps && appsRes.apps.length) {
        appsRes.apps.forEach((a) => {
          const row = document.createElement("div");
          row.className = "map-row";
          row.innerHTML = `
            <div class="map-row__top">
              <div>
                <div class="file-row__name">${escapeHtml(a.name)}</div>
                <div class="file-row__dir">${escapeHtml(a.publisher || a.location || "Installed on C:")}</div>
              </div>
              <strong style="font-family:var(--font-mono);font-size:13px;">${fmtSize(a.mb)}</strong>
            </div>
          `;
          appsEl.appendChild(row);
        });
      } else {
        appsEl.innerHTML = `<div class="empty-well">No large installed apps reported on C:.</div>`;
      }
    }).catch(() => {});

    rpc("shadow_stats").then((shadowRes) => {
      if (shadowRes && shadowRes.summary) {
        $("shadowSummaryTag").textContent = shadowRes.needs_admin ? "ADMIN REQUIRED" : (shadowRes.used || "CHECKED");
        $("shadowDesc").textContent = shadowRes.summary;
      }
    }).catch(() => {});

    rpc("user_folders_status").then((libsRes) => {
      const libsEl = $("userFoldersAdvisor");
      if (!libsEl) return;
      libsEl.innerHTML = "";
      if (libsRes && libsRes.ok && libsRes.folders && libsRes.folders.length) {
        libsRes.folders.forEach((lf) => {
          const r = document.createElement("div");
          r.className = "history-row";
          r.style.alignItems = "center";
          r.innerHTML = `
            <span><strong>${lf.name}</strong> · ${lf.on_c ? "<span style='color:#bd3f14'>On C:</span>" : "<span style='color:#1c6b39'>Already off C:</span>"} (${lf.gb >= 1 ? `${lf.gb} GB` : `${lf.mb} MB`})</span>
            <button type="button" class="hw-btn hw-btn--metal hw-btn--sm" data-reveal="${escapeAttr(lf.path)}">OPEN</button>
          `;
          libsEl.appendChild(r);
        });
      }
    }).catch(() => {});

    // 2. Run multi-core Win32 Space Map (streams each folder live into UI via map_progress events)
    try {
      const mapRes = await rpc("scan_space_map");
      stopMapClock();
      if (mapRes && mapRes.ok && mapRes.folders && mapRes.folders.length) {
        renderSpaceMapRows(mapRes.folders);
        if ($("oledLoader")) {
          $("oledLoader").classList.add("is-complete");
          $("loaderLed").className = "led led--green";
          $("loaderFill").style.width = "100%";
          $("loaderTimer").textContent = `${mapRes.elapsed_sec}s · 100%`;
          $("loaderText").textContent = `Space Map complete (${mapRes.folders.length} folders) ✓`;
          loaderHideTimer = setTimeout(() => { $("oledLoader").hidden = true; }, 3200);
        }
        playClickSfx(true);
        toast(`C: Drive Space Map finished in ${mapRes.elapsed_sec || "a few"}s!`);
      } else {
        $("spaceMapList").innerHTML = `<div class="empty-well">Open ClearDrive.exe on Windows to view C: Space Map.</div>`;
      }
    } finally {
      stopMapClock();
    }
  }

  async function scanOldInstallers() {
    const box = $("bigResults");
    $("recycleBigBtn").disabled = true;
    renderPanelLoader(box, "Scanning Downloads for Old Setups...", "Looking strictly for .exe, .msi, .msix, .iso & .cab setup installers");
    const finish = startActivity([
      "Checking Downloads folder for forgotten setup installers...",
      "Sorting installers by size & age in days...",
    ]);
    const res = await rpc("scan_old_installers");
    if (!res || !res.ok) {
      finish("Scan unavailable");
      box.innerHTML = `<div class="empty-well">Open ClearDrive.exe on Windows to scan Downloads installers.</div>`;
      return;
    }
    finish(`Found ${(res.items || []).length} setup installer(s) (${fmtSize(res.total_mb)}) ✓`);
    $("bigScopeBar").textContent = `Downloads Setup Installers (.exe/.msi/.iso only — NEVER touches docs/photos) | Total: ${fmtSize(res.total_mb)}`;
    box.innerHTML = "";
    const items = res.items || [];
    if (!items.length) {
      box.innerHTML = `<div class="empty-well">Clean! No old .exe / .msi / .iso installers found in Downloads.</div>`;
      return;
    }
    items.forEach((f) => {
      const card = document.createElement("div");
      card.className = "dup-group";
      card.innerHTML = `
        <div class="file-row">
          <input type="checkbox" class="bloat-check rust-file-cb" data-mode="big" data-path="${escapeAttr(f.path)}" ${f.old ? "checked" : ""} />
          <div>
            <div class="file-row__name">${escapeHtml(f.name)} <span class="bloat-tag">${f.age_days}d old</span></div>
            <div class="file-row__dir">${escapeHtml(f.dir)}</div>
          </div>
          <div class="bloat-mb" style="font-size:13px;">${fmtSize(f.mb)}</div>
          <button type="button" class="hw-btn hw-btn--metal hw-btn--sm" data-reveal="${escapeAttr(f.path)}">OPEN</button>
        </div>
      `;
      box.appendChild(card);
    });
    $("recycleBigBtn").disabled = false;
    toast(`Found ${items.length} setup installer(s) in Downloads (${fmtSize(res.total_mb)}).`);
  }

  async function recycleSelected(mode, rescanFn) {
    const paths = Array.from(document.querySelectorAll(`.rust-file-cb[data-mode="${mode}"]:checked`)).map((c) => c.dataset.path);
    if (!paths.length) return toast("Check at least one file to move to Recycle Bin.", true);

    const risk = analyzeFileRisks(paths);
    const ok = await confirmModal(
      `Move ${paths.length} File(s) to Recycle Bin?`,
      "Nothing is permanently deleted — files go to the Windows Recycle Bin first so you can undo if needed. Please verify the file list below before proceeding:",
      {
        badge: risk.badge,
        isSafe: !risk.hasPersonalRisk,
        warningText: risk.warningText,
        previewPaths: paths,
        okLabel: risk.hasPersonalRisk ? "I CHECKED — MOVE TO RECYCLE BIN" : "MOVE TO RECYCLE BIN",
      }
    );
    if (!ok) return;
    const beforeFreeGb = state.overview && state.overview.c_drive ? state.overview.c_drive.free_gb : "--";
    showCleaningNote(
      `Moving ${paths.length} Item(s) to Recycle Bin...`,
      "Moving only your selected files safely to the Windows Recycle Bin (never permanently deleted — undoable anytime)."
    );
    const res = await rpc("recycle_files", { paths });
    toast(res.ok ? res.message : (res.error || "Could not move files."), !res.ok);
    await refreshOverview();
    const afterFreeGb = state.overview && state.overview.c_drive ? state.overview.c_drive.free_gb : "--";
    if (res.ok) {
      showRescueReceipt(
        `Moved ${res.moved} Item(s) to Recycle Bin`,
        "Selected files are safely inside the Windows Recycle Bin — restore anytime if needed.",
        beforeFreeGb,
        afterFreeGb,
        res.freed_mb || 0
      );
    }
    if (res.ok && rescanFn) rescanFn();
  }

  function escapeHtml(s) {
    return String(s || "").replace(/[&<>"']/g, (m) => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", "\"": "&quot;", "'": "&#39;" }[m]));
  }
  function escapeAttr(s) {
    return escapeHtml(s);
  }

  async function refreshOverview() {
    renderOverview(await rpc("overview"));
  }

  async function refreshAll() {
    await refreshOverview();
    await scanBloat();
  }

  function wire() {
    // Hardware Mode Tabs
    document.querySelectorAll(".mode-key").forEach((key) => {
      key.addEventListener("click", () => {
        const target = key.dataset.tab;
        document.querySelectorAll(".mode-key").forEach((k) => {
          const on = k.dataset.tab === target;
          k.classList.toggle("is-active", on);
          k.setAttribute("aria-selected", String(on));
        });
        document.querySelectorAll(".panel").forEach((p) => p.classList.toggle("is-active", p.id === target));
      });
    });

    // Tactile Sound FX click on hardware buttons & tabs
    document.body.addEventListener("click", (e) => {
      if (e.target.closest(".hw-btn, .mode-key, .rocker-switch")) playClickSfx(false);
    });

    // SFX toggle & System Tray & Clean Note Close & Receipt Export
    $("sfxToggleBtn").addEventListener("click", () => {
      state.sfxEnabled = !state.sfxEnabled;
      $("sfxToggleBtn").textContent = state.sfxEnabled ? "SFX: ON" : "SFX: OFF";
    });
    $("trayBtn").addEventListener("click", () => {
      if (isNative) window.chrome.webview.postMessage({ id: "tray", action: "minimize_tray", payload: {} });
    });
    $("cleanNoteCloseBtn").addEventListener("click", () => { $("cleanNotePopup").hidden = true; });
    $("exportReceiptBtn").addEventListener("click", async () => {
      const res = await rpc("export_receipt", { text: state.lastReceiptText });
      toast(res.ok ? res.message : (res.error || "Export failed."), !res.ok);
    });
    $("openSysProtBtn").addEventListener("click", async () => {
      const res = await rpc("open_sys_protection");
      toast(res.ok ? res.message : (res.error || "Could not open System Protection."), !res.ok);
    });

    // Guide modal
    const guideDlg = $("guideDialog");
    $("guideBtn").addEventListener("click", () => {
      if (guideDlg && !guideDlg.open) guideDlg.showModal();
    });
    $("guideCloseBtn").addEventListener("click", () => { if (guideDlg.open) guideDlg.close(); });
    $("guideCloseTopBtn").addEventListener("click", () => { if (guideDlg.open) guideDlg.close(); });
    guideDlg.addEventListener("click", (e) => {
      if (e.target === guideDlg) guideDlg.close();
    });

    // Header actions
    $("adminBtn").addEventListener("click", () => {
      if (isNative) window.chrome.webview.postMessage({ id: "uac", action: "restart_admin", payload: {} });
    });
    $("masterScanBtn").addEventListener("click", async () => {
      document.querySelector('.mode-key[data-tab="tab-bloat"]').click();
      await refreshAll();
      toast("C: Drive bloat scan refreshed.");
    });

    // Bloat panel
    $("rescanBloatBtn").addEventListener("click", refreshAll);
    $("cleanBloatBtn").addEventListener("click", cleanSelectedBloat);
    $("cleanmgrBtn").addEventListener("click", async () => {
      const res = await rpc("open_cleanmgr");
      toast(res.ok ? res.message : (res.error || "Could not open Disk Cleanup."), !res.ok);
    });
    $("scanMapBtn").addEventListener("click", scanSpaceMapAndApps);
    $("openWinAppsBtn").addEventListener("click", async () => {
      const res = await rpc("open_win_apps");
      toast(res.ok ? res.message : (res.error || "Could not open Windows Apps."), !res.ok);
    });
    $("scanInstallersBtn").addEventListener("click", scanOldInstallers);
    $("desktopShortcutBtn").addEventListener("click", async () => {
      const res = await rpc("create_shortcut");
      toast(res.ok ? res.message : (res.error || "Shortcut creation failed."), !res.ok);
    });
    $("dismBtn").addEventListener("click", async () => {
      const ok = await confirmModal(
        "Run Official Windows DISM WinSxS Trim?",
        "Runs DISM /Online /Cleanup-Image /StartComponentCleanup (may take 1–2 minutes). Safely removes old Windows Update backups from C:\\Windows\\WinSxS."
      );
      if (!ok) return;
      $("dismBtn").disabled = true;
      $("dismBtn").textContent = "RUNNING DISM...";
      const finish = startActivity([
        "Running official Windows DISM /StartComponentCleanup...",
        "Trimming superseded Windows Update backups in WinSxS (takes 1–2 min)...",
        "Verifying Windows component store integrity...",
      ]);
      try {
        const res = await rpc("dism_cleanup");
        finish(res.ok ? `DISM complete — freed ~${fmtSize(res.freed_mb || 0)} ✓` : "DISM stopped");
        toast(res.ok ? res.message : (res.error || "DISM failed."), !res.ok);
        await refreshOverview();
      } finally {
        $("dismBtn").disabled = false;
        $("dismBtn").textContent = "RUN SAFE DISM CLEANUP";
      }
    });
    $("hiberOffBtn").addEventListener("click", async () => {
      const ok = await confirmModal("Disable Windows Hibernation?", "Deletes C:\\hiberfil.sys immediately (frees 6–12 GB). Normal Sleep and Shut Down continue working normally.");
      if (!ok) return;
      const res = await rpc("hibernate_toggle", { enable: false });
      toast(res.ok ? res.message : (res.error || "Requires Admin."), !res.ok);
      await refreshOverview();
    });
    $("hiberOnBtn").addEventListener("click", async () => {
      const res = await rpc("hibernate_toggle", { enable: true });
      toast(res.ok ? res.message : (res.error || "Requires Admin."), !res.ok);
      await refreshOverview();
    });

    // Pick custom folder helpers
    const wirePick = (btnId, mode, scopeId) => {
      $(btnId).addEventListener("click", async () => {
        const res = await rpc("pick_folder");
        if (res && res.ok && res.path) {
          state.customDirs[mode] = res.path;
          $(scopeId).textContent = `Custom Folder Selected: ${res.path} (System folders still protected)`;
          toast(`Selected folder: ${res.path}`);
        }
      });
    };
    wirePick("pickDupFolderBtn", "dup", "dupScopeBar");
    wirePick("pickBigFolderBtn", "big", "bigScopeBar");
    wirePick("pickImgFolderBtn", "image", "imgScopeBar");

    // Czkawka scans & recycle
    const scanDup = () => { state.activeDupMode = "dup"; return runRustScan("dup", "dupResults", "recycleDupBtn", "dupScopeBar"); };
    const scanVideoDup = () => { state.activeDupMode = "video"; return runRustScan("video", "dupResults", "recycleDupBtn", "dupScopeBar"); };
    const scanBig = () => { state.activeBigMode = "big"; return runRustScan("big", "bigResults", "recycleBigBtn", "bigScopeBar"); };
    const scanEmpty = () => { state.activeBigMode = "empty"; return runRustScan("empty", "bigResults", "recycleBigBtn", "bigScopeBar"); };
    const scanZero = () => { state.activeBigMode = "empty_files"; return runRustScan("empty_files", "bigResults", "recycleBigBtn", "bigScopeBar"); };
    const scanImg = () => runRustScan("image", "imgResults", "recycleImgBtn", "imgScopeBar");
    $("scanDupBtn").addEventListener("click", scanDup);
    $("scanVideoDupBtn").addEventListener("click", scanVideoDup);
    $("scanBigBtn").addEventListener("click", scanBig);
    $("scanEmptyFoldersBtn").addEventListener("click", scanEmpty);
    $("scanZeroFilesBtn").addEventListener("click", scanZero);
    $("scanImgBtn").addEventListener("click", scanImg);
    $("recycleDupBtn").addEventListener("click", () => recycleSelected("dup", state.activeDupMode === "video" ? scanVideoDup : scanDup));
    $("recycleBigBtn").addEventListener("click", () => recycleSelected("big", state.activeBigMode === "empty" ? scanEmpty : (state.activeBigMode === "empty_files" ? scanZero : scanBig)));
    $("recycleImgBtn").addEventListener("click", () => recycleSelected("image", scanImg));

    // Reveal file in Windows Explorer
    document.body.addEventListener("click", (e) => {
      const btn = e.target.closest("[data-reveal]");
      if (btn) rpc("reveal_file", { path: btn.dataset.reveal });
    });

    // Auto-Guard panel
    $("thresholdRange").addEventListener("input", () => {
      $("thresholdVal").textContent = `${$("thresholdRange").value} GB FREE`;
    });
    $("saveGuardBtn").addEventListener("click", async () => {
      const res = await rpc("auto_guard_save", {
        enabled: $("autoGuardToggle").checked,
        threshold_gb: Number($("thresholdRange").value),
      });
      toast(res.ok ? res.message : (res.error || "Failed to save Auto-Guard."), !res.ok);
    });

    // Open qarmin/czkawka GitHub repo credit link
    $("openCzkawkaRepoBtn").addEventListener("click", () => {
      rpc("open_url", { url: "https://github.com/qarmin/czkawka" });
    });
  }

  document.addEventListener("DOMContentLoaded", () => {
    wire();
    refreshAll();
  });
})();
