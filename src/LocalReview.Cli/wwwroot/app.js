"use strict";

const CHANGE_LABELS = {
  Added: { badge: "A", css: "is-added", text: "追加" },
  Deleted: { badge: "D", css: "is-deleted", text: "削除" },
  Modified: { badge: "M", css: "is-modified", text: "変更" },
  Renamed: { badge: "R", css: "is-renamed", text: "名前の変更" },
  Copied: { badge: "C", css: "is-copied", text: "コピー" },
  TypeChanged: { badge: "T", css: "is-type-changed", text: "種類の変更" },
};

/** URL から表示する画面を決める。/ は PR 一覧、/pulls/{id} は PR 詳細。 */
const route = (() => {
  const match = /^\/pulls\/([^/]+)$/.exec(location.pathname);
  return match ? { page: "pull", pullId: decodeURIComponent(match[1]) } : { page: "list", pullId: null };
})();

const state = {
  /** 表示中の PR の ID。PR 一覧の画面では null。 */
  pullId: route.pullId,
  /** 表示中の PR（/api/ui/pulls/{id} のレスポンス）。 */
  pull: null,
  /** PR 一覧（/api/ui/pulls のレスポンスの pulls）。 */
  pulls: [],
  /** PR 一覧で表示している状態のタブ。 */
  listState: location.hash === "#archived" ? "Archived" : "Active",
  range: null,
  files: [],
  statuses: {},
  selectedPath: null,
  lastFileJson: null,
  /** 最後に読み込んだ変更一覧（changes のレスポンス）の JSON。内容が変わったときだけ一覧を作り直すために使う。 */
  lastChangesJson: null,
  /** 作業ツリーの変更を受けて再取得している最中か。 */
  refreshing: false,
  /** 再取得している最中に、次の変更イベントが届いたか。 */
  refreshQueued: false,
  /** 表示中のファイルのハイライト結果（highlightView の戻り値）。ハイライトしないファイルは null。 */
  highlightedLines: null,
  /** 表示中のファイル（/file のレスポンス）。省略の切り替えで描き直すときに使う。 */
  fileView: null,
  /** 変更のない行を省略して表示するか。保存しないので、再読み込みで On に戻る。 */
  isFolding: true,
  /** 差分の表示のしかた。"split" は変更前と変更後を左右に並べる、"after" は変更後だけを表示する。保存しない。 */
  viewMode: "split",
  /** 差分を一度でも読み込んだか。「ファイル」タブを初めて開いたときに読み込む。 */
  filesLoaded: false,
  /** lr wait が待ち受けているリポジトリのキー。 */
  waitingRepositories: [],
  stopped: false,
};

const elements = {
  fileItems: document.getElementById("file-items"),
  fileSummary: document.getElementById("file-summary"),
  diffView: document.getElementById("diff-view"),
  changeMap: document.getElementById("change-map"),
  worktreeName: document.getElementById("worktree-name"),
  connectionNotice: document.getElementById("connection-notice"),
  errorToast: document.getElementById("error-toast"),
  statusMenu: document.getElementById("status-menu"),
  agentState: document.getElementById("agent-state"),
  pullList: document.getElementById("pull-list"),
  pullBody: document.getElementById("pull-body"),
};

// ---- API ----

async function api(path, options = {}) {
  const response = await fetch(path, {
    ...options,
    headers: options.body ? { "Content-Type": "application/json" } : undefined,
  });
  if (!response.ok) {
    let message = `要求に失敗しました（${response.status}）`;
    try {
      const body = await response.json();
      if (body.message) { message = body.message; }
    } catch { /* 本文が JSON でない */ }
    throw new Error(message);
  }
  if (response.status === 202 || response.status === 204) { return null; }
  return response.json();
}

/** 表示中の PR の API の基準パス。 */
function pullApi(suffix) {
  return `/api/ui/pulls/${encodeURIComponent(state.pullId)}${suffix}`;
}

function showError(error) {
  elements.errorToast.textContent = error instanceof Error ? error.message : String(error);
  elements.errorToast.hidden = false;
  clearTimeout(showError.timer);
  showError.timer = setTimeout(() => { elements.errorToast.hidden = true; }, 6000);
}

// ---- コミット列上のポイント ----

/**
 * Head のコミット列を、古い順のポイントの配列にする。
 * 先頭が merge-base、続いてコミット列のコミット、最後が最新。
 * 最新は、Head をチェックアウトしている作業ツリーがあれば作業中の変更、なければ Head のコミットそのもの（コミット列の一番新しいコミットと同じなので、そちらは並べない）。
 */
function linePoints() {
  const range = state.range;
  if (!range) { return []; }
  const points = [{ point: { kind: "MergeBase", sha: null }, commit: range.mergeBase, isMergeBase: true }];
  const hasWorkTree = Boolean(range.workTreeRoot);
  const commits = [...range.line].reverse();
  const headCommit = hasWorkTree ? null : (commits.pop() ?? range.mergeBase);
  commits.forEach((commit) => {
    points.push({ point: { kind: "Commit", sha: commit.sha }, commit });
  });
  points.push({ point: { kind: "Latest", sha: null }, commit: headCommit, isLatest: true, isWorkingTree: hasWorkTree });
  return points;
}

function positionOf(point) {
  const points = linePoints();
  if (point.kind === "MergeBase") { return 0; }
  if (point.kind === "Latest") { return points.length - 1; }
  // 以前の Head はどのポイントより前に置く。範囲の始まりにだけ選べる。
  if (point.kind === "PreviousHead") { return -1; }
  const index = points.findIndex((item) => item.point.kind === "Commit" && item.point.sha === point.sha);
  return index < 0 ? 0 : index;
}

function pointLabel(item) {
  if (item.isWorkingTree) { return "作業中の変更"; }
  return `${item.commit.shortSha} ${item.commit.subject}`;
}

/** ポイントの表示名を書き込む。merge-base には「分岐点」、作業ツリーがないときの最新には「最新」のバッジを添える。 */
function renderPoint(container, item) {
  const text = document.createElement("span");
  text.className = "point-text";
  text.textContent = pointLabel(item);
  container.replaceChildren(text);
  const badgeText = item.isMergeBase ? "分岐点" : item.isPreviousHead ? "以前の Head" : item.isLatest && !item.isWorkingTree ? "最新" : null;
  if (badgeText) {
    const badge = document.createElement("span");
    badge.className = "merge-base-badge";
    badge.textContent = badgeText;
    container.append(badge);
  }
}

function currentFromItem() {
  const from = state.range.selection.from;
  if (from.kind === "PreviousHead") {
    return previousHeadItems().find((item) => item.point.sha === from.sha) ?? linePoints()[0];
  }
  return linePoints()[positionOf(from)];
}

/** 以前の Head（rebase や force push で今のコミット列から外れた Head）を、範囲の始まりの候補にする。新しい順。 */
function previousHeadItems() {
  return (state.range?.previousHeads ?? []).map((previous) => ({
    point: { kind: "PreviousHead", sha: previous.sha },
    commit: { sha: previous.sha, shortSha: previous.shortSha, subject: previous.isAvailable ? previous.subject : "（取得できません）", labels: [] },
    isPreviousHead: true,
    isAvailable: previous.isAvailable,
    recordedAt: previous.recordedAt,
  }));
}

function currentToItem() {
  return linePoints()[positionOf(state.range.selection.to)];
}

function createLabelChips(labels) {
  const fragment = document.createDocumentFragment();
  for (const label of labels ?? []) {
    const chip = document.createElement("span");
    chip.className = label.isTag ? "commit-label is-tag" : "commit-label";
    chip.textContent = label.name;
    fragment.append(chip);
  }
  return fragment;
}

// ---- ポップオーバー ----

const popovers = [];

function createPopover(triggerId, popoverId, onOpen) {
  const trigger = document.getElementById(triggerId);
  const popover = document.getElementById(popoverId);
  const entry = {
    open() {
      popovers.forEach((other) => other.close());
      popover.hidden = false;
      onOpen();
    },
    close() { popover.hidden = true; },
    contains: (target) => popover.contains(target) || trigger.contains(target),
  };
  trigger.addEventListener("click", () => (popover.hidden ? entry.open() : entry.close()));
  popover.addEventListener("keydown", (event) => {
    if (event.key === "Escape") {
      entry.close();
      trigger.focus();
    }
  });
  popovers.push(entry);
  return entry;
}

document.addEventListener("mousedown", (event) => {
  popovers.filter((entry) => !entry.contains(event.target)).forEach((entry) => entry.close());
});

