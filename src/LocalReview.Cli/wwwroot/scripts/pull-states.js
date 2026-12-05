// PR の状態。PR 一覧のタブと、PR 詳細の状態のメニューで共通に使う。

/**
 * PR の状態と、画面に出す名前。並びはタブとメニューの並び。
 * - listKey: PR 一覧の URL のハッシュ（#remote など）と、PR 詳細の URL の from に使う名前。アクティブは持たない（一覧の既定）
 * - description: 状態のメニューに添える説明
 */
export const PULL_STATES = [
  { value: "Active", label: "アクティブ", listKey: null, description: "ローカルでレビューする" },
  { value: "Remote", label: "リモート PR", listKey: "remote", description: "GitHub などの PR でレビュー中。変更が来たら見る" },
  { value: "Archived", label: "アーカイブ済み", listKey: "archived", description: "見終わった。読み取り専用になる" },
];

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
