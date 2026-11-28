// ファイルのレビューのステータス。

/** ステータスと、一覧やメニューに出す記号とクラス。並びはメニューの並び。 */
export const STATUSES = [
  { value: "Unreviewed", mark: "□", css: "is-unreviewed" },
  { value: "Reviewed", mark: "✓", css: "is-reviewed" },
  { value: "Pending", mark: "…", css: "is-pending" },
  { value: "Rejected", mark: "✗", css: "is-rejected" },
];

/** ステータスの記号とクラス。知らない値は Unreviewed として扱う。 */
export function statusInfo(value) {
  return STATUSES.find((status) => status.value === value) ?? STATUSES[0];
}

/** ファイルのステータス。記録がなければ Unreviewed。statuses はパスからステータスへの対応。 */
export function statusOf(statuses, path) {
  return statuses[path] ?? "Unreviewed";
}

/** ステータスごとのファイル数。 */
export function countStatuses(files, statuses) {
  const counts = Object.fromEntries(STATUSES.map((status) => [status.value, 0]));
  files.forEach((file) => { counts[statusOf(statuses, file.path)]++; });
  return counts;
}
