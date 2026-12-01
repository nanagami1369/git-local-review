// ファイル一覧（フォルダーのツリー）と、その上の件数の要約。

import { changeLabelOf, createChangeBadge, renderLineStats } from "./change-labels.js";
import { buildTree, collectFiles, fileName, sortedFiles, sortedFolders } from "./file-tree-model.js";
import { registerShortcut } from "./shortcuts.js";
import { createStatusMenu } from "./status-menu.js";
import { STATUSES, countStatuses, statusOf } from "./statuses.js";

const COLLAPSED_STORAGE_KEY = "lr.collapsedFolders";

/** 折りたたんだフォルダーのパスを読む。タブを閉じるまで覚えておく（sessionStorage）。 */
function readCollapsedFolders() {
  try {
    return JSON.parse(sessionStorage.getItem(COLLAPSED_STORAGE_KEY) ?? "[]");
  } catch {
    return [];
  }
}

function saveCollapsedFolders(collapsedFolders) {
  try {
    sessionStorage.setItem(COLLAPSED_STORAGE_KEY, JSON.stringify([...collapsedFolders]));
  } catch { /* 保存できなくても表示には困らない */ }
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

/** 「レビュー済みを畳む」ボタンのアイコン（上下から中央へ寄せる矢印）の SVG 要素を生成する。 */
function createReviewedFoldIcon() {
  const namespace = "http://www.w3.org/2000/svg";
  const svg = document.createElementNS(namespace, "svg");
  svg.setAttribute("class", "reviewed-fold-icon");
  svg.setAttribute("viewBox", "0 0 16 16");
  svg.setAttribute("aria-hidden", "true");
  for (const d of ["M4.5 2.5l3.5 3.5 3.5-3.5", "M4.5 13.5l3.5-3.5 3.5 3.5", "M2 8h12"]) {
    const path = document.createElementNS(namespace, "path");
    path.setAttribute("d", d);
    svg.append(path);
  }
  return svg;
}

/** フォルダーの配下のファイルが、すべて Reviewed か。 */
function isReviewed(folder, statuses) {
  return collectFiles(folder).every((file) => statusOf(statuses, file.path) === "Reviewed");
}

/** ツリーのすべてのフォルダー（子フォルダーの中も含む）を、visit(folder) に渡す。 */
function visitFolders(node, visit) {
  for (const folder of sortedFolders(node)) {
    visit(folder);
    visitFolders(folder, visit);
  }
}

/** ツリーのフォルダーごとに、配下のファイルがすべて Reviewed かを、パスから引けるようにする。 */
function folderReviewStates(files, statuses) {
  const states = new Map();
  visitFolders(buildTree(files), (folder) => {
    states.set(folder.path, isReviewed(folder, statuses));
  });
  return states;
}

/**
 * ファイル一覧を作る。ファイルが選ばれたら onSelect(path)、ステータスが選ばれたら onStatusChange(path, status) を呼ぶ。
 * フォルダーの開閉は一覧の中で持つ。
 * レビューが終わっていないファイルを見えるように残すため、「レビュー済みを畳む」（ボタンとショートカット）で、
 * すべて Reviewed のフォルダーを閉じ、Reviewed でないファイルを含むフォルダーを開く。
 */
export function createFileList({ onSelect, onStatusChange }) {
  const items = document.getElementById("file-items");
  const summary = document.getElementById("file-summary");
  const statusMenu = createStatusMenu({ onChoose: onStatusChange, scrollContainer: items });
  const collapsedFolders = new Set(readCollapsedFolders());
  /** 最後に表示した内容。フォルダーの開閉で描き直すときに使う。 */
  let model = { files: [], statuses: {}, selectedPath: null, isReadOnly: false };
  /** 最後に表示したときに、すべて Reviewed だったフォルダーのパス。Reviewed でなくなったフォルダーを見つけるのに使う。 */
  const reviewedFolders = new Set();

  /** すべて Reviewed のフォルダーを閉じ、それ以外のフォルダーを開く。 */
  const foldReviewed = () => {
    visitFolders(buildTree(model.files), (folder) => {
      if (isReviewed(folder, model.statuses)) {
        collapsedFolders.add(folder.path);
      } else {
        collapsedFolders.delete(folder.path);
      }
    });
    saveCollapsedFolders(collapsedFolders);
    render();
  };

  const reviewedFold = document.createElement("button");
  reviewedFold.type = "button";
  reviewedFold.className = "reviewed-fold";
  reviewedFold.setAttribute("aria-label", "レビュー済みを畳む");
  reviewedFold.append(createReviewedFoldIcon());
  reviewedFold.addEventListener("click", foldReviewed);
  // VS Code の「折りたたむ」（Ctrl+Shift+[）に合わせる。
  const foldShortcut = registerShortcut({ key: ["[", "{"], ctrl: true, shift: true, run: foldReviewed });
  reviewedFold.title = `レビュー済みを畳む：すべて Reviewed のフォルダーを閉じ、残りのあるフォルダーを開く（${foldShortcut}）`;

  const renderSummary = () => {
    const { files, statuses } = model;
    const total = files.reduce(
      (sum, file) => ({ additions: sum.additions + (file.additions ?? 0), deletions: sum.deletions + (file.deletions ?? 0) }),
      { additions: 0, deletions: 0 });
    const totals = document.createElement("span");
    totals.textContent = `${files.length} ファイル　+${total.additions} −${total.deletions}`;
    totals.className = "file-list-totals";
    totals.title = totals.textContent;
    const counts = countStatuses(files, statuses);
    // 件数は一覧のステータスマーカーと同じ記号で短く書き、1行に収める。名前を含む全文はツールチップに出す。
    const progress = document.createElement("span");
    progress.className = "review-progress";
    const parts = [{ status: STATUSES[1], text: `${counts.Reviewed}/${files.length}` }];
    if (counts.Pending) { parts.push({ status: STATUSES[2], text: String(counts.Pending) }); }
    if (counts.Rejected) { parts.push({ status: STATUSES[3], text: String(counts.Rejected) }); }
    for (const part of parts) {
      const count = document.createElement("span");
      count.className = `review-count ${part.status.css}`;
      count.textContent = `${part.status.mark} ${part.text}`;
      progress.append(count);
    }
    progress.title = `Reviewed ${counts.Reviewed}/${files.length}・Pending ${counts.Pending}・Rejected ${counts.Rejected}`;
    reviewedFold.disabled = files.length === 0;
    summary.replaceChildren(totals, progress, reviewedFold);
  };

  const createFolderRow = (folder, depth) => {
    const isCollapsed = collapsedFolders.has(folder.path);
    const li = document.createElement("li");
    const button = document.createElement("button");
    button.type = "button";
    button.className = "folder-item";
    button.style.setProperty("--depth", String(depth));
    button.title = folder.path;
    button.setAttribute("aria-expanded", String(!isCollapsed));

    const name = document.createElement("span");
    name.className = "folder-item-name";
    name.textContent = folder.name;
    const count = document.createElement("span");
    count.className = "folder-item-count";
    const folderFiles = collectFiles(folder);
    const reviewed = folderFiles.filter((file) => statusOf(model.statuses, file.path) === "Reviewed").length;    count.textContent = `${reviewed}/${folderFiles.length}`;
    count.title = `${folderFiles.length} ファイル中 ${reviewed} ファイルが Reviewed`;
    if (reviewed === folderFiles.length) { count.classList.add("is-complete"); }

    button.append(createFolderIcon(isCollapsed), name, count);
    button.addEventListener("click", () => {
      if (collapsedFolders.has(folder.path)) {
        collapsedFolders.delete(folder.path);
      } else {
        collapsedFolders.add(folder.path);
      }
      saveCollapsedFolders(collapsedFolders);
      render();
    });
    li.append(button);
    return li;
  };

  const createFileRow = (file, depth) => {
    const label = changeLabelOf(file.kind);
    const li = document.createElement("li");
    const button = document.createElement("button");
    button.type = "button";
    button.className = "file-item";
    button.style.setProperty("--depth", String(depth));
    button.dataset.path = file.path;
    button.title = file.oldPath ? `${file.oldPath} → ${file.path}（${label.text}）` : `${file.path}（${label.text}${file.isUntracked ? "・未追跡" : ""}）`;
    if (file.path === model.selectedPath) { button.classList.add("is-selected"); }

    const name = document.createElement("span");
    name.className = "file-item-name";
    name.textContent = fileName(file);
    const stats = document.createElement("span");
    stats.className = "file-item-stats";
    renderLineStats(stats, file);
    button.append(createChangeBadge(file.kind), name, stats);
    button.addEventListener("click", () => onSelect(file.path));
    li.className = "file-row";
    // ステータスマーカーは行のボタンの中に入れられない（ボタンの入れ子になる）ので、行の右端の余白に重ねる。
    li.append(button, statusMenu.createTrigger(file.path, statusOf(model.statuses, file.path), model.isReadOnly));
    return li;
  };

  const appendTreeNode = (container, node, depth) => {
    for (const folder of sortedFolders(node)) {
      container.append(createFolderRow(folder, depth));
      if (!collapsedFolders.has(folder.path)) {
        appendTreeNode(container, folder, depth + 1);
      }
    }
    for (const file of sortedFiles(node)) {
      container.append(createFileRow(file, depth));
    }
  };

  const render = () => {
    renderSummary();
    if (model.files.length === 0) {
      const empty = document.createElement("li");
      empty.className = "file-list-empty";
      empty.textContent = "この範囲に変更はありません。";
      items.replaceChildren(empty);
      return;
    }
    const fragment = document.createDocumentFragment();
    appendTreeNode(fragment, buildTree(model.files), 0);
    items.replaceChildren(fragment);
  };

  return {
    /**
     * ファイル、ステータス、選んでいるファイル、読み取り専用かを受け取って描き直す。
     * すべて Reviewed だったのに、ファイルが増えた（Head や範囲の変化）などで Reviewed でなくなったフォルダーは、
     * 閉じたままだと残りが隠れるので開く。
     */
    render(newModel) {
      // 今の一覧にないフォルダーは、開閉も記録も変えない（一覧に戻ったときの状態を残す）。
      let opened = false;
      for (const [path, reviewed] of folderReviewStates(newModel.files, newModel.statuses)) {
        if (reviewed) {
          reviewedFolders.add(path);
          continue;
        }
        if (reviewedFolders.delete(path) && collapsedFolders.delete(path)) { opened = true; }
      }
      if (opened) { saveCollapsedFolders(collapsedFolders); }
      model = newModel;
      render();
    },
    /** 選んでいるファイルの強調だけを付け替える（描き直さない）。 */
    select(path) {
      model = { ...model, selectedPath: path };
      items.querySelectorAll(".file-item").forEach((item) => {
        item.classList.toggle("is-selected", item.dataset.path === path);
      });
    },
  };
}
