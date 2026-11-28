// ポイント（範囲の端）の表示。範囲セレクターと差分の表のヘッダーで共通。

import { pointLabel } from "./range-points.js";

/** ポイントの表示名を書き込む。merge-base には「分岐点」、以前の Head には「以前の Head」、作業ツリーがないときの最新には「最新」のバッジを添える。 */
export function renderPoint(container, item) {
  const text = document.createElement("span");
  text.className = "point-text";
  text.textContent = pointLabel(item);
  container.replaceChildren(text);
  const badgeText = item.isMergeBase ? "分岐点" : item.isPreviousHead ? "以前の Head" : item.isLatest && !item.isWorkingTree ? "最新" : null;
  if (badgeText) {
    const badge = document.createElement("span");
    badge.className = "merge-base-badge";
    badge.textContent = badgeText;
    container.append(badge);
  }
}

/** コミットに付いたタグやブランチ名のラベルを並べる。 */
export function createLabelChips(labels) {
  const fragment = document.createDocumentFragment();
  for (const label of labels ?? []) {
    const chip = document.createElement("span");
    chip.className = label.isTag ? "commit-label is-tag" : "commit-label";
    chip.textContent = label.name;
    fragment.append(chip);
  }
  return fragment;
}
