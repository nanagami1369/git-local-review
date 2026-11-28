// 範囲（変更前 → 変更後）で選べるポイント。range は /range や /changes のレスポンスの range。

/**
 * Head のコミット列を、古い順のポイントの配列にする。
 * 先頭が merge-base、続いてコミット列のコミット、最後が最新。
 * 最新は、Head をチェックアウトしている作業ツリーがあれば作業中の変更、なければ Head のコミットそのもの（コミット列の一番新しいコミットと同じなので、そちらは並べない）。
 */
export function linePoints(range) {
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

/** ポイントがコミット列の何番目か。以前の Head はどのポイントより前（-1）に置く。 */
export function positionOf(range, point) {
  const points = linePoints(range);
  if (point.kind === "MergeBase") { return 0; }
  if (point.kind === "Latest") { return points.length - 1; }
  // 以前の Head は範囲の始まりにだけ選べる。
  if (point.kind === "PreviousHead") { return -1; }
  const index = points.findIndex((item) => item.point.kind === "Commit" && item.point.sha === point.sha);
  return index < 0 ? 0 : index;
}

/** ポイントの表示名。作業中の変更以外は「短縮 SHA + コミットメッセージ」。 */
export function pointLabel(item) {
  if (item.isWorkingTree) { return "作業中の変更"; }
  return `${item.commit.shortSha} ${item.commit.subject}`;
}

/** 以前の Head（rebase や force push で今のコミット列から外れた Head）を、範囲の始まりの候補にする。新しい順。 */
export function previousHeadItems(range) {
  return (range?.previousHeads ?? []).map((previous) => ({
    point: { kind: "PreviousHead", sha: previous.sha },
    commit: { sha: previous.sha, shortSha: previous.shortSha, subject: previous.isAvailable ? previous.subject : "（取得できません）", labels: [] },
    isPreviousHead: true,
    isAvailable: previous.isAvailable,
    recordedAt: previous.recordedAt,
  }));
}

/** 選んでいる変更前のポイント。 */
export function currentFromItem(range) {
  const from = range.selection.from;
  if (from.kind === "PreviousHead") {
    return previousHeadItems(range).find((item) => item.point.sha === from.sha) ?? linePoints(range)[0];
  }
  return linePoints(range)[positionOf(range, from)];
}

/** 選んでいる変更後のポイント。 */
export function currentToItem(range) {
  return linePoints(range)[positionOf(range, range.selection.to)];
}

/** 選んでいる [変更前, 変更後] のポイント。範囲が決まっていなければ空。 */
export function sideItems(range) {
  return range ? [currentFromItem(range), currentToItem(range)] : [];
}