function createOption({ title, meta, labels, chips, disabled, current, onChoose }) {
  const li = document.createElement("li");
  li.className = "picker-option";
  li.setAttribute("role", "option");
  li.tabIndex = disabled ? -1 : 0;
  if (current) { li.classList.add("is-current"); }
  if (disabled) {
    li.classList.add("is-disabled");
    li.setAttribute("aria-disabled", "true");
  }
  const titleRow = document.createElement("span");
  titleRow.className = "picker-option-title";
  const name = document.createElement("span");
  name.className = "picker-option-name";
  name.textContent = title;
  titleRow.append(name, createLabelChips(labels));
  for (const chip of chips ?? []) {
    const badge = document.createElement("span");
    badge.className = "picker-badge";
    badge.textContent = chip;
    titleRow.append(badge);
  }
  li.append(titleRow);
  if (meta) {
    const metaRow = document.createElement("span");
    metaRow.className = "picker-option-meta";
    metaRow.textContent = meta;
    li.append(metaRow);
  }
  if (!disabled) {
    li.addEventListener("click", onChoose);
    li.addEventListener("keydown", (event) => {
      if (event.key === "Enter") { onChoose(); }
    });
  }
  return li;
}

function createNote(text) {
  const li = document.createElement("li");
  li.className = "picker-note";
  li.textContent = text;
  return li;
}

// ---- 範囲の変更 ----

async function changeSelection(selection) {
  try {
    state.range = await api(pullApi("/range"), { method: "PUT", body: JSON.stringify(selection) });
  } catch (error) {
    showError(error);
    return;
  }
  renderRange();
  await loadChanges();
}

// ---- 範囲（変更前 → 変更後） ----

function createRangePopover(end) {
  const popover = createPopover(`${end}-trigger`, `${end}-popover`, () => {
    renderRangeOptions(end, popover);
    document.querySelector(`#${end}-options .picker-option.is-current`)?.focus();
  });
  return popover;
}

const fromPopover = createRangePopover("from");
const toPopover = createRangePopover("to");

function renderRangeOptions(end, popover) {
  const list = document.getElementById(`${end}-options`);
  list.replaceChildren();
  const points = linePoints();
  const fromPosition = positionOf(state.range.selection.from);
  const toPosition = positionOf(state.range.selection.to);
  for (let position = points.length - 1; position >= 0; position--) {
    const item = points[position];
    if (end === "from" && item.isLatest) { continue; }
    if (end === "to" && item.isMergeBase) { continue; }
    // 変更前はいつでも全部選べる（選ぶと変更後がデフォルトに戻る）。変更後は変更前より新しいポイントだけ。
    const disabled = end === "to" && position <= fromPosition;
    const current = end === "from" ? position === fromPosition : position === toPosition;
    let meta;
    if (item.isWorkingTree) {
      meta = "未コミットの変更を含む現在の状態";
    } else if (item.isLatest) {
      meta = "Head のコミット（どの作業ツリーでもチェックアウトしていない）";
    } else if (item.isMergeBase) {
      meta = `${state.range.base} と分かれた地点`;
    }
    const chips = item.isMergeBase ? ["分岐点"] : item.isLatest && !item.isWorkingTree ? ["最新"] : [];
    list.append(createOption({
      title: pointLabel(item),
      meta,
      chips,
      labels: item.commit?.labels,
      disabled,
      current,
      onChoose: () => {
        popover.close();
        const selection = { ...state.range.selection };
        selection[end] = item.point;
        if (end === "from") {
          selection.to = { kind: "Latest" };
        }
        changeSelection(selection);
      },
    }));
  }
  if (state.range.isLineTruncated) {
    list.append(createNote(`コミット列が長いため、新しい方から ${state.range.line.length} 件だけ表示しています。`));
  }
  const previousHeads = previousHeadItems();
  if (end === "from" && previousHeads.length > 0) {
    list.append(createNote("以前の Head（rebase や force push で今のコミット列から外れたもの）"));
    for (const item of previousHeads) {
      list.append(createOption({
        title: pointLabel(item),
        meta: item.isAvailable
          ? `${formatDate(item.recordedAt)} に記録。Base 側の変更を取り込んでいれば、それも差分に入る`
          : "コミットが gc されたため、選べません",
        chips: ["以前の Head"],
        disabled: !item.isAvailable,
        current: fromPosition === -1 && state.range.selection.from.sha === item.point.sha,
        onChoose: () => {
          popover.close();
          changeSelection({ from: item.point, to: { kind: "Latest" } });
        },
      }));
    }
  }
}

function renderRange() {
  const range = state.range;
  if (!range) { return; }
  const fromItem = currentFromItem();
  const toItem = currentToItem();
  const fromTrigger = document.getElementById("from-trigger");
  const toTrigger = document.getElementById("to-trigger");
  renderPoint(fromTrigger, fromItem);
  fromTrigger.title = fromItem.commit ? `${fromItem.commit.sha}\n${fromItem.commit.subject}` : "";
  renderPoint(toTrigger, toItem);
  toTrigger.title = toItem.commit ? `${toItem.commit.sha}\n${toItem.commit.subject}` : "";
  elements.worktreeName.textContent = range.workTreeRoot ? `作業ツリー: ${range.workTreeRoot}` : "作業ツリー: なし（コミット済みの内容だけ）";
  elements.worktreeName.title = range.workTreeRoot
    ? "Head をチェックアウトしている作業ツリー。未コミットの変更も差分に含みます。"
    : "Head はどの作業ツリーでもチェックアウトしていないので、コミット済みの内容だけを表示します。";
}

function sideLabels() {
  if (!state.range) { return ["", ""]; }
  return [pointLabel(currentFromItem()), pointLabel(currentToItem())];
}

function sideItems() {
  return state.range ? [currentFromItem(), currentToItem()] : [];
}

// ---- ステータス ----

const STATUSES = [
  { value: "Unreviewed", mark: "□", css: "is-unreviewed" },
  { value: "Reviewed", mark: "✓", css: "is-reviewed" },
  { value: "Pending", mark: "…", css: "is-pending" },
  { value: "Rejected", mark: "✗", css: "is-rejected" },
];

function statusOf(path) {
  return state.statuses[path] ?? "Unreviewed";
}

function statusInfo(value) {
  return STATUSES.find((status) => status.value === value) ?? STATUSES[0];
}

/** ファイル一覧の行に置く、ステータスの表示と切り替えの入口。ホバーかクリックでメニューを開く。 */
function createStatusTrigger(path) {
  const info = statusInfo(statusOf(path));
  const trigger = document.createElement("button");
  trigger.type = "button";
  trigger.className = `status-trigger ${info.css}`;
  trigger.dataset.path = path;
  trigger.textContent = info.mark;
  trigger.title = info.value;
  trigger.setAttribute("aria-label", `ステータス: ${info.value}`);
  trigger.setAttribute("aria-haspopup", "menu");
  if (isReadOnly()) {
    trigger.disabled = true;
    return trigger;
  }
  trigger.addEventListener("mouseenter", () => openStatusMenu(trigger, false));
  trigger.addEventListener("mouseleave", scheduleStatusMenuClose);
  trigger.addEventListener("click", () => openStatusMenu(trigger, true));
  return trigger;
}

// ---- ステータスのメニュー（全行で1つを共有する） ----

const statusMenu = { owner: null, closeTimer: 0 };

function openStatusMenu(trigger, moveFocus) {
  clearTimeout(statusMenu.closeTimer);
  const menu = elements.statusMenu;
  const path = trigger.dataset.path;
  if (statusMenu.owner !== trigger || menu.hidden) {
    popovers.forEach((entry) => entry.close());
    statusMenu.owner = trigger;
    const current = statusOf(path);
    menu.replaceChildren(...STATUSES.map((status) => {
      const item = document.createElement("button");
      item.type = "button";
      item.className = `status-menu-item ${status.css}`;
      item.setAttribute("role", "menuitemradio");
      item.setAttribute("aria-checked", String(status.value === current));
      if (status.value === current) { item.classList.add("is-current"); }
      const mark = document.createElement("span");
      mark.className = "status-menu-mark";
      mark.textContent = status.mark;
      const name = document.createElement("span");
      name.textContent = status.value;
      item.append(mark, name);
      item.addEventListener("click", () => chooseStatus(path, status.value));
      return item;
    }));
    menu.hidden = false;
    placeStatusMenu(trigger);
  }
  if (moveFocus) {
    (menu.querySelector(".is-current") ?? menu.firstElementChild).focus();
  }
}

/**
 * メニューをステータスマーカーのすぐ右（ファイル一覧の外の差分側）に、行の高さをそろえて置く。
 * ファイルツリーを隠さないため。下に入りきらなければ上へずらす。
 */
function placeStatusMenu(trigger) {
  const menu = elements.statusMenu;
  const anchor = trigger.getBoundingClientRect();
  const top = Math.min(anchor.top - 5, window.innerHeight - menu.offsetHeight - 8);
  menu.style.left = `${anchor.right}px`;
  menu.style.top = `${Math.max(8, top)}px`;
}

function scheduleStatusMenuClose() {
  clearTimeout(statusMenu.closeTimer);
  statusMenu.closeTimer = setTimeout(() => {
    if (!elements.statusMenu.contains(document.activeElement)) { closeStatusMenu(); }
  }, 250);
}

function closeStatusMenu() {
  clearTimeout(statusMenu.closeTimer);
  elements.statusMenu.hidden = true;
  statusMenu.owner = null;
}

