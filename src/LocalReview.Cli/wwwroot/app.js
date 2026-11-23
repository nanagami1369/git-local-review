"use strict";

/** 変更のない行が続くとき、変更箇所の前後に残す行数。 */
const FOLD_CONTEXT = 3;
/** これより長く変更のない行が続くときに折りたたむ。 */
const FOLD_MIN_LINES = 8;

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
  openThreads: {},
  selectedPath: null,
  lastFileJson: null,
  /** 最後に読み込んだ変更一覧（changes のレスポンス）の JSON。内容が変わったときだけ一覧を作り直すために使う。 */
  lastChangesJson: null,
  /** 作業ツリーの変更を受けて再取得している最中か。 */
  refreshing: false,
  /** 再取得している最中に、次の変更イベントが届いたか。 */
  refreshQueued: false,
  /** 表示中のファイルの差分とスレッド（file のレスポンス）。 */
  view: null,
  /** 表示中のファイルのハイライト結果（highlightView の戻り値）。ハイライトしないファイルは null。 */
  highlightedLines: null,
  /** 行範囲の選択。{ path, side: "old" | "new", anchor, start, end }。 */
  selection: null,
  /** 書きかけの本文。キーはコメント欄ごと（data-draft-key）。再描画しても消えないようにここに残す。 */
  drafts: new Map(),
  /** マーカーから個別に開いた解決済みスレッドの ID。 */
  expandedThreads: new Set(),
  /** 解決済みのスレッドをすべて表示するか（ファイルヘッダーのトグル）。 */
  showResolved: false,
  /** 次の描画で、メッセージ欄を最新まで送るスレッドの ID。ユーザーが返信した直後に使う。 */
  scrollToLatest: new Set(),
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

  const threads = document.createElement("span");
  threads.className = "file-item-threads";
  const openThreads = state.openThreads[file.path] ?? 0;
  if (openThreads > 0) {
    threads.textContent = `💬${openThreads}`;
    threads.title = `未解決のスレッド ${openThreads} 件`;
  }
  button.append(badge, name, threads, stats);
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
  const language = view.file.isBinary ? null : languageOf(view.file.change.path);
  let result = null;
  if (language) {
    result = {};
    for (const side of ["old", "new"]) {
      const cells = view.file.rows.filter((row) => !row.isGap).map((row) => row[SIDES[side].cell]).filter((cell) => cell);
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

const SIDES = { old: { api: "Old", label: "変更前", cell: "left" }, new: { api: "New", label: "変更後", cell: "right" } };

function sideKey(apiSide) {
  return apiSide === "Old" ? "old" : "new";
}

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
      number.dataset.side = side;
      number.dataset.line = String(cell.number);
      if (!isReadOnly()) { number.classList.add("is-selectable"); }
      const highlighted = state.highlightedLines?.[side]?.get(cell.number);
      if (highlighted) {
        code.append(highlighted.cloneNode(true));
      } else {
        code.textContent = cell.text;
      }
      const resolved = resolvedMarkers.get(`${side}:${cell.number}`);
      if (resolved) { number.prepend(createResolvedMarker(resolved)); }
    }
    tr.append(number, code);
  }
  return tr;
}

/** 非表示の解決済みスレッドを、行番号のキー（"new:12" など）ごとに持つ。createTable で作り直す。 */
let resolvedMarkers = new Map();

/** 非表示の解決済みスレッドがあることを示す行番号横のマーカー。クリックでその場に展開する。 */
function createResolvedMarker(items) {
  const marker = document.createElement("button");
  marker.type = "button";
  marker.className = "resolved-marker";
  marker.textContent = "✓";
  marker.title = `解決済みのスレッド ${items.map((item) => item.thread.id).join(", ")}（クリックで表示）`;
  marker.addEventListener("click", (event) => {
    event.stopPropagation();
    items.forEach((item) => state.expandedThreads.add(item.thread.id));
    rerenderFile();
  });
  return marker;
}

/** 解決済みのスレッドを表示するか。ヘッダーのトグルか、マーカーから個別に開いたときに表示する。 */
function isThreadVisible(item) {
  return !item.thread.resolved || state.showResolved || state.expandedThreads.has(item.thread.id);
}

