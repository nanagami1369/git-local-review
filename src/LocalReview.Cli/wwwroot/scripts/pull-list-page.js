// PR 一覧の画面。リポジトリごとに PR を並べ、アクティブとアーカイブ済みをタブで切り替える。

import { renderAgentState } from "./agent-state.js";
import { api } from "./api.js";
import { createBranchPair } from "./branch-pair.js";
import { formatDate } from "./format.js";
import { showError } from "./notifications.js";
import { connectServer } from "./server-connection.js";

function createPullRow(pull) {
  const li = document.createElement("li");
  const link = document.createElement("a");
  link.className = "pull-row";
  link.href = `/pulls/${encodeURIComponent(pull.id)}`;
  const id = document.createElement("span");
  id.className = "pull-id";
  id.textContent = pull.id;
  const title = document.createElement("span");
  title.className = "pull-row-title";
  title.textContent = pull.title;
  const updated = document.createElement("span");
  updated.className = "pull-row-updated";
  updated.textContent = formatDate(pull.updatedAt);
  updated.title = "最後に更新した日時";
  link.append(id, title, createBranchPair(pull), updated);
  li.append(link);
  return li;
}

/** PR 一覧の画面を始める。 */
export function initPullListPage() {
  const list = document.getElementById("pull-list");
  const tabs = [...document.querySelectorAll(".list-tab")];
  /** PR 一覧（/api/ui/pulls のレスポンスの pulls）。 */
  let pulls = [];
  /** 表示している状態のタブ。 */
  let listState = location.hash === "#archived" ? "Archived" : "Active";

  const render = () => {
    const counts = { Active: 0, Archived: 0 };
    for (const pull of pulls) { counts[pull.state] += 1; }
    for (const tab of tabs) {
      const tabState = tab.dataset.state;
      tab.textContent = `${tabState === "Active" ? "アクティブ" : "アーカイブ済み"} ${counts[tabState]}`;
      tab.classList.toggle("is-current", tabState === listState);
      tab.setAttribute("aria-pressed", String(tabState === listState));
    }

    const shown = pulls.filter((pull) => pull.state === listState);
    if (shown.length === 0) {
      const message = document.createElement("p");
      message.className = "pull-list-empty";
      message.textContent = listState === "Active"
        ? "PR はまだありません。Claude Code に「PR 出して」と頼むと起票されます。"
        : "アーカイブ済みの PR はありません。";
      list.replaceChildren(message);
      return;
    }

    // リポジトリごとにまとめ、リポジトリの中は更新日時の新しい順。リポジトリは一番新しい PR の順。
    const groups = new Map();
    for (const pull of [...shown].sort((left, right) => right.updatedAt.localeCompare(left.updatedAt))) {
      if (!groups.has(pull.repositoryKey)) { groups.set(pull.repositoryKey, []); }
      groups.get(pull.repositoryKey).push(pull);
    }
    const fragment = document.createDocumentFragment();
    for (const group of groups.values()) {
      const section = document.createElement("section");
      section.className = "repository-group";
      const heading = document.createElement("h2");
      heading.className = "repository-heading";
      heading.textContent = group[0].repository;
      if (group[0].repositoryMissing) {
        const missing = document.createElement("span");
        missing.className = "repository-missing";
        missing.textContent = "リポジトリが見つかりません";
        heading.append(missing);
      }
      const rows = document.createElement("ul");
      rows.className = "pull-rows";
      for (const pull of group) { rows.append(createPullRow(pull)); }
      section.append(heading, rows);
      fragment.append(section);
    }
    list.replaceChildren(fragment);
  };

  const load = async () => {
    try {
      const response = await api("/api/ui/pulls");
      pulls = response.pulls;
      render();
    } catch (error) {
      showError(error);
    }
  };

  document.getElementById("pull-list-page").hidden = false;
  for (const tab of tabs) {
    tab.addEventListener("click", () => {
      listState = tab.dataset.state;
      // 詳細から戻ったときに同じタブを開けるよう、アーカイブ済みのタブは URL に残す。
      history.replaceState(null, "", listState === "Archived" ? "/#archived" : "/");
      render();
    });
  }
  const connection = connectServer({
    pullId: null,
    // 1つでもリポジトリを待ち受けていれば、待機中と出す。
    onAgent: (repositoryKeys) => renderAgentState(repositoryKeys.length > 0),
    onReconnected: load,
    onPull: load,
  });
  document.addEventListener("visibilitychange", () => {
    if (document.visibilityState === "visible" && !connection.isStopped()) { load(); }
  });
  load();
}