async function chooseStatus(path, status) {
  const hadFocus = elements.statusMenu.contains(document.activeElement);
  closeStatusMenu();
  await setStatus(path, status);
  if (hadFocus) {
    elements.fileItems.querySelector(`.status-trigger[data-path="${CSS.escape(path)}"]`)?.focus();
  }
}

function setupStatusMenu() {
  const menu = elements.statusMenu;
  menu.addEventListener("mouseenter", () => clearTimeout(statusMenu.closeTimer));
  menu.addEventListener("mouseleave", scheduleStatusMenuClose);
  menu.addEventListener("keydown", (event) => {
    const items = [...menu.querySelectorAll(".status-menu-item")];
    const index = items.indexOf(document.activeElement);
    if (event.key === "ArrowDown" || event.key === "ArrowUp") {
      event.preventDefault();
      const step = event.key === "ArrowDown" ? 1 : -1;
      items[(index + step + items.length) % items.length].focus();
    } else if (event.key === "Escape" || event.key === "Tab") {
      event.preventDefault();
      const owner = statusMenu.owner;
      closeStatusMenu();
      owner?.focus();
    }
  });
  document.addEventListener("mousedown", (event) => {
    if (!menu.hidden && !menu.contains(event.target) && event.target !== statusMenu.owner) { closeStatusMenu(); }
  });
  elements.fileItems.addEventListener("scroll", closeStatusMenu);
  window.addEventListener("resize", closeStatusMenu);
}

async function setStatus(path, status) {
  if (statusOf(path) === status) { return; }
  try {
    const changes = await api(pullApi("/status"), { method: "PUT", body: JSON.stringify({ path, status }) });
    state.files = changes.files;
    state.statuses = changes.statuses;
  } catch (error) {
    showError(error);
    return;
  }
  renderFileList();
}

function countStatuses(files) {
  const counts = Object.fromEntries(STATUSES.map((status) => [status.value, 0]));
  files.forEach((file) => { counts[statusOf(file.path)]++; });
  return counts;
}

function collectFiles(node) {
  return [...node.files, ...sortedFolders(node).flatMap(collectFiles)];
}

// ---- ファイル一覧（フォルダーのツリー） ----

const COLLAPSED_STORAGE_KEY = "lr.collapsedFolders";

/** 折りたたんだフォルダーのパス。タブを閉じるまで覚えておく。 */
const collapsedFolders = new Set(readCollapsedFolders());

function readCollapsedFolders() {
  try {
    return JSON.parse(sessionStorage.getItem(COLLAPSED_STORAGE_KEY) ?? "[]");
  } catch {
    return [];
  }
}

function saveCollapsedFolders() {
  try {
    sessionStorage.setItem(COLLAPSED_STORAGE_KEY, JSON.stringify([...collapsedFolders]));
  } catch { /* 保存できなくても表示には困らない */ }
}

function renderStats(container, file) {
  if (file.isBinary) {
    container.textContent = "バイナリ";
    return;
  }
  const additions = document.createElement("span");
  additions.className = "line-additions";
  additions.textContent = `+${file.additions ?? 0}`;
  const deletions = document.createElement("span");
  deletions.className = "line-deletions";
  deletions.textContent = `−${file.deletions ?? 0}`;
  container.append(additions, " ", deletions);
}

function createFolderNode(name, path) {
  return { name, path, folders: new Map(), files: [] };
}

/**
 * パスからフォルダーのツリーを作る。
 * 子フォルダーが1つだけでファイルを持たないフォルダーは「src/Calc」のように1行にまとめる。
 */
function buildTree(files) {
  const root = createFolderNode("", "");
  for (const file of files) {
    const parts = file.path.split("/");
    let node = root;
    for (const part of parts.slice(0, -1)) {
      if (!node.folders.has(part)) {
        node.folders.set(part, createFolderNode(part, node.path ? `${node.path}/${part}` : part));
      }
      node = node.folders.get(part);
    }
    node.files.push(file);
  }
  return compactTree(root);
}

function compactTree(node) {
  const compacted = new Map();
  for (const child of node.folders.values()) {
    let current = child;
    while (current.files.length === 0 && current.folders.size === 1) {
      const only = [...current.folders.values()][0];
      current = { ...only, name: `${current.name}/${only.name}` };
    }
    compacted.set(current.name, compactTree(current));
  }
  node.folders = compacted;
  return node;
}

function sortedFolders(node) {
  return [...node.folders.values()].sort((left, right) => left.name.localeCompare(right.name, "ja"));
}

function sortedFiles(node) {
  return [...node.files].sort((left, right) => fileName(left).localeCompare(fileName(right), "ja"));
}

function fileName(file) {
  return file.path.slice(file.path.lastIndexOf("/") + 1);
}

/** ツリーに表示される順（フォルダーが先、名前順）のファイル一覧。 */
function filesInTreeOrder(files) {
  const ordered = [];
  const visit = (node) => {
    sortedFolders(node).forEach(visit);
    ordered.push(...sortedFiles(node));
  };
  visit(buildTree(files));
  return ordered;
}

function renderFileList() {
  elements.fileItems.replaceChildren();
  const total = state.files.reduce(
    (sum, file) => ({ additions: sum.additions + (file.additions ?? 0), deletions: sum.deletions + (file.deletions ?? 0) }),
    { additions: 0, deletions: 0 });
  elements.fileSummary.replaceChildren();
  const totals = document.createElement("span");
  totals.textContent = `${state.files.length} ファイル　+${total.additions} −${total.deletions}`;
  totals.className = "file-list-totals";
  totals.title = totals.textContent;
  const counts = countStatuses(state.files);
  // 件数は一覧のステータスマーカーと同じ記号で短く書き、1行に収める。名前を含む全文はツールチップに出す。
  const progress = document.createElement("span");
  progress.className = "review-progress";
  const parts = [{ status: STATUSES[1], text: `${counts.Reviewed}/${state.files.length}` }];
  if (counts.Pending) { parts.push({ status: STATUSES[2], text: String(counts.Pending) }); }
  if (counts.Rejected) { parts.push({ status: STATUSES[3], text: String(counts.Rejected) }); }
  for (const part of parts) {
    const count = document.createElement("span");
    count.className = `review-count ${part.status.css}`;
    count.textContent = `${part.status.mark} ${part.text}`;
    progress.append(count);
  }
  progress.title = `Reviewed ${counts.Reviewed}/${state.files.length}・Pending ${counts.Pending}・Rejected ${counts.Rejected}`;
  elements.fileSummary.append(totals, progress);

  if (state.files.length === 0) {
    const empty = document.createElement("li");
    empty.className = "file-list-empty";
    empty.textContent = "この範囲に変更はありません。";
    elements.fileItems.append(empty);
    return;
  }

  const fragment = document.createDocumentFragment();
  appendTreeNode(fragment, buildTree(state.files), 0);
  elements.fileItems.append(fragment);
}

function appendTreeNode(container, node, depth) {
  for (const folder of sortedFolders(node)) {
    container.append(createFolderRow(folder, depth));
    if (!collapsedFolders.has(folder.path)) {
      appendTreeNode(container, folder, depth + 1);
    }
  }
  for (const file of sortedFiles(node)) {
    container.append(createFileRow(file, depth));
  }
}

/** 開閉の状態に応じたフォルダーアイコンの SVG 要素を生成する。 */
function createFolderIcon(isCollapsed) {
  const paths = isCollapsed
    ? ["M1.5 3.5h4.5l1.5 1.5h7v8h-13z"]
    : ["M1.5 12.5v-9h4.5l1.5 1.5h6v2", "M1.5 12.5l2-5.5h11.5l-2 5.5z"];
  const namespace = "http://www.w3.org/2000/svg";
  const svg = document.createElementNS(namespace, "svg");
  svg.setAttribute("class", "folder-item-icon");
  svg.setAttribute("viewBox", "0 0 16 16");
  svg.setAttribute("aria-hidden", "true");
  for (const d of paths) {
    const path = document.createElementNS(namespace, "path");
    path.setAttribute("d", d);
    svg.append(path);
  }
  return svg;
}

function createFolderRow(folder, depth) {
  const isCollapsed = collapsedFolders.has(folder.path);
  const li = document.createElement("li");
  const button = document.createElement("button");
  button.type = "button";
  button.className = "folder-item";
  button.style.setProperty("--depth", String(depth));
  button.title = folder.path;
  button.setAttribute("aria-expanded", String(!isCollapsed));

  const icon = createFolderIcon(isCollapsed);
  const name = document.createElement("span");
  name.className = "folder-item-name";
  name.textContent = folder.name;
  const count = document.createElement("span");
  count.className = "folder-item-count";
  const folderFiles = collectFiles(folder);
  const reviewed = folderFiles.filter((file) => statusOf(file.path) === "Reviewed").length;
  count.textContent = `${reviewed}/${folderFiles.length}`;
  count.title = `${folderFiles.length} ファイル中 ${reviewed} ファイルが Reviewed`;
  if (reviewed === folderFiles.length) { count.classList.add("is-complete"); }

  button.append(icon, name, count);
  button.addEventListener("click", () => {
    if (collapsedFolders.has(folder.path)) {
      collapsedFolders.delete(folder.path);
    } else {
      collapsedFolders.add(folder.path);
    }
    saveCollapsedFolders();
    renderFileList();
  });
  li.append(button);
  return li;
}

