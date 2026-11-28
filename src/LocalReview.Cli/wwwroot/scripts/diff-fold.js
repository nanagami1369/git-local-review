// 変更のない行の省略の判定。

/** 変更のない行が続くとき、変更箇所の前後に残す行数。 */
const FOLD_CONTEXT = 3;
/** 残す行を除いて、これだけ以上の変更のない行が続くときに省略する。 */
const FOLD_MIN_LINES = 8;

/** 変更前・変更後のどちらにも変更がない行か。サーバーが省いた区間（isGap）は含めない。 */
function isUnchanged(row) {
  return !row.isGap && row.left?.kind === "Context" && row.right?.kind === "Context";
}

/** 変更のない行が長く続く区間を省略し、[{ rows } | { folded: rows }] の並びにする。 */
export function foldRows(rows) {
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
