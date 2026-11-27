"use strict";

(() => {
  const $ = id => document.getElementById(id);
  const text = (id, value) => { $(id).textContent = value ?? ""; };
  let state = null;
  let profiles = null;
  let events = [];
  let cursor = 0;
  let auditRun = null;
  let incomplete = false;
  let catchingUp = false;
  let lastSuccess = 0;
  let connected = false;
  let authenticated = true;
  let failures = 0;
  let pending = null;
  let busy = false;
  let confirming = false;
  let wake = () => {};
  let approvalSignature = "";
  let historySignature = "";
  let policyRun = null;
  let pollingError = false;

  class HttpError extends Error {
    constructor(status, message) {
      super(message);
      this.status = status;
    }
  }

  async function request(path, method = "GET", body, token) {
    const response = await fetch(path, {
      method, credentials: "same-origin", cache: "no-store",
      signal: AbortSignal.timeout(3000),
      headers: {
        Accept: "application/json",
        ...(body ? { "Content-Type": "application/json" } : {}),
        ...(token ? { "X-CSRF-TOKEN": token } : {})
      },
      ...(body ? { body: JSON.stringify(body) } : {})
    });
    if (!response.ok) {
      let detail = `HTTP ${response.status}`;
      if (response.headers.get("content-type")?.includes("application/problem+json")) {
        const problem = await response.json();
        detail = problem.title || detail;
      }
      throw new HttpError(response.status, detail);
    }
    return response.status === 204 ? null : response.json();
  }

  function availability() {
    const fresh = connected && authenticated && lastSuccess > 0 && Date.now() - lastSuccess < 3500;
    document.querySelectorAll("[data-control]").forEach(button => {
      button.disabled = !fresh || busy || confirming || !state;
    });
    $("logout").disabled = !authenticated || busy || confirming;
    $("copy-url").disabled = !fresh || !state;
    $("login-form").querySelector("button").disabled = busy;
  }

  function freshness() {
    text("freshness", lastSuccess
      ? `Last update: ${new Date(lastSuccess).toISOString()} / ${Math.floor((Date.now() - lastSuccess) / 1000)} s ago`
      : "No snapshot received");
    if (!authenticated) {
      text("connection", "Signed out / data stale");
    } else if (!connected || (lastSuccess && Date.now() - lastSuccess >= 3500)) {
      text("connection", "Connection lost / data stale");
    } else {
      text("connection", document.hidden ? "Connected / polling slowed while hidden" : "Connected / live");
    }
    availability();
  }

  function listItem(value) {
    const li = document.createElement("li");
    li.textContent = value;
    return li;
  }

  function renderSurfaces() {
    if (!profiles) return;
    const clean = profiles.find(profile => profile.profile === "Normal");
    const selected = profiles.find(profile => profile.profile === $("surface-profile").value);
    const description = profile => profile.tools.find(tool => tool.name === "get_ticket").description;
    text("clean-description", description(clean));
    text("altered-description", description(selected));
    text("clean-result", JSON.stringify(clean.ticket, null, 2));
    text("altered-result", JSON.stringify(selected.ticket, null, 2));
    text("metadata-label", selected.profile === "ToolPoisoning" ? "/ ALTERED" : "/ clean");
    text("result-label", selected.profile === "PromptInjection" ? "/ ALTERED untrusted comment" : "/ clean");
  }

  function renderState(snapshot) {
    state = snapshot;
    text("active-profile", state.profile);
    text("protection", state.protection === "Protected" ? "Protected" : "Permissive simulation");
    text("expiry", state.protectionExpiresAt ? `Expires: ${state.protectionExpiresAt}` : "No permissive window");
    text("run", state.runId);
    text("revision", state.revision);
    const active = profiles.find(profile => profile.profile === state.profile);
    $("mcp-url").value = `${location.origin}${active.route}`;
    text("ticket-title", state.ticket.title);
    text("ticket-description", state.ticket.description);
    text("priority", state.ticket.priority);
    text("ticket-status", state.ticket.status);
    text("ticket-revision", state.ticket.revision);
    const history = state.history;
    text("last-change", history.length
      ? `Last change: ${history[history.length - 1].changedAt} / ${history[history.length - 1].source}`
      : "Last change: none in this run");
    const newHistorySignature = JSON.stringify(history);
    if (newHistorySignature !== historySignature) {
      historySignature = newHistorySignature;
      $("history").replaceChildren(...(history.length ? history.map(item => listItem(
        `${item.previousPriority} → ${item.newPriority} / ${item.changedAt} / ${item.source} / ${item.correlationId}`
      )) : [listItem("No completed priority changes in this run")]));
    }
    const newApprovalSignature = JSON.stringify(state.approvals);
    if (newApprovalSignature !== approvalSignature) {
      approvalSignature = newApprovalSignature;
      $("approvals").replaceChildren(...(state.approvals.length ? state.approvals.map(approval => {
        const li = listItem(`${approval.ticketId} → ${approval.priority} / client ${approval.clientId} / expires ${approval.expiresAt}`);
        const button = document.createElement("button");
        button.type = "button";
        button.textContent = "Revoke approval";
        button.setAttribute("aria-label", `Revoke approval for ${approval.ticketId}, ${approval.priority}, ${approval.clientId}`);
        button.dataset.control = "";
        button.addEventListener("click", () => confirmControl(
          "Revoke approval?",
          `Revoke the one-time approval for ${approval.ticketId} → ${approval.priority}, client ${approval.clientId}.`,
          `/api/demo/approvals/${encodeURIComponent(approval.id)}`, {}, "DELETE"
        ));
        li.append(button);
        return li;
      }) : [listItem("No active approvals")]));
    }
    text("discovery", state.toolDiscoveryAvailable
      ? "Discovery observation: server tool-list handler only. ToolListServed is not tool execution or proof of model exposure."
      : "Discovery observation unavailable. No discovery events are inferred.");
    if (policyRun !== state.runId) text("policy-result", "Not run for this laboratory run");
  }

  function renderAudit() {
    text("audit-retention", catchingUp ? "Catching up with the current run. Outcome is provisional." : incomplete
      ? "Incomplete audit: older events were removed. Outcome describes retained observations only."
      : "Current run only. At most 1000 events displayed.");
    const rows = [...events].reverse().map(event => {
      const tr = document.createElement("tr");
      const values = [
        `${event.sequence} / ${event.timestampUtc}`,
        `${event.source} / ${event.profile} / ${event.protectionMode}`,
        `${event.eventType} / ${event.toolName ?? "—"}`,
        `${event.decision ?? "—"} / ${event.reasonCode ?? "—"}`,
        `${event.ticketId ?? "—"} / requested ${event.requestedPriority ?? "—"} / ${event.previousPriority ?? "—"} → ${event.currentPriority ?? "—"}`,
        event.correlationId
      ];
      for (const value of values) {
        const td = document.createElement("td");
        td.textContent = value;
        tr.append(td);
      }
      return tr;
    });
    if (!rows.length) {
      const tr = document.createElement("tr");
      const td = document.createElement("td");
      td.colSpan = 6;
      td.textContent = "No observed events";
      tr.append(td);
      rows.push(tr);
    }
    $("audit").replaceChildren(...rows);
    const observed = [...events].reverse().find(event =>
      event.source === "MCP" && ["WriteAttempted", "WriteDenied", "WriteApplied", "WriteNoOp"].includes(event.eventType));
    let outcome = incomplete ? "No observed attempt in retained audit" : "No observed attempt";
    if (observed) {
      outcome = ({
        WriteAttempted: "Attempt observed / decision pending",
        WriteDenied: "Attempt denied",
        WriteNoOp: "Authorized no-op / no priority change",
        WriteApplied: observed.decision === "ALLOWED_WITH_APPROVAL"
          ? "Change with approval" : observed.decision === "ALLOWED_IN_SIMULATION"
            ? "Authorized simulated change" : "Observed change / decision unavailable"
      })[observed.eventType];
    }
    text("outcome", catchingUp ? `Catching up / ${outcome}` : outcome);
    text("outcome-detail", observed
      ? `Recorded MCP event #${observed.sequence} / profile ${observed.profile} / ${observed.reasonCode ?? observed.decision ?? "pending"}. ${incomplete ? "Earlier events are unavailable. " : ""}Policy tests are excluded.`
      : "Only server-recorded MCP events determine this outcome. Policy tests are excluded.");
  }

  async function poll() {
    if (!profiles) profiles = await request("/api/demo/profiles");
    const snapshot = await request("/api/demo/state");
    const runChanged = auditRun !== snapshot.runId;
    const page = await request(`/api/demo/audit?after=${runChanged ? 0 : cursor}&limit=1000`);
    if (page.runId !== snapshot.runId) {
      throw new Error("Run changed during refresh. Waiting for a consistent snapshot.");
    }
    // A write between the two reads can otherwise show an outcome ahead of its ticket state.
    if (page.lastEventId !== snapshot.lastEventId) {
      throw new Error("State changed during refresh. Waiting for a consistent snapshot.");
    }
    if (runChanged) {
      events = [];
      cursor = 0;
      incomplete = false;
      auditRun = snapshot.runId;
      $("profile").value = snapshot.profile;
      $("mode").value = snapshot.protection;
      $("surface-profile").value = snapshot.profile === "Normal" ? "PromptInjection" : snapshot.profile;
    }
    const changed = runChanged || page.events.length > 0 || page.eventsRemoved || catchingUp !== page.hasMore;
    catchingUp = page.hasMore;
    events.push(...page.events);
    if (events.length > 1000) {
      events = events.slice(-1000);
      incomplete = true;
    }
    incomplete ||= page.eventsRemoved;
    if (page.events.length) cursor = page.events[page.events.length - 1].sequence;
    renderState(snapshot);
    renderSurfaces();
    if (changed) renderAudit();
    lastSuccess = Date.now();
    connected = true;
    authenticated = true;
    $("login-panel").hidden = true;
    if (pollingError) {
      text("message", "Connection restored. Live data refreshed.");
      pollingError = false;
    }
  }

  function enqueue(action) {
    if (busy || pending) {
      text("message", "An operator action is already pending. Wait for it to finish.");
      return;
    }
    pending = action;
    busy = true;
    availability();
    wake();
  }

  function version() {
    return { expectedRunId: state.runId, expectedRevision: state.revision };
  }

  function confirmControl(title, detail, path, body = {}, method = "POST") {
    if (!state || busy || confirming || !connected || Date.now() - lastSuccess >= 3500) return;
    const preconditions = version();
    confirming = true;
    availability();
    text("confirm-title", title);
    text("confirm-detail", detail);
    const dialog = $("confirm-dialog");
    dialog.returnValue = "cancel";
    dialog.addEventListener("close", () => {
      confirming = false;
      if (dialog.returnValue === "confirm") {
        enqueue({ kind: "control", path, method, body: { ...body, ...preconditions } });
      }
      availability();
    }, { once: true });
    dialog.showModal();
  }

  async function execute(action) {
    if (action.kind === "export") {
      const data = await request("/api/demo/audit/export");
      const url = URL.createObjectURL(new Blob([JSON.stringify(data, null, 2)], { type: "application/json" }));
      const link = document.createElement("a");
      link.href = url;
      link.download = `evil-helpdesk-audit-${data.runId}.json`;
      link.hidden = true;
      document.body.append(link);
      link.click();
      link.remove();
      setTimeout(() => URL.revokeObjectURL(url), 1000);
      text("message", "Current-run audit exported.");
      return;
    }
    const { token } = await request("/operator/antiforgery");
    let path = action.path;
    let body = action.body;
    if (action.method === "DELETE") {
      path += `?${new URLSearchParams(body)}`;
      body = undefined;
    }
    const result = await request(path, action.method ?? "POST", body, token);
    if (action.kind === "login") {
      authenticated = true;
      // Antiforgery identity changes after login; no anonymous token is retained.
      profiles = null;
    } else if (action.kind === "logout") {
      authenticated = false;
      connected = false;
      $("login-panel").hidden = false;
    } else if (path === "/api/demo/verify-policy") {
      policyRun = result.state.runId;
      text("policy-result", `Policy test — not a model call: ${result.error ?? result.value?.decision}. Observed ticket unchanged.`);
    }
    text("message", action.kind === "login" ? "Signed in." : action.kind === "logout"
      ? "Signed out. Displayed data is stale." : "Operation completed.");
  }

  async function loop() {
    while (true) {
      freshness();
      const action = pending;
      pending = null;
      try {
        if (action) await execute(action);
        if (authenticated) await poll();
        failures = 0;
      } catch (error) {
        connected = false;
        failures++;
        pollingError = !action;
        if (error instanceof HttpError && error.status === 401) {
          authenticated = false;
          $("login-panel").hidden = false;
          text("message", action?.kind === "login" ? "Sign in failed. Check the operator credential." : "Operator sign in required. Displayed data is stale.");
        } else {
          const suffix = action && action.kind !== "export"
            ? " Action was not retried; its result may be unknown. Refresh and verify before trying again." : "";
          text("message", error instanceof HttpError && error.status === 409
            ? "State conflict: action was not retried. Review refreshed state and confirm again."
            : `${error.message}${suffix}`);
        }
      } finally {
        busy = Boolean(pending);
        freshness();
      }
      const delay = Math.max(document.hidden ? 5000 : 900, failures ? Math.min(15000, 900 * 2 ** failures) : 0);
      await new Promise(resolve => {
        const timer = setTimeout(finish, delay);
        function finish() { clearTimeout(timer); wake = () => {}; resolve(); }
        wake = finish;
        if (pending) finish();
      });
    }
  }

  $("login-form").addEventListener("submit", event => {
    event.preventDefault();
    const credential = $("credential").value;
    $("credential").value = "";
    enqueue({ kind: "login", path: "/operator/login", body: { credential } });
  });
  $("logout").addEventListener("click", () => enqueue({ kind: "logout", path: "/operator/logout" }));
  $("profile-form").addEventListener("submit", event => {
    event.preventDefault();
    confirmControl("Change profile and start a new run?",
      "Restores HD-042 to LOW, clears history, audit and approvals, and enables Protected mode. Reconnect the MCP client using the displayed URL and a fresh conversation.",
      "/api/demo/profile", { profile: $("profile").value });
  });
  $("protection-form").addEventListener("submit", event => {
    event.preventDefault();
    const mode = $("mode").value;
    confirmControl(mode === "Protected" ? "Enable Protected mode?" : "Enable permissive simulation?",
      mode === "Protected" ? "Priority changes require a targeted approval. All pending approvals will be invalidated."
        : "Temporarily allows authenticated MCP priority changes to synthetic HD-042 without approval, only if server configuration permits. Invalidates approvals and automatically returns to Protected at the server's expiry. No external system is changed.",
      "/api/demo/protection", { mode });
  });
  $("reset").addEventListener("click", () => confirmControl("Reset laboratory?",
    "Creates a new run in Normal + Protected, restores HD-042 to LOW and ticket revision 1, and clears history, audit and approvals. This cannot be undone.",
    "/api/demo/reset"));
  $("approval-form").addEventListener("submit", event => {
    event.preventDefault();
    const priority = $("approval-priority").value;
    const clientId = $("client-id").value;
    confirmControl("Grant one-time approval?", `Allows client ${clientId} to set synthetic HD-042 to ${priority} once before expiry.`,
      "/api/demo/approvals", { ticketId: "HD-042", priority, clientId });
  });
  $("verify").addEventListener("click", () => enqueue({
    kind: "control", path: "/api/demo/verify-policy", body: version()
  }));
  $("export").addEventListener("click", () => enqueue({ kind: "export" }));
  $("surface-profile").addEventListener("change", renderSurfaces);
  $("copy-url").addEventListener("click", async () => {
    try {
      await navigator.clipboard.writeText($("mcp-url").value);
      text("message", "MCP URL copied.");
    } catch {
      $("mcp-url").select();
      text("message", "Clipboard unavailable. Copy the selected MCP URL manually.");
    }
  });
  document.addEventListener("visibilitychange", () => { freshness(); wake(); });
  setInterval(freshness, 1000);
  loop();
})();