function createFileRow(file, depth) {
  const label = CHANGE_LABELS[file.kind] ?? CHANGE_LABELS.Modified;
  const li = document.createElement("li");
  const button = document.createElement("button");
  button.type = "button";
  button.className = "file-item";
  button.style.setProperty("--depth", String(depth));
  button.dataset.path = file.path;
  button.title = file.oldPath ? `${file.oldPath} → ${file.path}（${label.text}）` : `${file.path}（${label.text}${file.isUntracked ? "・未追跡" : ""}）`;
  if (file.path === state.selectedPath) { button.classList.add("is-selected"); }

  const badge = document.createElement("span");
  badge.className = `change-badge ${label.css}`;
  badge.textContent = label.badge;
  const name = document.createElement("span");
  name.className = "file-item-name";
  name.textContent = fileName(file);
  const stats = document.createElement("span");
  stats.className = "file-item-stats";
  renderStats(stats, file);
  button.append(badge, name, stats);
  button.addEventListener("click", () => selectFile(file.path));
  li.className = "file-row";
  // ステータスマーカーは行のボタンの中に入れられない（ボタンの入れ子になる）ので、行の右端の余白に重ねる。
  li.append(button, createStatusTrigger(file.path));
  return li;
}

// ---- シンタックスハイライト ----
//
// highlight.js が返す HTML はそのまま DOM に入れない。DOMParser で読み（スクリプトは動かない）、
// トークンの span のクラスとテキストだけを取り出して、自前の要素に組み直す。
// highlight.js のエスケープに不備があっても、ファイルの中身がタグとして動くことはない。

/** highlight.js の別名で引けない拡張子と言語の対応。 */
const LANGUAGE_BY_EXTENSION = {
  csproj: "xml", fsproj: "xml", vbproj: "xml", props: "xml", targets: "xml", slnx: "xml",
  xaml: "xml", axaml: "xml", resx: "xml", config: "xml", nuspec: "xml", manifest: "xml",
  editorconfig: "ini", gitattributes: "ini", gitconfig: "ini",
  psm1: "powershell", psd1: "powershell",
};

/** 拡張子がなく、ファイル名で言語が決まるもの。 */
const LANGUAGE_BY_FILE_NAME = { makefile: "makefile", gnumakefile: "makefile" };

/** これより長いファイルはハイライトしない（highlight.js が時間を使い切らないように）。 */
const HIGHLIGHT_MAX_LENGTH = 500_000;

/** ハイライト結果のクラスとして受け付けるもの（hljs-keyword や、スコープの続きの class_ など）。 */
const SCOPE_CLASS_PATTERN = /^(hljs-[\w-]+|[a-z][a-z0-9]*_+)$/;

/** ファイルのパスから highlight.js の言語名を決める。対応する言語がなければ null。 */
function languageOf(path) {
  if (typeof hljs === "undefined") { return null; }
  const fileName = path.slice(path.lastIndexOf("/") + 1).toLowerCase();
  const byName = LANGUAGE_BY_FILE_NAME[fileName];
  const dot = fileName.lastIndexOf(".");
  const extension = dot >= 0 ? fileName.slice(dot + 1) : "";
  const language = byName ?? LANGUAGE_BY_EXTENSION[extension] ?? extension;
  return language && hljs.getLanguage(language) ? language : null;
}

/** 表示中のファイルのハイライト結果を、差分の結果ごとに覚えておく。 */
const highlightCache = new WeakMap();

/**
 * 差分の左右それぞれの行をハイライトし、{ old: Map(行番号 → DocumentFragment), new: … } を返す。
 * 左右の行を順につないでからハイライトするので、複数行にまたがるコメントや文字列も色が付く。
 */
function highlightView(view) {
  if (highlightCache.has(view)) { return highlightCache.get(view); }
  const language = view.isBinary ? null : languageOf(view.change.path);
  let result = null;
  if (language) {
    result = {};
    for (const side of ["old", "new"]) {
      const cells = view.rows.filter((row) => !row.isGap).map((row) => row[SIDES[side].cell]).filter((cell) => cell);
      result[side] = highlightCells(cells, language);
    }
  }
  highlightCache.set(view, result);
  return result;
}

/** 片側の行をまとめてハイライトする。失敗したら空の Map（色なしで表示する）。 */
function highlightCells(cells, language) {
  const lines = new Map();
  const text = cells.map((cell) => cell.text).join("\n");
  if (cells.length === 0 || text.length > HIGHLIGHT_MAX_LENGTH) { return lines; }
  try {
    const fragments = highlightLines(text, language);
    if (fragments.length !== cells.length) { return lines; }
    cells.forEach((cell, index) => lines.set(cell.number, fragments[index]));
  } catch (error) {
    console.warn("シンタックスハイライトに失敗しました", error);
  }
  return lines;
}

/** テキストをハイライトし、行ごとの DocumentFragment にする。行をまたぐトークンは各行で span を開き直す。 */
function highlightLines(text, language) {
  const html = hljs.highlight(text, { language, ignoreIllegals: true }).value;
  // <pre> の直後の改行1つはパーサーが捨てるので、先頭に1つ足して元の改行を守る。
  const parsed = new DOMParser().parseFromString(`<pre>\n${html}</pre>`, "text/html").querySelector("pre");
  const lines = [];
  const open = [];
  const startLine = () => {
    const root = document.createDocumentFragment();
    let parent = root;
    for (const classes of open) {
      const span = createScopeSpan(classes);
      parent.append(span);
      parent = span;
    }
    return { root, parent };
  };
  let line = startLine();
  const walk = (node) => {
    for (const child of node.childNodes) {
      if (child.nodeType === Node.TEXT_NODE) {
        child.data.split("\n").forEach((part, index) => {
          if (index > 0) {
            lines.push(line.root);
            line = startLine();
          }
          if (part) { line.parent.append(part); }
        });
        continue;
      }
      if (child.nodeType !== Node.ELEMENT_NODE) { continue; }
      const classes = child.tagName === "SPAN" ? [...child.classList].filter((name) => SCOPE_CLASS_PATTERN.test(name)) : [];
      if (classes.length === 0) {
        walk(child);
        continue;
      }
      open.push(classes);
      const span = createScopeSpan(classes);
      line.parent.append(span);
      line.parent = span;
      walk(child);
      open.pop();
      line.parent = line.parent.parentNode;
    }
  };
  walk(parsed);
  lines.push(line.root);
  return lines;
}

function createScopeSpan(classes) {
  const span = document.createElement("span");
  span.className = classes.join(" ");
  return span;
}

// ---- 差分表示 ----

const SIDES = { old: { cell: "left" }, new: { cell: "right" } };

function cellCss(cell) {
  if (!cell) { return "is-empty"; }
  if (cell.kind === "Deleted") { return "is-deleted"; }
  if (cell.kind === "Added") { return "is-added"; }
  return "";
}

function createRow(row) {
  const tr = document.createElement("tr");
  tr.className = "diff-row";
  for (const [side, position] of [["old", "is-left"], ["new", "is-right"]]) {
    const cell = row[SIDES[side].cell];
    const css = cellCss(cell);
    const number = document.createElement("td");
    number.className = `line-number ${css}`.trim();
    const code = document.createElement("td");
    code.className = `code-cell ${position} ${css}`.trim();
    if (cell) {
      number.textContent = String(cell.number);
      const highlighted = state.highlightedLines?.[side]?.get(cell.number);
      if (highlighted) {
        code.append(highlighted.cloneNode(true));
      } else {
        code.textContent = cell.text;
      }
    }
    tr.append(number, code);
  }
  return tr;
}

// ---- 変更のない行の省略 ----

/** 変更のない行が続くとき、変更箇所の前後に残す行数。 */
const FOLD_CONTEXT = 3;
/** 残す行を除いて、これだけ以上の変更のない行が続くときに省略する。 */
const FOLD_MIN_LINES = 8;

/** 差分の表の行（tr）から、その行が表す差分の行を引く。省略の行は、省略した最初の行を表す。 */
const rowOfElement = new WeakMap();
/** 差分の行から、それを表示している行（tr）を引く。省略した行は、省略の行を指す。 */
let elementOfRow = new Map();

function isUnchanged(row) {
  return !row.isGap && row.left?.kind === "Context" && row.right?.kind === "Context";
}

