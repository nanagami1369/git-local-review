// 差分ビュー。選んだファイルを、表示（プレビュー / 左右 / 変更後）に応じて描く。省略、右端の帯、左右の幅の調整を中に持つ。

import { changeLabelOf, createChangeBadge, renderLineStats } from "./change-labels.js";
import { createChangeMap } from "./change-map.js";
import { foldRows } from "./diff-fold.js";
import { VIEW_MODES, fallbackModeName, initialModeName } from "./diff-view-modes.js";
import { readPixelToken } from "./format.js";
import { renderPoint } from "./point-view.js";
import { makeResizable } from "./resizer.js";
import { highlightView } from "./syntax-highlight.js";

/** 左右の幅の比率（変更前のコードの列の割合）のデフォルト。保存しないので、再読み込みで戻る。 */
const DEFAULT_SPLIT = 0.5;
/** 左右の幅の比率の範囲。片側が読めないほど狭くならないようにする。 */
const MIN_SPLIT = 0.15;
const MAX_SPLIT = 0.85;

/**
 * ファイルを開いたときの表示で、確認なしに表示する行数の上限。超えるファイルは確認してから表示する。表示が displayRowLimit を持てば、そちらを使う。
 * 左右で 5,000 行を表示するのに 0.5 秒前後、10,000 行で 1.5 秒前後かかったことから、待たされる感じが出ない値にした。
 */
const DISPLAY_ROW_LIMIT = 5000;

function createMessage(text) {
  const p = document.createElement("p");
  p.className = "diff-message";
  p.textContent = text;
  return p;
}

function createFileHeader(change) {
  const header = document.createElement("div");
  header.className = "file-header";
  const badge = createChangeBadge(change.kind);
  badge.title = changeLabelOf(change.kind).text;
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
  renderLineStats(stats, change);
  header.append(stats);
  return header;
}

/**
 * 表示の名前（VIEW_MODES のキー）を返す。
 * @param {object} target 表示。
 * @returns {string} 表示の名前。
 */
function modeNameOf(target) {
  return Object.keys(VIEW_MODES).find((name) => VIEW_MODES[name] === target);
}

