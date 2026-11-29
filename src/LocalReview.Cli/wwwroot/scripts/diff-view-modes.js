// 差分ビューの表示（表示のセレクターの選択肢）。表示ごとの違いはここにまとめ、差分ビューは表示の名前で分岐しない。
//
// 表示が持つもの:
// - columns: 表の列（col のクラス）
// - headerItems(items): [変更前, 変更後] のポイントから、表のヘッダーに出すもの
// - canFold: 変更のない行の省略が効くか
// - showsChangeMap: 右端の変更の位置の帯を出すか
// - hasSplitResizer: 左右の幅を変えるハンドルを置くか
// - canShow(file): このファイル（/file のレスポンス）をこの表示で描けるか。描けない表示はセレクターで押せなくする
// - anchorSelector: 表示を切り替えるときに位置を合わせる要素のセレクター
// - selectedRows(range, context): 選択の範囲が含む差分の行と、どちらの側（old / new）の行か。選択がコードにかかっていなければ null。
//   context は { file, view, rowOf }（rowOf は表の行の要素から差分の行を引く）
// - displayRowLimit: （省略可）ファイルを開いたときの表示がこの表示のとき、確認なしに表示する行数の上限。省略すると差分ビューの既定（5,000 行）
// 選択肢にない表示（none）は、どの表示でも描けないファイルに使う。message(file) で、表示できない理由を返す。
// 表で表示するもの:
// - includes(row): その行を表示するか
// - createRow(row, highlighted): 行（tr）を作る。highlighted は highlightView の戻り値（ハイライトしないファイルは null）
// 表ではなく、ファイルをレンダリングして表示するもの:
// - createContent(file, sides, record): 表示する要素を作る。record(element, row) で、要素がどの行を表すかを差分ビューに伝える

import { markInlineChanges } from "./inline-changes.js";
import { renderMarkdownDocument } from "./markdown-document.js";
import { renderPoint } from "./point-view.js";
import { hasSelectedText, innermostSelected } from "./selection-text.js";

/** プレビューできる（Markdown の）ファイルの拡張子。 */
const MARKDOWN_EXTENSIONS = [".md", ".markdown"];

/**
 * 拡張子ごとの、ファイルを開いたときの表示。ここにない拡張子は「左右」で開く。
 * 開いたときの表示がそのファイルで使えなければ「左右」、それも使えなければ none にする。
 */
const INITIAL_MODE_BY_EXTENSION = new Map([
  [".md", "preview"],
  [".markdown", "preview"],
]);

/** 行の左右の内容に応じた背景のクラス。 */
function cellCss(cell) {
  if (!cell) { return "is-empty"; }
  if (cell.kind === "Deleted") { return "is-deleted"; }
  if (cell.kind === "Added") { return "is-added"; }
  return "";
}

/** コードのセルに、ハイライトした行があればそれを、なければテキストを入れる。 */
function fillCode(code, cell, highlightedLines) {
  const highlighted = highlightedLines?.get(cell.number);
  if (highlighted) {
    code.append(highlighted.cloneNode(true));
  } else {
    code.textContent = cell.text;
  }
}

/** 変更前と変更後を左右に並べた行。行番号とコードが2組。対にした削除行と追加行は、行の中で変わった範囲も強調する。 */
function createSplitRow(row, highlighted) {
  const tr = document.createElement("tr");
  tr.className = "diff-row";
  for (const [side, cellName, position] of [["old", "left", "is-left"], ["new", "right", "is-right"]]) {
    const cell = row[cellName];
    const css = cellCss(cell);
    const number = document.createElement("td");
    number.className = `line-number ${css}`.trim();
    const code = document.createElement("td");
    code.className = `code-cell ${position} ${css}`.trim();
    if (cell) {
      number.textContent = String(cell.number);
      fillCode(code, cell, highlighted?.[side]);
      markInlineChanges(code, cell.changes);
    }
    tr.append(number, code);
  }
  return tr;
}