/** 変更のない行が長く続く区間を省略し、[{ rows } | { folded: rows }] の並びにする。 */
function foldRows(rows) {
  const segments = [];
  let index = 0;
  while (index < rows.length) {
    if (!isUnchanged(rows[index])) {
      segments.push({ rows: [rows[index]] });
      index++;
      continue;
    }
    let end = index;
    while (end < rows.length && isUnchanged(rows[end])) { end++; }
    const run = rows.slice(index, end);
    const keepBefore = index === 0 ? 0 : FOLD_CONTEXT;
    const keepAfter = end === rows.length ? 0 : FOLD_CONTEXT;
    if (run.length - keepBefore - keepAfter >= FOLD_MIN_LINES) {
      segments.push({ rows: run.slice(0, keepBefore) });
      segments.push({ folded: run.slice(keepBefore, run.length - keepAfter) });
      segments.push({ rows: run.slice(run.length - keepAfter) });
    } else {
      segments.push({ rows: run });
    }
    index = end;
  }
  return segments;
}

/** 差分の行の表示を作り、行との対応を記録する。 */
function createDiffRow(row) {
  let tr;
  if (row.isGap) {
    tr = createGapRow();
  } else if (state.viewMode === "after") {
    tr = createAfterRow(row);
  } else {
    tr = createRow(row);
  }
  rowOfElement.set(tr, row);
  elementOfRow.set(row, tr);
  return tr;
}

/** 差分の行を tbody に足す。変更後のファイルの表示では、変更後にない行（削除だけの行）を出さない。 */
function appendDiffRows(tbody, rows) {
  for (const row of rows) {
    if (state.viewMode === "after" && !row.isGap && !row.right) { continue; }
    tbody.append(createDiffRow(row));
  }
}

/** 省略した区間の行。ボタンでその区間だけ広げられる。 */
function createFoldRow(folded) {
  const tr = document.createElement("tr");
  tr.className = "diff-fold";
  const td = document.createElement("td");
  td.colSpan = columnCount();
  const button = document.createElement("button");
  button.type = "button";
  button.className = "diff-fold-expand";
  button.textContent = `⋯ 変更のない ${folded.length} 行を表示`;
  button.addEventListener("click", () => {
    // 省略するのは変更のない行だけなので、削除の印は付かない。
    const fragment = document.createDocumentFragment();
    folded.forEach((row) => fragment.append(createDiffRow(row)));
    tr.replaceWith(fragment);
  });
  td.append(button);
  tr.append(td);
  rowOfElement.set(tr, folded[0]);
  folded.forEach((row) => elementOfRow.set(row, tr));
  return tr;
}

/** 差分ビューの上端に見えている行（tr）を返す。 */
function topVisibleRow() {
  const view = elements.diffView;
  const header = view.querySelector(".file-header");
  const top = view.getBoundingClientRect().top + (header?.offsetHeight ?? 0);
  for (const tr of view.querySelectorAll("tbody > tr")) {
    if (tr.getBoundingClientRect().bottom > top) { return tr; }
  }
  return null;
}

/**
 * 差分の行を表示している行（tr）を返す。表示していない行（変更後だけの表示での削除行）なら、その後で最初に表示している行を返す。
 */
function elementOfRowOrNext(row) {
  const rows = state.fileView.rows;
  for (let i = rows.indexOf(row); i >= 0 && i < rows.length; i++) {
    const element = elementOfRow.get(rows[i]);
    if (element) { return element; }
  }
  return null;
}

/** 表示中のファイルを描き直す。上端に見えていた行が、描き直した後も同じ高さに来るようにする。 */
function rerenderKeepingTop() {
  if (!state.fileView) { return; }
  const view = elements.diffView;
  const anchor = topVisibleRow();
  const anchorRow = anchor ? rowOfElement.get(anchor) : null;
  const offset = anchor ? anchor.getBoundingClientRect().top - view.getBoundingClientRect().top : 0;
  renderFile(state.fileView);
  const target = anchorRow ? elementOfRowOrNext(anchorRow) : null;
  if (target) {
    view.scrollTop += target.getBoundingClientRect().top - view.getBoundingClientRect().top - offset;
  }
}

/** 省略の On / Off を切り替える。変更後のファイルの表示では省略しないので、何もしない。 */
function toggleFolding() {
  if (state.viewMode !== "split") { return; }
  state.isFolding = !state.isFolding;
  renderFoldToggle();
  rerenderKeepingTop();
}

/** 差分の表示のしかたを変える。 */
function changeViewMode(mode) {
  if (state.viewMode === mode) { return; }
  state.viewMode = mode;
  renderViewModeSelector();
  renderFoldToggle();
  rerenderKeepingTop();
}

function renderViewModeSelector() {
  for (const option of document.querySelectorAll(".view-mode-option")) {
    option.setAttribute("aria-checked", String(option.dataset.mode === state.viewMode));
  }
}

function setupViewModeSelector() {
  for (const option of document.querySelectorAll(".view-mode-option")) {
    option.addEventListener("click", () => changeViewMode(option.dataset.mode));
  }
  renderViewModeSelector();
}

/** 省略のボタンの状態を表示に反映する。変更後のファイルの表示では押せなくする。 */
function renderFoldToggle() {
  const button = document.getElementById("fold-toggle");
  button.setAttribute("aria-pressed", String(state.isFolding));
  button.disabled = state.viewMode !== "split";
}

/** 省略のボタンと Ctrl+M で、省略を切り替えられるようにする。 */
function setupFoldToggle() {
  document.getElementById("fold-toggle").addEventListener("click", toggleFolding);
  document.addEventListener("keydown", (event) => {
    if (!event.ctrlKey || event.shiftKey || event.altKey || event.metaKey) { return; }
    if (event.key.toLowerCase() !== "m") { return; }
    if (event.target.closest?.("input, textarea, select, [contenteditable]")) { return; }
    event.preventDefault();
    toggleFolding();
  });
  renderFoldToggle();
}

/** 差分の表の列数。左右なら行番号とコードが2組、変更後だけなら1組。 */
function columnCount() {
  return state.viewMode === "split" ? 4 : 2;
}

/** 変更後のファイルの表示の行。行番号とコードの2列で、差分の色は付けない。 */
function createAfterRow(row) {
  const cell = row.right;
  const tr = document.createElement("tr");
  tr.className = "diff-row";
  const number = document.createElement("td");
  number.className = "line-number";
  number.textContent = String(cell.number);
  const code = document.createElement("td");
  code.className = "code-cell";
  const highlighted = state.highlightedLines?.new?.get(cell.number);
  if (highlighted) {
    code.append(highlighted.cloneNode(true));
  } else {
    code.textContent = cell.text;
  }
  tr.append(number, code);
  return tr;
}

function createGapRow() {
  const tr = document.createElement("tr");
  tr.className = "diff-gap";
  const td = document.createElement("td");
  td.colSpan = columnCount();
  td.textContent = "⋯";
  tr.append(td);
  return tr;
}

function renderFile(file) {
  state.fileView = file;
  const change = file.change;
  const label = CHANGE_LABELS[change.kind] ?? CHANGE_LABELS.Modified;
  const fragment = document.createDocumentFragment();

  const header = document.createElement("div");
  header.className = "file-header";
  const badge = document.createElement("span");
  badge.className = `change-badge ${label.css}`;
  badge.textContent = label.badge;
  badge.title = label.text;
  const path = document.createElement("span");
  path.className = "file-header-path";
  path.textContent = change.path;
  header.append(badge, path);
  if (change.oldPath) {
    const rename = document.createElement("span");
    rename.className = "file-header-rename";
    rename.textContent = `← ${change.oldPath}`;
    header.append(rename);
  }
  const stats = document.createElement("span");
  stats.className = "file-header-stats";
  renderStats(stats, change);
  header.append(stats);
  fragment.append(header);

  if (file.isPartial) {
    const notice = document.createElement("p");
    notice.className = "diff-notice";
    notice.textContent = "ファイルが大きいため、変更箇所の周辺だけを表示しています。";
    fragment.append(notice);
  }

  if (file.isBinary) {
    fragment.append(createMessage("バイナリファイルのため、差分は表示しません。"));
  } else if (file.rows.length === 0) {
    fragment.append(createMessage("行の変更はありません。"));
  } else if (state.viewMode === "after" && change.kind === "Deleted") {
    fragment.append(createMessage("このファイルは削除されたため、変更後の内容はありません。"));
  } else {
    state.highlightedLines = highlightView(file);
    const frame = document.createElement("div");
    frame.className = "diff-table-frame";
    frame.append(createTable(file.rows));
    if (state.viewMode === "split") { frame.append(createDiffResizer()); }
    diffFrameObserver.disconnect();
    diffFrameObserver.observe(frame);
    fragment.append(frame);
  }
  elements.diffView.replaceChildren(fragment);
  renderChangeMap();
}

function createMessage(text) {
  const p = document.createElement("p");
  p.className = "diff-message";
  p.textContent = text;
  return p;
}

