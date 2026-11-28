// ファイルの変更の種類の表示（ファイル一覧と差分のヘッダーで共通）。

const CHANGE_LABELS = {
  Added: { badge: "A", css: "is-added", text: "追加" },
  Deleted: { badge: "D", css: "is-deleted", text: "削除" },
  Modified: { badge: "M", css: "is-modified", text: "変更" },
  Renamed: { badge: "R", css: "is-renamed", text: "名前の変更" },
  Copied: { badge: "C", css: "is-copied", text: "コピー" },
  TypeChanged: { badge: "T", css: "is-type-changed", text: "種類の変更" },
};

/** 変更の種類のバッジの文字、クラス、説明。知らない種類は「変更」として扱う。 */
export function changeLabelOf(kind) {
  return CHANGE_LABELS[kind] ?? CHANGE_LABELS.Modified;
}

/** 変更の種類のバッジ（A / D / M など）を作る。 */
export function createChangeBadge(kind) {
  const label = changeLabelOf(kind);
  const badge = document.createElement("span");
  badge.className = `change-badge ${label.css}`;
  badge.textContent = label.badge;
  return badge;
}

/** 追加と削除の行数（+12 −3）を書き込む。バイナリは「バイナリ」とだけ書く。 */
export function renderLineStats(container, file) {
  if (file.isBinary) {
    container.textContent = "バイナリ";
    return;
  }
  const additions = document.createElement("span");
  additions.className = "line-additions";
  additions.textContent = `+${file.additions ?? 0}`;
  const deletions = document.createElement("span");
  deletions.className = "line-deletions";
  deletions.textContent = `−${file.deletions ?? 0}`;
  container.append(additions, " ", deletions);
}