/** 変更後のファイルの行。行番号とコードの1組で、差分の色は付けない。 */
function createAfterRow(row, highlighted) {
  const tr = document.createElement("tr");
  tr.className = "diff-row";
  const number = document.createElement("td");
  number.className = "line-number";
  number.textContent = String(row.right.number);
  const code = document.createElement("td");
  code.className = "code-cell";
  fillCode(code, row.right, highlighted?.new);
  tr.append(number, code);
  return tr;
}

/**
 * 変更後の Markdown をレンダリングした内容。上に変更後のポイントを出す。
 * ブロックの要素は、元のファイルで自分が占める行の最初の行を表し、占める行のそれぞれからはいちばん内側の要素を引けるようにする。
 */
function createPreview(file, sides, record) {
  const rows = file.rows.filter((row) => !row.isGap && row.right);
  const container = document.createElement("div");
  container.className = "markdown-preview";
  const header = document.createElement("div");
  header.className = "markdown-preview-header";
  renderPoint(header, sides[1]);
  const article = document.createElement("article");
  article.className = "markdown-document";
  const rendered = renderMarkdownDocument(rows.map((row) => row.right.text).join("\n"));
  article.append(rendered ?? "Markdown を表示するライブラリを読み込めませんでした。");
  container.append(header, article);

  // 外側の要素から順に記録するので、行から引ける要素は、いちばん内側のものが残る。
  for (const element of article.querySelectorAll("[data-source-start]")) {
    const start = Number(element.dataset.sourceStart);
    const end = Number(element.dataset.sourceEnd);
    rows.slice(start, end).forEach((row, index) => record(element, row, index === 0));
  }
  return container;
}

/**
 * 表で選んだ行。選択した文字を含むコードのセルの、最初から最後までの行を返す。省略した区間をまたいでいれば、省略した行も含む。
 * 側は、選択した文字を含む最初のセルの側（左なら変更前）にする。
 * @param {Range} range 選択の範囲。
 * @param {{ file: object, view: Element, rowOf: WeakMap<Element, object> }} context 表示中のファイル、差分ビュー、表の行から差分の行を引く表。
 * @returns {{ side: string, rows: object[] } | null} 選んだ行と側。コードを選んでいなければ null。
 */
function selectedTableRows(range, { file, view, rowOf }) {
  const cells = [...view.querySelectorAll(".diff-table tbody .code-cell")].filter((cell) => hasSelectedText(range, cell));
  if (cells.length === 0) { return null; }
  const first = file.rows.indexOf(rowOf.get(cells[0].closest("tr")));
  const last = file.rows.indexOf(rowOf.get(cells.at(-1).closest("tr")));
  if (first === -1 || last === -1) { return null; }
  return { side: cells[0].classList.contains("is-left") ? "old" : "new", rows: file.rows.slice(first, last + 1) };
}

/**
 * プレビューで選んだ行。選択した文字を含むいちばん内側のブロックが、元の Markdown で占める行（両端の空行を除く）を返す。側は変更後。
 * @param {Range} range 選択の範囲。
 * @param {{ file: object, view: Element }} context 表示中のファイルと差分ビュー。
 * @returns {{ side: string, rows: object[] } | null} 選んだ行と側。ブロックを選んでいなければ null。
 */
function selectedPreviewRows(range, { file, view }) {
  const blocks = innermostSelected(range, view.querySelectorAll(".markdown-document [data-source-start]"));
  if (blocks.length === 0) { return null; }
  const start = Math.min(...blocks.map((block) => Number(block.dataset.sourceStart)));
  const end = Math.max(...blocks.map((block) => Number(block.dataset.sourceEnd)));
  // プレビューの元の文字と同じ行の並び（createPreview と同じ）。
  const rows = file.rows.filter((row) => !row.isGap && row.right);
  // ブロックが占める行には、後ろの空行が入ることがある（箇条書きの項目など）。両端の空行は選んだ場所に含めない。
  let first = start;
  let last = end;
  while (first < last && rows[first].right.text.trim() === "") { first++; }
  while (last > first && rows[last - 1].right.text.trim() === "") { last--; }
  return { side: "new", rows: rows.slice(first, last) };
}