function createTable(rows) {
  const isSplit = state.viewMode === "split";
  const table = document.createElement("table");
  table.className = "side-by-side";
  const colgroup = document.createElement("colgroup");
  const columns = isSplit
    ? ["line-number-column", "code-column is-left", "line-number-column", "code-column is-right"]
    : ["line-number-column", "code-column"];
  for (const css of columns) {
    const col = document.createElement("col");
    col.className = css;
    colgroup.append(col);
  }
  const thead = document.createElement("thead");
  const headRow = document.createElement("tr");
  headRow.className = "side-header";
  const items = sideItems();
  for (const item of isSplit ? items : items.slice(1)) {
    const th = document.createElement("th");
    th.colSpan = 2;
    renderPoint(th, item);
    headRow.append(th);
  }
  thead.append(headRow);

  const tbody = document.createElement("tbody");
  elementOfRow = new Map();
  // 変更後のファイルの表示には差分がないので、省略しない。
  const segments = state.isFolding && isSplit ? foldRows(rows) : [{ rows }];
  for (const segment of segments) {
    if (segment.folded) {
      tbody.append(createFoldRow(segment.folded));
      continue;
    }
    appendDiffRows(tbody, segment.rows);
  }
  table.append(colgroup, thead, tbody);
  return table;
}

/**
 * PR の Description の Markdown のうち、見出し（#）、段落、箇条書き（- / * と 1. の番号付き）、太字（**）、
 * インラインコード、コードブロック、リンク（[文字](URL)）だけを表示に反映する。リンクは http / https だけを有効にする。
 * HTML は解釈せず、すべて文字として扱う。
 */
function renderMarkdown(text) {
  const fragment = document.createDocumentFragment();
  const parts = text.split(/^```[^\n]*\n?/m);
  parts.forEach((part, index) => {
    if (index % 2 === 1) {
      const pre = document.createElement("pre");
      pre.className = "markdown-code";
      pre.textContent = part.replace(/\n$/, "");
      fragment.append(pre);
      return;
    }
    for (const block of part.split(/\n\s*\n/)) {
      if (block.trim()) { appendMarkdownBlock(fragment, block.trim().split("\n")); }
    }
  });
  return fragment;
}

/** 空行で区切られた1ブロックを、見出しは h、連続する箇条書きの行は ul / ol、それ以外は改行付きの p にして追加する。 */
function appendMarkdownBlock(container, lines) {
  let paragraph = null;
  let list = null;
  for (const line of lines) {
    const heading = /^(#{1,6})\s+(.*)$/.exec(line);
    if (heading) {
      paragraph = null;
      list = null;
      // ページの見出し（h1）より下の階層にする。
      const element = document.createElement(`h${Math.min(heading[1].length + 1, 6)}`);
      appendInlineMarkdown(element, heading[2]);
      container.append(element);
      continue;
    }
    const bullet = /^\s*[-*]\s+(.*)$/.exec(line);
    const numbered = bullet ? null : /^\s*\d+[.)]\s+(.*)$/.exec(line);
    const item = bullet ?? numbered;
    if (item) {
      paragraph = null;
      const tag = bullet ? "UL" : "OL";
      if (list?.tagName !== tag) {
        list = document.createElement(tag.toLowerCase());
        container.append(list);
      }
      const li = document.createElement("li");
      appendInlineMarkdown(li, item[1]);
      list.append(li);
      continue;
    }
    list = null;
    if (paragraph) {
      paragraph.append(document.createElement("br"));
    } else {
      paragraph = document.createElement("p");
      container.append(paragraph);
    }
    appendInlineMarkdown(paragraph, line);
  }
}

/** 1行の中のインラインコード、太字、リンクを反映して追加する。 */
function appendInlineMarkdown(container, line) {
  for (const piece of line.split(/(`[^`]+`|\*\*[^*]+\*\*|\[[^\]]+\]\([^)\s]+\))/)) {
    const link = /^\[([^\]]+)\]\(([^)\s]+)\)$/.exec(piece);
    if (/^`[^`]+`$/.test(piece)) {
      const code = document.createElement("code");
      code.textContent = piece.slice(1, -1);
      container.append(code);
    } else if (/^\*\*[^*]+\*\*$/.test(piece)) {
      const strong = document.createElement("strong");
      strong.textContent = piece.slice(2, -2);
      container.append(strong);
    } else if (link && /^https?:\/\//i.test(link[2])) {
      const anchor = document.createElement("a");
      anchor.href = link[2];
      anchor.target = "_blank";
      anchor.rel = "noopener noreferrer";
      anchor.textContent = link[1];
      container.append(anchor);
    } else if (piece) {
      container.append(piece);
    }
  }
}

// ---- 幅の調整（ファイル一覧の幅、差分の左右の比率） ----

const DEFAULT_FILE_LIST_WIDTH = 260;
const DEFAULT_DIFF_SPLIT = 0.5;

/** 幅は保存しない。再読み込み（F5）でデフォルトに戻る。 */
const layout = { fileListWidth: DEFAULT_FILE_LIST_WIDTH, diffSplit: DEFAULT_DIFF_SPLIT };

/** 差分表の左のコード列の幅を、表の幅と比率から px で決める。表の列幅には割合を含む calc() が効かないため。 */
function updateDiffColumns() {
  const frame = elements.diffView.querySelector(".diff-table-frame");
  const column = frame?.querySelector("col.code-column.is-left");
  if (!column) { return; }
  const codeWidth = frame.clientWidth - 2 * LINE_NUMBER_WIDTH;
  column.style.width = `${Math.max(0, Math.round(codeWidth * layout.diffSplit))}px`;
}

/**
 * 表の大きさが変わったら（ウィンドウやファイル一覧の幅の変更）左右の幅を計算し直す。
 * 行の折り返しで高さも変わるので、変更の位置の帯も作り直す。
 */
const diffFrameObserver = new ResizeObserver(() => {
  updateDiffColumns();
  renderChangeMap();
});

function applyLayout() {
  document.documentElement.style.setProperty("--file-list-width", `${layout.fileListWidth}px`);
  document.documentElement.style.setProperty("--diff-split", String(layout.diffSplit));
  updateDiffColumns();
}

/** ポインターのドラッグで値を変える。ダブルクリックでデフォルトに戻す。 */
function makeResizable(handle, onMove, onReset) {
  handle.addEventListener("pointerdown", (event) => {
    if (event.button !== 0) { return; }
    event.preventDefault();
    handle.setPointerCapture(event.pointerId);
    handle.classList.add("is-dragging");
    document.body.classList.add("is-resizing");
  });
  handle.addEventListener("pointermove", (event) => {
    if (!handle.hasPointerCapture(event.pointerId)) { return; }
    onMove(event.clientX);
    applyLayout();
  });
  const finish = (event) => {
    if (!handle.hasPointerCapture(event.pointerId)) { return; }
    handle.releasePointerCapture(event.pointerId);
    handle.classList.remove("is-dragging");
    document.body.classList.remove("is-resizing");
  };
  handle.addEventListener("pointerup", finish);
  handle.addEventListener("pointercancel", finish);
  handle.addEventListener("dblclick", () => {
    onReset();
    applyLayout();
  });
}

function setupFileListResizer() {
  const handle = document.getElementById("file-list-resizer");
  const list = handle.closest(".file-list");
  makeResizable(handle, (clientX) => {
    const max = Math.max(200, window.innerWidth * 0.6);
    layout.fileListWidth = Math.round(Math.min(max, Math.max(160, clientX - list.getBoundingClientRect().left)));
  }, () => { layout.fileListWidth = DEFAULT_FILE_LIST_WIDTH; });
}

/** 差分の変更前と変更後の境目に置くハンドル。位置は CSS の --diff-split で決まる。 */
function createDiffResizer() {
  const handle = document.createElement("div");
  handle.className = "diff-resizer";
  handle.setAttribute("role", "separator");
  handle.setAttribute("aria-orientation", "vertical");
  handle.setAttribute("aria-label", "変更前と変更後の幅");
  handle.title = "ドラッグで左右の幅を変更（ダブルクリックで元に戻す）";
  makeResizable(handle, (clientX) => {
    const frame = handle.parentElement.getBoundingClientRect();
    const codeWidth = frame.width - 2 * LINE_NUMBER_WIDTH;
    const ratio = (clientX - frame.left - LINE_NUMBER_WIDTH) / codeWidth;
    layout.diffSplit = Math.round(Math.min(0.85, Math.max(0.15, ratio)) * 1000) / 1000;
  }, () => { layout.diffSplit = DEFAULT_DIFF_SPLIT; });
  return handle;
}

/** 行番号の列の幅（px）。CSS の .line-number-column と合わせる。 */
const LINE_NUMBER_WIDTH = 56;

// ---- 変更の位置（差分の右端の帯） ----

/** 帯の印の最小の高さ（px）。長いファイルの1行だけの変更でも見えるようにする。VS Code の差分エディターに合わせる。 */
const CHANGE_MARK_MIN_HEIGHT = 4;

/**
 * 差分の行から、変更前の削除と変更後の追加が続いている範囲を集める。
 * 位置は差分ビューのスクロール内容の先頭からの px。
 */
function collectChangeRuns() {
  const view = elements.diffView;
  const origin = view.getBoundingClientRect().top - view.scrollTop;
  const runs = [];
  const open = { deleted: null, added: null };
  for (const row of view.querySelectorAll("tbody > tr")) {
    const changed = {
      deleted: row.querySelector(".code-cell.is-deleted") !== null,
      added: row.querySelector(".code-cell.is-added") !== null,
    };
    for (const kind of ["deleted", "added"]) {
      if (!changed[kind]) {
        open[kind] = null;
      } else if (open[kind]) {
        open[kind].last = row;
      } else {
        open[kind] = { kind, first: row, last: row };
        runs.push(open[kind]);
      }
    }
  }
  return runs.map((run) => ({
    kind: run.kind,
    top: run.first.getBoundingClientRect().top - origin,
    bottom: run.last.getBoundingClientRect().bottom - origin,
  }));
}

/** 差分ビューの内容に合わせて、変更の位置の印を描き直す。差分の行がないときと、変更後のファイルの表示では帯を隠す。 */
function renderChangeMap() {
  const map = elements.changeMap;
  const view = elements.diffView;
  if (state.viewMode !== "split" || !view.querySelector("tr.diff-row")) {
    map.hidden = true;
    map.replaceChildren();
    return;
  }
  map.hidden = false;
  const contentHeight = view.scrollHeight;
  const fragment = document.createDocumentFragment();
  for (const run of collectChangeRuns()) {
    const mark = document.createElement("div");
    mark.className = `change-map-mark is-${run.kind}`;
    // 最小の高さに広げたときも、変更行の真ん中に印の真ん中を合わせる。帯の上下にははみ出させない。
    const center = ((run.top + run.bottom) / 2 / contentHeight) * 100;
    const height = `max(${CHANGE_MARK_MIN_HEIGHT}px, ${((run.bottom - run.top) / contentHeight) * 100}%)`;
    mark.style.top = `clamp(0px, calc(${center}% - ${height} / 2), calc(100% - ${height}))`;
    mark.style.height = height;
    fragment.append(mark);
  }
  const viewport = document.createElement("div");
  viewport.className = "change-map-viewport";
  fragment.append(viewport);
  map.replaceChildren(fragment);
  updateChangeMapViewport();
}

/** 帯の上に、差分ビューで今見えている範囲を重ねる。 */
function updateChangeMapViewport() {
  const viewport = elements.changeMap.querySelector(".change-map-viewport");
  if (!viewport) { return; }
  const view = elements.diffView;
  viewport.style.top = `${(view.scrollTop / view.scrollHeight) * 100}%`;
  viewport.style.height = `${(view.clientHeight / view.scrollHeight) * 100}%`;
}

/** 帯の縦の位置に当たる場所が、差分ビューの真ん中に来るようにスクロールする。 */
function scrollToChangeMapPosition(clientY) {
  const view = elements.diffView;
  const rect = elements.changeMap.getBoundingClientRect();
  const ratio = Math.min(1, Math.max(0, (clientY - rect.top) / rect.height));
  view.scrollTop = ratio * view.scrollHeight - view.clientHeight / 2;
}

/** 帯のクリックとドラッグで移動できるようにし、スクロールと大きさの変化に見えている範囲を追従させる。 */
function setupChangeMap() {
  const map = elements.changeMap;
  map.addEventListener("pointerdown", (event) => {
    if (event.button !== 0) { return; }
    event.preventDefault();
    map.setPointerCapture(event.pointerId);
    scrollToChangeMapPosition(event.clientY);
  });
  map.addEventListener("pointermove", (event) => {
    if (!map.hasPointerCapture(event.pointerId)) { return; }
    scrollToChangeMapPosition(event.clientY);
  });
  const release = (event) => {
    if (map.hasPointerCapture(event.pointerId)) { map.releasePointerCapture(event.pointerId); }
  };
  map.addEventListener("pointerup", release);
  map.addEventListener("pointercancel", release);
  elements.diffView.addEventListener("scroll", updateChangeMapViewport, { passive: true });
  new ResizeObserver(() => updateChangeMapViewport()).observe(elements.diffView);
}

// ---- 読み込み ----

/** 「ファイル」タブを表示しているときだけ、開いているファイルを URL のハッシュに残す。 */
function updateLocationHash() {
  if (document.getElementById("files").hidden) { return; }
  const hash = state.selectedPath ? `#file=${encodeURIComponent(state.selectedPath)}` : "#files";
  history.replaceState(null, "", `${location.pathname}${hash}`);
}

