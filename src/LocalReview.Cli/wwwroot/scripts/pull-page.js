// PR 詳細の画面。概要（Description）とファイル（差分）のタブを持つ。
// サーバーとのやり取りと、部品（範囲セレクター、ファイル一覧、差分ビュー、表示の切り替え）の受け渡しはここで行う。

import { renderAgentState } from "./agent-state.js";
import { api } from "./api.js";
import { createBranchPair } from "./branch-pair.js";
import { createDiffDisplayControls } from "./diff-display-controls.js";
import { createDiffView } from "./diff-view.js";
import { createFileList } from "./file-list.js";
import { filesInTreeOrder } from "./file-tree-model.js";
import { registerLocationCopy } from "./location-copy.js";
import { readPixelToken } from "./format.js";
import { renderMarkdownDocument } from "./markdown-document.js";
import { showError, showInfo } from "./notifications.js";
import { createPullStateMoves } from "./pull-state-moves.js";
import { listUrl, stateFromListKey } from "./pull-states.js";
import { pointLabel, sideItems } from "./range-points.js";
import { createRangeSelector } from "./range-selector.js";
import { makeResizable } from "./resizer.js";
import { connectServer } from "./server-connection.js";
import { createSettingsPanel } from "./settings-panel.js";
import { statusOf } from "./statuses.js";

/** タブは URL のハッシュで持つ。#files か #file=... ならファイル、それ以外は概要。 */
function currentTab() {
  return /^#files?($|=)/.test(location.hash) ? "files" : "overview";
}

function pathFromHash() {
  const match = /^#file=(.+)$/.exec(location.hash);
  return match ? decodeURIComponent(match[1]) : null;
}