/**
 * ファイルのパスが Markdown の拡張子か。
 * @param {string} path ファイルのパス。
 * @returns {boolean} Markdown なら true。
 */
function isMarkdown(path) {
  const lower = path.toLowerCase();
  return MARKDOWN_EXTENSIONS.some((extension) => lower.endsWith(extension));
}

/**
 * 変更後のファイルがあるか。削除されたファイルとバイナリファイルにはない。
 * @param {object} file /file のレスポンス。
 * @returns {boolean} 変更後のファイルがあれば true。
 */
function hasAfter(file) {
  return !file.isBinary && file.change.kind !== "Deleted";
}

/**
 * ファイルを開いたときの表示の名前を返す。拡張子で決めた表示、「左右」、none の順に、そのファイルで使える最初のもの。
 * @param {object} file /file のレスポンス。
 * @returns {string} 表示の名前（VIEW_MODES のキー）。
 */
export function initialModeName(file) {
  const lower = file.change.path.toLowerCase();
  const byExtension = [...INITIAL_MODE_BY_EXTENSION].find(([extension]) => lower.endsWith(extension))?.[1];
  return fallbackModeName(file, byExtension ? [byExtension] : []);
}

/**
 * 候補の表示を順に見て、そのファイルで使える最初の表示の名前を返す。候補のあとに「左右」、最後に none を見る。
 * @param {object} file /file のレスポンス。
 * @param {string[]} candidates 先に見る表示の名前。
 * @returns {string} 表示の名前（VIEW_MODES のキー）。
 */
export function fallbackModeName(file, candidates = []) {
  return [...candidates, "split"].find((name) => VIEW_MODES[name].canShow(file)) ?? "none";
}

export const VIEW_MODES = {
  /** 差分。変更前と変更後を左右に並べる。 */
  split: {
    columns: ["line-number-column", "code-column is-left", "line-number-column", "code-column is-right"],
    headerItems: (items) => items,
    canFold: true,
    showsChangeMap: true,
    hasSplitResizer: true,
    canShow: (file) => !file.isBinary,
    anchorSelector: "tbody > tr",
    includes: () => true,
    createRow: createSplitRow,
    selectedRows: selectedTableRows,
  },
  /** 変更後のファイルそのもの。差分の情報は出さない。変更後のファイルがないファイルでは使えない。 */
  after: {
    columns: ["line-number-column", "code-column"],
    headerItems: (items) => items.slice(1),
    canFold: false,
    showsChangeMap: false,
    hasSplitResizer: false,
    canShow: hasAfter,
    anchorSelector: "tbody > tr",
    // 変更後にない行（削除だけの行）は出さない。
    includes: (row) => row.isGap || Boolean(row.right),
    createRow: createAfterRow,
    selectedRows: selectedTableRows,
  },
  /** 変更後のファイルをレンダリングしたもの。今は Markdown だけ。差分の情報は出さない。変更後のファイルがないファイルでは使えない。 */
  preview: {
    canFold: false,
    showsChangeMap: false,
    hasSplitResizer: false,
    canShow: (file) => hasAfter(file) && isMarkdown(file.change.path),
    // 見出し・段落・箇条書き・コード・表が混ざった Markdown で、20,000 行が 0.5 秒台、50,000 行で 1.5 秒前後だった。左右の 5,000 行と同じくらいの待ち時間になる値。
    displayRowLimit: 20000,
    anchorSelector: ".markdown-document [data-source-start]",
    createContent: createPreview,
    selectedRows: selectedPreviewRows,
  },
  /** どの表示でも描けないファイル。セレクターの選択肢にはなく、理由だけを出す。 */
  none: {
    canFold: false,
    showsChangeMap: false,
    hasSplitResizer: false,
    canShow: () => true,
    anchorSelector: ".diff-message",
    message: (file) => (file.isBinary ? "バイナリファイルのため、表示しません。" : "このファイルは表示できません。"),
  },
};