function pathFromHash() {
  const match = /^#file=(.+)$/.exec(location.hash);
  return match ? decodeURIComponent(match[1]) : null;
}

async function selectFile(path) {
  state.selectedPath = path;
  state.lastFileJson = null;
  updateLocationHash();
  elements.fileItems.querySelectorAll(".file-item").forEach((item) => {
    item.classList.toggle("is-selected", item.dataset.path === path);
  });
  elements.diffView.scrollTop = 0;
  await loadFile();
}

async function loadFile() {
  const path = state.selectedPath;
  if (!path) {
    state.fileView = null;
    elements.diffView.replaceChildren(createMessage(state.files.length ? "左の一覧からファイルを選んでください。" : "この範囲に変更はありません。"));
    renderChangeMap();
    return;
  }
  try {
    const view = await api(pullApi(`/file?path=${encodeURIComponent(path)}`));
    if (path !== state.selectedPath) { return; }
    // 差分が同じでも範囲の表示名が変わればヘッダーを再描画する。
    const json = JSON.stringify([view, sideLabels()]);
    if (json === state.lastFileJson) { return; }
    const scrollTop = state.lastFileJson === null ? 0 : elements.diffView.scrollTop;
    state.lastFileJson = json;
    renderFile(view);
    elements.diffView.scrollTop = scrollTop;
  } catch (error) {
    showError(error);
  }
}

async function loadChanges() {
  try {
    const changes = await api(pullApi("/changes"));
    // 自動の再取得で内容が同じなら、一覧と範囲セレクターを作り直さない。開いているメニューやスクロール位置を保つため。
    const json = JSON.stringify(changes);
    const unchanged = json === state.lastChangesJson;
    state.lastChangesJson = json;
    state.range = changes.range;
    state.files = changes.files;
    state.statuses = changes.statuses ?? {};
    if (!unchanged) { renderRange(); }
    if (!state.files.some((file) => file.path === state.selectedPath)) {
      state.selectedPath = filesInTreeOrder(state.files)[0]?.path ?? null;
      state.lastFileJson = null;
      updateLocationHash();
    }
    if (!unchanged) { renderFileList(); }
    await loadFile();
  } catch (error) {
    showError(error);
  }
}

/** 作業ツリーの変更を受けて再取得する。再取得中に次の変更イベントが届いたら、終わってからもう1回だけ再取得する。 */
async function refreshChanges() {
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
}

// ---- サーバーとの接続 ----

function showNotice(text) {
  elements.connectionNotice.textContent = text;
  elements.connectionNotice.hidden = !text;
}

/** アーカイブ済みの PR は読み取り専用。ステータスの変更をできなくする。 */
function isReadOnly() {
  return state.pull?.state === "Archived";
}

/**
 * 右上に、Claude（lr wait）が待機しているかを出す。PR 詳細ではその PR のリポジトリを待ち受けているか、PR 一覧では1つでも待ち受けているかで決める。
 */
function renderAgentState(repositoryKeys) {
  state.waitingRepositories = repositoryKeys;
  const waiting = state.pullId
    ? Boolean(state.pull) && repositoryKeys.includes(state.pull.repositoryKey)
    : repositoryKeys.length > 0;
  elements.agentState.classList.toggle("is-waiting", waiting);
  elements.agentState.textContent = waiting ? "● Claude 待機中" : "○ Claude 未接続";
  elements.agentState.title = waiting
    ? "lr wait が待機しています。アーカイブはすぐ Claude に届きます。"
    : "lr wait が待機していません。アーカイブは保存され、次に lr wait を起動したときに届きます。";
}

async function loadSession() {
  try {
    const session = await api("/api/ui/session");
    renderAgentState(session.waitingRepositories);
  } catch (error) {
    showError(error);
  }
}

/** SSE でサーバーのイベントを受け取る。PR 詳細では PR を指定し、その PR の差分の変化も受け取る。 */
function connectEvents(handlers) {
  const query = state.pullId ? `?pull=${encodeURIComponent(state.pullId)}` : "";
  const source = new EventSource(`/api/ui/events${query}`);
  let disconnected = false;
  source.addEventListener("open", () => {
    showNotice("");
    // 切れている間に変わった分を再取得する。
    if (disconnected) {
      disconnected = false;
      loadSession();
      handlers.reconnected();
    }
  });
  source.addEventListener("error", () => {
    disconnected = true;
    if (!state.stopped) {
      showNotice("サーバーに接続できません。lr open で再開できます。");
    }
  });
  source.addEventListener("agent", (event) => {
    renderAgentState(JSON.parse(event.data).waitingRepositories);
  });
  source.addEventListener("pull", (event) => handlers.pull?.(JSON.parse(event.data)));
  source.addEventListener("changes", (event) => handlers.changes?.(JSON.parse(event.data)));
  return source;
}