/** PR 詳細の画面を始める。 */
export async function initPullPage(pullId) {
  const state = {
    /** 表示中の PR（/api/ui/pulls/{id} のレスポンス）。 */
    pull: null,
    /** lr wait が待ち受けている PR の ID。 */
    waitingPulls: [],
    range: null,
    files: [],
    statuses: {},
    selectedPath: null,
    /** 最後に描いたファイルの差分と範囲の表示名の JSON。同じなら描き直さない。 */
    lastFileJson: null,
    /** 最後に差分を取りに行ったときの、範囲と開いているファイルの変更の JSON。同じなら差分を取り直さない。 */
    lastFileKey: null,
    /** 最後に読み込んだ変更一覧（changes のレスポンス）の JSON。内容が変わったときだけ一覧を作り直すために使う。 */
    lastChangesJson: null,
    /** 作業ツリーの変更を受けて再取得している最中か。 */
    refreshing: false,
    /** 再取得している最中に、次の変更イベントが届いたか。 */
    refreshQueued: false,
    /** 差分を一度でも読み込んだか。「ファイル」タブを初めて開いたときに読み込む。 */
    filesLoaded: false,
    /** リモート PR を使う設定か。 */
    useRemotePulls: false,
  };

  const pullApi = (suffix) => `/api/ui/pulls/${encodeURIComponent(pullId)}${suffix}`;

  /** アーカイブ済みの PR は読み取り専用。ステータスの変更をできなくする。 */
  const isReadOnly = () => state.pull?.state === "Archived";

  /** この PR を lr wait が待ち受けているかを出す。 */
  const renderAgent = () => {
    renderAgentState(Boolean(state.pull) && state.waitingPulls.includes(state.pull.id));
  };

  // ---- 部品 ----

  const rangeSelector = createRangeSelector({ onChange: (selection) => changeRange(selection) });
  const fileList = createFileList({
    onSelect: (path) => selectFile(path),
    onStatusChange: (path, status) => setStatus(path, status),
  });
  const diffView = createDiffView();
  const displayControls = createDiffDisplayControls({
    onModeChange: (name) => {
      diffView.setMode(name);
      renderDisplayControls();
    },
    onFoldToggle: () => {
      diffView.setFolding(!diffView.isFolding);
      renderDisplayControls();
    },
  });
  registerLocationCopy(() => diffView.selectedLocation());
  const renderDisplayControls = () => {
    displayControls.render({
      modeName: diffView.modeName,
      canShow: (name) => diffView.canShow(name),
      isFolding: diffView.isFolding,
    });
  };

  const renderFileList = () => {
    fileList.render({ files: state.files, statuses: state.statuses, selectedPath: state.selectedPath, isReadOnly: isReadOnly() });
  };

  // ---- 読み込み ----

  /** 「ファイル」タブを表示しているときだけ、開いているファイルを URL のハッシュに残す。 */
  const updateLocationHash = () => {
    if (document.getElementById("files").hidden) { return; }
    const hash = state.selectedPath ? `#file=${encodeURIComponent(state.selectedPath)}` : "#files";
    history.replaceState(null, "", `${location.pathname}${location.search}${hash}`);
  };

  const loadFile = async () => {
    const path = state.selectedPath;
    if (!path) {
      diffView.showMessage(state.files.length ? "左の一覧からファイルを選んでください。" : "この範囲に変更はありません。");
      renderDisplayControls();
      return;
    }
    try {
      const file = await api(pullApi(`/file?path=${encodeURIComponent(path)}`));
      if (path !== state.selectedPath) { return; }
      const sides = sideItems(state.range);
      // 差分が同じでも範囲の表示名が変わればヘッダーを再描画する。
      const json = JSON.stringify([file, sides.map(pointLabel)]);
      if (json === state.lastFileJson) { return; }
      const keepScroll = state.lastFileJson !== null;
      state.lastFileJson = json;
      diffView.render(file, sides, { keepScroll });
      renderDisplayControls();
    } catch (error) {
      showError(error);
    }
  };

  const selectFile = async (path) => {
    state.selectedPath = path;
    state.lastFileJson = null;
    updateLocationHash();
    fileList.select(path);
    await loadFile();
  };

  const loadChanges = async () => {
    try {
      const changes = await api(pullApi("/changes"));
      // 自動の再取得で内容が同じなら、一覧と範囲セレクターを作り直さない。開いているメニューやスクロール位置を保つため。
      const json = JSON.stringify(changes);
      const unchanged = json === state.lastChangesJson;
      state.lastChangesJson = json;
      state.range = changes.range;
      state.files = changes.files;
      state.statuses = changes.statuses ?? {};
      if (!unchanged) { rangeSelector.render(state.range); }
      if (!state.files.some((file) => file.path === state.selectedPath)) {
        state.selectedPath = filesInTreeOrder(state.files)[0]?.path ?? null;
        state.lastFileJson = null;
        updateLocationHash();
      }
      if (!unchanged) { renderFileList(); }
      // 差分は範囲と、開いているファイルの変更（内容の ID を含む）で決まる。どちらも前と同じなら取りに行かない。
      // Claude がほかのファイルを書き換えている間、開いているファイルの差分を毎回取り直さないため。
      const fileKey = fileKeyOf(state.range, state.files.find((file) => file.path === state.selectedPath));
      if (fileKey !== null && fileKey === state.lastFileKey && state.lastFileJson !== null) { return; }
      state.lastFileKey = fileKey;
      await loadFile();
    } catch (error) {
      showError(error);
    }
  };

  /** 作業ツリーの変更を受けて再取得する。再取得中に次の変更イベントが届いたら、終わってからもう1回だけ再取得する。 */
  const refreshChanges = async () => {
    if (state.refreshing) {
      state.refreshQueued = true;
      return;
    }
    state.refreshing = true;
    try {
      do {
        state.refreshQueued = false;
        await loadChanges();
      } while (state.refreshQueued);
    } finally {
      state.refreshing = false;
    }
  };

  const changeRange = async (selection) => {
    try {
      state.range = await api(pullApi("/range"), { method: "PUT", body: JSON.stringify(selection) });
    } catch (error) {
      showError(error);
      return;
    }
    rangeSelector.render(state.range);
    await loadChanges();
  };

  /** 差分を取り直すかを決めるための値。内容の ID が分からないファイルは毎回取り直す（null）。 */
  const fileKeyOf = (range, file) => (file?.contentId ? JSON.stringify([range, file]) : null);

  const setStatus = async (path, status) => {
    if (statusOf(state.statuses, path) === status) { return; }
    // 押した瞬間の内容ではなく、見ていた内容（一覧に出している内容の ID）に付ける。
    const contentId = state.files.find((file) => file.path === path)?.contentId ?? null;
    try {
      const changes = await api(pullApi("/status"), { method: "PUT", body: JSON.stringify({ path, status, contentId }) });
      state.files = changes.files;
      state.statuses = changes.statuses;
    } catch (error) {
      showError(error);
      return;
    }
    renderFileList();
  };

  // ---- PR ----

  const renderPullHeader = () => {
    const pull = state.pull;
    document.getElementById("pull-id").textContent = pull.id;
    document.getElementById("pull-title").textContent = pull.title;
    document.getElementById("pull-repository").textContent = pull.repository;
    document.getElementById("branch-pair").replaceWith(Object.assign(createBranchPair(pull), { id: "branch-pair" }));
    document.title = `${pull.title} - LocalReview`;
    document.getElementById("archived-notice").hidden = pull.state !== "Archived";
    stateMoves.render(pull.state, state.useRemotePulls);
    document.getElementById("copy-body").disabled = !pull.body;
    // 文字数は UTF-16 の単位で数える（サーバーや lr コマンドと同じ数え方）。
    document.getElementById("pull-body-length").textContent = `${pull.body.length.toLocaleString("ja-JP")} 文字`;
    document.getElementById("pull-body").replaceChildren(pull.body
      ? renderMarkdownDocument(pull.body) ?? pull.body
      : Object.assign(document.createElement("p"), { className: "markdown-empty", textContent: "Description はありません。" }));
  };

  const loadPull = async () => {
    try {
      const previousState = state.pull?.state;
      state.pull = await api(pullApi(""));
      renderPullHeader();
      renderAgent();
      // 状態が変わったら（アーカイブすると読み取り専用になる）、差分の操作の出し分けを作り直す。
      if (previousState && previousState !== state.pull.state && state.filesLoaded) {
        state.lastChangesJson = null;
        state.lastFileJson = null;
        await loadChanges();
      }
      return state.pull;
    } catch (error) {
      document.getElementById("pull-title").textContent = error.message;
      showError(error);
      return null;
    }
  };

  // ---- タブ ----

  const showTab = (tab) => {
    for (const button of document.querySelectorAll(".pull-tab")) {
      const isCurrent = button.dataset.tab === tab;
      button.classList.toggle("is-current", isCurrent);
      button.setAttribute("aria-selected", String(isCurrent));
    }
    document.getElementById("overview").hidden = tab !== "overview";
    document.getElementById("files").hidden = tab !== "files";
    if (tab === "files" && !state.filesLoaded) {
      state.filesLoaded = true;
      loadChanges();
    }
  };

  const chooseTab = (tab) => {
    showTab(tab);
    if (tab === "files") {
      updateLocationHash();
    } else {
      history.replaceState(null, "", `${location.pathname}${location.search}`);
    }
  };

  // ---- ファイル一覧の幅 ----

  const setupFileListResizer = () => {
    const workspace = document.querySelector(".workspace");
    const handle = document.getElementById("file-list-resizer");
    const list = handle.closest(".file-list");
    const defaultWidth = readPixelToken("--file-list-width");
    // 幅は保存しない。再読み込みでデフォルトに戻る。
    makeResizable(handle, (clientX) => {
      const max = Math.max(200, window.innerWidth * 0.6);
      const width = Math.round(Math.min(max, Math.max(160, clientX - list.getBoundingClientRect().left)));
      workspace.style.setProperty("--file-list-width", `${width}px`);
    }, () => {
      workspace.style.setProperty("--file-list-width", `${defaultWidth}px`);
    });
  };

  // ---- 開始 ----

  document.getElementById("pull-page").hidden = false;
  // 「← 一覧」は、PR を開く前にいたタブに戻る。PR の今の状態では決めない（アーカイブした後にアーカイブ済みのタブが開かないように）。
  document.getElementById("back-link").href = listUrl(stateFromListKey(new URLSearchParams(location.search).get("from")));
  const stateMoves = createPullStateMoves({
    onMove: async (pullState) => {
      try {
        await api(pullApi("/state"), { method: "PUT", body: JSON.stringify({ state: pullState }) });
        await loadPull();
      } catch (error) {
        showError(error);
      }
    },
  });
  const settingsPanel = createSettingsPanel({
    onChange: (settings) => {
      state.useRemotePulls = settings.useRemotePulls;
      if (state.pull) { stateMoves.render(state.pull.state, state.useRemotePulls); }
    },
  });
  const pull = await loadPull();
  // URL にファイルの指定がなければ、最後に開いたファイル（サーバーの再起動前のものを含む）から始める。
  state.selectedPath = pathFromHash() ?? pull?.lastFile ?? null;
  const connection = connectServer({
    pullId,
    onAgent: (pullIds) => {
      state.waitingPulls = pullIds;
      renderAgent();
    },
    onReconnected: () => {
      settingsPanel.reload();
      loadPull();
      if (state.filesLoaded) { loadChanges(); }
    },
    onPull: (data) => {
      if (data.pullId === pullId) { loadPull(); }
    },
    onChanges: (data) => {
      if (data.pullId === pullId && state.filesLoaded) { refreshChanges(); }
    },
    onSettings: settingsPanel.apply,
  });

  for (const button of document.querySelectorAll(".pull-tab")) {
    button.addEventListener("click", () => chooseTab(button.dataset.tab));
  }
  /** GitHub などの PR に貼れるよう、テキストをクリップボードにコピーする。Description は Markdown のまま渡す。 */
  const copyText = async (text, name) => {
    try {
      await navigator.clipboard.writeText(text);
      showInfo(`コピーしました：${name}`);
    } catch (error) {
      showError(error);
    }
  };
  document.getElementById("copy-title").addEventListener("click", () => {
    if (state.pull) { copyText(state.pull.title, "タイトル"); }
  });
  document.getElementById("copy-body").addEventListener("click", () => {
    if (state.pull?.body) { copyText(state.pull.body, "Description（Markdown）"); }
  });
  document.getElementById("range-reset").addEventListener("click", async () => {
    try {
      state.range = await api(pullApi("/range/reset"), { method: "POST" });
      rangeSelector.render(state.range);
      await loadChanges();
    } catch (error) {
      showError(error);
    }
  });
  document.getElementById("reload").addEventListener("click", () => loadChanges());
  setupFileListResizer();
  renderDisplayControls();
  document.addEventListener("visibilitychange", () => {
    if (document.visibilityState === "visible" && !connection.isStopped()) {
      loadPull();
      if (state.filesLoaded) { loadChanges(); }
    }
  });

  showTab(currentTab());
}