/** 表示中のファイルを、スクロール位置と書きかけの欄を保ったまま再描画する。 */
function rerenderFile() {
  if (!state.view) { return; }
  const scrollTop = elements.diffView.scrollTop;
  rerenderKeepingFocus(() => renderFile(state.view));
  elements.diffView.scrollTop = scrollTop;
}

/** 行に付いているスレッドのアンカーキー（"old:12" など）。 */
function rowAnchorKeys(row) {
  const keys = [];
  if (row.left) { keys.push(`old:${row.left.number}`); }
  if (row.right) { keys.push(`new:${row.right.number}`); }
  return keys;
}

function isUnchanged(row) {
  return !row.isGap && row.left?.kind === "Context" && row.right?.kind === "Context";
}

/**
 * 変更のない行が長く続く区間を折りたたみ、[{ rows } | { folded: rows }] の並びにする。
 * keep が true を返す行（スレッドや選択のある行）は折りたたまない。
 */
function foldRows(rows, keep) {
  const segments = [];
  const foldable = (row) => isUnchanged(row) && !keep(row);
  let index = 0;
  while (index < rows.length) {
    if (!foldable(rows[index])) {
      segments.push({ rows: [rows[index]] });
      index++;
      continue;
    }
    let end = index;
    while (end < rows.length && foldable(rows[end])) { end++; }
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

function createFoldRow(folded) {
  const tr = document.createElement("tr");
  tr.className = "diff-fold";
  const td = document.createElement("td");
  td.colSpan = 4;
  const button = document.createElement("button");
  button.type = "button";
  button.className = "diff-fold-expand";
  button.textContent = `⋯ 変更のない ${folded.length} 行を表示`;
  button.addEventListener("click", () => {
    const fragment = document.createDocumentFragment();
    folded.forEach((row) => fragment.append(createRow(row)));
    tr.replaceWith(fragment);
    highlightSelection();
  });
  td.append(button);
  tr.append(td);
  return tr;
}

function createGapRow() {
  const tr = document.createElement("tr");
  tr.className = "diff-gap";
  const td = document.createElement("td");
  td.colSpan = 4;
  td.textContent = "⋯";
  tr.append(td);
  return tr;
}

/** 左右の半分に分かれた行（スレッドやコメント欄を置く）。 */
function createSplitRow(css, oldContent, newContent) {
  const tr = document.createElement("tr");
  tr.className = css;
  for (const [content, position] of [[oldContent, "is-left"], [newContent, "is-right"]]) {
    const td = document.createElement("td");
    td.colSpan = 2;
    td.className = `split-cell ${position}`;
    if (content) { td.append(content); }
    tr.append(td);
  }
  return tr;
}

function renderFile(view) {
  const file = view.file;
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
  const resolvedCount = view.threads.filter((item) => item.thread.resolved).length;
  if (resolvedCount > 0) {
    const toggle = createActionButton(state.showResolved ? `解決済み ${resolvedCount} 件を隠す` : `解決済み ${resolvedCount} 件を表示`, "resolved-toggle");
    toggle.setAttribute("aria-pressed", String(state.showResolved));
    toggle.addEventListener("click", () => {
      state.showResolved = !state.showResolved;
      state.expandedThreads.clear();
      rerenderFile();
    });
    header.append(toggle);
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

  const outdated = view.threads.filter((item) => item.isOutdated && isThreadVisible(item));
  if (outdated.length > 0) {
    fragment.append(createOutdatedSection(outdated));
  }

  if (file.isBinary) {
    fragment.append(createMessage("バイナリファイルのため、差分は表示しません。"));
  } else if (file.rows.length === 0) {
    fragment.append(createMessage("行の変更はありません。"));
  } else {
    state.highlightedLines = highlightView(view);
    const frame = document.createElement("div");
    frame.className = "diff-table-frame";
    frame.append(createTable(file.rows, view.threads.filter((item) => !item.isOutdated)), createDiffResizer());
    diffFrameObserver.disconnect();
    diffFrameObserver.observe(frame);
    fragment.append(frame);
  }
  elements.diffView.replaceChildren(fragment);
  placeCommentForm();
  highlightSelection();
}

function createOutdatedSection(items) {
  const section = document.createElement("section");
  section.className = "outdated-threads";
  const heading = document.createElement("h2");
  heading.className = "outdated-threads-heading";
  heading.textContent = `古いコードへのコメント（${items.length}）`;
  const note = document.createElement("p");
  note.className = "outdated-threads-note";
  note.textContent = "コメントした行の内容が今の差分と違うため、ここにまとめています。";
  section.append(heading, note, ...items.map((item) => createThreadBox(item)));
  return section;
}

function createMessage(text) {
  const p = document.createElement("p");
  p.className = "diff-message";
  p.textContent = text;
  return p;
}

function createTable(rows, anchoredThreads) {
  const table = document.createElement("table");
  table.className = "side-by-side";
  const colgroup = document.createElement("colgroup");
  for (const css of ["line-number-column", "code-column is-left", "line-number-column", "code-column is-right"]) {
    const col = document.createElement("col");
    col.className = css;
    colgroup.append(col);
  }
  const thead = document.createElement("thead");
  const headRow = document.createElement("tr");
  headRow.className = "side-header";
  for (const item of sideItems()) {
    const th = document.createElement("th");
    th.colSpan = 2;
    renderPoint(th, item);
    headRow.append(th);
  }
  thead.append(headRow);

  // スレッドは対象範囲の最後の行の下に置く。非表示の解決済みスレッドは行番号横のマーカーにする。
  const anchors = new Map();
  resolvedMarkers = new Map();
  for (const item of anchoredThreads) {
    const key = `${sideKey(item.thread.side)}:${item.location.endLine}`;
    const target = isThreadVisible(item) ? anchors : resolvedMarkers;
    target.set(key, [...(target.get(key) ?? []), item]);
  }
  const selection = currentSelection();
  const keep = (row) => rowAnchorKeys(row).some((key) => anchors.has(key))
    || (selection && row[SIDES[selection.side].cell]
      && row[SIDES[selection.side].cell].number >= selection.start
      && row[SIDES[selection.side].cell].number <= selection.end);

  const tbody = document.createElement("tbody");
  for (const segment of foldRows(rows, keep)) {
    if (segment.folded) {
      tbody.append(createFoldRow(segment.folded));
      continue;
    }
    for (const row of segment.rows) {
      if (row.isGap) {
        tbody.append(createGapRow());
        continue;
      }
      tbody.append(createRow(row));
      const oldThreads = row.left ? anchors.get(`old:${row.left.number}`) : null;
      const newThreads = row.right ? anchors.get(`new:${row.right.number}`) : null;
      if (oldThreads || newThreads) {
        tbody.append(createSplitRow("thread-row", createThreadStack(oldThreads), createThreadStack(newThreads)));
      }
    }
  }
  tbody.addEventListener("mousedown", onLineMouseDown);
  tbody.addEventListener("mouseover", onLineMouseOver);
  table.append(colgroup, thead, tbody);
  return table;
}

function createThreadStack(items) {
  if (!items) { return null; }
  const stack = document.createElement("div");
  stack.className = "thread-stack";
  stack.append(...items.map((item) => createThreadBox(item)));
  return stack;
}

// ---- 書きかけの本文（F5 で消えないようにタブの中に残す） ----

const DRAFTS_STORAGE_KEY = "lr.drafts";

/**
 * 書きかけの本文と、それを書いていた行範囲の選択を sessionStorage に残す。
 * タブを閉じると消える。サーバーの再起動後は別のタブ（別のオリジン）になるので引き継がない。
 */
function saveDrafts() {
  const selection = state.selection && state.drafts.has(draftKeyOf(state.selection)) ? state.selection : null;
  try {
    sessionStorage.setItem(DRAFTS_STORAGE_KEY, JSON.stringify({ drafts: [...state.drafts], selection }));
  } catch { /* ストレージが使えなければ残さない */ }
}

function restoreDrafts() {
  try {
    const saved = JSON.parse(sessionStorage.getItem(DRAFTS_STORAGE_KEY) ?? "null");
    if (!saved) { return; }
    state.drafts = new Map(saved.drafts ?? []);
    state.selection = saved.selection ?? null;
  } catch { /* 壊れていれば捨てる */ }
}

// ---- 行範囲の選択 ----

const lineDrag = { active: false };

/** 今表示しているファイルの選択。別のファイルの選択は無視する。 */
function currentSelection() {
  return state.selection && state.selection.path === state.selectedPath ? state.selection : null;
}

function onLineMouseDown(event) {
  const cell = event.target.closest(".line-number.is-selectable");
  if (!cell || event.button !== 0 || event.target.closest(".resolved-marker")) { return; }
  event.preventDefault();
  const side = cell.dataset.side;
  const line = Number(cell.dataset.line);
  const previous = currentSelection();
  const anchor = event.shiftKey && previous && previous.side === side ? previous.anchor : line;
  setSelection({ path: state.selectedPath, side, anchor, start: Math.min(anchor, line), end: Math.max(anchor, line) });
  lineDrag.active = true;
}

function onLineMouseOver(event) {
  if (!lineDrag.active) { return; }
  const cell = event.target.closest(".line-number.is-selectable");
  const selection = currentSelection();
  if (!cell || !selection || cell.dataset.side !== selection.side) { return; }
  const line = Number(cell.dataset.line);
  setSelection({ ...selection, start: Math.min(selection.anchor, line), end: Math.max(selection.anchor, line) }, false);
}

document.addEventListener("mouseup", () => {
  if (!lineDrag.active) { return; }
  lineDrag.active = false;
  placeCommentForm();
  elements.diffView.querySelector(".comment-form textarea")?.focus();
});

function setSelection(selection, withForm = true) {
  state.selection = selection;
  saveDrafts();
  highlightSelection();
  if (withForm) { placeCommentForm(); }
}

function clearSelection() {
  state.selection = null;
  saveDrafts();
  highlightSelection();
  placeCommentForm();
}

function highlightSelection() {
  elements.diffView.querySelectorAll(".is-selected-line").forEach((cell) => cell.classList.remove("is-selected-line"));
  const selection = currentSelection();
  if (!selection) { return; }
  elements.diffView.querySelectorAll(`.line-number[data-side="${selection.side}"]`).forEach((cell) => {
    const line = Number(cell.dataset.line);
    if (line >= selection.start && line <= selection.end) {
      cell.classList.add("is-selected-line");
      cell.nextElementSibling?.classList.add("is-selected-line");
    }
  });
}

function draftKeyOf(selection) {
  return `new:${selection.path}:${selection.side}:${selection.start}:${selection.end}`;
}

/** 選択した範囲の最後の行の下（その行のスレッドの後）にコメント欄を置く。 */
function placeCommentForm() {
  elements.diffView.querySelector(".comment-form-row")?.remove();
  const selection = currentSelection();
  if (!selection || lineDrag.active) { return; }
  const endCell = elements.diffView.querySelector(`.line-number[data-side="${selection.side}"][data-line="${selection.end}"]`);
  if (!endCell) { return; }
  let after = endCell.closest("tr");
  while (after.nextElementSibling?.classList.contains("thread-row")) { after = after.nextElementSibling; }

  const form = document.createElement("form");
  form.className = "comment-form";
  const caption = document.createElement("p");
  caption.className = "comment-form-caption";
  const lines = selection.start === selection.end ? `${selection.start} 行目` : `${selection.start}〜${selection.end} 行目`;
  caption.textContent = `${SIDES[selection.side].label}の ${lines}にコメント`;
  const draftKey = draftKeyOf(selection);
  const textarea = createDraftTextarea(draftKey, "Claude への質問や指摘を書く（Ctrl+Enter で送信）");
  const actions = document.createElement("div");
  actions.className = "thread-actions";
  const submit = createActionButton("コメント", "is-primary");
  submit.type = "submit";
  const cancel = createActionButton("キャンセル");
  cancel.addEventListener("click", () => {
    state.drafts.delete(draftKey);
    saveDrafts();
    clearSelection();
  });
  actions.append(submit, cancel);
  form.append(caption, textarea, actions);
  form.addEventListener("submit", async (event) => {
    event.preventDefault();
    await createThread(selection, textarea.value, submit);
  });
  form.addEventListener("keydown", (event) => {
    if (event.key === "Escape") {
      event.preventDefault();
      clearSelection();
    }
  });

  const row = selection.side === "old" ? createSplitRow("comment-form-row", form, null) : createSplitRow("comment-form-row", null, form);
  after.after(row);
}

async function createThread(selection, body, button) {
  if (!body.trim()) { return; }
  button.disabled = true;
  try {
    await api(pullApi("/threads"), {
      method: "POST",
      body: JSON.stringify({ path: selection.path, side: SIDES[selection.side].api, startLine: selection.start, endLine: selection.end, body }),
    });
    state.drafts.delete(draftKeyOf(selection));
    state.selection = null;
    saveDrafts();
    await loadChanges();
  } catch (error) {
    showError(error);
    button.disabled = false;
  }
}

// ---- スレッド ----

function createActionButton(text, css = "") {
  const button = document.createElement("button");
  button.type = "button";
  button.className = `thread-action ${css}`.trim();
  button.textContent = text;
  return button;
}

/** 書きかけの本文を state.drafts に残すテキスト欄。Ctrl+Enter でフォームを送る。 */
function createDraftTextarea(draftKey, placeholder) {
  const textarea = document.createElement("textarea");
  textarea.className = "thread-input";
  textarea.name = "body";
  textarea.rows = 3;
  textarea.placeholder = placeholder;
  textarea.dataset.draftKey = draftKey;
  textarea.value = state.drafts.get(draftKey) ?? "";
  textarea.addEventListener("input", () => {
    if (textarea.value) {
      state.drafts.set(draftKey, textarea.value);
      saveDrafts();
    } else {
      state.drafts.delete(draftKey);
      saveDrafts();
    }
  });
  textarea.addEventListener("keydown", (event) => {
    if (event.key === "Enter" && (event.ctrlKey || event.metaKey)) {
      event.preventDefault();
      textarea.form?.requestSubmit();
    }
  });
  return textarea;
}

function linesText(start, end) {
  return start === end ? `${start} 行目` : `${start}〜${end} 行目`;
}

/** 行の追加・削除でずれて、コメントした時とは別の行に付け直したスレッドか。 */
function isMoved(item) {
  return item.location && item.location.startLine !== item.thread.startLine;
}

/** スレッドの行範囲の表示。付け直したスレッドは今の位置を出し、コメントした時の位置を添える。 */
function lineRangeText(item) {
  const thread = item.thread;
  const side = SIDES[sideKey(thread.side)].label;
  const location = item.location ?? thread;
  const text = `${side} ${linesText(location.startLine, location.endLine)}`;
  return isMoved(item) ? `${text}（移動: 元 ${linesText(thread.startLine, thread.endLine)}）` : text;
}

function createThreadBox(item) {
  const thread = item.thread;
  const box = document.createElement("article");
  box.className = "thread";
  box.dataset.threadId = thread.id;
  if (thread.resolved) { box.classList.add("is-resolved"); }

  const header = document.createElement("header");
  header.className = "thread-header";
  const id = document.createElement("span");
  id.className = "thread-id";
  id.textContent = thread.id;
  const range = document.createElement("span");
  range.className = "thread-range";
  range.textContent = lineRangeText(item);
  if (isMoved(item)) {
    range.title = `コメントしたあとに行がずれたため、今の位置に付け直しています（コメント時: ${linesText(thread.startLine, thread.endLine)}）`;
  }
  header.append(id, range);
  const last = thread.messages[thread.messages.length - 1];
  if (thread.resolved) {
    header.append(createThreadBadge("解決済み", "is-resolved"));
  } else if (last?.author === "Human") {
    // 最後の Claude の返信より後のユーザーのメッセージが1件でも配信済みなら、Claude は対応中。
    // Claude の返信作業中（lr wait 停止中）に追記したメッセージは、次の受信まで未配信のまま残る。
    const lastAgentIndex = thread.messages.map((message) => message.author).lastIndexOf("Agent");
    const pending = thread.messages.slice(lastAgentIndex + 1);
    const deliveredCount = pending.filter((message) => message.deliveredToAgent).length;
    const undeliveredCount = pending.length - deliveredCount;
    if (deliveredCount === 0) {
      header.append(createThreadBadge("Claude に未配信", "is-undelivered", "lr wait が待機していないため、まだ Claude に届いていません。"));
    } else {
      header.append(createWorkingBadge());
      if (undeliveredCount > 0) {
        header.append(createThreadBadge(`未配信 ${undeliveredCount} 件`, "is-undelivered", "Claude が今の返信を終えたあとに届きます。"));
      }
    }
  }
  // マーカーから個別に開いた解決済みスレッドは、ここから再び隠せる。ヘッダーのトグルで全件表示中は出さない。
  if (thread.resolved && !state.showResolved) {
    const hide = createActionButton("隠す", "is-toggle");
    hide.addEventListener("click", () => {
      state.expandedThreads.delete(thread.id);
      rerenderFile();
    });
    header.append(hide);
  }
  box.append(header);

  if (item.isOutdated) {
    const code = document.createElement("pre");
    code.className = "thread-code";
    code.textContent = thread.codeSnapshot.join("\n");
    box.append(code);
  }

  // 最初のメッセージ（何についてのスレッドか）は常に見えるよう固定し、2件目以降をスクロール欄に入れる。
  const [opening, ...replies] = thread.messages;
  const openingList = document.createElement("ol");
  openingList.className = "thread-opening";
  if (opening) { openingList.append(createMessageItem(opening)); }
  box.append(openingList);
  if (replies.length > 0) {
    const hiddenNote = document.createElement("p");
    hiddenNote.className = "thread-hidden-note";
    hiddenNote.hidden = true;
    const messages = document.createElement("ol");
    messages.className = "thread-messages";
    messages.append(...replies.map(createMessageItem));
    messages.addEventListener("scroll", () => updateHiddenNote(messages, hiddenNote));
    box.append(hiddenNote, messages);
  }

  // アーカイブ済みの PR は読み取り専用なので、返信や解決の操作を出さない。
  if (isReadOnly()) { return box; }

  if (thread.resolved) {
    const actions = document.createElement("div");
    actions.className = "thread-actions";
    const reopen = createActionButton("再開");
    reopen.addEventListener("click", () => changeThread(`/api/ui/threads/${thread.id}/reopen`, reopen));
    actions.append(reopen);
    box.append(actions);
    return box;
  }

  const form = document.createElement("form");
  form.className = "thread-reply";
  const draftKey = `reply:${thread.id}`;
  const textarea = createDraftTextarea(draftKey, "返信（Ctrl+Enter で送信）");
  textarea.rows = 2;
  const actions = document.createElement("div");
  actions.className = "thread-actions";
  const send = createActionButton("返信", "is-primary");
  send.type = "submit";
  const resolve = createActionButton("解決");
  resolve.addEventListener("click", () => changeThread(`/api/ui/threads/${thread.id}/resolve`, resolve));
  actions.append(send, resolve);
  form.append(textarea, actions);
  form.addEventListener("submit", async (event) => {
    event.preventDefault();
    if (!textarea.value.trim()) { return; }
    send.disabled = true;
    try {
      await api(`/api/ui/threads/${thread.id}/messages`, { method: "POST", body: JSON.stringify({ body: textarea.value }) });
      state.drafts.delete(draftKey);
      saveDrafts();
      state.scrollToLatest.add(thread.id);
      await loadFile();
    } catch (error) {
      showError(error);
      send.disabled = false;
    }
  });
  box.append(form);
  return box;
}

function createMessageItem(message) {
  const li = document.createElement("li");
  li.className = `thread-message ${message.author === "Agent" ? "is-agent" : "is-human"}`;
  const author = document.createElement("span");
  author.className = "thread-author";
  author.textContent = message.author === "Agent" ? "Claude" : "あなた";
  const body = document.createElement("div");
  body.className = "thread-body";
  body.append(renderMarkdown(message.body));
  li.append(author, body);
  return li;
}

/** スクロール欄の上に隠れているメッセージの件数を出す。隠れていなければ表示しない。 */
function updateHiddenNote(list, note) {
  const hidden = [...list.children].filter((item) => item.offsetTop + item.offsetHeight <= list.scrollTop + 1).length;
  note.hidden = hidden === 0;
  note.textContent = `途中 ${hidden} 件（スクロールで表示）`;
}

function createThreadBadge(text, css, title = "") {
  const badge = document.createElement("span");
  badge.className = `thread-badge ${css}`;
  badge.textContent = text;
  if (title) { badge.title = title; }
  return badge;
}

/** Claude が対応中であることを示すバッジ。点が順に明滅して、処理が進んでいることを表す。 */
function createWorkingBadge() {
  const badge = createThreadBadge("Claude が対応中", "is-working", "Claude に届いています。返信を待っています。");
  const dots = document.createElement("span");
  dots.className = "working-dots";
  dots.setAttribute("aria-hidden", "true");
  for (let i = 0; i < 3; i++) {
    dots.append(document.createElement("span"));
  }
  badge.append(dots);
  return badge;
}

async function changeThread(path, button) {
  button.disabled = true;
  try {
    await api(path, { method: "POST" });
    await loadChanges();
  } catch (error) {
    showError(error);
    button.disabled = false;
  }
}

/**
 * 本文の Markdown のうち、段落、箇条書き（- / * と 1. の番号付き）、太字（**）、インラインコード、コードブロックだけを表示に反映する。
 * rich を指定すると（PR の Description）、見出し（#）とリンク（[文字](URL)）も反映する。リンクは http / https だけを有効にする。
 * HTML は解釈せず、すべて文字として扱う。
 */
function renderMarkdown(text, { rich = false } = {}) {
  const fragment = document.createDocumentFragment();
  const parts = text.split(/^```[^\n]*\n?/m);
  parts.forEach((part, index) => {
    if (index % 2 === 1) {
      const pre = document.createElement("pre");
      pre.className = "thread-code";
      pre.textContent = part.replace(/\n$/, "");
      fragment.append(pre);
      return;
    }
    for (const block of part.split(/\n\s*\n/)) {
      if (block.trim()) { appendMarkdownBlock(fragment, block.trim().split("\n"), rich); }
    }
  });
  return fragment;
}

/** 空行で区切られた1ブロックを、見出しは h、連続する箇条書きの行は ul / ol、それ以外は改行付きの p にして追加する。 */
function appendMarkdownBlock(container, lines, rich) {
  let paragraph = null;
  let list = null;
  for (const line of lines) {
    const heading = rich ? /^(#{1,6})\s+(.*)$/.exec(line) : null;
    if (heading) {
      paragraph = null;
      list = null;
      // ページの見出し（h1）より下の階層にする。
      const element = document.createElement(`h${Math.min(heading[1].length + 1, 6)}`);
      appendInlineMarkdown(element, heading[2], rich);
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
      appendInlineMarkdown(li, item[1], rich);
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
    appendInlineMarkdown(paragraph, line, rich);
  }
}

/** 1行の中のインラインコードと太字（rich ならリンクも）を反映して追加する。 */
function appendInlineMarkdown(container, line, rich) {
  const pattern = rich ? /(`[^`]+`|\*\*[^*]+\*\*|\[[^\]]+\]\([^)\s]+\))/ : /(`[^`]+`|\*\*[^*]+\*\*)/;
  for (const piece of line.split(pattern)) {
    const link = rich ? /^\[([^\]]+)\]\(([^)\s]+)\)$/.exec(piece) : null;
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

/** 表の幅が変わったら（ウィンドウやファイル一覧の幅の変更）左右の幅を計算し直す。 */
const diffFrameObserver = new ResizeObserver(() => updateDiffColumns());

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
    state.view = null;
    elements.diffView.replaceChildren(createMessage(state.files.length ? "左の一覧からファイルを選んでください。" : "この範囲に変更はありません。"));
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
    state.view = view;
    rerenderKeepingFocus(() => renderFile(view));
    elements.diffView.scrollTop = scrollTop;
  } catch (error) {
    showError(error);
  }
}

/** 再描画しても、書きかけの欄のフォーカスとカーソル位置を保つ。 */
/** 再描画しても、書きかけの欄のフォーカスとカーソル位置、スレッドのスクロール位置を保つ。 */
function rerenderKeepingFocus(render) {
  const active = document.activeElement;
  const draftKey = active?.dataset?.draftKey;
  const caret = draftKey ? [active.selectionStart, active.selectionEnd] : null;
  const scrolls = captureThreadScrolls();
  render();
  restoreThreadScrolls(scrolls);
  if (!draftKey) { return; }
  const textarea = elements.diffView.querySelector(`textarea[data-draft-key="${CSS.escape(draftKey)}"]`);
  if (textarea) {
    textarea.focus({ preventScroll: true });
    textarea.setSelectionRange(caret[0], caret[1]);
  }
}

/** スレッドごとのメッセージ欄のスクロール位置と、一番下を見ていたかを記録する。 */
function captureThreadScrolls() {
  const scrolls = new Map();
  elements.diffView.querySelectorAll(".thread").forEach((box) => {
    const list = box.querySelector(".thread-messages");
    if (!list) { return; }
    const atBottom = list.scrollHeight - list.scrollTop - list.clientHeight < 4;
    scrolls.set(box.dataset.threadId, { scrollTop: list.scrollTop, atBottom });
  });
  return scrolls;
}

/**
 * メッセージ欄のスクロール位置を戻す。初めて表示したスレッド、一番下を見ていたスレッド、ユーザーが返信した直後のスレッドは最新のメッセージまで送る。
 * 古いメッセージを読んでいる途中なら、新しい返信が来ても位置を動かさない。
 */
function restoreThreadScrolls(scrolls) {
  elements.diffView.querySelectorAll(".thread").forEach((box) => {
    const list = box.querySelector(".thread-messages");
    if (!list) { return; }
    const id = box.dataset.threadId;
    const previous = scrolls.get(id);
    const toLatest = !previous || previous.atBottom || state.scrollToLatest.has(id);
    list.scrollTop = toLatest ? list.scrollHeight : previous.scrollTop;
    updateHiddenNote(list, box.querySelector(".thread-hidden-note"));
  });
  state.scrollToLatest.clear();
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
    state.openThreads = changes.openThreads ?? {};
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

/** アーカイブ済みの PR は読み取り専用。コメント、返信、解決、ステータスの変更をできなくする。 */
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
    ? "lr wait が待機しています。コメントはすぐ Claude に届きます。"
    : "lr wait が待機していません。コメントは保存され、次に lr wait を起動したときに届きます。";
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
  source.addEventListener("threads", (event) => handlers.threads?.(JSON.parse(event.data)));
  return source;
}

function setupServerStop(events) {
  document.getElementById("server-stop").addEventListener("click", async () => {
    if (!confirm("サーバーを終了しますか？\nPR、コメント、ステータスは保存されているので、lr open で再開できます。")) { return; }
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
  link.append(id, title, createBranchPair(pull));
  if (pull.awaitingHuman > 0) {
    const replies = document.createElement("span");
    replies.className = "pull-row-replies";
    replies.textContent = `💬 ${pull.awaitingHuman}`;
    replies.title = `Claude が返信したスレッドが ${pull.awaitingHuman} 件あります`;
    link.append(replies);
  }
  link.append(updated);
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
    threads: loadPulls,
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
      clearSelection();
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
    ? "アクティブに戻して、コメントやステータスを変更できるようにする"
    : "見終わった PR をアーカイブする。読み取り専用になり、Claude Code に伝わる";
  elements.pullBody.replaceChildren(pull.body
    ? renderMarkdown(pull.body, { rich: true })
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
  restoreDrafts();
  document.addEventListener("keydown", (event) => {
    if (event.key === "Escape" && currentSelection() && !event.target.closest?.("textarea, input")) {
      clearSelection();
    }
  });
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
    threads: (data) => {
      if (data.pullId === state.pullId && data.path === state.selectedPath && state.filesLoaded) { loadFile(); }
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