function setupServerStop(events) {
  document.getElementById("server-stop").addEventListener("click", async () => {
    if (!confirm("サーバーを終了しますか？\nPR とステータスは保存されているので、lr open で再開できます。")) { return; }
    try {
      await api("/api/ui/shutdown", { method: "POST" });
      state.stopped = true;
      events.close();
      showNotice("サーバーを終了しました。lr open で再開できます。");
    } catch (error) {
      showError(error);
    }
  });
}

function formatDate(value) {
  return new Date(value).toLocaleString("ja-JP", { dateStyle: "short", timeStyle: "short" });
}

function createBranchPair(pull) {
  const pair = document.createElement("span");
  pair.className = "branch-pair";
  const base = document.createElement("span");
  base.className = "branch-name";
  base.textContent = pull.base;
  const arrow = document.createElement("span");
  arrow.className = "range-arrow";
  arrow.textContent = "←";
  const head = document.createElement("span");
  head.className = "branch-name";
  head.textContent = pull.head;
  pair.append(base, arrow, head);
  pair.title = `${pull.head} を ${pull.base} に向けた PR`;
  return pair;
}

// ---- PR 一覧 ----

async function loadPulls() {
  try {
    const response = await api("/api/ui/pulls");
    state.pulls = response.pulls;
    renderPullList();
  } catch (error) {
    showError(error);
  }
}

function renderPullList() {
  const counts = { Active: 0, Archived: 0 };
  for (const pull of state.pulls) { counts[pull.state] += 1; }
  for (const tab of document.querySelectorAll(".list-tab")) {
    const tabState = tab.dataset.state;
    tab.textContent = `${tabState === "Active" ? "アクティブ" : "アーカイブ済み"} ${counts[tabState]}`;
    tab.classList.toggle("is-current", tabState === state.listState);
    tab.setAttribute("aria-pressed", String(tabState === state.listState));
  }

  const pulls = state.pulls.filter((pull) => pull.state === state.listState);
  if (pulls.length === 0) {
    const message = document.createElement("p");
    message.className = "pull-list-empty";
    message.textContent = state.listState === "Active"
      ? "PR はまだありません。Claude Code に「PR 出して」と頼むと起票されます。"
      : "アーカイブ済みの PR はありません。";
    elements.pullList.replaceChildren(message);
    return;
  }

  // リポジトリごとにまとめ、リポジトリの中は更新日時の新しい順。リポジトリは一番新しい PR の順。
  const groups = new Map();
  for (const pull of [...pulls].sort((left, right) => right.updatedAt.localeCompare(left.updatedAt))) {
    if (!groups.has(pull.repositoryKey)) { groups.set(pull.repositoryKey, []); }
    groups.get(pull.repositoryKey).push(pull);
  }
  const fragment = document.createDocumentFragment();
  for (const group of groups.values()) {
    const section = document.createElement("section");
    section.className = "repository-group";
    const heading = document.createElement("h2");
    heading.className = "repository-heading";
    heading.textContent = group[0].repository;
    if (group[0].repositoryMissing) {
      const missing = document.createElement("span");
      missing.className = "repository-missing";
      missing.textContent = "リポジトリが見つかりません";
      heading.append(missing);
    }
    const list = document.createElement("ul");
    list.className = "pull-rows";
    for (const pull of group) { list.append(createPullRow(pull)); }
    section.append(heading, list);
    fragment.append(section);
  }
  elements.pullList.replaceChildren(fragment);
}

function createPullRow(pull) {
  const li = document.createElement("li");
  const link = document.createElement("a");
  link.className = "pull-row";
  link.href = `/pulls/${encodeURIComponent(pull.id)}`;
  const id = document.createElement("span");
  id.className = "pull-id";
  id.textContent = pull.id;
  const title = document.createElement("span");
  title.className = "pull-row-title";
  title.textContent = pull.title;
  const updated = document.createElement("span");
  updated.className = "pull-row-updated";
  updated.textContent = formatDate(pull.updatedAt);
  updated.title = "最後に更新した日時";
  link.append(id, title, createBranchPair(pull), updated);
  li.append(link);
  return li;
}

function initPullList() {
  document.getElementById("pull-list-page").hidden = false;
  for (const tab of document.querySelectorAll(".list-tab")) {
    tab.addEventListener("click", () => {
      state.listState = tab.dataset.state;
      // 詳細から戻ったときに同じタブを開けるよう、アーカイブ済みのタブは URL に残す。
      history.replaceState(null, "", state.listState === "Archived" ? "/#archived" : "/");
      renderPullList();
    });
  }
  const events = connectEvents({
    reconnected: loadPulls,
    pull: loadPulls,
  });
  setupServerStop(events);
  document.addEventListener("visibilitychange", () => {
    if (document.visibilityState === "visible" && !state.stopped) { loadPulls(); }
  });
  loadPulls();
}

// ---- PR 詳細 ----

async function loadPull() {
  try {
    const previousState = state.pull?.state;
    state.pull = await api(pullApi(""));
    renderPullHeader();
    renderAgentState(state.waitingRepositories);
    // アーカイブ（または戻し）で読み取り専用が切り替わったら、差分の操作の出し分けを作り直す。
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
}

function renderPullHeader() {
  const pull = state.pull;
  document.getElementById("pull-id").textContent = pull.id;
  document.getElementById("pull-title").textContent = pull.title;
  document.getElementById("pull-repository").textContent = pull.repository;
  document.getElementById("branch-pair").replaceWith(Object.assign(createBranchPair(pull), { id: "branch-pair" }));
  document.title = `${pull.title} - LocalReview`;
  // アーカイブ済みの PR からは、アーカイブ済みのタブに戻る。
  document.getElementById("back-link").href = pull.state === "Archived" ? "/#archived" : "/";
  const archived = pull.state === "Archived";
  document.getElementById("archived-notice").hidden = !archived;
  const archiveButton = document.getElementById("pull-archive");
  archiveButton.textContent = archived ? "アーカイブから戻す" : "アーカイブ";
  archiveButton.title = archived
    ? "アクティブに戻して、ステータスを変更できるようにする"
    : "見終わった PR をアーカイブする。読み取り専用になり、Claude Code に伝わる";
  elements.pullBody.replaceChildren(pull.body
    ? renderMarkdown(pull.body)
    : Object.assign(document.createElement("p"), { className: "pull-body-empty", textContent: "Description はありません。" }));
}

/** タブは URL のハッシュで持つ。#files か #file=... ならファイル、それ以外は概要。 */
function currentTab() {
  return /^#files?($|=)/.test(location.hash) ? "files" : "overview";
}

function showTab(tab) {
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
}

function chooseTab(tab) {
  showTab(tab);
  if (tab === "files") {
    updateLocationHash();
  } else {
    history.replaceState(null, "", location.pathname);
  }
}

async function initPullPage() {
  document.getElementById("pull-page").hidden = false;
  const pull = await loadPull();
  // URL にファイルの指定がなければ、最後に開いたファイル（サーバーの再起動前のものを含む）から始める。
  state.selectedPath = pathFromHash() ?? pull?.lastFile ?? null;
  const events = connectEvents({
    reconnected: () => {
      loadPull();
      if (state.filesLoaded) { loadChanges(); }
    },
    pull: (data) => {
      if (data.pullId === state.pullId) { loadPull(); }
    },
    changes: (data) => {
      if (data.pullId === state.pullId && state.filesLoaded) { refreshChanges(); }
    },
  });
  setupServerStop(events);

  for (const button of document.querySelectorAll(".pull-tab")) {
    button.addEventListener("click", () => chooseTab(button.dataset.tab));
  }
  const archiveButton = document.getElementById("pull-archive");
  archiveButton.addEventListener("click", async () => {
    const action = isReadOnly() ? "unarchive" : "archive";
    archiveButton.disabled = true;
    try {
      await api(pullApi(`/${action}`), { method: "POST" });
      await loadPull();
    } catch (error) {
      showError(error);
    } finally {
      archiveButton.disabled = false;
    }
  });
  document.getElementById("range-reset").addEventListener("click", async () => {
    try {
      state.range = await api(pullApi("/range/reset"), { method: "POST" });
      renderRange();
      await loadChanges();
    } catch (error) {
      showError(error);
    }
  });
  setupStatusMenu();
  applyLayout();
  setupFileListResizer();
  setupChangeMap();
  setupFoldToggle();
  setupViewModeSelector();
  document.getElementById("reload").addEventListener("click", () => {
    loadChanges();
  });
  document.addEventListener("visibilitychange", () => {
    if (document.visibilityState === "visible" && !state.stopped) {
      loadPull();
      if (state.filesLoaded) { loadChanges(); }
    }
  });

  showTab(currentTab());
}

function init() {
  loadSession();
  if (route.page === "pull") {
    initPullPage();
  } else {
    initPullList();
  }
}

init();
