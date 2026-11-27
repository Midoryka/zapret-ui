(() => {
  const urlParams = new URLSearchParams(window.location.search);
  const AUTH_TOKEN = urlParams.get("token") || "";

  const state = {
    status: null,
    strategies: [],
    lists: [],
    fakes: null,
    diagnostics: [],
    logs: [],
    testState: null,
    hostsCheck: null,
    activeTab: "dashboard",
    launchMode: "standalone", // standalone | service
    strategyFilterCat: "all",
    strategySearch: "",
    testType: "standard",
    testScope: "all",
    selectedTestStrategies: new Set(),
    activeListName: "list-general-user.txt", // or "__hosts__"
    listDirty: false,
    lang: "ru",
    theme: "dark",
    uptimeTimer: null,
    tgProxy: null,       // TgProxyStatus from API
    tgUptimeTimer: null,
    activeProgram: "zapret" // "zapret" | "tgproxy"
  };

  const $ = (id) => document.getElementById(id);
  const esc = (s) =>
    String(s ?? "")
      .replace(/&/g, "&amp;")
      .replace(/</g, "&lt;")
      .replace(/>/g, "&gt;")
      .replace(/"/g, "&quot;")
      .replace(/'/g, "&#39;");

  function t(key) {
    const dict = (window.I18N && window.I18N[state.lang]) || window.I18N.ru;
    return dict[key] || key;
  }

  function applyI18n() {
    document.documentElement.lang = state.lang;
    document.querySelectorAll("[data-i18n]").forEach((el) => {
      const key = el.getAttribute("data-i18n");
      if (key) el.textContent = t(key);
    });
    $("langToggleBtn").textContent = state.lang.toUpperCase();
  }

  function applyTheme(theme) {
    state.theme = theme === "light" ? "light" : "dark";
    document.documentElement.setAttribute("data-theme", state.theme);
    const sel = $("settingThemeSelect");
    if (sel) sel.value = state.theme;
  }

  function toast(message, type = "ok") {
    const stack = $("toastStack");
    while (stack.children.length >= 2) {
      stack.firstElementChild?.remove();
    }
    const el = document.createElement("div");
    el.className = `toast ${type === "err" ? "err" : "ok"}`;
    el.textContent = message;
    stack.appendChild(el);
    setTimeout(() => {
      el.style.opacity = "0";
      el.style.transform = "translateY(8px)";
      setTimeout(() => el.remove(), 220);
    }, 2800);
  }

  async function api(path, options = {}) {
    const headers = new Headers(options.headers || {});
    if (AUTH_TOKEN) headers.set("X-Zapret-Token", AUTH_TOKEN);
    if (options.body && !headers.has("Content-Type")) {
      headers.set("Content-Type", "application/json");
    }
    const resp = await fetch(path, { ...options, headers });
    if (!resp.ok) {
      let errMsg = `HTTP ${resp.status}`;
      try {
        const j = await resp.json();
        errMsg = j.message || j.error || errMsg;
      } catch {}
      throw new Error(errMsg);
    }
    return resp.json();
  }

  async function withBusy(btn, fn) {
    if (!btn) return fn();
    if (btn.disabled) return;
    btn.disabled = true;
    const orig = btn.innerHTML;
    try {
      return await fn();
    } finally {
      btn.disabled = false;
      if (btn.innerHTML !== orig && btn.dataset.keepText !== "1") {
        // leave updated state handlers in charge
      }
    }
  }

  function openModal(title, bodyHtml, footerButtons = []) {
    $("modalTitle").textContent = title;
    $("modalBody").innerHTML = bodyHtml;
    const footer = $("modalFooter");
    footer.innerHTML = "";
    footerButtons.forEach((b) => {
      const btn = document.createElement("button");
      btn.className = b.className || "btn btn-ghost";
      btn.textContent = b.label;
      btn.onclick = async () => {
        if (b.onClick) await b.onClick(btn);
        if (b.close !== false) closeModal();
      };
      footer.appendChild(btn);
    });
    $("modalBackdrop").classList.remove("hidden");
  }

  function closeModal() {
    $("modalBackdrop").classList.add("hidden");
  }

  function showElevationPrompt(autoStrategyId = null, reasonText = null) {
    openModal(
      state.lang === "ru" ? "Требуются права администратора" : "Administrator Privileges Required",
      `<p>${esc(reasonText || (state.lang === "ru"
        ? "Для управления драйвером WinDivert и службами Windows приложению требуются права администратора (UAC)."
        : "Managing WinDivert driver and Windows services requires Administrator privileges."))}</p>
       <p class="muted tiny">${state.lang === "ru"
         ? "После подтверждения UAC приложение перезапустится с правами администратора и автоматически продолжит работу."
         : "After UAC confirmation the app will restart elevated."}</p>`,
      [
        { label: state.lang === "ru" ? "Отмена" : "Cancel", className: "btn btn-ghost" },
        {
          label: state.lang === "ru" ? "Выдать права (UAC)" : "Restart Elevated",
          className: "btn btn-primary",
          onClick: async () => {
            const res = await api("/api/elevate", {
              method: "POST",
              body: JSON.stringify({ autoStrategyId })
            });
            toast(res.message, res.success ? "ok" : "err");
          }
        }
      ]
    );
  }

  function handleActionResult(res, pendingStrategyId = null) {
    if (res.requiresElevation) {
      showElevationPrompt(pendingStrategyId, res.message);
      return false;
    }
    toast(res.message || (res.success ? "OK" : "Error"), res.success ? "ok" : "err");
    return res.success;
  }

  function switchTab(tabId) {
    state.activeTab = tabId;
    document.querySelectorAll(".nav-item").forEach((b) => {
      b.classList.toggle("active", b.dataset.tab === tabId);
    });
    document.querySelectorAll(".tab-panel").forEach((p) => {
      p.classList.toggle("active", p.id === `tab-${tabId}`);
    });

    if (tabId === "dashboard") state.activeProgram = "zapret";
    if (tabId === "tgproxy") {
      state.activeProgram = "tgproxy";
      refreshTgProxy();
    }
    if (tabId === "diagnostics" && state.diagnostics.length === 0) loadDiagnostics();
    if (tabId === "lists") loadLists();
    if (tabId === "tests") loadSavedReports();
    if (tabId === "strategies") loadFakes();

    syncProgramSwitchers();
  }

  async function refreshAll() {
    try {
      const [status, strategies, logs, testState, tgProxy] = await Promise.all([
        api("/api/status"),
        api("/api/strategies"),
        api("/api/logs"),
        api("/api/tests/state"),
        api("/api/tgproxy/status")
      ]);
      state.status = status;
      state.strategies = strategies;
      state.logs = logs;
      state.testState = testState;
      state.tgProxy = tgProxy;

      if (status.uiSettings) {
        state.lang = status.uiSettings.language || "ru";
        state.activeProgram = status.uiSettings.activeProgram || "zapret";
        applyTheme(status.uiSettings.theme || "dark");
        applyI18n();
      }

      renderStatus();
      renderStrategies();
      renderTestPicker();
      renderTestState(testState);
      renderLogs();
      renderSettings();
      renderTgProxy();
      syncProgramSwitchers();
      syncAllTgDots();
    } catch (err) {
      toast(err.message, "err");
    }
  }

  function renderStatus() {
    const st = state.status;
    if (!st) return;

    $("versionBadge").textContent = `v${st.uiVersion || "0.4.0"}`;
    $("platformChip").textContent = st.platform.toUpperCase();
    $("strategiesCountPill").textContent = String(state.strategies.length);

    // Admin / Driver pill
    const dot = $("adminDot");
    const adminTitle = $("adminTitle");
    const driverSub = $("driverSub");
    const elevBtn = $("elevateSidebarBtn");

    if (st.isAdmin) {
      dot.className = "status-dot ok";
      adminTitle.textContent = st.platform === "windows" ? (state.lang === "ru" ? "Администратор" : "Administrator") : "Root";
      elevBtn.classList.add("hidden");
    } else {
      dot.className = st.platform === "windows" ? "status-dot" : "status-dot ok";
      adminTitle.textContent = st.platform === "windows"
        ? (state.lang === "ru" ? "Без прав админа" : "Standard User")
        : (state.lang === "ru" ? "Пользовательский режим" : "User Mode");
      if (st.platform === "windows") elevBtn.classList.remove("hidden");
    }
    driverSub.textContent = st.engineBinaryPresent
      ? `${st.engineBinaryName} · ${st.driverPresent ? "Driver OK" : "No driver"}`
      : `${st.engineBinaryName} missing`;

    // Top banner if missing binary or Windows non-admin
    const banner = $("topAlertBanner");
    if (st.platform === "windows" && !st.isAdmin) {
      banner.classList.remove("hidden");
      $("topAlertText").textContent = state.lang === "ru"
        ? "Для запуска обхода и управления службой WinDivert нужны права администратора."
        : "Administrator rights are required to start WinDivert DPI bypass.";
      $("topAlertActionBtn").textContent = t("btn_elevate");
      $("topAlertActionBtn").onclick = () => showElevationPrompt();
    } else if (!st.engineBinaryPresent) {
      banner.classList.remove("hidden");
      $("topAlertText").textContent = st.platformNotesRu || `${st.engineBinaryName} not found.`;
      $("topAlertActionBtn").textContent = t("nav_diagnostics");
      $("topAlertActionBtn").onclick = () => switchTab("diagnostics");
    } else {
      banner.classList.add("hidden");
    }

    // Launch mode auto-sync
    if (st.isServiceRunning) state.launchMode = "service";
    $("launchModeSeg").querySelectorAll(".seg-btn").forEach((b) => {
      b.classList.toggle("active", b.dataset.mode === state.launchMode);
    });
    $("launchModeHint").textContent = state.launchMode === "service" ? t("hint_service") : t("hint_standalone");

    // Hero card
    const active = st.isServiceRunning || st.isStandaloneRunning;
    const heroCard = $("heroCard");
    heroCard.classList.toggle("is-active", active);

    const badge = $("heroStatusBadge");
    badge.className = `status-badge ${active ? "on" : "off"}`;
    if (st.isServiceRunning) badge.textContent = t("status_on_service");
    else if (st.isStandaloneRunning) badge.textContent = t("status_on_standalone");
    else badge.textContent = t("status_off");

    const activeName = st.isServiceRunning
      ? st.serviceStrategy
      : st.activeStandaloneStrategy;

    if (active) {
      $("heroHeadline").textContent = t("hero_on_title");
      const stratSuffix = activeName ? ` (${activeName})` : "";
      $("heroSubline").textContent = st.isServiceRunning
        ? (state.lang === "ru"
            ? `Служба работает в фоне${stratSuffix} и запускается автоматически при старте ПК.`
            : `Background OS service running${stratSuffix}.`)
        : (state.lang === "ru"
            ? `Соединение активно${stratSuffix} — Discord, YouTube и сервисы работают.`
            : `Connection active${stratSuffix} — Discord, YouTube and services are reachable.`);
      $("heroApplyBtn").textContent = state.launchMode === "service"
        ? (state.lang === "ru" ? "Обновить службу" : "Update Service")
        : (state.lang === "ru" ? "Перезапустить" : "Restart");
    } else {
      $("heroHeadline").textContent = t("hero_off_title");
      $("heroSubline").textContent = t("hero_off_sub");
      $("heroApplyBtn").textContent = state.launchMode === "service"
        ? (state.lang === "ru" ? "Установить службу" : "Install Service")
        : t("btn_start");
    }

    if (st.standalonePid) {
      $("heroPidBadge").textContent = `PID ${st.standalonePid}`;
      $("heroPidBadge").classList.remove("hidden");
    } else {
      $("heroPidBadge").classList.add("hidden");
    }

    updateUptimeBadge(st.isStandaloneRunning ? st.standaloneStartedAt : null);

    // Strategy select dropdown
    const sel = $("dashboardStrategySelect");
    const prevVal = sel.value || st.serviceStrategy || st.activeStandaloneStrategy || st.uiSettings?.lastSelectedStrategy || "general";
    sel.innerHTML = "";
    state.strategies.forEach((s) => {
      const opt = document.createElement("option");
      opt.value = s.id;
      const isRec = st.recommendedStrategy && s.id === st.recommendedStrategy;
      opt.textContent = isRec ? `★ ${s.displayName} (Recommended)` : s.displayName;
      sel.appendChild(opt);
    });
    if ([...sel.options].some((o) => o.value === prevVal)) sel.value = prevVal;

    // Game Filter
    const gf = st.gameFilter;
    $("gfStatusPill").textContent = gf.statusLabel;
    $("gfModeSeg").querySelectorAll(".seg-btn").forEach((b) => {
      b.classList.toggle("active", b.dataset.gf === gf.mode);
    });
    if (document.activeElement !== $("gfTcpInput")) $("gfTcpInput").value = gf.tcpRange;
    if (document.activeElement !== $("gfUdpInput")) $("gfUdpInput").value = gf.udpRange;

    // IPSet
    $("ipsetStatusPill").textContent = st.ipsetMode;
    $("ipsetModeSeg").querySelectorAll(".seg-btn").forEach((b) => {
      b.classList.toggle("active", b.dataset.ipset === st.ipsetMode);
    });
    const ipsetDescriptions = {
      Loaded: state.lang === "ru" ? "Фильтрация по списку ipset-all.txt" : "Using curated ipset-all.txt list",
      None: state.lang === "ru" ? "Фильтрация по IP отключена (только домены)" : "IP list disabled (domains only)",
      Any: state.lang === "ru" ? "Обработка всех IP вне исключений" : "Matching all IPs except exclusions"
    };
    $("ipsetExplain").textContent = ipsetDescriptions[st.ipsetMode] || "";
  }

  function updateUptimeBadge(startedAtIso) {
    clearInterval(state.uptimeTimer);
    const el = $("heroUptimeBadge");
    if (!startedAtIso) {
      el.classList.add("hidden");
      return;
    }
    const startMs = new Date(startedAtIso).getTime();
    const tick = () => {
      const sec = Math.max(0, Math.floor((Date.now() - startMs) / 1000));
      const m = String(Math.floor(sec / 60)).padStart(2, "0");
      const s = String(sec % 60).padStart(2, "0");
      el.textContent = `${m}:${s}`;
      el.classList.remove("hidden");
    };
    tick();
    state.uptimeTimer = setInterval(tick, 1000);
  }

  function renderStrategies() {
    const grid = $("strategyGrid");
    const q = state.strategySearch.trim().toLowerCase();
    const cat = state.strategyFilterCat;
    const st = state.status;

    const filtered = state.strategies.filter((s) => {
      if (cat !== "all" && s.category !== cat) return false;
      if (!q) return true;
      return (
        s.displayName.toLowerCase().includes(q) ||
        s.id.toLowerCase().includes(q) ||
        s.tags.some((tag) => tag.toLowerCase().includes(q)) ||
        s.descriptionRu.toLowerCase().includes(q)
      );
    });

    if (filtered.length === 0) {
      grid.innerHTML = `<div class="glass-card muted">Ничего не найдено по фильтру «${esc(q)}».</div>`;
      return;
    }

    grid.innerHTML = filtered
      .map((s) => {
        const isRunning =
          (st?.isServiceRunning && st.serviceStrategy === s.id) ||
          (st?.isStandaloneRunning && st.activeStandaloneStrategy === s.id);
        const isRec = st?.recommendedStrategy === s.id;
        const desc = state.lang === "ru" ? s.descriptionRu : s.descriptionEn;
        return `
          <div class="glass-card strategy-card ${isRunning ? "running" : ""}">
            <div class="strategy-card-top">
              <div>
                <div class="strategy-card-title">${esc(s.displayName)}</div>
                <div class="muted tiny mono">${esc(s.fileName)}</div>
              </div>
              ${isRunning ? `<span class="pill-mini pill-accent">ACTIVE</span>` : isRec ? `<span class="pill-mini">★ BEST</span>` : `<span class="pill-mini pill-ghost">${esc(s.category)}</span>`}
            </div>
            <p class="card-desc">${esc(desc)}</p>
            <div class="strategy-tags">
              ${s.tags.map((tg) => `<span class="tag-chip">${esc(tg)}</span>`).join("")}
            </div>
            <div class="strategy-card-actions">
              <button class="btn btn-sm btn-primary" data-act="start" data-id="${esc(s.id)}">${isRunning ? (state.lang === "ru" ? "Перезапуск" : "Restart") : t("btn_start")}</button>
              <button class="btn btn-sm btn-accent-soft" data-act="service" data-id="${esc(s.id)}">${state.lang === "ru" ? "В службу" : "As Service"}</button>
              <button class="btn btn-sm btn-ghost" data-act="inspect" data-id="${esc(s.id)}">${state.lang === "ru" ? "Детали" : "Inspect"}</button>
              ${s.isCustom ? `<button class="btn btn-sm btn-danger" data-act="delete" data-id="${esc(s.id)}">✕</button>` : ""}
            </div>
          </div>`;
      })
      .join("");
  }

  function inspectStrategy(id) {
    const s = state.strategies.find((x) => x.id === id);
    if (!s) return;

    const rulesHtml = s.rules
      .map(
        (r) => `
      <div class="platform-info-box" style="margin-bottom:8px;">
        <strong>#${r.index + 1} ${esc(r.filterTcp ? `TCP: ${r.filterTcp}` : r.filterUdp ? `UDP: ${r.filterUdp}` : r.filterL7 ? `L7: ${r.filterL7}` : "Rule")}</strong>
        <div class="tiny muted" style="margin-top:4px;">Desync: <span class="mono">${esc(r.desyncMethod || "—")}</span></div>
        ${r.hostLists.length ? `<div class="tiny muted">Hostlists: <span class="mono">${esc(r.hostLists.join(", "))}</span></div>` : ""}
        ${r.hostListDomains.length ? `<div class="tiny muted">Domains: <span class="mono">${esc(r.hostListDomains.join(", "))}</span></div>` : ""}
      </div>`
      )
      .join("");

    openModal(
      s.displayName,
      `<p class="muted">${esc(state.lang === "ru" ? s.descriptionRu : s.descriptionEn)}</p>
       <h4 style="margin:10px 0 6px;">Правила фильтрации (${s.rules.length})</h4>
       ${rulesHtml}
       <h4 style="margin:12px 0 6px;">Команда запуска (${esc(state.status?.platform || "")})</h4>
       <pre class="code-viewer" style="margin-top:0;">${esc(s.previewCommand)}</pre>`,
      [
        {
          label: state.lang === "ru" ? "Клонировать в свой пресет" : "Clone to Custom",
          className: "btn btn-accent-soft",
          onClick: () => setTimeout(() => openCreateCustomModal(s), 40)
        },
        { label: state.lang === "ru" ? "Закрыть" : "Close", className: "btn btn-primary" }
      ]
    );
  }

  function openCreateCustomModal(baseStrategy = null) {
    const base = baseStrategy || state.strategies[0];
    if (!base) return;
    const options = state.strategies
      .map((s) => `<option value="${esc(s.id)}" ${s.id === base.id ? "selected" : ""}>${esc(s.displayName)}</option>`)
      .join("");

    openModal(
      state.lang === "ru" ? "Создать пользовательскую стратегию" : "Create Custom Strategy",
      `<div class="control-group" style="margin-bottom:12px;">
         <label class="control-label">Название пресета</label>
         <input id="customNameInput" class="input-sm" placeholder="Например: My Fast Preset" value="CUSTOM" />
       </div>
       <div class="control-group" style="margin-bottom:12px;">
         <label class="control-label">Основа</label>
         <select id="customBaseSelect" class="input-select">${options}</select>
       </div>
       <div class="control-group">
         <label class="control-label">Описание (необязательно)</label>
         <input id="customDescInput" class="input-sm" placeholder="Мой пресет для Discord и игр" />
       </div>`,
      [
        { label: state.lang === "ru" ? "Отмена" : "Cancel", className: "btn btn-ghost" },
        {
          label: state.lang === "ru" ? "Создать .bat пресет" : "Create Preset",
          className: "btn btn-primary",
          close: false,
          onClick: async () => {
            const name = $("customNameInput").value.trim();
            const baseId = $("customBaseSelect").value;
            const desc = $("customDescInput").value.trim();
            if (!name) {
              toast("Введите название пресета", "err");
              return;
            }
            const res = await api("/api/strategies/custom", {
              method: "POST",
              body: JSON.stringify({ name, baseStrategyId: baseId, description: desc })
            });
            handleActionResult(res);
            if (res.success) {
              closeModal();
              await refreshAll();
            }
          }
        }
      ]
    );
  }

  async function loadFakes() {
    try {
      const f = await api("/api/fakes");
      state.fakes = f;
      $("activeDiscordFakeLabel").textContent = `Текущий: ${f.discordCurrentName || "—"}`;
      $("activeGameFakeLabel").textContent = `Текущий: ${f.gameCurrentName || "—"}`;

      const fill = (sel, current) => {
        sel.innerHTML = f.availableFakes
          .map((item) => `<option value="${esc(item.name)}" ${item.name === current ? "selected" : ""}>${esc(item.name)} (${item.sizeBytes} B)</option>`)
          .join("");
      };
      fill($("discordFakeSelect"), f.discordCurrentName);
      fill($("gameFakeSelect"), f.gameCurrentName);
    } catch {}
  }

  function renderTestPicker() {
    const picker = $("testStrategyPicker");
    picker.innerHTML = state.strategies
      .map((s) => {
        const checked = state.selectedTestStrategies.has(s.id) ? "checked" : "";
        return `<label class="test-pick-item"><input type="checkbox" value="${esc(s.id)}" ${checked} /><span>${esc(s.displayName)}</span></label>`;
      })
      .join("");
    picker.querySelectorAll("input[type=checkbox]").forEach((cb) => {
      cb.onchange = () => {
        if (cb.checked) state.selectedTestStrategies.add(cb.value);
        else state.selectedTestStrategies.delete(cb.value);
      };
    });
  }

  function renderTestState(ts) {
    if (!ts) return;
    state.testState = ts;

    const running = Boolean(ts.isRunning);
    $("startTestRunBtn").classList.toggle("hidden", running);
    $("cancelTestRunBtn").classList.toggle("hidden", !running);

    const progWrap = $("testProgressWrap");
    if (running || ts.totalStrategies > 0) {
      progWrap.classList.remove("hidden");
      const pct = ts.totalStrategies > 0 ? Math.round((ts.currentStrategyIndex / ts.totalStrategies) * 100) : 0;
      $("testProgressLabel").textContent = ts.statusMessage || "—";
      $("testProgressPct").textContent = `${pct}%`;
      $("testProgressFill").style.width = `${pct}%`;
    }

    if (ts.error) toast(ts.error, "err");

    const bestBanner = $("bestStrategyBanner");
    if (ts.bestStrategyId && !running) {
      bestBanner.classList.remove("hidden");
      const best = state.strategies.find((s) => s.id === ts.bestStrategyId);
      $("bestStrategyTitle").textContent = `Лучшая стратегия: ${best ? best.displayName : ts.bestStrategyId}`;
      $("applyBestStrategyBtn").onclick = async () => {
        const res = await api("/api/engine/start", {
          method: "POST",
          body: JSON.stringify({ strategyId: ts.bestStrategyId })
        });
        handleActionResult(res, ts.bestStrategyId);
        await refreshAll();
      };
    } else {
      bestBanner.classList.add("hidden");
    }

    if (ts.savedReportFile) {
      $("testSavedReportName").textContent = `Отчёт: ${ts.savedReportFile}`;
    }

    const tbody = $("testResultsTbody");
    if (!ts.results || ts.results.length === 0) {
      tbody.innerHTML = `<tr><td colspan="6" class="empty-cell muted">Нажмите «Запустить автоподбор», чтобы увидеть живую таблицу результатов.</td></tr>`;
      return;
    }

    const sorted = [...ts.results].sort((a, b) => b.okCount - a.okCount || b.pingOkCount - a.pingOkCount);
    tbody.innerHTML = sorted
      .map(
        (r) => `
      <tr>
        <td><strong>${esc(r.strategyName)}</strong>${ts.bestStrategyId === r.strategyId ? ' <span class="pill-mini pill-accent">★ BEST</span>' : ""}</td>
        <td class="tag-ok">${r.okCount}</td>
        <td class="${r.errorCount + r.likelyBlockedCount > 0 ? "tag-err" : "muted"}">${r.errorCount + r.likelyBlockedCount}</td>
        <td>${r.pingOkCount}</td>
        <td><strong>${r.scorePercent}%</strong></td>
        <td><button class="btn btn-sm btn-accent-soft" data-apply-test="${esc(r.strategyId)}">${t("btn_start")}</button></td>
      </tr>`
      )
      .join("");

    tbody.querySelectorAll("[data-apply-test]").forEach((btn) => {
      btn.onclick = async () => {
        const id = btn.getAttribute("data-apply-test");
        const res = await api("/api/engine/start", {
          method: "POST",
          body: JSON.stringify({ strategyId: id })
        });
        handleActionResult(res, id);
        await refreshAll();
      };
    });
  }

  async function loadSavedReports() {
    try {
      const files = await api("/api/tests/reports");
      const wrap = $("savedReportsList");
      if (!files.length) {
        wrap.innerHTML = `<span class="muted tiny">Сохранённых отчётов пока нет.</span>`;
        return;
      }
      wrap.innerHTML = files.slice(0, 12).map((f) => `<button class="chip" data-report="${esc(f)}">${esc(f)}</button>`).join("");
      wrap.querySelectorAll("[data-report]").forEach((b) => {
        b.onclick = async () => {
          const data = await api(`/api/tests/reports/${encodeURIComponent(b.dataset.report)}`);
          $("savedReportViewer").textContent = data.content || "";
          $("savedReportViewer").classList.remove("hidden");
        };
      });
    } catch {}
  }

  async function loadLists() {
    try {
      state.lists = await api("/api/lists");
      renderListsNav();
      selectListOrHosts(state.activeListName);
    } catch (err) {
      toast(err.message, "err");
    }
  }

  function renderListsNav() {
    const nav = $("listsNav");
    const items = state.lists
      .map(
        (l) => `
      <button class="list-nav-btn ${state.activeListName === l.fileName ? "active" : ""}" data-list="${esc(l.fileName)}">
        <span>${esc(l.fileName)}</span>
        <span class="pill-mini pill-ghost">${l.entryCount}</span>
      </button>`
      )
      .join("");
    const hostsBtn = `
      <button class="list-nav-btn ${state.activeListName === "__hosts__" ? "active" : ""}" data-list="__hosts__">
        <span>hosts (Системный)</span>
        <span class="pill-mini">DNS</span>
      </button>`;
    nav.innerHTML = items + hostsBtn;
    nav.querySelectorAll(".list-nav-btn").forEach((b) => {
      b.onclick = () => selectListOrHosts(b.dataset.list);
    });
  }

  function selectListOrHosts(name) {
    state.activeListName = name;
    renderListsNav();

    if (name === "__hosts__") {
      $("listEditorPane").classList.add("hidden");
      $("hostsManagerPane").classList.remove("hidden");
      checkHosts();
      return;
    }

    $("hostsManagerPane").classList.add("hidden");
    $("listEditorPane").classList.remove("hidden");
    const item = state.lists.find((l) => l.fileName === name) || state.lists[0];
    if (!item) return;
    state.activeListName = item.fileName;
    $("activeListTitle").textContent = item.fileName;
    $("activeListDesc").textContent = state.lang === "ru" ? item.descriptionRu : item.descriptionEn;
    $("activeListCount").textContent = `${item.entryCount} записей`;
    $("listContentTextarea").value = item.content || "";
    state.listDirty = false;
    $("listDirtyHint").textContent = "";
  }

  async function checkHosts() {
    $("hostsCheckBox").innerHTML = `<span class="muted">Проверка hosts...</span>`;
    try {
      const res = await api("/api/hosts/check");
      state.hostsCheck = res;
      $("hostsPathLabel").textContent = res.systemHostsPath;
      $("hostsCheckBox").innerHTML = `<strong>${esc(res.message)}</strong>`;
      $("hostsDiffViewer").textContent = res.needsUpdate ? res.missingLines.join("\n") : res.recommendedContent;
    } catch (err) {
      $("hostsCheckBox").innerHTML = `<span class="tag-err">${esc(err.message)}</span>`;
    }
  }

  async function loadDiagnostics() {
    const grid = $("diagnosticsGrid");
    grid.innerHTML = `<div class="glass-card muted">Выполняется диагностика...</div>`;
    try {
      const items = await api("/api/diagnostics");
      state.diagnostics = items;
      const issues = items.filter((d) => d.status === "warn" || d.status === "error").length;
      const badge = $("diagAlertBadge");
      badge.textContent = String(issues);
      badge.classList.toggle("hidden", issues === 0);

      grid.innerHTML = items
        .map((d) => {
          const title = state.lang === "ru" ? d.titleRu : d.titleEn;
          const msg = state.lang === "ru" ? d.messageRu : d.messageEn;
          const help = state.lang === "ru" ? d.helpRu : d.helpEn;
          const fixLabel = state.lang === "ru" ? d.fixLabelRu : d.fixLabelEn;
          return `
            <div class="glass-card diag-card diag-${esc(d.status)}">
              <div class="diag-head">
                <strong>${esc(title)}</strong>
                <span class="diag-badge ${esc(d.status)}">${esc(d.status)}</span>
              </div>
              <div>${esc(msg)}</div>
              ${help ? `<div class="muted tiny">${esc(help)}</div>` : ""}
              ${d.fixActionId ? `<button class="btn btn-sm btn-accent-soft" data-fix="${esc(d.fixActionId)}">${esc(fixLabel || "Fix")}</button>` : ""}
            </div>`;
        })
        .join("");

      grid.querySelectorAll("[data-fix]").forEach((btn) => {
        btn.onclick = () =>
          withBusy(btn, async () => {
            const res = await api("/api/diagnostics/fix", {
              method: "POST",
              body: JSON.stringify({ actionId: btn.dataset.fix })
            });
            handleActionResult(res);
            await loadDiagnostics();
            await refreshAll();
          });
      });
    } catch (err) {
      grid.innerHTML = `<div class="glass-card tag-err">${esc(err.message)}</div>`;
    }
  }

  function renderSettings() {
    const st = state.status;
    if (!st) return;
    const ui = st.uiSettings || {};
    $("settingThemeSelect").value = ui.theme || "dark";
    $("settingLangSelect").value = ui.language || "ru";
    $("settingTrayToggle").checked = Boolean(ui.minimizeToTray);
    $("settingAutoLastToggle").checked = Boolean(ui.autoStartLastStrategy);
    $("settingUpdatesToggle").checked = Boolean(st.autoUpdateCheckEnabled);
    $("installPathText").textContent = st.rootDirectory;
    $("platformNotesBox").textContent = state.lang === "ru" ? st.platformNotesRu : st.platformNotesEn;

    $("linuxOptionsBox").classList.toggle("hidden", st.platform !== "linux");
    $("macOptionsBox").classList.toggle("hidden", st.platform !== "macos");
    if (ui.linuxBackendMode) $("settingLinuxMode").value = ui.linuxBackendMode;
    if (ui.macSocksPort) $("settingMacPort").value = ui.macSocksPort;
  }

  async function saveUiSettingsPatch(patch) {
    const current = state.status?.uiSettings || {};
    const updated = { ...current, ...patch };
    await api("/api/settings/ui", { method: "POST", body: JSON.stringify(updated) });
    if (state.status) state.status.uiSettings = updated;
    if (patch.theme) applyTheme(patch.theme);
    if (patch.language) {
      state.lang = patch.language;
      applyI18n();
      renderStatus();
      renderStrategies();
      renderSettings();
    }
  }

  function renderLogs() {
    const box = $("logsConsole");
    box.innerHTML = state.logs
      .map((l) => {
        const ts = new Date(l.timestamp).toLocaleTimeString();
        return `<div class="log-line"><span class="log-ts">[${esc(ts)}]</span><span class="log-src">${esc(l.source)}:</span><span class="log-lvl-${esc(l.level)}">${esc(l.message)}</span></div>`;
      })
      .join("");
    box.scrollTop = box.scrollHeight;
  }

  function appendLog(entry) {
    state.logs.push(entry);
    if (state.logs.length > 400) state.logs.shift();
    const box = $("logsConsole");
    const ts = new Date(entry.timestamp).toLocaleTimeString();
    const div = document.createElement("div");
    div.className = "log-line";
    div.innerHTML = `<span class="log-ts">[${esc(ts)}]</span><span class="log-src">${esc(entry.source)}:</span><span class="log-lvl-${esc(entry.level)}">${esc(entry.message)}</span>`;
    box.appendChild(div);
    box.scrollTop = box.scrollHeight;
  }

  function connectSse() {
    const es = new EventSource(`/api/events?token=${encodeURIComponent(AUTH_TOKEN)}`);
    es.addEventListener("log", (ev) => {
      try {
        appendLog(JSON.parse(ev.data));
      } catch {}
    });
    es.addEventListener("testState", (ev) => {
      try {
        renderTestState(JSON.parse(ev.data));
      } catch {}
    });
    es.addEventListener("tgProxyState", (ev) => {
      try {
        state.tgProxy = JSON.parse(ev.data);
        renderTgProxy();
        syncAllTgDots();
      } catch {}
    });
    es.onerror = () => {
      es.close();
      setTimeout(connectSse, 3000);
    };
  }

  function bindEvents() {
    document.querySelectorAll(".nav-item").forEach((btn) => {
      btn.onclick = () => switchTab(btn.dataset.tab);
    });

    $("modalCloseBtn").onclick = closeModal;
    $("modalBackdrop").onclick = (e) => {
      if (e.target === $("modalBackdrop")) closeModal();
    };
    $("topAlertDismissBtn").onclick = () => $("topAlertBanner").classList.add("hidden");

    $("refreshStatusBtn").onclick = () => withBusy($("refreshStatusBtn"), refreshAll);
    $("elevateSidebarBtn").onclick = () => showElevationPrompt();

    $("themeToggleBtn").onclick = () =>
      saveUiSettingsPatch({ theme: state.theme === "dark" ? "light" : "dark" });

    $("langToggleBtn").onclick = () =>
      saveUiSettingsPatch({ language: state.lang === "ru" ? "en" : "ru" });

    $("openFolderBtn").onclick = () =>
      api("/api/host/open-folder", { method: "POST", body: JSON.stringify({ target: "root" }) });
    $("settingsOpenFolderBtn").onclick = () =>
      api("/api/host/open-folder", { method: "POST", body: JSON.stringify({ target: "root" }) });
    $("donateBtn").onclick = (e) => {
      e.preventDefault();
      api("/api/host/open-url", {
        method: "POST",
        body: JSON.stringify({ url: "https://dalink.to/midoryka" })
      }).catch(() => window.open("https://dalink.to/midoryka", "_blank", "noopener"));
    };

    // Launch mode segmented
    $("launchModeSeg").querySelectorAll(".seg-btn").forEach((b) => {
      b.onclick = () => {
        state.launchMode = b.dataset.mode;
        renderStatus();
      };
    });

    // Hero Power & Apply
    const runStartOrService = async (strategyId, forceStop = false) => {
      const st = state.status;
      if (forceStop && (st?.isServiceRunning || st?.isStandaloneRunning)) {
        const res = st.isServiceRunning
          ? await api("/api/service/remove", { method: "POST" })
          : await api("/api/engine/stop", { method: "POST" });
        handleActionResult(res);
      } else if (state.launchMode === "service") {
        const res = await api("/api/service/install", {
          method: "POST",
          body: JSON.stringify({ strategyId })
        });
        handleActionResult(res, strategyId);
      } else {
        const res = await api("/api/engine/start", {
          method: "POST",
          body: JSON.stringify({ strategyId })
        });
        handleActionResult(res, strategyId);
      }
      await refreshAll();
    };

    $("mainPowerBtn").onclick = () =>
      withBusy($("mainPowerBtn"), () => runStartOrService($("dashboardStrategySelect").value, true));
    $("heroApplyBtn").onclick = () =>
      withBusy($("heroApplyBtn"), () => runStartOrService($("dashboardStrategySelect").value, false));
    $("jumpToAutotestBtn").onclick = () => switchTab("tests");

    // Game Filter
    let pendingGfMode = null;
    $("gfModeSeg").querySelectorAll(".seg-btn").forEach((b) => {
      b.onclick = async () => {
        pendingGfMode = b.dataset.gf;
        const res = await api("/api/settings/game-filter", {
          method: "POST",
          body: JSON.stringify({
            mode: pendingGfMode,
            tcpRange: $("gfTcpInput").value.trim() || "1024-65535",
            udpRange: $("gfUdpInput").value.trim() || "1024-65535"
          })
        });
        handleActionResult(res);
        await refreshAll();
      };
    });
    $("saveGameFilterBtn").onclick = () =>
      withBusy($("saveGameFilterBtn"), async () => {
        const activeBtn = $("gfModeSeg").querySelector(".seg-btn.active");
        const mode = activeBtn ? activeBtn.dataset.gf : "Disabled";
        const res = await api("/api/settings/game-filter", {
          method: "POST",
          body: JSON.stringify({
            mode,
            tcpRange: $("gfTcpInput").value.trim(),
            udpRange: $("gfUdpInput").value.trim()
          })
        });
        handleActionResult(res);
        await refreshAll();
      });

    // IPSet
    $("ipsetModeSeg").querySelectorAll(".seg-btn").forEach((b) => {
      b.onclick = async () => {
        const res = await api("/api/settings/ipset-mode", {
          method: "POST",
          body: JSON.stringify({ mode: b.dataset.ipset })
        });
        handleActionResult(res);
        await refreshAll();
      };
    });
    $("updateIpsetBtn").onclick = () =>
      withBusy($("updateIpsetBtn"), async () => {
        toast(state.lang === "ru" ? "Скачивание IPSet с GitHub..." : "Downloading IPSet...");
        const res = await api("/api/settings/ipset-update", { method: "POST" });
        handleActionResult(res);
        await refreshAll();
      });

    // Quick Check
    $("runQuickCheckBtn").onclick = () =>
      withBusy($("runQuickCheckBtn"), async () => {
        const grid = $("quickProbeGrid");
        grid.innerHTML = `<div class="muted">Проверка соединений...</div>`;
        const results = await api("/api/tools/quick-check");
        grid.innerHTML = results
          .map((r) => {
            const ok = r.isUrl ? r.httpStatus === "OK" || r.tls13Status === "OK" : r.pingResult !== "Timeout";
            const statusText = r.isUrl ? `TLS1.3: ${r.tls13Status}` : "ICMP";
            return `
              <div class="probe-item">
                <div class="probe-name">${esc(r.name)}</div>
                <div class="probe-meta">
                  <span class="${ok ? "tag-ok" : "tag-err"}">${esc(statusText)}</span>
                  <span class="muted">${esc(r.pingResult)}</span>
                </div>
              </div>`;
          })
          .join("");
      });

    // Quick Tools
    $("clearDiscordBtn").onclick = () =>
      withBusy($("clearDiscordBtn"), async () => {
        const res = await api("/api/tools/clear-discord", { method: "POST" });
        handleActionResult(res);
      });

    $("checkUpdatesDashBtn").onclick = () =>
      withBusy($("checkUpdatesDashBtn"), async () => {
        const res = await api("/api/updates/check");
        if (!res.success) {
          toast(`Ошибка проверки обновлений: ${res.error}`, "err");
          return;
        }
        $("updateStatusMini").textContent = res.updateAvailable
          ? `Доступна v${res.latestVersion}!`
          : `Актуальна v${res.localVersion}`;
        toast(
          res.updateAvailable
            ? `Доступна новая версия v${res.latestVersion}!`
            : `У вас последняя версия v${res.localVersion}`,
          "ok"
        );
      });

    $("removeServiceDashBtn").onclick = () =>
      withBusy($("removeServiceDashBtn"), async () => {
        const res = await api("/api/service/remove", { method: "POST" });
        handleActionResult(res);
        await refreshAll();
      });

    // Strategies Tab
    $("strategySearchInput").oninput = (e) => {
      state.strategySearch = e.target.value;
      renderStrategies();
    };
    $("strategyCategoryPills").querySelectorAll(".chip").forEach((c) => {
      c.onclick = () => {
        state.strategyCategoryPillsActive = c.dataset.cat;
        state.strategyFilterCat = c.dataset.cat;
        $("strategyCategoryPills").querySelectorAll(".chip").forEach((x) => x.classList.toggle("active", x === c));
        renderStrategies();
      };
    });

    $("strategyGrid").onclick = async (e) => {
      const btn = e.target.closest("[data-act]");
      if (!btn) return;
      const act = btn.dataset.act;
      const id = btn.dataset.id;
      if (act === "inspect") inspectStrategy(id);
      else if (act === "start") {
        await withBusy(btn, async () => {
          const res = await api("/api/engine/start", { method: "POST", body: JSON.stringify({ strategyId: id }) });
          handleActionResult(res, id);
          await refreshAll();
        });
      } else if (act === "service") {
        await withBusy(btn, async () => {
          const res = await api("/api/service/install", { method: "POST", body: JSON.stringify({ strategyId: id }) });
          handleActionResult(res, id);
          await refreshAll();
        });
      } else if (act === "delete") {
        openModal(
          "Удалить пользовательский пресет?",
          `<p>Удалить файл <strong>${esc(id)}.bat</strong>?</p>`,
          [
            { label: "Отмена", className: "btn btn-ghost" },
            {
              label: "Удалить",
              className: "btn btn-danger",
              onClick: async () => {
                const res = await api(`/api/strategies/${encodeURIComponent(id)}`, { method: "DELETE" });
                handleActionResult(res);
                await refreshAll();
              }
            }
          ]
        );
      }
    };

    $("newCustomStrategyBtn").onclick = () => openCreateCustomModal();

    $("applyDiscordFakeBtn").onclick = () =>
      withBusy($("applyDiscordFakeBtn"), async () => {
        const res = await api("/api/fakes/replace", {
          method: "POST",
          body: JSON.stringify({ targetType: "discord", fakeName: $("discordFakeSelect").value })
        });
        handleActionResult(res);
        await loadFakes();
      });

    $("applyGameFakeBtn").onclick = () =>
      withBusy($("applyGameFakeBtn"), async () => {
        const res = await api("/api/fakes/replace", {
          method: "POST",
          body: JSON.stringify({ targetType: "game", fakeName: $("gameFakeSelect").value })
        });
        handleActionResult(res);
        await loadFakes();
      });

    // Tests Tab
    $("testTypeSeg").querySelectorAll(".seg-btn").forEach((b) => {
      b.onclick = () => {
        state.testType = b.dataset.ttype;
        $("testTypeSeg").querySelectorAll(".seg-btn").forEach((x) => x.classList.toggle("active", x === b));
        $("customDpiHostWrap").classList.toggle("hidden", state.testType !== "dpi");
      };
    });
    $("testScopeSeg").querySelectorAll(".seg-btn").forEach((b) => {
      b.onclick = () => {
        state.testScope = b.dataset.tscope;
        $("testScopeSeg").querySelectorAll(".seg-btn").forEach((x) => x.classList.toggle("active", x === b));
        $("testStrategyPicker").classList.toggle("hidden", state.testScope !== "select");
      };
    });

    $("startTestRunBtn").onclick = () =>
      withBusy($("startTestRunBtn"), async () => {
        const ids = state.testScope === "select" ? [...state.selectedTestStrategies] : [];
        const res = await api("/api/tests/start", {
          method: "POST",
          body: JSON.stringify({
            testType: state.testType,
            strategyIds: ids,
            customDpiHost: state.testType === "dpi" ? $("customDpiHostInput").value.trim() : null
          })
        });
        handleActionResult(res);
      });

    $("cancelTestRunBtn").onclick = async () => {
      const res = await api("/api/tests/cancel", { method: "POST" });
      toast(res.message);
    };
    $("refreshReportsBtn").onclick = loadSavedReports;

    // Lists & Hosts
    $("listContentTextarea").oninput = () => {
      state.listDirty = true;
      $("listDirtyHint").textContent = state.lang === "ru" ? "Есть несохранённые изменения" : "Unsaved changes";
    };

    $("quickAddEntryBtn").onclick = () => {
      const entry = $("quickAddEntryInput").value.trim();
      if (!entry) return;
      const ta = $("listContentTextarea");
      const current = ta.value.trimEnd();
      ta.value = current ? `${current}\n${entry}\n` : `${entry}\n`;
      $("quickAddEntryInput").value = "";
      state.listDirty = true;
      $("listDirtyHint").textContent = state.lang === "ru" ? "Добавлено — нажмите Сохранить" : "Added — click Save";
    };

    $("saveListBtn").onclick = () =>
      withBusy($("saveListBtn"), async () => {
        const res = await api(`/api/lists/${encodeURIComponent(state.activeListName)}`, {
          method: "POST",
          body: JSON.stringify({ content: $("listContentTextarea").value })
        });
        handleActionResult(res);
        if (res.success) {
          state.listDirty = false;
          await loadLists();
        }
      });

    $("recheckHostsBtn").onclick = checkHosts;
    $("copyHostsBtn").onclick = async () => {
      const txt = $("hostsDiffViewer").textContent;
      if (navigator.clipboard && txt) {
        await navigator.clipboard.writeText(txt);
        toast("Записи hosts скопированы в буфер обмена.");
      }
    };
    $("applyHostsBtn").onclick = () =>
      withBusy($("applyHostsBtn"), async () => {
        const res = await api("/api/hosts/apply", { method: "POST" });
        handleActionResult(res);
        await checkHosts();
      });

    // Diagnostics
    $("runDiagnosticsBtn").onclick = () => withBusy($("runDiagnosticsBtn"), loadDiagnostics);

    // Settings
    $("settingThemeSelect").onchange = (e) => saveUiSettingsPatch({ theme: e.target.value });
    $("settingLangSelect").onchange = (e) => saveUiSettingsPatch({ language: e.target.value });
    $("settingTrayToggle").onchange = (e) => saveUiSettingsPatch({ minimizeToTray: e.target.checked });
    $("settingAutoLastToggle").onchange = (e) => saveUiSettingsPatch({ autoStartLastStrategy: e.target.checked });
    $("settingLinuxMode").onchange = (e) => saveUiSettingsPatch({ linuxBackendMode: e.target.value });
    $("settingMacPort").onchange = (e) => saveUiSettingsPatch({ macSocksPort: parseInt(e.target.value, 10) || 1080 });
    $("settingUpdatesToggle").onchange = async (e) => {
      const res = await api("/api/settings/auto-update", {
        method: "POST",
        body: JSON.stringify({ enabled: e.target.checked })
      });
      toast(res.message);
    };

    $("clearLogsBtn").onclick = async () => {
      await api("/api/logs/clear", { method: "POST" });
      state.logs = [];
      renderLogs();
    };

    // ===== Program Switcher Bindings =====
    document.querySelectorAll(".program-switcher .prog-btn").forEach((b) => {
      b.onclick = () => {
        const prog = b.dataset.program;
        if (prog === "zapret") switchTab("dashboard");
        else if (prog === "tgproxy") switchTab("tgproxy");
      };
    });

    // TG Quick action buttons (compact square)
    document.querySelectorAll("[data-tg-quick]").forEach((btn) => {
      btn.onclick = () =>
        withBusy(btn, async () => {
          const tg = state.tgProxy;
          if (tg && tg.isRunning) {
            const res = await api("/api/tgproxy/stop", { method: "POST" });
            handleActionResult(res);
          } else {
            const res = await api("/api/tgproxy/start", { method: "POST" });
            handleActionResult(res);
          }
          await refreshTgProxy();
        });
    });

    // ===== TG Proxy Tab Bindings =====
    if ($("tgPowerBtn")) {
      $("tgPowerBtn").onclick = () =>
        withBusy($("tgPowerBtn"), async () => {
          const tg = state.tgProxy;
          if (tg && tg.isRunning) {
            const res = await api("/api/tgproxy/stop", { method: "POST" });
            handleActionResult(res);
          } else {
            const res = await api("/api/tgproxy/start", { method: "POST" });
            handleActionResult(res);
          }
          await refreshTgProxy();
        });
    }

    if ($("tgOpenTelegramBtn"))
      $("tgOpenTelegramBtn").onclick = () =>
        withBusy($("tgOpenTelegramBtn"), async () => {
          const res = await api("/api/tgproxy/open-telegram", { method: "POST" });
          handleActionResult(res);
        });

    if ($("tgCopyLinkBtn"))
      $("tgCopyLinkBtn").onclick = async () => {
        const val = $("tgLinkInput")?.value;
        if (val && navigator.clipboard) {
          await navigator.clipboard.writeText(val);
          toast(state.lang === "ru" ? "Ссылка скопирована!" : "Link copied!");
        }
      };

    if ($("tgRestartBtn"))
      $("tgRestartBtn").onclick = () =>
        withBusy($("tgRestartBtn"), async () => {
          const res = await api("/api/tgproxy/restart", { method: "POST" });
          handleActionResult(res);
          await refreshTgProxy();
        });

    if ($("tgRegenSecretBtn"))
      $("tgRegenSecretBtn").onclick = () =>
        withBusy($("tgRegenSecretBtn"), async () => {
          const res = await api("/api/tgproxy/regenerate-secret", { method: "POST" });
          if (res.success) toast(res.message);
          await refreshTgProxy();
        });

    if ($("refreshStatusBtnTg"))
      $("refreshStatusBtnTg").onclick = () => withBusy($("refreshStatusBtnTg"), refreshTgProxy);

    // TG transport toggles (save immediately)
    const tgToggleSaveConfig = async () => {
      const cfg = buildTgConfigFromForm();
      const res = await api("/api/tgproxy/config", { method: "POST", body: JSON.stringify(cfg) });
      if (!res.success) toast(res.message, "err");
    };
    if ($("tgCfProxyToggle")) $("tgCfProxyToggle").onchange = tgToggleSaveConfig;
    if ($("tgH2Toggle")) $("tgH2Toggle").onchange = tgToggleSaveConfig;
    if ($("tgAutoStartToggle")) $("tgAutoStartToggle").onchange = tgToggleSaveConfig;
    if ($("tgVerboseToggle")) $("tgVerboseToggle").onchange = tgToggleSaveConfig;

    if ($("tgSaveConfigBtn"))
      $("tgSaveConfigBtn").onclick = () =>
        withBusy($("tgSaveConfigBtn"), async () => {
          const cfg = buildTgConfigFromForm();
          const res = await api("/api/tgproxy/config", { method: "POST", body: JSON.stringify(cfg) });
          handleActionResult(res);
          await refreshTgProxy();
        });

    if ($("tgSaveRestartBtn"))
      $("tgSaveRestartBtn").onclick = () =>
        withBusy($("tgSaveRestartBtn"), async () => {
          const cfg = buildTgConfigFromForm();
          const saveRes = await api("/api/tgproxy/config", { method: "POST", body: JSON.stringify(cfg) });
          if (!saveRes.success) { handleActionResult(saveRes); return; }
          const res = await api("/api/tgproxy/restart", { method: "POST" });
          handleActionResult(res);
          await refreshTgProxy();
        });
  }

  // ========== TG Proxy Helpers ==========

  function buildTgConfigFromForm() {
    return {
      host: ($("tgHostInput")?.value || "127.0.0.1").trim(),
      port: parseInt($("tgPortInput")?.value, 10) || 1443,
      secret: ($("tgSecretInput")?.value || "").trim(),
      dcIp: ($("tgDcIpInput")?.value || "").split("\n").map((s) => s.trim()).filter(Boolean),
      bufKb: parseInt($("tgBufKbInput")?.value, 10) || 256,
      poolSize: parseInt($("tgPoolSizeInput")?.value, 10) || 4,
      cfProxy: !!$("tgCfProxyToggle")?.checked,
      h2: !!$("tgH2Toggle")?.checked,
      noSecure: !!$("tgNoSecureToggle")?.checked,
      fakeTlsDomain: ($("tgFakeTlsInput")?.value || "").trim(),
      cfProxyUserDomains: ($("tgCfUserDomainsInput")?.value || "").split(",").map((s) => s.trim()).filter(Boolean),
      cfProxyWorkerDomains: ($("tgCfWorkerDomainsInput")?.value || "").split(",").map((s) => s.trim()).filter(Boolean),
      forceTestDc: !!$("tgForceTestDcToggle")?.checked,
      verbose: !!$("tgVerboseToggle")?.checked,
      autoStartWithUi: !!$("tgAutoStartToggle")?.checked
    };
  }

  async function refreshTgProxy() {
    try {
      state.tgProxy = await api("/api/tgproxy/status");
      renderTgProxy();
      syncAllTgDots();
    } catch (err) {
      toast(err.message, "err");
    }
  }

  function renderTgProxy() {
    const tg = state.tgProxy;
    if (!tg) return;
    const cfg = tg.config || {};
    const stats = tg.stats || {};
    const running = tg.isRunning;

    // Nav badge
    const navBadge = $("tgNavBadge");
    if (navBadge) {
      navBadge.textContent = running ? "ON" : "OFF";
      navBadge.className = running ? "nav-badge badge-ok" : "nav-badge";
    }

    // Alert banner if backend missing
    const alertBanner = $("tgAlertBanner");
    if (tg.backendMode === "missing") {
      if (alertBanner) {
        alertBanner.classList.remove("hidden");
        $("tgAlertText").textContent = state.lang === "ru"
          ? "Движок tg-ws-proxy не найден. Поместите tg-ws-proxy.exe в папку bin/ или установите Python 3 + зависимости."
          : "tg-ws-proxy engine not found. Place tg-ws-proxy binary in bin/ or install Python 3 + dependencies.";
      }
    } else if (alertBanner) {
      alertBanner.classList.add("hidden");
    }

    // Hero card
    const heroCard = $("tgHeroCard");
    if (heroCard) heroCard.classList.toggle("is-active", running);

    const badge = $("tgStatusBadge");
    if (badge) {
      badge.className = `status-badge ${running ? "on" : "off"}`;
      badge.textContent = running
        ? (state.lang === "ru" ? "Активен" : "Active")
        : t("status_off");
    }

    const headline = $("tgHeadline");
    if (headline) {
      headline.textContent = running ? t("tg_on_title") : t("tg_off_title");
    }

    const subline = $("tgSubline");
    if (subline) {
      subline.textContent = running
        ? (state.lang === "ru"
            ? `Мост работает (${cfg.host}:${cfg.port}). Подключите Telegram по ссылке ниже.`
            : `Bridge running (${cfg.host}:${cfg.port}). Connect Telegram via the link below.`)
        : t("tg_off_sub");
    }

    // PID & uptime badges
    if (tg.pid) {
      $("tgPidBadge").textContent = `PID ${tg.pid}`;
      $("tgPidBadge").classList.remove("hidden");
    } else {
      $("tgPidBadge")?.classList.add("hidden");
    }
    updateTgUptimeBadge(running ? tg.startedAt : null);

    // Backend badge
    if ($("tgBackendBadge")) {
      $("tgBackendBadge").textContent = tg.backendMode === "binary" ? "binary" : tg.backendMode === "python" ? "python" : "—";
    }

    // TG Link mode badge
    if ($("tgLinkModeBadge")) {
      $("tgLinkModeBadge").textContent = tg.tgLinkMode === "ee" ? "ee-secret (Fake TLS)" : "dd-secret";
    }

    // Link input
    if ($("tgLinkInput")) $("tgLinkInput").value = tg.tgLink || "tg://proxy?...";

    // Listen chip
    if ($("tgListenChip")) $("tgListenChip").textContent = `${cfg.host || "127.0.0.1"}:${cfg.port || 1443}`;

    // Stats
    if ($("tgStatActive")) $("tgStatActive").textContent = String(stats.activeConnections || 0);
    if ($("tgStatTotal")) $("tgStatTotal").textContent = String(stats.totalConnections || 0);
    if ($("tgStatWsH2")) $("tgStatWsH2").textContent = `${stats.wsConnections || 0} / ${stats.h2Connections || 0}`;
    if ($("tgStatCfTcp")) $("tgStatCfTcp").textContent = `${stats.cfProxy || 0} / ${stats.tcpFallback || 0}`;
    if ($("tgStatUp")) $("tgStatUp").textContent = stats.upTraffic || "0.0B";
    if ($("tgStatDown")) $("tgStatDown").textContent = stats.downTraffic || "0.0B";

    // Fill form fields (only if user hasn't focused them)
    const ae = document.activeElement;
    if (ae !== $("tgHostInput")) $("tgHostInput").value = cfg.host || "127.0.0.1";
    if (ae !== $("tgPortInput")) $("tgPortInput").value = cfg.port || 1443;
    if (ae !== $("tgSecretInput")) $("tgSecretInput").value = cfg.secret || "";
    if (ae !== $("tgFakeTlsInput")) $("tgFakeTlsInput").value = cfg.fakeTlsDomain || "";
    if (ae !== $("tgPoolSizeInput")) $("tgPoolSizeInput").value = cfg.poolSize ?? 4;
    if (ae !== $("tgBufKbInput")) $("tgBufKbInput").value = cfg.bufKb ?? 256;
    if (ae !== $("tgDcIpInput")) $("tgDcIpInput").value = (cfg.dcIp || []).join("\n");
    if (ae !== $("tgCfUserDomainsInput")) $("tgCfUserDomainsInput").value = (cfg.cfProxyUserDomains || []).join(", ");
    if (ae !== $("tgCfWorkerDomainsInput")) $("tgCfWorkerDomainsInput").value = (cfg.cfProxyWorkerDomains || []).join(", ");

    // Toggles
    $("tgCfProxyToggle").checked = cfg.cfProxy !== false;
    $("tgH2Toggle").checked = cfg.h2 !== false;
    $("tgNoSecureToggle").checked = !!cfg.noSecure;
    $("tgForceTestDcToggle").checked = !!cfg.forceTestDc;
    $("tgVerboseToggle").checked = !!cfg.verbose;
    $("tgAutoStartToggle").checked = !!cfg.autoStartWithUi;

    // Last error
    if (tg.lastError && !running) {
      const logsBox = $("tgLogsConsole");
      if (logsBox && logsBox.children.length === 0) {
        const div = document.createElement("div");
        div.className = "log-line";
        div.innerHTML = `<span class="log-lvl-error">${esc(tg.lastError)}</span>`;
        logsBox.appendChild(div);
      }
    }
  }

  function updateTgUptimeBadge(startedAtIso) {
    clearInterval(state.tgUptimeTimer);
    const el = $("tgUptimeBadge");
    if (!el) return;
    if (!startedAtIso) { el.classList.add("hidden"); return; }
    const startMs = new Date(startedAtIso).getTime();
    const tick = () => {
      const sec = Math.max(0, Math.floor((Date.now() - startMs) / 1000));
      const m = String(Math.floor(sec / 60)).padStart(2, "0");
      const s = String(sec % 60).padStart(2, "0");
      el.textContent = `${m}:${s}`;
      el.classList.remove("hidden");
    };
    tick();
    state.tgUptimeTimer = setInterval(tick, 1000);
  }

  function syncProgramSwitchers() {
    document.querySelectorAll(".program-switcher .prog-btn").forEach((b) => {
      const isZapretActive = state.activeTab === "dashboard" || (state.activeTab !== "tgproxy");
      if (b.dataset.program === "zapret") b.classList.toggle("active", isZapretActive);
      if (b.dataset.program === "tgproxy") b.classList.toggle("active", state.activeTab === "tgproxy");
    });
  }

  function syncAllTgDots() {
    const running = !!(state.tgProxy && state.tgProxy.isRunning);
    const zapretRunning = !!(state.status && (state.status.isServiceRunning || state.status.isStandaloneRunning));

    document.querySelectorAll('[data-dot="tg"]').forEach((dot) => {
      dot.classList.toggle("running", running);
    });
    document.querySelectorAll('[data-dot="zapret"]').forEach((dot) => {
      dot.classList.toggle("running", zapretRunning);
    });
    document.querySelectorAll(".tg-quick-btn").forEach((btn) => {
      btn.classList.toggle("tg-active", running);
    });
  }

  // Init
  bindEvents();
  refreshAll().then(connectSse);
})();
