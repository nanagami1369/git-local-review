// PR の状態。PR 一覧のタブと、PR 詳細の状態のメニューで共通に使う。

/**
 * PR の状態と、画面に出す名前。並びはタブとメニューの並び。
 * - listKey: PR 一覧の URL のハッシュ（#remote など）と、PR 詳細の URL の from に使う名前。アクティブは持たない（一覧の既定）
 * - moveLabel: PR をこの状態に移すボタンの言葉。タブの名前と同じ言葉を使い、タブから想像した操作がそのまま見つかるようにする
 * - moveDescription: そのボタンのツールチップ
 */
export const PULL_STATES = [
  { value: "Active", label: "アクティブ", listKey: null, moveLabel: "アクティブに戻す", moveDescription: "もう一度ローカルで見る。Claude Code に伝わる" },
  { value: "Remote", label: "リモート PR", listKey: "remote", moveLabel: "リモート PR にする", moveDescription: "ローカルで見終わり、GitHub などの PR に渡した。Claude Code に伝わる" },
  { value: "Archived", label: "アーカイブ済み", listKey: "archived", moveLabel: "アーカイブ", moveDescription: "もう見ない。読み取り専用になり、Claude Code に伝わる" },
];

/** 今の状態から移せる行き先。アーカイブ済みからは、片付けたものをもう一度見るときだけなので、アクティブだけに戻す。 */
const MOVES = {
  Active: ["Remote", "Archived"],
  Remote: ["Active", "Archived"],
  Archived: ["Active"],
};

/** 今の状態から移せる行き先。リモート PR を使わない設定なら、リモート PR は行き先に入れない。 */
export function movesFrom(value, useRemotePulls) {
  return (MOVES[value] ?? MOVES.Active).filter((target) => target !== "Remote" || useRemotePulls);
}

/** 状態の情報。知らない値はアクティブとして扱う。 */
export function pullStateInfo(value) {
  return PULL_STATES.find((state) => state.value === value) ?? PULL_STATES[0];
}

/**
 * PR 一覧で、その状態の PR を出すタブ。リモート PR を使わない設定なら、リモート PR の PR はアクティブのタブに出す。
 */
export function listStateOf(value, useRemotePulls) {
  return value === "Remote" && !useRemotePulls ? "Active" : value;
}

/** listKey（URL のハッシュや from の値）から状態を求める。知らない値や空ならアクティブ。 */
export function stateFromListKey(listKey) {
  return PULL_STATES.find((state) => state.listKey !== null && state.listKey === listKey)?.value ?? "Active";
}

/** PR 一覧で、その状態のタブを開く URL。 */
export function listUrl(value) {
  const listKey = pullStateInfo(value).listKey;
  return listKey ? `/#${listKey}` : "/";
}
