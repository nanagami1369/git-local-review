// 差分ビューの表示（表示のセレクターの選択肢）。表示ごとの違いはここにまとめ、差分ビューは表示の名前で分岐しない。
//
// 表示が持つもの:
// - columns: 表の列（col のクラス）
// - headerItems(items): [変更前, 変更後] のポイントから、表のヘッダーに出すもの
// - canFold: 変更のない行の省略が効くか
// - showsChangeMap: 右端の変更の位置の帯を出すか
// - hasSplitResizer: 左右の幅を変えるハンドルを置くか
// - unavailableMessage(file): このファイル（/file のレスポンス）を表示できないときの説明。表示できるなら null
// - anchorSelector: 表示を切り替えるときに位置を合わせる要素のセレクター
// - resolve(file): （省略可）このファイルを描く表示。描けないファイルは代わりの表示を返す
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

/** 削除されたファイルの、変更後がないことの説明。 */
const DELETED_MESSAGE = "このファイルは削除されたため、変更後の内容はありません。";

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

/** ファイルのパスが Markdown の拡張子か。 */
function isMarkdown(path) {
  const lower = path.toLowerCase();
  return MARKDOWN_EXTENSIONS.some((extension) => lower.endsWith(extension));
}

export const VIEW_MODES = {
  /** 差分。変更前と変更後を左右に並べる。 */
  split: {
    columns: ["line-number-column", "code-column is-left", "line-number-column", "code-column is-right"],
    headerItems: (items) => items,
    canFold: true,
    showsChangeMap: true,
    hasSplitResizer: true,
    unavailableMessage: () => null,
    anchorSelector: "tbody > tr",
    includes: () => true,
    createRow: createSplitRow,
  },
  /** 変更後のファイルそのもの。差分の情報は出さない。 */
  after: {
    columns: ["line-number-column", "code-column"],
    headerItems: (items) => items.slice(1),
    canFold: false,
    showsChangeMap: false,
    hasSplitResizer: false,
    unavailableMessage: (file) => (file.change.kind === "Deleted" ? DELETED_MESSAGE : null),
    anchorSelector: "tbody > tr",
    // 変更後にない行（削除だけの行）は出さない。
    includes: (row) => row.isGap || Boolean(row.right),
    createRow: createAfterRow,
  },
  /**
   * 変更後のファイルをレンダリングしたもの。今は Markdown だけ。差分の情報は出さない。
   * レンダリングできないファイル（Markdown 以外、削除されたもの、大きくて一部しか読み込んでいないもの）は「変更後」で描く。
   */
  preview: {
    canFold: false,
    showsChangeMap: false,
    hasSplitResizer: false,
    unavailableMessage: () => null,
    anchorSelector: ".markdown-document [data-source-start]",
    resolve: (file) => {
      const canRender = isMarkdown(file.change.path) && file.change.kind !== "Deleted" && !file.isPartial;
      return canRender ? VIEW_MODES.preview : VIEW_MODES.after;
    },
    createContent: createPreview,
  },
};
