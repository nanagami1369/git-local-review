// 差分ビューの表示（表示のセレクターの選択肢）。表示ごとの違いはここにまとめ、差分ビューは表示の名前で分岐しない。
//
// 表示が持つもの:
// - columns: 表の列（col のクラス）
// - headerItems(items): [変更前, 変更後] のポイントから、表のヘッダーに出すもの
// - canFold: 変更のない行の省略が効くか
// - showsChangeMap: 右端の変更の位置の帯を出すか
// - hasSplitResizer: 左右の幅を変えるハンドルを置くか
// - canShow(file): このファイル（/file のレスポンス）をこの表示で描けるか。描けない表示はセレクターで押せなくする
// - needsWhole: ファイル全体が要るか。差分だけを読み込んだファイルでこの表示を選ぶと、全体を読み込んでから描く
// - anchorSelector: 表示を切り替えるときに位置を合わせる要素のセレクター
// 選択肢にない表示（none）は、どの表示でも描けないファイルに使う。message(file) で、表示できない理由を返す。
// 表で表示するもの:
// - includes(row): その行を表示するか
// - createRow(row, highlighted): 行（tr）を作る。highlighted は highlightView の戻り値（ハイライトしないファイルは null）
// 表ではなく、ファイルをレンダリングして表示するもの:
// - createContent(file, sides, record): 表示する要素を作る。record(element, row) で、要素がどの行を表すかを差分ビューに伝える

import { markInlineChanges } from "./inline-changes.js";
import { renderMarkdownDocument } from "./markdown-document.js";
import { renderPoint } from "./point-view.js";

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
 * 今読み込んでいる内容のまま、その表示で描けるか。描けない表示に加えて、全体が要るのに差分だけを読み込んでいるときも描けない。
 * @param {object} file /file のレスポンス。
 * @param {string} name 表示の名前（VIEW_MODES のキー）。
 * @returns {boolean} そのまま描けるなら true。
 */
export function canShowLoaded(file, name) {
  const mode = VIEW_MODES[name];
  return !file.isDeferred && mode.canShow(file) && (!mode.needsWhole || file.isWhole);
}

/**
 * ファイルを開いたときの表示の名前を返す。拡張子で決めた表示、「左右」、none の順に、今読み込んでいる内容のまま描ける最初のもの。
 * 開いたときに全体を読み込み直すことはしないので、差分だけを読み込んだ Markdown は「左右」で開く。
 * @param {object} file /file のレスポンス。
 * @returns {string} 表示の名前（VIEW_MODES のキー）。
 */
export function initialModeName(file) {
  const lower = file.change.path.toLowerCase();
  const byExtension = [...INITIAL_MODE_BY_EXTENSION].find(([extension]) => lower.endsWith(extension))?.[1];
  return fallbackModeName(file, byExtension ? [byExtension] : []);
}

/**
 * 候補の表示を順に見て、今読み込んでいる内容のまま描ける最初の表示の名前を返す。候補のあとに「左右」、最後に none を見る。
 * @param {object} file /file のレスポンス。
 * @param {string[]} candidates 先に見る表示の名前。
 * @returns {string} 表示の名前（VIEW_MODES のキー）。
 */
export function fallbackModeName(file, candidates = []) {
  return [...candidates, "split"].find((name) => canShowLoaded(file, name)) ?? "none";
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
  },
  /** 変更後のファイルそのもの。差分の情報は出さない。変更後のファイルがないファイルでは使えない。 */
  after: {
    columns: ["line-number-column", "code-column"],
    headerItems: (items) => items.slice(1),
    canFold: false,
    showsChangeMap: false,
    hasSplitResizer: false,
    canShow: hasAfter,
    needsWhole: true,
    anchorSelector: "tbody > tr",
    // 変更後にない行（削除だけの行）は出さない。
    includes: (row) => row.isGap || Boolean(row.right),
    createRow: createAfterRow,
  },
  /** 変更後のファイルをレンダリングしたもの。今は Markdown だけ。差分の情報は出さない。変更後のファイルがないファイルでは使えない。 */
  preview: {
    canFold: false,
    showsChangeMap: false,
    hasSplitResizer: false,
    canShow: (file) => hasAfter(file) && isMarkdown(file.change.path),
    needsWhole: true,
    anchorSelector: ".markdown-document [data-source-start]",
    createContent: createPreview,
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
  /** 描く行数が多いため、まだ描いていないファイル。描くかどうかは、見る人が「表示する」で決める。 */
  deferred: {
    canFold: false,
    showsChangeMap: false,
    hasSplitResizer: false,
    canShow: () => true,
    anchorSelector: ".diff-message",
    deferredMessage: (file) => `差分が ${file.lineCount.toLocaleString("ja-JP")} 行あり、描くのに時間がかかるため、まだ表示していません。`,
  },
};
