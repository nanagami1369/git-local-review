// 差分ビューの表示（表示のセレクターの選択肢）。表示ごとの違いはここにまとめ、差分ビューは表示の名前で分岐しない。
//
// 表示が持つもの:
// - columns: 表の列（col のクラス）
// - headerItems(items): [変更前, 変更後] のポイントから、表のヘッダーに出すもの
// - canFold: 変更のない行の省略が効くか
// - showsChangeMap: 右端の変更の位置の帯を出すか
// - hasSplitResizer: 左右の幅を変えるハンドルを置くか
// - unavailableMessage(change): このファイルを表示できないときの説明。表示できるなら null
// - includes(row): その行を表示するか
// - createRow(row, highlighted): 行（tr）を作る。highlighted は highlightView の戻り値（ハイライトしないファイルは null）

import { markInlineChanges } from "./inline-changes.js";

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

export const VIEW_MODES = {
  /** 差分。変更前と変更後を左右に並べる。 */
  split: {
    columns: ["line-number-column", "code-column is-left", "line-number-column", "code-column is-right"],
    headerItems: (items) => items,
    canFold: true,
    showsChangeMap: true,
    hasSplitResizer: true,
    unavailableMessage: () => null,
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
    unavailableMessage: (change) => (change.kind === "Deleted" ? "このファイルは削除されたため、変更後の内容はありません。" : null),
    // 変更後にない行（削除だけの行）は出さない。
    includes: (row) => row.isGap || Boolean(row.right),
    createRow: createAfterRow,
  },
};