/** 差分ビューを作る。 */
export function createDiffView() {
  const view = document.getElementById("diff-view");
  const changeMap = createChangeMap(view, document.getElementById("change-map"));
  /** 行番号の列の幅（px）。CSS のトークン --line-number-width から読む。 */
  const lineNumberWidth = readPixelToken("--line-number-width");

  /** 今の表示。ファイルを選び直すたびに、そのファイルを開いたときの表示に戻る。ファイルがないときは none。 */
  let mode = VIEW_MODES.none;
  /** 変更のない行を省略するか。「左右」のときのオプションで、ほかの表示のときに切り替えても覚えておく。 */
  let isFolding = true;
  let split = DEFAULT_SPLIT;
  /** 表示中のファイル（/file のレスポンス）と、表のヘッダーに出す [変更前, 変更後] のポイント。 */
  let file = null;
  let sides = [];
  /**
   * 今のファイルが、表示する前に確認が要るファイルか。行数が多いファイルは表示に時間がかかるため、確認してから表示する。
   * ファイルを開いたときの表示で表示する行数が上限を超えれば要る。表示や省略を切り替えても変わらない。
   */
  let needsConfirmation = false;
  /** 確認が要るファイルで、ファイルを開いたときの表示で表示する行数。確認の文に出す。 */
  let confirmationRowCount = 0;
  /** ［表示する］を押して確認したか。別のファイルを選ぶと戻る。同じファイルの描き直しでは保つ。 */
  let isConfirmed = false;

  /** 表の行（tr）やプレビューのブロックから、それが表す差分の行を引く。省略の行は、省略した最初の行を表す。 */
  const rowOfElement = new WeakMap();
  /** 差分の行から、それを表示している要素を引く。省略した行は、省略の行を指す。 */
  let elementOfRow = new Map();

  /** 左右の比率を CSS（ハンドルの位置）と、変更前のコードの列の幅に反映する。表の列幅には割合を含む calc() が効かないので px で決める。 */
  const applySplit = () => {
    view.style.setProperty("--diff-split", String(split));
    const frame = view.querySelector(".diff-table-frame");
    const column = frame?.querySelector("col.code-column.is-left");
    if (!column) { return; }
    const codeWidth = frame.clientWidth - 2 * lineNumberWidth;
    column.style.width = `${Math.max(0, Math.round(codeWidth * split))}px`;
  };

  // 表で文字を選び始めたら、選び始めた側だけを選べるようにする。左右の表は行ごとに両側のセルが並ぶので、
  // そのままだと複数の行を選ぶと反対側の列まで選択に入る。
  view.addEventListener("mousedown", (event) => {
    const table = event.target.closest?.(".diff-table");
    const cell = event.target.closest?.(".code-cell");
    if (!table || !cell) { return; }
    table.classList.toggle("is-selecting-left", cell.classList.contains("is-left"));
    table.classList.toggle("is-selecting-right", cell.classList.contains("is-right"));
  });

  /**
   * 表の大きさが変わったら（ウィンドウやファイル一覧の幅の変更）左右の幅を計算し直す。
   * 行の折り返しで高さも変わるので、帯も描き直す。
   */
  const frameObserver = new ResizeObserver(() => {
    applySplit();
    changeMap.render(mode.showsChangeMap);
  });

  /** 変更前と変更後の境目に置くハンドル。位置は CSS の --diff-split で決まる。 */
  const createSplitResizer = () => {
    const handle = document.createElement("div");
    handle.className = "diff-resizer";
    handle.setAttribute("role", "separator");
    handle.setAttribute("aria-orientation", "vertical");
    handle.setAttribute("aria-label", "変更前と変更後の幅");
    handle.title = "ドラッグで左右の幅を変更（ダブルクリックで元に戻す）";
    makeResizable(handle, (clientX) => {
      const frame = handle.parentElement.getBoundingClientRect();
      const codeWidth = frame.width - 2 * lineNumberWidth;
      const ratio = (clientX - frame.left - lineNumberWidth) / codeWidth;
      split = Math.round(Math.min(MAX_SPLIT, Math.max(MIN_SPLIT, ratio)) * 1000) / 1000;
      applySplit();
    }, () => {
      split = DEFAULT_SPLIT;
      applySplit();
    });
    return handle;
  };

  /** 要素が差分の行を表示していることを記録する。representsRow が false なら、行から要素は引けるが、要素はその行を表さない（複数の行を占めるブロックの2行目以降）。 */
  const record = (element, row, representsRow = true) => {
    if (representsRow) { rowOfElement.set(element, row); }
    elementOfRow.set(row, element);
    return element;
  };

  /**
   * 注意の文と、それに応じる操作のボタン。
   * @param {string} text 注意の文。
   * @param {string} actionLabel ボタンのラベル。
   * @param {() => void} action ボタンを押したときの処理。
   * @returns {HTMLElement} 注意の要素。
   */
  const createNotice = (text, actionLabel, action) => {
    const notice = document.createElement("div");
    notice.className = "diff-notice";
    const message = document.createElement("span");
    message.textContent = text;
    const button = document.createElement("button");
    button.type = "button";
    button.className = "diff-notice-action";
    button.textContent = actionLabel;
    button.addEventListener("click", action);
    notice.append(message, button);
    return notice;
  };

  /** サーバーが省いた区間の区切り。ファイル全体を返すので、ふつうは出ない（前後の行数を超える巨大なファイルだけ）。 */
  const createGapRow = () => {
    const tr = document.createElement("tr");
    tr.className = "diff-gap";
    const td = document.createElement("td");
    td.colSpan = mode.columns.length;
    td.textContent = "⋯";
    tr.append(td);
    return tr;
  };

  const createRow = (row, highlighted) => record(row.isGap ? createGapRow() : mode.createRow(row, highlighted), row);

  /** 省略した区間の行。ボタンでその区間だけ広げる。 */
  const createFoldRow = (folded, highlighted) => {
    const tr = document.createElement("tr");
    tr.className = "diff-fold";
    const td = document.createElement("td");
    td.colSpan = mode.columns.length;
    const button = document.createElement("button");
    button.type = "button";
    button.className = "diff-fold-expand";
    button.textContent = `⋯ 変更のない ${folded.length} 行を表示`;
    button.addEventListener("click", () => {
      const fragment = document.createDocumentFragment();
      folded.forEach((row) => fragment.append(createRow(row, highlighted)));
      tr.replaceWith(fragment);
    });
    td.append(button);
    tr.append(td);
    rowOfElement.set(tr, folded[0]);
    folded.forEach((row) => elementOfRow.set(row, tr));
    return tr;
  };

  /** 今の表示で描く行の並び。省略が効く表示で省略が On なら、省略した区間は1行になる。 */
  const tableSegments = () => {
    const rows = file.rows.filter(mode.includes);
    return isFolding && mode.canFold ? foldRows(rows) : [{ rows }];
  };

  /** 今の表示で表示する行数。表は省略を反映した行数（省略した区間は1行）、レンダリングする表示は変更後の行数。 */
  const displayRowCount = () => {
    if (mode.message) { return 0; }
    if (mode.createContent) { return file.rows.filter((row) => row.right).length; }
    return tableSegments().reduce((count, segment) => count + (segment.folded ? 1 : segment.rows.length), 0);
  };

  const createTable = (highlighted) => {
    const table = document.createElement("table");
    table.className = "diff-table";
    const colgroup = document.createElement("colgroup");
    for (const css of mode.columns) {
      const col = document.createElement("col");
      col.className = css;
      colgroup.append(col);
    }
    const thead = document.createElement("thead");
    const headRow = document.createElement("tr");
    headRow.className = "side-header";
    for (const item of mode.headerItems(sides)) {
      const th = document.createElement("th");
      th.colSpan = 2;
      renderPoint(th, item);
      headRow.append(th);
    }
    thead.append(headRow);

    const tbody = document.createElement("tbody");
    for (const segment of tableSegments()) {
      if (segment.folded) {
        tbody.append(createFoldRow(segment.folded, highlighted));
        continue;
      }
      for (const row of segment.rows) { tbody.append(createRow(row, highlighted)); }
    }
    table.append(colgroup, thead, tbody);
    return table;
  };

  const draw = () => {
    const change = file.change;
    const fragment = document.createDocumentFragment();
    // ファイルの見出しと、ファイルについての注意は、スクロールしても上に残す。
    const head = document.createElement("div");
    head.className = "file-head";
    head.append(createFileHeader(change));
    fragment.append(head);
    elementOfRow = new Map();
    if (needsConfirmation && !isConfirmed) {
      // 確認するまでは、表示や省略を切り替えても、コードを表示しない。
      const text = `表示する行が ${confirmationRowCount.toLocaleString("ja-JP")} 行あり、表示に時間がかかる可能性があります。表示する場合は［表示する］を押してください。`;
      head.append(createNotice(text, "表示する", () => {
        isConfirmed = true;
        draw();
      }));
      frameObserver.disconnect();
    } else if (mode.message) {
      fragment.append(createMessage(mode.message(file)));
    } else if (file.rows.length === 0) {
      fragment.append(createMessage("行の変更はありません。"));
    } else if (mode.createContent) {
      frameObserver.disconnect();
      fragment.append(mode.createContent(file, sides, record));
    } else {
      const frame = document.createElement("div");
      frame.className = "diff-table-frame";
      frame.append(createTable(highlightView(file)));
      if (mode.hasSplitResizer) { frame.append(createSplitResizer()); }
      frameObserver.disconnect();
      frameObserver.observe(frame);
      fragment.append(frame);
    }
    view.replaceChildren(fragment);
    changeMap.render(mode.showsChangeMap);
  };

  /**
   * 差分ビューの上端に見えている要素（表の行や、プレビューのブロック）を返す。
   * 入れ子のブロック（箇条書きとその項目など）は、上端にかかっているいちばん内側のものを返す。
   */
  const topVisibleAnchor = () => {
    const header = view.querySelector(".file-head");
    const top = view.getBoundingClientRect().top + (header?.offsetHeight ?? 0);
    let found = null;
    // 文書の順に見るので、見つけた要素の子孫はその直後に続く。
    for (const element of view.querySelectorAll(mode.anchorSelector)) {
      if (element.getBoundingClientRect().bottom <= top) { continue; }
      if (found && !found.contains(element)) { break; }
      if (rowOfElement.has(element)) { found = element; }
    }
    return found;
  };

  /** 差分の行を表示している要素を返す。表示していない行（変更後での削除行）なら、その後で最初に表示している要素を返す。 */
  const elementOfRowOrNext = (row) => {
    const rows = file.rows;
    for (let i = rows.indexOf(row); i >= 0 && i < rows.length; i++) {
      const element = elementOfRow.get(rows[i]);
      if (element) { return element; }
    }
    return null;
  };

  /** change（表示や省略の切り替え）を適用して描き直す。上端に見えていた行が、描き直した後も同じ高さに来るようにする。上端の行は、切り替える前の表示で探す。 */
  const redrawKeepingTop = (change) => {
    if (!file) {
      change();
      return;
    }
    const anchor = topVisibleAnchor();
    const anchorRow = anchor ? rowOfElement.get(anchor) : null;
    const offset = anchor ? anchor.getBoundingClientRect().top - view.getBoundingClientRect().top : 0;
    change();
    draw();
    const target = anchorRow ? elementOfRowOrNext(anchorRow) : null;
    if (target) {
      view.scrollTop += target.getBoundingClientRect().top - view.getBoundingClientRect().top - offset;
    }
  };

  return {
    /** 今の表示の名前（VIEW_MODES のキー）。どの表示でも描けないときと、ファイルがないときは none。 */
    get modeName() { return modeNameOf(mode); },
    /** 変更のない行を省略するか。 */
    get isFolding() { return isFolding; },
    /**
     * 表示中のファイルを、その表示で描けるか。ファイルを表示していなければ、どの表示も選べない。
     * @param {string} name 表示の名前（VIEW_MODES のキー）。
     * @returns {boolean} 描けるなら true。
     */
    canShow(name) {
      return Boolean(file) && VIEW_MODES[name].canShow(file);
    },

    /**
     * ファイルを描く。sides は表のヘッダーに出す [変更前, 変更後] のポイント。
     * keepScroll が true なら今のスクロール位置を保ち、false なら先頭に戻す。
     */
    render(newFile, newSides, { keepScroll }) {
      const scrollTop = keepScroll ? view.scrollTop : 0;
      // 別のファイルを選んだら、そのファイルを開いたときの表示にし、確認が要るかをその表示で決める。確認したかは覚えない。
      // 同じファイルの描き直し（作業ツリーの変更など）なら、今の表示と確認の状態を保ち、表示が使えなくなったときだけ表示を決め直す。
      const isSameFile = file?.change.path === newFile.change.path;
      file = newFile;
      sides = newSides;
      if (!isSameFile) {
        mode = VIEW_MODES[initialModeName(newFile)];
        const rowCount = displayRowCount();
        needsConfirmation = rowCount > (mode.displayRowLimit ?? DISPLAY_ROW_LIMIT);
        confirmationRowCount = rowCount;
        isConfirmed = false;
      } else if (!mode.canShow(newFile)) {
        mode = VIEW_MODES[fallbackModeName(newFile)];
      }
      draw();
      view.scrollTop = scrollTop;
    },
    /**
     * 表示中のファイルで選んでいる場所。選んだ行があれば、その側の行を返す。
     * 変更前の側なら、パスは変更前のもので、変更前のコミットの短縮 SHA（beforeSha）を付ける。今のファイルにはない行のため。
     * コードを選んでいなければ lines は空。ファイルを表示していなければ null。
     * @returns {{ path: string, beforeSha: string | null, lines: { number: number, text: string }[] } | null} 選んでいる場所。
     */
    selectedLocation() {
      if (!file || (needsConfirmation && !isConfirmed)) {
        return file ? { path: file.change.path, beforeSha: null, lines: [] } : null;
      }
      const selection = window.getSelection();
      const range = selection.rangeCount > 0 && !selection.isCollapsed ? selection.getRangeAt(0) : null;
      const selected = range && range.intersectsNode(view) ? mode.selectedRows?.(range, { file, view, rowOf: rowOfElement }) : null;
      const isBefore = selected?.side === "old";
      const lines = (selected?.rows ?? []).map((row) => (isBefore ? row.left : row.right)).filter(Boolean);
      if (!isBefore) { return { path: file.change.path, beforeSha: null, lines }; }
      return { path: file.change.oldPath ?? file.change.path, beforeSha: sides[0]?.commit?.shortSha ?? null, lines };
    },
    /** ファイルの代わりに説明を出す。 */
    showMessage(text) {
      file = null;
      mode = VIEW_MODES.none;
      view.replaceChildren(createMessage(text));
      changeMap.render(false);
    },
    /** 表示を変える。今の表示か、このファイルで使えない表示を選んだときは何もしない。確認の状態は変えない。 */
    setMode(name) {
      const target = VIEW_MODES[name];
      if (target === mode || !file || !target.canShow(file)) { return; }
      redrawKeepingTop(() => { mode = target; });
    },
    /** 省略の On / Off を変える。省略が効かない表示のときは、覚えておくだけで描き直さない。確認の状態は変えない。 */
    setFolding(value) {
      if (isFolding === value) { return; }
      if (!mode.canFold) {
        isFolding = value;
        return;
      }
      redrawKeepingTop(() => { isFolding = value; });
    },
  };
}
